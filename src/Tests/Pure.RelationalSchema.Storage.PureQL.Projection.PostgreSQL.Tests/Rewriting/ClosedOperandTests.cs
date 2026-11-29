using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Rewriting;

// What reads no row the translator computes in .NET before it writes the
// statement, with .NET's meaning of it: a function of such operands stays
// the interpreter's, the remainder of two such integers becomes the
// interpreter's, and the order of code points, which the interpreter names
// StringComparer.Ordinal and string.CompareOrdinal, is the translator's
// PostgreSqlCollation.C.
public sealed class ClosedOperandTests
{
    private static readonly IQueryable<string> Texts = Array
        .Empty<string>()
        .AsQueryable();

    private static readonly Holder Bound = new()
    {
        Text = "a\U0001F600b",
        Number = long.MinValue,
    };

    public static TheoryData<Expression<Func<string, object>>> OfClosedOperands =>
        [
            text => PureQLText.Length(Bound.Text),
            text => PureQLText.Position(Bound.Text, "b"),
            text => PureQLText.Replace(Bound.Text, "b", "c"),
            text => PureQLConversions.AsString(Bound.Number),
            text => PureQLMath.Modulo(1.5m, 0.5m),
            text => PureQLMath.Round(Bound.Number, -1L, MidpointRounding.ToEven),
            text => PureQLMath.Truncate(1.25m, 1L),
            text => PureQLTime.Quarter(new DateOnly(2024, 2, 29)),
            text => PureQLText.Length(PureQLText.Replace(Bound.Text, "b", "c")),
        ];

    [Theory]
    [MemberData(nameof(OfClosedOperands))]
    public void FunctionOfClosedOperandsIsKept(Expression<Func<string, object>> call)
    {
        Assert.Equal(TreeText.Of(call.Body), TreeText.Of(Rewriter.Rewritten(call.Body)));
    }

    // A row, a query and whatever holds a lambda are not the translator's to
    // compute.
    public static TheoryData<Expression<Func<string, object>>> OfARow =>
        [
            text => PureQLText.Length(text),
            text => PureQLText.Position(Bound.Text, text),
            text => PureQLText.Length(Texts.First()),
            text => PureQLText.Length(Texts.Select(other => other).First()),
            text => PureQLText.Length(string.Concat(Bound.Text.Select(letter => letter))),
        ];

    [Theory]
    [MemberData(nameof(OfARow))]
    public void FunctionOfARowOrAQueryIsRewritten(Expression<Func<string, object>> call)
    {
        Assert.DoesNotContain(
            "PureQLText.",
            TreeText.Of(Rewriter.Rewritten(call.Body)),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void RemainderOfClosedIntegersIsTheInterpreters()
    {
        Expression<Func<long, long>> tree = n => Bound.Number % -1L;

        BinaryExpression rewritten = Assert.IsType<BinaryExpression>(
            Rewriter.Rewritten(tree.Body),
            exactMatch: false
        );

        Assert.Equal(typeof(PureQLMath), rewritten.Method?.DeclaringType);
        Assert.Equal(0L, Expression.Lambda<Func<long>>(rewritten).Compile()());
    }

    [Fact]
    public void RemainderOfClosedNullableIntegersIsTheInterpreters()
    {
        Expression<Func<long, long?>> tree = n => Bound.Missing % Bound.Number;

        BinaryExpression rewritten = Assert.IsType<BinaryExpression>(
            Rewriter.Rewritten(tree.Body),
            exactMatch: false
        );

        Assert.Equal(typeof(PureQLMath), rewritten.Method?.DeclaringType);
        Assert.Null(Expression.Lambda<Func<long?>>(rewritten).Compile()());
    }

    [Fact]
    public void RemainderOfARowIsLeftToPostgreSql()
    {
        Expression<Func<long, long>> tree = n => n % -1L;

        Assert.Same(tree.Body, Rewriter.Rewritten(tree.Body));
    }

    [Fact]
    public void RemainderOfOtherNumbersIsLeftAsItIs()
    {
        Expression<Func<long, int>> integers = n => Bound.Small % 3;
        Expression<Func<long, decimal>> decimals = n => Bound.Price % 0.5m;

        Assert.Same(integers.Body, Rewriter.Rewritten(integers.Body));
        Assert.Same(decimals.Body, Rewriter.Rewritten(decimals.Body));
    }

    [Fact]
    public void OrdinalComparerOfATreeIsTheCollationOfCodePoints()
    {
        Expression comparer = Expression.Constant(
            StringComparer.Ordinal,
            typeof(IComparer<string>)
        );

        ConstantExpression rewritten = Assert.IsType<ConstantExpression>(
            Rewriter.Rewritten(comparer),
            exactMatch: false
        );

        Assert.Same(PostgreSqlCollation.C, rewritten.Value);
        Assert.Equal(typeof(IComparer<string>), rewritten.Type);
    }

    [Fact]
    public void ComparerTheCollationCannotStandForIsKept()
    {
        Expression typed = Expression.Constant(
            StringComparer.Ordinal,
            typeof(StringComparer)
        );
        Expression cultured = Expression.Constant(
            StringComparer.InvariantCulture,
            typeof(IComparer<string>)
        );

        Assert.Same(typed, Rewriter.Rewritten(typed));
        Assert.Same(cultured, Rewriter.Rewritten(cultured));
    }

    // U+FF5A (fullwidth z) is before U+1F600 (an emoji, two UTF-16 code
    // units from U+D83D) by code point and after it by UTF-16 code unit.
    [Fact]
    public void OrdinalComparisonOfATreeIsByCodePoint()
    {
        Expression<Func<string, string, bool>> less = (left, right) =>
            string.CompareOrdinal(left, right) < 0;

        BinaryExpression rewritten = Assert.IsType<BinaryExpression>(
            Rewriter.Rewritten(less.Body),
            exactMatch: false
        );
        MethodCallExpression compared = Assert.IsType<MethodCallExpression>(
            rewritten.Left,
            exactMatch: false
        );

        Assert.Same(
            PostgreSqlCollation.C,
            Assert.IsType<ConstantExpression>(compared.Object, exactMatch: false).Value
        );
        Assert.False(less.Compile()("\uFF5A", "\U0001F600"));
        Assert.True(
            Expression
                .Lambda<Func<string, string, bool>>(rewritten, less.Parameters)
                .Compile()("\uFF5A", "\U0001F600")
        );
    }

    private sealed class Holder
    {
        public string Text { get; init; } = string.Empty;

        public long Number { get; init; }

        public long? Missing { get; init; }

        public int Small { get; init; }

        public decimal Price { get; init; }
    }
}
