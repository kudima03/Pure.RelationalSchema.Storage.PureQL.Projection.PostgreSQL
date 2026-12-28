using System.Linq.Expressions;
using System.Text;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// trim, trimStart and trimEnd of removables of several code points, known before
// the statement runs: REGEXP_REPLACE of a run of them at an end of the text.
// PostgreSQL's alternation takes the longest run, where the specification takes
// the longest removable at each step ("ab" and "bc" of "abc" with the removables
// "a", "ab" and "bc": only "ab" goes). So a removable matches only where no
// longer one does, "a(?!b)" beside "ab": at each step one removable matches at
// most, there is one run from the end of the text, and the longest is all of it.
internal static class Removables
{
    // The longest pattern written: PostgreSQL refuses one that is too complex,
    // which takes ten times as many characters.
    private const int LongestPattern = 6000;

    public static Expression? Removed(
        string function,
        Expression operand,
        IReadOnlyList<string> removables
    )
    {
        string[] distinct =
        [
            .. removables.Where(removable => removable.Length > 0).Distinct(),
        ];
        string start = $"^(?:{string.Join('|', distinct.Select(First))})+";
        string end = $"(?:{string.Join('|', distinct.Select(Last))})+$";

        return start.Length > LongestPattern || end.Length > LongestPattern ? null
            : function == nameof(PureQLText.TrimStart) ? Without(operand, start)
            : function == nameof(PureQLText.TrimEnd) ? Without(operand, end)
            : Without(Without(operand, start), end);

        // A removable at the start of the text, and no longer one there.
        string First(string removable)
        {
            string[] longer =
            [
                .. distinct
                    .Where(other =>
                        other.Length > removable.Length
                        && other.StartsWith(removable, StringComparison.Ordinal)
                    )
                    .Select(other => Escaped(other[removable.Length..])),
            ];

            return longer.Length == 0
                ? Escaped(removable)
                : $"{Escaped(removable)}(?!{string.Join('|', longer)})";
        }

        // A removable at the end of the text, and no longer one there.
        string Last(string removable)
        {
            string[] longer =
            [
                .. distinct
                    .Where(other =>
                        other.Length > removable.Length
                        && other.EndsWith(removable, StringComparison.Ordinal)
                    )
                    .Select(other => Escaped(other[..^removable.Length])),
            ];

            return longer.Length == 0
                ? Escaped(removable)
                : $"(?<!{string.Join('|', longer)}){Escaped(removable)}";
        }
    }

    private static MethodCallExpression Without(Expression text, string pattern)
    {
        return Expression.Call(
            typeof(PostgreSqlRegex).GetMethod(nameof(PostgreSqlRegex.RegexpReplace))!,
            text,
            Expression.Constant(pattern),
            Expression.Constant(string.Empty)
        );
    }

    // The code points of a text as a pattern: a letter or a digit of ASCII is
    // itself, any other the escape of its number.
    private static string Escaped(string text)
    {
        return string.Concat(
            text.EnumerateRunes()
                .Select(rune =>
                    rune.IsAscii && Rune.IsLetterOrDigit(rune) ? rune.ToString()
                    : rune.IsBmp ? $"\\u{rune.Value:x4}"
                    : $"\\U{rune.Value:x8}"
                )
        );
    }
}
