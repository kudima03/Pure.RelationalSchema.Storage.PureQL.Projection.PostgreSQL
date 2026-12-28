using System.Globalization;
using System.Linq.Expressions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// asString of a decimal, rewritten before the rest of the tree, where the
// arithmetic of its operand is still as the interpreter wrote it. A numeric of
// PostgreSQL is not rounded to the 28 digits of the specification, and the
// translator rounds a quotient to the 29 digits a System.Decimal may hold; the
// interpreter rounds a decimal it reads, but not one that is part of a text. So
// the operand is computed again as the specification does, every operation of it
// exactly and rounded once, half away from zero, to the most decimal places
// that fit in 28 digits, and failing from 10^28 on.
//
// That takes the operands of an operation, whose own digits are those of the
// specification where they are read from a stored cell, a text, an integer or a
// constant (Grade follows a column of the row to what computes it in the
// queries below, Origins). A sum, a difference, a product or a sum of rows that
// a query below computed is still exact, and is rounded here. A quotient or an
// average it computed was rounded otherwise, and cannot be rounded again to the
// right digit; a function PostgreSQL computes otherwise has no digits to keep:
// asString of what holds one is left, and the query runs in memory. So is
// asString of arithmetic so deep that its text would repeat a value too often,
// as a rounding reads its value three times, and a quotient its operands more.
internal sealed class Decimals : ExpressionVisitor
{
    // How often a value may be repeated: PostgreSQL plans a few hundred of a
    // long operand for seconds, longer than the query takes in memory.
    private const int MaxCopies = 150;

    // The last decimal place of a decimal.
    private const decimal Unit = 0.0000000000000000000000000001m;

    private const string TooLarge = "a decimal of magnitude 10^28 or more";

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private readonly Origins _origins;

    private readonly Dictionary<Expression, Digits> _grades = [];

    // The aggregates the texts written in the lambda being visited read, which
    // the tree did not hold.
    private List<Expression> _aggregates = [];

    private Decimals(Origins origins)
    {
        _origins = origins;
    }

    // How PostgreSQL's value of an expression stands to the specification's: the
    // same, exact and to be rounded once, or neither.
    private enum Digits
    {
        Same,
        Exact,
        Other,
    }

    // The specification's value of an operand that is not null, and how many
    // times it repeats what it reads.
    private sealed record Computation(Expression Value, int Copies);

    public static Expression Written(Expression tree)
    {
        return new Decimals(Origins.In(tree)).Visit(tree);
    }

    protected override Expression VisitLambda<T>(Expression<T> node)
    {
        List<Expression> aggregates = _aggregates;

        _aggregates = [];
        Expression visited = base.VisitLambda(node);
        _aggregates = aggregates;
        return visited;
    }

    // A lifted operation, x == null ? null : f(x.Value): the aggregates f now
    // reads instead of x are read by a check too (none is null where x is not),
    // so PostgreSQL computes them wherever it computes x, and they are no
    // aggregates only some rows evaluate (Aggregates).
    protected override Expression VisitConditional(ConditionalExpression node)
    {
        Expression test = Visit(node.Test);
        Expression first = Visit(node.IfTrue);
        int read = _aggregates.Count;
        Expression second = Visit(node.IfFalse);

        if (Aggregates.IsLifted(node))
        {
            test = _aggregates
                .Skip(read)
                .Aggregate(
                    test,
                    (checks, aggregate) =>
                        Expression.OrElse(
                            checks,
                            Expression.Equal(
                                aggregate,
                                Expression.Constant(null, aggregate.Type)
                            )
                        )
                );
            _aggregates.RemoveRange(read, _aggregates.Count - read);
        }

        return node.Update(test, first, second);
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        MethodCallExpression call = (MethodCallExpression)base.VisitMethodCall(node);

        if (
            node.Method.DeclaringType != typeof(PureQLConversions)
            || node.Method.Name != nameof(PureQLConversions.AsString)
            || node.Arguments[0].Type != typeof(decimal)
            || Closed.IsFolded(node.Arguments[0])
        )
        {
            return call;
        }

        int read = _aggregates.Count;

        if (Computed(call.Arguments[0]) is { Copies: <= MaxCopies } operand)
        {
            return Text(operand.Value);
        }

        _aggregates.RemoveRange(read, _aggregates.Count - read);
        return call;
    }

    // Written with 28 decimal places, so that there is a point, at which the
    // trailing zeros end. PostgreSQL writes a numeric without an exponent and
    // zero without a sign, whatever the locale.
    private static Expression Text(Expression operand)
    {
        return Shape.Of(
            (decimal value) =>
                Math.Round(value, 28, MidpointRounding.AwayFromZero)
                    .ToString()
                    .TrimEnd('0')
                    .TrimEnd('.'),
            operand
        );
    }

    // The computation of the specification's value of an operand, or null where
    // there is none.
    private Computation? Computed(Expression value)
    {
        return value switch
        {
            UnaryExpression { NodeType: ExpressionType.Convert } conversion
                when Underlying(conversion.Operand.Type) == typeof(decimal) => Computed(
                conversion.Operand
            ),
            MemberExpression { Expression: Expression owner }
                when Nullable.GetUnderlyingType(owner.Type) is not null => Computed(
                owner
            ),
            ConditionalExpression conditional => Chosen(
                conditional.Test,
                conditional.IfTrue,
                conditional.IfFalse
            ),
            BinaryExpression { NodeType: ExpressionType.Coalesce } coalesce => Chosen(
                Expression.Equal(
                    coalesce.Left,
                    Expression.Constant(null, coalesce.Left.Type)
                ),
                coalesce.Right,
                coalesce.Left
            ),
            BinaryExpression binary => Computed(binary),
            MethodCallExpression call when IsRounding(call) => Computed(call.Arguments[0])
                is Computation operand
                ? new Computation(
                    Expression.Call(
                        call.Method,
                        [operand.Value, .. call.Arguments.Skip(1)]
                    ),
                    operand.Copies
                )
                : null,
            MethodCallExpression call when IsSum(call) || IsAverage(call) => Aggregated(
                call
            ),
            _ => Read(value),
        };
    }

    // What is not computed here, by the digits it has.
    private Computation? Read(Expression value)
    {
        Digits digits = Grade(value);

        return digits == Digits.Other ? null
            : digits == Digits.Exact ? Rounded(new Computation(Required(value), 1))
            : _origins.Of(value).Any(IsCell) ? Cell(value)
            : new Computation(Required(value), 1);
    }

    // A cell as the interpreter reads it: a double precision column may hold more
    // than 28 decimal places, which decimal.Parse rounds half to even. ROUND
    // rounds half away from zero, so the cell is moved first towards its even
    // neighbour, by less than any other cell is away from a midpoint: by a part
    // of its distance from the odd number of units of the 28th place it stands
    // next to.
    private static Computation Cell(Expression value)
    {
        return new Computation(
            Shape.Of(
                (decimal cell) =>
                    Math.Round(
                        cell
                            + (
                                (
                                    (((cell % (2m * Unit)) + (2m * Unit)) % (2m * Unit))
                                    - Unit
                                ) * Unit
                            ),
                        28,
                        MidpointRounding.AwayFromZero
                    ),
                Required(value)
            ),
            2
        );
    }

    // The branches of a conditional; one that is null is never taken, as the
    // operand is not null.
    private Computation? Chosen(Expression test, Expression first, Expression second)
    {
        return first is ConstantExpression { Value: null } ? Computed(second)
            : second is ConstantExpression { Value: null } ? Computed(first)
            : Computed(first) is Computation one && Computed(second) is Computation other
                ? new Computation(
                    Expression.Condition(test, one.Value, other.Value),
                    one.Copies + other.Copies
                )
            : null;
    }

    private Computation? Computed(BinaryExpression operation)
    {
        return Computed(operation.Left) is not Computation left
            || Computed(operation.Right) is not Computation right
                ? null
            : operation.NodeType == ExpressionType.Divide ? Quotient(left, right)
            : Rounded(
                new Computation(
                    Expression.MakeBinary(operation.NodeType, left.Value, right.Value),
                    left.Copies + right.Copies
                )
            );
    }

    // The exact sum of terms, each computed as the specification computes it,
    // rounded once; an average is that sum divided by the number of terms that
    // are not null.
    private Computation? Aggregated(MethodCallExpression aggregate)
    {
        if (
            Selector(aggregate) is not LambdaExpression selector
            || Computed(selector.Body) is not Computation term
        )
        {
            return null;
        }

        Expression given =
            selector.Body.Type == typeof(decimal?)
                ? selector.Body
                : Expression.Convert(selector.Body, typeof(decimal?));
        Expression missing = Expression.Constant(null, typeof(decimal?));
        Expression sum = Aggregate(
            aggregate,
            nameof(Queryable.Sum),
            selector,
            Expression.Condition(
                Expression.Equal(given, missing),
                missing,
                Expression.Convert(term.Value, typeof(decimal?))
            )
        );
        Computation exact = new(Required(sum), term.Copies);
        _aggregates.Add(sum);

        if (IsSum(aggregate))
        {
            return Rounded(exact);
        }

        Expression count = Expression.Convert(
            Aggregate(
                aggregate,
                nameof(Queryable.LongCount),
                selector,
                Expression.NotEqual(given, missing)
            ),
            typeof(long?)
        );
        _aggregates.Add(count);

        return Quotient(
            exact,
            new Computation(Expression.Convert(Required(count), typeof(decimal)), 1)
        );
    }

    // Another aggregate of the same rows.
    private static MethodCallExpression Aggregate(
        MethodCallExpression aggregate,
        string name,
        LambdaExpression selector,
        Expression body
    )
    {
        return Expression.Call(
            aggregate.Method.DeclaringType!,
            name,
            [selector.Parameters[0].Type],
            aggregate.Arguments[0],
            Expression.Lambda(body, selector.Parameters)
        );
    }

    // An exact value rounded once: 28 digits less those of its whole part are
    // decimal places, 28 for a value below 1.
    private static Computation Rounded(Computation exact)
    {
        return new Computation(
            Shape.Of(
                (decimal value) =>
                    Math.Round(
                        value,
                        Math.Abs(value) * 2m < 19999999999999999999999999999m
                            ? 29
                                - (Math.Truncate(Math.Abs(value)) * 10m).ToString().Length
                            : int.Parse(TooLarge, NumberStyles.Integer, Invariant),
                        MidpointRounding.AwayFromZero
                    ),
                exact.Value
            ),
            3 * exact.Copies
        );
    }

    // The quotient, which no division gives exactly: its whole part is an exact
    // multiple divided (as integerDivide is), whose digits say how many decimal
    // places are kept; the dividend times that power of ten, and half of the
    // divisor away from zero, holds the divisor as many whole times as the
    // rounded quotient has units of the last place. The last rounding changes
    // nothing: it tells the translator that the value is not one of its own
    // quotients, whose sums and products it rounds.
    private static Computation Quotient(Computation left, Computation right)
    {
        Expression<Func<decimal, decimal, decimal>> scale = (dividend, divisor) =>
            decimal.Parse(
                "1e"
                    + (
                        Math.Abs(dividend) * 2m
                        < Math.Abs(divisor) * 19999999999999999999999999999m
                            ? 29
                                - (
                                    Math.Truncate(
                                        Math.Abs(
                                            (dividend - (dividend % divisor)) / divisor
                                        )
                                    ) * 10m
                                )
                                    .ToString()
                                    .Length
                            : int.Parse(TooLarge, NumberStyles.Integer, Invariant)
                    ).ToString(),
                NumberStyles.Float,
                Invariant
            );
        Expression<Func<decimal, decimal, decimal, decimal>> units = (
            dividend,
            divisor,
            power
        ) => (dividend * power) + (Math.Sign(dividend) * Math.Abs(divisor) * 0.5m);
        Expression<Func<decimal, decimal, decimal, decimal>> quotient = (
            numerator,
            divisor,
            power
        ) =>
            Math.Round(
                (numerator - (numerator % divisor)) / divisor / power,
                28,
                MidpointRounding.AwayFromZero
            );

        Expression power = Shape.Of(scale, left.Value, right.Value);
        Expression numerator = Shape.Of(units, left.Value, right.Value, power);

        return new Computation(
            Shape.Of(quotient, numerator, right.Value, power),
            (11 * left.Copies) + (13 * right.Copies)
        );
    }

    private Digits Grade(Expression value)
    {
        if (!_grades.TryGetValue(value, out Digits grade))
        {
            grade = _origins.Of(value).Select(Origin).DefaultIfEmpty(Digits.Other).Max();
            _grades.Add(value, grade);
        }

        return grade;
    }

    private Digits Origin(Expression value)
    {
        return value switch
        {
            ConstantExpression or DefaultExpression => Digits.Same,
            UnaryExpression { NodeType: ExpressionType.Convert } conversion => Underlying(
                conversion.Operand.Type
            ) == typeof(long)
                ? Digits.Same
                : Digits.Other,
            BinaryExpression
            {
                NodeType: ExpressionType.Add
                    or ExpressionType.Subtract
                    or ExpressionType.Multiply
            } operation => Exactly(Grade(operation.Left), Grade(operation.Right)),
            MethodCallExpression call when IsSum(call) => Exactly(Terms(call)),
            MethodCallExpression call when IsElement(call) => Terms(call),
            MethodCallExpression call when IsRounding(call) => Grade(call.Arguments[0])
            == Digits.Same
                ? Digits.Same
                : Digits.Other,
            // The text of a cell, or of a decimal literal.
            MethodCallExpression call => call.Method.Name
                is nameof(decimal.Parse)
                    or nameof(PureQLConversions.AsDecimal)
                    or nameof(PureQLConversions.TryAsDecimal)
                ? Digits.Same
                : Digits.Other,
            _ => Digits.Other,
        };
    }

    private Digits Terms(MethodCallExpression call)
    {
        return Selector(call) is LambdaExpression selector
            ? Grade(selector.Body)
            : Digits.Other;
    }

    // What an aggregate reads of a row, unless it is given none in place.
    private static LambdaExpression? Selector(MethodCallExpression call)
    {
        return call.Arguments.Count == 2 ? Origins.Lambda(call.Arguments[1]) : null;
    }

    private static Digits Exactly(params Digits[] operands)
    {
        return operands.All(operand => operand == Digits.Same)
            ? Digits.Exact
            : Digits.Other;
    }

    // The parsed text of a stored cell.
    private static bool IsCell(Expression value)
    {
        return value is MethodCallExpression { Method.Name: nameof(decimal.Parse) };
    }

    // abs, and round to a number of decimal places that is a constant: a decimal
    // of 28 digits stays one.
    private static bool IsRounding(MethodCallExpression call)
    {
        return call.Method.DeclaringType == typeof(Math)
            && call.Type == typeof(decimal)
            && (
                call.Method.Name == nameof(Math.Abs)
                || (
                    call.Method.Name == nameof(Math.Round)
                    && call.Arguments.Skip(1)
                        .All(argument => argument is ConstantExpression)
                )
            );
    }

    private static bool IsSum(MethodCallExpression call)
    {
        return call.Method.Name == nameof(Queryable.Sum) && IsLinq(call);
    }

    private static bool IsAverage(MethodCallExpression call)
    {
        return call.Method.Name == nameof(Queryable.Average)
            && call.Type != typeof(double)
            && IsLinq(call);
    }

    // The aggregates that give the value of a row.
    private static bool IsElement(MethodCallExpression call)
    {
        return call.Method.Name is nameof(Queryable.Min) or nameof(Queryable.Max)
            && IsLinq(call);
    }

    private static bool IsLinq(MethodCallExpression call)
    {
        return call.Method.DeclaringType == typeof(Enumerable)
            || call.Method.DeclaringType == typeof(Queryable);
    }

    private static Expression Required(Expression value)
    {
        return value switch
        {
            ConstantExpression { Value: object constant } => Expression.Constant(
                constant
            ),
            _ when Nullable.GetUnderlyingType(value.Type) is not null =>
                Expression.Property(value, nameof(Nullable<>.Value)),
            _ => value,
        };
    }

    private static Type Underlying(Type type)
    {
        return Nullable.GetUnderlyingType(type) ?? type;
    }
}
