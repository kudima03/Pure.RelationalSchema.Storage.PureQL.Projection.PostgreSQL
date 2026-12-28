using System.Collections.Immutable;
using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// What the values a lambda reads are to a subquery written in it. The
// translator writes what a Select computes in the place where it is read, so a
// subquery may read a value that is plain, computed of the columns of tables
// alone. A computed key of a group is not (the server finds no column of it),
// nor are an aggregate and a window function (a COUNT(*) in a subquery counts
// its own rows), nor what comes of an operator not known here. The values are
// followed from the tables on, through the operators and the tuples the
// interpreter builds the rows of.
internal sealed class PlainRows
{
    private readonly ImmutableDictionary<ParameterExpression, Value> _parameters;

    private PlainRows(ImmutableDictionary<ParameterExpression, Value> parameters)
    {
        _parameters = parameters;
    }

    public static PlainRows None { get; } = new([]);

    // Whether every value the operands of a call read is plain.
    public bool Hold(MethodCallExpression call)
    {
        return call.Arguments.All(argument => Of(argument).IsPlain);
    }

    // With the parameters of the lambdas of a query operator: a row of its
    // source first, and then the row or the rows it is joined to, or the rows of
    // its window.
    public PlainRows Within(MethodCallExpression call)
    {
        return IsOperator(call) ? Within(call, Of(call.Arguments[0]).Element) : this;
    }

    // An operand is read once here: read again at every level of nested
    // operators, it would be read twice as often at each.
    private PlainRows Within(MethodCallExpression call, Value row)
    {
        bool isJoin =
            call.Method.Name is nameof(Queryable.Join) or nameof(Queryable.GroupJoin);
        Value inner = isJoin ? Of(call.Arguments[1]) : Value.Unknown;
        PlainRows rows = this;

        for (int index = 1; index < call.Arguments.Count; index++)
        {
            if (Lambda(call.Arguments[index]) is LambdaExpression lambda)
            {
                bool isOrder =
                    index == 2 && call.Method.Name == nameof(PostgreSqlWindows.Over);

                rows = rows.With(
                    lambda.Parameters[0],
                    isJoin && index == 3 ? inner.Element
                        : isOrder ? Value.Rows(row)
                        : row
                );

                if (lambda.Parameters.Count == 2)
                {
                    rows = rows.With(
                        lambda.Parameters[1],
                        call.Method.Name switch
                        {
                            nameof(Queryable.Join) => inner.Element,
                            nameof(Queryable.GroupJoin) => inner,
                            nameof(Queryable.SelectMany) => rows.Of(
                                Lambda(call.Arguments[1])!.Body
                            ).Element,
                            nameof(PostgreSqlWindows.Over) => Value.Rows(row),
                            _ => Value.Unknown,
                        }
                    );
                }
            }
        }

        return rows;
    }

    private PlainRows With(ParameterExpression parameter, Value value)
    {
        return new PlainRows(_parameters.SetItem(parameter, value));
    }

    private Value Of(Expression node)
    {
        return node switch
        {
            ParameterExpression parameter => _parameters.GetValueOrDefault(
                parameter,
                Value.Unknown
            ),
            ConstantExpression { Value: IQueryable } => Value.Rows(Value.Plain),
            NewExpression created when Tuples.Is(created.Type) => Value.Tuple([
                .. created.Arguments.Select(Of),
            ]),
            MemberExpression { Expression: { } owner } member => Of(owner)
                .Member(member.Member.Name),
            MethodCallExpression call when IsOperator(call) => Operated(call),
            _ => Parts.Of(node).All(part => Of(part).IsPlain)
                ? Value.Plain
                : Value.Unknown,
        };
    }

    // The rows an operator gives.
    private Value Operated(MethodCallExpression call)
    {
        Value rows = Of(call.Arguments[0]);

        return call.Method.Name switch
        {
            nameof(Queryable.Where)
            or nameof(Queryable.OrderBy)
            or nameof(Queryable.OrderByDescending)
            or nameof(Queryable.ThenBy)
            or nameof(Queryable.ThenByDescending)
            or nameof(Queryable.Skip)
            or nameof(Queryable.Take)
            or nameof(Queryable.Distinct)
            or nameof(Queryable.AsQueryable)
            or nameof(Queryable.DefaultIfEmpty) => rows,
            nameof(Queryable.First) when call.Method.DeclaringType == typeof(Queryable) =>
                rows.Element,
            nameof(Queryable.GroupBy) when call.Arguments.Count == 2 => Value.Rows(rows),
            nameof(Queryable.Select)
            or nameof(Queryable.SelectMany)
            or nameof(Queryable.Join)
            or nameof(Queryable.GroupJoin)
            or nameof(PostgreSqlWindows.Over) => Lambda(call.Arguments[^1])
                is LambdaExpression selector
                ? Value.Rows(Within(call, rows.Element).Of(selector.Body))
                : Value.Unknown,
            _ => Value.Unknown,
        };
    }

    private static bool IsOperator(MethodCallExpression call)
    {
        Type? owner = call.Method.DeclaringType;

        return (
                owner == typeof(Queryable)
                || owner == typeof(Enumerable)
                || owner == typeof(PostgreSqlWindows)
            ) && !call.Arguments[0].Type.IsArray;
    }

    private static LambdaExpression? Lambda(Expression argument)
    {
        return argument is UnaryExpression { NodeType: ExpressionType.Quote } quote
            ? (LambdaExpression)quote.Operand
            : argument as LambdaExpression;
    }

    // A value computed of columns alone, a tuple of values, the rows of a query,
    // a group or a window by one of them, or anything else.
    private sealed class Value(Value? element, IReadOnlyList<Value> items)
    {
        public static Value Plain { get; } = new(null, []);

        public static Value Unknown { get; } = new(null, []);

        public bool IsPlain =>
            this == Plain || (items.Count > 0 && items.All(item => item.IsPlain));

        public Value Element => element ?? Unknown;

        public static Value Rows(Value element)
        {
            return new Value(element, []);
        }

        public static Value Tuple(IReadOnlyList<Value> items)
        {
            return new Value(null, items);
        }

        public Value Member(string name)
        {
            return this == Plain ? Plain
                : element is not null && name == nameof(PostgreSqlWindow<>.Rows) ? this
                : items
                    .Select((item, index) => (Name: $"Item{index + 1}", Item: item))
                    .Where(item => item.Name == name)
                    .Select(item => item.Item)
                    .FirstOrDefault(Unknown);
        }
    }

    // The expressions an expression is made of.
    private sealed class Parts : ExpressionVisitor
    {
        private readonly List<Expression> _parts = [];

        private bool _isWithin;

        public static IReadOnlyList<Expression> Of(Expression node)
        {
            Parts parts = new();
            _ = parts.Visit(node);
            return parts._parts;
        }

        public override Expression? Visit(Expression? node)
        {
            if (node is null || !_isWithin)
            {
                _isWithin = true;
                return base.Visit(node);
            }

            _parts.Add(node);
            return node;
        }
    }
}
