using System.Linq.Expressions;
using System.Reflection;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// dividend / divisor, two exact numerics, the divisor positive, as the
// specification divides them: rounded once, half away from zero, to the
// most decimal places that fit 28 digits, 28 below 1 and one less for each
// digit of the whole part.
//
// A division of the tree is rounded by the translator to the places of a
// System.Decimal (28 up to 7.9, 27 up to 79, ...), and the interpreter
// rounds the 29 digits it reads to 28: twice, so 1.23...449 with the 4 in
// the 29th digit and enough nines after it would go to ...45 and then up.
// So the quotient is first truncated, exactly, and rounded once:
//
// - PostgreSQL's % is exact, dividend - dividend % divisor is a multiple of
//   the divisor, and a multiple divides exactly, whatever the translator
//   rounds, as long as the quotient is a whole number a decimal holds (below
//   7.9 x 10^28) and the dividend has at most the 30 decimal places the
//   translator computes a division to: scale is how many times both sides
//   are multiplied by 10^28 to leave them no more;
// - whole is the quotient's whole part, below 10^28, and halves how many
//   times 5 x 10^-29 goes into the rest, below 2 x 10^28;
// - whole + halves x 5 x 10^-29 is thus the quotient truncated to a multiple
//   of half a unit of the 28th place. Where a number of at most 28 places
//   is rounded half away from zero, every bound is such a multiple, so the
//   truncated quotient is rounded as the quotient is;
// - ROUND takes a computed number of places: 29 less the digits of ten times
//   the whole part, 1 of them where it is 0.
//
// The dividend's sign goes through: % takes it, and every step truncates or
// rounds alike on both sides of zero.
internal static class Ratio
{
    private const decimal Unit = 10_000_000_000_000_000_000_000_000_000m;

    private static readonly MethodInfo Truncate = Method(
        nameof(Math.Truncate),
        typeof(decimal)
    );

    private static readonly MethodInfo Abs = Method(nameof(Math.Abs), typeof(decimal));

    private static readonly MethodInfo Round = Method(
        nameof(Math.Round),
        typeof(decimal),
        typeof(int),
        typeof(MidpointRounding)
    );

    // The quotient of sides whose quotient may be 10^28 or more, which the
    // specification fails: from 10^28 - 1/2, which rounds to it, the quotient
    // is cast to an integer of 64 bits, which PostgreSQL refuses ("bigint out
    // of range"), and is no value a filter would compare.
    public static Expression Bounded(Expression dividend, Expression divisor, int scale)
    {
        return Expression.Condition(
            Expression.GreaterThanOrEqual(
                Expression.Multiply(
                    Expression.Call(Abs, dividend),
                    Expression.Constant(2m)
                ),
                Expression.Multiply(divisor, Expression.Constant((2 * Unit) - 1))
            ),
            Expression.Convert(
                Expression.Convert(Expression.Divide(dividend, divisor), typeof(long)),
                typeof(decimal)
            ),
            Of(dividend, divisor, scale)
        );
    }

    // The quotient of sides whose quotient is below 10^28 - 1/2.
    public static Expression Of(Expression dividend, Expression divisor, int scale)
    {
        for (int step = 0; step < scale; step++)
        {
            dividend = Expression.Multiply(dividend, Expression.Constant(Unit));
            divisor = Expression.Multiply(divisor, Expression.Constant(Unit));
        }

        Expression rest = Expression.Multiply(
            Expression.Modulo(dividend, divisor),
            Expression.Constant(2 * Unit)
        );
        Expression whole = Whole(dividend, divisor);
        Expression quotient = Expression.Add(
            whole,
            Expression.Multiply(
                Expression.Multiply(Whole(rest, divisor), Expression.Constant(0.5m)),
                Expression.Constant(0.0000000000000000000000000001m)
            )
        );

        return Expression.Call(
            Round,
            quotient,
            Expression.Subtract(
                Expression.Constant(29),
                Expression.Property(
                    Expression.Call(
                        Expression.Multiply(
                            Expression.Call(Abs, whole),
                            Expression.Constant(10m)
                        ),
                        typeof(decimal).GetMethod(nameof(ToString), Type.EmptyTypes)!
                    ),
                    nameof(string.Length)
                )
            ),
            Expression.Constant(MidpointRounding.AwayFromZero)
        );
    }

    // The whole part of a quotient below 7.9 x 10^28. TRUNC keeps no places
    // of the whole number, which numeric division may write.
    private static Expression Whole(Expression dividend, Expression divisor)
    {
        return Expression.Call(
            Truncate,
            Expression.Divide(
                Expression.Subtract(dividend, Expression.Modulo(dividend, divisor)),
                divisor
            )
        );
    }

    private static MethodInfo Method(string name, params Type[] parameters)
    {
        return typeof(Math).GetMethod(name, parameters)!;
    }
}
