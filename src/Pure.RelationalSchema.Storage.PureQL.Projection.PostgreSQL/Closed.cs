using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The value of a closed expression: one that reads no parameter of a lambda
// around it, such as a constant or the bound value of a query parameter. The
// markers take some of their arguments as values (a frame, an offset, a
// depth), which the interpreter computes from literals and parameters.
internal static class Closed
{
    public static T Value<T>(Expression expression)
    {
        return expression is ConstantExpression { Value: T value }
            ? value
            : Expression
                .Lambda<Func<T>>(Expression.Convert(expression, typeof(T)))
                .Compile(preferInterpretation: true)();
    }

    // The value of an expression that has one. An expression that reads a
    // parameter has none, and neither has one that fails: the Value of a
    // nullable that is null, as the interpreter reads a null query parameter
    // under a null check of its own, or an operation of the specification
    // (modulo(1, 0), asInteger("x")), which is an error only where a row
    // evaluates it. What takes the value then stays as it is. Nor has one that
    // holds a query (the count of all rows): its value is that of the statement
    // which reads it, not of one sent before.
    public static bool TryValue<T>(
        Expression expression,
        [NotNullWhen(true)] out T? value
    )
    {
        value = default;

        if (!IsFolded(expression))
        {
            return false;
        }

        try
        {
            value = Value<T>(expression);
            return value is not null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // Whether an expression reads no parameter but those of the lambdas
    // inside it, so its value can be computed.
    public static bool Is(Expression expression)
    {
        Parameters parameters = new();
        _ = parameters.Visit(expression);
        return !parameters.Found;
    }

    // Whether the translator may compute an expression itself: it runs in
    // .NET, before it writes the statement, every part of a tree that holds
    // no parameter, no lambda and no query operator, with .NET's meaning of
    // that part.
    public static bool IsFolded(Expression expression)
    {
        Rows rows = new();
        _ = rows.Visit(expression);
        return !rows.Found;
    }

    private sealed class Parameters : ExpressionVisitor
    {
        private readonly List<ParameterExpression> _declared = [];

        public bool Found { get; private set; }

        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            _declared.AddRange(node.Parameters);
            Expression lambda = base.VisitLambda(node);
            _declared.RemoveRange(
                _declared.Count - node.Parameters.Count,
                node.Parameters.Count
            );
            return lambda;
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            Found |= !_declared.Contains(node);
            return node;
        }
    }

    private sealed class Rows : ExpressionVisitor
    {
        public bool Found { get; private set; }

        public override Expression? Visit(Expression? node)
        {
            return Found ? node : base.Visit(node);
        }

        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            Found = true;
            return node;
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            Found = true;
            return node;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            Type? owner = node.Method.DeclaringType;
            Found |=
                (
                    owner == typeof(Queryable)
                    && node.Method.Name != nameof(Queryable.AsQueryable)
                )
                || owner == typeof(PostgreSqlWindows)
                || owner == typeof(PostgreSqlRecursion)
                || owner == typeof(PostgreSqlNumeric);
            return base.VisitMethodCall(node);
        }
    }
}
