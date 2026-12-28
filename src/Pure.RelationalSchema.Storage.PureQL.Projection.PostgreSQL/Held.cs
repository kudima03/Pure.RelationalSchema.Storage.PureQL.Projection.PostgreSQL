using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The functions of a window in an expression, each once, by the name of the
// value the rows then hold for it (WindowRows): what reads them, computed
// over the rows that hold them, reads the names.
internal sealed class Held(ParameterExpression window) : ExpressionVisitor
{
    private readonly List<(ParameterExpression Name, Expression Value)> _values = [];

    public IReadOnlyList<(ParameterExpression Name, Expression Value)> Values => _values;

    // Whether an expression is a function of a window: an aggregate of the
    // rows of its frame, the array of them included but not what is read from it,
    // also a statistic that Statistics writes later, or a function of the marker.
    public static bool Is(Expression node, ParameterExpression window)
    {
        return node is MethodCallExpression call && Root(call) == window;
    }

    // Whether an expression rounds what a function of a window computes, or
    // divides it (PostgreSqlNumeric), in a subquery that names it, where
    // PostgreSQL computes no window function of the rows around it.
    public static bool IsRounded(Expression node, ParameterExpression window)
    {
        Roundings roundings = new(window);
        _ = roundings.Visit(node);
        return roundings.Found;
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        if (!Is(node, window))
        {
            return base.VisitMethodCall(node);
        }

        ParameterExpression? name = _values
            .Find(value => Same.Is(value.Value, node))
            .Name;

        if (name is null)
        {
            name = Expression.Parameter(node.Type, "value");
            _values.Add((name, node));
        }

        return name;
    }

    private static Expression? Root(Expression node)
    {
        return node switch
        {
            MethodCallExpression
            {
                Arguments: [
                    MethodCallExpression { Method.Name: nameof(Enumerable.ToArray) },
                    ..,
                ],
            } => node,
            MethodCallExpression call
                when call.Method.DeclaringType == typeof(Enumerable)
                    || call.Method.DeclaringType == typeof(PostgreSqlWindows)
                    || call.Method.DeclaringType == typeof(PureQLAggregates) => Root(
                call.Arguments[0]
            ),
            MemberExpression { Expression: ParameterExpression window } => window,
            _ => node,
        };
    }

    private sealed class Roundings(ParameterExpression window) : ExpressionVisitor
    {
        // Whether what is being visited is an operand of a rounding.
        private bool _operand;

        public bool Found { get; private set; }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            Found |= _operand && Is(node, window);

            bool operand = _operand;
            _operand |= node.Method.DeclaringType == typeof(PostgreSqlNumeric);
            Expression visited = base.VisitMethodCall(node);
            _operand = operand;
            return visited;
        }
    }
}
