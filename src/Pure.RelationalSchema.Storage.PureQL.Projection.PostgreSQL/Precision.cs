using System.Globalization;
using System.Linq.Expressions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// How many digits a decimal of a tree has at most, before its point and after
// it, where the tree says so: an integer, a constant, a parameter's value, and
// the sums, differences and products of them. Where they are 28 at most, the
// specification rounds nothing, and PostgreSQL is not asked to. A stored cell of
// double precision and a rounded value have any digits a decimal has.
internal static class Precision
{
    private const int Digits = 28;

    // The digits before the point of a 64-bit integer.
    private const int Integer = 19;

    public static bool IsWithin(Expression value)
    {
        return Of(value) is (int whole, int places) && whole + places <= Digits;
    }

    private static (int Whole, int Places)? Of(Expression value)
    {
        return value switch
        {
            _ when Closed.IsFolded(value) => Closed.TryValue(value, out decimal number)
                ? Of(number)
                : null,
            UnaryExpression { NodeType: ExpressionType.Convert } conversion => Underlying(
                conversion.Operand.Type
            ) == typeof(long)
                ? (Integer, 0)
                : Of(conversion.Operand),
            BinaryExpression operation
                when Of(operation.Left) is (int, int) left
                    && Of(operation.Right) is (int, int) right => Of(
                operation.NodeType,
                left,
                right
            ),
            _ => null,
        };
    }

    private static (int Whole, int Places)? Of(
        ExpressionType operation,
        (int Whole, int Places) left,
        (int Whole, int Places) right
    )
    {
        return operation is ExpressionType.Add or ExpressionType.Subtract
                ? (
                    Math.Max(left.Whole, right.Whole) + 1,
                    Math.Max(left.Places, right.Places)
                )
            : operation == ExpressionType.Multiply
                ? (left.Whole + right.Whole, left.Places + right.Places)
            : null;
    }

    private static (int Whole, int Places) Of(decimal number)
    {
        string whole = Math.Truncate(Math.Abs(number))
            .ToString(CultureInfo.InvariantCulture);

        return (whole == "0" ? 0 : whole.Length, number.Scale);
    }

    private static Type Underlying(Type type)
    {
        return Nullable.GetUnderlyingType(type) ?? type;
    }
}
