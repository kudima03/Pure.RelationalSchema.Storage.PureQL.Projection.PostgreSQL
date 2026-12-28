using System.Linq.Expressions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The statistics that are one quotient of the moments of the rows of a
// window: variances, covariances and the line of a regression. The moments
// are sums of the values, of their squares and of their products, and the
// number of the rows whose values are not null, both of them for a pair; the
// quotient of whole numbers they give is divided once (Quotients), as the
// interpreter divides it. PostgreSQL's VAR_POP, COVAR_POP, REGR_SLOPE and
// their like are double precision, or numeric cut at a scale of its own.
//
// A value is summed as a whole number of 10^-28, the last place a decimal
// has, so that no arithmetic over it is rounded by the translator to the
// places of a System.Decimal. A standard deviation and a correlation are
// square roots, for which PostgreSQL has no exact form, and percentiles and
// the mode have no window form: they stay in memory.
internal sealed class Moments
{
    private const decimal Unit = 10_000_000_000_000_000_000_000_000_000m;

    private readonly Expression _rows;

    private readonly ParameterExpression _row;

    private readonly IReadOnlyList<Expression> _values;

    private Moments(
        Expression rows,
        ParameterExpression row,
        IReadOnlyList<Expression> values
    )
    {
        _rows = rows;
        _row = row;
        _values = values;
    }

    // The statistic of the interpreter's name of the values the selector
    // reads of the rows, or null for any other.
    public static Expression? Statistic(
        string name,
        Expression rows,
        LambdaExpression selector
    )
    {
        IReadOnlyList<Expression> values = [.. Tuples.Values(selector.Body)];
        ParameterExpression row = selector.Parameters[0];
        Moments moments = new(
            Expression.Call(
                typeof(Enumerable),
                nameof(Enumerable.Where),
                [row.Type],
                rows,
                Expression.Lambda(
                    values
                        .Select(value =>
                            Expression.NotEqual(
                                value,
                                Expression.Constant(null, value.Type)
                            )
                        )
                        .Aggregate(Expression.AndAlso),
                    row
                )
            ),
            row,
            values
        );

        return name switch
        {
            nameof(PureQLAggregates.VariancePopulation)
            or nameof(PureQLAggregates.CovariancePopulation) => Quotients.Of(
                moments.Product,
                moments.Squared(0m)
            ),
            nameof(PureQLAggregates.VarianceSample)
            or nameof(PureQLAggregates.CovarianceSample) => Quotients.Of(
                moments.Product,
                moments.Squared(1m)
            ),
            nameof(PureQLAggregates.RegressionSlope) => Quotients.Of(
                moments.Product,
                moments.Spread(1)
            ),
            nameof(PureQLAggregates.RegressionIntercept) => moments.Intercept,
            nameof(PureQLAggregates.RegressionRSquared) => moments.Explained,
            _ => null,
        };
    }

    private Expression Count =>
        Expression.Convert(
            Expression.Call(
                typeof(Enumerable),
                nameof(Enumerable.LongCount),
                [_row.Type],
                _rows
            ),
            typeof(decimal)
        );

    // n^2 times the covariance of the first and the last value: of one
    // value, its variance.
    private Expression Product => Spread(0, _values.Count - 1);

    // (sum(y) x spread(x) - product x sum(x)) / (n x spread(x)).
    private Expression Intercept =>
        Quotients.Of(
            Expression.Subtract(
                Expression.Multiply(Sum(Whole(0)), Spread(1)),
                Expression.Multiply(Product, Sum(Whole(1)))
            ),
            Expression.Multiply(
                Expression.Multiply(Count, Spread(1)),
                Expression.Constant(Unit)
            )
        );

    // product^2 / (spread(x) x spread(y)), and 1 for one y in every pair of
    // more than one x.
    private Expression Explained =>
        Expression.Condition(
            Expression.AndAlso(
                Expression.Equal(Spread(0), Expression.Constant(0m)),
                Expression.NotEqual(Spread(1), Expression.Constant(0m))
            ),
            Expression.Constant(1m, typeof(decimal?)),
            Quotients.Of(
                Expression.Multiply(Product, Product),
                Expression.Multiply(Spread(1), Spread(0))
            )
        );

    // n x (n - less), in the unit of the product of two values.
    private Expression Squared(decimal less)
    {
        return Expression.Multiply(
            Expression.Multiply(
                Expression.Multiply(
                    Count,
                    Expression.Subtract(Count, Expression.Constant(less))
                ),
                Expression.Constant(Unit)
            ),
            Expression.Constant(Unit)
        );
    }

    private Expression Spread(int value)
    {
        return Spread(value, value);
    }

    // n x sum(left x right) - sum(left) x sum(right).
    private Expression Spread(int left, int right)
    {
        return Expression.Subtract(
            Expression.Multiply(
                Count,
                Sum(Expression.Multiply(Whole(left), Whole(right)))
            ),
            Expression.Multiply(Sum(Whole(left)), Sum(Whole(right)))
        );
    }

    private Expression Sum(Expression value)
    {
        return WindowFunctions.Sum(_rows, Expression.Lambda(value, _row));
    }

    // A value as a whole number of 10^-28.
    private Expression Whole(int value)
    {
        return Expression.Call(
            typeof(Math).GetMethod(
                nameof(Math.Round),
                [typeof(decimal), typeof(MidpointRounding)]
            )!,
            Expression.Multiply(
                Expression.Convert(_values[value], typeof(decimal)),
                Expression.Constant(Unit)
            ),
            Expression.Constant(MidpointRounding.AwayFromZero)
        );
    }
}
