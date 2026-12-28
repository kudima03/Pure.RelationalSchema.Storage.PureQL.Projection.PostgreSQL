using System.Linq.Expressions;
using System.Runtime.CompilerServices;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The expressions that compute what a tree reads of a row. A column of a row is
// an item of the tuple the query below projects, whose own row comes from the
// query below that one, down to the read of a stored cell: the parameters of
// the lambdas are mapped to the sequences they run over, and a read is followed
// through the projections. A value of several origins (the sides of a set
// operation, the branches of a conditional) has them all; one that is not
// followed (a row of a recursion, the default of a window) is its own origin.
internal sealed class Origins : ExpressionVisitor
{
    private readonly Dictionary<ParameterExpression, HashSet<Expression>> _sources = [];

    // The origins found, so that a value read twice at every one of many levels
    // is followed once.
    private readonly Dictionary<Expression, IReadOnlyList<Expression>> _origins = [];

    private Origins() { }

    public static Origins In(Expression tree)
    {
        Origins origins = new();
        _ = origins.Visit(tree);
        return origins;
    }

    // The expressions a value comes from.
    public IReadOnlyList<Expression> Of(Expression value)
    {
        if (!_origins.TryGetValue(value, out IReadOnlyList<Expression>? origins))
        {
            origins = [.. Followed(value).Distinct()];
            _origins.Add(value, origins);
        }

        return origins;
    }

    // The expressions the elements of a sequence come from; those of a group
    // are the elements of the sequence it groups.
    private IEnumerable<Expression> Elements(Expression sequence)
    {
        return sequence switch
        {
            NewArrayExpression array => array.Expressions.SelectMany(Of),
            ParameterExpression parameter
                when _sources.TryGetValue(parameter, out HashSet<Expression>? sources) =>
                IsSequence(parameter.Type)
                    ? sources.SelectMany(Elements)
                    : sources.SelectMany(Elements).SelectMany(Grouped),
            MemberExpression member when IsWindow(member.Expression?.Type) => Of(
                member.Expression!
            ),
            MemberExpression member => Of(member)
                .SelectMany(origin => origin == member ? [origin] : Elements(origin)),
            MethodCallExpression call when IsOperator(call) => Results(call),
            _ => [sequence],
        };
    }

    // The lambda an operator is given, unless it is not written in place.
    public static LambdaExpression? Lambda(Expression argument)
    {
        return argument is UnaryExpression { NodeType: ExpressionType.Quote } quote
            ? (LambdaExpression)quote.Operand
            : argument as LambdaExpression;
    }

    // Every lambda of an operator runs over its first source, but for the keys
    // and the second parameter of a join, and for that of SelectMany, which is
    // an element of what the first lambda gives.
    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        if (IsOperator(node))
        {
            foreach (LambdaExpression lambda in Lambdas(node))
            {
                bool inner = IsJoin(node) && lambda == Lambda(node.Arguments[3]);
                Map(lambda.Parameters[0], node.Arguments[inner ? 1 : 0]);

                if (lambda.Parameters.Count == 2 && IsJoin(node))
                {
                    Map(lambda.Parameters[1], node.Arguments[1]);
                }
                else if (
                    lambda.Parameters.Count == 2
                    && node.Method.Name == nameof(Queryable.SelectMany)
                    && Lambda(node.Arguments[1]) is LambdaExpression collection
                )
                {
                    Map(lambda.Parameters[1], collection.Body);
                }
            }
        }

        return base.VisitMethodCall(node);
    }

    private void Map(ParameterExpression parameter, Expression source)
    {
        if (!_sources.TryGetValue(parameter, out HashSet<Expression>? sources))
        {
            sources = [];
            _sources.Add(parameter, sources);
        }

        _ = sources.Add(source);
    }

    private IEnumerable<Expression> Followed(Expression value)
    {
        return value switch
        {
            UnaryExpression { NodeType: ExpressionType.Convert } conversion
                when Underlying(conversion.Type) == Underlying(conversion.Operand.Type) =>
                Of(conversion.Operand),
            ConditionalExpression conditional =>
            [
                .. Of(conditional.IfTrue),
                .. Of(conditional.IfFalse),
            ],
            BinaryExpression { NodeType: ExpressionType.Coalesce } coalesce =>
            [
                .. Of(coalesce.Left),
                .. Of(coalesce.Right),
            ],
            MemberExpression { Expression: Expression owner } member => Member(
                owner,
                member
            ),
            // Another row of the window (previous, next).
            MethodCallExpression { Object: Expression window } other
                when IsWindow(window.Type)
                    && other.Method.Name == nameof(PureQLWindow<>.At) => Of(window),
            ParameterExpression parameter
                when _sources.TryGetValue(parameter, out HashSet<Expression>? sources)
                    && !IsSequence(parameter.Type) => sources.SelectMany(Elements),
            _ => [value],
        };
    }

    private IEnumerable<Expression> Results(MethodCallExpression call)
    {
        IReadOnlyList<LambdaExpression> lambdas = [.. Lambdas(call)];

        return call.Method.Name switch
        {
            nameof(Queryable.Select)
            or nameof(Queryable.Join)
            or nameof(Queryable.GroupJoin)
            or nameof(PureQLWindows.Over)
                when Lambda(call.Arguments[^1]) is LambdaExpression result => Of(
                result.Body
            ),
            nameof(Queryable.SelectMany) when lambdas.Count == call.Arguments.Count - 1 =>
                lambdas.Count == 1 ? Elements(lambdas[0].Body) : Of(lambdas[1].Body),
            nameof(Queryable.Where)
            or nameof(Queryable.OrderBy)
            or nameof(Queryable.OrderByDescending)
            or nameof(Queryable.ThenBy)
            or nameof(Queryable.ThenByDescending)
            or nameof(Queryable.Skip)
            or nameof(Queryable.Take)
            or nameof(Queryable.Distinct)
            or nameof(Queryable.DistinctBy) => Elements(call.Arguments[0]),
            // The row of a left join that no row matches is all nulls.
            nameof(Queryable.DefaultIfEmpty) when call.Arguments.Count == 1 =>
            [
                .. Elements(call.Arguments[0]),
                Expression.Default(call.Type.GetGenericArguments()[0]),
            ],
            nameof(Queryable.Concat)
            or nameof(Queryable.Union)
            or nameof(Queryable.Intersect)
            or nameof(Queryable.Except) =>
            [
                .. Elements(call.Arguments[0]),
                .. Elements(call.Arguments[1]),
            ],
            _ => [call],
        };
    }

    // A member of a value: the value of a nullable, the row of a window (its
    // other members, a rank, are computed there), an item of a constructed
    // tuple (Item1 to Item7, then Rest), the key of a group, or a null of a row
    // that is missing.
    private IEnumerable<Expression> Member(Expression owner, MemberExpression member)
    {
        string name = member.Member.Name;

        return Nullable.GetUnderlyingType(owner.Type) is not null
            || (IsWindow(owner.Type) && name == nameof(PureQLWindow<>.Row))
                ? Of(owner)
            : IsWindow(owner.Type) ? [member]
            : Of(owner)
                .SelectMany(origin =>
                    origin switch
                    {
                        NewExpression created
                            when created.Type.IsAssignableTo(typeof(ITuple)) => Of(
                            created.Arguments[
                                name == "Rest" ? 7 : int.Parse(name.AsSpan(4)) - 1
                            ]
                        ),
                        DefaultExpression => [Expression.Default(member.Type)],
                        MethodCallExpression group
                            when IsGrouping(group)
                                && name == nameof(IGrouping<,>.Key)
                                && Lambda(group.Arguments[1]) is LambdaExpression key =>
                            Of(key.Body),
                        _ => [member],
                    }
                );
    }

    private IEnumerable<Expression> Grouped(Expression group)
    {
        return group is MethodCallExpression grouping && IsGrouping(grouping)
            ? Elements(grouping.Arguments[0])
            : [group];
    }

    private static IEnumerable<LambdaExpression> Lambdas(MethodCallExpression call)
    {
        return call.Arguments.Select(Lambda).OfType<LambdaExpression>();
    }

    private static bool IsOperator(MethodCallExpression call)
    {
        Type? owner = call.Method.DeclaringType;

        return owner == typeof(Queryable)
            || owner == typeof(Enumerable)
            || owner == typeof(PureQLWindows);
    }

    private static bool IsJoin(MethodCallExpression call)
    {
        return call.Method.Name is nameof(Queryable.Join) or nameof(Queryable.GroupJoin);
    }

    private static bool IsGrouping(MethodCallExpression call)
    {
        return call.Method.Name == nameof(Queryable.GroupBy) && call.Arguments.Count == 2;
    }

    // A sequence and not a group, which is an element of the grouped query.
    private static bool IsSequence(Type type)
    {
        return type.IsAssignableTo(typeof(System.Collections.IEnumerable))
            && !(
                type.IsGenericType
                && type.GetGenericTypeDefinition() == typeof(IGrouping<,>)
            );
    }

    private static bool IsWindow(Type? type)
    {
        return type is { IsGenericType: true }
            && type.GetGenericTypeDefinition() == typeof(PureQLWindow<>);
    }

    private static Type Underlying(Type type)
    {
        return Nullable.GetUnderlyingType(type) ?? type;
    }
}
