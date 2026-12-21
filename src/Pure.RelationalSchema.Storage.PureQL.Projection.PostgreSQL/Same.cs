using System.Linq.Expressions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// Whether two expressions compute the same value: the same nodes, members,
// methods and constants, the parameters of their lambdas in the same places.
// The interpreter builds one operand of a query each time it is written, and
// reads a nullable operand twice (x == null ? null : f(x.Value)), so the same
// aggregate is often two trees. A node it does not know is not the same as
// any other.
internal sealed class Same
{
    private readonly Dictionary<ParameterExpression, ParameterExpression> _parameters =
    [];

    private Same() { }

    public static bool Is(Expression left, Expression right)
    {
        return new Same().Equal(left, right);
    }

    private bool Equal(Expression? left, Expression? right)
    {
        return left is null || right is null
            ? left is null && right is null
            : left.NodeType == right.NodeType
                && left.Type == right.Type
                && Nodes(left, right);
    }

    // Two nodes of one kind and type.
    private bool Nodes(Expression left, Expression right)
    {
        return (left, right) switch
        {
            (ParameterExpression first, ParameterExpression second) => first == second
                || (
                    _parameters.TryGetValue(first, out ParameterExpression? mapped)
                    && mapped == second
                ),
            (ConstantExpression first, ConstantExpression second) => Constants(
                first.Value,
                second.Value
            ),
            (DefaultExpression, DefaultExpression) => true,
            (MemberExpression first, MemberExpression second) => first.Member
                == second.Member
                && Equal(first.Expression, second.Expression),
            (UnaryExpression first, UnaryExpression second) => first.Method
                == second.Method
                && Equal(first.Operand, second.Operand),
            (BinaryExpression first, BinaryExpression second) => first.Method
                == second.Method
                && first.IsLiftedToNull == second.IsLiftedToNull
                && Equal(first.Left, second.Left)
                && Equal(first.Right, second.Right)
                && Equal(first.Conversion, second.Conversion),
            (ConditionalExpression first, ConditionalExpression second) => Equal(
                first.Test,
                second.Test
            )
                && Equal(first.IfTrue, second.IfTrue)
                && Equal(first.IfFalse, second.IfFalse),
            (MethodCallExpression first, MethodCallExpression second) => first.Method
                == second.Method
                && Equal(first.Object, second.Object)
                && All(first.Arguments, second.Arguments),
            (NewExpression first, NewExpression second) => first.Constructor
                == second.Constructor
                && All(first.Arguments, second.Arguments),
            (NewArrayExpression first, NewArrayExpression second) => All(
                first.Expressions,
                second.Expressions
            ),
            (LambdaExpression first, LambdaExpression second) => Lambdas(first, second),
            _ => false,
        };
    }

    // A constant is the same as an equal one where its equality is its value:
    // a string, an enum, or a value of the BCL that holds no other (a number,
    // a date). Any other is the same as itself only: its Equals may throw (a
    // dataset, a projection, a stored table), or ask what it holds.
    private static bool Constants(object? left, object? right)
    {
        return ReferenceEquals(left, right)
            || (left is not null && Valued(left.GetType()) && left.Equals(right));
    }

    private static bool Valued(Type type)
    {
        return type == typeof(string)
            || type.IsEnum
            || (
                type.IsValueType
                && !type.IsGenericType
                && type.Assembly == typeof(object).Assembly
            );
    }

    private bool All(IReadOnlyList<Expression> left, IReadOnlyList<Expression> right)
    {
        return left.Count == right.Count
            && left.Zip(right).All(pair => Equal(pair.First, pair.Second));
    }

    // Two lambdas of one type have as many parameters.
    private bool Lambdas(LambdaExpression left, LambdaExpression right)
    {
        foreach (
            (
                ParameterExpression first,
                ParameterExpression second
            ) in left.Parameters.Zip(right.Parameters)
        )
        {
            _parameters[first] = second;
        }

        return Equal(left.Body, right.Body);
    }
}
