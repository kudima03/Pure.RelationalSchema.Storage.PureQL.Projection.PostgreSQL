using System.Linq.Expressions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// A shape over values: the body of a lambda written in C#, with a value in the
// place of each of its parameters. A shape often reads a value several times,
// and PostgreSQL computes it as often as it is written, but for an aggregate or
// a window function of the row, which it computes once.
internal static class Shape
{
    public static Expression Of<TValue, TResult>(
        Expression<Func<TValue, TResult>> shape,
        Expression value
    )
    {
        return Of(shape, [value]);
    }

    public static Expression Of<TFirst, TSecond, TResult>(
        Expression<Func<TFirst, TSecond, TResult>> shape,
        Expression first,
        Expression second
    )
    {
        return Of(shape, [first, second]);
    }

    public static Expression Of<TFirst, TSecond, TThird, TResult>(
        Expression<Func<TFirst, TSecond, TThird, TResult>> shape,
        Expression first,
        Expression second,
        Expression third
    )
    {
        return Of(shape, [first, second, third]);
    }

    public static Expression Of(LambdaExpression shape, params Expression[] values)
    {
        return new Substitution(shape.Parameters, values).Visit(shape.Body);
    }

    private sealed class Substitution(
        IReadOnlyList<ParameterExpression> parameters,
        IReadOnlyList<Expression> values
    ) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
        {
            return parameters
                .Zip(values)
                .Where(pair => pair.First == node)
                .Select(pair => pair.Second)
                .FirstOrDefault(node);
        }
    }
}
