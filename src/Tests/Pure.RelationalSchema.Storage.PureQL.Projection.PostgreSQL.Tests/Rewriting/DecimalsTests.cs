using System.Linq.Expressions;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Rewriting;

// The decimal arithmetic of a tree (Decimals): what is rounded by a marker, what
// cannot have more digits than a decimal and is not (Precision), and what the
// translator computes itself.
public sealed class DecimalsTests
{
    private static readonly Bounds Bound = new(1.5m, 7m);

    public static TheoryData<Expression<Func<Values, object?>>, string> Operations =>
        new()
        {
            { v => v.Left + v.Right, "PostgreSqlNumeric.Round((v.Left + v.Right))" },
            { v => v.Left - 1m, "PostgreSqlNumeric.Round((v.Left - 1m))" },
            { v => v.Left * v.Right, "PostgreSqlNumeric.Round((v.Left * v.Right))" },
            { v => v.Left / v.Right, "PostgreSqlNumeric.Divide(v.Left, v.Right)" },
            { v => v.Left % v.Right, "(v.Left % v.Right)" },
            {
                v => v.Left + v.Right + 1m,
                "PostgreSqlNumeric.Round((PostgreSqlNumeric.Round((v.Left + v.Right)) + 1m))"
            },
            { v => v.Maybe / 3m, "PostgreSqlNumeric.Divide(v.Maybe, (decimal?)3m)" },
            // The inverse of 100 and of 4 is a decimal of a few places, that of 3
            // is none, and that of 2^40 has too many.
            { v => v.Left / 100m, "PostgreSqlNumeric.Round((v.Left * 0.01m))" },
            { v => v.Left / 4m, "PostgreSqlNumeric.Round((v.Left * 0.25m))" },
            { v => v.Left / 0m, "PostgreSqlNumeric.Divide(v.Left, 0m)" },
            {
                v => v.Left / 1099511627776m,
                "PostgreSqlNumeric.Divide(v.Left, 1099511627776m)"
            },
            { v => v.Integer / 4m, "((decimal)v.Integer * 0.25m)" },
            // 19 digits and 9 are 28.
            { v => v.Integer * 123456789m, "((decimal)v.Integer * 123456789m)" },
            {
                v => v.Integer * 1234567890m,
                "PostgreSqlNumeric.Round(((decimal)v.Integer * 1234567890m))"
            },
            { v => v.Integer + 0.12345678m, "((decimal)v.Integer + 0.12345678m)" },
            {
                v => v.Integer + 0.123456789m,
                "PostgreSqlNumeric.Round(((decimal)v.Integer + 0.123456789m))"
            },
            {
                v => (v.Integer * 1.5m) - v.Integer,
                "(((decimal)v.Integer * 1.5m) - (decimal)v.Integer)"
            },
            {
                v => Bound.Short * v.Integer,
                "(DecimalsTests.Bound.Short * (decimal)v.Integer)"
            },
            {
                v => v.Integer / (v.Integer + 1m),
                "PostgreSqlNumeric.Divide((decimal)v.Integer, ((decimal)v.Integer + 1m))"
            },
            // Computed by the interpreter's own function.
            { v => Bound.Short / Bound.Seven, "PureQLMath.Divide" },
            { v => Bound.Short + Bound.Seven, "PureQLMath.Add" },
            { v => Bound.Short - Bound.Seven, "PureQLMath.Subtract" },
            { v => Bound.Short * Bound.Seven, "PureQLMath.Multiply" },
        };

    [Theory]
    [MemberData(nameof(Operations))]
    public void OperationIsRoundedWhereItMayHaveMoreDigits(
        Expression<Func<Values, object?>> value,
        string shape
    )
    {
        Expression rewritten = Rewriter.Rewritten(((UnaryExpression)value.Body).Operand);

        Assert.Equal(
            shape,
            rewritten is BinaryExpression { Method.DeclaringType: Type owner } folded
            && owner == typeof(PureQLMath)
                ? $"{nameof(PureQLMath)}.{folded.Method.Name}"
                : TreeText.Of(rewritten)
        );
    }

    [Fact]
    public void OperationThatReadsNoRowIsComputedAsTheInterpreterDoes()
    {
        Bounds limits = new(9999999999999999999999999999m, 0.5m);
        Expression<Func<decimal>> third = () => Bound.Short / Bound.Seven;
        Expression<Func<decimal>> beyond = () => limits.Short + limits.Seven;

        Assert.Equal(
            PureQLMath.Divide(1.5m, 7m),
            Expression.Lambda<Func<decimal>>(Rewriter.Rewritten(third.Body)).Compile()()
        );
        _ = Assert.Throws<OverflowException>(() =>
            Expression.Lambda<Func<decimal>>(Rewriter.Rewritten(beyond.Body)).Compile()()
        );
    }

    // round(value, -2) and round(value / 100): the quotient by a power of ten is
    // rounded once, to the integer, and the microseconds of seconds are cast
    // whatever digits the product has.
    [Fact]
    public void QuotientRoundedToAnIntegerIsNotRoundedBefore()
    {
        Expression<Func<Values, decimal>> hundreds = v =>
            Math.Round(v.Left / 100m, MidpointRounding.AwayFromZero);
        Expression<Func<Values, long>> microseconds = v =>
            (long)Math.Round(v.Left * 1000000m, MidpointRounding.AwayFromZero);
        Expression<Func<Values, decimal>> thirds = v =>
            Math.Round(v.Left / 3m, MidpointRounding.AwayFromZero);
        Expression<Func<Values, decimal>> any = v =>
            Math.Round(v.Left / v.Right, MidpointRounding.AwayFromZero);

        Assert.Equal(
            "Math.Round((v.Left * 0.01m), MidpointRounding.AwayFromZero)",
            TreeText.Of(Rewriter.Rewritten(hundreds.Body))
        );
        Assert.Equal(
            "(long)Math.Round((v.Left * 1000000m), MidpointRounding.AwayFromZero)",
            TreeText.Of(Rewriter.Rewritten(microseconds.Body))
        );
        Assert.Equal(
            "Math.Round(PostgreSqlNumeric.Divide(v.Left, 3m), MidpointRounding.AwayFromZero)",
            TreeText.Of(Rewriter.Rewritten(thirds.Body))
        );
        Assert.Equal(
            "Math.Round(PostgreSqlNumeric.Divide(v.Left, v.Right), MidpointRounding.AwayFromZero)",
            TreeText.Of(Rewriter.Rewritten(any.Body))
        );
    }

    // A mean divides by the number of its values, and over all the rows of a query
    // is that of one group of them, which reads them once.
    [Fact]
    public void AverageIsTheRoundedQuotientOfTheSumAndTheCount()
    {
        IQueryable<Values> rows = Array.Empty<Values>().AsQueryable();
        Expression<Func<IGrouping<int, Values>, decimal?>> group = values =>
            values.Average(v => v.Maybe);
        Expression<Func<IGrouping<int, Values>, decimal?>> required = values =>
            values.Average(v => (decimal?)v.Integer);
        Expression<Func<decimal?>> all = () => rows.Average(v => v.Maybe);

        Assert.Equal(
            "PostgreSqlNumeric.Divide(values.Sum(v => v.Maybe), "
                + "((values.LongCount(v => !(v.Maybe == null)) == 0L) ? null : "
                + "(decimal?)values.LongCount(v => !(v.Maybe == null))))",
            TreeText.Of(Rewriter.Rewritten(group.Body))
        );
        Assert.Contains(
            "values.LongCount(v => true)",
            TreeText.Of(Rewriter.Rewritten(required.Body)),
            StringComparison.Ordinal
        );
        Assert.EndsWith(
            ".GroupBy(row => 1).Select(all => PostgreSqlNumeric.Divide(all.Sum(v => v.Maybe), "
                + "((all.LongCount(v => !(v.Maybe == null)) == 0L) ? null : "
                + "(decimal?)all.LongCount(v => !(v.Maybe == null))))).FirstOrDefault()",
            TreeText.Of(Rewriter.Rewritten(all.Body)),
            StringComparison.Ordinal
        );
    }

    public sealed record Bounds(decimal Short, decimal Seven);

    public sealed record Values(
        decimal Left,
        decimal Right,
        decimal? Maybe,
        long Integer
    );
}
