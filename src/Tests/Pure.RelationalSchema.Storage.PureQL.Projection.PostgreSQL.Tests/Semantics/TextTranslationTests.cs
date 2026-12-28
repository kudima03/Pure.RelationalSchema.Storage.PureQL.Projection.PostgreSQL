using Npgsql;
using Pure.Primitives.Number;
using Pure.RelationalSchema.Storage.PureQL.Projection.Parameters.Parameter;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;
using IParameter = Pure.RelationalSchema.Storage.PureQL.Projection.Parameters.Abstractions.Parameter.IParameter;
using String = Pure.Primitives.String.String;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// The parts of a string over the readings: substring, position with a start,
// trim, concatWith and the paddings, over text outside ASCII and the Basic
// Multilingual Plane, combining marks, empty strings and nulls, with
// positions and lengths at and past the ends of the string, of 32 and of 64
// bits, each a literal, a parameter or computed in the row: translated with
// exactly the interpreter's result, failing the statement for the rows the
// specification fails, or left in memory. Needs Docker.
public sealed class TextTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private const string Largest = "9223372036854775807";

    private const string Smallest = "-9223372036854775808";

    private static readonly string[] Texts =
    [
        "",
        "a",
        "a😀b😀",
        "😀",
        "e\\u0301e\\u0301",
        "  x  ",
        "xyxyx",
    ];

    // From the first position to those past every text and past 32 bits.
    private static readonly string[] Starts =
    [
        "1",
        "2",
        "4",
        "6",
        "2147483647",
        "4294967297",
        Largest,
    ];

    private static readonly string[] Lengths =
    [
        "0",
        "1",
        "3",
        "2147483647",
        "2147483648",
        Largest,
    ];

    private static readonly string[] Patterns = ["", "😀", "\\u0301", "b😀"];

    private static readonly string[] Separators = ["", ", ", "😀", "e\\u0301"];

    private static readonly string[] Fills = ["xy", "😀b", ""];

    private static readonly string[] PaddedLengths = ["-1", "3", "8", "1000"];

    private static readonly string[] Below1 =
    [
        "0",
        "-1",
        "-2147483649",
        "-4294967295",
        Smallest,
    ];

    private static readonly string[] Trimming = ["trim", "trimStart", "trimEnd"];

    private static readonly string[] Padding = ["padStart", "padEnd"];

    private readonly PostgreSqlDatabase _database = database;

    public static TheoryData<string> Substrings =>
        [
            .. Texts.SelectMany(text =>
                Starts.SelectMany(start =>
                    new[]
                    {
                        Substring(Row(text), Int(start)),
                        Substring(Row(text), Row(start, "1")),
                        Substring(Row(text), Row(start, "1"), Int("2")),
                    }
                )
            ),
            .. Lengths.SelectMany(length =>
                new[]
                {
                    Substring(Row("a😀b😀"), Int("2"), Int(length)),
                    Substring(Row("a😀b😀"), Int("2"), Row(length, "1")),
                    Substring(Row("a😀b😀"), Row("2", "1"), Row(length, "1")),
                    Substring(Text("a😀b😀"), Row("2", "1"), Int(length)),
                    Substring(Text("a😀b😀"), Int("2"), Row(length, "1")),
                }
            ),
            Substring(Field("label"), Int("2")),
            Substring(Field("label"), Field("id"), Field("id")),
            Substring(Field("grp"), Field("id")),
            Substring(Field("label"), Int("1"), Absolute(Field("n"))),
            Substring(Substring(Field("label"), Int("2")), Int("2"), Int("2")),
        ];

    [Theory]
    [MemberData(nameof(Substrings))]
    public void SubstringIsComputedByPostgreSqlAsInMemory(string expression)
    {
        _ = Translation.Translated(_database, Valued(expression));
    }

    public static TheoryData<string> Positions =>
        [
            .. Texts.SelectMany(text =>
                Starts.SelectMany(start =>
                    Patterns.SelectMany(pattern =>
                        new[]
                        {
                            Position(Row(text), Text(pattern), Int(start)),
                            Position(Row(text), Row(pattern), Row(start, "1")),
                        }
                    )
                )
            ),
            Position(Text("a😀b😀"), Row("😀"), Int("3")),
            Position(Text("a😀b😀"), Row(""), Int("5")),
            Position(Text("a😀b😀"), Row(""), Int("6")),
            Position(Text("a😀b😀"), Row("😀"), Row("3", "1")),
            Position(Text("a😀b😀"), Text("😀"), Row("3", "1")),
            Position(Field("label"), Text("-"), Int("3")),
            Position(Field("label"), Field("grp"), Field("id")),
            Position(Field("grp"), Text("a"), Int("1")),
            Position(
                Field("label"),
                Text("-"),
                Added(
                    Op(
                        "position",
                        "integer",
                        ("operand", Field("label")),
                        ("pattern", Text("-"))
                    ),
                    "1"
                )
            ),
        ];

    [Theory]
    [MemberData(nameof(Positions))]
    public void PositionFromAStartIsComputedByPostgreSqlAsInMemory(string expression)
    {
        _ = Translation.Translated(_database, Valued(expression));
    }

    public static TheoryData<string> Trims =>
        [
            .. Trimming.SelectMany(name =>
                new[]
                {
                    Trim(name, Row("  a b  "), " "),
                    Trim(name, Row("\\t \\u00A0a\\n "), " ", "\\t", "\\n"),
                    Trim(name, Row("😀a😀😀"), "😀"),
                    Trim(name, Row("e\\u0301e\\u0301"), "\\u0301"),
                    Trim(name, Row("e\\u0301e\\u0301"), "\\u0301", "e"),
                    Trim(name, Row("\\u00E9"), "e", "\\u0301"),
                    Trim(name, Row("a-z\\\\^]"), "a", "-", "z"),
                    Trim(name, Row("^]a\\\\"), "^", "]", "\\\\"),
                    Trim(name, Row("%_a_%"), "%", "_"),
                    Trim(name, Row("AaA"), "a"),
                    Trim(name, Row("xxx"), "x"),
                    Trim(name, Row(""), "x"),
                    Trim(name, Row(" a "), ""),
                    Trim(name, Row(" a "), "", " "),
                    Trim(name, Row("'a'"), "'"),
                    Trim(name, Field("grp"), "a"),
                    Trim(name, Field("label"), "a", "b", "A", "z", "😀"),
                }
            ),
        ];

    [Theory]
    [MemberData(nameof(Trims))]
    public void TrimOfCodePointsIsComputedByPostgreSqlAsInMemory(string expression)
    {
        _ = Translation.Translated(_database, Valued(expression));
    }

    public static TheoryData<string> Joins =>
        [
            .. Separators.SelectMany(separator =>
                new[]
                {
                    ConcatWith(Text(separator), Field("grp"), Field("label")),
                    ConcatWith(Text(separator), Field("label"), Field("grp")),
                    ConcatWith(Text(separator), Field("grp"), Field("grp")),
                    ConcatWith(Text(separator), Field("grp"), Text("x"), Field("grp")),
                    ConcatWith(Text(separator), NullText, Field("grp"), NullText),
                    ConcatWith(Text(separator), Field("label"), Text("")),
                    ConcatWith(Text(separator), Row(""), Row("")),
                    ConcatWith(Text(separator), Row("\\u0301"), Row("a"), Row("")),
                    ConcatWith(Row(separator), Field("grp"), Field("label")),
                    ConcatWith(Row(separator), Text("a"), Field("grp"), Text("b")),
                    ConcatWith(Row(separator), Text("a"), Text("b")),
                    ConcatWith(Row(separator), NullText, NullText),
                    ConcatWith(
                        Text(separator),
                        ConcatWith(Text(" "), Field("grp"), Field("grp")),
                        Op("asString", "string", ("operand", Field("n")))
                    ),
                }
            ),
        ];

    [Theory]
    [MemberData(nameof(Joins))]
    public void ConcatWithIsComputedByPostgreSqlAsInMemory(string expression)
    {
        _ = Translation.Translated(_database, Valued(expression));
    }

    public static TheoryData<string> Paddings =>
        [
            .. Padding.SelectMany(name =>
                Texts
                    .SelectMany(text =>
                        PaddedLengths.SelectMany(length =>
                            Fills.Select(fill =>
                                Pad(name, Row(text), Int(length), Text(fill))
                            )
                        )
                    )
                    .Append(Pad(name, Field("grp"), Int("5"), Text(".")))
                    .Append(Pad(name, Field("label"), Int("5"), Text(".")))
            ),
        ];

    [Theory]
    [MemberData(nameof(Paddings))]
    public void PaddingToALiteralLengthIsComputedByPostgreSqlAsInMemory(string expression)
    {
        _ = Translation.Translated(_database, Valued(expression));
    }

    public static TheoryData<string> Failing =>
        [
            .. Below1.SelectMany(start =>
                new[]
                {
                    Substring(Field("label"), Int(start)),
                    Substring(Field("label"), Int(start), Int("3")),
                    Substring(Field("label"), Row(start, "1")),
                    Substring(Field("label"), Row(start, "1"), Int("3")),
                    Substring(Text("abc"), Row(start, "1")),
                    Substring(Row(""), Row(start, "1")),
                    Position(Field("label"), Text("a"), Int(start)),
                    Position(Field("label"), Text(""), Int(start)),
                    Position(Field("label"), Field("label"), Int(start)),
                    Position(Field("label"), Text("a"), Row(start, "1")),
                    Position(Row(""), Row(""), Row(start, "1")),
                }
            ),
            .. Below1
                .Skip(1)
                .SelectMany(length =>
                    new[]
                    {
                        Substring(Field("label"), Int("1"), Int(length)),
                        Substring(Field("label"), Int("100"), Int(length)),
                        Substring(Field("label"), Int("2"), Row(length, "1")),
                        Substring(Row(""), Int("2"), Row(length, "1")),
                        Substring(Text("abc"), Int("2"), Row(length, "1")),
                    }
                ),
        ];

    // The statement itself fails: the query is not run in memory.
    [Theory]
    [MemberData(nameof(Failing))]
    public void PositionOrLengthOutOfRangeFailsTheStatement(string expression)
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(() =>
            ResultText.Of(
                new PureQLProjection(PostgreSqlDatabase.InMemory, Valued(expression)),
                true
            )
        );
        _ = Assert.Throws<PostgresException>(() =>
            ResultText.Of(
                new PureQLProjection(_database.Rewriting, Valued(expression)),
                true
            )
        );
    }

    // Every start and length of these is an error, and no row computes them:
    // they are in the branch no row takes.
    public static TheoryData<string> Unreached =>
        [
            .. new[]
            {
                Substring(Field("label"), Int("0")),
                Substring(Field("label"), Int("0"), Int("-1")),
                Substring(Text("abc"), Int("0"), Field("id")),
                Substring(Text("abc"), Field("id"), Int("-1")),
                Substring(Text("abc"), Subtracted(Field("id"), "100")),
            }.Select(value => If("string", Never, value, Text("-"))),
            .. new[]
            {
                Position(Field("label"), Text("a"), Int("0")),
                Position(Text("abc"), Field("label"), Int("0")),
                Position(Text("abc"), Field("label"), Subtracted(Field("id"), "100")),
            }.Select(value => If("integer", Never, value, Int("7"))),
        ];

    [Theory]
    [MemberData(nameof(Unreached))]
    public void PositionOutOfRangeFailsNoRowThatDoesNotReachIt(string expression)
    {
        _ = Translation.Translated(_database, Valued(expression));
    }

    // The start is an error in the first row only.
    [Fact]
    public void PositionOutOfRangeInARowTheConditionDropsFailsNothing()
    {
        string value = Substring(Field("label"), Subtracted(Field("id"), "1"));

        _ = Translation.Translated(
            _database,
            Valued(
                If("string", Compare("equal", Field("id"), Int("1")), Text("-"), value)
            )
        );
        _ = Assert.Throws<PostgresException>(() =>
            new PureQLProjection(_database.Rewriting, Valued(value)).ToList()
        );
    }

    public static TheoryData<string> OfParameters =>
        [
            Substring(Field("label"), Param("i")),
            Substring(Field("label"), Param("i"), Param("i")),
            Substring(Field("label"), Param("i"), Param("missing", nullable: true)),
            Substring(Field("label"), Param("missing", nullable: true)),
            Position(Field("label"), Param("s", "string"), Param("i")),
            Position(Field("label"), Param("empty", "string"), Param("i")),
            Position(Field("label"), Text("a"), Param("missing", nullable: true)),
            Position(Param("s", "string"), Field("label"), Param("i")),
            "{\"operator\": \"trim\", \"type\": {\"name\": \"string\"}, \"operand\": "
                + Field("label")
                + ", \"removables\": ["
                + Param("s", "string")
                + ", "
                + Param("empty", "string")
                + "]}",
            ConcatWith(Param("s", "string"), Field("grp"), Field("label")),
            ConcatWith(Param("empty", "string"), Field("grp"), Field("label")),
            ConcatWith(
                Text("-"),
                Param("none", "string", true),
                Field("grp"),
                Param("s", "string")
            ),
            Pad("padStart", Field("label"), Param("i"), Param("s", "string")),
            Pad("padEnd", Field("label"), Param("i"), Param("s", "string")),
        ];

    [Theory]
    [MemberData(nameof(OfParameters))]
    public void FunctionOfARowAndOfParametersIsComputedByPostgreSqlAsInMemory(
        string expression
    )
    {
        Dictionary<string, IParameter> parameters = new()
        {
            ["i"] = new IntegerParameter(new Long(3)),
            ["s"] = new StringParameter(new String("😀")),
            ["empty"] = new StringParameter(new String("")),
            ["missing"] = new NullableIntegerParameter(),
            ["none"] = new NullableStringParameter(),
        };
        PureQLProjection translated = new(
            _database.Rewriting,
            Valued(expression),
            parameters
        );
        PureQLProjection memory = new(
            PostgreSqlDatabase.InMemory,
            Valued(expression),
            parameters
        );

        Assert.Equal(ResultText.Of(memory, true), ResultText.Of(translated, true));
        Assert.True(
            translated.Execution == QueryExecution.Translated,
            translated.FallbackReason?.ToString()
        );
    }

    public static TheoryData<string> Kept =>
        [
            Trim("trim", Row("abab"), "a", "ab"),
            Trim("trimEnd", Row("10:00:00"), ":00"),
            Trim("trimStart", Row("e\\u0301x"), "e\\u0301"),
            "{\"operator\": \"trim\", \"type\": {\"name\": \"string\"}, \"operand\": "
                + Field("label")
                + ", \"removables\": ["
                + Row("a")
                + "]}",
            Pad("padStart", Field("label"), Field("id"), Text("0")),
            Pad("padEnd", Field("label"), Int("1001"), Text("0")),
            Pad("padEnd", Field("label"), Int("9"), Field("label")),
            Op("repeat", "string", ("operand", Field("label")), ("count", Int("2"))),
            Op("reverse", "string", ("operand", Field("label"))),
            Op(
                "splitPart",
                "string",
                ("operand", Field("label")),
                ("delimiter", Text("-")),
                ("index", Int("2"))
            ),
        ];

    [Theory]
    [MemberData(nameof(Kept))]
    public void FunctionWithoutAnExactShapeRunsInMemory(string expression)
    {
        _ = Translation.Refused(_database, Valued(expression));
    }

    private static string NullText =>
        "{\"type\": " + Type("string", true) + ", \"value\": null}";

    private static string Always => Compare("greaterThan", Field("id"), Int("0"));

    private static string Never => Compare("lessThan", Field("id"), Int("0"));

    // The text in every row, and a start or a length: the condition holds for
    // each id, so it is a value of the row.
    private static string Row(string text)
    {
        return If("string", Always, Text(text), Text("-"));
    }

    private static string Row(string number, string other)
    {
        return If("integer", Always, Int(number), Int(other));
    }

    private static string If(string type, string condition, string then, string otherwise)
    {
        return $$"""{"operator": "if", "type": {{Type(type)}}, "condition": {{condition}}, "then": {{then}}, "else": {{otherwise}}}""";
    }

    private static string Compare(string comparison, string left, string right)
    {
        return $$"""{"operator": "{{comparison}}", "type": {"name": "boolean"}, "left": {{left}}, "right": {{right}}}""";
    }

    private static string Param(
        string name,
        string type = "integer",
        bool nullable = false
    )
    {
        return "{\"param\": \"" + name + "\", \"type\": " + Type(type, nullable) + "}";
    }

    private static string Text(string value)
    {
        return Literal("string", "\"" + value + "\"");
    }

    private static string Int(string value)
    {
        return Literal("integer", value);
    }

    private static string Added(string left, string right)
    {
        return Op("add", "integer", ("values", $"[{left}, {Int(right)}]"));
    }

    private static string Subtracted(string left, string right)
    {
        return Op("subtract", "integer", ("values", $"[{left}, {Int(right)}]"));
    }

    private static string Absolute(string operand)
    {
        return Op("abs", "integer", ("operand", operand));
    }

    private static string Substring(string operand, string start)
    {
        return Op("substring", "string", ("operand", operand), ("start", start));
    }

    private static string Substring(string operand, string start, string length)
    {
        return Op(
            "substring",
            "string",
            ("operand", operand),
            ("start", start),
            ("length", length)
        );
    }

    private static string Position(string operand, string pattern, string start)
    {
        return Op(
            "position",
            "integer",
            ("operand", operand),
            ("pattern", pattern),
            ("start", start)
        );
    }

    private static string Trim(string name, string operand, params string[] removables)
    {
        return Op(
            name,
            "string",
            ("operand", operand),
            ("removables", $"[{string.Join(", ", removables.Select(Text))}]")
        );
    }

    private static string ConcatWith(string separator, params string[] values)
    {
        return $$"""{"operator": "concatWith", "type": {{Type("string")}}, "separator": {{separator}}, "values": [{{string.Join(", ", values)}}]}""";
    }

    private static string Pad(string name, string operand, string length, string fill)
    {
        return Op(
            name,
            "string",
            ("operand", operand),
            ("length", length),
            ("fill", fill)
        );
    }

    // The operator's declared type is nullable when one of its operands is.
    private static string Op(
        string name,
        string type,
        params (string Name, string Value)[] operands
    )
    {
        bool nullable = operands.Any(operand =>
            Nulls(operand.Value).Contains("\"nullable\": true", StringComparison.Ordinal)
        );

        return "{\"operator\": \""
            + name
            + "\", \"type\": "
            + Type(type, nullable)
            + string.Concat(
                operands.Select(operand => $", \"{operand.Name}\": {operand.Value}")
            )
            + "}";
    }

    // What of an operand may make the result null: concatWith never does.
    private static string Nulls(string operand)
    {
        return operand.StartsWith(
            "{\"operator\": \"concatWith\"",
            StringComparison.Ordinal
        )
            ? string.Empty
            : operand;
    }
}
