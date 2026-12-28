using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using PureQL.CSharp.Model;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.TextJson;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// What one rule writes, read by another: a text of the case mappings, the regular
// expressions and the repetitions in each other's operands, a time zone computed by
// them, and the statistics of all of these, as keys, over groups and windows, and read
// for some rows only. Needs Docker.
public sealed class CombinedFunctionTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private readonly PostgreSqlDatabase _database = database;

    private static string Label => Field("label");

    public static TheoryData<string> Texts =>
        [
            Replaced(Cased("foldCase", Label), "[ab]+", Cased("upper", Label)),
            Cased("lower", Replaced(Label, "[^a]", Text("Σ"))),
            Pad("padStart", Cased("removeDiacritics", Label), Int("8"), Label),
            Cased("upper", Pad("padEnd", Label, Field("id"), Text("ß"))),
            Trim("trim", Cased("lower", Label), Text("ap"), Text("a"), Text("b")),
            Trim("trimEnd", Replaced(Label, "-", Text("ab")), Text("ab"), Text("b")),
            SplitPart(Cased("foldCase", Label), Cased("lower", Text("P")), Int("-1")),
            Extracted(Pad("padEnd", Label, Int("9"), Text("ab")), "b[a-z]*"),
            Extracted(Trim("trim", Label, Text("Ap"), Text("a")), "[^-]+"),
            Cased("removeDiacritics", Repeat(Extracted(Label, "[^p]"), Int("3"))),
        ];

    [Theory]
    [MemberData(nameof(Texts))]
    public void TextOfOneFunctionIsReadByAnother(string text)
    {
        string mode = Statistic("mode", "string", text);

        _ = Translation.Translated(_database, Valued(text));
        _ = Translation.Translated(_database, Grouped(text, mode));
        _ = Translation.Translated(
            _database,
            Valued(Statistic("mode", "string", text, Moving))
        );
        _ = Translation.Translated(
            _database,
            Valued(Compare("lessThan", text, Cased("upper", Label)))
        );
    }

    // No function of a text here fails for one, so a window may compute it for the rows
    // that do not read it.
    [Fact]
    public void FunctionsOfATextAreReadLazily()
    {
        string text = Trim(
            "trimEnd",
            Replaced(Cased("foldCase", Label), "[^a]", Text("b")),
            Text("ab"),
            Text("b")
        );

        _ = Translation.Translated(
            _database,
            Valued(
                If(
                    "string",
                    Compare("greaterThan", Field("id"), Int("4")),
                    Statistic("mode", "string", text, Moving),
                    Label
                )
            )
        );
    }

    public static TheoryData<string> Zones =>
        [
            SplitPart(Text("Europe/Berlin|Asia/Tokyo|UTC"), Text("|"), Third),
            Cased("removeDiacritics", SplitPart(Text("Àsia/Tokyo|UTC"), Text("|"), One)),
            Trim(
                "trim",
                SplitPart(Text("--UTC-+|Asia/Tokyo-+"), Text("|"), One),
                Text("--"),
                Text("-+")
            ),
            Extracted(
                Repeat(SplitPart(Text("1Asia/Tokyo|2UTC"), Text("|"), One), Int("2")),
                "[A-Z][A-Za-z/]+"
            ),
        ];

    [Theory]
    [MemberData(nameof(Zones))]
    public void ZoneIsComputedByAFunctionOfAText(string zone)
    {
        string month = InZone("startOfMonth", "datetime", zone);
        string date = InZone("asDate", "date", zone);
        string months = Months(zone);

        foreach (
            (string type, string value) in new[]
            {
                ("datetime", month),
                ("date", date),
                ("decimal", months),
            }
        )
        {
            _ = Translation.Translated(_database, Valued(value));
            _ = Translation.Translated(
                _database,
                Valued(Statistic("median", type, value, Moving))
            );
            _ = Translation.Translated(
                _database,
                Grouped(Cased("foldCase", Field("grp")), Statistic("median", type, value))
            );
        }

        _ = Translation.Translated(
            _database,
            Valued(
                Statistic(
                    "median",
                    "decimal",
                    Field("amount"),
                    $$""", "over": {"orderBy": [{"expression": {{date}} }], "range": {"preceding": {"days": 40} } }"""
                )
            )
        );
    }

    // The provider walked the row of all the windows for every operator of the subquery
    // that counts the months, which took seconds beside three windows and minutes
    // beside four.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MonthsAreCountedBesideManyWindows(bool lazy)
    {
        string months = Months(SplitPart(Text("UTC|Asia/Tokyo"), Text("|"), One));
        string divided =
            $$"""{"operator": "integerDivide", "type": {{Type("integer")}}, "left": {{Int("100")}}, "right": {{Field("id")}} }""";
        IEnumerable<string> windows = Enumerable
            .Range(1, 6)
            .Select(preceding =>
                Statistic(
                    "average",
                    "decimal",
                    lazy ? divided : Field("id"),
                    $$""", "over": {"orderBy": [{"expression": {{Field("id")}} }], "frame": {"preceding": {{preceding}}, "following": 1} }"""
                )
            )
            .Select(window =>
                lazy
                    ? If(
                        "decimal",
                        Compare("greaterThan", Field("id"), Int("4")),
                        window,
                        Literal("decimal", "\"0\"")
                    )
                    : window
            );
        string columns = string.Concat(
            windows.Select(
                (window, index) =>
                    $$""", {"alias": "w{{index}}", "expression": {{window}} }"""
            )
        );

        _ = Translation.Translated(
            _database,
            Query(
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "select": [
                    {"alias": "id", "expression": {{Field("id")}} },
                    {"alias": "months", "expression": {{months}} }{{columns}}
                  ],
                  "orderBy": [{"column": "id"}]
                }
                """
            )
        );
    }

    // A name that is none fails the rows that read it, and no other.
    [Fact]
    public void ComputedTextThatNamesNoZoneFailsWhereItIsRead()
    {
        string nowhere = InZone(
            "startOfMonth",
            "datetime",
            Cased("lower", Row("Asia/Tokyo"))
        );
        string nothing = "{\"type\": " + Type("datetime", true) + ", \"value\": null}";

        Translation.Fails(_database, Valued(Statistic("median", "datetime", nowhere)));
        _ = Translation.Translated(
            _database,
            Valued(
                "{\"operator\": \"if\", \"type\": "
                    + Type("datetime", true)
                    + $", \"condition\": {Never}, \"then\": "
                    + Statistic("median", "datetime", nowhere, Moving)
                    + $", \"else\": {nothing}}}"
            )
        );
    }

    // The statistic is compared in having by the names of what it is read from, not with
    // every value of it written again: the statement was one of megabytes, which took
    // PostgreSQL half a minute.
    [Fact]
    public void HavingReadsAStatisticOfAZonedValueOnce()
    {
        string month = InZone(
            "startOfMonth",
            "datetime",
            SplitPart(Text("Europe/Berlin|Asia/Tokyo|UTC"), Text("|"), Third)
        );
        string median = Statistic("median", "datetime", month);

        _ = Translation.Translated(
            _database,
            Query(
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "groupBy": [{"alias": "g", "expression": {{Field("grp")}} }],
                  "having": {{Compare("lessThanOrEqual", median, median)}},
                  "select": [
                    {"alias": "g", "expression":
                      {"key": "g", "type": {{Type("string", true)}} } },
                    {"alias": "value", "expression": {{median}} }
                  ],
                  "orderBy": [{"column": "g"}]
                }
                """
            )
        );
        Assert.InRange(_database.LastPlan().Length, 1, 400_000);
    }

    private const string Moving =
        ", \"over\": {\"orderBy\": [{\"expression\": {\"source\": \"t.readings\", "
        + "\"field\": \"id\", \"type\": {\"name\": \"integer\"}}}], "
        + "\"frame\": {\"preceding\": 2, \"following\": 1}}";

    // 1, 2 or 3, and 1 or 2, by the row.
    private static string Third => Counted("3");

    private static string One => Counted("2");

    private static string Counted(string divisor)
    {
        return $$"""{"operator": "add", "type": {{Type("integer")}}, "values": [{{Int("1")}}, {"operator": "modulo", "type": {{Type("integer")}}, "left": {{Field("id")}}, "right": {{Int(divisor)}} }]}""";
    }

    private static string Cased(string function, string text)
    {
        return Operator(function, "string", IsNullable(text), $"\"operand\": {text}");
    }

    private static string Replaced(string text, string pattern, string replacement)
    {
        return Operator(
            "replaceRegex",
            "string",
            IsNullable(text) || IsNullable(replacement),
            $"\"operand\": {text}, \"pattern\": {Text(pattern)}, "
                + $"\"replacement\": {replacement}"
        );
    }

    private static string Extracted(string text, string pattern)
    {
        return Operator(
            "extractRegex",
            "string",
            true,
            $"\"operand\": {text}, \"pattern\": {Text(pattern)}"
        );
    }

    private static string InZone(string function, string type, string zone)
    {
        return Operator(function, type, true, $"\"operand\": {Inner}, \"zone\": {zone}");
    }

    private static string Months(string zone)
    {
        return Operator(
            "datetimeDiffMonths",
            "integer",
            true,
            $"\"left\": {Literal("datetime", "\"2023-05-31T20:30:00Z\"")}, "
                + $"\"right\": {Inner}, \"zone\": {zone}"
        );
    }

    // The datetime of a reading, from 1972 on, before which the time zone databases
    // differ, or null.
    private static string Inner =>
        Operator(
            "if",
            "datetime",
            true,
            "\"condition\": {\"operator\": \"and\", \"type\": "
                + Type("boolean")
                + $", \"conditions\": [{After}, {Before}]}}, \"then\": {Field("at")}, "
                + $"\"else\": {{\"type\": {Type("datetime", true)}, \"value\": null}}"
        );

    private static string After =>
        Compare(
            "greaterThan",
            Field("at"),
            Literal("datetime", "\"1972-01-01T00:00:00Z\"")
        );

    private static string Before =>
        Compare("lessThan", Field("at"), Literal("datetime", "\"2025-01-01T00:00:00Z\""));

    private static string Statistic(
        string name,
        string type,
        string value,
        string more = ""
    )
    {
        return Operator(name, type, IsNullable(value), $"\"selector\": {value}{more}");
    }

    private static string Operator(
        string name,
        string type,
        bool nullable,
        string operands
    )
    {
        return $$"""{"operator": "{{name}}", "type": {{Type(type, nullable)}}, {{operands}} }""";
    }

    // Whether the operator written declares a nullable type.
    private static bool IsNullable(string value)
    {
        string declared = value[value.IndexOf("\"type\"", StringComparison.Ordinal)..];

        return declared[..declared.IndexOf('}', StringComparison.Ordinal)]
            .Contains("nullable", StringComparison.Ordinal);
    }

    private static PureQLQuery Grouped(string key, string value)
    {
        return Query(
            $$"""
            {
              "from": {"entity": "t.readings"},
              "groupBy": [{"alias": "g", "expression": {{key}} }],
              "select": [
                {"alias": "g", "expression":
                  {"key": "g", "type": {{Type("string", IsNullable(key))}} } },
                {"alias": "value", "expression": {{value}} }
              ],
              "orderBy": [{"column": "g"}]
            }
            """
        );
    }
}
