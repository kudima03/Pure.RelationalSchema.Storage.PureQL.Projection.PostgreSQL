using System.Linq.Expressions;
using System.Reflection;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// What a statistic is computed from, each exact in PostgreSQL: the number n
// of its values x, their sum and the sum of their squares; of its pairs
// (y, x), as the interpreter pairs the operands (left and right, y and x),
// also those of y and the sum of their products. And the seven statistics as
// one quotient of them (Ratio), as PureQLAggregates divides them:
//
//   spread(x) = n sum(xx) - sum(x)^2, n^2 times the population variance;
//   product = n sum(yx) - sum(y) sum(x), n^2 times the population covariance.
//
// A value has at most 28 decimal places, as every decimal of the
// specification: one PostgreSQL holds in more (known gap #19, a product of
// two) is rounded to them, so that a spread and a product have at most 56,
// and each quotient below knows by how many powers of 10^28 Ratio has to
// scale its sides to leave them at most 28.
internal sealed class Moments
{
    private const int Places = 28;

    private static readonly MethodInfo Round = typeof(Math).GetMethod(
        nameof(Math.Round),
        [typeof(decimal), typeof(int), typeof(MidpointRounding)]
    )!;

    private readonly IReadOnlyList<Expression> _sums;

    private Moments(IReadOnlyList<Expression> sums)
    {
        _sums = sums;
    }

    private Expression Count => _sums[0];

    private Expression X => _sums[1];

    private Expression Y => _sums[3];

    private Expression SpreadOfX => Difference(_sums[2], X, X);

    private Expression SpreadOfY => Difference(_sums[4], Y, Y);

    private Expression Product => Difference(_sums[5], Y, X);

    // The moments of sums in the order Sums gives them.
    public static Moments Of(IReadOnlyList<Expression> sums)
    {
        return new Moments(sums);
    }

    // The sums over the rows of a statistic: n, x and xx, and of pairs also y,
    // yy and yx. A null value, or a pair with one, adds nothing: it is told in
    // what the sum reads, not in a filter of the rows, since a filter that
    // reads the value would be tested with the one the rows may have already,
    // and compute a value that filter keeps from it.
    public static IReadOnlyList<Expression> Sums(Expression rows, Type element)
    {
        ParameterExpression value = Expression.Parameter(element, "value");
        IReadOnlyList<Expression> operands = Operands(value);
        Expression present = operands
            .Select(operand =>
                Expression.NotEqual(operand, Expression.Constant(null, typeof(decimal?)))
            )
            .Aggregate(Expression.AndAlso);
        Expression x = Decimal(operands[^1]);
        Expression y = Decimal(operands[0]);
        IEnumerable<Expression> terms =
        [
            Expression.Constant(1m),
            x,
            Expression.Multiply(x, x),
            .. operands.Count == 1
                ? Enumerable.Empty<Expression>()
                : [y, Expression.Multiply(y, y), Expression.Multiply(y, x)],
        ];

        return
        [
            .. terms.Select(term =>
                Expression.Call(
                    typeof(Enumerable),
                    nameof(Enumerable.Sum),
                    [element],
                    rows,
                    Expression.Lambda(Expression.Condition(present, term, Zero), value)
                )
            ),
        ];
    }

    public static Expression VariancePopulation(Moments moments)
    {
        return moments.Mean(moments.SpreadOfX, 0);
    }

    public static Expression VarianceSample(Moments moments)
    {
        return moments.Mean(moments.SpreadOfX, 1);
    }

    public static Expression CovariancePopulation(Moments moments)
    {
        return moments.Mean(moments.Product, 0);
    }

    public static Expression CovarianceSample(Moments moments)
    {
        return moments.Mean(moments.Product, 1);
    }

    // product / spread(x), null where every x is the same.
    public static Expression RegressionSlope(Moments moments)
    {
        return moments.Regression(Ratio.Bounded(moments.Product, moments.SpreadOfX, 1));
    }

    // (sum(y) spread(x) - product sum(x)) / (n spread(x)).
    public static Expression RegressionIntercept(Moments moments)
    {
        return moments.Regression(
            Ratio.Bounded(
                Expression.Subtract(
                    Expression.Multiply(moments.Y, moments.SpreadOfX),
                    Expression.Multiply(moments.Product, moments.X)
                ),
                Expression.Multiply(moments.Count, moments.SpreadOfX),
                2
            )
        );
    }

    // product^2 / (spread(x) spread(y)), from 0 to 1, and 1 where every y is
    // the same.
    public static Expression RegressionRSquared(Moments moments)
    {
        return moments.Regression(
            Expression.Condition(
                Expression.Equal(moments.SpreadOfY, Zero),
                Expression.Constant(1m),
                Ratio.Of(
                    Expression.Multiply(moments.Product, moments.Product),
                    Expression.Multiply(moments.SpreadOfX, moments.SpreadOfY),
                    3
                )
            )
        );
    }

    private static ConstantExpression Zero { get; } = Expression.Constant(0m);

    // dividend / (n (n - less)), null where n is not above less.
    private Expression Mean(Expression dividend, int less)
    {
        Expression rest =
            less == 0
                ? Count
                : Expression.Subtract(Count, Expression.Constant((decimal)less));

        return Unless(
            Expression.LessThanOrEqual(Count, Expression.Constant((decimal)less)),
            Ratio.Bounded(dividend, Expression.Multiply(Count, rest), 1)
        );
    }

    private Expression Regression(Expression value)
    {
        return Unless(Expression.Equal(SpreadOfX, Zero), value);
    }

    private Expression Difference(Expression products, Expression left, Expression right)
    {
        return Expression.Subtract(
            Expression.Multiply(Count, products),
            Expression.Multiply(left, right)
        );
    }

    private static Expression Unless(Expression none, Expression value)
    {
        return Expression.Condition(
            none,
            Expression.Constant(null, typeof(decimal?)),
            Expression.Convert(value, typeof(decimal?))
        );
    }

    // The value itself, or the two values of a pair.
    private static IReadOnlyList<Expression> Operands(ParameterExpression value)
    {
        return value.Type == typeof(decimal?)
            ? [value]
            : [Expression.Field(value, "Item1"), Expression.Field(value, "Item2")];
    }

    private static Expression Decimal(Expression operand)
    {
        return Expression.Call(
            Round,
            Expression.Property(operand, nameof(Nullable<>.Value)),
            Expression.Constant(Places),
            Expression.Constant(MidpointRounding.AwayFromZero)
        );
    }
}
