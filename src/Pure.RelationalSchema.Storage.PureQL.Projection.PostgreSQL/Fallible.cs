using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;
using Pure.Primitives.Abstractions.String;
using Pure.RelationalSchema.Abstractions.Column;
using Pure.RelationalSchema.Storage.Abstractions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// Whether an expression may fail for some row: it holds anything but reads
// of a row's values (also of another row of the window, and of a stored
// cell, which PostgreSQL reads as its column), constants, comparisons,
// conditions, tuples, conversions that keep every value, the mappings of
// UnicodeText, which every text has, the regular expressions, whose patterns
// are known here (RegularExpressions, Removables), and LINQ's own operators
// (whose lambdas are visited in their turn). Arithmetic overflows and divides
// by zero, and a function may refuse its argument, but arithmetic of so few digits
// that no result is out of range (Precision) does neither.
internal sealed class Fallible : ExpressionVisitor
{
    private bool _found;

    public static bool Is(Expression expression)
    {
        Fallible fallible = new();
        _ = fallible.Visit(expression);
        return fallible._found;
    }

    // Both conditions, the second evaluated only where the first is true: the first
    // may be null in PostgreSQL, where it is false in the tree, and NULL AND a
    // condition evaluates the condition.
    public static Expression Both(Expression first, Expression second)
    {
        return Is(second)
            ? Expression.Condition(first, second, Expression.Constant(false))
            : Expression.AndAlso(first, second);
    }

    public override Expression? Visit(Expression? node)
    {
        if (
            node is MethodCallExpression rounded
            && Precision.IsScaledDown(rounded, out Expression? value)
        )
        {
            _ = Visit(value);
            return node;
        }

        _found |= node is not null && !IsSafe(node);
        return _found ? node : base.Visit(node);
    }

    private static bool IsSafe(Expression node)
    {
        return node switch
        {
            UnaryExpression { NodeType: ExpressionType.Convert } conversion => Keeps(
                conversion
            ),
            MethodCallExpression call => call.Method.DeclaringType == typeof(Enumerable)
                || call.Method.DeclaringType == typeof(Queryable)
                || call.Method.DeclaringType == typeof(PostgreSqlRegex)
                || call.Object?.Type.Name == typeof(PureQLWindow<>).Name
                || call.Method.Name
                    is nameof(IComparer<>.Compare)
                        or nameof(string.CompareOrdinal)
                        or nameof(Equals)
                || IsCell(call)
                || Decimals.IsMean(call)
                || UnicodeText.IsMapping(call),
            BinaryExpression operation
                when Nullable.GetUnderlyingType(operation.Type) == typeof(decimal)
                    || operation.Type == typeof(decimal) => Precision.IsWithin(operation)
                || operation.NodeType == ExpressionType.Coalesce,
            NewExpression created => created.Type.FullName?.StartsWith(
                "System.ValueTuple",
                StringComparison.Ordinal
            ) == true,
            _ => node.NodeType
                is ExpressionType.Parameter
                    or ExpressionType.Constant
                    or ExpressionType.Default
                    or ExpressionType.MemberAccess
                    or ExpressionType.Lambda
                    or ExpressionType.Quote
                    or ExpressionType.Equal
                    or ExpressionType.NotEqual
                    or ExpressionType.LessThan
                    or ExpressionType.LessThanOrEqual
                    or ExpressionType.GreaterThan
                    or ExpressionType.GreaterThanOrEqual
                    or ExpressionType.AndAlso
                    or ExpressionType.OrElse
                    or ExpressionType.Not
                    or ExpressionType.Conditional
                    or ExpressionType.Coalesce
                    or ExpressionType.NewArrayInit,
        };
    }

    // The read of a stored cell, as the interpreter writes it: the cell of a
    // column (row.Cells[column]), and whether its text is empty or the text
    // parsed (string.IsNullOrEmpty(text), long.Parse(text, ...), and so on).
    // PostgreSQL reads the column.
    private static bool IsCell(MethodCallExpression call)
    {
        return IsCellOf(call)
            || (
                call.Object is null
                && call.Method.Name is nameof(string.IsNullOrEmpty) or nameof(long.Parse)
                && call.Arguments[0] is MemberExpression text
                && text.Member.Name == nameof(IString.TextValue)
                && text.Expression is MemberExpression value
                && value.Expression is MethodCallExpression cell
                && IsCellOf(cell)
            );
    }

    private static bool IsCellOf(MethodCallExpression call)
    {
        return call.Method.DeclaringType == typeof(IReadOnlyDictionary<IColumn, ICell>);
    }

    // A conversion every value of the operand's type has a result of: to the
    // type itself, nullable or not, to a type it is, and of an integer to a
    // wider number.
    private static bool Keeps(UnaryExpression conversion)
    {
        Type from =
            Nullable.GetUnderlyingType(conversion.Operand.Type)
            ?? conversion.Operand.Type;
        Type to = Nullable.GetUnderlyingType(conversion.Type) ?? conversion.Type;

        return (conversion.Method is null && to.IsAssignableFrom(from))
            || (from == typeof(int) && to == typeof(long))
            || ((from == typeof(int) || from == typeof(long)) && to == typeof(decimal));
    }
}
