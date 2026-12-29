using System.Linq.Expressions;
using System.Reflection;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The rows of a query with values named beside each, on the way to the rows
// a window passes on. PostgreSqlWindows.Over over the rows of another is a
// derived table of them, whose columns name what they hold: a window
// function is written, and planned, once where it is held, and read by name
// however often its value is needed.
//
// The rows are held in tuples of their own where the interpreter's would not
// do. Its windows pass on (row, value), one level deeper for each window of
// a query, and the translator names a column of a derived table by the path
// of the value, Item1.Item1...Item2, of which PostgreSQL keeps 63 characters
// (ColumnNames): after ten windows two columns are one name. A tuple of the
// values alone needs a level for every seven times as many, and the query's
// own rows are built again from it by a Select, which the next window reads
// through (Of) and the translator merges into what reads the rows otherwise.
internal sealed class WindowRows
{
    private static readonly MethodInfo OverMethod = typeof(PostgreSqlWindows).GetMethod(
        nameof(PostgreSqlWindows.Over)
    )!;

    private static readonly MethodInfo SelectMethod = typeof(Queryable)
        .GetMethods()
        .Single(method =>
            method.Name == nameof(Queryable.Select)
            && method
                .GetParameters()[1]
                .ParameterType.GetGenericArguments()[0]
                .GetGenericArguments()
                .Length == 2
        );

    private readonly Expression _rows;

    // The type of the query's own row, and how it and the values held are
    // read from an element of the rows.
    private readonly Type _row;

    private readonly Func<Expression, Expression> _read;

    private readonly IReadOnlyList<ParameterExpression> _names;

    private readonly Func<Expression, IReadOnlyList<Expression>> _held;

    private WindowRows(
        Expression rows,
        Type row,
        Func<Expression, Expression> read,
        IReadOnlyList<ParameterExpression> names,
        Func<Expression, IReadOnlyList<Expression>> held
    )
    {
        _rows = rows;
        _row = row;
        _read = read;
        _names = names;
        _held = held;
    }

    private Type Element => _rows.Type.GetGenericArguments()[0];

    // Whether the rows are the query's own, not held in other tuples.
    public bool IsRow => Element == _row;

    // The rows as they are, or, of a window whose rows are built again from
    // the values it holds, those it holds.
    public static WindowRows Of(Expression rows)
    {
        Type row = rows.Type.GetGenericArguments()[0];

        return Rebuilt(rows, out Expression held, out LambdaExpression? built)
            ? new WindowRows(held, row, element => Read(built!, element), [], NoValues)
            : new WindowRows(rows, row, Itself, [], NoValues);
    }

    // A filter of the rows of a window that are built again from the values it
    // holds, over those it holds: a derived table of the filtered rows then
    // has their names. null for any other call.
    public static Expression? Filtered(MethodCallExpression call)
    {
        if (
            call.Method.DeclaringType != typeof(Queryable)
            || call.Method.Name != nameof(Queryable.Where)
            || !Rebuilt(
                call.Arguments[0],
                out Expression held,
                out LambdaExpression? built
            )
            || call.Arguments[1]
                is not UnaryExpression
                {
                    Operand: LambdaExpression { Parameters.Count: 1 } predicate
                }
            || !Rebased.Can([predicate.Body], predicate.Parameters[0].Type)
        )
        {
            return null;
        }

        Type row = predicate.Parameters[0].Type;
        Type element = held.Type.GetGenericArguments()[0];
        Rebased moved = new(row, element, other => Read(built!, other));

        return Expression.Call(
            SelectMethod.MakeGenericMethod(element, row),
            Expression.Call(
                typeof(Queryable),
                nameof(Queryable.Where),
                [element],
                held,
                Expression.Quote(moved.Visit(predicate))
            ),
            Expression.Quote(built!)
        );
    }

    // A select of the rows of a window that are built again from the values it
    // holds, filtered, sorted or cut in between, over those it holds: a derived
    // table of the rows, which the translator writes below a select that rounds
    // what a window computed, then has their names. null for any other call.
    public static Expression? Selected(MethodCallExpression call)
    {
        List<MethodCallExpression> operators = [call];
        Expression rows = call.Arguments.FirstOrDefault(call);

        while (
            rows is MethodCallExpression { Arguments.Count: 2 or 3 } read
            && read.Method.DeclaringType == typeof(Queryable)
            && Passing.Contains(read.Method.Name)
        )
        {
            operators.Add(read);
            rows = read.Arguments[0];
        }

        Type row = rows.Type.GetGenericArguments().FirstOrDefault(rows.Type);

        return
            call.Method.DeclaringType != typeof(Queryable)
            || call.Method.Name != nameof(Queryable.Select)
            || !Rebuilt(rows, out Expression held, out LambdaExpression? built)
            || operators.Exists(read => !IsOverRow(read))
            || !Rebased.Can(operators.Select(read => read.Arguments[1]), row)
            ? null
            : Enumerable
                .Reverse(operators)
                .Aggregate(
                    held,
                    (source, read) =>
                        Over(
                            read,
                            source,
                            new Rebased(
                                row,
                                held.Type.GetGenericArguments()[0],
                                other => Read(built!, other)
                            )
                        )
                );
    }

    // The operators that pass on the rows they read, a sort with its comparer.
    private static readonly HashSet<string> Passing =
    [
        nameof(Queryable.Where),
        nameof(Queryable.OrderBy),
        nameof(Queryable.OrderByDescending),
        nameof(Queryable.ThenBy),
        nameof(Queryable.ThenByDescending),
        nameof(Queryable.Skip),
        nameof(Queryable.Take),
    ];

    // Whether the argument of an operator is a number of rows or a lambda of one
    // row.
    private static bool IsOverRow(MethodCallExpression read)
    {
        return read.Arguments[1].Type == typeof(int)
            || read.Arguments[1]
                is UnaryExpression { Operand: LambdaExpression { Parameters.Count: 1 } };
    }

    // An operator over other rows.
    private static Expression Over(
        MethodCallExpression read,
        Expression source,
        Rebased moved
    )
    {
        Type[] types = read.Method.GetGenericArguments();
        types[0] = moved.Element;

        return Expression.Call(
            read.Method.GetGenericMethodDefinition().MakeGenericMethod(types),
            [source, moved.Visit(read.Arguments[1]), .. read.Arguments.Skip(2)]
        );
    }

    // Whether the rows are those of a window, or some of them, built again
    // from the values it holds (Passed).
    private static bool Rebuilt(
        Expression rows,
        out Expression held,
        out LambdaExpression? built
    )
    {
        held = rows;
        built = null;

        if (
            rows
                is not MethodCallExpression
                {
                    Method.Name: nameof(Queryable.Select),
                    Arguments: [
                        MethodCallExpression source,
                        UnaryExpression { Operand: LambdaExpression lambda },
                    ],
                }
            || ColumnNames.AreDistinct(lambda.ReturnType)
        )
        {
            return false;
        }

        held = source;
        built = lambda;

        while (source.Method.Name == nameof(Queryable.Where))
        {
            if (source.Arguments[0] is not MethodCallExpression filtered)
            {
                return false;
            }

            source = filtered;
        }

        return source.Method.DeclaringType == typeof(PostgreSqlWindows);
    }

    // The row a lambda builds of an element.
    private static Expression Read(LambdaExpression built, Expression element)
    {
        Rebased body = new(built.ReturnType, built.ReturnType, Itself);
        body.Set(built.Parameters[0], element);
        return body.Visit(built.Body);
    }

    // The rows with more values held beside each, each by a name (a
    // parameter) the values held later, and the rows passed on, read it by.
    public WindowRows Holding(
        Window window,
        ParameterExpression row,
        IReadOnlyList<(ParameterExpression Name, Expression Value)> values
    )
    {
        ParameterExpression element = Expression.Parameter(Element, "row");
        Rebased moved = Over(element, window, row);
        IReadOnlyList<Expression> own = [.. Tuples.Values(_read(element))];
        IReadOnlyList<Expression> held = _held(element);
        Expression body = Tuples.Of([
            .. own,
            .. held,
            .. values.Select(value => moved.Visit(value.Value)),
        ]);

        return new WindowRows(
            Written(window, moved, body, element),
            _row,
            other => Tuples.Of(_row, Tuples.Values(other).GetEnumerator()),
            [.. _names, .. values.Select(value => value.Name)],
            other => [.. Tuples.Values(other).Skip(own.Count)]
        );
    }

    // The rows with values of each held beside it, computed once. PostgreSQL
    // would write the values of a derived table again where they are read, but not
    // those of one that numbers its rows.
    public WindowRows Computing(
        ParameterExpression row,
        IReadOnlyList<(ParameterExpression Name, Expression Value)> values
    )
    {
        Window none = new(
            Expression.Parameter(
                typeof(PostgreSqlWindow<>).MakeGenericType(_row),
                "window"
            ),
            null,
            null,
            null
        );
        ParameterExpression number = Expression.Parameter(typeof(long), "number");

        return Holding(
            none,
            row,
            [
                .. values,
                (
                    number,
                    Expression.Call(
                        typeof(PostgreSqlWindows),
                        nameof(PostgreSqlWindows.RowNumber),
                        [_row],
                        none.Parameter
                    )
                ),
            ]
        );
    }

    // The query's rows of a condition, read from the rows held. Its one parameter is
    // the row: the rows of a query inside it are others, also where they are of the
    // same type.
    public Expression Where(LambdaExpression condition)
    {
        ParameterExpression held = Expression.Parameter(Element, "held");
        ParameterExpression row = Expression.Parameter(
            Element,
            condition.Parameters[0].Name
        );

        return Expression.Call(
            SelectMethod.MakeGenericMethod(Element, _row),
            Expression.Call(
                typeof(Queryable),
                nameof(Queryable.Where),
                [Element],
                _rows,
                Expression.Quote(
                    Expression.Lambda(Tuples.Read(Shape.Of(condition, _read(row))), row)
                )
            ),
            Expression.Quote(Expression.Lambda(_read(held), held))
        );
    }

    // The rows a window passes on, each a value of the query's row, of the
    // functions of the window and of the values held.
    public Expression Passed(Window window, ParameterExpression row, Expression value)
    {
        ParameterExpression element = Expression.Parameter(Element, "row");
        Rebased moved = Over(element, window, row);
        Expression body = moved.Visit(value);

        if (ColumnNames.AreDistinct(value.Type))
        {
            return Written(window, moved, body, element);
        }

        Expression rows = Written(
            window,
            moved,
            Tuples.Of([.. Tuples.Values(body)]),
            element
        );
        ParameterExpression held = Expression.Parameter(
            rows.Type.GetGenericArguments()[0],
            "held"
        );

        return Expression.Call(
            SelectMethod.MakeGenericMethod(held.Type, value.Type),
            rows,
            Expression.Quote(
                Expression.Lambda(
                    Tuples.Of(value.Type, Tuples.Values(held).GetEnumerator()),
                    held
                )
            )
        );
    }

    // What is written over the query's own row, the window and the names,
    // over an element of the rows.
    private Rebased Over(
        ParameterExpression element,
        Window window,
        ParameterExpression row
    )
    {
        Rebased moved = new(_row, element.Type, _read)
        {
            Beside = other => _names.Zip(_held(other)),
        };
        moved.Set(row, _read(element));
        moved.Set(
            window.Parameter,
            Expression.Parameter(
                typeof(PostgreSqlWindow<>).MakeGenericType(element.Type),
                "window"
            )
        );

        foreach (
            (ParameterExpression name, Expression value) in _names.Zip(_held(element))
        )
        {
            moved.Set(name, value);
        }

        return moved;
    }

    private Expression Written(
        Window window,
        Rebased moved,
        Expression body,
        ParameterExpression element
    )
    {
        Type sequence = typeof(IEnumerable<>).MakeGenericType(Element);
        Type sorted = typeof(IOrderedEnumerable<>).MakeGenericType(Element);

        return Expression.Call(
            OverMethod.MakeGenericMethod(Element, body.Type),
            _rows,
            Argument(window.Partition, moved, Element, typeof(object)),
            Argument(window.Order, moved, sequence, sorted),
            Expression.Constant(window.Frame, typeof(PostgreSqlFrame)),
            Expression.Quote(
                Expression.Lambda(
                    body,
                    element,
                    (ParameterExpression)moved.Visit(window.Parameter)
                )
            )
        );
    }

    private static Expression Argument(
        LambdaExpression? lambda,
        Rebased moved,
        Type parameter,
        Type result
    )
    {
        return lambda is null
            ? Expression.Constant(
                null,
                typeof(Expression<>).MakeGenericType(
                    typeof(Func<,>).MakeGenericType(parameter, result)
                )
            )
            : Expression.Quote(moved.Visit(lambda));
    }

    private static Expression Itself(Expression element)
    {
        return element;
    }

    private static IReadOnlyList<Expression> NoValues(Expression element)
    {
        return [];
    }
}
