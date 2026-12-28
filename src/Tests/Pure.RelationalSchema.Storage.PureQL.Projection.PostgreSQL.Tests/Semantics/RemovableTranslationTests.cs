using Pure.RelationalSchema.Storage.PureQL.Projection.Parameters.Parameter;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.TextJson;
using IParameter = Pure.RelationalSchema.Storage.PureQL.Projection.Parameters.Abstractions.Parameter.IParameter;
using String = Pure.Primitives.String.String;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// trim, trimStart and trimEnd of removables of several code points, one of
// which starts or ends with another, over text with characters a pattern gives
// a meaning, outside the Basic Multilingual Plane and with combining marks:
// at each step the longest removable goes, as in memory. Needs Docker.
public sealed class RemovableTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private static readonly string[] Trimming = ["trim", "trimStart", "trimEnd"];

    // A text and the removables, separated by spaces.
    private static readonly (string Text, string Removables)[] Cases =
    [
        ("10:00:00", ":00"),
        ("00:00:10", "00:"),
        ("12.50EUR", "EUR 0 ."),
        ("abab", "a ab"),
        ("ababa", "ab ba"),
        ("abc", "a ab bc"),
        ("cba", "a ba cb"),
        ("aaaab", "aaa aa"),
        ("baaaa", "aaa aa"),
        ("abcabcab", "abc ab a b"),
        ("xabxabx", "x xab abx"),
        ("😀a😀😀", "😀😀 a"),
        ("😀b😁", "😀b 😁"),
        ("e\\u0301xe\\u0301", "e\\u0301"),
        ("e\\u0301xe\\u0301", "e e\\u0301"),
        ("\\u00E9x", "e\\u0301"),
        (".*a.*", ".*"),
        ("^$|a|$^", "^$| |$^"),
        ("[a](?:b)[a]", "[a] (?:b)"),
        ("\\\\da\\\\d", "\\\\d"),
        ("{1}a{1}", "{1}"),
        ("\\n\\na\\n\\n", "\\n\\n"),
        ("a\\nab\\n", "ab a"),
        ("ABab", "ab"),
        ("abab", "ab"),
        ("", "ab"),
        ("ab", "abc"),
        ("'ab'", "'a b'"),
    ];

    private readonly PostgreSqlDatabase _database = database;

    public static TheoryData<string> Trims =>
        [
            .. Trimming.SelectMany(name =>
                Cases
                    .Select(item =>
                        Trim(
                            name,
                            Row(item.Text),
                            [.. item.Removables.Split(' ').Select(text => Text(text))]
                        )
                    )
                    .Concat([
                        Trim(name, Row(" a  "), Text("  "), Text(" "), Text("")),
                        Trim(name, Field("label"), Text("a-"), Text("-b"), Text("pp")),
                        Trim(name, Field("grp"), Text("ab"), Text("a")),
                        Trim(name, Trim(name, Row("abcba"), Text("ab")), Text("ba")),
                    ])
            ),
        ];

    [Theory]
    [MemberData(nameof(Trims))]
    public void TrimOfStringsIsComputedByPostgreSqlAsInMemory(string expression)
    {
        _ = Translation.Translated(_database, Valued(expression));
    }

    [Fact]
    public void TrimOfAParameterIsComputedByPostgreSqlAsInMemory()
    {
        Dictionary<string, IParameter> parameters = new()
        {
            ["s"] = new StringParameter(new String("ple")),
        };
        string expression = Trim(
            "trimEnd",
            Field("label"),
            Param("s", "string"),
            Text("e")
        );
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
        Assert.Equal(QueryExecution.Translated, translated.Execution);
    }

    // A removable a row computes, and more than a pattern is written of.
    public static TheoryData<string> Kept =>
        [
            Trim("trim", Field("label"), Row("a")),
            Trim("trimEnd", Field("label"), Text("ab"), Field("label")),
            Trim("trimStart", Field("label"), Text(new string('a', 6001))),
        ];

    [Theory]
    [MemberData(nameof(Kept))]
    public void TrimWithoutAnExactShapeRunsInMemory(string expression)
    {
        _ = Translation.Refused(_database, Valued(expression));
    }
}
