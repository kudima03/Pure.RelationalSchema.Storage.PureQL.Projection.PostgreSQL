using System.Linq.Expressions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// One sort of a sequence of rows, OrderBy or ThenBy of either direction: its
// key, its comparer, if any, and its direction.
internal sealed record Sort(
    LambdaExpression Key,
    IReadOnlyList<Expression> Comparer,
    bool Descending
)
{
    // The sorts of the rows in turn, and what they sort.
    public static IReadOnlyList<Sort> Of(Expression? rows, out Expression root)
    {
        List<Sort> sorts = [];

        while (
            rows is MethodCallExpression call
            && IsSort(call)
            && call.Arguments[1] is LambdaExpression key
        )
        {
            sorts.Insert(
                0,
                new Sort(
                    key,
                    [.. call.Arguments.Skip(2)],
                    call.Method.Name.EndsWith("Descending", StringComparison.Ordinal)
                )
            );
            rows = call.Arguments[0];
        }

        root = rows!;
        return sorts;
    }

    // Whether the first of the rows sorted by the first sorts is the first,
    // or for the reverse the last, of the rows sorted by the second: those
    // are the first keys of these. Which of the rows equal on every key of
    // an order is first is unspecified.
    public static bool IsFirst(
        IReadOnlyList<Sort> order,
        IReadOnlyList<Sort> rows,
        bool reverse
    )
    {
        return order.Count <= rows.Count
            && order
                .Zip(rows)
                .All(pair =>
                    pair.First.Descending == (pair.Second.Descending != reverse)
                    && Same.Is(pair.First.Key, pair.Second.Key)
                    && pair.First.Comparer.Count == pair.Second.Comparer.Count
                    && pair.First.Comparer.Zip(pair.Second.Comparer)
                        .All(comparer => Same.Is(comparer.First, comparer.Second))
                );
    }

    // The sorts of some rows over others.
    public static Expression Over(Expression rows, MethodCallExpression sorted)
    {
        return sorted.Update(
            null,
            [
                sorted.Arguments[0] is MethodCallExpression call && IsSort(call)
                    ? Over(rows, call)
                    : rows,
                .. sorted.Arguments.Skip(1),
            ]
        );
    }

    private static bool IsSort(MethodCallExpression call)
    {
        return call.Method.DeclaringType == typeof(Enumerable)
            && call.Method.Name
                is nameof(Enumerable.OrderBy)
                    or nameof(Enumerable.OrderByDescending)
                    or nameof(Enumerable.ThenBy)
                    or nameof(Enumerable.ThenByDescending);
    }
}
