using System.Collections;
using System.Globalization;
using System.Linq.Expressions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The dates and datetimes the aggregates of groups move, which PostgreSQL computes for
// every group, also for one that HAVING removes or that is after the page: there the
// value is not held in the calendar (Calendar) where it is computed, but every
// aggregate that reads one fails, where it is read, for a group that has one outside:
//
//   group.Max(row => held(row.day.AddDays(1)))
//   (group.Any(row => outside(row.day.AddDays(1))) ? int.Parse(message) : 0) == 0
//     ? group.Max(row => row.day.AddDays(1)) : null
//
// PostgreSQL filters the groups before it computes what reads their aggregates, and
// Fences computes that of a page after it is cut.
internal sealed class GroupCalendar : ExpressionVisitor
{
    private static readonly DateTime First = new(1, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly DateTime Last = new DateTime(
        9999,
        12,
        31,
        23,
        59,
        59,
        DateTimeKind.Utc
    ).AddTicks(9_999_990);

    // Whether the groups being visited are cut to a page.
    private bool _paged;

    private GroupCalendar() { }

    public static Expression Deferred(Expression tree)
    {
        return new GroupCalendar().Visit(tree);
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        bool paged = _paged;
        LambdaExpression? lambda = OfGroups(node);
        _paged =
            node.Method.DeclaringType == typeof(Queryable)
            && (
                node.Method.Name is nameof(Queryable.Skip) or nameof(Queryable.Take)
                || (paged && lambda is not null)
            );

        Expression source = lambda is null
            ? base.VisitMethodCall(node)
            : Visit(node.Arguments[0]);
        _paged = paged;

        return lambda is null
            ? source
            : node.Update(
                null,
                [
                    source,
                    Expression.Quote(
                        paged || IsFiltered(node)
                            ? new Checks(lambda.Parameters[0]).Visit(lambda)
                            : Visit(lambda)
                    ),
                    .. node.Arguments.Skip(2),
                ]
            );
    }

    private static bool IsFiltered(Expression groups)
    {
        return groups is MethodCallExpression call
            && OfGroups(call) is not null
            && (
                call.Method.Name == nameof(Queryable.Where)
                || IsFiltered(call.Arguments[0])
            );
    }

    // The lambda of an operator that reads groups one by one.
    private static LambdaExpression? OfGroups(MethodCallExpression node)
    {
        LambdaExpression? read =
            node.Method.DeclaringType == typeof(Queryable) && node.Arguments.Count > 1
                ? (node.Arguments[1] as UnaryExpression)?.Operand as LambdaExpression
                : null;

        return
            read?.Parameters is [ParameterExpression { Type.IsGenericType: true } row]
            && row.Type.GetGenericTypeDefinition() == typeof(IGrouping<,>)
            ? read
            : null;
    }

    // The aggregates of a group, each failing for a value outside the calendar.
    private sealed class Checks(ParameterExpression group) : ExpressionVisitor
    {
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (
                IsSequence(node)
                || node.Arguments.FirstOrDefault(IsSequence) is not Expression rows
                || Root(rows) != group
            )
            {
                return base.VisitMethodCall(node);
            }

            Outside outside = new();
            Expression? any = outside.OfRows(node);
            Expression free = Free.Of(node);

            return any is null || !outside.IsKnown
                ? node
                : Expression.Condition(
                    Shape.Of(
                        (bool found) =>
                            (
                                found
                                    ? int.Parse(
                                        Conversions.OutOfRange,
                                        NumberStyles.Integer,
                                        CultureInfo.InvariantCulture
                                    )
                                    : 0
                            ) == 0,
                        any
                    ),
                    free,
                    // The translator reads no datetime a sort takes beside a default,
                    // which is of no kind; the branch is never reached.
                    (Nullable.GetUnderlyingType(node.Type) ?? node.Type)
                        == typeof(DateTime)
                    && Outside.IsOneRow(node)
                        ? free
                        : Expression.Default(node.Type)
                );
        }

        private static Expression Root(Expression rows)
        {
            return rows is MethodCallExpression { Arguments.Count: > 0 } call
                ? Root(call.Arguments[0])
                : rows;
        }
    }

    private static bool IsSequence(Expression node)
    {
        return node.Type != typeof(string)
            && node.Type.IsAssignableTo(typeof(IEnumerable));
    }

    // A value without what holds it in the calendar.
    private sealed class Free : ExpressionVisitor
    {
        public static Expression Of(Expression value)
        {
            return new Free().Visit(value);
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            return Calendar.Moved(node) is Expression moved
                ? Visit(moved)
                : base.VisitMethodCall(node);
        }
    }

    // Whether a value of a row, or one of those the operators over the rows compute, is
    // outside the calendar, where the row evaluates it; null where it moves no date.
    private sealed class Outside : ExpressionVisitor
    {
        private Expression? _outside;

        // Whether every value moved is one of a row, and every row's is evaluated.
        public bool IsKnown { get; private set; } = true;

        // Whether an operator takes the value of one row.
        public static bool IsOneRow(MethodCallExpression call)
        {
            return call.Method.Name
                is nameof(Enumerable.FirstOrDefault)
                    or nameof(Enumerable.LastOrDefault)
                    or nameof(Enumerable.ElementAtOrDefault);
        }

        public Expression? OfRows(MethodCallExpression call)
        {
            Expression? any = null;

            foreach (Expression argument in call.Arguments)
            {
                Expression? found =
                    argument is MethodCallExpression source && IsSequence(source)
                        ? OfRows(source)
                    : argument is LambdaExpression { Parameters.Count: 1 } lambda
                    && Of(lambda.Body) is Expression outside
                        ? Expression.Call(
                            typeof(Enumerable),
                            nameof(Enumerable.Any),
                            [lambda.Parameters[0].Type],
                            Free.Of(call.Arguments[0]),
                            Expression.Lambda(outside, lambda.Parameters)
                        )
                    : null;
                any = Either(any, found);
            }

            // The first of the values selected is the only one computed.
            IsKnown &=
                !IsOneRow(call)
                || call.Arguments[0]
                    is not MethodCallExpression
                    {
                        Method.Name: nameof(Enumerable.Select),
                        Arguments: [_, LambdaExpression selector]
                    }
                || Of(selector.Body) is null;
            return any;
        }

        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            IsKnown &= Of(node.Body) is null;
            return node;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (Calendar.Moved(node) is not Expression moved)
            {
                return base.VisitMethodCall(node);
            }

            _ = Visit(moved);
            Expression free = Free.Of(moved);
            _outside = Either(
                _outside,
                moved.Type == typeof(DateOnly)
                    ? Shape.Of(
                        (DateOnly day, DateOnly first, DateOnly last) =>
                            day < first || day > last,
                        free,
                        Expression.Constant(DateOnly.MinValue),
                        Expression.Constant(DateOnly.MaxValue)
                    )
                    : Shape.Of(
                        (DateTime moment, DateTime first, DateTime last) =>
                            moment < first || moment > last,
                        free,
                        Expression.Constant(First),
                        Expression.Constant(Last)
                    )
            );
            return node;
        }

        protected override Expression VisitConditional(ConditionalExpression node)
        {
            _ = Visit(node.Test);
            Under(Free.Of(node.Test), node.IfTrue, node.IfFalse);
            return node;
        }

        protected override Expression VisitBinary(BinaryExpression node)
        {
            if (
                node.NodeType
                is not (
                    ExpressionType.AndAlso
                    or ExpressionType.OrElse
                    or ExpressionType.Coalesce
                )
            )
            {
                return base.VisitBinary(node);
            }

            _ = Visit(node.Left);
            Expression left = Free.Of(node.Left);
            Under(
                node.NodeType == ExpressionType.Coalesce
                    ? Expression.Equal(left, Expression.Constant(null, left.Type))
                    : left,
                node.NodeType == ExpressionType.OrElse ? null : node.Right,
                node.NodeType == ExpressionType.OrElse ? node.Right : null
            );
            return node;
        }

        private void Under(Expression condition, Expression? then, Expression? otherwise)
        {
            Expression? first = then is null ? null : Of(then);
            Expression? second = otherwise is null ? null : Of(otherwise);
            Expression none = Expression.Constant(false);

            if (first is not null || second is not null)
            {
                _outside = Either(
                    _outside,
                    Expression.Condition(condition, first ?? none, second ?? none)
                );
            }
        }

        private Expression? Of(Expression value)
        {
            Expression? around = _outside;
            _outside = null;
            _ = Visit(value);
            Expression? found = _outside;
            _outside = around;
            return found;
        }

        private static Expression? Either(Expression? first, Expression? second)
        {
            return first is null ? second
                : second is null ? first
                : Expression.OrElse(first, second);
        }
    }
}
