using System.Linq.Expressions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// Whether an expression computes a value with a quotient or a mean of
// decimals, or reads one from a row that holds one. The translator rounds
// them to the 28 or 29 digits of a System.Decimal, where the specification
// keeps 28 (README, Known gaps), so what is computed from them is not
// exact. A condition reads one only to compare it, and a division of a
// multiple of its divisor, a - a % b by b, is exact.
internal sealed class Quotients : ExpressionVisitor
{
    private readonly IReadOnlySet<ParameterExpression> _rows;

    private bool _found;

    private Quotients(IReadOnlySet<ParameterExpression> rows)
    {
        _rows = rows;
    }

    // rows are the parameters whose rows hold a quotient.
    public static bool In(Expression node, IReadOnlySet<ParameterExpression> rows)
    {
        Quotients quotients = new(rows);
        _ = quotients.Visit(node);
        return quotients._found;
    }

    public override Expression? Visit(Expression? node)
    {
        if (_found || node is null || Value(node.Type) == typeof(bool))
        {
            return node;
        }

        _found = node switch
        {
            BinaryExpression { NodeType: ExpressionType.Divide } division => IsRounded(
                division
            ),
            MethodCallExpression { Method.Name: nameof(Enumerable.Average) } mean =>
                IsDecimal(mean),
            ParameterExpression row => _rows.Contains(row),
            _ => false,
        };

        return _found ? node : base.Visit(node);
    }

    private static bool IsDecimal(Expression node)
    {
        return Value(node.Type) == typeof(decimal);
    }

    private static bool IsRounded(BinaryExpression division)
    {
        return IsDecimal(division) && !IsExact(division);
    }

    private static bool IsExact(BinaryExpression division)
    {
        return division.Left is BinaryExpression multiple
            && multiple.NodeType == ExpressionType.Subtract
            && multiple.Right is BinaryExpression rest
            && rest.NodeType == ExpressionType.Modulo
            && Same.Is(multiple.Left, rest.Left)
            && Same.Is(division.Right, rest.Right);
    }

    private static Type Value(Type type)
    {
        return Nullable.GetUnderlyingType(type) ?? type;
    }
}
