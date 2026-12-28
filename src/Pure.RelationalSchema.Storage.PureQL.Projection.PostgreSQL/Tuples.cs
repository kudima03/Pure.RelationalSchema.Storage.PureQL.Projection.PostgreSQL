using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The value tuples the rows of a query are, as expressions: the values one
// holds however deep they are nested, a tuple of any values, and a tuple of
// a type built again from its values.
internal static class Tuples
{
    // The items a tuple has beside a nested rest, which the names of the
    // columns of a derived table would spell out.
    private const int Most = 7;

    private static readonly Type[] Definitions =
    [
        typeof(ValueTuple<>),
        typeof(ValueTuple<,>),
        typeof(ValueTuple<,,>),
        typeof(ValueTuple<,,,>),
        typeof(ValueTuple<,,,,>),
        typeof(ValueTuple<,,,,,>),
        typeof(ValueTuple<,,,,,,>),
    ];

    public static bool Is(Type type)
    {
        return type.IsValueType && typeof(ITuple).IsAssignableFrom(type);
    }

    // An item of a tuple, read from where it is given when the tuple is
    // built in place: (a, b).Item2 is b.
    public static Expression Item(Expression tuple, FieldInfo field)
    {
        return tuple is NewExpression created
            ? created.Arguments[
                Array.FindIndex(
                    created.Constructor!.GetParameters(),
                    parameter =>
                        string.Equals(
                            parameter.Name,
                            field.Name,
                            StringComparison.OrdinalIgnoreCase
                        )
                )
            ]
            : Expression.Field(tuple, field);
    }

    // An expression whose items of tuples built in place are read from there.
    public static Expression Read(Expression value)
    {
        return new Reader().Visit(value);
    }

    // The values of a tuple in turn, those of the tuples in it in their
    // place; a value that is no tuple is itself.
    public static IEnumerable<Expression> Values(Expression tuple)
    {
        return Is(tuple.Type)
            ? tuple.Type.GetFields().SelectMany(field => Values(Item(tuple, field)))
            : [tuple];
    }

    // A tuple of the values, nested in as few levels as they need.
    public static Expression Of(IReadOnlyList<Expression> values)
    {
        while (values.Count > Most)
        {
            values = [.. values.Chunk(Most).Select(Of)];
        }

        return Expression.New(
            Definitions[values.Count - 1]
                .MakeGenericType([.. values.Select(value => value.Type)])
                .GetConstructors()[0],
            values
        );
    }

    // The tuple of a type that holds the values, as Values gives them.
    public static Expression Of(Type type, IEnumerator<Expression> values)
    {
        if (!Is(type))
        {
            _ = values.MoveNext();
            return values.Current;
        }

        FieldInfo[] fields = type.GetFields();

        return fields.Length == 0
            ? Expression.New(type)
            : Expression.New(
                type.GetConstructors()[0],
                fields.Select(field => Of(field.FieldType, values)).ToList()
            );
    }

    private sealed class Reader : ExpressionVisitor
    {
        protected override Expression VisitMember(MemberExpression node)
        {
            Expression? owner = Visit(node.Expression);

            return
                owner is NewExpression && Is(owner.Type) && node.Member is FieldInfo field
                ? Item(owner, field)
                : node.Update(owner);
        }
    }
}
