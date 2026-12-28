using System.Linq.Expressions;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Rewriting;

// The shapes of substring, position with a start, trim, concatWith and the
// paddings, and the calls of them that have none.
public sealed class TextFunctionTests
{
    private static readonly string[] Blanks = [" ", "\t"];

    private static readonly string[] Pair = ["\uD83D", "\uDE00"];

    private static readonly string[] Zero = ["0"];

    private static readonly string[] Nothing = [""];

    private static readonly string[] Several = [" ", "ab"];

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
                "String.Concat(PureQLText.PadEnd(\"\", 5L, \"xy\").Substring(0, Math.Max((5 - v.Text.Length), 0)), v.Text)"
            },
            {
                v => PureQLText.PadEnd(v.Text, -5L, "xy"),
                "String.Concat(v.Text, PureQLText.PadEnd(\"\", -5L, \"xy\").Substring(0, Math.Max((0 - v.Text.Length), 0)))"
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
            v => PureQLText.Trim(v.Text, Several),
            v => PureQLText.Trim(v.Text, new[] { v.Other }),
            v => PureQLText.Trim(v.Text, new[] { Bound.Text }),
            v => PureQLText.Trim(v.Text, new[] { Bound.Text.Substring(9) }),
            v => PureQLText.Trim(v.Text, Pair),
            v => PureQLText.Trim(v.Text, v.Others),
            v => PureQLText.ConcatWith("-", v.Others),
            v => PureQLText.PadStart(v.Text, v.Number, "0"),
            v => PureQLText.PadStart(v.Text, 1001L, "0"),
            v => PureQLText.PadStart(v.Text, 5L / (Bound.Number - 3), "0"),
            v => PureQLText.PadEnd(v.Text, Bound.Missing!.Value, "0"),
            v => PureQLText.PadEnd(v.Text, 5L, v.Other),
            v => PureQLText.Repeat(v.Text, 2L),
            v => PureQLText.Reverse(v.Text),
            v => PureQLText.SplitPart(v.Text, ",", 2L),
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

        public long? Missing { get; init; }
    }
}
