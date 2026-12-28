using System.Linq.Expressions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The rows of an aggregate that all have one value, one the aggregate reads no row
// for: a literal, a parameter, or what is computed of them. The mean, a percentile
// and the mode of such rows are that value, null for no row, and are not written as
// an aggregate of it: PostgreSQL neither sorts nor groups by a constant, and takes an
// aggregate that reads no column for one of the query it is written in.
internal static class OneValue
{
    // rows.Any() ? value : null, or null where the selector reads its row, or computes
    // what fails, which is an error only where there is a row.
    public static Expression? Of(Expression rows, LambdaExpression selector)
    {
        ConstantExpression missing = Expression.Constant(null, selector.ReturnType);
        object? known = null;

        return
            selector.Parameters.Count == 1
            && (
                selector.Body is ConstantExpression { Value: null }
                || Closed.TryValue(selector.Body, out known)
            )
            ? Expression.Condition(
                Expression.Call(
                    rows.Type.IsAssignableTo(typeof(IQueryable))
                        ? typeof(Queryable)
                        : typeof(Enumerable),
                    nameof(Enumerable.Any),
                    [selector.Parameters[0].Type],
                    rows
                ),
                Expression.Constant(known, missing.Type),
                missing
            )
            : null;
    }
}
