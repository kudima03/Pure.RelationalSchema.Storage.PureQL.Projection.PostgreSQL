using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// Lambdas over a group, or the selector of a window, in two steps, so that
// the sums a statistic reads many times are written once: first what the
// lambdas read of the group or window, the sums, the other aggregates and
// functions, the key or the row, each a column of a derived table, then the
// lambdas over those columns:
//
//   groups.Select(group => f(group.Key, group.Sum(a), group.Sum(b)))
//   groups.Select(group => (group.Sum(a), group.Sum(b), group.Key))
//     .Select(values => f(values.Item3, values.Item1, values.Item2))
//
// PostgreSQL computes an aggregate and a window function of a SELECT before
// the expressions that read it either way, so nothing more is computed.
internal sealed class Named(IReadOnlyList<ParameterExpression> parameters)
    : ExpressionVisitor
{
    private const int Items = 7;

    // The parameters of the lambdas: a group, or a row and its window.
    private readonly IReadOnlyList<ParameterExpression> _parameters = parameters;

    // What the lambdas read, each under the name that stands for it.
    private readonly List<(ParameterExpression Name, Expression Value)> _values = [];

    public IReadOnlyList<(ParameterExpression Name, Expression Value)> Values => _values;

    public bool IsEmpty => _values.Count == 0;

    // Whether rows are those of the group or of the window's frame.
    public bool Holds(Expression rows)
    {
        return Root(rows) is ParameterExpression root && _parameters.Contains(root);
    }

    // Whether rows are those of the frame of a window.
    public static bool IsOfFrame(Expression rows)
    {
        return Root(rows) is ParameterExpression { Type: { IsGenericType: true } root }
            && root.GetGenericTypeDefinition() == typeof(PostgreSqlWindow<>);
    }

    // The name of a value the lambdas read, one for the same value.
    public Expression Name(Expression value)
    {
        foreach ((ParameterExpression name, Expression named) in _values)
        {
            if (Same.Is(named, value))
            {
                return name;
            }
        }

        _values.Add((Expression.Parameter(value.Type, "named"), value));
        return _values[^1].Name;
    }

    // The selector of the values and the lambdas that read them, or null where
    // one reads its group or window otherwise.
    public (LambdaExpression Values, IReadOnlyList<LambdaExpression> Lambdas)? Split(
        IEnumerable<Expression> bodies
    )
    {
        IReadOnlyList<Expression> reading = [.. bodies.Select(Visit)!];

        if (reading.Any(IsRead))
        {
            return null;
        }

        Expression values = Tuple([.. _values.Select(value => value.Value)]);
        ParameterExpression row = Expression.Parameter(values.Type, "values");
        Replaced replaced = new(
            _values
                .Zip(Fields(row, _values.Count))
                .ToDictionary(pair => pair.First.Name, pair => pair.Second)
        );

        return (
            Expression.Lambda(values, _parameters),
            [.. reading.Select(body => Expression.Lambda(replaced.Visit(body), row))]
        );
    }

    // Whether an expression reads the group or the window, or its row, still.
    public bool IsRead(Expression node)
    {
        return _parameters.Any(parameter => Reads.In(node, parameter));
    }

    protected override Expression VisitParameter(ParameterExpression node)
    {
        // The row of a window, by each value it holds, as a column named by the
        // path of a value in many tuples may be another's (ColumnNames); a group
        // and a window are read by a member.
        return _parameters.Count < 2 || node != _parameters[0] ? node
            : Tuples.Is(node.Type)
                ? Tuples.Of(node.Type, Tuples.Values(node).Select(Name).GetEnumerator())
            : Name(node);
    }

    protected override Expression VisitMember(MemberExpression node)
    {
        if (
            node.Member.Name == nameof(IGrouping<,>.Key)
            && node.Expression is ParameterExpression group
            && _parameters.Contains(group)
        )
        {
            return Name(node);
        }

        Expression? owner = Visit(node.Expression);
        return owner is NewExpression row && node.Member is FieldInfo field
            ? Tuples.Item(row, field)
            : node.Update(owner);
    }

    // What computes one value of the rows: an aggregate or a function of a
    // window, and any method that takes a sequence of the rows (string.Join).
    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        return
            !IsSequence(node)
            && (
                (IsOperator(node.Method.DeclaringType) && Holds(node))
                || node.Arguments.Any(argument => IsSequence(argument) && Holds(argument))
            )
            ? Name(node)
            : base.VisitMethodCall(node);
    }

    private static bool IsSequence(Expression node)
    {
        return node.Type != typeof(string)
            && node.Type.IsAssignableTo(typeof(IEnumerable));
    }

    // The items as one tuple, of tuples where they are more than seven.
    public static Expression Tuple(IReadOnlyList<Expression> items)
    {
        IReadOnlyList<Expression> row = items;

        while (row.Count > Items)
        {
            row = [.. row.Chunk(Items).Select(chunk => (Expression)New(chunk))];
        }

        return New(row);
    }

    private static NewExpression New(IReadOnlyList<Expression> items)
    {
        Type[] types = [.. items.Select(item => item.Type)];
        Type tuple = types.Length switch
        {
            1 => typeof(ValueTuple<>),
            2 => typeof(ValueTuple<,>),
            3 => typeof(ValueTuple<,,>),
            4 => typeof(ValueTuple<,,,>),
            5 => typeof(ValueTuple<,,,,>),
            6 => typeof(ValueTuple<,,,,,>),
            _ => typeof(ValueTuple<,,,,,,>),
        };

        return Expression.New(tuple.MakeGenericType(types).GetConstructor(types)!, items);
    }

    // The items of a tuple Tuple built, in their order.
    public static IEnumerable<Expression> Fields(Expression tuple, int count)
    {
        int size = 1;

        while (size * Items < count)
        {
            size *= Items;
        }

        return Enumerable
            .Range(0, count)
            .Select(index =>
            {
                Expression item = tuple;

                for (int step = size; step > 0; step /= Items)
                {
                    item = Expression.Field(item, $"Item{(index / step % Items) + 1}");
                }

                return item;
            });
    }

    private static Expression Root(Expression rows)
    {
        return rows switch
        {
            MethodCallExpression { Arguments.Count: > 0 } call
                when IsOperator(call.Method.DeclaringType) => Root(call.Arguments[0]),
            MemberExpression { Member.Name: nameof(PostgreSqlWindow<>.Rows) } frame =>
                frame.Expression!,
            _ => rows,
        };
    }

    private static bool IsOperator(Type? owner)
    {
        return owner == typeof(Enumerable) || owner == typeof(PostgreSqlWindows);
    }

    // An expression with other expressions in the place of its parameters.
    internal sealed class Replaced(
        IReadOnlyDictionary<ParameterExpression, Expression> values
    ) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
        {
            return values.GetValueOrDefault(node, node);
        }
    }

    private sealed class Reads(ParameterExpression parameter) : ExpressionVisitor
    {
        private bool _found;

        public static bool In(Expression node, ParameterExpression parameter)
        {
            Reads reads = new(parameter);
            _ = reads.Visit(node);
            return reads._found;
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            _found |= node == parameter;
            return node;
        }
    }
}
