using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The selector of a window, window => (window.Row, value) over a
// PureQLWindow, as the selector of PostgreSqlWindows.Over, (row, window) =>
// (row, value) over a PostgreSqlWindow: the current row is the row, the rows
// of the frame are the marker window's Rows (aggregated by LINQ, which the
// translator renders as window aggregates), RowNumber, Rank and DenseRank its
// functions of the same name, Ntile(buckets) NTILE, and previous / next,
// window.Has(shift) ? operand(window.At(shift)) : default(window.Row), LAG or
// LEAD of the operand by the offset with the default (window.Has(shift)
// alone, of a boolean that is always true, that of true), PercentRank and
// CumulativeDistribution exact ratios over the whole partition. Average is
// the exact quotient of the sum and the count of the values that are not null
// (Quotients), as AVG of numeric keeps about 20 significant digits; one of a
// quotient, whose digits PostgreSQL cuts elsewhere, is not exact. first and
// last, the first of the frame's rows in an order of their own, are
// FIRST_VALUE and LAST_VALUE: over the frame, for the order of the window or
// its first keys, or the reverse of them; over the whole partition, for any
// order, in a window of that order. Anything PostgreSQL would compute
// otherwise than the specification leaves the selector as it is (null): the
// ratios over another frame, and any other read of the window.
//
// The specification evaluates lazily: if only the branch it takes, coalesce,
// and and or up to the operand that decides them. The interpreter writes
// that into the selector (window => (window.Row, condition ? aggregate :
// null)), and so does the SQL, as CASE; but PostgreSQL computes a window
// function for every row of the query before any CASE reads it, with the
// expressions it aggregates. So where the selector reads the frame in a part
// that not every row evaluates, what PostgreSQL computes per row of the frame
// (a selector, a predicate, the operand of previous or next) must be unable
// to fail (Fallible); otherwise the window stays as it is, and a row that
// does not evaluate a division by zero does not fail the query. A function
// every row evaluates too, as the mean of dates a check for null reads before
// it is rounded, is computed for every row by the specification as well.
internal sealed class WindowFunctions : ExpressionVisitor
{
    private readonly ParameterExpression _origin;

    private readonly ParameterExpression _row;

    private readonly Window _over;

    private readonly bool _partition;

    // The windows first and last are read from beside the one they are over.
    private readonly List<Window> _sorted = [];

    // The functions every row evaluates.
    private readonly List<MethodCallExpression> _eager = [];

    private bool _kept;

    // Whether the part being visited is one not every row evaluates.
    private bool _lazy;

    private WindowFunctions(
        ParameterExpression origin,
        ParameterExpression row,
        Window over,
        bool partition
    )
    {
        _origin = origin;
        _row = row;
        _over = over;
        _partition = partition;
    }

    private ParameterExpression Over => _over.Parameter;

    // The selector over the marker's window, and over the windows sorted by
    // first and last, or null; partition says the frame is the whole
    // partition, which percentRank and cumulativeDistribution count the rows
    // of, and first and last take one of.
    public static Expression? Rewritten(
        LambdaExpression selector,
        ParameterExpression row,
        Window over,
        bool partition,
        out IReadOnlyList<Window> sorted
    )
    {
        WindowFunctions functions = new(selector.Parameters[0], row, over, partition);
        Expression body = functions.Visit(selector.Body);
        sorted = functions._sorted;
        return functions._kept ? null : body;
    }

    // rows.Sum(selector) of decimals.
    public static MethodCallExpression Sum(Expression rows, LambdaExpression selector)
    {
        return Expression.Call(
            typeof(Enumerable),
            nameof(Enumerable.Sum),
            [selector.Parameters[0].Type],
            rows,
            selector
        );
    }

    protected override Expression VisitParameter(ParameterExpression node)
    {
        _kept |= node == _origin;
        return node;
    }

    protected override Expression VisitMember(MemberExpression node)
    {
        if (node.Expression != _origin)
        {
            return base.VisitMember(node);
        }

        switch (node.Member.Name)
        {
            case nameof(PureQLWindow<>.Row):
                return _row;
            case nameof(PureQLWindow<>.Rows):
                return Expression.Property(Over, nameof(PostgreSqlWindow<>.Rows));
            case nameof(PureQLWindow<>.RowNumber):
                return Function(nameof(PostgreSqlWindows.RowNumber));
            case nameof(PureQLWindow<>.Rank):
                return Function(nameof(PostgreSqlWindows.Rank));
            case nameof(PureQLWindow<>.DenseRank):
                return Function(nameof(PostgreSqlWindows.DenseRank));
            // Without an order every row is a peer of every other.
            case nameof(PureQLWindow<>.PercentRank)
                when _partition && _over.Order is null:
                return Expression.Constant(0m);
            case nameof(PureQLWindow<>.CumulativeDistribution)
                when _partition && _over.Order is null:
                return Expression.Constant(1m);
            case nameof(PureQLWindow<>.PercentRank) when _partition:
                return Ratio(
                    Expression.Subtract(Function(nameof(PostgreSqlWindows.Rank)), One),
                    Expression.Subtract(Rows(), One)
                );
            case nameof(PureQLWindow<>.CumulativeDistribution) when _partition:
                return Ratio(Peers(), Rows());
            default:
                _kept = true;
                return node;
        }
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        if (!_lazy)
        {
            _eager.Add(node);
            return Function(node);
        }

        _lazy = !_eager.Exists(function => Same.Is(function, node));
        Expression visited = Function(node);
        _lazy = true;
        return visited;
    }

    private Expression Function(MethodCallExpression node)
    {
        if (
            node.Method.DeclaringType == typeof(Enumerable)
            && node.Method.Name == nameof(Enumerable.Average)
        )
        {
            return Average(node);
        }

        if ((First(node) ?? Statistic(node)) is Expression value)
        {
            return value;
        }

        if (
            node.Object == _origin
            && node.Method.Name == nameof(PureQLWindow<>.Has)
            && Shift(node, out long shift)
        )
        {
            return Neighbour(
                shift,
                Expression.Constant(true),
                Expression.Parameter(_row.Type, "other"),
                Expression.Constant(false)
            );
        }

        if (node.Object != _origin || node.Method.Name != nameof(PureQLWindow<>.Ntile))
        {
            return base.VisitMethodCall(node);
        }

        // NTILE takes an int: more buckets than that are more than the rows of
        // any partition, where every row is its own bucket in both. Buckets
        // read from a row are no value, and the window stays as it is.
        return !Closed.TryValue(node.Arguments[0], out long buckets) || buckets < 1
            ? Kept(node)
            : Expression.Convert(
                Expression.Call(
                    Marker(nameof(PostgreSqlWindows.Ntile)),
                    Over,
                    Expression.Constant((int)Math.Min(buckets, int.MaxValue))
                ),
                typeof(long)
            );
    }

    // average(selector): the sum of the values over the number of those that
    // are not null, null for none.
    private Expression Average(MethodCallExpression node)
    {
        if (
            node.Type != typeof(decimal?)
            || node.Arguments is not [Expression source, LambdaExpression selector]
            || Quotient.In(selector.Body)
        )
        {
            return Kept(node);
        }

        Expression rows = Visit(source);
        LambdaExpression value = (LambdaExpression)Visit(selector);

        return Quotients.Of(
            Sum(rows, value),
            Expression.Call(
                typeof(Enumerable),
                nameof(Enumerable.LongCount),
                [_row.Type],
                rows,
                Expression.Lambda(
                    Expression.NotEqual(
                        value.Body,
                        Expression.Constant(null, value.ReturnType)
                    ),
                    value.Parameters
                )
            )
        );
    }

    // A statistic of the values of the frame's rows, or null for any other
    // call. One of quotients is computed from other digits (Quotient).
    private Expression? Statistic(MethodCallExpression node)
    {
        return
            node.Method.DeclaringType == typeof(PureQLAggregates)
            && node.Type == typeof(decimal?)
            && node.Arguments.Count == 1
            && Selected(node, out Expression? rows, out LambdaExpression? selector)
            && !Quotient.In(selector.Body)
            ? Moments.Statistic(
                node.Method.Name,
                Visit(rows),
                (LambdaExpression)Visit(selector)
            )
            : null;
    }

    // first and last, rows.OrderBy(...).Select(value).FirstOrDefault(), of
    // the frame's own rows; null for any other call, and for an order the
    // rows of the frame are not in.
    private Expression? First(MethodCallExpression node)
    {
        if (
            node.Method.DeclaringType != typeof(Enumerable)
            || node.Method.Name != nameof(Enumerable.FirstOrDefault)
            || !Selected(node, out Expression? rows, out LambdaExpression? selector)
            || Sort.Of(rows, out Expression root) is not { Count: > 0 } order
            || root is not MemberExpression { Member.Name: nameof(PureQLWindow<>.Rows) }
        )
        {
            return null;
        }

        IReadOnlyList<Sort> window = Sort.Of(_over.Order?.Body, out _);

        if (Sort.IsFirst(order, window, false))
        {
            return Valued(nameof(PostgreSqlWindows.FirstValue), _over, selector);
        }

        if (Sort.IsFirst(order, window, true))
        {
            return Valued(nameof(PostgreSqlWindows.LastValue), _over, selector);
        }

        if (!_partition)
        {
            return null;
        }

        ParameterExpression partition = Expression.Parameter(
            typeof(IEnumerable<>).MakeGenericType(_row.Type),
            "partition"
        );
        Window sorted = new(
            Expression.Parameter(Over.Type, "window"),
            _over.Partition,
            Expression.Lambda(
                Sort.Over(partition, (MethodCallExpression)Visit(rows)),
                partition
            ),
            PostgreSqlFrame.Rows(null, null)
        );
        _sorted.Add(sorted);
        return Valued(nameof(PostgreSqlWindows.FirstValue), sorted, selector);
    }

    // What a call reads, rows.Select(selector).
    private static bool Selected(
        MethodCallExpression node,
        [NotNullWhen(true)] out Expression? rows,
        [NotNullWhen(true)] out LambdaExpression? selector
    )
    {
        MethodCallExpression? select = node.Arguments[0] as MethodCallExpression;
        rows = select?.Arguments[0];
        selector =
            select?.Method.Name == nameof(Enumerable.Select)
                ? select.Arguments[1] as LambdaExpression
                : null;
        return rows is not null && selector is not null;
    }

    private MethodCallExpression Valued(
        string name,
        Window window,
        LambdaExpression selector
    )
    {
        return Expression.Call(
            typeof(PostgreSqlWindows),
            name,
            [_row.Type, selector.ReturnType],
            window.Parameter,
            Visit(selector)
        );
    }

    protected override Expression VisitConditional(ConditionalExpression node)
    {
        if (
            node.Test
                is not MethodCallExpression
                {
                    Method.Name: nameof(PureQLWindow<>.Has)
                } has
            || has.Object != _origin
        )
        {
            return node.Update(Visit(node.Test), Later(node.IfTrue), Later(node.IfFalse));
        }

        if (
            !Shift(has, out long shift)
            || (_lazy && (Fallible.Is(node.IfTrue) || Fallible.Is(node.IfFalse)))
        )
        {
            return Kept(node);
        }

        ParameterExpression other = Expression.Parameter(_row.Type, "other");
        Expression? value = Shifted.Rewritten(node.IfTrue, _origin, shift, other);
        Expression fallback = Visit(node.IfFalse);

        return value is null ? Kept(node) : Neighbour(shift, value, other, fallback);
    }

    // The shift of window.Has(shift), false for one LAG and LEAD do not take:
    // none, one past an int, or one that is no value.
    private static bool Shift(MethodCallExpression has, out long shift)
    {
        return Closed.TryValue(has.Arguments[0], out shift)
            && shift is not 0 and >= -int.MaxValue and <= int.MaxValue;
    }

    // The value in the row the shift reaches, or the fallback without one.
    private MethodCallExpression Neighbour(
        long shift,
        Expression value,
        ParameterExpression other,
        Expression fallback
    )
    {
        return Expression.Call(
            Marker(
                    shift < 0
                        ? nameof(PostgreSqlWindows.Lag)
                        : nameof(PostgreSqlWindows.Lead)
                )
                .MakeGenericMethod(_row.Type, value.Type),
            Over,
            Expression.Lambda(value, other),
            Expression.Constant((int)Math.Abs(shift)),
            fallback
        );
    }

    protected override Expression VisitBinary(BinaryExpression node)
    {
        return
            node.NodeType
                is ExpressionType.AndAlso
                    or ExpressionType.OrElse
                    or ExpressionType.Coalesce
            ? node.Update(
                Visit(node.Left),
                VisitAndConvert(node.Conversion, nameof(VisitBinary)),
                Later(node.Right)
            )
            : base.VisitBinary(node);
    }

    // What an aggregate of the frame computes for each of its rows.
    protected override Expression VisitLambda<T>(Expression<T> node)
    {
        return _lazy && Fallible.Is(node.Body) ? Kept(node) : base.VisitLambda(node);
    }

    // A part of the selector that not every row evaluates.
    private Expression Later(Expression node)
    {
        bool outer = _lazy;
        _lazy = true;
        Expression visited = Visit(node);
        _lazy = outer;
        return visited;
    }

    private static ConstantExpression One { get; } = Expression.Constant(1L);

    // The number of rows of the frame, which is the partition.
    private Expression Rows()
    {
        return Expression.Call(
            typeof(Enumerable)
                .GetMethods()
                .Single(method =>
                    method.Name == nameof(Enumerable.LongCount)
                    && method.GetParameters().Length == 1
                )
                .MakeGenericMethod(_row.Type),
            Expression.Property(Over, nameof(PostgreSqlWindow<>.Rows))
        );
    }

    // The rows up to the row's last peer: CUME_DIST times the rows, a
    // double within far less than a half of that whole number of rows.
    private Expression Peers()
    {
        return Expression.Convert(
            Expression.Call(
                typeof(Math).GetMethod(nameof(Math.Round), [typeof(double)])!,
                Expression.Multiply(
                    Function(nameof(PostgreSqlWindows.CumeDist)),
                    Expression.Convert(Rows(), typeof(double))
                )
            ),
            typeof(long)
        );
    }

    // part / whole, two integers, exactly as the specification divides them:
    // 0 for no whole (percentRank in a partition of one row), otherwise
    // rounded half away from zero to 28 places, which a value from 0 to 1
    // has, in exact integer arithmetic: floor((2 x part x 10^28 + whole) /
    // (2 x whole)) / 10^28, the floor taken as the dividend less its
    // remainder, which numeric computes exactly, and a multiple divides
    // exactly; TRUNC keeps no places of that whole number, which numeric
    // division may write, so that the result has 28 and a decimal holds it.
    private static Expression Ratio(Expression part, Expression whole)
    {
        Expression dividend = Expression.Add(
            Expression.Multiply(
                Expression.Convert(part, typeof(decimal)),
                Expression.Constant(20_000_000_000_000_000_000_000_000_000m)
            ),
            Expression.Convert(whole, typeof(decimal))
        );
        Expression divisor = Expression.Multiply(
            Expression.Convert(whole, typeof(decimal)),
            Expression.Constant(2m)
        );

        return Expression.Condition(
            Expression.Equal(whole, Expression.Constant(0L)),
            Expression.Constant(0m),
            Expression.Multiply(
                Expression.Call(
                    typeof(Math).GetMethod(nameof(Math.Truncate), [typeof(decimal)])!,
                    Expression.Divide(
                        Expression.Subtract(
                            dividend,
                            Expression.Modulo(dividend, divisor)
                        ),
                        divisor
                    )
                ),
                Expression.Constant(0.0000000000000000000000000001m)
            )
        );
    }

    private Expression Kept(Expression node)
    {
        _kept = true;
        return node;
    }

    private MethodCallExpression Function(string name)
    {
        return Expression.Call(Marker(name).MakeGenericMethod(_row.Type), Over);
    }

    private MethodInfo Marker(string name)
    {
        MethodInfo method = typeof(PostgreSqlWindows).GetMethod(name)!;
        return name == nameof(PostgreSqlWindows.Ntile)
            ? method.MakeGenericMethod(_row.Type)
            : method;
    }

    // The operand of previous or next, read in the row the shift reaches
    // (window.At(shift)), as a lambda over that row; null when it reads the
    // window otherwise.
    private sealed class Shifted(
        ParameterExpression origin,
        long shift,
        ParameterExpression other
    ) : ExpressionVisitor
    {
        private bool _other;

        public static Expression? Rewritten(
            Expression operand,
            ParameterExpression origin,
            long shift,
            ParameterExpression other
        )
        {
            Shifted shifted = new(origin, shift, other);
            Expression body = shifted.Visit(operand);
            return shifted._other ? null : body;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            return
                node.Object == origin
                && node.Method.Name == nameof(PureQLWindow<>.At)
                && Closed.TryValue(node.Arguments[0], out long at)
                && at == shift
                ? other
                : base.VisitMethodCall(node);
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            _other |= node == origin;
            return node;
        }
    }

    // Whether a value holds a quotient of decimals, which PostgreSQL does not
    // give in the specification's 28 digits. The microseconds of a time, a
    // whole number of ticks / 10, are exact in both.
    private sealed class Quotient : ExpressionVisitor
    {
        private bool _found;

        public static bool In(Expression value)
        {
            Quotient quotient = new();
            _ = quotient.Visit(value);
            return quotient._found;
        }

        protected override Expression VisitBinary(BinaryExpression node)
        {
            _found |= node.NodeType == ExpressionType.Divide && !IsMicroseconds(node);
            return base.VisitBinary(node);
        }

        private static bool IsMicroseconds(BinaryExpression node)
        {
            return node.Right is ConstantExpression { Value: 10m }
                && node.Left is UnaryExpression ticks
                && ticks.Operand
                    is MemberExpression { Member.Name: nameof(DateTime.Ticks) };
        }
    }
}
