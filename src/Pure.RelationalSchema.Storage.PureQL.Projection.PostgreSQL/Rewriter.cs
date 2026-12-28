using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// Rewrites a projection's tree for the origin's provider, bottom up: every
// RewritingTable becomes the origin's expression, rewritten in its turn (the
// Where of a filtered table holds the interpreter's functions too), also
// where LINQ reads the table in a lambda (Held); and every call of the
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

    // Whether a capture is being evaluated on this thread: what it calls may
    // hand a tree to a RewritingProvider, whose rewriter then evaluates no
    // capture, so a method that gives a query of a call to itself is not
    // called without end.
    [ThreadStatic]
    private static bool _evaluating;

    private Rewriter() { }

    public static Expression Rewritten(Expression tree)
    {
        return new Rewriter().Visit(Decimals.Exactly(tree))!;
    }

    public override Expression? Visit(Expression? node)
    {
        Expression? visited = base.Visit(node);

        return visited is not null && Held(visited) is RewritingTable table
            ? Captured(table, visited.Type)
            : visited;
    }

    protected override Expression VisitConstant(ConstantExpression node)
    {
        return node.Value switch
        {
            RewritingTable table => Origin(table),
            StringComparer comparer
                when ReferenceEquals(comparer, StringComparer.Ordinal)
                    && node.Type.IsInstanceOfType(PostgreSqlCollation.C) =>
                Expression.Constant(PostgreSqlCollation.C, node.Type),
            _ => node,
        };
    }

    private Expression Origin(RewritingTable table)
    {
        return Visit(Decimals.Exactly(table.Origin.Expression))!;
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

    // A stored table is a constant of any type it has; the query of a
    // filtered table, rewritten, is no value, and is converted.
    private Expression Captured(RewritingTable table, Type type)
    {
        Expression origin = Origin(table);

        return type.IsAssignableFrom(origin.Type) ? origin
            : origin is ConstantExpression ? Expression.Constant(table.Stored, type)
            : Expression.Convert(origin, type);
    }

    // The table a lambda reads otherwise than as a local: a member of a
    // captured object, a static, an indexer or a method that returns it, a
    // delegate, a conversion of one of them. The origin's provider evaluates
    // such a capture and takes the tree of the query it holds, and a
    // RewritingTable holds none it knows; so the capture is evaluated here
    // as it is there: one that reads no parameter, of a type a table has,
    // and no query operator, which is a part of the tree. One that refuses
    // to be called (NotSupportedException) is left to the provider.
    private static RewritingTable? Held(Expression node)
    {
        if (
            _evaluating
            || !IsCapture(node)
            || !IsQuery(node.Type)
            || !node.Type.IsAssignableFrom(typeof(RewritingTable))
            || !Closed.Is(node)
        )
        {
            return null;
        }

        _evaluating = true;

        try
        {
            return Closed.Value<object?>(node) as RewritingTable;
        }
        catch (NotSupportedException)
        {
            return null;
        }
        finally
        {
            _evaluating = false;
        }
    }

    private static bool IsCapture(Expression node)
    {
        return node switch
        {
            MemberExpression or InvocationExpression => true,
            UnaryExpression { NodeType: ExpressionType.Convert } conversion => IsCapture(
                conversion.Operand
            ),
            MethodCallExpression call => !IsOperator(call.Method.DeclaringType),
            _ => false,
        };
    }

    // The query operators of LINQ, of the interpreter and of the translator
    // are the tree, not captures of a query.
    private static bool IsOperator(Type? owner)
    {
        return owner == typeof(Queryable)
            || owner == typeof(Enumerable)
            || owner?.Assembly == typeof(PureQLProjection).Assembly
            || owner?.Assembly == typeof(PostgreSqlWindows).Assembly;
    }

    // A query, or a sequence typed by an interface a query implements.
    private static bool IsQuery(Type type)
    {
        return type.IsAssignableTo(typeof(IQueryable))
            || (type.IsInterface && type.IsAssignableTo(typeof(IEnumerable)));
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

    protected override Expression VisitUnary(UnaryExpression node)
    {
        UnaryExpression conversion = (UnaryExpression)base.VisitUnary(node);

        return Numbers.PowerOfTen(conversion) ?? conversion;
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
                ?? Zones.Rewritten(call)
                ?? Calendar.Rewritten(call)
                ?? call;
    }
}
