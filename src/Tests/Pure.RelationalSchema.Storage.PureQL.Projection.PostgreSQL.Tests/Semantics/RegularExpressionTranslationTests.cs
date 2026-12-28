using System.Linq.Expressions;
using System.Text;
using Linq.Expressions.Translation.PostgreSql;
using Pure.Primitives.Number;
using Pure.RelationalSchema.Storage.PureQL.Projection.Parameters.Abstractions.Parameter;
using Pure.RelationalSchema.Storage.PureQL.Projection.Parameters.Parameter;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.RegexJson;
using String = Pure.Primitives.String.String;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// matchesRegex, extractRegex and replaceRegex over the words: in PostgreSQL
// with exactly the interpreter's result, for patterns written here, for every
// character, and for random patterns; or left in memory. Needs Docker.
public sealed class RegularExpressionTranslationTests(WordDatabase database)
    : IClassFixture<WordDatabase>
{
    // The patterns of one statement.
    private const int Together = 25;

    private readonly WordDatabase _database = database;

    public static TheoryData<string> Patterns =>
        [
            "",
            "a",
            "^",
            "$",
            "^$",
            "\\b",
            "\\B",
            "^\\B|\\b$",
            ".",
            "[^a]",
            "\\n",
            "a.*b",
            "b*",
            "b*?",
            "a{0}",
            "()",
            "b||",
            "a|x*",
            "\\w+",
            "\\s+",
            "[^0-9]",
            "\\D\\W\\S",
            "[\\d\\D]",
            "é|ß|\u212A",
            "[é-😁]",
            "[^é-😁]",
            "😀{2}|😀?a",
            "^[^@\\s]+@[^@\\s]+\\.[a-z]{2,}$",
            "@(.+)$",
            "^([A-Z]+)-([0-9]+)",
            "([^@]+)@(.+)@(.+)",
            "(.*)-(.*)",
            "(a*)(b*)(.*)",
            "<([^>]+)>",
            "<(.+?)>",
            "\"(.*?)\"",
            "<.+>",
            "(ab)+",
            "(a|b){2}",
            "(?:(-)|(a))b",
            "(a)?b",
            "\\b(?:and|line)\\b",
            "^(?:a|b)+?$",
            "(b+)$",
        ];

    [Theory]
    [MemberData(nameof(Patterns))]
    public void PatternMatchesInPostgreSqlAsInMemory(string pattern)
    {
        List<string> values =
        [
            Matches(Text(pattern)),
            Matches(Text(pattern), Rest),
            Extract(Text(pattern)),
            Replace(Text(pattern), Text("-")),
            Replace(Text(pattern), Text(@"\1$1\\&"), Rest),
            Replace(Text(pattern), Rest),
            .. Enumerable
                .Range(1, PureQLText.RegexGroups(pattern))
                .Select(group => Extract(Text(pattern), Group(group))),
        ];

        _ = _database.AssertSame(Valued(values), QueryExecution.Translated);
    }

    // What the pattern finds depends on the rule of the specification.
    [Theory]
    [InlineData("a?(?:ab)?")]
    [InlineData("a+?b*")]
    [InlineData("<.+?>[a-z]*")]
    [InlineData("a||b")]
    [InlineData("(?:|a)b?")]
    [InlineData("a{256}")]
    [InlineData("(?:a?)*b")]
    [InlineData("(?:b(?:a+?)?){2}")]
    public void PatternPostgreSqlMatchesOtherwiseRunsInMemory(string pattern)
    {
        _ = _database.AssertSame(Valued(Extract(Text(pattern))), QueryExecution.InMemory);
        _ = _database.AssertSame(
            Valued(Replace(Text(pattern), Text("-"))),
            QueryExecution.InMemory
        );
    }

    // The pattern and the group a parameter gives are known when the tree is
    // rewritten, so the same query runs in PostgreSQL for one and in memory
    // for another.
    [Theory]
    [InlineData("([a-z]+)-([a-z]+)", 2, true)]
    [InlineData("(.*?)-(.*)", 2, false)]
    public void PatternOfAParameterDecidesWhereTheQueryRuns(
        string pattern,
        int group,
        bool isTranslated
    )
    {
        string parameter = Parameter("pattern", "string");

        _ = _database.AssertSame(
            Valued(
                Matches(parameter),
                Extract(parameter, Parameter("group", "integer")),
                Replace(Text("a"), Parameter("replacement", "string"))
            ),
            isTranslated ? QueryExecution.Translated : QueryExecution.InMemory,
            new Dictionary<string, IParameter>
            {
                ["pattern"] = new StringParameter(new String(pattern)),
                ["group"] = new IntegerParameter(new Long(group)),
                ["replacement"] = new StringParameter(new String(@"\1\")),
            }
        );
    }

    [Theory]
    [InlineData("(a", 1)]
    [InlineData("a(?=b)", 1)]
    [InlineData("(a)", 2)]
    [InlineData("(a)", 0)]
    public void PatternOrGroupThatIsNoneFailsBeforeTheStatement(string pattern, int group)
    {
        _ = Assert.Throws<ArgumentException>(() =>
            _database.AssertSame(
                Valued(
                    Extract(Parameter("pattern", "string"), Parameter("group", "integer"))
                ),
                QueryExecution.Translated,
                new Dictionary<string, IParameter>
                {
                    ["pattern"] = new StringParameter(new String(pattern)),
                    ["group"] = new IntegerParameter(new Long(group)),
                }
            )
        );
    }

    // Every character of ASCII and some beyond it, as itself, in a class, as
    // either end of a range and out of a class.
    [Fact]
    public void EveryCharacterStandsForItself()
    {
        IEnumerable<string> characters = Enumerable
            .Range(1, 0x7F)
            .Where(character => character != '\n')
            .Append('\u0085')
            .Append('é')
            .Append('\uFFFF')
            .Append(0x1F600)
            .Append(0x10FFFF)
            .Select(char.ConvertFromUtf32);

        AssertSameForAll(
            characters.SelectMany(character =>
            {
                string alone = @"\()[]{}*+?|^$.".Contains(character)
                    ? @"\" + character
                    : character;
                string member = @"\[]^-".Contains(character)
                    ? @"\" + character
                    : character;

                return new[]
                {
                    Matches(Text($"^{alone}$")),
                    Matches(Text($"^[{member}]$")),
                    Matches(Text($"^[^{member}]$")),
                    Matches(Text($"^[{member}a]b?$")),
                    Matches(Text($"^[\u0001-{member}]$")),
                    Matches(Text($"^[{member}-\U0010FFFF]$")),
                };
            })
        );
    }

    // Random patterns of everything the dialect has: each function where it is
    // rewritten, for every pattern that is, and most are.
    [Fact]
    public void RandomPatternMatchesInPostgreSqlAsInMemory()
    {
        Random random = new(2026);
        List<string> values = [];
        int patterns = 0;

        while (patterns < 400)
        {
            string pattern = Pattern(random, 2);

            if (pattern.Length > 40)
            {
                continue;
            }

            patterns++;

            if (IsRewritten(row => PureQLText.MatchesRegex(row, pattern)))
            {
                values.Add(Matches(Text(pattern)));
            }

            if (IsRewritten(row => PureQLText.ExtractRegex(row, pattern)))
            {
                values.Add(Extract(Text(pattern)));
                values.Add(Replace(Text(pattern), Text("-")));
            }

            foreach (int group in Enumerable.Range(1, PureQLText.RegexGroups(pattern)))
            {
                if (IsRewritten(row => PureQLText.ExtractRegex(row, pattern, group)))
                {
                    values.Add(Extract(Text(pattern), Group(group)));
                }
            }
        }

        Assert.True(values.Count > 2 * patterns, $"{values.Count} of {patterns}");
        AssertSameForAll(values);
    }

    private static string Rest =>
        $$"""{"operator": "substring", "type": {"name": "string", "nullable": true}, "operand": {{Word}}, "start": {{Group(2)}} }""";

    private void AssertSameForAll(IEnumerable<string> values)
    {
        foreach (string[] together in values.Chunk(Together))
        {
            _ = _database.AssertSame(Valued(together), QueryExecution.Translated);
        }
    }

    private static bool IsRewritten(Expression<Func<string, object?>> call)
    {
        return TreeText
            .Of(Rewriter.Rewritten(call.Body))
            .Contains(nameof(PostgreSqlRegex), StringComparison.Ordinal);
    }

    private static string Pattern(Random random, int depth)
    {
        StringBuilder pattern = new();

        for (int part = random.Next(0, 5); part > 0; part--)
        {
            int kind = random.Next(depth == 0 ? 7 : 10);

            if (kind == 0)
            {
                _ = pattern.Append(One(random, ["^", "$", "\\b", "\\B"]));
                continue;
            }

            _ = pattern
                .Append(
                    kind < 7
                        ? One(
                            random,
                            [
                                "a",
                                "b",
                                "c",
                                "-",
                                ".",
                                "é",
                                "😀",
                                "[ab]",
                                "[^a]",
                                "\\w",
                                "\\W",
                                "\\d",
                                "\\s",
                                "\\n",
                            ]
                        )
                        : (random.Next(2) == 0 ? "(" : "(?:")
                            + Pattern(random, depth - 1)
                            + (kind == 9 ? "|" + Pattern(random, depth - 1) : "")
                            + ")"
                )
                .Append(
                    One(
                        random,
                        ["", "", "", "*", "+", "?", "{2}", "{1,2}", "{0}", "{2,}"]
                    )
                );

            if ("*+?}".Contains(pattern[^1]) && random.Next(3) == 0)
            {
                _ = pattern.Append('?');
            }
        }

        return pattern.ToString();
    }

    private static string One(Random random, IReadOnlyList<string> choices)
    {
        return choices[random.Next(choices.Count)];
    }
}
