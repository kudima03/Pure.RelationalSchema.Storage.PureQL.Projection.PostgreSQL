using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using PureQL.CSharp.Model;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// Arithmetic over decimals PostgreSQL holds with all of their 28 digits, a
// ratio of a ranking function, a decimal read from a text and a statistic: a
// sum, a difference or a product of them has more digits than a decimal is read
// with, so it is rounded in the statement, or the query runs in memory. Needs
// Docker.
public sealed class WideDecimalTranslationTests(ConversionDatabase database)
    : IClassFixture<ConversionDatabase>
{
    private readonly ConversionDatabase _database = database;

    private static string Id { get; } = Field("id");

    private static string Third { get; } = Arithmetic("divide", Id, Integer("3"));

    // percentRank is k / 10 and cumulativeDistribution k / 11 over all rows, both
    // of more digits in the partitions of grp.
    public static TheoryData<string> Ratios =>
        [
            Ratio("percentRank", "id"),
            Ratio("percentRank", "grp"),
            Ratio("cumulativeDistribution", "id"),
            Ratio("cumulativeDistribution", "amount"),
            $$"""{"operator": "percentRank", "type": {{Type("decimal")}}, "over": {"partitionBy": [{{Field("grp")}}], "orderBy": [{"expression": {{Id}} }]} }""",
        ];

    [Theory]
    [MemberData(nameof(Ratios))]
    public void ArithmeticOverARatioIsRounded(string ratio)
    {
        string[] values =
        [
            ratio,
            Text(ratio),
            Arithmetic("add", Dec("100"), ratio),
            Arithmetic("subtract", Dec("100"), ratio),
            Arithmetic("multiply", ratio, Dec("100")),
            Arithmetic("multiply", ratio, Dec("0.7")),
            Arithmetic("multiply", ratio, ratio),
            Arithmetic("add", ratio, Id),
            Arithmetic("add", ratio, Third),
        ];

        foreach (string value in values)
        {
            _ = Translation.Translated(_database, Valued(value));
        }
    }

    [Theory]
    [MemberData(nameof(Ratios))]
    public void ArithmeticOverARatioOfASubqueryIsRounded(string ratio)
    {
        string inner = Inner("value");

        _ = Translation.Translated(
            _database,
            Over(ratio, Arithmetic("add", Dec("100"), inner))
        );
        _ = Translation.Translated(
            _database,
            Over(ratio, Arithmetic("multiply", inner, inner))
        );
    }

    // So many operations repeat the ratio too often.
    [Fact]
    public void LongArithmeticOverARatioRunsInMemory()
    {
        string ratio = Ratio("percentRank", "id");

        _ = Translation.Refused(
            _database,
            Valued(
                Arithmetic(
                    "add",
                    [ratio, .. Enumerable.Repeat(Arithmetic("add", Id, Dec("0.1")), 7)]
                )
            )
        );
    }

    private static string Ratio(string name, string key)
    {
        return $$"""{"operator": "{{name}}", "type": {{Type("decimal")}}, "over": {"orderBy": [{"expression": {{Field(key)}} }]} }""";
    }

    // The text of a decimal reads its operand several times, and asDecimal its
    // text again for every rule of its spelling: a text of a decimal read from a
    // text would be read thousands of times, which took PostgreSQL longer than
    // the timeout of a command.
    [Fact]
    public void TextOverATextOfADecimalRunsInMemory()
    {
        string half = Arithmetic("add", Id, Dec("0.5"));
        string product = Arithmetic("multiply", half, Third);
        string[] values =
        [
            Text(Aggregate("average", Parsed(Third))),
            Text(Aggregate("average", Parsed(half))),
            Text(Aggregate("sum", Parsed(product))),
        ];

        foreach (string value in values)
        {
            _ = Translation.Refused(_database, Grouped(value));
        }

        _ = Translation.Refused(_database, Valued(Text(Parsed(Parsed(Third)))));
    }

    [Fact]
    public void TextOverATextOfAnIntegerIsTranslated()
    {
        _ = Translation.Translated(_database, Valued(Text(Parsed(Id))));
    }

    // A decimal read from the text of a value.
    private static string Parsed(string value)
    {
        return Unary("asDecimal", "decimal", Text(value));
    }

    private static string Aggregate(string name, string selector, string over = "")
    {
        string window = over.Length == 0 ? "" : $$""", "over": {{over}}""";
        return $$"""{"operator": "{{name}}", "type": {{Type("decimal")}}, "selector": {{selector}}{{window}} }""";
    }

    // A value of each group of grp.
    private static PureQLQuery Grouped(string value)
    {
        return Grouped("t.readings", Field("grp"), value, Type("string", true));
    }

    // A value of each group of the rows of an entity.
    private static PureQLQuery Grouped(
        string entity,
        string key,
        string value,
        string? type = null
    )
    {
        return Query(
            $$"""
            {
              "from": {"entity": "{{entity}}"},
              "groupBy": [{"alias": "g", "expression": {{key}} }],
              "select": [
                {"alias": "g", "expression": {"key": "g", "type": {{type
                ?? Type("integer")}} } },
                {"alias": "value", "expression": {{value}} }
              ],
              "orderBy": [{"column": "g"}]
            }
            """
        );
    }

    private static string Text(string value)
    {
        return Unary("asString", "string", value);
    }

    private static string Unary(string name, string type, string value)
    {
        return $$"""{"operator": "{{name}}", "type": {{Type(type)}}, "operand": {{value}} }""";
    }

    private static string Integer(string value)
    {
        return Literal("integer", value);
    }

    private static string Dec(string value)
    {
        return Literal("decimal", "\"" + value + "\"");
    }

    private static string Arithmetic(string name, params string[] values)
    {
        return $$"""{"operator": "{{name}}", "type": {{Type("decimal")}}, "values": [{{string.Join(", ", values)}}]}""";
    }

    // A column of the subquery s: its id and the value it computes.
    private static string Inner(string column)
    {
        return $$"""{"source": "s", "field": "{{column}}", "type": {{Type(column == "id" ? "integer" : "decimal")}} }""";
    }

    private static PureQLQuery Over(string inner, string outer)
    {
        return Query(
            $$"""
            {
              "subqueries": [{"name": "s", "query": {
                "from": {"entity": "t.readings"},
                "select": [
                  {"alias": "id", "expression": {{Id}} },
                  {"alias": "value", "expression": {{inner}} }
                ]
              } }],
              "from": {"subquery": "s"},
              "select": [
                {"alias": "id", "expression": {{Inner("id")}} },
                {"alias": "value", "expression": {{outer}} }
              ],
              "orderBy": [{"column": "id"}]
            }
            """
        );
    }
}
