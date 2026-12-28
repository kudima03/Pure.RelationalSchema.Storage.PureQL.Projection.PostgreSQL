using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The whole months between two instants in the calendar of a time zone
// (PureQLTime.DiffMonths): from the earlier to the later, the largest number
// of months that, added to the local time of the earlier, give a local time
// whose first instant is not later than the later one; negative when left is
// the earlier. The calendar months between the two local times lead to the
// month of the later one, and one less to a month the clocks have shown
// before. So it is one less, one more where the local time that many months
// later is reached, and one more again where that of the next month is. Only
// clocks set back from the next month have shown it, and no zone sets them
// back by more than a day, so the later local time is then on the last day of
// its month.
//
// The count reads the instants and the local times many times, so they are
// named: the columns of one-row derived tables, each computed once,
//
//   (SELECT count(v) FROM (SELECT DISTINCT local(u) FROM
//     (SELECT DISTINCT left, right, zone) AS u) AS v LIMIT 1)
//
// Such a subquery reads the columns of a table around it, but no computed key
// of GROUP BY (an error of the server), and a COUNT(*) or a window function in
// it is its own, of its one row. The translator writes what a Select computes
// in the place where it is read, so the operands are named only where the rows
// they read are those of tables (PlainRows), and not of many windows one over
// another, whose rows the provider would walk for minutes (RowSize). Elsewhere they
// are written as often as they are read; operands that hold a time zone themselves
// would make that a statement of megabytes, and the call is left as it is.
internal sealed class LocalMonths : ExpressionVisitor
{
    private static readonly ConstantExpression OneRow = Expression.Constant(
        new[] { 0 }.AsQueryable(),
        typeof(IQueryable<int>)
    );

    // The last day of the calendar. The first instant of a local time on it may
    // be in the year 10000, which would fail the statement, and no zone sets its
    // clocks back on it, so its local times are compared as they are.
    private static readonly DateTime LastDay = new(9999, 12, 31);

    private static readonly DateTime DayBefore = LastDay.AddDays(-1);

    // The largest row (RowSize) the operators of a subquery are written over.
    private const long Largest = 10_000;

    private PlainRows _rows = PlainRows.None;

    private long _size = 1;

    private LocalMonths() { }

    public static Expression Rewritten(Expression tree)
    {
        return Calls.In(tree, IsLocal) ? new LocalMonths().Visit(tree) : tree;
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        PlainRows around = _rows;
        long size = _size;
        _rows = around.Within(node);
        _size = Math.Max(size, node.Arguments.Select(RowSize.Of).DefaultIfEmpty(1).Max());
        MethodCallExpression call = (MethodCallExpression)base.VisitMethodCall(node);
        _rows = around;
        _size = size;

        return
            IsLocal(call)
            && !call.Arguments.All(Closed.IsFolded)
            && Zones.Named(call.Arguments[2]) is Expression zone
            ? Counted(call, zone)
            : call;
    }

    private static bool IsLocal(MethodCallExpression call)
    {
        return call.Method.DeclaringType == typeof(PureQLTime)
            && call.Method.Name == nameof(PureQLTime.DiffMonths)
            && call.Arguments.Count == 3;
    }

    private static bool IsOfAZone(MethodCallExpression call)
    {
        return call.Method.DeclaringType == typeof(PostgreSqlTimeZone);
    }

    private Expression Counted(MethodCallExpression call, Expression zone)
    {
        Expression left = call.Arguments[0];
        Expression right = call.Arguments[1];
        Expression name = zone is ConstantExpression ? zone : call.Arguments[2];

        return _size <= Largest && _rows.Hold(call) ? Named(left, right, zone)
            : call.Arguments.Any(argument => Calls.In(argument, IsOfAZone)) ? call
            : Count(
                Zones.Local(Shape.Of(Earlier, left, right), name),
                Zones.Local(Shape.Of(Later, left, right), name),
                Zones.Local(Shape.Of(Later, left, right), zone),
                Shape.Of(Later, left, right),
                Expression.GreaterThanOrEqual(left, right),
                name
            );
    }

    // The count over the columns of two derived tables of one row: the
    // instants and the zone, and what is computed of them.
    private static MethodCallExpression Named(
        Expression left,
        Expression right,
        Expression zone
    )
    {
        return Computed(
            nameof(Queryable.First),
            Row(
                Row(OneRow, _ => Tuples.Of([left, right, zone])),
                given =>
                {
                    Expression[] instants = [.. Tuples.Values(given)];
                    Expression name = zone is ConstantExpression ? zone : instants[2];
                    Expression later = Shape.Of(Later, instants[0], instants[1]);

                    return Tuples.Of([
                        Zones.Local(Shape.Of(Earlier, instants[0], instants[1]), name),
                        Zones.Local(later, name),
                        later,
                        Expression.GreaterThanOrEqual(instants[0], instants[1]),
                        name,
                    ]);
                }
            ),
            read =>
            {
                Expression[] clocks = [.. Tuples.Values(read)];

                return Count(
                    clocks[0],
                    clocks[1],
                    clocks[1],
                    clocks[2],
                    clocks[3],
                    zone is ConstantExpression ? zone : clocks[4]
                );
            }
        );
    }

    // A derived table of one row, by the DISTINCT that keeps the translator
    // from writing its columns in the place where they are read.
    private static MethodCallExpression Row(
        Expression source,
        Func<Expression, Expression> columns
    )
    {
        return Computed(nameof(Queryable.Distinct), source, columns);
    }

    // source.Select(row => columns(row)).Distinct() or .First().
    private static MethodCallExpression Computed(
        string end,
        Expression source,
        Func<Expression, Expression> columns
    )
    {
        ParameterExpression row = Expression.Parameter(
            source.Type.GetGenericArguments()[0],
            "row"
        );
        LambdaExpression selector = Expression.Lambda(columns(row), row);

        return Expression.Call(
            typeof(Queryable),
            end,
            [selector.ReturnType],
            Expression.Call(
                typeof(Queryable),
                nameof(Queryable.Select),
                [row.Type, selector.ReturnType],
                source,
                selector
            )
        );
    }

    private static readonly Expression<Func<DateTime, DateTime, DateTime>> Earlier = (
        one,
        other
    ) => new[] { one, other }.Min();

    private static readonly Expression<Func<DateTime, DateTime, DateTime>> Later = (
        one,
        other
    ) => new[] { one, other }.Max();

    // The months from the local time `start` to `end`, that of the instant
    // `by`; `named` is `end`, read where it is certain to be, so that a text that
    // names no zone fails.
    private static Expression Count(
        Expression start,
        Expression end,
        Expression named,
        Expression by,
        Expression forward,
        Expression zone
    )
    {
        Expression<Func<DateTime, DateTime, DateTime, int>> calendar = (
            first,
            last,
            year
        ) => ((year.Year - first.Year) * 12) + last.Month - first.Month;

        return Shape.Of(
            (
                DateTime first,
                DateTime last,
                DateTime at,
                bool isForward,
                string clocks,
                int count,
                int months
            ) =>
                (long)(
                    (isForward ? 1 : -1)
                    * (
                        count
                        - 1
                        + (
                            PostgreSqlTimeZone
                                .FirstInstant(
                                    new[] { first.AddMonths(months), LastDay }.Min(),
                                    clocks
                                )
                                .UtcDateTime <= at
                            && first.AddMonths(months) <= new[] { last, LastDay }.Max()
                                ? 1
                                : 0
                        )
                        + (
                            new[] { last, DayBefore }.Min().AddDays(1).Day == 1
                                ? (
                                    PostgreSqlTimeZone
                                        .FirstInstant(
                                            new[]
                                            {
                                                first.AddMonths(months + 1),
                                                LastDay,
                                            }.Min(),
                                            clocks
                                        )
                                        .UtcDateTime <= at
                                        ? 1
                                        : 0
                                )
                                : 0
                        )
                    )
                ),
            start,
            end,
            by,
            forward,
            zone,
            Shape.Of(calendar, start, end, named),
            Shape.Of(calendar, start, end, end)
        );
    }

    // Whether an expression holds a call of a kind.
    private sealed class Calls(Func<MethodCallExpression, bool> isOne) : ExpressionVisitor
    {
        private bool _found;

        public static bool In(Expression tree, Func<MethodCallExpression, bool> isOne)
        {
            Calls calls = new(isOne);
            _ = calls.Visit(tree);
            return calls._found;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            _found |= isOne(node);
            return _found ? node : base.VisitMethodCall(node);
        }
    }
}
