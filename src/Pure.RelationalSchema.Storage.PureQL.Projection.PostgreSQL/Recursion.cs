using System.Linq.Expressions;
using System.Reflection;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// A recursive subquery, PureQLRecursion.Recursive(seed, level => next,
// maxDepth), is PostgreSQL's WITH RECURSIVE with the same depth limit,
// PostgreSqlRecursion.WithRecursive(seed, level => next, maxDepth): level 0 is
// the seed, each level the rows of next over the level before, until a level
// is empty; every row of every level, duplicates included; and a row deeper
// than maxDepth fails the statement, as it fails the query in the
// specification, instead of being cut off. The translator checks PostgreSQL's
// rules for the recursive term and refuses a next that breaks them (one that
// groups, or reads the level in a subquery or on the optional side of an outer
// join): that recursion runs in memory.
//
// PostgreSQL takes no aggregate in the SELECT that reads the level, but takes
// window functions and DISTINCT, so a next that groups by keys it all passes on
// is the distinct rows of the same aggregates over the partitions of those
// keys, where one SELECT computes them (Grouped): the rows of a partition are
// all alike, and those of two differ in a key.
internal static class Recursion
{
    private static readonly MethodInfo WithRecursive = typeof(PostgreSqlRecursion)
        .GetMethods()
        .Single(method =>
            method.Name == nameof(PostgreSqlRecursion.WithRecursive)
            && method.GetParameters().Length == 3
        );

    // A depth that is no value (one that reads a row) and a depth below 1,
    // which the interpreter fails whatever the rows and PostgreSQL would run,
    // leave the recursion as it is.
    public static Expression? Rewritten(MethodCallExpression call)
    {
        return
            call.Method.DeclaringType != typeof(PureQLRecursion)
            || call.Method.Name != nameof(PureQLRecursion.Recursive)
            || !IsQuery(call.Arguments[0].Type)
            || !Closed.TryValue(call.Arguments[2], out long maxDepth)
            || maxDepth < 1
            ? null
            : (Expression)
                Expression.Call(
                    WithRecursive.MakeGenericMethod(call.Method.GetGenericArguments()),
                    call.Arguments[0],
                    Next(call.Arguments[1]),
                    Expression.Constant(maxDepth)
                );
    }

    private static Expression Next(Expression step)
    {
        return
            step is UnaryExpression { Operand: LambdaExpression next }
            && Grouped.Rewritten(next.Body) is Expression rows
            ? Expression.Quote(Expression.Lambda(next.Type, rows, next.Parameters))
            : step;
    }

    public static bool IsQuery(Type type)
    {
        return type.IsGenericType
            && type.GetGenericTypeDefinition() == typeof(IQueryable<>);
    }

    // The projection of a group over the window of its rows.
    private sealed class Grouped(
        ParameterExpression group,
        LambdaExpression key,
        ParameterExpression row,
        Expression rows
    ) : ExpressionVisitor
    {
        // The aggregates of a group that a window function computes over the same
        // rows, where neither rounds.
        private static readonly HashSet<string> Aggregates =
        [
            nameof(Enumerable.Count),
            nameof(Enumerable.LongCount),
            nameof(Enumerable.Sum),
            nameof(Enumerable.Min),
            nameof(Enumerable.Max),
            nameof(Enumerable.Any),
            nameof(Enumerable.All),
        ];

        private bool _kept;

        // rows.GroupBy(key).Select(group => values), or null for what is not one
        // SELECT over the rows, and for one that may fail where a group does not
        // read it: the interpreter evaluates lazily, and a window function is
        // computed for every row.
        public static Expression? Rewritten(Expression next)
        {
            if (
                next is not MethodCallExpression select
                || !IsOf(select, nameof(Queryable.Select))
                || select.Arguments[0] is not MethodCallExpression groups
                || !IsOf(groups, nameof(Queryable.GroupBy))
            )
            {
                return null;
            }

            LambdaExpression key = Lambda(groups);
            LambdaExpression selector = Lambda(select);

            if (!Tuples.Is(key.ReturnType))
            {
                return null;
            }

            Window window = new(
                Expression.Parameter(
                    typeof(PostgreSqlWindow<>).MakeGenericType(key.Parameters[0].Type),
                    "window"
                ),
                Expression.Lambda(
                    Expression.Convert(key.Body, typeof(object)),
                    key.Parameters
                ),
                null,
                null
            );
            ParameterExpression row = Expression.Parameter(key.Parameters[0].Type, "row");
            Grouped grouped = new(
                selector.Parameters[0],
                key,
                row,
                Expression.Property(window.Parameter, nameof(PostgreSqlWindow<>.Rows))
            );
            Expression value = grouped.Visit(selector.Body);
            IReadOnlyList<Expression> values = [.. Tuples.Values(value)];

            return
                grouped._kept
                || !Tuples
                    .Values(Shape.Of(key, row))
                    .All(part => values.Any(item => Same.Is(item, part)))
                ? null
                : Expression.Call(
                    typeof(Queryable),
                    nameof(Queryable.Distinct),
                    [value.Type],
                    WindowRows.Of(groups.Arguments[0]).Passed(window, row, value)
                );
        }

        private static bool IsOf(MethodCallExpression call, string name)
        {
            return call.Method.DeclaringType == typeof(Queryable)
                && call.Method.Name == name
                && call.Arguments is [_, UnaryExpression { Operand: LambdaExpression }];
        }

        private static LambdaExpression Lambda(MethodCallExpression call)
        {
            return (LambdaExpression)((UnaryExpression)call.Arguments[1]).Operand;
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            return
                node.Expression is MemberExpression { Member.Name: "Key" } read
                && read.Expression == group
                ? Item(node)
                : base.VisitMember(node);
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            bool isAggregate =
                node.Method.DeclaringType == typeof(Enumerable)
                && Aggregates.Contains(node.Method.Name)
                && node.Arguments[0] == group;
            _kept |=
                !isAggregate
                || node.Type == typeof(string)
                || node.Arguments.Skip(1).Any(Fallible.Is);

            return _kept ? node : node.Update(null, [rows, .. node.Arguments.Skip(1)]);
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            _kept |= node == group;
            return node;
        }

        private Expression Item(MemberExpression node)
        {
            return Tuples.Item(Shape.Of(key, row), (FieldInfo)node.Member);
        }
    }
}
