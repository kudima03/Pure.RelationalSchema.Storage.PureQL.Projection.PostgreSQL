using System.Collections;
using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// What the rows hold before a window function is computed over them, each
// value by a name (WindowRows), and only what the function asked for:
//
// - Position, the place of a row in its ordered partition. The rows of a frame
//   are counted by it where another stage counts them too: PostgreSQL sorts the
//   rows equal on every sort key differently for each window, so two windows
//   in one order need not agree on which of them come first;
// - Needed, whether the specification evaluates the function's operands for a
//   row. It evaluates a function under if, coalesce, and and or for the rows
//   that reach it only, with the operands of the rows of their frames, and
//   PostgreSQL one of every row with those of every row. So an operand that
//   may fail is computed under CASE WHEN needed: for the rows in the frame of a
//   row that reaches the function. Where the frame is the partition, those are
//   the partitions with such a row. Otherwise a frame is a run of positions
//   around its row, from a first to a last which never go back from one row to
//   the next, so a row is in the frame of a reaching one before it, or itself,
//   if the greatest last position of those is not before its own, and in that
//   of one after it if the least first position of those is not after it.
// - Any, whether a row reaches the function at all: a key of the window that
//   may fail is computed for every row then, and for none otherwise;
// - what else a function is read from (FrameAggregates), in stages of its own.
internal sealed class WindowPlan
{
    private readonly ParameterExpression _row;

    private readonly Window _own;

    private readonly PureQLFrame _frame;

    private readonly List<(
        Window Window,
        ParameterExpression Name,
        Expression Value
    )> _stages = [];

    private ParameterExpression? _position;

    private ParameterExpression? _needed;

    private ParameterExpression? _any;

    // The window with the partition and the order of the function, the frame
    // of it, and the condition under which a row reaches it, or none.
    public WindowPlan(
        ParameterExpression row,
        Window own,
        PureQLFrame frame,
        Expression? reached
    )
    {
        _row = row;
        _frame = frame;
        Reached = reached;
        _own = Keyed(own);
    }

    public Expression? Reached { get; }

    public bool IsPartition => !_frame.IsRows && !_frame.IsRange;

    public bool IsEmpty =>
        _position is null && _needed is null && _any is null && _stages.Count == 0;

    // Whether what a function reads is computed from the rows of the frame in a
    // subquery, where PostgreSQL computes no window function: the rows hold
    // it first.
    public bool IsStaged { get; set; }

    // What the stages compute, beside the function itself.
    public IEnumerable<Expression?> Lambdas =>
        _stages.SelectMany(stage =>
            new[] { stage.Value, stage.Window.Partition, stage.Window.Order }
        );

    // Whether the frame holds every row of the partition up to the current one,
    // or from it on.
    public bool IsGrowing => _frame.Preceding is null;

    public bool IsShrinking => _frame.Following is null;

    // The sorts of the window.
    public IReadOnlyList<Sort> Order => Sort.Of(_own.Order?.Body, out _);

    // Whether the rows whose range key is null are in no frame of the others.
    public Expression? Apart =>
        _frame.IsRange
        && Order[0].Key is LambdaExpression key
        && IsNullable(key.ReturnType)
            ? IsNull(Shape.Of(key, _row))
            : null;

    public Expression Position =>
        _position ??= Expression.Parameter(typeof(long), "position");

    // An operand of the function, where a row that reaches the function reads
    // it: itself where it cannot fail, or every row reaches the function.
    public Expression Operand(Expression operand)
    {
        return Reached is null || !Fallible.Is(operand)
            ? operand
            : Under(_needed ??= Expression.Parameter(typeof(bool), "needed"), operand);
    }

    // A window with keys that are computed only if a row reaches the function.
    public Window Keyed(Window window)
    {
        return
            Reached is null
            || (!Keys.MayFail(window.Partition) && !Keys.MayFail(window.Order))
            ? window
            : window with
            {
                Partition = Guarded(window.Partition),
                Order = Guarded(window.Order),
            };
    }

    // A window of the function's frame, its rows counted by their position
    // where another stage counts them.
    public Window Framed(Window window)
    {
        return _frame.IsRows && _position is not null
            ? window with
            {
                Order = By([Sorted(Position, false)]),
            }
            : window;
    }

    // The rows with all that was asked for held beside each. The sides are the
    // windows the frame is read from.
    public WindowRows Over(WindowRows rows, IReadOnlyList<Window> sides)
    {
        if (_any is not null)
        {
            Window all = Over(null, null, null);
            rows = rows.Holding(all, _row, [(_any, Reaching(all))]);
        }

        ParameterExpression reaches = Expression.Parameter(typeof(bool), "reaches");

        if (_position is not null || (_needed is not null && !IsPartition))
        {
            rows = rows.Holding(
                _own,
                _row,
                _needed is null
                    ? [((ParameterExpression)Position, Number(_own))]
                    : [((ParameterExpression)Position, Number(_own)), (reaches, Reached!)]
            );
        }

        if (_needed is not null)
        {
            rows = IsPartition ? Partitions(rows, _needed) : Frames(rows, sides, reaches);
        }

        return _stages.Aggregate(
            rows,
            (held, stage) => held.Holding(stage.Window, _row, [(stage.Name, stage.Value)])
        );
    }

    // A value of a row, or of a window of the partition, held beside each row by
    // its name.
    public ParameterExpression Hold(Func<Window, Expression> value, Window window)
    {
        Expression held = value(window);
        ParameterExpression name = Expression.Parameter(held.Type, "held");
        _stages.Add((window, name, held));
        return name;
    }

    // A window over the partition of the function, or over the parts of it that
    // are equal on some values, in an order.
    public Window Parted(
        IEnumerable<Expression> values,
        IReadOnlyList<Sort> order,
        PostgreSqlFrame? frame
    )
    {
        ParameterExpression other = Expression.Parameter(_row.Type, "other");
        Expression[] keys = [.. values.Select(value => Moved(value, other))];

        return Over(
            keys.Length == 0
                ? _own.Partition
                : Expression.Lambda(
                    typeof(Func<,>).MakeGenericType(_row.Type, typeof(object)),
                    Expression.Convert(
                        Tuples.Of([
                            .. _own.Partition is LambdaExpression partition
                                ? Tuples.Values(
                                    Shape.Of(
                                        Expression.Lambda(
                                            ((UnaryExpression)partition.Body).Operand,
                                            partition.Parameters
                                        ),
                                        other
                                    )
                                )
                                : [],
                            .. keys,
                        ]),
                        typeof(object)
                    ),
                    other
                ),
            By(order),
            frame
        );
    }

    // A sort of the rows by a value of each.
    public Sort Sorted(Expression value, bool descending)
    {
        return new Sort(Of(value), [], descending);
    }

    // The place of a row in the order of a window.
    public MethodCallExpression Number(Window window)
    {
        return Expression.Call(
            typeof(PostgreSqlWindows),
            nameof(PostgreSqlWindows.RowNumber),
            [_row.Type],
            window.Parameter
        );
    }

    // A value of a row, read of any row of a window.
    public LambdaExpression Of(Expression value)
    {
        ParameterExpression other = Expression.Parameter(_row.Type, "other");
        return Expression.Lambda(Moved(value, other), other);
    }

    public MethodCallExpression Extreme(string name, Expression rows, Expression value)
    {
        return Call(name, rows, Of(Expression.Convert(value, typeof(long?))));
    }

    public MethodCallExpression Call(string name, Expression rows, Expression lambda)
    {
        return Expression.Call(typeof(Enumerable), name, [_row.Type], rows, lambda);
    }

    public static MemberExpression Rows(ParameterExpression window)
    {
        return Expression.Property(window, nameof(PostgreSqlWindow<>.Rows));
    }

    public static bool IsNullable(Type type)
    {
        return !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;
    }

    public static BinaryExpression IsNull(Expression value)
    {
        return Expression.Equal(value, Expression.Constant(null, value.Type));
    }

    // A value of a row computed under a condition, a tuple by its items, and the
    // default of its type otherwise.
    private static Expression Under(Expression condition, Expression value)
    {
        return value is NewExpression tuple && Tuples.Is(tuple.Type)
                ? tuple.Update(tuple.Arguments.Select(item => Under(condition, item)))
            : Fallible.Is(value)
                ? Expression.Condition(
                    condition,
                    InCalendar(value),
                    Expression.Default(value.Type)
                )
            : value;
    }

    // A date or a datetime that is computed, which fails beyond the years 0001 to
    // 9999 where the function only compares it too: PostgreSQL's go on.
    public static Expression InCalendar(Expression value)
    {
        Type type = IsNullable(value.Type)
            ? value.Type
            : typeof(Nullable<>).MakeGenericType(value.Type);

        return
            Fallible.Is(value) && OrderStatistic.Within(type) is LambdaExpression within
            ? Converted(Shape.Of(within, Converted(value, type)), value.Type)
            : value;
    }

    private static Expression Converted(Expression value, Type type)
    {
        return value.Type == type ? value : Expression.Convert(value, type);
    }

    private LambdaExpression? Guarded(LambdaExpression? keys)
    {
        _any ??= Expression.Parameter(typeof(bool), "any");
        return keys is null
            ? null
            : (LambdaExpression)new Keys(key => Under(_any, key)).Visit(keys);
    }

    // Whether a row of the window reaches the function.
    private MethodCallExpression Reaching(Window window)
    {
        return Call(nameof(Enumerable.Any), Rows(window.Parameter), Of(Reached!));
    }

    private Expression Moved(Expression value, ParameterExpression other)
    {
        Rebased moved = new(_row.Type, _row.Type, row => row);
        moved.Set(_row, other);
        return moved.Visit(value);
    }

    // The rows with whether their partition has a row that reaches the function.
    private WindowRows Partitions(WindowRows rows, ParameterExpression needed)
    {
        Window partition = Over(_own.Partition, null, null);
        return rows.Holding(partition, _row, [(needed, Reaching(partition))]);
    }

    // The rows with whether they are in the frame of one that reaches the
    // function: the first and the last position of the frame of each row, then
    // the greatest last one up to the row and the least first one from it on.
    private WindowRows Frames(
        WindowRows rows,
        IReadOnlyList<Window> sides,
        ParameterExpression reaches
    )
    {
        ParameterExpression frame = Expression.Parameter(
            sides[0].Parameter.Type,
            "window"
        );
        Window[] windows =
        [
            .. sides.Select(side =>
                Framed(sides.Count == 1 ? side with { Parameter = frame } : side)
            ),
        ];
        Expression bounds = Tuples.Of([
            Extreme(nameof(Enumerable.Min), Rows(frame), Position),
            Extreme(nameof(Enumerable.Max), Rows(frame), Position),
        ]);
        bounds = Windows.Read(
            ref rows,
            windows,
            _row,
            sides.Count == 1 ? bounds : Sides.Read(bounds, frame, sides)!,
            null
        );
        IReadOnlyList<Expression> ends = [.. Tuples.Values(bounds)];

        PostgreSqlFrame growing = PostgreSqlFrame.Rows(null, 0);
        Window before = Over(_own.Partition, By([Sorted(Position, false)]), growing);
        Window after = Over(_own.Partition, By([Sorted(Position, true)]), growing);
        ParameterExpression last = Expression.Parameter(typeof(long?), "last");
        Expression position = Expression.Convert(Position, typeof(long?));
        Expression reaching(Window window)
        {
            return Call(nameof(Enumerable.Where), Rows(window.Parameter), Of(reaches));
        }

        return rows.Holding(
                before,
                _row,
                [(last, Extreme(nameof(Enumerable.Max), reaching(before), ends[1]))]
            )
            .Holding(
                after,
                _row,
                [
                    (
                        _needed!,
                        Expression.OrElse(
                            Expression.GreaterThanOrEqual(last, position),
                            Expression.LessThanOrEqual(
                                Extreme(nameof(Enumerable.Min), reaching(after), ends[0]),
                                position
                            )
                        )
                    ),
                ]
            );
    }

    private Window Over(
        LambdaExpression? partition,
        LambdaExpression? order,
        PostgreSqlFrame? frame
    )
    {
        return new Window(
            Expression.Parameter(_own.Parameter.Type, "window"),
            partition,
            order,
            frame
        );
    }

    // The rows sorted, or as they come without a sort.
    private LambdaExpression? By(IReadOnlyList<Sort> order)
    {
        if (order.Count == 0)
        {
            return null;
        }

        ParameterExpression rows = Expression.Parameter(
            typeof(IEnumerable<>).MakeGenericType(_row.Type),
            "partition"
        );

        return Expression.Lambda(
            order.Aggregate(
                (Expression)rows,
                (sorted, sort) =>
                    Expression.Call(
                        typeof(Enumerable),
                        (sorted == rows ? "OrderBy" : "ThenBy")
                            + (sort.Descending ? "Descending" : string.Empty),
                        [_row.Type, sort.Key.ReturnType],
                        [sorted, sort.Key, .. sort.Comparer]
                    )
            ),
            rows
        );
    }

    // The keys of a partition or an order, one by one.
    private sealed class Keys(Func<Expression, Expression> written) : ExpressionVisitor
    {
        public static bool MayFail(LambdaExpression? keys)
        {
            bool found = false;
            _ = new Keys(key =>
            {
                found |= Fallible.Is(key);
                return key;
            }).Visit(keys);
            return found;
        }

        // The keys of a partition are one object, those of an order each a lambda
        // over a row in one over the rows.
        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            return node.Parameters[0].Type.IsAssignableTo(typeof(IEnumerable))
                ? base.VisitLambda(node)
                : node.Update(
                    node.Body is UnaryExpression { NodeType: ExpressionType.Convert } keys
                    && keys.Type == typeof(object)
                        ? keys.Update(written(keys.Operand))
                        : written(node.Body),
                    node.Parameters
                );
        }
    }
}
