using System.Linq.Expressions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// A value of a row that may fail, computed from the largest parts of it that
// read the row and cannot: f(row.a, row.b) from what is read for row.a and
// row.b. A window function then reads the parts in another row of the window,
// for every row, and f is computed where the value is read. A nullable value
// is read once, not for its null check and its value apart.
internal sealed class Parts(
    ParameterExpression row,
    Func<LambdaExpression, Expression> read
) : ExpressionVisitor
{
    // The value, or what is read for it as it is where it cannot fail.
    public static Expression Read(
        LambdaExpression selector,
        Func<LambdaExpression, Expression> read
    )
    {
        return Fallible.Is(selector.Body)
            ? new Parts(selector.Parameters[0], read).Visit(selector.Body)!
            : read(selector);
    }

    public override Expression? Visit(Expression? node)
    {
        return node is null || !Aggregates.Reading.Of(node, row) ? node
            : Fallible.Is(node) || IsOfNullable(node) ? base.Visit(node)
            : read(Expression.Lambda(node, row));
    }

    private static bool IsOfNullable(Expression node)
    {
        return node switch
        {
            MemberExpression { Member.Name: nameof(Nullable<>.Value) } member =>
                Nullable.GetUnderlyingType(member.Expression!.Type) is not null,
            BinaryExpression { NodeType: ExpressionType.Equal } check => check.Right
                is ConstantExpression { Value: null },
            _ => false,
        };
    }
}
