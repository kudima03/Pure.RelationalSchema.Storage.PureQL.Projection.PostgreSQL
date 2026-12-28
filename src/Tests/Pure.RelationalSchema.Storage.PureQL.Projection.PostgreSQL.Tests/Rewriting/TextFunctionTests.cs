using System.Linq.Expressions;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Rewriting;

// The shapes of substring, position with a start, trim, concatWith, splitPart,
// repeat and the paddings, and the calls of them that have none.
public sealed class TextFunctionTests
{
    private static readonly string[] Blanks = [" ", "\t"];

    private static readonly string[] Pair = ["\uD83D", "\uDE00"];

    private static readonly string[] Halved = ["a\uD83D"];

    private static readonly string[] Zero = ["0"];

    private static readonly string[] Nothing = [""];

    private static readonly string[] Several = [" ", "ab", "", "ab"];

    private static readonly string[] Nested = ["a", "ab", "abc", "c"];

    private static readonly string[] Long = [new string('-', 1001)];

    private static readonly Holder Bound = new()
    {
        Text = "a\U0001F600",
        Emoji = "\U0001F600",
        Number = 3,
    };

    public static TheoryData<Expression<Func<Values, object>>, string> Rewritten =>
        new()
        {
            {
                v => PureQLText.Substring(v.Text, 2L),
                "v.Text.Substring(((int)Math.Clamp(2147483647L, 1L, 2L) - 1))"
            },
            {
                v => PureQLText.Substring(v.Text, v.Number, 3L),
                "v.Text.Substring(((int)Math.Clamp(2147483647L, 1L, v.Number) - 1), (int)Math.Clamp(2147483647L, 0L, 3L))"
            },
            {
                v => PureQLText.Position(v.Text, v.Other, 1L),
                "(object)(long)(v.Text.IndexOf(v.Other) + 1)"
            },
            {
                v => PureQLText.Position(v.Text, "-", 2L),
                "(object)(long)(v.Text.IndexOf(\"-\", ((int)Math.Clamp(2147483647L, 1L, 2L) - 1)) + 1)"
            },
            {
                v => PureQLText.Position(v.Text, "", 2L),
                "(object)((Math.Clamp(2147483647L, 1L, 2L) > (long)(v.Text.Length + 1)) ? 0L : (long)(v.Text.IndexOf(\"\", ((int)2L - 1)) + 1))"
            },
            {
                v => PureQLText.Position(v.Text, "-", v.Number),
                "(object)((Math.Clamp(2147483647L, 1L, v.Number) > (long)(v.Text.Length + 1)) ? 0L : (long)(v.Text.IndexOf(\"-\", ((int)v.Number - 1)) + 1))"
            },
            {
                v => PureQLText.Position("a\U0001F600", v.Other, 2L),
                "(object)((Math.Clamp(2147483647L, 1L, 2L) > (long)((int)PureQLText.Length(\"a\U0001F600\") + 1)) ? 0L : (long)(\"a\U0001F600\".IndexOf(v.Other, ((int)2L - 1)) + 1))"
            },
            {
                v => PureQLText.Trim(v.Text, new[] { " ", "", Bound.Emoji }),
                "v.Text.Trim(new[] { ' ', '\uD83D', '\uDE00' })"
            },
            {
                v => PureQLText.TrimStart(v.Text, Blanks),
                "v.Text.TrimStart(new[] { ' ', '\t' })"
            },
            { v => PureQLText.TrimEnd(v.Text, Zero), "v.Text.TrimEnd(new[] { '0' })" },
            { v => PureQLText.TrimEnd(v.Text, Nothing), "v.Text" },
            {
                v => PureQLText.ConcatWith(", ", new[] { v.Text, null, "x", v.Other }),
                "String.Concat(String.Concat(((v.Text == null) ? \"\" : String.Concat(\", \", v.Text)), String.Concat(\", \", \"x\")), ((v.Other == null) ? \"\" : String.Concat(\", \", v.Other))).Substring((int)PureQLText.Length(\", \"))"
            },
            {
                v =>
                    PureQLText.ConcatWith(
                        v.Other,
                        new[] { v.Text.Trim(), v.Number.ToString() }
                    ),
                "String.Concat(String.Concat(v.Other, v.Text.Trim()), String.Concat(v.Other, v.Number.ToString())).Substring(v.Other.Length)"
            },
            {
                v => PureQLText.ConcatWith("", new[] { v.Text, "x" }),
                "String.Concat((v.Text ?? \"\"), (\"x\" ?? \"\"))"
            },
            {
                v => PureQLText.ConcatWith(v.Text, new string[] { null!, null! }),
                "\"\".Substring(v.Text.Length)"
            },
            {
                v => PureQLText.ConcatWith(v.Text, Blanks),
                "String.Concat(String.Concat(v.Text, \" \"), String.Concat(v.Text, \"\t\")).Substring(v.Text.Length)"
            },
            {
                v => PureQLText.PadStart(v.Text, 5L, "xy"),
                "PostgreSqlText.Lpad(v.Text, Math.Max((int)Math.Clamp(5L, 0L, 2147483647L), v.Text.Length), \"xy\")"
            },
            {
                v => PureQLText.PadEnd("a\U0001F600", v.Number, v.Other),
                "PostgreSqlText.Rpad(\"a\U0001F600\", Math.Max((int)Math.Clamp(v.Number, 0L, 2147483647L), (int)PureQLText.Length(\"a\U0001F600\")), v.Other)"
            },
            {
                v => PureQLText.PadEnd(v.Text, 268435454L, "0"),
                "PostgreSqlText.Rpad(v.Text, Math.Max((int)Math.Clamp(268435454L, 0L, 2147483647L), v.Text.Length), \"0\")"
            },
            {
                v => PureQLText.SplitPart(v.Text, ",", v.Number),
                "PostgreSqlText.SplitPart(v.Text, \",\", (int)Math.Clamp(v.Number, -2147483647L, 2147483647L))"
            },
            {
                v => PureQLText.Repeat(v.Text, 2L),
                "String.Concat(v.Text.Repeat((int)Math.Clamp(2L, -1L, 2147483647L)))"
            },
            {
                v => PureQLText.TrimStart(v.Text, Several),
                "PostgreSqlRegex.RegexpReplace(v.Text, \"^(?:\\u0020|ab)+\", \"\")"
            },
            {
                v => PureQLText.TrimStart(v.Text, Nested),
                "PostgreSqlRegex.RegexpReplace(v.Text, \"^(?:a(?!b|bc)|ab(?!c)|abc|c)+\", \"\")"
            },
            {
                v => PureQLText.TrimEnd(v.Text, Nested),
                "PostgreSqlRegex.RegexpReplace(v.Text, \"(?:a|ab|abc|(?<!ab)c)+$\", \"\")"
            },
            {
                v => PureQLText.Trim(v.Text, new[] { Bound.Text }),
                "PostgreSqlRegex.RegexpReplace(PostgreSqlRegex.RegexpReplace(v.Text, \"^(?:a\\U0001f600)+\", \"\"), \"(?:a\\U0001f600)+$\", \"\")"
            },
            {
                v =>
                    PureQLText.ConcatWith(
                        "",
                        new[] { PureQLText.SplitPart(v.Text, ",", 1L), "x" }
                    ),
                "String.Concat((PostgreSqlText.SplitPart(v.Text, \",\", (int)Math.Clamp(1L, -2147483647L, 2147483647L)) ?? \"\"), (\"x\" ?? \"\"))"
            },
            {
                v =>
                    PureQLText.ConcatWith(
                        "-",
                        new[] { PureQLText.PadEnd(v.Text, 1L, "x"), "x" }
                    ),
                "String.Concat(String.Concat(\"-\", PostgreSqlText.Rpad(v.Text, Math.Max((int)Math.Clamp(1L, 0L, 2147483647L), v.Text.Length), \"x\")), String.Concat(\"-\", \"x\")).Substring((int)PureQLText.Length(\"-\"))"
            },
        };

    [Theory]
    [MemberData(nameof(Rewritten))]
    public void TextFunctionBecomesItsBclShape(
        Expression<Func<Values, object>> call,
        string shape
    )
    {
        Assert.Equal(shape, TreeText.Of(Rewriter.Rewritten(call.Body)));
    }

    public static TheoryData<Expression<Func<Values, object>>> Kept =>
        [
            v => PureQLText.Trim(v.Text, new[] { v.Other }),
            v => PureQLText.Trim(v.Text, new[] { Bound.Text.Substring(9) }),
            v => PureQLText.Trim(v.Text, Pair),
            v => PureQLText.TrimStart(v.Text, Halved),
            v => PureQLText.Trim(v.Text, v.Others),
            v => PureQLText.ConcatWith("-", v.Others),
            v => PureQLText.PadStart(v.Text, 268435455L, "0"),
            v => PureQLText.PadEnd(v.Text, 268435455L, v.Other),
            v => PureQLText.Repeat(v.Text, 268435455L),
            v => PureQLText.TrimEnd(v.Text, Long),
            v => PureQLText.Reverse(v.Text),
            v => PureQLText.Substring(Bound.Text, Bound.Number, 1L),
            v => PureQLText.Position(Bound.Text, "a", Bound.Number),
            v => PureQLText.ConcatWith("-", new[] { Bound.Text, "x" }),
            v => PureQLText.PadEnd(Bound.Text, 5L, "x"),
        ];

    [Theory]
    [MemberData(nameof(Kept))]
    public void TextFunctionWithoutAnExactShapeIsKept(
        Expression<Func<Values, object>> call
    )
    {
        Assert.Equal(TreeText.Of(call.Body), TreeText.Of(Rewriter.Rewritten(call.Body)));
    }

    public sealed record Values(string Text, string Other, long Number, string[] Others);

    private sealed class Holder
    {
        public string Text { get; init; } = string.Empty;

        public string Emoji { get; init; } = string.Empty;

        public long Number { get; init; }
    }
}
