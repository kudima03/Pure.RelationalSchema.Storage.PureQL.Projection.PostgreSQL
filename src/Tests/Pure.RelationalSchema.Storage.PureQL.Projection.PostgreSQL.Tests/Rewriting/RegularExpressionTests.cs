using System.Linq.Expressions;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Rewriting;

// The patterns PostgreSQL is given for matchesRegex, extractRegex and
// replaceRegex, and those it is not, for which the call is kept.
public sealed class RegularExpressionTests
{
    private const string Pair = "\uD83D\uDE00";

    // A pattern as it is matched: every quantifier greedy, no group captures.
    [Theory]
    [InlineData("", "")]
    [InlineData("abc", "abc")]
    [InlineData("^abc$", "^abc$")]
    [InlineData("a.c", @"a[^\n]c")]
    [InlineData(
        "^[^@\\s]+@[^@\\s]+\\.[a-z]{2,}$",
        @"^[^\t-\r @]+@[^\t-\r @]+\.[a-z]{2,}$"
    )]
    [InlineData("\\d\\w\\s", @"[0-9][0-9A-Z_a-z][\t-\r ]")]
    [InlineData("\\D\\W\\S", @"[^0-9][^0-9A-Z_a-z][^\t-\r ]")]
    [InlineData("[\\d\\D]", ".")]
    [InlineData("[^\\D]", "[0-9]")]
    [InlineData("[-ac-]", @"[\-ac]")]
    [InlineData("[ab]", "[ab]")]
    [InlineData("[^\\]\\[\\\\\\^\\-]", @"[^\-\[-\^]")]
    [InlineData("[ -~]", "[ -~]")]
    [InlineData("\\t\\n\\r[\\t\\n\\r]", @"\t\n\r[\t\n\r]")]
    [InlineData("\u0001\u007F[\u0001-\u001F]", @"\u0001\u007f[\u0001-\u001f]")]
    [InlineData(
        "\\.\\*\\+\\?\\(\\)\\[\\]\\{\\}\\|\\^\\$\\\\\\/",
        @"\.\*\+\?\(\)\[\]\{\}\|\^\$\\/"
    )]
    [InlineData("a-b#c\"d'e", "a-b#c\"d'e")]
    [InlineData(
        Pair + "[" + Pair + "-\uD83D\uDE02]",
        Pair + "[" + Pair + "-\uD83D\uDE02]"
    )]
    [InlineData("[^" + Pair + "]", "[^" + Pair + "]")]
    [InlineData("\\bword\\b\\B", @"\yword\y\Y")]
    [InlineData("a*?b+?c??d{2,3}?e{2}f{2,}", "a*b+c?d{2,3}e{2}f{2,}")]
    [InlineData("cat|dog|", "cat|dog|")]
    [InlineData("(cat|dog)s", "(?:cat|dog)s")]
    [InlineData("(ab)+(?:cd)?(e)*", "(?:ab)+(?:cd)?e*")]
    [InlineData("((a|b))+", "(?:a|b)+")]
    [InlineData("()a(?:)", "a")]
    [InlineData("(a*)?b{0}(?:){1}", "(?:a*)?b{0}(?:){1}")]
    [InlineData("a|ab", "a|ab")]
    [InlineData("^[a-z]{1,64}@[a-z]{1,255}$", "^[a-z]{1,64}@[a-z]{1,255}$")]
    public void PatternIsMatchedByPostgreSql(string pattern, string written)
    {
        Expression<Func<Row, object>> call = row =>
            PureQLText.MatchesRegex(row.Text, pattern);

        Assert.Equal(
            $"(object)PostgreSqlRegex.RegexpLike(row.Text, \"{written}\")",
            Rewritten(call)
        );
    }

    // The longest match, the shortest one, or a pattern with one of them only.
    [Theory]
    [InlineData("[0-9]+", "[0-9]+")]
    [InlineData("@(.+)$", @"@[^\n]+$")]
    [InlineData("a*[ab]*c?", "a*[ab]*c?")]
    [InlineData("a{2,3}?$", "a{2,3}$")]
    [InlineData("ab|a", "ab|a")]
    [InlineData("cat|dog|", "cat|dog|")]
    [InlineData("\\b(?:cat|dog)\\b", @"\y(?:cat|dog)\y")]
    [InlineData("a+?", "(?:a+){1,1}?")]
    [InlineData("a|ab", "(?:a|ab){1,1}?")]
    [InlineData("<.+?>", @"(?:<[^\n]+>){1,1}?")]
    [InlineData("a|ab$", "(?:a|ab$){1,1}?")]
    [InlineData("a?(?:ab)?", "", false)]
    [InlineData("a+?b*", "", false)]
    [InlineData("<.+?>[0-9]*", "", false)]
    [InlineData("(?:|a)b?", "", false)]
    public void PatternIsExtractedWhereItsMatchIsTheOnePostgreSqlFinds(
        string pattern,
        string written,
        bool isRewritten = true
    )
    {
        Expression<Func<Row, object?>> extract = row =>
            PureQLText.ExtractRegex(row.Text, pattern);
        Expression<Func<Row, object>> replace = row =>
            PureQLText.ReplaceRegex(row.Text, pattern, "-");

        Assert.Equal(
            isRewritten
                ? $"PostgreSqlRegex.RegexpSubstr(row.Text, \"{written}\")"
                : TreeText.Of(extract.Body),
            Rewritten(extract)
        );
        Assert.Equal(
            isRewritten
                ? $"PostgreSqlRegex.RegexpReplace(row.Text, \"{written}\", \"-\")"
                : TreeText.Of(replace.Body),
            Rewritten(replace)
        );
    }

    [Theory]
    [InlineData("@(.+)$", 1, @"@([^\n]+)$")]
    [InlineData("^([A-Z]+)-([0-9]+)", 2, "^[A-Z]+-([0-9]+)")]
    [InlineData("((a)(?:b(c)))", 1, "(abc)")]
    [InlineData("((a)(?:b(c)))", 3, "ab(c)")]
    [InlineData("(.*)-(.*)", 1, @"([^\n]*)-[^\n]*")]
    [InlineData("(a*)(b{2}?)(a*)", 3, "a*b{2}(a*)")]
    [InlineData("(a)|b", 1, "(a)|b")]
    [InlineData("(a|b|c)+", 1, "(a|b|c)+")]
    [InlineData("(?:([a-z])[0-9])+", 1, "(?:([a-z])[0-9])+")]
    [InlineData("(?:x(a|b))?y", 1, "(?:x(a|b))?y")]
    [InlineData("\"(.*?)\"", 1, "(?:\"([^\\n]*)\"){1,1}?")]
    public void GroupIsTheOneThatCaptures(string pattern, long group, string written)
    {
        Expression<Func<Row, object?>> call = row =>
            PureQLText.ExtractRegex(row.Text, pattern, group);

        Assert.Equal(
            $"PostgreSqlRegex.RegexpSubstr(row.Text, \"{written}\", 1)",
            Rewritten(call)
        );
    }

    // The match is the same, and what the group holds may differ: it depends
    // on how the match is divided, or on an earlier repetition.
    [Theory]
    [InlineData("(.*?)-(.*)", 1)]
    [InlineData("(a|ab)(b?)$", 2)]
    [InlineData("(?:(a)|b)+", 1)]
    [InlineData("(?:(a)?b)+", 1)]
    [InlineData("(?:(?:x|(a))c)+", 1)]
    [InlineData("(a){0}b", 1)]
    [InlineData("(a*)?b", 1)]
    [InlineData("(a{1,2}){2}", 1)]
    [InlineData("(a)", 0)]
    [InlineData("(a)", 2)]
    [InlineData("(a)", 4294967297)]
    public void GroupWhoseTextMayDifferIsKept(string pattern, long group)
    {
        Expression<Func<Row, object?>> call = row =>
            PureQLText.ExtractRegex(row.Text, pattern, group);

        Assert.Equal(TreeText.Of(call.Body), Rewritten(call));
    }

    public static TheoryData<string> Unread =>
        [
            // Not of the dialect.
            "a(?=b)",
            "(a",
            // More repetitions than PostgreSQL counts.
            "a{256}",
            "a{0,256}",
            "a{300,}",
            // Too large, or too many positions.
            "(?:[ab]{250}c){2}",
            string.Concat(Enumerable.Repeat("(?:a|\\b)", 9)) + "x",
            "a{100}\\b[ab]{250}",
            new string('(', 1001) + "a" + new string(')', 1001),
            // What a text in PostgreSQL never holds.
            "\0",
            "[^\\d\\D]",
            // A part that may be empty, repeated.
            "(?:a?)*",
            "(?:[bc]{1,3}|)+a",
            "(\\b|a){2}",
            // A repetition of more than a character in what is repeated.
            "(?:b(?:a+?)?){2}",
            "(?:b(?:a|ac)?){2,}",
            "(?:a(?:bc)*)+",
            // An alternative that may be left for another one there.
            "(?:a|ab)+",
            "(?:[a-c]b|c)+",
            "(?:a(?:a.{2,}?b|b))+",
            "(?:-(?:\\ba|b))+",
        ];

    [Theory]
    [MemberData(nameof(Unread))]
    public void PatternPostgreSqlIsNotGivenIsKept(string pattern)
    {
        AssertKept(pattern);
    }

    // The names of tests hold no surrogate without its pair.
    [Fact]
    public void PatternOfASurrogateWithoutItsPairIsKept()
    {
        AssertKept("\uD83D");
        AssertKept("[\uDE00]");
        AssertKept("a|\uDE00\uD83D");
    }

    private static void AssertKept(string pattern)
    {
        Expression<Func<Row, object?>>[] calls =
        [
            row => PureQLText.MatchesRegex(row.Text, pattern),
            row => PureQLText.ExtractRegex(row.Text, pattern),
            row => PureQLText.ReplaceRegex(row.Text, pattern, "-"),
        ];

        Assert.All(calls, call => Assert.Equal(TreeText.Of(call.Body), Rewritten(call)));
    }

    // A pattern whose automaton takes many steps to look at is matched, and
    // neither extracted nor replaced.
    [Fact]
    public void PatternWithTooManyRunsIsMatchedOnly()
    {
        string pattern = "[ab]*a[ab]{14}c?";
        Expression<Func<Row, object?>> extract = row =>
            PureQLText.ExtractRegex(row.Text, pattern);
        Expression<Func<Row, object?>> matches = row =>
            PureQLText.MatchesRegex(row.Text, pattern);

        Assert.Equal(TreeText.Of(extract.Body), Rewritten(extract));
        Assert.Contains("RegexpLike", Rewritten(matches), StringComparison.Ordinal);
    }

    public static TheoryData<Expression<Func<Row, object?>>, string> Replacements =>
        new()
        {
            {
                row => PureQLText.ReplaceRegex(row.Text, "a", "$1&"),
                "PostgreSqlRegex.RegexpReplace(row.Text, \"a\", \"$1&\")"
            },
            {
                row => PureQLText.ReplaceRegex(row.Text, "a", "\\1"),
                "PostgreSqlRegex.RegexpReplace(row.Text, \"a\", \"\\1\".Replace(\"\\\", \"\\\\\"))"
            },
            {
                row => PureQLText.ReplaceRegex(row.Text, "a", row.Other),
                "PostgreSqlRegex.RegexpReplace(row.Text, \"a\", row.Other.Replace(\"\\\", \"\\\\\"))"
            },
            {
                row => PureQLText.ReplaceRegex(row.Text, "a", Pair),
                $"PostgreSqlRegex.RegexpReplace(row.Text, \"a\", \"{Pair}\")"
            },
            {
                row => PureQLText.ReplaceRegex(row.Text, "a", "\uD83D"),
                "PureQLText.ReplaceRegex(row.Text, \"a\", \"\uD83D\")"
            },
            {
                row => PureQLText.ReplaceRegex(row.Text, "a", "\0"),
                "PureQLText.ReplaceRegex(row.Text, \"a\", \"\0\")"
            },
            {
                row => PureQLText.ReplaceRegex("\uDE00", "a", row.Other),
                "PureQLText.ReplaceRegex(\"\uDE00\", \"a\", row.Other)"
            },
            {
                row => PureQLText.ReplaceRegex(row.Text, row.Other, "-"),
                "PureQLText.ReplaceRegex(row.Text, row.Other, \"-\")"
            },
            {
                row => PureQLText.ExtractRegex(row.Text, "(a)", row.Number),
                "PureQLText.ExtractRegex(row.Text, \"(a)\", row.Number)"
            },
        };

    [Theory]
    [MemberData(nameof(Replacements))]
    public void ReplacementIsLiteralText(
        Expression<Func<Row, object?>> call,
        string written
    )
    {
        Assert.Equal(written, Rewritten(call));
    }

    // PostgreSQL computes an aggregate of a pattern for every row, also those
    // that do not evaluate it, and it fails for none.
    [Fact]
    public void RegularExpressionFailsForNoRow()
    {
        Expression<Func<Row, object?>> call = row =>
            PureQLText.ReplaceRegex(row.Text, "a", "-");

        Assert.False(Fallible.Is(Rewriter.Rewritten(call.Body)));
        Assert.True(Fallible.Is(call.Body));
    }

    private static string Rewritten(LambdaExpression call)
    {
        return TreeText.Of(Rewriter.Rewritten(call.Body));
    }

    public sealed record Row(string Text, string Other, long Number);
}
