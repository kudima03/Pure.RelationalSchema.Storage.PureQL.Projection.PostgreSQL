using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The decimal arithmetic of a tree, computed as the specification defines it:
// every operation exact, then rounded once, half away from zero, to 28 digits,
// a result of magnitude 10^28 or more failing. The interpreter names a decimal
// operation as C# does (+, -, *, /, Sum, Average) and computes it so when the
// tree runs in memory; to the translator the operators of decimal are exact
// numerics, and a quotient and a mean one rounded to the places of a
// System.Decimal. So, before the rest of the tree is rewritten, while every
// operation in it is one of the interpreter's,
// - a sum, a difference, a product and a Sum are PostgreSqlNumeric.Round of
//   themselves, unless they cannot have more than 28 digits (Precision);
// - a quotient is PostgreSqlNumeric.Divide, and a mean the quotient of the Sum
//   and the number of the values;
// - Math.Round(value / power, mode), how round to digits below 0 and round of a
//   quotient by a power of ten are written, reads the exact quotient, which
//   the product with that power of ten is.
// What reads such a value, a filter, an order, a group or a query above, then
// reads the specification's. An operation that reads no row, which the
// translator computes in .NET before it writes the statement, names the
// interpreter's function as its method, which the translator then calls.
//
// asString of a decimal is the text of that value. A rounding of a window
// function is computed over rows that hold the function (Windows), as a subquery
// of PostgreSQL, which the rounding is, reads no window of the rows around it.
internal sealed class Decimals : ExpressionVisitor
{
    private Decimals() { }

    public static Expression Exactly(Expression tree)
    {
        return new Decimals().Visit(tree);
    }

    // The exact value of an expression rounded once.
    public static MethodCallExpression Round(Expression value)
    {
        return Marked(nameof(PostgreSqlNumeric.Round), value);
    }

    // The exact quotient rounded once: by a number whose inverse is a decimal of
    // a few places (100, 4), the exact product with that, which is one rounding.
    public static Expression Divide(Expression dividend, Expression divisor)
    {
        return Inverse(divisor) is decimal inverse
            ? Once(
                Expression.Multiply(dividend, Expression.Constant(inverse, dividend.Type))
            )
            : Marked(nameof(PostgreSqlNumeric.Divide), dividend, divisor);
    }

    // An operation rounded once, or itself where no result of it has more than 28
    // digits.
    private static Expression Once(BinaryExpression operation)
    {
        return Precision.IsWithin(operation) ? operation : Round(operation);
    }

    // 1 / divisor where it is exact, null of any other divisor. Two numbers of 14
    // digits at most have an exact product.
    private static decimal? Inverse(Expression divisor)
    {
        return
            Closed.IsFolded(divisor)
            && Closed.TryValue(divisor, out decimal value)
            && value != 0m
            && Math.Abs(value) is < Short and > 1m / Short
            && 1m / value is decimal inverse
            && Math.Round(inverse, 14) == inverse
            && Math.Round(value, 14) == value
            && inverse * value == 1m
            ? inverse
            : null;
    }

    private const decimal Short = 100_000_000_000_000m;

    // A sum a window computes, which its rows hold until it is rounded or divided:
    // the translator rounds a sum of values that PostgreSqlNumeric rounded where
    // nothing rounds it at once, and one of values that ROUND did not. Every value
    // has 28 decimal places at most, so ROUND changes none.
    public static Expression Held(Expression function)
    {
        return
            function is MethodCallExpression { Method.Name: nameof(Enumerable.Sum) } sum
            && sum.Type == typeof(decimal?)
            && sum.Arguments[^1] is LambdaExpression selector
            ? sum.Update(
                null,
                [
                    sum.Arguments[0],
                    Expression.Lambda(
                        Expression.Convert(
                            Numbers.Rounded(
                                Expression.Property(
                                    selector.Body,
                                    nameof(Nullable<>.Value)
                                ),
                                Numbers.Places,
                                MidpointRounding.AwayFromZero
                            ),
                            typeof(decimal?)
                        ),
                        selector.Parameters
                    ),
                ]
            )
            : function;
    }

    // The square root of the exact quotient, rounded once.
    public static MethodCallExpression Sqrt(Expression dividend, Expression divisor)
    {
        return Marked(nameof(PostgreSqlNumeric.Sqrt), dividend, divisor);
    }

    // A function of PureQLMath that PostgreSqlNumeric has by the same name, value
    // by value, of the same operands in the same order: power, the roots, the
    // logarithms and the trigonometry.
    public static Expression Function(MethodCallExpression call)
    {
        return Marked(call.Method.Name, [.. call.Arguments]);
    }

    protected override Expression VisitBinary(BinaryExpression node)
    {
        Expression visited = base.VisitBinary(node);

        return
            visited is BinaryExpression operation && Operation(operation) is string name
            ? Closed.IsFolded(operation)
                ? Folded(operation, name)
                : operation.NodeType == ExpressionType.Divide
                    ? Divide(operation.Left, operation.Right)
                    : Once(operation)
            : visited;
    }

    // (long)Math.Round(value * power, mode), as the interpreter writes the
    // microseconds of an amount of seconds: the product has the digits of the
    // value, and one of 10^28 or more is no 64-bit integer either.
    protected override Expression VisitUnary(UnaryExpression node)
    {
        return
            node.NodeType is ExpressionType.Convert or ExpressionType.ConvertChecked
            && node.Type == typeof(long)
            && node.Operand is MethodCallExpression { Arguments: [_, _] } rounded
            && rounded.Method.DeclaringType == typeof(Math)
            && rounded.Method.Name == nameof(Math.Round)
            && rounded.Arguments[0]
                is BinaryExpression { NodeType: ExpressionType.Multiply } product
            && Numbers.IsPowerOfTen(product.Right)
            && !Closed.IsFolded(product)
            ? node.Update(
                rounded.Update(
                    null,
                    [
                        product.Update(Visit(product.Left), null, product.Right),
                        rounded.Arguments[1],
                    ]
                )
            )
            : base.VisitUnary(node);
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        return IsText(node) ? Text(node)
            : IsScaled(node) ? Scaled(node)
            : IsAverage(node) ? Average(node)
            : IsSum(node) ? Round(base.VisitMethodCall(node))
            : base.VisitMethodCall(node);
    }

    // Math.Round of an operation of two constants or parameters is computed in
    // .NET too, as the interpreter computes it.
    private Expression Scaled(MethodCallExpression node)
    {
        BinaryExpression quotient = (BinaryExpression)node.Arguments[0];
        Expression value = Visit(quotient.Left)!;

        return Closed.IsFolded(node)
            ? Expression.Call(
                typeof(PureQLMath).GetMethod(nameof(PureQLMath.RoundQuotient))!,
                value,
                quotient.Right,
                node.Arguments[1]
            )
            : node.Update(
                null,
                [
                    quotient.Right is ConstantExpression { Value: decimal power }
                        ? Expression.Multiply(value, Expression.Constant(1m / power))
                        : quotient.Update(value, null, Visit(quotient.Right)!),
                    node.Arguments[1],
                ]
            );
    }

    // The sum of the values over the number of those that are not null, null for
    // none. Those of all the rows of a query are the ones of a group of them, so
    // that they are read once. The mean of a value that reads no row, which the
    // translator does not divide, is the value, their maximum.
    private Expression Average(MethodCallExpression node)
    {
        LambdaExpression selector = Lambda(node.Arguments[1])!;
        Expression rows = Visit(node.Arguments[0])!;

        if (node.Method.DeclaringType == typeof(Enumerable))
        {
            return Mean(rows, selector);
        }

        Type element = selector.Parameters[0].Type;

        if (Closed.TryValue(selector.Body, out decimal _))
        {
            return Expression.Call(
                typeof(Queryable),
                nameof(Queryable.Max),
                [element, node.Type],
                rows,
                Expression.Quote(selector)
            );
        }

        ParameterExpression all = Expression.Parameter(
            typeof(IGrouping<,>).MakeGenericType(typeof(int), element),
            "all"
        );

        return Expression.Call(
            typeof(Queryable),
            nameof(Queryable.FirstOrDefault),
            [node.Type],
            Expression.Call(
                typeof(Queryable),
                nameof(Queryable.Select),
                [all.Type, node.Type],
                Expression.Call(
                    typeof(Queryable),
                    nameof(Queryable.GroupBy),
                    [element, typeof(int)],
                    rows,
                    Expression.Quote(
                        Expression.Lambda(
                            Expression.Constant(1),
                            Expression.Parameter(element, "row")
                        )
                    )
                ),
                Expression.Quote(Expression.Lambda(Mean(all, selector), all))
            )
        );
    }

    private Expression Mean(Expression rows, LambdaExpression selector)
    {
        Expression? missing = Missing(selector.Body);
        Expression count = Counted(
            rows,
            Expression.Lambda(
                missing is null ? Expression.Constant(true) : Expression.Not(missing),
                selector.Parameters
            )
        );

        return Marked(
            nameof(PostgreSqlNumeric.Divide),
            Aggregate(nameof(Enumerable.Sum), rows, selector),
            Expression.Condition(
                Expression.Equal(count, Expression.Constant(0L)),
                Expression.Constant(null, typeof(decimal?)),
                Expression.Convert(count, typeof(decimal?))
            )
        );
    }

    // The number of the rows that meet a condition. One that may fail is evaluated
    // only for those a filter of the rows keeps (Fallible.Both).
    private MethodCallExpression Counted(Expression rows, LambdaExpression condition)
    {
        return
            Fallible.Is(condition.Body)
            && rows is MethodCallExpression { Arguments: [Expression all, _] } kept
            && IsOfRows(kept, nameof(Enumerable.Where))
            && kept.Arguments[1] is LambdaExpression filter
            ? Aggregate(
                nameof(Enumerable.LongCount),
                all,
                Expression.Lambda(
                    Fallible.Both(
                        Shape.Of(filter, condition.Parameters[0]),
                        condition.Body
                    ),
                    condition.Parameters
                )
            )
            : Aggregate(nameof(Enumerable.LongCount), rows, condition);
    }

    // Whether a call is a mean as it is written here, which cannot fail where its
    // values do not: it is between the least and the greatest of them.
    public static bool IsMean(MethodCallExpression call)
    {
        return call.Method.DeclaringType == typeof(PostgreSqlNumeric)
            && call.Method.Name == nameof(PostgreSqlNumeric.Divide)
            && IsOfRows(call.Arguments[0], nameof(Enumerable.Sum))
            && call.Arguments[1] is ConditionalExpression number
            && number.IfTrue is ConstantExpression { Value: null }
            && number.IfFalse is UnaryExpression { Operand: Expression count }
            && IsOfRows(count, nameof(Enumerable.LongCount));
    }

    private static bool IsOfRows(Expression value, string aggregate)
    {
        return value is MethodCallExpression call
            && call.Method.DeclaringType == typeof(Enumerable)
            && call.Method.Name == aggregate;
    }

    private MethodCallExpression Aggregate(
        string name,
        Expression rows,
        LambdaExpression selector
    )
    {
        return Expression.Call(
            typeof(Enumerable),
            name,
            [selector.Parameters[0].Type],
            rows,
            Visit(selector)
        );
    }

    // Where a value is null, without computing it: an operation is where an
    // operand is, and a lifted one where its check says. null where it never is.
    private static Expression? Missing(Expression value)
    {
        return value switch
        {
            _ when Nullable.GetUnderlyingType(value.Type) is null => null,
            UnaryExpression { NodeType: ExpressionType.Convert } conversion => Missing(
                conversion.Operand
            ),
            ConstantExpression { Value: not null } => null,
            ConditionalExpression { IfTrue: ConstantExpression { Value: null } } check
                when Missing(check.IfFalse) is null => check.Test,
            BinaryExpression operation when Operation(operation) is not null => Either(
                Missing(operation.Left),
                Missing(operation.Right)
            ),
            _ => Expression.Equal(value, Expression.Constant(null, value.Type)),
        };
    }

    private static Expression? Either(Expression? left, Expression? right)
    {
        return left is null ? right
            : right is null ? left
            : Expression.OrElse(left, right);
    }

    // Written with 28 decimal places, so that there is a point, at which the
    // trailing zeros end. PostgreSQL writes a numeric without an exponent and
    // zero without a sign, whatever the locale.
    private Expression Text(MethodCallExpression node)
    {
        Expression operand = Visit(node.Arguments[0]);

        return Closed.IsFolded(node)
            ? node.Update(null, [operand])
            : Shape.Of(
                (decimal value) =>
                    Math.Round(value, Numbers.Places, MidpointRounding.AwayFromZero)
                        .ToString()
                        .TrimEnd('0')
                        .TrimEnd('.'),
                operand
            );
    }

    // The interpreter's function of an operation of decimals, or null of another
    // expression.
    public static string? Operation(BinaryExpression operation)
    {
        return !IsDecimal(operation.Type) ? null
            : operation.NodeType == ExpressionType.Add ? nameof(PureQLMath.Add)
            : operation.NodeType == ExpressionType.Subtract ? nameof(PureQLMath.Subtract)
            : operation.NodeType == ExpressionType.Multiply ? nameof(PureQLMath.Multiply)
            : operation.NodeType == ExpressionType.Divide ? nameof(PureQLMath.Divide)
            : null;
    }

    private static BinaryExpression Folded(BinaryExpression operation, string name)
    {
        return Expression.MakeBinary(
            operation.NodeType,
            operation.Left,
            operation.Right,
            operation.IsLiftedToNull,
            typeof(PureQLMath).GetMethod(name, [typeof(decimal), typeof(decimal)])
        );
    }

    private static MethodCallExpression Marked(string name, params Expression[] operands)
    {
        return Expression.Call(
            typeof(PostgreSqlNumeric).GetMethod(
                name,
                [.. operands.Select(operand => operand.Type)]
            )!,
            operands
        );
    }

    private static bool IsText(MethodCallExpression call)
    {
        return call.Method.DeclaringType == typeof(PureQLConversions)
            && call.Method.Name == nameof(PureQLConversions.AsString)
            && call.Arguments[0].Type == typeof(decimal);
    }

    // Math.Round(value / power, mode): a power of ten that is a constant, or the
    // interpreter's (decimal)Math.Pow(10, digits).
    private static bool IsScaled(MethodCallExpression call)
    {
        return call.Method.DeclaringType == typeof(Math)
            && call.Method.Name == nameof(Math.Round)
            && call.Arguments.Count == 2
            && call.Arguments[0]
                is BinaryExpression { NodeType: ExpressionType.Divide } quotient
            && quotient.Type == typeof(decimal)
            && Numbers.IsPowerOfTen(quotient.Right);
    }

    private static bool IsSum(MethodCallExpression call)
    {
        return call.Method.Name == nameof(Queryable.Sum)
            && IsLinq(call)
            && IsDecimal(call.Type);
    }

    // A mean of nullable decimals, as the interpreter writes every one.
    private static bool IsAverage(MethodCallExpression call)
    {
        return call.Method.Name == nameof(Queryable.Average)
            && IsLinq(call)
            && call.Type == typeof(decimal?)
            && call.Arguments.Count == 2
            && Lambda(call.Arguments[1])?.ReturnType == typeof(decimal?);
    }

    private static LambdaExpression? Lambda(Expression argument)
    {
        return argument is UnaryExpression { NodeType: ExpressionType.Quote } quote
            ? (LambdaExpression)quote.Operand
            : argument as LambdaExpression;
    }

    private static bool IsLinq(MethodCallExpression call)
    {
        return call.Method.DeclaringType == typeof(Enumerable)
            || call.Method.DeclaringType == typeof(Queryable);
    }

    private static bool IsDecimal(Type type)
    {
        return (Nullable.GetUnderlyingType(type) ?? type) == typeof(decimal);
    }
}
