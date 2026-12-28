using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// How large a row of a query is written out: with the row of its source in the
// place of the parameter wherever the selector reads it, and so on down to the
// tables. The provider walks a row so for every query operator over it that stands
// in a lambda, and each window below that lists the values of its row multiplies
// the walk by their number: beside four averages of windows it takes minutes.
internal static class RowSize
{
    // Above any size that is walked in time, and below what a sum overflows at.
    private const long Most = int.MaxValue;

    private static readonly ConditionalWeakTable<Expression, StrongBox<long>> Known = [];

    // The size of a row of the query a query operator reads, one for anything else.
    public static long Of(Expression query)
    {
        return query is MethodCallExpression call && call.Arguments.Count > 0
            ? Known.GetValue(call, _ => new StrongBox<long>(Rows(call))).Value
            : 1;
    }

    private static long Rows(MethodCallExpression call)
    {
        return
            (
                call.Method.DeclaringType != typeof(Queryable)
                && call.Method.DeclaringType != typeof(PostgreSqlWindows)
            )
            || Lambda(call.Arguments[^1]) is not LambdaExpression selector
            || selector.ReturnType == typeof(bool)
            || call.Method.Name.Contains("By", StringComparison.Ordinal)
            ? Of(call.Arguments[0])
            : new Counter(
                selector.Parameters[0],
                Of(call.Arguments[0]),
                call.Method.Name is nameof(Queryable.Join) or nameof(Queryable.GroupJoin)
                    ? Of(call.Arguments[1])
                    : Of(call.Arguments[0])
            ).Count(selector.Body);
    }

    private static LambdaExpression? Lambda(Expression argument)
    {
        return (argument as UnaryExpression)?.Operand as LambdaExpression;
    }

    private sealed class Counter(ParameterExpression row, long size, long other)
        : ExpressionVisitor
    {
        private long _count;

        public long Count(Expression body)
        {
            _ = Visit(body);
            return _count;
        }

        public override Expression? Visit(Expression? node)
        {
            _count = Math.Min(
                Most,
                _count
                    + (
                        node is not ParameterExpression ? 1
                        : node == row ? size
                        : other
                    )
            );
            return _count == Most ? node : base.Visit(node);
        }
    }
}
