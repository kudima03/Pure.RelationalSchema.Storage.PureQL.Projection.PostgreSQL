using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// A window function of a plain query, PureQLWindows.Over(rows, partitionBy,
// orderBy, peers, frame, window => (window.Row, value)), is PostgreSQL's
// window function over OVER (PARTITION BY ... ORDER BY ... frame),
// PostgreSqlWindows.Over(rows, partitionBy, orderBy, frame, (row, window) =>
// (row, value)), where PostgreSQL computes what the specification's Window
// evaluation defines:
// - the partition: rows equal on every key, nulls together, 1 and 1.0 one key;
// - the order: the window's sort keys in turn, nulls first ascending and last
//   descending, strings by code point (COLLATE "C"), and peers the rows equal
//   on every key (the interpreter's peer key is the tuple of the sort keys);
// - the frame (Frames): rows counted from the current row, or a range of the
//   one sort key, both bounds included and the current row's peers inside;
// - rowNumber, rank, denseRank and ntile (ROW_NUMBER, RANK, DENSE_RANK, NTILE);
//   percentRank and cumulativeDistribution from RANK, CUME_DIST and the rows
//   of the partition, divided exactly and rounded once to 28 digits
//   (PostgreSQL's PERCENT_RANK and CUME_DIST themselves are double precision);
// - previous and next (LAG and LEAD with the offset and the default, which
//   PostgreSQL reads in the current row and only for a missing row);
// - count, sum, min, max, any and all over the frame (window aggregates, with
//   a predicate as FILTER), which the translator renders as over a group;
// - average, a sum and a count of the frame divided exactly (Decimals), and
//   first and last (FIRST_VALUE and LAST_VALUE), of an order the rows of the
//   frame are in or of any order of the whole partition.
// What takes more than one window, reads a function of one several times, or
// rounds or divides one, which PostgreSQL does in a subquery that reads no
// window, is computed over the rows with those functions held beside each
// (WindowRows): an average, a sum of decimals, first and last in an order of
// their own, a frame read from its sides (Frames, Sides).
// The window is left as it is, and runs in memory, when its function is one
// PostgreSQL computes otherwise: an aggregate of PureQLAggregates, which the
// translator does not know, but for the statistics that Statistics writes as
// a quotient of sums over the frame afterwards; when its frame cannot be
// written for PostgreSQL (Frames); and when a part of its value that not
// every row evaluates (a branch of if, a later operand of coalesce, and or
// or) aggregates what may fail (WindowFunctions). The translator refuses
// what it cannot translate (concatAll, countDistinct, first and last in an
// order the frame is not in, and the min and max of strings), which then runs in
// memory too.
internal static class Windows
{
    public static Expression? Rewritten(MethodCallExpression call)
    {
        if ((WindowRows.Filtered(call) ?? WindowRows.Selected(call)) is Expression over)
        {
            return over;
        }

        if (
            call.Method.DeclaringType != typeof(PureQLWindows)
            || call.Method.Name != nameof(PureQLWindows.Over)
            || !Recursion.IsQuery(call.Arguments[0].Type)
        )
        {
            return null;
        }

        // A lambda that is not written in place (a constant, a captured
        // variable) is not a part of the tree: the window stays as it is.
        if (
            Lambda(call.Arguments[1]) is not LambdaExpression partitionBy
            || Lambda(call.Arguments[2]) is not LambdaExpression orderBy
            || Lambda(call.Arguments[5]) is not LambdaExpression selector
            || !Keyed(orderBy, out LambdaExpression? key)
        )
        {
            return null;
        }

        Type element = call.Method.GetGenericArguments()[0];
        bool ordered = orderBy.Body != orderBy.Parameters[0];
        Type sorted = typeof(IOrderedEnumerable<>).MakeGenericType(element);

        // A frame that reads a row is no value: the window stays as it is.
        if (
            !Closed.TryValue(call.Arguments[4], out PureQLFrame? frame)
            || (ordered && !sorted.IsAssignableFrom(orderBy.Body.Type))
        )
        {
            return null;
        }

        Window[] sides =
        [
            .. Frames
                .Of(frame, ordered, key?.ReturnType)
                .Clauses()
                .Select(clause =>
                    Over(
                        element,
                        Partition(partitionBy, clause.Apart ? key : null, element),
                        ordered ? Order(orderBy, element) : null,
                        clause.Frame
                    )
                ),
        ];

        return sides.Length == 0
            ? null
            : Passed(
                call.Arguments[0],
                selector,
                sides,
                Over(
                    element,
                    Partition(partitionBy, null, element),
                    ordered ? Order(orderBy, element) : null,
                    null
                ),
                frame
            );
    }

    private static Window Over(
        Type element,
        LambdaExpression? partition,
        LambdaExpression? order,
        PostgreSqlFrame? frame
    )
    {
        return new Window(
            Expression.Parameter(
                typeof(PostgreSqlWindow<>).MakeGenericType(element),
                "window"
            ),
            partition,
            order,
            frame
        );
    }

    // The rows a window passes on, with the functions of the selector over
    // the one window of its frame, or over those of its sides; null when it
    // reads what PostgreSQL computes otherwise.
    private static Expression? Passed(
        Expression rows,
        LambdaExpression selector,
        IReadOnlyList<Window> sides,
        Window own,
        PureQLFrame frame
    )
    {
        ParameterExpression row = Expression.Parameter(
            rows.Type.GetGenericArguments()[0],
            "row"
        );
        WindowPlan plan = new(row, own, frame, Reached(selector, row));
        sides = [.. sides.Select(plan.Keyed)];
        Window over = sides[0] with
        {
            Parameter = Expression.Parameter(sides[0].Parameter.Type, "window"),
        };
        Expression? value = WindowFunctions.Rewritten(
            selector,
            row,
            over,
            plan,
            out IReadOnlyList<Window> sorted
        );
        IReadOnlyList<Window> windows = [plan.Framed(over), .. sorted];

        if (value is not null && sides.Count > 1)
        {
            value = Sides.Read(value, over.Parameter, sides);
            windows = [.. sides, .. sorted];
        }

        if (value is null)
        {
            return null;
        }

        WindowRows held = WindowRows.Of(rows);
        bool direct =
            windows.Count == 1
            && !plan.IsStaged
            && !Held.IsRounded(value, over.Parameter);
        bool movable = Rebased.Can(
            [
                value,
                .. windows.SelectMany(window => new[] { window.Partition, window.Order }),
                .. plan.Lambdas,
            ],
            row.Type
        );

        if (!((direct && held.IsRow && plan.IsEmpty) || movable))
        {
            return null;
        }

        held = plan.Over(held, sides);

        if (movable && windows.Any(Terms.Move))
        {
            Terms terms = new(row);
            value = terms.Visit(value);
            held = terms.Values.Count == 0 ? held : held.Computing(row, terms.Values);
        }

        if (direct)
        {
            return held.Passed(windows[0], row, value);
        }

        value = Read(ref held, windows, row, value, plan.Reached);
        return held.Passed(new Window(over.Parameter, null, null, null), row, value);
    }

    // The condition under which a row reaches the function of a selector, on
    // the row, or null where every row does.
    private static Expression? Reached(LambdaExpression selector, ParameterExpression row)
    {
        return WindowFunctions.Reached(selector) is ConditionalExpression value
            ? new CurrentRow(selector.Parameters[0], row).Visit(value.Test)
            : null;
    }

    private sealed class CurrentRow(ParameterExpression window, ParameterExpression row)
        : ExpressionVisitor
    {
        protected override Expression VisitMember(MemberExpression node)
        {
            return node.Expression == window ? row : base.VisitMember(node);
        }
    }

    // A value read from functions of several windows, or from one several
    // times: each window holds its functions beside the rows, and the value is
    // that of what they hold. A sum of integers past 64 bits fails where it is
    // held, so it is computed only for the rows that reach the function.
    public static Expression Read(
        ref WindowRows rows,
        IReadOnlyList<Window> windows,
        ParameterExpression row,
        Expression value,
        Expression? reached
    )
    {
        foreach (Window window in windows)
        {
            Held functions = new(window.Parameter);
            value = functions.Visit(value);

            if (functions.Values.Count > 0)
            {
                rows = rows.Holding(
                    window,
                    row,
                    [
                        .. functions.Values.Select(function =>
                            (
                                function.Name,
                                reached is not null && IsSumOfIntegers(function.Value)
                                    ? Expression.Condition(
                                        reached,
                                        function.Value,
                                        Expression.Default(function.Value.Type)
                                    )
                                    : Decimals.Held(function.Value)
                            )
                        ),
                    ]
                );
            }
        }

        return value;
    }

    private static bool IsSumOfIntegers(Expression function)
    {
        return function is MethodCallExpression { Method.Name: nameof(Enumerable.Sum) }
            && (Nullable.GetUnderlyingType(function.Type) ?? function.Type)
                == typeof(long);
    }

    // The first sort key, the one key of a range; false when a sort key is no
    // lambda of the tree (a captured delegate).
    private static bool Keyed(LambdaExpression orderBy, out LambdaExpression? key)
    {
        key = null;
        Expression body = orderBy.Body;

        while (body is MethodCallExpression { Arguments.Count: >= 2 } sort)
        {
            if (Lambda(sort.Arguments[1]) is not LambdaExpression selector)
            {
                return false;
            }

            key = selector;
            body = sort.Arguments[0];
        }

        return true;
    }

    // The lambda an argument is, itself or quoted, or none.
    private static LambdaExpression? Lambda(Expression argument)
    {
        return argument switch
        {
            LambdaExpression lambda => lambda,
            UnaryExpression { Operand: LambdaExpression quoted } => quoted,
            _ => null,
        };
    }

    // The partition keys, a tuple of the row's values, as an object; none (the
    // empty tuple) is one partition of every row. With a key, the rows whose
    // key is null are apart from the others.
    private static LambdaExpression? Partition(
        LambdaExpression partitionBy,
        LambdaExpression? key,
        Type element
    )
    {
        ParameterExpression row = partitionBy.Parameters[0];
        Expression keys = partitionBy.Body;

        if (key is not null)
        {
            Rebased moved = new(element, element, value => value);
            moved.Set(key.Parameters[0], row);
            Expression value = moved.Visit(key.Body);
            keys = Tuples.Of([
                .. Tuples.Values(keys),
                Expression.Equal(value, Expression.Constant(null, value.Type)),
            ]);
        }

        return keys.Type == typeof(ValueTuple)
            ? null
            : Expression.Lambda(
                typeof(Func<,>).MakeGenericType(element, typeof(object)),
                Expression.Convert(keys, typeof(object)),
                row
            );
    }

    // The sorted rows of the partition, OrderBy of them followed by ThenBy.
    private static LambdaExpression Order(LambdaExpression orderBy, Type element)
    {
        Type rows = typeof(IEnumerable<>).MakeGenericType(element);
        Type sorted = typeof(IOrderedEnumerable<>).MakeGenericType(element);

        return Expression.Lambda(
            typeof(Func<,>).MakeGenericType(rows, sorted),
            orderBy.Body,
            orderBy.Parameters
        );
    }
}
