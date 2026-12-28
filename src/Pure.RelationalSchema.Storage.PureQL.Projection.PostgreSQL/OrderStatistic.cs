using System.Globalization;
using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The statistics that need the values in their order, median,
// percentileContinuous, percentileDiscrete and mode of PureQLAggregates, read by
// position from the sorted values of a group, (ARRAY_AGG(v ORDER BY v))[position].
// PostgreSQL's own are not the specification's: PERCENTILE_CONT interpolates in
// double precision, and MODE() takes the first of the most frequent values in the
// order the rows come in.
//
// The values are sorted by the order of the type: strings by code point
// (PostgreSqlCollation.C), uuids by their bytes, which are their digits, false
// before true. They are sorted down, so that the null ones, which count for
// nothing, come last, and a position is counted from the greatest: a filter of the
// null ones would be tested beside the predicate the rows may have already, and
// compute a value that predicate keeps from it (Moments).
//
// The fraction f is a literal or a parameter, so its value is known here, a decimal
// from 0 to 1. Among n values the continuous percentile is at f (n - 1), counted
// from 0, and the discrete one the value number ceiling(f n), counted from 1: both
// products are exact numerics. Between two values,
// - decimals are interpolated exactly and rounded once (Decimals.Round);
// - dates and times in whole units from the earlier value, days or microseconds,
//   the exact number of them rounded half up, as the later of two as near is the
//   specification's.
// A result is between two values, so it never fails.
//
// The mode is the value of the largest group of equal ones, the least of several.
internal sealed class OrderStatistic
{
    private static readonly HashSet<Type> Ordered =
    [
        typeof(string),
        typeof(long?),
        typeof(decimal?),
        typeof(bool?),
        typeof(DateOnly?),
        typeof(TimeOnly?),
        typeof(DateTime?),
        typeof(Guid?),
    ];

    private readonly Type _element;

    // The fraction of a percentile, none for the mode.
    private readonly decimal? _fraction;

    private readonly bool _continuous;

    private OrderStatistic(Type element, decimal? fraction, bool continuous)
    {
        _element = element;
        _fraction = fraction;
        _continuous = continuous;
    }

    private static ConstantExpression One { get; } = Expression.Constant(1);

    // The statistic a call is, or null: another method, values of a type without an
    // order in PureQL, or a fraction that is no value from 0 to 1, for which the
    // interpreter's function fails.
    public static OrderStatistic? Of(MethodCallExpression call)
    {
        if (
            call.Method.DeclaringType != typeof(PureQLAggregates)
            || call.Method.GetParameters()[0].ParameterType.GetGenericArguments()[0]
                is not Type element
            || !Ordered.Contains(element)
        )
        {
            return null;
        }

        decimal fraction = 0.5m;

        return call.Method.Name switch
        {
            nameof(PureQLAggregates.Mode) => new OrderStatistic(element, null, false),
            nameof(PureQLAggregates.Median) => new OrderStatistic(
                element,
                fraction,
                true
            ),
            nameof(PureQLAggregates.PercentileContinuous)
            or nameof(PureQLAggregates.PercentileDiscrete)
                when Closed.TryValue(call.Arguments[1], out fraction)
                    && fraction is >= 0m and <= 1m => new OrderStatistic(
                element,
                fraction,
                call.Method.Name == nameof(PureQLAggregates.PercentileContinuous)
            ),
            _ => null,
        };
    }

    // The statistic of rows that all have one value (OneValue), or null.
    public static Expression? Constant(Expression values)
    {
        return
            values is MethodCallExpression { Arguments: [Expression rows, _] } select
            && select.Method.Name == nameof(Enumerable.Select)
            && Lambda(select.Arguments[1]) is LambdaExpression selector
            ? OneValue.Of(rows, selector)
            : null;
    }

    // The values, each date and datetime of them checked to be in the years 0001 to
    // 9999: PostgreSQL's go beyond, where the addition of the specification fails, and
    // a statistic of others would hide that one of them did.
    public static Expression InCalendar(Expression values)
    {
        Type element = values
            .Type.GetInterfaces()
            .Append(values.Type)
            .Select(type => type.IsGenericType ? type : null)
            .First(type => type?.GetGenericTypeDefinition() == typeof(IEnumerable<>))!
            .GetGenericArguments()[0];
        LambdaExpression? within = Within(element);

        return within is null ? values : Call(nameof(Enumerable.Select), values, within);
    }

    // The check of one date or datetime, null for a value of another type.
    public static LambdaExpression? Within(Type type)
    {
        return type == typeof(DateOnly?) ? Day
            : type == typeof(DateTime?) ? Moment
            : null;
    }

    private static Expression<Func<DateOnly?, DateOnly?>> Day { get; } =
        value =>
            value == null || (value.Value.Year >= 1 && value.Value.Year <= 9999)
                ? value
                : value.Value.AddDays(
                    int.Parse(
                        Conversions.OutOfRange,
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture
                    )
                );

    private static Expression<Func<DateTime?, DateTime?>> Moment { get; } =
        value =>
            value == null || (value.Value.Year >= 1 && value.Value.Year <= 9999)
                ? value
                : value.Value.AddMonths(
                    int.Parse(
                        Conversions.OutOfRange,
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture
                    )
                );

    private static LambdaExpression? Lambda(Expression argument)
    {
        return argument is UnaryExpression { NodeType: ExpressionType.Quote } quote
            ? quote.Operand as LambdaExpression
            : argument as LambdaExpression;
    }

    // What the statistic is read from, each an aggregate of the values of a group:
    // the mode, the value at its position, or the number n of the values that are
    // not null and the two next to its position.
    public IReadOnlyList<Expression> Values(Expression rows)
    {
        if (_fraction is not decimal fraction)
        {
            return [Mode(rows)];
        }

        Expression count = Count(rows);

        return fraction == 1m ? [At(rows, Expression.Constant(0))]
            : fraction == 0m ? [At(rows, Expression.Subtract(count, One))]
            : !_continuous
                ?
                [
                    At(
                        rows,
                        Expression.Subtract(
                            count,
                            Whole(nameof(Math.Ceiling), Times(count, fraction))
                        )
                    ),
                ]
            :
            [
                count,
                At(rows, Expression.Subtract(Above(count, fraction), One)),
                At(rows, Expression.Subtract(Above(count, fraction), Two)),
            ];
    }

    // The statistic of what Values gives.
    public Expression Read(IReadOnlyList<Expression> values)
    {
        if (values.Count == 1)
        {
            return values[0];
        }

        Expression position = Position(values[0], _fraction!.Value);
        Expression part = Expression.Subtract(position, Floor(position));

        return Expression.Condition(
            Expression.Equal(part, Expression.Constant(0m)),
            values[1],
            Between(values[1], values[2], part)
        );
    }

    // The statistic of every value of a query, or of an array of them, whose
    // datetimes have no kind (FrameValues): that of the one group of them.
    public Expression Over(Expression values)
    {
        if (_fraction is null)
        {
            return Mode(values);
        }

        ParameterExpression all = Expression.Parameter(
            typeof(IGrouping<,>).MakeGenericType(typeof(int), _element),
            "all"
        );
        Named one = new([all]);
        bool array = values.Type.IsArray;
        Expression statistic = Read([
            .. Values(all)
                .Select(one.Name)
                .Select(value => array ? Instant(value, DateTimeKind.Utc) : value),
        ]);
        (LambdaExpression named, IReadOnlyList<LambdaExpression> readings) = one.Split([
            statistic,
        ])!.Value;

        return First(
            Call(
                nameof(Enumerable.Select),
                Call(
                    nameof(Enumerable.Select),
                    Call(
                        nameof(Enumerable.GroupBy),
                        values,
                        Expression.Lambda(One, Expression.Parameter(_element, "value"))
                    ),
                    named
                ),
                readings[0]
            )
        );
    }

    // The values of the rows of a frame as an array. An array has no kind of its own
    // for the datetimes in it, and is of those of no kind.
    public Expression Listed(Expression rows)
    {
        ParameterExpression value = Expression.Parameter(_element, "value");

        return Expression.Call(
            typeof(Enumerable),
            nameof(Enumerable.ToArray),
            [_element],
            _element == typeof(DateTime?)
                ? Call(
                    nameof(Enumerable.Select),
                    rows,
                    Expression.Lambda(Instant(value, DateTimeKind.Unspecified), value)
                )
                : rows
        );
    }

    private static ConstantExpression Two { get; } = Expression.Constant(2);

    // The most frequent value, the least of several:
    // values.GroupBy(value => value).Where(equal => equal.Key != null)
    //   .OrderByDescending(equal => equal.LongCount()).ThenBy(equal => equal.Key)
    //   .Select(equal => equal.Key).FirstOrDefault().
    private Expression Mode(Expression values)
    {
        ParameterExpression value = Expression.Parameter(_element, "value");
        ParameterExpression equal = Expression.Parameter(
            typeof(IGrouping<,>).MakeGenericType(_element, _element),
            "equal"
        );
        Expression key = Expression.Property(equal, nameof(IGrouping<,>.Key));
        Expression groups = Call(
            nameof(Enumerable.Where),
            Call(nameof(Enumerable.GroupBy), values, Expression.Lambda(value, value)),
            Expression.Lambda(Expression.NotEqual(key, Null(_element)), equal)
        );
        Expression sorted = Call(
            nameof(Enumerable.OrderByDescending),
            groups,
            Expression.Lambda(
                Expression.Call(
                    typeof(Enumerable),
                    nameof(Enumerable.LongCount),
                    [_element],
                    equal
                ),
                equal
            )
        );

        return First(
            Call(
                nameof(Enumerable.Select),
                Call(
                    nameof(Enumerable.ThenBy),
                    sorted,
                    Expression.Lambda(key, equal),
                    [.. Comparer]
                ),
                Expression.Lambda(
                    values.Type.IsArray ? Instant(key, DateTimeKind.Utc) : key,
                    equal
                )
            )
        );
    }

    // The order of the values where it is not that of .NET and of PostgreSQL alike.
    private IEnumerable<Expression> Comparer =>
        _element == typeof(string)
            ? [Expression.Constant(PostgreSqlCollation.C, typeof(IComparer<string?>))]
            : [];

    // The number of the values that are not null.
    private MethodCallExpression Count(Expression rows)
    {
        ParameterExpression value = Expression.Parameter(_element, "value");

        return Expression.Call(
            typeof(Enumerable),
            nameof(Enumerable.Sum),
            [_element],
            rows,
            Expression.Lambda(
                Expression.Condition(
                    Expression.NotEqual(value, Null(_element)),
                    One,
                    Expression.Constant(0)
                ),
                value
            )
        );
    }

    // The value at a position counted from the greatest, null outside them.
    private MethodCallExpression At(Expression rows, Expression position)
    {
        return Expression.Call(
            typeof(Enumerable),
            nameof(Enumerable.ElementAtOrDefault),
            [_element],
            Expression.Call(
                typeof(Enumerable),
                nameof(Enumerable.OrderDescending),
                [_element],
                [rows, .. Comparer]
            ),
            position
        );
    }

    // The number of the values above the one at or below the position.
    private static Expression Above(Expression count, decimal fraction)
    {
        return Expression.Subtract(
            count,
            Expression.Convert(Floor(Position(count, fraction)), typeof(int))
        );
    }

    // fraction (n - 1).
    private static Expression Position(Expression count, decimal fraction)
    {
        return Times(Expression.Subtract(count, One), fraction);
    }

    private static Expression Times(Expression count, decimal fraction)
    {
        return Expression.Multiply(
            Expression.Constant(fraction),
            Expression.Convert(count, typeof(decimal))
        );
    }

    private static MethodCallExpression Floor(Expression number)
    {
        return Rounded(nameof(Math.Floor), number);
    }

    private static Expression Whole(string function, Expression number)
    {
        return Expression.Convert(Rounded(function, number), typeof(int));
    }

    private static MethodCallExpression Rounded(string function, Expression number)
    {
        return Expression.Call(
            typeof(Math).GetMethod(function, [typeof(decimal)])!,
            number
        );
    }

    // below + part (above - below), null for no values.
    private Expression Between(Expression below, Expression above, Expression part)
    {
        if (_element == typeof(decimal?))
        {
            return Decimals.Round(
                Expression.Add(
                    below,
                    Expression.Multiply(
                        Expression.Convert(part, typeof(decimal?)),
                        Expression.Subtract(above, below)
                    )
                )
            );
        }

        LambdaExpression moved =
            _element == typeof(DateOnly?) ? Days
            : _element == typeof(TimeOnly?) ? Clock
            : Instants;

        return Expression.Condition(
            Expression.Equal(below, Null(_element)),
            Null(_element),
            Expression.Convert(
                Shape.Of(
                    moved,
                    Expression.Property(below, nameof(Nullable<>.Value)),
                    Expression.Property(above, nameof(Nullable<>.Value)),
                    part
                ),
                _element
            )
        );
    }

    private static LambdaExpression Days { get; } =
        (DateOnly below, DateOnly above, decimal part) =>
            below.AddDays(
                (int)Math.Floor((part * (above.DayNumber - below.DayNumber)) + 0.5m)
            );

    private static LambdaExpression Clock { get; } =
        (TimeOnly below, TimeOnly above, decimal part) =>
            below.Add(
                TimeSpan.FromTicks(
                    (long)Math.Floor((part * ((above.Ticks - below.Ticks) / 10L)) + 0.5m)
                        * 10L
                )
            );

    // The microseconds between are counted from the days and the times: PostgreSQL 13
    // gives those of an interval in double precision, which holds them for 285 years.
    private static LambdaExpression Instants { get; } =
        (DateTime below, DateTime above, decimal part) =>
            below.Add(
                TimeSpan.FromTicks(
                    (long)
                        Math.Floor(
                            (
                                part
                                * (
                                    (
                                        (
                                            DateOnly.FromDateTime(above).DayNumber
                                            - DateOnly.FromDateTime(below).DayNumber
                                        ) * 86400000000L
                                    )
                                    + (
                                        (
                                            TimeOnly.FromDateTime(above).Ticks
                                            - TimeOnly.FromDateTime(below).Ticks
                                        ) / 10L
                                    )
                                )
                            ) + 0.5m
                        ) * 10L
                )
            );

    // A datetime of a kind, null for null; any other value itself.
    private static Expression Instant(Expression value, DateTimeKind kind)
    {
        return value.Type == typeof(DateTime?)
            ? Expression.Condition(
                Expression.Equal(value, Null(value.Type)),
                Null(value.Type),
                Expression.Convert(
                    Expression.Call(
                        typeof(DateTime),
                        nameof(DateTime.SpecifyKind),
                        [],
                        Expression.Property(value, nameof(Nullable<>.Value)),
                        Expression.Constant(kind)
                    ),
                    value.Type
                )
            )
            : value;
    }

    private static ConstantExpression Null(Type type)
    {
        return Expression.Constant(null, type);
    }

    // An operator with a lambda of the element, of LINQ's queries over a query and of
    // its sequences over a group or an array, and what it takes after the lambda.
    private static MethodCallExpression Call(
        string name,
        Expression rows,
        LambdaExpression lambda,
        params Expression[] rest
    )
    {
        Type element = lambda.Parameters[0].Type;
        bool query = rows.Type.IsAssignableTo(typeof(IQueryable));

        return Expression.Call(
            query ? typeof(Queryable) : typeof(Enumerable),
            name,
            name == nameof(Enumerable.Where) ? [element] : [element, lambda.ReturnType],
            [rows, query ? Expression.Quote(lambda) : lambda, .. rest]
        );
    }

    private static MethodCallExpression First(Expression rows)
    {
        return Expression.Call(
            rows.Type.IsAssignableTo(typeof(IQueryable))
                ? typeof(Queryable)
                : typeof(Enumerable),
            nameof(Enumerable.FirstOrDefault),
            [rows.Type.GetGenericArguments()[0]],
            rows
        );
    }
}
