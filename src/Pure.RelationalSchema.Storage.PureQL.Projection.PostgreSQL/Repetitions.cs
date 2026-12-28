using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The string functions that count in a text or repeat one: splitPart, repeat,
// padStart and padEnd, of operands, numbers and fills that a row may compute.
// PostgreSQL takes the number as an int, so a larger one is capped to it: no
// text has as many code points or parts. A text longer than PostgreSQL holds
// fails the statement (the specification leaves the longest string open).
internal static class Repetitions
{
    // The most code points every text PostgreSQL holds may have: 1 GB less its
    // header, four bytes each. LPAD and RPAD refuse a greater length.
    private const long Longest = 268435454;

    // splitPart(operand, delimiter, index): SPLIT_PART, which finds the
    // delimiter from the start, none overlapping, counts from the end with a
    // negative index (after it has found them all), is empty for a part there
    // is none of, takes an empty delimiter for none, and fails for the index 0.
    public static Expression SplitPart(MethodCallExpression call)
    {
        return Expression.Call(
            typeof(PostgreSqlText).GetMethod(nameof(PostgreSqlText.SplitPart))!,
            call.Arguments[0],
            call.Arguments[1],
            Capped(call.Arguments[2], -int.MaxValue)
        );
    }

    // repeat(operand, count): REPEAT, which would take a negative count for 0:
    // the translator writes it so that it fails the statement.
    public static Expression? Repeat(MethodCallExpression call)
    {
        return IsTooLong(call.Arguments[1])
            ? null
            : Expression.Call(
                typeof(string).GetMethod(
                    nameof(string.Concat),
                    [typeof(IEnumerable<string>)]
                )!,
                Expression.Call(
                    typeof(Enumerable),
                    nameof(Enumerable.Repeat),
                    [typeof(string)],
                    call.Arguments[0],
                    Capped(call.Arguments[1], -1)
                )
            );
    }

    // padStart(operand, length, fill): LPAD, which adds nothing for an empty
    // fill and would cut an operand longer than the length: the length is the
    // operand's own there.
    public static Expression? PadStart(MethodCallExpression call)
    {
        return Padded(nameof(PostgreSqlText.Lpad), call);
    }

    // padEnd(operand, length, fill): RPAD.
    public static Expression? PadEnd(MethodCallExpression call)
    {
        return Padded(nameof(PostgreSqlText.Rpad), call);
    }

    private static Expression? Padded(string function, MethodCallExpression call)
    {
        return IsTooLong(call.Arguments[1])
            ? null
            : Expression.Call(
                typeof(PostgreSqlText).GetMethod(function)!,
                call.Arguments[0],
                Expression.Call(
                    typeof(Math).GetMethod(nameof(Math.Max), [typeof(int), typeof(int)])!,
                    Capped(call.Arguments[1], 0),
                    Text.Count(call.Arguments[0])
                ),
                call.Arguments[2]
            );
    }

    // Whether a literal or a parameter asks for a text PostgreSQL may not hold
    // and .NET may: the interpreter decides.
    private static bool IsTooLong(Expression number)
    {
        return Text.IsGiven(number)
            && Closed.TryValue(number, out long value)
            && value > Longest;
    }

    // The number as an int, from least on: every number below least means what
    // least does.
    private static UnaryExpression Capped(Expression number, long least)
    {
        return Expression.Convert(
            Expression.Call(
                typeof(Math).GetMethod(
                    nameof(Math.Clamp),
                    [typeof(long), typeof(long), typeof(long)]
                )!,
                number,
                Expression.Constant(least),
                Expression.Constant((long)int.MaxValue)
            ),
            typeof(int)
        );
    }
}
