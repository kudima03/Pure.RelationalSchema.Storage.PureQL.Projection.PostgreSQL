using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The aggregates of a frame PostgreSQL has no window function for, read from
// those it has, over rows that hold a number computed for each (WindowPlan):
//
// - first and last in an order the rows of the frame are not in, or with a
//   predicate, and min and max of strings, which are the first and the last of
//   the values that are not null in the order of code points: the rows of the
//   partition are numbered in that order, the row taken is the one with the
//   least number in the frame, MIN(number) FILTER (WHERE ...), and LAG reads its
//   value from the row that many places before, or after, in that order. The
//   rows equal on every key of the order are numbered in the order of the
//   window, as the interpreter takes them.
// - countDistinct: a frame that holds the rows of the partition from the first,
//   or up to the last, holds a value if it holds the first, or the last, row
//   with it, so those rows are marked and counted: COUNT(*) FILTER (WHERE
//   marked). A frame that moves on both sides may hold any of the rows with a
//   value: the values are numbered, DENSE_RANK, and the frame's array of the
//   numbers is grouped.
// - concatAll: the values of the frame are an array, ARRAY_AGG, which comes in
//   the order of its window, so where that is the order of the values, they
//   are joined as they are, the first row with a value marked for the distinct
//   ones. A frame of the window in another order, and one that moves away from
//   the first row with a value, need the array sorted or grouped where it is
//   joined, which the translator does not write: those stay in memory.
internal sealed class FrameAggregates(
    ParameterExpression origin,
    ParameterExpression row,
    Window over,
    WindowPlan plan,
    ICollection<Window> later,
    Func<Expression, Expression> visit
)
{
    // The value of an aggregate, or null for any other call.
    public Expression? Of(MethodCallExpression node)
    {
        return node.Method.DeclaringType != typeof(Enumerable)
            ? null
            : node.Method.Name switch
            {
                nameof(Enumerable.FirstOrDefault) => First(node),
                nameof(Enumerable.Min) or nameof(Enumerable.Max) => Extreme(node),
                nameof(Enumerable.LongCount) => Count(node),
                _ => null,
            };
    }

    // concatAll, string.Join(separator, values), or null for any other call.
    public Expression? Joined(MethodCallExpression node)
    {
        if (
            node.Method.DeclaringType != typeof(string)
            || node.Method.Name != nameof(string.Join)
            || node.Arguments is not [Expression separator, Expression rows]
            || !Read(rows, out Values? values)
        )
        {
            return null;
        }

        if (
            !plan.IsPartition
            && (
                !Sort.IsFirst(values.Order, plan.Order, false)
                || (values.IsDistinct && !plan.IsGrowing)
            )
        )
        {
            return null;
        }

        plan.IsStaged = true;
        Expression value = Held(Counted(values));
        Sort[] order = [.. values.Order, .. plan.Order];
        Window window = over;

        if (plan.IsPartition)
        {
            window = plan.Parted([], order, PostgreSqlFrame.Rows(null, null));
            later.Add(window);
        }

        return Expression.Call(
            ((Func<string?, string?[], string>)string.Join).Method,
            visit(separator),
            Array(
                window,
                values.IsDistinct
                    ? Marked(value, plan.IsPartition ? order : null)
                    : Expression.Not(WindowPlan.IsNull(value)),
                value
            )
        );
    }

    private Expression? Count(MethodCallExpression node)
    {
        if (
            node.Arguments is not [MethodCallExpression distinct]
            || distinct.Method.Name != nameof(Enumerable.Distinct)
            || !Read(distinct, out Values? values)
            || values.Order.Count > 0
        )
        {
            return null;
        }

        Expression value = Held(Counted(values));

        if (plan.IsPartition || plan.IsGrowing || plan.IsShrinking)
        {
            return plan.Call(
                nameof(Enumerable.LongCount),
                WindowPlan.Rows(over.Parameter),
                plan.Of(Marked(value, plan.IsPartition ? plan.Order : null))
            );
        }

        plan.IsStaged = true;
        Sort order = plan.Sorted(value, false);
        Expression number = plan.Hold(
            window =>
                Expression.Call(
                    typeof(PostgreSqlWindows),
                    nameof(PostgreSqlWindows.DenseRank),
                    [row.Type],
                    window.Parameter
                ),
            plan.Parted(
                [],
                [
                    value.Type == typeof(string)
                        ? order with
                        {
                            Comparer = [Expression.Constant(PostgreSqlCollation.C)],
                        }
                        : order,
                ],
                null
            )
        );
        ParameterExpression other = Expression.Parameter(number.Type, "number");
        Expression groups = Grouped(
            Array(over, Expression.Not(WindowPlan.IsNull(value)), number),
            Expression.Lambda(other, other)
        );
        return Expression.Call(
            typeof(Enumerable),
            nameof(Enumerable.LongCount),
            [Element(groups)],
            groups
        );
    }

    // Whether a row is the one that stands for its value, not null, in every
    // frame that holds the value: the first row with it in an order, or, in that
    // of the window, the first or the last the frames grow to hold.
    private Expression Marked(Expression value, IReadOnlyList<Sort>? order)
    {
        Expression place = plan.Hold(
            plan.Number,
            plan.Parted(
                plan.Apart is Expression apart ? [apart, value] : [value],
                order ?? [plan.Sorted(plan.Position, !plan.IsGrowing)],
                null
            )
        );

        return Expression.AndAlso(
            Expression.Not(WindowPlan.IsNull(value)),
            Expression.Equal(place, Expression.Constant(1L))
        );
    }

    // The values of the rows kept of a frame, in the order of its window.
    private Expression Array(Window window, Expression kept, Expression value)
    {
        return Expression.Call(
            typeof(Enumerable),
            nameof(Enumerable.ToArray),
            [value.Type],
            Expression.Call(
                typeof(Enumerable),
                nameof(Enumerable.Select),
                [row.Type, value.Type],
                plan.Call(
                    nameof(Enumerable.Where),
                    WindowPlan.Rows(window.Parameter),
                    plan.Of(kept)
                ),
                plan.Of(value)
            )
        );
    }

    private static MethodCallExpression Grouped(Expression values, LambdaExpression key)
    {
        return Expression.Call(
            typeof(Enumerable),
            nameof(Enumerable.GroupBy),
            [key.Parameters[0].Type, key.ReturnType],
            values,
            key
        );
    }

    private static Type Element(Expression sequence)
    {
        return sequence.Type.GetGenericArguments()[0];
    }

    private Expression? First(MethodCallExpression node)
    {
        return
            node.Arguments is [MethodCallExpression select]
            && IsOperator(select, nameof(Enumerable.Select))
            && select.Arguments[1] is LambdaExpression selector
            && Read(select.Arguments[0], out Values? values)
            && !values.IsDistinct
            && values.Value == row
            ? Taken(
                values.Kept is null ? null : Held(values.Kept),
                values.Order,
                selector
            )
            : null;
    }

    // min and max of strings, by the comparer of their code points.
    private Expression? Extreme(MethodCallExpression node)
    {
        if (
            node.Type != typeof(string)
            || node.Arguments is not [Expression rows, ConstantExpression comparer]
            || !Read(rows, out Values? values)
            || values.Order.Count > 0
            || values.IsDistinct
        )
        {
            return null;
        }

        Expression value = Held(Counted(values));

        return Taken(
            Expression.Not(WindowPlan.IsNull(value)),
            [
                new Sort(
                    plan.Of(value),
                    [comparer],
                    node.Method.Name == nameof(Enumerable.Max)
                ),
            ],
            plan.Of(value)
        );
    }

    // The value of the first of the rows kept, all where there is no condition,
    // in an order, or the default where none is.
    private Expression Taken(
        Expression? kept,
        IReadOnlyList<Sort> order,
        LambdaExpression selector
    )
    {
        Expression number = plan.Hold(
            plan.Number,
            plan.Parted([], [.. order, .. plan.Order], null)
        );
        Expression rows = WindowPlan.Rows(over.Parameter);
        Expression first = plan.Extreme(
            nameof(Enumerable.Min),
            kept is null
                ? rows
                : plan.Call(nameof(Enumerable.Where), rows, plan.Of(kept)),
            number
        );
        Window ordered = plan.Parted([], [plan.Sorted(number, false)], null);
        later.Add(ordered);

        // A partition of more rows than an int counts fails the statement.
        Expression places = Expression.Convert(
            Expression.Subtract(number, Expression.Coalesce(first, number)),
            typeof(int)
        );
        Expression value = Parts.Read(
            selector,
            part =>
                Expression.Call(
                    typeof(PostgreSqlWindows),
                    nameof(PostgreSqlWindows.Lag),
                    [row.Type, part.ReturnType],
                    ordered.Parameter,
                    visit(part),
                    places,
                    Expression.Default(part.ReturnType)
                )
        );

        return kept is null
            ? value
            : Expression.Condition(
                WindowPlan.IsNull(first),
                Expression.Default(value.Type),
                value
            );
    }

    // A sort key, computed only for the rows sorted where it may fail.
    private Sort Guarded(Expression? kept, Sort sort)
    {
        return kept is null || !Fallible.Is(sort.Key.Body)
            ? sort
            : sort with
            {
                Key = plan.Of(
                    Expression.Condition(
                        kept,
                        Shape.Of(sort.Key, row),
                        Expression.Default(sort.Key.ReturnType)
                    )
                ),
            };
    }

    // A value beside each row, held by a name unless it is one already.
    private Expression Held(Expression value)
    {
        return value is ParameterExpression
            ? value
            : plan.Hold(_ => value, plan.Parted([], [], null));
    }

    // The value of a row an aggregate counts, or null for a row it does not.
    private static Expression Counted(Values values)
    {
        Expression value = WindowPlan.IsNullable(values.Value.Type)
            ? values.Value
            : Expression.Convert(
                values.Value,
                typeof(Nullable<>).MakeGenericType(values.Value.Type)
            );

        return values.Kept is null
            ? value
            : Expression.Condition(
                values.Kept,
                value,
                Expression.Constant(null, value.Type)
            );
    }

    // What the operators over the rows of the frame read of each: the
    // condition of Where, the value of Select and the sorts.
    private bool Read(Expression rows, [NotNullWhen(true)] out Values? values)
    {
        values = null;

        if (rows is MemberExpression { Expression: ParameterExpression window } frame)
        {
            values =
                window == origin && frame.Member.Name == nameof(PureQLWindow<>.Rows)
                    ? new Values(null, row, [], false)
                    : null;
            return values is not null;
        }

        IReadOnlyList<Sort> order = Sort.Of(rows, out Expression root);

        if (order.Count > 0)
        {
            values =
                Read(root, out Values? unsorted) && unsorted.Value == row
                    ? unsorted with
                    {
                        Order =
                        [
                            .. order.Select(sort =>
                                Guarded(
                                    unsorted.Kept,
                                    sort with
                                    {
                                        Key = (LambdaExpression)visit(sort.Key),
                                    }
                                )
                            ),
                        ],
                    }
                    : null;
            return values is not null;
        }

        if (
            rows is MethodCallExpression { Method.Name: nameof(Enumerable.Distinct) } all
            && all.Arguments.Count == 1
        )
        {
            values = Read(all.Arguments[0], out Values? every)
                ? every with
                {
                    IsDistinct = true,
                }
                : null;
            return values is not null;
        }

        if (
            rows is not MethodCallExpression call
            || call.Arguments is not [Expression source, LambdaExpression lambda]
            || !Read(source, out Values? read)
            || read.IsDistinct
        )
        {
            return false;
        }

        Expression body = Shape.Of((LambdaExpression)visit(lambda), read.Value);
        values =
            IsOperator(call, nameof(Enumerable.Select)) ? read with { Value = body }
            : IsOperator(call, nameof(Enumerable.Where))
                ? read with
                {
                    Kept = read.Kept is null ? body : Fallible.Both(read.Kept, body),
                }
            : null;
        return values is not null;
    }

    private static bool IsOperator(MethodCallExpression call, string name)
    {
        return call.Method.DeclaringType == typeof(Enumerable)
            && call.Method.Name == name
            && call.Arguments.Count == 2;
    }

    // Which rows an aggregate reads, all where there is no condition, the value
    // it reads of each, the order it reads them in, and whether it reads each value
    // once.
    private sealed record Values(
        Expression? Kept,
        Expression Value,
        IReadOnlyList<Sort> Order,
        bool IsDistinct
    );
}
