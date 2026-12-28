using System.Linq.Expressions;
using System.Reflection;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// Whether a value of the rows of a query is computed with a quotient or a
// mean PostgreSQL has rounded: the translator rounds them to the places of a
// System.Decimal, 29 digits for some values, where the specification keeps
// 28 (README, Known gaps), so a mean of them may end in another digit. What
// the value reads of a row is followed to where the rows below compute it,
// through the operators that pass a row on, one step at a time; of any other
// operator (a group, a left join, a set operation) every part counts, and of
// a join whose two rows are of one type both rows.
//
// Exact are the mean of a window, a whole number with its sign by a power of
// ten (Means), a division of a multiple of its divisor, a - a % b by b, and
// the microseconds of a time, a whole number of ticks / 10.
internal sealed class Rounded : ExpressionVisitor
{
    private readonly Type? _row;

    private readonly List<IReadOnlyList<MemberInfo>> _reads = [];

    private bool _found;

    private Rounded(Type? row)
    {
        _row = row;
    }

    // Whether a value over elements of the rows is.
    public static bool In(Expression value, Expression rows)
    {
        Rounded scan = new(rows.Type.GetGenericArguments()[0]);
        _ = scan.Visit(value);
        return scan._found || (scan._reads.Count > 0 && scan.Below(rows));
    }

    protected override Expression VisitMember(MemberExpression node)
    {
        return Path(node) is IReadOnlyList<MemberInfo> read
            ? Read(node, read)
            : base.VisitMember(node);
    }

    protected override Expression VisitParameter(ParameterExpression node)
    {
        return node.Type == _row ? Read(node, []) : node;
    }

    protected override Expression VisitLambda<T>(Expression<T> node)
    {
        _ = Visit(node.Body);
        return node;
    }

    protected override Expression VisitBinary(BinaryExpression node)
    {
        _found |=
            node.NodeType == ExpressionType.Divide
            && IsDecimal(node.Type)
            && !IsExact(node.Left, node.Right);
        return base.VisitBinary(node);
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        _found |= node.Method.Name == nameof(Enumerable.Average) && IsDecimal(node.Type);
        return base.VisitMethodCall(node);
    }

    private Expression Read(Expression node, IReadOnlyList<MemberInfo> path)
    {
        if (!_reads.Exists(read => read.SequenceEqual(path)))
        {
            _reads.Add(path);
        }

        return node;
    }

    // Whether what was read of the rows is computed with one below.
    private bool Below(Expression rows)
    {
        if (rows is not MethodCallExpression call)
        {
            return false;
        }

        if (call.Method.DeclaringType == typeof(PostgreSqlWindows))
        {
            return Of(call.Arguments[4], call.Arguments[0]);
        }

        switch (call.Method.Name)
        {
            case nameof(Queryable.Where):
            case nameof(Queryable.OrderBy):
            case nameof(Queryable.OrderByDescending):
            case nameof(Queryable.ThenBy):
            case nameof(Queryable.ThenByDescending):
            case nameof(Queryable.Skip):
            case nameof(Queryable.Take):
            case nameof(Queryable.Distinct):
            case nameof(Queryable.DistinctBy):
                return Below(call.Arguments[0]);
            case nameof(Queryable.Select):
                return Of(call.Arguments[1], call.Arguments[0]);
            case nameof(Queryable.Join):
                return Of(call.Arguments[4], call.Arguments[0])
                    || Of(call.Arguments[4], call.Arguments[1]);
            default:
                Rounded scan = new(null);
                _ = scan.Visit(rows);
                return scan._found;
        }
    }

    // Whether what was read of what a lambda gives of the rows is.
    private bool Of(Expression selector, Expression rows)
    {
        LambdaExpression lambda = (LambdaExpression)((UnaryExpression)selector).Operand;

        return _reads.Exists(read => In(read.Aggregate(lambda.Body, Item), rows));
    }

    private static Expression Item(Expression owner, MemberInfo member)
    {
        return owner is NewExpression && member is FieldInfo field
            ? Tuples.Item(owner, field)
            : Expression.MakeMemberAccess(owner, member);
    }

    // The members read in turn from a row, or null for a member of anything
    // else.
    private IReadOnlyList<MemberInfo>? Path(MemberExpression node)
    {
        List<MemberInfo> path = [];
        Expression? owner = node;

        while (owner is MemberExpression member)
        {
            path.Insert(0, member.Member);
            owner = member.Expression;
        }

        return owner is ParameterExpression row && row.Type == _row ? path : null;
    }

    private static bool IsDecimal(Type type)
    {
        return (Nullable.GetUnderlyingType(type) ?? type) == typeof(decimal);
    }

    private static bool IsExact(Expression dividend, Expression divisor)
    {
        return dividend switch
        {
            BinaryExpression { NodeType: ExpressionType.Multiply } signed => signed.Left
                is ConditionalExpression { IfTrue: ConstantExpression { Value: -1m } }
                && signed.Right
                    is MethodCallExpression { Method.Name: nameof(Math.Truncate) },
            BinaryExpression { NodeType: ExpressionType.Subtract } multiple =>
                multiple.Right
                    is BinaryExpression { NodeType: ExpressionType.Modulo } remainder
                    && Same.Is(remainder.Left, multiple.Left)
                    && Same.Is(remainder.Right, divisor),
            UnaryExpression { Operand: MemberExpression { Member.Name: "Ticks" } } =>
                divisor is ConstantExpression { Value: 10m },
            _ => false,
        };
    }
}
