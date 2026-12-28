using System.Linq.Expressions;
using System.Reflection;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The interpreter's functions that a BCL shape computes in PostgreSQL exactly
// as the specification defines them, rewritten into that shape; the
// translator renders it. A shape is chosen for the SQL it becomes, not for
// what .NET would compute with it: in memory the projection runs its own
// tree, and a function of operands that read no row, which the translator
// computes in .NET before it writes the statement, is not rewritten, so the
// translator computes it with the interpreter's function. The interpreter's
// functions take non-null operands and the tree lifts them, so the shapes do
// not either.
//
// Rewritten (Text, UnicodeText, Repetitions, RegularExpressions, Conversions,
// Numbers, Temporal):
// - length: LENGTH, the number of code points; position without start:
//   STRPOS, from 1, 0 when absent and 1 for an empty pattern; replace:
//   REPLACE, which leaves the operand as it is for an empty pattern.
// - substring: SUBSTRING, in code points, and position with a start: STRPOS
//   in the rest of the operand. PostgreSQL counts a position below 1 into the
//   length; here it fails the statement, as a negative length does.
// - trim, trimStart and trimEnd of removables that are literals or parameters:
//   BTRIM, LTRIM and RTRIM of a set of characters where they are of one code
//   point each, REGEXP_REPLACE of a run of them otherwise (Removables).
// - concatWith: the values that are not null, each after a separator, less
//   the first separator.
// - splitPart, repeat, padStart and padEnd: SPLIT_PART, REPEAT, LPAD and RPAD
//   to the length of the operand at least, as they would cut it.
// - upper, lower and foldCase: UPPER, LOWER and CASEFOLD in the collation of
//   Unicode's full mappings (PostgreSQL 18); removeDiacritics: NORMALIZE, the
//   nonspacing marks taken out, and NORMALIZE again (UnicodeText).
// - matchesRegex, extractRegex and replaceRegex: PostgreSQL's operators of a
//   pattern written in its own dialect, for the patterns that find the same
//   there (RegularExpressions, RegexMatches).
// - asString of an integer and of a uuid: their text in PostgreSQL, which is
//   the literal's spelling.
// - asString of a boolean, a date, a time and a datetime: written from their
//   parts, as a cast follows the session's settings. That of a decimal is
//   rewritten before (Decimals), with the arithmetic of its operand.
// - as... and tryAs... of a string: a cast where the text is the literal of the
//   type in its one spelling (Spelling), as a cast accepts others too.
// - modulo and integerDivide: PostgreSQL's numeric % is the exact remainder
//   of the quotient truncated toward zero, and an exact multiple of the
//   divisor divides exactly; bigint % -1 is 0.
// - powers, roots, logarithms and trigonometry: the functions of
//   PostgreSqlNumeric, which round their value once to 28 digits as the
//   specification does (PostgreSQL's own compute fewer).
// - round and truncate with digits: ROUND to that many places (half away
//   from zero, or half to even, which the translator decides itself), scaled
//   by an exact multiplication by a power of ten for a negative number of
//   places, and truncation as the operand less its exact remainder by that
//   power. The power of ten of digits a row computes is a product of the
//   powers of its bits, as POWER of a double is not exact above 10^22.
// - quarter, dayOfWeek, week, weekYear and microsecond, startOfYear ...
//   startOfSecond and the months between without a zone, and a time from
//   parts, built from the parts PostgreSQL extracts. The date from parts and
//   the other date and time arithmetic without a zone are .NET's own members
//   in the interpreter's tree.
//
// The functions of a time zone are Zones' and LocalMonths'.
//
// Left as they are, so they run in memory:
// - a pattern of a regular expression whose match PostgreSQL chooses
//   otherwise, or cannot read; trim with a computed removable, as which of
//   them start with another is not known; reverse: REVERSE has no shape the
//   translator renders.
internal static class Functions
{
    private static readonly Dictionary<
        string,
        Func<MethodCallExpression, Expression?>
    > All = new()
    {
        [Key(typeof(PureQLText), nameof(PureQLText.Length), typeof(string))] =
            Text.Length,
        [
            Key(
                typeof(PureQLText),
                nameof(PureQLText.Position),
                typeof(string),
                typeof(string)
            )
        ] = Text.Position,
        [
            Key(
                typeof(PureQLText),
                nameof(PureQLText.Position),
                typeof(string),
                typeof(string),
                typeof(long)
            )
        ] = Text.PositionFrom,
        [
            Key(
                typeof(PureQLText),
                nameof(PureQLText.Substring),
                typeof(string),
                typeof(long)
            )
        ] = Text.Substring,
        [
            Key(
                typeof(PureQLText),
                nameof(PureQLText.Substring),
                typeof(string),
                typeof(long),
                typeof(long)
            )
        ] = Text.Substring,
        [
            Key(
                typeof(PureQLText),
                nameof(PureQLText.Trim),
                typeof(string),
                typeof(string[])
            )
        ] = Text.Trimmed,
        [
            Key(
                typeof(PureQLText),
                nameof(PureQLText.TrimStart),
                typeof(string),
                typeof(string[])
            )
        ] = Text.Trimmed,
        [
            Key(
                typeof(PureQLText),
                nameof(PureQLText.TrimEnd),
                typeof(string),
                typeof(string[])
            )
        ] = Text.Trimmed,
        [
            Key(
                typeof(PureQLText),
                nameof(PureQLText.ConcatWith),
                typeof(string),
                typeof(string[])
            )
        ] = Text.ConcatWith,
        [
            Key(
                typeof(PureQLText),
                nameof(PureQLText.PadStart),
                typeof(string),
                typeof(long),
                typeof(string)
            )
        ] = Repetitions.PadStart,
        [
            Key(
                typeof(PureQLText),
                nameof(PureQLText.PadEnd),
                typeof(string),
                typeof(long),
                typeof(string)
            )
        ] = Repetitions.PadEnd,
        [
            Key(
                typeof(PureQLText),
                nameof(PureQLText.Replace),
                typeof(string),
                typeof(string),
                typeof(string)
            )
        ] = Text.Replace,
        [Key(typeof(PureQLText), nameof(PureQLText.Upper), typeof(string))] =
            UnicodeText.Upper,
        [Key(typeof(PureQLText), nameof(PureQLText.Lower), typeof(string))] =
            UnicodeText.Lower,
        [Key(typeof(PureQLText), nameof(PureQLText.FoldCase), typeof(string))] =
            UnicodeText.FoldCase,
        [Key(typeof(PureQLText), nameof(PureQLText.RemoveDiacritics), typeof(string))] =
            UnicodeText.RemoveDiacritics,
        [
            Key(
                typeof(PureQLText),
                nameof(PureQLText.SplitPart),
                typeof(string),
                typeof(string),
                typeof(long)
            )
        ] = Repetitions.SplitPart,
        [
            Key(
                typeof(PureQLText),
                nameof(PureQLText.Repeat),
                typeof(string),
                typeof(long)
            )
        ] = Repetitions.Repeat,
        [
            Key(
                typeof(PureQLText),
                nameof(PureQLText.MatchesRegex),
                typeof(string),
                typeof(string)
            )
        ] = RegularExpressions.Matches,
        [
            Key(
                typeof(PureQLText),
                nameof(PureQLText.ExtractRegex),
                typeof(string),
                typeof(string)
            )
        ] = RegularExpressions.Extract,
        [
            Key(
                typeof(PureQLText),
                nameof(PureQLText.ExtractRegex),
                typeof(string),
                typeof(string),
                typeof(long)
            )
        ] = RegularExpressions.Extract,
        [
            Key(
                typeof(PureQLText),
                nameof(PureQLText.ReplaceRegex),
                typeof(string),
                typeof(string),
                typeof(string)
            )
        ] = RegularExpressions.Replace,
        [
            Key(
                typeof(PureQLConversions),
                nameof(PureQLConversions.AsString),
                typeof(long)
            )
        ] = Text.Written,
        [
            Key(
                typeof(PureQLConversions),
                nameof(PureQLConversions.AsString),
                typeof(Guid)
            )
        ] = Text.Written,
        [
            Key(
                typeof(PureQLConversions),
                nameof(PureQLConversions.AsString),
                typeof(bool)
            )
        ] = Conversions.Boolean,
        [
            Key(
                typeof(PureQLConversions),
                nameof(PureQLConversions.AsString),
                typeof(DateOnly)
            )
        ] = Conversions.Date,
        [
            Key(
                typeof(PureQLConversions),
                nameof(PureQLConversions.AsString),
                typeof(TimeOnly)
            )
        ] = Conversions.Time,
        [
            Key(
                typeof(PureQLConversions),
                nameof(PureQLConversions.AsString),
                typeof(DateTime)
            )
        ] = Conversions.Datetime,
        [
            Key(
                typeof(PureQLConversions),
                nameof(PureQLConversions.AsInteger),
                typeof(string)
            )
        ] = Conversions.AsInteger,
        [
            Key(
                typeof(PureQLConversions),
                nameof(PureQLConversions.TryAsInteger),
                typeof(string)
            )
        ] = Conversions.AsInteger,
        [
            Key(
                typeof(PureQLConversions),
                nameof(PureQLConversions.AsDecimal),
                typeof(string)
            )
        ] = Conversions.AsDecimal,
        [
            Key(
                typeof(PureQLConversions),
                nameof(PureQLConversions.TryAsDecimal),
                typeof(string)
            )
        ] = Conversions.AsDecimal,
        [
            Key(
                typeof(PureQLConversions),
                nameof(PureQLConversions.AsBoolean),
                typeof(string)
            )
        ] = Conversions.AsBoolean,
        [
            Key(
                typeof(PureQLConversions),
                nameof(PureQLConversions.TryAsBoolean),
                typeof(string)
            )
        ] = Conversions.AsBoolean,
        [
            Key(
                typeof(PureQLConversions),
                nameof(PureQLConversions.AsDate),
                typeof(string)
            )
        ] = Conversions.AsDate,
        [
            Key(
                typeof(PureQLConversions),
                nameof(PureQLConversions.TryAsDate),
                typeof(string)
            )
        ] = Conversions.AsDate,
        [
            Key(
                typeof(PureQLConversions),
                nameof(PureQLConversions.AsTime),
                typeof(string)
            )
        ] = Conversions.AsTime,
        [
            Key(
                typeof(PureQLConversions),
                nameof(PureQLConversions.TryAsTime),
                typeof(string)
            )
        ] = Conversions.AsTime,
        [
            Key(
                typeof(PureQLConversions),
                nameof(PureQLConversions.AsDatetime),
                typeof(string)
            )
        ] = Conversions.AsDatetime,
        [
            Key(
                typeof(PureQLConversions),
                nameof(PureQLConversions.TryAsDatetime),
                typeof(string)
            )
        ] = Conversions.AsDatetime,
        [
            Key(
                typeof(PureQLConversions),
                nameof(PureQLConversions.AsUuid),
                typeof(string)
            )
        ] = Conversions.AsUuid,
        [
            Key(
                typeof(PureQLConversions),
                nameof(PureQLConversions.TryAsUuid),
                typeof(string)
            )
        ] = Conversions.AsUuid,
        [Key(typeof(PureQLMath), nameof(PureQLMath.Modulo), typeof(long), typeof(long))] =
            Numbers.Modulo,
        [
            Key(
                typeof(PureQLMath),
                nameof(PureQLMath.Modulo),
                typeof(decimal),
                typeof(decimal)
            )
        ] = Numbers.Modulo,
        [
            Key(
                typeof(PureQLMath),
                nameof(PureQLMath.IntegerDivide),
                typeof(decimal),
                typeof(decimal)
            )
        ] = Numbers.IntegerDivide,
        [
            Key(
                typeof(PureQLMath),
                nameof(PureQLMath.Round),
                typeof(decimal),
                typeof(long),
                typeof(MidpointRounding)
            )
        ] = Numbers.Round,
        [
            Key(
                typeof(PureQLMath),
                nameof(PureQLMath.Round),
                typeof(long),
                typeof(long),
                typeof(MidpointRounding)
            )
        ] = Numbers.Round,
        [
            Key(
                typeof(PureQLMath),
                nameof(PureQLMath.Truncate),
                typeof(decimal),
                typeof(long)
            )
        ] = Numbers.Truncate,
        [
            Key(
                typeof(PureQLMath),
                nameof(PureQLMath.Truncate),
                typeof(long),
                typeof(long)
            )
        ] = Numbers.Truncate,
        [Key(typeof(PureQLMath), nameof(PureQLMath.Sqrt), typeof(decimal))] =
            Decimals.Function,
        [Key(typeof(PureQLMath), nameof(PureQLMath.Exp), typeof(decimal))] =
            Decimals.Function,
        [Key(typeof(PureQLMath), nameof(PureQLMath.Ln), typeof(decimal))] =
            Decimals.Function,
        [Key(typeof(PureQLMath), nameof(PureQLMath.Log10), typeof(decimal))] =
            Decimals.Function,
        [Key(typeof(PureQLMath), nameof(PureQLMath.Sin), typeof(decimal))] =
            Decimals.Function,
        [Key(typeof(PureQLMath), nameof(PureQLMath.Cos), typeof(decimal))] =
            Decimals.Function,
        [Key(typeof(PureQLMath), nameof(PureQLMath.Tan), typeof(decimal))] =
            Decimals.Function,
        [Key(typeof(PureQLMath), nameof(PureQLMath.Asin), typeof(decimal))] =
            Decimals.Function,
        [Key(typeof(PureQLMath), nameof(PureQLMath.Acos), typeof(decimal))] =
            Decimals.Function,
        [Key(typeof(PureQLMath), nameof(PureQLMath.Atan), typeof(decimal))] =
            Decimals.Function,
        [
            Key(
                typeof(PureQLMath),
                nameof(PureQLMath.Power),
                typeof(decimal),
                typeof(decimal)
            )
        ] = Decimals.Function,
        [
            Key(
                typeof(PureQLMath),
                nameof(PureQLMath.Log),
                typeof(decimal),
                typeof(decimal)
            )
        ] = Decimals.Function,
        [
            Key(
                typeof(PureQLMath),
                nameof(PureQLMath.Atan2),
                typeof(decimal),
                typeof(decimal)
            )
        ] = Decimals.Function,
        [Key(typeof(PureQLTime), nameof(PureQLTime.Quarter), typeof(DateOnly))] =
            Temporal.Quarter,
        [Key(typeof(PureQLTime), nameof(PureQLTime.DayOfWeek), typeof(DateOnly))] =
            Temporal.DayOfWeek,
        [Key(typeof(PureQLTime), nameof(PureQLTime.Week), typeof(DateOnly))] =
            Temporal.Week,
        [Key(typeof(PureQLTime), nameof(PureQLTime.WeekYear), typeof(DateOnly))] =
            Temporal.WeekYear,
        [
            Key(
                typeof(PureQLTime),
                nameof(PureQLTime.DiffMonths),
                typeof(DateOnly),
                typeof(DateOnly)
            )
        ] = Temporal.DiffMonths,
        [
            Key(
                typeof(PureQLTime),
                nameof(PureQLTime.DiffMonths),
                typeof(DateTime),
                typeof(DateTime)
            )
        ] = Temporal.DiffMonths,
        [
            Key(
                typeof(PureQLTime),
                nameof(PureQLTime.TimeFromParts),
                typeof(long),
                typeof(long),
                typeof(decimal)
            )
        ] = Temporal.TimeFromParts,
        [Key(typeof(PureQLTime), nameof(PureQLTime.Microsecond), typeof(TimeOnly))] =
            Temporal.Microsecond,
        [Key(typeof(PureQLTime), nameof(PureQLTime.StartOfYear), typeof(DateOnly))] =
            Temporal.StartOfYear,
        [Key(typeof(PureQLTime), nameof(PureQLTime.StartOfQuarter), typeof(DateOnly))] =
            Temporal.StartOfQuarter,
        [Key(typeof(PureQLTime), nameof(PureQLTime.StartOfMonth), typeof(DateOnly))] =
            Temporal.StartOfMonth,
        [Key(typeof(PureQLTime), nameof(PureQLTime.StartOfWeek), typeof(DateOnly))] =
            Temporal.StartOfWeek,
        [Key(typeof(PureQLTime), nameof(PureQLTime.StartOfHour), typeof(TimeOnly))] =
            Temporal.StartOfHour,
        [Key(typeof(PureQLTime), nameof(PureQLTime.StartOfMinute), typeof(TimeOnly))] =
            Temporal.StartOfMinute,
        [Key(typeof(PureQLTime), nameof(PureQLTime.StartOfSecond), typeof(TimeOnly))] =
            Temporal.StartOfSecond,
        [Key(typeof(PureQLTime), nameof(PureQLTime.StartOfYear), typeof(DateTime))] =
            Temporal.StartOfYear,
        [Key(typeof(PureQLTime), nameof(PureQLTime.StartOfQuarter), typeof(DateTime))] =
            Temporal.StartOfQuarter,
        [Key(typeof(PureQLTime), nameof(PureQLTime.StartOfMonth), typeof(DateTime))] =
            Temporal.StartOfMonth,
        [Key(typeof(PureQLTime), nameof(PureQLTime.StartOfWeek), typeof(DateTime))] =
            Temporal.StartOfWeek,
        [Key(typeof(PureQLTime), nameof(PureQLTime.StartOfDay), typeof(DateTime))] =
            Temporal.StartOfDay,
        [Key(typeof(PureQLTime), nameof(PureQLTime.StartOfHour), typeof(DateTime))] =
            Temporal.StartOfHour,
        [Key(typeof(PureQLTime), nameof(PureQLTime.StartOfMinute), typeof(DateTime))] =
            Temporal.StartOfMinute,
        [Key(typeof(PureQLTime), nameof(PureQLTime.StartOfSecond), typeof(DateTime))] =
            Temporal.StartOfSecond,
    };

    // A call whose operands the translator may compute itself is left as it
    // is: the translator then calls the interpreter's function, which gives
    // the specification's result, where a shape would be computed with
    // .NET's meaning of it (string.Length counts UTF-16 units, IndexOf and
    // ToString follow the culture, long.MinValue % -1 overflows).
    public static Expression? Rewritten(MethodCallExpression call)
    {
        return
            All.TryGetValue(
                Key(call.Method),
                out Func<MethodCallExpression, Expression?>? rule
            ) && !call.Arguments.All(Closed.IsFolded)
            ? rule(call)
            : null;
    }

    // A method by its type, name and parameter types.
    private static string Key(Type owner, string name, params Type[] parameters)
    {
        string types = string.Join(",", parameters.Select(type => type.FullName));
        return $"{owner.FullName}.{name}({types})";
    }

    private static string Key(MethodInfo method)
    {
        return Key(
            method.DeclaringType!,
            method.Name,
            [.. method.GetParameters().Select(parameter => parameter.ParameterType)]
        );
    }
}
