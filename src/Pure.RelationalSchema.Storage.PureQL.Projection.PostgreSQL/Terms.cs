using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The rounded values the aggregates of a frame that moves with the row fold,
// each once, by the name the rows then hold it by (WindowRows). PostgreSQL
// computes what such an aggregate folds whenever a row enters its frame and
// whenever one leaves it, so a value rounded in place is computed several times
// for every row.
//
// So is a decimal a statistic sorts, which goes into the array of every frame that
// holds its row: one read from a cell of double precision is computed too (Cells).
//
// A value is computed for every row before the window: a frame holds its current
// row, so an aggregate without a predicate reads the value of every row too.
internal sealed class Terms(ParameterExpression row) : ExpressionVisitor
{
    private const string Growing = "UNBOUNDED PRECEDING";

    private readonly List<(ParameterExpression Name, Expression Value)> _values = [];

    // Whether the values being visited are those a statistic sorts (OrderStatistic).
    private bool _sorted;

    public IReadOnlyList<(ParameterExpression Name, Expression Value)> Values => _values;

    // Whether a window has a frame rows leave as it moves.
    public static bool Move(Window window)
    {
        return window.Frame?.TextValue.Contains(Growing, StringComparison.Ordinal)
            == false;
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        if (OrderStatistic.Of(node) is not null)
        {
            _sorted = true;
            Expression statistic = base.VisitMethodCall(node);
            _sorted = false;
            return statistic;
        }

        return
            node.Method.DeclaringType == typeof(Enumerable)
            && node.Arguments.Count == 2
            && node.Arguments[0] is MemberExpression { Expression: ParameterExpression }
            && node.Arguments[^1] is LambdaExpression { Parameters.Count: 1 } selector
            && selector.Parameters[0] is ParameterExpression one
            && one.Type == row.Type
            && IsComputed(selector.Body)
            ? node.Update(
                null,
                [
                    node.Arguments[0],
                    Expression.Lambda(Named(selector.Body, one), selector.Parameters),
                ]
            )
            : base.VisitMethodCall(node);
    }

    // A value of a row by its name, a tuple of them by those of its items.
    private Expression Named(Expression term, ParameterExpression one)
    {
        if (term is NewExpression tuple && Tuples.Is(tuple.Type))
        {
            return tuple.Update(tuple.Arguments.Select(item => Named(item, one)));
        }

        if (!IsComputed(term))
        {
            return term;
        }

        Rebased moved = new(row.Type, row.Type, value => value);
        moved.Set(one, row);
        Expression value = moved.Visit(term);
        ParameterExpression? name = _values.Find(held => Same.Is(held.Value, value)).Name;

        if (name is null)
        {
            name = Expression.Parameter(value.Type, "term");
            _values.Add((name, value));
        }

        return name;
    }

    private bool IsComputed(Expression value)
    {
        return Rounding.IsIn(value) || (_sorted && value.Type == typeof(decimal?));
    }

    private sealed class Rounding : ExpressionVisitor
    {
        private bool _found;

        public static bool IsIn(Expression value)
        {
            Rounding rounding = new();
            _ = rounding.Visit(value);
            return rounding._found;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            _found |= node.Method.DeclaringType == typeof(PostgreSqlNumeric);
            return base.VisitMethodCall(node);
        }
    }
}
