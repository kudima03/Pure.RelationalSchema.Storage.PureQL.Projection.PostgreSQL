using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The selector of a window that reads statistics of the sorted values of its frame
// (OrderStatistic). PostgreSQL sorts no window aggregate, so the frame is read as an
// array, ARRAY_AGG(value) OVER (...), and the statistic is that of the rows of the
// array, (SELECT ... FROM UNNEST(array)), in a query of the window's rows, since a
// window function stands in no FROM. (ARRAY_SORT would sort it in place, but only in
// PostgreSQL 18, and an older one would fail the statement, not refuse the query.)
//
//   1. the rows of the window, with what the selector reads of them and of the
//      frame, and the array;
//   2. the rows with each statistic in the place of its array, numbered: PostgreSQL
//      would write a statistic again wherever it is read, but not that of a query
//      that computes a window;
//   3. the selector over them.
//
// Where the frame is the whole partition, one array is every row's: only the first
// row of the partition holds it, and 3. is a window of the partition, in which every
// row reads the statistic of the first, FIRST_VALUE(statistic) OVER (PARTITION BY
// ... ORDER BY number). So a partition is sorted once, not once for each of its rows.
//
// It is made of the names of what the selector of the window reads, the window and the
// parameters of its selector.
internal sealed class FrameValues(
    Named named,
    MethodCallExpression over,
    IReadOnlyList<ParameterExpression> parameters
)
{
    private readonly Named _named = named;

    private readonly MethodCallExpression _over = over;

    private readonly IReadOnlyList<ParameterExpression> _parameters = parameters;

    private readonly bool _partition = Closed.Value<PostgreSqlFrame?>(over.Arguments[3])
        is PostgreSqlFrame frame
        ? frame.TextValue.EndsWith(Whole, StringComparison.Ordinal)
        : Lambda(over.Arguments[2]) is null;

    private readonly List<(ParameterExpression Name, Expression Value)> _statistics = [];

    private const string Whole = "BETWEEN UNBOUNDED PRECEDING AND UNBOUNDED FOLLOWING";

    public bool IsEmpty => _statistics.Count == 0;

    // The name of a statistic of the values of the frame, one for the same.
    public Expression Name(OrderStatistic statistic, Expression values)
    {
        Expression array = statistic.Listed(values);
        Expression held = _named.Name(
            _partition
                ? Expression.Condition(
                    Expression.Equal(Number(_parameters[1]), Expression.Constant(1L)),
                    array,
                    Expression.Constant(null, array.Type)
                )
                : array
        );
        Expression value = statistic.Over(held);

        foreach ((ParameterExpression name, Expression named) in _statistics)
        {
            if (Same.Is(named, value))
            {
                return name;
            }
        }

        _statistics.Add((Expression.Parameter(value.Type, "statistic"), value));
        return _statistics[^1].Name;
    }

    // The rows the window passes on, or null where the selector reads the window
    // otherwise than by values that have names, or the columns of a step would share
    // one (ColumnNames).
    public Expression? Rows(Expression rows, Expression selector)
    {
        Expression reading = _named.Visit(selector)!;
        IReadOnlyList<Expression> keys = _partition ? Keys() : [];
        Expression? number = _partition ? _named.Name(Number(_parameters[1])) : null;

        if (_named.IsRead(reading))
        {
            return null;
        }

        IReadOnlyList<(ParameterExpression Name, Expression Value)> values =
            _named.Values;
        Expression held = Named.Tuple([.. values.Select(value => value.Value)]);
        ParameterExpression first = Expression.Parameter(held.Type, "held");
        ParameterExpression numbered = Frame(first);
        Named.Replaced ofHeld = Fields(
            [.. values.Select(value => value.Name)],
            first,
            values.Count
        );
        IReadOnlyList<ParameterExpression> kept =
        [
            .. values.Select(value => value.Name).Where(name => !name.Type.IsArray),
        ];
        Expression computed = Named.Tuple([
            .. kept.Select(ofHeld.Visit)!,
            .. _statistics.Select(statistic => ofHeld.Visit(statistic.Value)),
            Number(numbered),
        ]);

        if (
            !ColumnNames.AreDistinct(held.Type) || !ColumnNames.AreDistinct(computed.Type)
        )
        {
            return null;
        }

        Expression source = Over(
            Over(
                rows,
                _over.Arguments[1],
                _over.Arguments[2],
                _over.Arguments[3],
                Expression.Lambda(held, _parameters)
            ),
            null,
            null,
            null,
            Expression.Lambda(computed, first, numbered)
        );
        IReadOnlyList<ParameterExpression> names =
        [
            .. kept,
            .. _statistics.Select(statistic => statistic.Name),
        ];
        ParameterExpression row = Expression.Parameter(computed.Type, "values");

        return number is not null
            ? OfPartition(source, names, row, reading, keys, number)
            : Call(
                nameof(Queryable.Select),
                Call(
                    nameof(Queryable.Where),
                    source,
                    Expression.Lambda(Expression.Constant(true), row)
                ),
                Expression.Lambda(Fields(names, row, names.Count + 1).Visit(reading), row)
            );
    }

    // The selector over the rows of the partition, each statistic that of the first.
    private MethodCallExpression OfPartition(
        Expression source,
        IReadOnlyList<ParameterExpression> names,
        ParameterExpression row,
        Expression reading,
        IReadOnlyList<Expression> keys,
        Expression number
    )
    {
        ParameterExpression window = Frame(row);
        ParameterExpression other = Expression.Parameter(row.Type, "other");
        ParameterExpression rows = Expression.Parameter(
            typeof(IEnumerable<>).MakeGenericType(row.Type),
            "rows"
        );
        Named.Replaced ofOther = Fields(names, other, names.Count + 1);
        Named.Replaced ofRow = Fields(names, row, names.Count + 1);
        Named.Replaced ofFirst = new(
            _statistics.ToDictionary(
                statistic => statistic.Name,
                Expression (statistic) =>
                    Expression.Call(
                        typeof(PostgreSqlWindows),
                        nameof(PostgreSqlWindows.FirstValue),
                        [row.Type, statistic.Name.Type],
                        window,
                        Expression.Lambda(ofOther.Visit(statistic.Name), other)
                    )
            )
        );

        return Over(
            source,
            keys.Count == 0
                ? null
                : Expression.Lambda(
                    typeof(Func<,>).MakeGenericType(row.Type, typeof(object)),
                    Expression.Convert(
                        Named.Tuple([.. keys.Select(ofRow.Visit)!]),
                        typeof(object)
                    ),
                    row
                ),
            Expression.Lambda(
                Expression.Call(
                    typeof(Enumerable),
                    nameof(Enumerable.OrderBy),
                    [row.Type, typeof(long)],
                    rows,
                    Expression.Lambda(ofOther.Visit(number), other)
                ),
                rows
            ),
            Expression.Constant(PostgreSqlFrame.Rows(null, 0), typeof(PostgreSqlFrame)),
            Expression.Lambda(ofRow.Visit(ofFirst.Visit(reading)), row, window)
        );
    }

    // The keys of the partition, each by its name.
    private IReadOnlyList<Expression> Keys()
    {
        return
            Lambda(_over.Arguments[1])
                is not { Body: UnaryExpression { Operand: Expression keys } } partition
            ? []
            :
            [
                .. Tuples
                    .Values(
                        new Named.Replaced(
                            new Dictionary<ParameterExpression, Expression>
                            {
                                [partition.Parameters[0]] = _parameters[0],
                            }
                        ).Visit(keys)
                    )
                    .Select(_named.Name),
            ];
    }

    // The fields of a tuple of a number of items, each in the place of the name of the
    // one it holds, the first ones where the names are fewer.
    private static Named.Replaced Fields(
        IReadOnlyList<ParameterExpression> names,
        ParameterExpression row,
        int count
    )
    {
        return new Named.Replaced(
            names
                .Zip(Named.Fields(row, count))
                .ToDictionary(pair => pair.First, pair => pair.Second)
        );
    }

    private static ParameterExpression Frame(ParameterExpression row)
    {
        return Expression.Parameter(
            typeof(PostgreSqlWindow<>).MakeGenericType(row.Type),
            "window"
        );
    }

    private static MethodCallExpression Number(ParameterExpression window)
    {
        return Expression.Call(
            typeof(PostgreSqlWindows),
            nameof(PostgreSqlWindows.RowNumber),
            window.Type.GetGenericArguments(),
            window
        );
    }

    private MethodCallExpression Over(
        Expression rows,
        Expression? partition,
        Expression? order,
        Expression? frame,
        LambdaExpression selector
    )
    {
        Type element = selector.Parameters[0].Type;
        Type[] parameters =
        [
            .. _over
                .Method.GetGenericMethodDefinition()
                .MakeGenericMethod(element, selector.ReturnType)
                .GetParameters()
                .Select(parameter => parameter.ParameterType),
        ];

        return Expression.Call(
            _over
                .Method.GetGenericMethodDefinition()
                .MakeGenericMethod(element, selector.ReturnType),
            rows,
            Argument(partition, parameters[1]),
            Argument(order, parameters[2]),
            Argument(frame, parameters[3]),
            Expression.Quote(selector)
        );
    }

    private static Expression Argument(Expression? argument, Type type)
    {
        return argument is null ? Expression.Constant(null, type)
            : argument is LambdaExpression ? Expression.Quote(argument)
            : argument;
    }

    private static MethodCallExpression Call(
        string name,
        Expression rows,
        LambdaExpression lambda
    )
    {
        Type element = lambda.Parameters[0].Type;

        return Expression.Call(
            typeof(Queryable),
            name,
            name == nameof(Queryable.Where) ? [element] : [element, lambda.ReturnType],
            rows,
            Expression.Quote(lambda)
        );
    }

    private static LambdaExpression? Lambda(Expression argument)
    {
        return argument is UnaryExpression { Operand: LambdaExpression lambda }
            ? lambda
            : null;
    }
}
