using Npgsql;
using Pure.Primitives.Number;
using Pure.RelationalSchema.Storage.PureQL.Projection.Parameters.Parameter;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.TextJson;
using IParameter = Pure.RelationalSchema.Storage.PureQL.Projection.Parameters.Abstractions.Parameter.IParameter;
using String = Pure.Primitives.String.String;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// splitPart, repeat, padStart and padEnd over the readings, of operands,
// delimiters, fills and numbers that are literals, parameters or computed in
// the row, over text outside the Basic Multilingual Plane, combining marks,
// empty strings and nulls: translated with exactly the interpreter's result,
// or failing the statement for the rows the specification fails. Needs Docker.
public sealed class RepetitionTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private const string Largest = "9223372036854775807";

    private const string Smallest = "-9223372036854775808";

    // Text with its delimiter at the ends, doubled, overlapping itself, outside
    // the Basic Multilingual Plane, and absent.
    private static readonly (string Text, string Delimiter)[] Splits =
    [
        ("a-b-c", "-"),
        ("-a--b-", "-"),
        ("aaaaa", "aa"),
        ("a, b, c", ", "),
        ("a😀b😀😀", "😀"),
        ("e\\u0301e", "\\u0301"),
        ("a.b%c_d\\\\e", "%"),
        ("abc", "x"),
        ("abc", "abcd"),
        ("abc", "abc"),
        ("abc", ""),
        ("", "-"),
        ("", ""),
        ("AaA", "a"),
    ];

    private static readonly string[] Indexes =
    [
        "1",
        "2",
        "3",
        "7",
        "-1",
        "-2",
        "-3",
        "-7",
        "2147483648",
        "4294967297",
        "-2147483648",
        "-4294967295",
        Largest,
        Smallest,
    ];

    private static readonly string[] Texts = ["", "a", "a😀b", "e\\u0301", "xyxyx"];

    private static readonly string[] Counts = ["0", "1", "3", "50"];

    private static readonly string[] Lengths =
    [
        "0",
        "1",
        "4",
        "8",
        "1001",
        "-1",
        "-4294967295",
        Smallest,
    ];

    private static readonly string[] Fills = ["", ".", "xy", "😀b\\u0301"];

    private static readonly string[] Padding = ["padStart", "padEnd"];

    private static readonly string[] Negative =
    [
        "-1",
        "-2147483649",
        "-4294967295",
        Smallest,
    ];

    private readonly PostgreSqlDatabase _database = database;

    public static TheoryData<string> Parts =>
        [
            .. Splits.SelectMany(split =>
                Indexes.SelectMany(index =>
                    new[]
                    {
                        SplitPart(Row(split.Text), Text(split.Delimiter), Int(index)),
                        SplitPart(Row(split.Text), Row(split.Delimiter), RowInt(index)),
                    }
                )
            ),
            SplitPart(Text("a😀b😀c"), Text("😀"), Field("id")),
            SplitPart(Text("a-b"), Field("label"), Int("1")),
            SplitPart(Field("label"), Text("-"), Int("2")),
            SplitPart(Field("grp"), Text("a"), Int("-1")),
            SplitPart(Field("label"), Field("grp"), Int("2")),
            SplitPart(
                SplitPart(Field("label"), Text("-"), Int("3")),
                Text("a"),
                Int("2")
            ),
        ];

    [Theory]
    [MemberData(nameof(Parts))]
    public void SplitPartIsComputedByPostgreSqlAsInMemory(string expression)
    {
        _ = Translation.Translated(_database, Valued(expression));
    }

    public static TheoryData<string> Repeated =>
        [
            .. Texts.SelectMany(text =>
                Counts.SelectMany(count =>
                    new[]
                    {
                        Repeat(Row(text), Int(count)),
                        Repeat(Row(text), RowInt(count)),
                        Repeat(Text(text), RowInt(count)),
                    }
                )
            ),
            Repeat(Field("label"), Field("id")),
            Repeat(Field("grp"), Int("3")),
            Repeat(Text("ab"), Subtracted(Field("id"), Int("1"))),
            Repeat(Repeat(Field("label"), Int("2")), Field("id")),
            Repeat(Row(""), Int("268435454")),
            Length(Repeat(Row("a"), Int("1000000"))),
        ];

    [Theory]
    [MemberData(nameof(Repeated))]
    public void RepeatIsComputedByPostgreSqlAsInMemory(string expression)
    {
        _ = Translation.Translated(_database, Valued(expression));
    }

    public static TheoryData<string> Paddings =>
        [
            .. Padding.SelectMany(name =>
                Texts
                    .SelectMany(text =>
                        Lengths.SelectMany(length =>
                            Fills.SelectMany(fill =>
                                new[]
                                {
                                    Pad(name, Row(text), Int(length), Row(fill)),
                                    Pad(name, Row(text), RowInt(length), Text(fill)),
                                }
                            )
                        )
                    )
                    .Concat([
                        Pad(name, Field("label"), Field("id"), Text("0")),
                        Pad(name, Field("label"), Int("9"), Field("label")),
                        Pad(name, Field("label"), Int("9"), Field("grp")),
                        Pad(name, Field("grp"), Field("n"), Field("label")),
                        Pad(name, Text("a😀"), Field("id"), Text("xy")),
                        Pad(name, Text("a😀"), Int("7"), Field("label")),
                        // An empty fill adds nothing, whatever the length.
                        Pad(name, Field("label"), RowInt(Largest), Row("")),
                        Pad(
                            name,
                            Pad(name, Row("a"), Int("3"), Text("x")),
                            Int("5"),
                            Row("y")
                        ),
                    ])
            ),
        ];

    [Theory]
    [MemberData(nameof(Paddings))]
    public void PaddingIsComputedByPostgreSqlAsInMemory(string expression)
    {
        _ = Translation.Translated(_database, Valued(expression));
    }

    public static TheoryData<string> Failing =>
        [
            SplitPart(Field("label"), Text("-"), Int("0")),
            SplitPart(Row(""), Text("-"), Int("0")),
            SplitPart(Field("label"), Text(""), Int("0")),
            SplitPart(Field("label"), Text("-"), Subtracted(Field("id"), Int("1"))),
            SplitPart(Text("a-b"), Text("-"), Subtracted(Field("id"), Int("1"))),
            .. Negative.SelectMany(count =>
                new[]
                {
                    Repeat(Field("label"), Int(count)),
                    Repeat(Field("label"), RowInt(count)),
                    Repeat(Row(""), Int(count)),
                    Repeat(Text("a"), RowInt(count)),
                }
            ),
        ];

    // The statement itself fails: the query is not run in memory.
    [Theory]
    [MemberData(nameof(Failing))]
    public void IndexOrCountOutOfRangeFailsTheStatement(string expression)
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new PureQLProjection(PostgreSqlDatabase.InMemory, Valued(expression)).ToList()
        );
        _ = Assert.Throws<PostgresException>(() =>
            new PureQLProjection(_database.Rewriting, Valued(expression)).ToList()
        );
    }

    // A text longer than PostgreSQL holds, or than .NET does.
    public static TheoryData<string> TooLong =>
        [
            Repeat(Field("label"), RowInt(Largest)),
            Pad("padStart", Field("label"), RowInt(Largest), Text("0")),
            Pad("padEnd", Field("label"), RowInt("4294967297"), Text("0")),
        ];

    [Theory]
    [MemberData(nameof(TooLong))]
    public void TextLongerThanPostgreSqlHoldsFailsTheStatement(string expression)
    {
        PostgresException failure = Assert.Throws<PostgresException>(() =>
            new PureQLProjection(_database.Rewriting, Valued(expression)).ToList()
        );

        Assert.Equal(PostgresErrorCodes.ProgramLimitExceeded, failure.SqlState);
    }

    // No row computes them: they are in the branch no row takes.
    public static TheoryData<string> Unreached =>
        [
            .. new[]
            {
                SplitPart(Field("label"), Text("-"), Int("0")),
                SplitPart(Text("a-b"), Field("label"), Int("0")),
                Repeat(Field("label"), Int("-1")),
                Repeat(Text("ab"), Subtracted(Field("id"), Int("100"))),
                Pad("padStart", Text("ab"), RowInt(Largest), Text("0")),
            }.Select(value => If("string", Never, value, Text("-"))),
        ];

    [Theory]
    [MemberData(nameof(Unreached))]
    public void IndexOrCountOutOfRangeFailsNoRowThatDoesNotReachIt(string expression)
    {
        _ = Translation.Translated(_database, Valued(expression));
    }

    // The index is 0 and the count is below 0 in the first row only.
    [Fact]
    public void IndexOrCountOutOfRangeInARowTheConditionDropsFailsNothing()
    {
        foreach (
            string value in new[]
            {
                SplitPart(Field("label"), Text("-"), Subtracted(Field("id"), Int("1"))),
                Repeat(Field("label"), Subtracted(Field("id"), Int("2"))),
            }
        )
        {
            string first = Compare("equal", Field("id"), Int("1"));

            _ = Translation.Translated(
                _database,
                Valued(If("string", first, Text("-"), value))
            );
            _ = Assert.Throws<PostgresException>(() =>
                new PureQLProjection(_database.Rewriting, Valued(value)).ToList()
            );
        }
    }

    public static TheoryData<string> OfParameters =>
        [
            SplitPart(Field("label"), Param("dash", "string"), Param("two", "integer")),
            SplitPart(Param("text", "string"), Param("dash", "string"), Field("id")),
            SplitPart(Field("label"), Param("dash", "string"), Param("back", "integer")),
            SplitPart(Field("label"), Text("-"), Param("missing", "integer", true)),
            SplitPart(Field("label"), Param("none", "string", true), Int("1")),
            Repeat(Field("label"), Param("two", "integer")),
            Repeat(Param("text", "string"), Field("id")),
            Repeat(Field("label"), Param("missing", "integer", true)),
            Pad("padStart", Field("label"), Param("long", "integer"), Text("0")),
            Pad("padEnd", Field("label"), Param("missing", "integer", true), Text("0")),
            Pad("padEnd", Field("label"), Int("9"), Param("none", "string", true)),
            Pad("padEnd", Param("text", "string"), Field("id"), Param("text", "string")),
        ];

    [Theory]
    [MemberData(nameof(OfParameters))]
    public void FunctionOfParametersIsComputedByPostgreSqlAsInMemory(string expression)
    {
        Dictionary<string, IParameter> parameters = new()
        {
            ["two"] = new IntegerParameter(new Long(2)),
            ["back"] = new IntegerParameter(new Long(-2)),
            ["long"] = new IntegerParameter(new Long(2000)),
            ["dash"] = new StringParameter(new String("-")),
            ["text"] = new StringParameter(new String("a-😀-c")),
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

    // REVERSE has no shape the translator renders, and a function that reads no
    // row, which the translator computes in .NET, is not rewritten where it fails.
    public static TheoryData<string> Kept =>
        [
            "{\"operator\": \"reverse\", \"type\": {\"name\": \"string\"}, \"operand\": "
                + Field("label")
                + "}",
            If(
                "string",
                Never,
                SplitPart(Text("a-b"), Text("-"), Int("0")),
                Field("label")
            ),
            If("string", Never, Repeat(Text("ab"), Int("-1")), Field("label")),
        ];

    [Theory]
    [MemberData(nameof(Kept))]
    public void FunctionWithoutAnExactShapeRunsInMemory(string expression)
    {
        _ = Translation.Refused(_database, Valued(expression));
    }

    // PostgreSQL has no text of a surrogate without its pair.
    [Fact]
    public void FunctionOfASurrogateWithoutItsPairRunsInMemory()
    {
        Dictionary<string, IParameter> parameters = new()
        {
            ["half"] = new StringParameter(new String("\uD83D")),
        };
        string half = Param("half", "string");

        foreach (
            string value in new[]
            {
                SplitPart(Field("label"), half, Int("1")),
                Pad("padEnd", Field("label"), Field("id"), half),
                Repeat(half, Field("id")),
            }
        )
        {
            PureQLProjection actual = new(_database.Rewriting, Valued(value), parameters);
            PureQLProjection memory = new(
                PostgreSqlDatabase.InMemory,
                Valued(value),
                parameters
            );

            Assert.Equal(ResultText.Of(memory, true), ResultText.Of(actual, true));
            Assert.Equal(QueryExecution.InMemory, actual.Execution);
        }
    }
}
