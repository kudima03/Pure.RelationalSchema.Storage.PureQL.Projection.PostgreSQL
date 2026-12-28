using System.Linq.Expressions;
using System.Reflection;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The lambdas of a window over rows of one type, over the same rows held in
// another: a parameter that is a row becomes the read of the row from one of
// the other type, and one that is the rows, or the window, that of the other
// rows, with the operators over them.
internal sealed class Rebased(Type from, Type to, Func<Expression, Expression> read)
    : ExpressionVisitor
{
    private readonly Dictionary<ParameterExpression, Expression> _values = [];

    // Whether every lambda computes something of a row, not the row itself:
    // the rows an operator would give then have no type to be held in.
    public static bool Can(IEnumerable<Expression?> lambdas, Type from)
    {
        Rows rows = new(from);

        foreach (Expression? lambda in lambdas)
        {
            _ = rows.Visit(lambda);
        }

        return !rows.Found;
    }

    // What a parameter reads instead.
    public void Set(ParameterExpression parameter, Expression value)
    {
        _values[parameter] = value;
    }

    protected override Expression VisitLambda<T>(Expression<T> node)
    {
        ParameterExpression[] parameters = [.. node.Parameters.Select(Declared)];

        return Expression.Lambda(Moved(node.Type), Visit(node.Body), parameters);
    }

    protected override Expression VisitParameter(ParameterExpression node)
    {
        return _values.GetValueOrDefault(node, node);
    }

    protected override Expression VisitMember(MemberExpression node)
    {
        Expression? owner = Visit(node.Expression);

        return owner is NewExpression && node.Member is FieldInfo field
                ? Tuples.Item(owner, field)
            : owner is null || owner.Type == node.Expression!.Type ? node.Update(owner)
            : Expression.Property(owner, node.Member.Name);
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        MethodInfo method = node.Method;

        return Expression.Call(
            Visit(node.Object),
            method.IsGenericMethod
                ? method
                    .GetGenericMethodDefinition()
                    .MakeGenericMethod([.. method.GetGenericArguments().Select(Moved)])
                : method,
            Visit(node.Arguments)
        );
    }

    private ParameterExpression Declared(ParameterExpression parameter)
    {
        Type type = Moved(parameter.Type);

        if (type == parameter.Type)
        {
            return parameter;
        }

        ParameterExpression declared = Expression.Parameter(type, parameter.Name);
        _values[parameter] = parameter.Type == from ? read(declared) : declared;
        return declared;
    }

    // The type with the rows held in the other type, but not where a row is
    // an item of a tuple, which holds it as it is.
    private Type Moved(Type type)
    {
        return type == from ? to
            : type.IsGenericType && !Tuples.Is(type)
                ? type.GetGenericTypeDefinition()
                    .MakeGenericType([.. type.GetGenericArguments().Select(Moved)])
            : type;
    }

    private sealed class Rows(Type row) : ExpressionVisitor
    {
        public bool Found { get; private set; }

        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            Found |= node.ReturnType == row;
            return base.VisitLambda(node);
        }
    }
}
