using System.Globalization;
using System.Linq.Expressions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The arithmetic PostgreSQL computes exactly as the specification: numeric
// % is the exact remainder of the quotient truncated toward zero (division by
// zero fails), a multiple of the divisor divides exactly, ROUND rounds a
// numeric half away from zero, and multiplication is exact.
internal static class Numbers
{
    // A unit of 10^28, the largest power of ten a decimal holds.
    private const int Places = 28;

    // modulo(left, right): left % right, with the sign of left; nothing is
    // left over -1 in either.
    public static Expression Modulo(MethodCallExpression call)
    {
        return Expression.Modulo(call.Arguments[0], call.Arguments[1]);
    }

    // integerDivide(left, right): (left - left % right) / right, the exact
    // quotient truncated toward zero, as an integer (outside 64 bits the cast
    // fails, as the specification fails).
    public static Expression IntegerDivide(MethodCallExpression call)
    {
        Expression left = call.Arguments[0];
        Expression right = call.Arguments[1];

        return Expression.Convert(
            Expression.Divide(
                Expression.Subtract(left, Expression.Modulo(left, right)),
                right
            ),
            typeof(long)
        );
    }

    // round(value, digits, mode): ROUND to that many places, after
    // multiplying by a power of ten for a negative number of them, then back;
    // digits the value has no more of leave it, and nothing is left of it at
    // a power of ten above it. Digits without a value (a null parameter, read
    // under the tree's null check) leave the call as it is.
    public static Expression? Round(MethodCallExpression call)
    {
        Expression value = call.Arguments[0];
        Expression digits = call.Arguments[1];

        return !Closed.TryValue(call.Arguments[2], out MidpointRounding mode)
            || mode is not (MidpointRounding.AwayFromZero or MidpointRounding.ToEven)
                ? null
            : Closed.TryValue(digits, out long places) ? Rounded(value, places, mode)
            : Closed.Is(digits) ? null
            : Rounded(value, Bounded(digits, value.Type), mode);
    }

    // Math.Round(value, (int)digits, mode), as the interpreter writes the round
    // of a decimal, with 64-bit digits a row computes, 0 to 28. The translator
    // refuses them for half to even, and writes ROUND(value, digits) for half
    // away from zero, whose zeros up to the last place may be more digits than
    // a decimal is read with. Places that are an int of their own are those of
    // a rounding Decimals has written, which is that ROUND: scaled, it would
    // repeat them and the value they are of many times over.
    public static Expression? RoundToPlaces(MethodCallExpression call)
    {
        Expression places = Expression.Convert(call.Arguments[1], typeof(long));

        return
            call.Arguments[1]
                is not UnaryExpression { NodeType: ExpressionType.Convert } digits
            || digits.Operand.Type != typeof(long)
            || Closed.Is(places)
            || !Closed.TryValue(call.Arguments[2], out MidpointRounding mode)
            || mode is not (MidpointRounding.AwayFromZero or MidpointRounding.ToEven)
            ? null
            : Scaled(call.Arguments[0], Product(places, 1), Product(places, -1), mode);
    }

    // truncate(value, digits): value less its remainder by the power of ten
    // of the last place kept, toward zero.
    public static Expression? Truncate(MethodCallExpression call)
    {
        Expression value = call.Arguments[0];
        Expression digits = call.Arguments[1];

        return Closed.TryValue(digits, out long places) ? Truncated(value, places)
            : Closed.Is(digits) ? null
            : Truncated(value, Bounded(digits, value.Type));
    }

    // (decimal)Math.Pow(10, exponent), as the interpreter writes the power of
    // ten of the digits it rounds a decimal to: PostgreSQL's POWER and .NET's
    // are of doubles, which hold no power of ten above 10^22. An exponent
    // without a value (a null parameter), or outside 0 to 28, which the tree
    // reads in no row, leaves the conversion as it is.
    public static Expression? PowerOfTen(UnaryExpression conversion)
    {
        return Exponent(conversion) is not Expression exponent ? null
            : !Closed.Is(exponent) ? Product(exponent, 1)
            : Closed.TryValue(exponent, out long value) && value is >= 0 and <= Places
                ? Power(value)
            : null;
    }

    // The 64-bit exponent of (decimal)Math.Pow(10, (double)exponent).
    private static Expression? Exponent(UnaryExpression conversion)
    {
        return
            conversion.NodeType == ExpressionType.Convert
            && conversion.Type == typeof(decimal)
            && conversion.Operand is MethodCallExpression call
            && call.Method.Name == nameof(Math.Pow)
            && call.Arguments[0] is ConstantExpression { Value: 10d }
            && call.Arguments[1]
                is UnaryExpression { NodeType: ExpressionType.Convert } of
            && of.Operand.Type == typeof(long)
            ? of.Operand
            : null;
    }

    private static Expression Rounded(
        Expression value,
        long digits,
        MidpointRounding mode
    )
    {
        Expression number = Typed(value, typeof(decimal));

        return digits >= Most(value.Type) ? value
            : digits < -Places ? Nothing(value)
            : digits > 0
                ? WithoutZeros(Rounded(number, (int)digits, mode), Fixed((int)digits))
            : digits == 0 ? Rounded(number, 0, mode)
            : Typed(
                Expression.Multiply(
                    Rounded(Expression.Multiply(number, Power(digits)), 0, mode),
                    Power(-digits)
                ),
                value.Type
            );
    }

    // Digits a row computes, within their bounds.
    private static Expression Rounded(
        Expression value,
        Expression digits,
        MidpointRounding mode
    )
    {
        return Scaled(value, Power(digits, 1), Power(digits, -1), mode);
    }

    // The value scaled by a power of ten, rounded to a whole number and
    // scaled back.
    private static Expression Scaled(
        Expression value,
        Expression power,
        Expression inverse,
        MidpointRounding mode
    )
    {
        Expression scaled = Expression.Multiply(Typed(value, typeof(decimal)), power);

        return Trimmed(
            Expression.Multiply(Rounded(scaled, 0, mode), inverse),
            value.Type
        );
    }

    private static Expression Truncated(Expression value, long digits)
    {
        bool integer = value.Type == typeof(long);

        if (digits >= Most(value.Type))
        {
            return value;
        }

        if (digits < -(integer ? 18 : Places))
        {
            return Nothing(value);
        }

        Expression truncated = Expression.Subtract(
            value,
            Expression.Modulo(
                value,
                integer
                    ? Expression.Constant((long)Math.Pow(10, -digits))
                    : Power(-digits)
            )
        );

        return digits > 0 ? WithoutZeros(truncated, Fixed((int)digits)) : truncated;
    }

    private static Expression Truncated(Expression value, Expression digits)
    {
        Expression number = Typed(value, typeof(decimal));

        return Trimmed(
            Expression.Subtract(number, Expression.Modulo(number, Power(digits, -1))),
            value.Type
        );
    }

    // The decimal places of a rounding that is a part of what this package writes,
    // in an expression that is no constant, as those of the interpreter's round
    // are: its zeros stay, also when the tree is rewritten twice (Decimals).
    public static Expression Fixed(int places)
    {
        return Expression.Convert(Expression.Constant(places), typeof(int));
    }

    // A decimal rounded to some decimal places without the zeros they end in,
    // which are more digits than a decimal is read with where the value has many
    // before its point. They end at the point of its text, which every value
    // has once it is rounded to those places half away from zero, also a
    // quotient, which the translator writes without its zeros.
    public static Expression WithoutZeros(Expression number, Expression places)
    {
        return Shape.Of(
            (decimal value) =>
                decimal.Parse(
                    value.ToString().TrimEnd('0'),
                    NumberStyles.Number,
                    CultureInfo.InvariantCulture
                ),
            number is MethodCallExpression { Arguments.Count: 3 } rounded
            && rounded.Method.Name == nameof(Math.Round)
            && rounded.Arguments[2]
                is ConstantExpression { Value: MidpointRounding.AwayFromZero }
                ? number
                : ToPlaces(number, places, MidpointRounding.AwayFromZero)
        );
    }

    // An integer, or a decimal without the zeros its scale by a power of ten
    // ends in, which may be more places than a decimal is read with: the
    // translator writes a quotient with the places a decimal needs.
    private static Expression Trimmed(Expression number, Type type)
    {
        return type == typeof(long)
            ? Expression.Convert(number, type)
            : Expression.Divide(number, Expression.Constant(1m));
    }

    // The places a value has no more of: an integer has none after the point.
    private static int Most(Type type)
    {
        return type == typeof(long) ? 0 : Places;
    }

    // Digits a row computes, up to the places the value has no more of and
    // down to 10^29, which rounds and truncates every value to 0: further
    // ones change nothing.
    private static Expression Bounded(Expression digits, Type type)
    {
        return Expression.Call(
            typeof(Math).GetMethod(
                nameof(Math.Clamp),
                [typeof(long), typeof(long), typeof(long)]
            )!,
            digits,
            Expression.Constant(-Places - 1L),
            Expression.Constant((long)Most(type))
        );
    }

    // Zero of a value that is still computed, so that it fails where it does.
    private static Expression Nothing(Expression value)
    {
        return Expression.Multiply(
            value,
            value.Type == typeof(long) ? Expression.Constant(0L) : Expression.Constant(0m)
        );
    }

    private static Expression Typed(Expression number, Type type)
    {
        return number.Type == type ? number : Expression.Convert(number, type);
    }

    private static Expression Rounded(
        Expression number,
        int digits,
        MidpointRounding mode
    )
    {
        return ToPlaces(number, Expression.Constant(digits), mode);
    }

    private static Expression ToPlaces(
        Expression number,
        Expression places,
        MidpointRounding mode
    )
    {
        return Expression.Call(
            typeof(Math).GetMethod(
                nameof(Math.Round),
                [typeof(decimal), typeof(int), typeof(MidpointRounding)]
            )!,
            number,
            places,
            Expression.Constant(mode)
        );
    }

    // 10^digits, or 10^-digits for the sign -1, of digits a row computes,
    // -29 to 28.
    private static Expression Power(Expression digits, int sign)
    {
        return Expression.Condition(
            Expression.LessThan(digits, Expression.Constant(0L)),
            Product(Expression.Negate(digits), -sign),
            Product(digits, sign)
        );
    }

    // 10^exponent, or 10^-exponent for the sign -1, of an exponent from 0 to
    // 31: the product of the powers of ten of its bits, exact in numeric.
    private static Expression Product(Expression exponent, int sign)
    {
        int[] bits = [1, 2, 4, 8, 16];

        return bits.Select(bit =>
                (Expression)
                    Expression.Condition(
                        Expression.Equal(
                            Expression.And(exponent, Expression.Constant((long)bit)),
                            Expression.Constant(0L)
                        ),
                        Expression.Constant(1m),
                        Power(sign * bit)
                    )
            )
            .Aggregate(Expression.Multiply);
    }

    // 10^exponent as a decimal, exactly: 10^28 down to 10^-28.
    private static ConstantExpression Power(long exponent)
    {
        decimal power = 1m;

        for (long step = 0; step < Math.Abs(exponent); step++)
        {
            power = exponent > 0 ? power * 10m : power / 10m;
        }

        return Expression.Constant(power);
    }
}
