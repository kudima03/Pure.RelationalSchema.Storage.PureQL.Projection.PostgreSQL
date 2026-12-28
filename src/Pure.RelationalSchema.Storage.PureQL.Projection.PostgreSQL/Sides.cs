using System.Linq.Expressions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// An aggregate over a frame, from those over its side before the current row,
// its side after it, and the peers of the row, which are in both: a count or
// a sum of the sides less that of the peers, which numeric adds exactly; the
// smaller or the greater extreme; and a row on either side, or on both. An
// average is the quotient of a sum and a count, which are read here
// (Quotients).
internal sealed class Sides(ParameterExpression window, IReadOnlyList<Window> sides)
    : ExpressionVisitor
{
    // The value over the frame, or null when a function of it is no such
    // aggregate.
    public static Expression? Read(
        Expression value,
        ParameterExpression window,
        IReadOnlyList<Window> sides
    )
    {
        Sides read = new(window, sides);
        Expression visited = read.Visit(value);
        return read._kept ? null : visited;
    }

    private bool _kept;

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        return node.Method.Name switch
        {
            _ when !Held.Is(node, window) => base.VisitMethodCall(node),
            nameof(Enumerable.LongCount) => Total(node),
            nameof(Enumerable.Sum) => Sum(node),
            nameof(Enumerable.Min) when Compared.Contains(node.Type) => Extreme(
                node,
                Expression.LessThan
            ),
            nameof(Enumerable.Max) when Compared.Contains(node.Type) => Extreme(
                node,
                Expression.GreaterThan
            ),
            nameof(Enumerable.Any) => Expression.OrElse(Over(node, 0), Over(node, 1)),
            nameof(Enumerable.All) => Expression.AndAlso(Over(node, 0), Over(node, 1)),
            _ => Kept(node),
        };
    }

    // The types whose extremes compare as PostgreSQL compares them.
    private static readonly HashSet<Type> Compared =
    [
        typeof(long?),
        typeof(decimal?),
        typeof(DateOnly?),
        typeof(TimeOnly?),
        typeof(DateTime?),
    ];

    // A sum of integers fails past 64 bits, which a side may be where the
    // frame is not: the sides are added as decimals.
    private Expression Sum(MethodCallExpression node)
    {
        return node.Arguments is [Expression rows, LambdaExpression selector]
            ? Expression.Convert(
                Total(
                    WindowFunctions.Sum(
                        rows,
                        Expression.Lambda(
                            Expression.Convert(selector.Body, typeof(decimal?)),
                            selector.Parameters
                        )
                    )
                ),
                node.Type
            )
            : Kept(node);
    }

    private Expression Total(MethodCallExpression node)
    {
        return Expression.Subtract(
            Expression.Add(Over(node, 0), Over(node, 1)),
            Over(node, 2)
        );
    }

    private Expression Over(MethodCallExpression node, int side)
    {
        return new Replaced(window, sides[side].Parameter).Visit(node);
    }

    // The extreme of two that may be null, for a side without a value.
    private Expression Extreme(
        MethodCallExpression node,
        Func<Expression, Expression, Expression> isTaken
    )
    {
        Expression before = Over(node, 0);
        Expression after = Over(node, 1);

        return Expression.Condition(
            Expression.OrElse(
                Expression.Equal(after, Expression.Constant(null, after.Type)),
                isTaken(before, after)
            ),
            before,
            after
        );
    }

    private Expression Kept(Expression node)
    {
        _kept = true;
        return node;
    }

    private sealed class Replaced(ParameterExpression parameter, Expression by)
        : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
        {
            return node == parameter ? by : node;
        }
    }
}
