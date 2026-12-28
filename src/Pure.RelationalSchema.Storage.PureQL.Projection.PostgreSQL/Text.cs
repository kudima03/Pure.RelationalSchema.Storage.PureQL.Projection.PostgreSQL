using System.Linq.Expressions;
using System.Reflection;
using System.Text;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The string functions PostgreSQL computes as the specification: lengths and
// positions in code points, matching by code points (UTF-8 bytes match only
// at the start of a code point).
internal static class Text
{
    // The longest padding written in a statement.
    private const long LongestPadding = 1000;

    // length: LENGTH(operand).
    public static Expression Length(MethodCallExpression call)
    {
        return Expression.Convert(
            Expression.Property(call.Arguments[0], nameof(string.Length)),
            typeof(long)
        );
    }

    // position(operand, pattern): STRPOS(operand, pattern), which the
    // translator writes for IndexOf(pattern) + 1.
    public static Expression Position(MethodCallExpression call)
    {
        return Expression.Convert(
            Expression.Add(
                Expression.Call(
                    call.Arguments[0],
                    typeof(string).GetMethod(nameof(string.IndexOf), [typeof(string)])!,
                    call.Arguments[1]
                ),
                Expression.Constant(1)
            ),
            typeof(long)
        );
    }

    // position(operand, pattern, start): STRPOS in the operand from start on,
    // counted from the start of the operand again, or 0. A start past the end
    // is 0 before the operand is searched, since STRPOS finds an empty pattern
    // in an empty rest; a pattern known not to be empty is not found there. A
    // start below 1 fails, as At says.
    public static Expression PositionFrom(MethodCallExpression call)
    {
        Expression operand = call.Arguments[0];
        Expression pattern = call.Arguments[1];
        Expression start = call.Arguments[2];

        return start is ConstantExpression { Value: 1L } ? Position(call)
            : Closed.IsFolded(start) && pattern is ConstantExpression { Value: not "" }
                ? Located(operand, pattern, At(start))
            : Expression.Condition(
                Expression.GreaterThan(
                    Bounded(start, 1),
                    Expression.Convert(
                        Expression.Add(Count(operand), Expression.Constant(1)),
                        typeof(long)
                    )
                ),
                Expression.Constant(0L),
                Located(
                    operand,
                    pattern,
                    Expression.Subtract(
                        Expression.Convert(start, typeof(int)),
                        Expression.Constant(1)
                    )
                )
            );
    }

    // substring(operand, start[, length]): SUBSTRING(operand, start[, length]),
    // which reads no further than the string and is the empty string for a
    // start past its end. Where PostgreSQL would take a start below 1, counting
    // it into the length, the statement fails, as At says, and so it does for a
    // negative length.
    public static Expression Substring(MethodCallExpression call)
    {
        Expression start = At(call.Arguments[1]);

        return call.Arguments.Count == 2
            ? Part(call.Arguments[0], start)
            : Part(
                call.Arguments[0],
                start,
                Expression.Convert(Bounded(call.Arguments[2], 0), typeof(int))
            );
    }

    // trim, trimStart and trimEnd(operand, removables): BTRIM, LTRIM and RTRIM
    // of the removables as a set of characters. A set removes one code point at
    // each step, whichever comes, so it stands for removables of one code point
    // each, given as literals or parameters: of longer ones the longest that
    // matches goes first, and a computed one may be longer. An empty removable
    // removes nothing. A surrogate without its pair is no code point PostgreSQL
    // can hold, and next to another it would make one.
    public static Expression? Trimmed(MethodCallExpression call)
    {
        if (Items(call.Arguments[1]) is not IReadOnlyList<Expression> removables)
        {
            return null;
        }

        StringBuilder characters = new();

        foreach (Expression removable in removables)
        {
            if (!IsGiven(removable) || !Closed.TryValue(removable, out string? text))
            {
                return null;
            }

            if (
                text.Length > 0
                && !(
                    Rune.TryGetRuneAt(text, 0, out Rune rune)
                    && rune.Utf16SequenceLength == text.Length
                )
            )
            {
                return null;
            }

            _ = characters.Append(text);
        }

        return characters.Length == 0
            ? call.Arguments[0]
            : Expression.Call(
                call.Arguments[0],
                typeof(string).GetMethod(call.Method.Name, [typeof(char[])])!,
                Expression.NewArrayInit(
                    typeof(char),
                    characters.ToString().Select(unit => Expression.Constant(unit))
                )
            );
    }

    // concatWith(separator, values): each value that is not null after a
    // separator, joined, and the first separator cut off, as CONCAT_WS does.
    // Of no value the empty string is left, and stays empty when it is cut.
    public static Expression? ConcatWith(MethodCallExpression call)
    {
        if (Items(call.Arguments[1]) is not IReadOnlyList<Expression> values)
        {
            return null;
        }

        Expression separator = call.Arguments[0];
        Expression empty = Expression.Constant(string.Empty);
        bool separated = separator is not ConstantExpression { Value: "" };
        Expression joined = values
            .Where(value => value is not ConstantExpression { Value: null })
            .Select(value =>
                !separated ? Expression.Coalesce(value, empty)
                : IsPresent(value) ? Joined(separator, value)
                : Expression.Condition(
                    Expression.Equal(value, Expression.Constant(null, typeof(string))),
                    empty,
                    Joined(separator, value)
                )
            )
            .DefaultIfEmpty(empty)
            .Aggregate(Joined);

        return separated ? Part(joined, Count(separator)) : joined;
    }

    // padStart(operand, length, fill): the padding before the operand.
    public static Expression? PadStart(MethodCallExpression call)
    {
        return Padding(call) is Expression padding
            ? Joined(padding, call.Arguments[0])
            : null;
    }

    // padEnd(operand, length, fill): the padding after the operand.
    public static Expression? PadEnd(MethodCallExpression call)
    {
        return Padding(call) is Expression padding
            ? Joined(call.Arguments[0], padding)
            : null;
    }

    // replace(operand, pattern, replacement): REPLACE, every occurrence from
    // the start, none overlapping, none for an empty pattern.
    public static Expression Replace(MethodCallExpression call)
    {
        return Expression.Call(
            call.Arguments[0],
            typeof(string).GetMethod(
                nameof(string.Replace),
                [typeof(string), typeof(string)]
            )!,
            call.Arguments[1],
            call.Arguments[2]
        );
    }

    // asString of an integer or a uuid: CAST(operand AS text), "-12" and
    // "00000001-0000-0000-0000-000000000000" as their literals are written.
    public static Expression Written(MethodCallExpression call)
    {
        return Expression.Call(
            call.Arguments[0],
            call.Arguments[0].Type.GetMethod(nameof(ToString), Type.EmptyTypes)!
        );
    }

    // What a padding to length code points adds to an operand: as many of the
    // first code points of the repeated fill as the operand is short of the
    // length, SUBSTRING('00000', 1, GREATEST(5 - LENGTH(operand), 0)). The
    // repeated fill is written in the statement, so its length is a literal or
    // a parameter, up to a bound, and the fill reads no row. The interpreter's
    // own padding of nothing repeats it, in code points.
    private static Expression? Padding(MethodCallExpression call)
    {
        return
            IsGiven(call.Arguments[1])
            && Closed.TryValue(call.Arguments[1], out long length)
            && length <= LongestPadding
            && Closed.IsFolded(call.Arguments[2])
            ? Part(
                Expression.Call(
                    Interpreters(
                        nameof(PureQLText.PadEnd),
                        typeof(string),
                        typeof(long),
                        typeof(string)
                    ),
                    Expression.Constant(string.Empty),
                    call.Arguments[1],
                    call.Arguments[2]
                ),
                Expression.Constant(0),
                Expression.Call(
                    typeof(Math).GetMethod(nameof(Math.Max), [typeof(int), typeof(int)])!,
                    Expression.Subtract(
                        Expression.Constant((int)Math.Max(length, 0)),
                        Count(call.Arguments[0])
                    ),
                    Expression.Constant(0)
                )
            )
            : null;
    }

    // SUBSTRING(text, start + 1[, length]).
    private static Expression Part(
        Expression text,
        Expression start,
        params Expression[] length
    )
    {
        return Expression.Call(
            text,
            typeof(string).GetMethod(
                nameof(string.Substring),
                [.. length.Prepend(start).Select(argument => argument.Type)]
            )!,
            [start, .. length]
        );
    }

    // The position of the pattern in the operand from the index start on, from
    // 1, or 0.
    private static Expression Located(
        Expression operand,
        Expression pattern,
        Expression start
    )
    {
        return Expression.Convert(
            Expression.Add(
                Expression.Call(
                    operand,
                    typeof(string).GetMethod(
                        nameof(string.IndexOf),
                        [typeof(string), typeof(int)]
                    )!,
                    pattern,
                    start
                ),
                Expression.Constant(1)
            ),
            typeof(long)
        );
    }

    // The index of a position counted from 1, which fails below it.
    private static Expression At(Expression position)
    {
        return Expression.Subtract(
            Expression.Convert(Bounded(position, 1), typeof(int)),
            Expression.Constant(1)
        );
    }

    // A position or a length that is an error below least: Math.Clamp of the
    // largest integer SUBSTRING takes, between least and the value. It is the
    // value, or that integer, past the end of any text, for a larger one; and
    // where the value is below least, no number is between them, and Math.Clamp
    // fails in .NET and in the statement, there only for the rows that reach it.
    private static Expression Bounded(Expression value, long least)
    {
        return Expression.Call(
            typeof(Math).GetMethod(
                nameof(Math.Clamp),
                [typeof(long), typeof(long), typeof(long)]
            )!,
            Expression.Constant((long)int.MaxValue),
            Expression.Constant(least),
            value
        );
    }

    // The code points of a text: LENGTH, or the interpreter's own count of a
    // text the translator may compute, as string.Length counts UTF-16 units.
    private static Expression Count(Expression text)
    {
        return Closed.IsFolded(text)
            ? Expression.Convert(
                Expression.Call(
                    Interpreters(nameof(PureQLText.Length), typeof(string)),
                    text
                ),
                typeof(int)
            )
            : Expression.Property(text, nameof(string.Length));
    }

    private static Expression Joined(Expression left, Expression right)
    {
        return Expression.Call(
            typeof(string).GetMethod(
                nameof(string.Concat),
                [typeof(string), typeof(string)]
            )!,
            left,
            right
        );
    }

    private static MethodInfo Interpreters(string name, params Type[] parameters)
    {
        return typeof(PureQLText).GetMethod(name, parameters)!;
    }

    // The items of a list of strings: written in place, as the interpreter
    // writes one, or the values of a captured one.
    private static IReadOnlyList<Expression>? Items(Expression list)
    {
        return list is NewArrayExpression array ? array.Expressions
            : IsGiven(list) && Closed.TryValue(list, out string?[]? values)
                ? [.. values.Select(value => Expression.Constant(value, typeof(string)))]
            : null;
    }

    // Whether a text is never null: a literal, or what a method of a string or
    // ToString returns, as an operator that may be null is a condition around
    // them.
    private static bool IsPresent(Expression value)
    {
        return value is ConstantExpression
            || (
                value is MethodCallExpression call
                && (
                    call.Method.DeclaringType == typeof(string)
                    || call.Method.Name == nameof(ToString)
                )
            );
    }

    // Whether a value is a literal, or a parameter or another capture: it is
    // read before the statement runs, without computing what may fail.
    private static bool IsGiven(Expression? value)
    {
        return value is null or ConstantExpression
            || (value is MemberExpression member && IsGiven(member.Expression));
    }
}
