using System.Linq.Expressions;
using System.Reflection;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// Rewrites a projection's tree for the origin's provider, bottom up: every
// RewritingTable becomes the origin's expression, rewritten in its turn (the
// Where of a filtered table holds the interpreter's functions too), also
// where LINQ captured the table in a lambda; and every call of the
// interpreter's operators and functions that PostgreSQL computes exactly as
// the PureQL specification defines becomes the translator's marker or a BCL
// shape the translator renders as that SQL (Windows, Recursion, Functions).
// A call rewritten to nothing exact is left as it is: the origin's provider
// refuses it, and the projection runs the tree in memory.
//
// The interpreter orders and compares strings by code point, and names that
// order StringComparer.Ordinal and string.CompareOrdinal in a tree; to the
// translator those are the order of UTF-16 code units, where a character
// above U+FFFF comes before U+E000..U+FFFF. They become PostgreSqlCollation.C,
// the order of code points (COLLATE "C"), which is also what .NET computes
// with it when the translator compares two closed strings itself.
internal sealed class Rewriter : ExpressionVisitor
{
    private static readonly MethodInfo CompareOrdinal = typeof(string).GetMethod(
        nameof(string.CompareOrdinal),
        [typeof(string), typeof(string)]
    )!;

    private static readonly MethodInfo CompareCodePoints =
        typeof(IComparer<string?>).GetMethod(nameof(IComparer<>.Compare))!;

    private static readonly MethodInfo IntegerModulo = typeof(PureQLMath).GetMethod(
        nameof(PureQLMath.Modulo),
        [typeof(long), typeof(long)]
    )!;

    private Rewriter() { }

    public static Expression Rewritten(Expression tree)
    {
        return new Rewriter().Visit(tree);
    }

    protected override Expression VisitConstant(ConstantExpression node)
    {
        return node.Value switch
        {
            RewritingTable table => Visit(table.Origin.Expression),
            StringComparer comparer
                when ReferenceEquals(comparer, StringComparer.Ordinal)
                    && node.Type.IsInstanceOfType(PostgreSqlCollation.C) =>
                Expression.Constant(PostgreSqlCollation.C, node.Type),
            _ => node,
        };
    }

    // A table LINQ captured in a lambda is a field of the closure: the
    // origin's expression where the tree takes a query, and otherwise the
    // stored table itself, which the origin's provider knows.
    protected override Expression VisitMember(MemberExpression node)
    {
        return
            node.Expression is ConstantExpression closure
            && node.Member is FieldInfo field
            && closure.Value is not null
            && field.GetValue(closure.Value) is RewritingTable table
            ? Captured(table, node.Type)
            : base.VisitMember(node);
    }

    private Expression Captured(RewritingTable table, Type type)
    {
        Expression origin = Visit(table.Origin.Expression);

        return type.IsAssignableFrom(origin.Type)
            ? origin
            : Expression.Constant(table.Stored, type);
    }

    // The remainder of two integers is % in a tree, and the interpreter's
    // Modulo when the tree runs in memory, where nothing is left over -1.
    // PostgreSQL's % says the same; .NET's overflows for the smallest
    // integer, so a remainder the translator may compute itself is the
    // interpreter's.
    protected override Expression VisitBinary(BinaryExpression node)
    {
        BinaryExpression visited = (BinaryExpression)base.VisitBinary(node);
        Type type = Nullable.GetUnderlyingType(visited.Type) ?? visited.Type;

        return
            visited.NodeType == ExpressionType.Modulo
            && visited.Method is null
            && type == typeof(long)
            && Closed.IsFolded(visited)
            ? Expression.MakeBinary(
                ExpressionType.Modulo,
                visited.Left,
                visited.Right,
                visited.IsLiftedToNull,
                IntegerModulo
            )
            : visited;
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        MethodCallExpression call = (MethodCallExpression)base.VisitMethodCall(node);

        return call.Method == CompareOrdinal
            ? Expression.Call(
                Expression.Constant(PostgreSqlCollation.C, typeof(IComparer<string?>)),
                CompareCodePoints,
                call.Arguments
            )
            : Windows.Rewritten(call)
                ?? Recursion.Rewritten(call)
                ?? Functions.Rewritten(call)
                ?? call;
    }
}
