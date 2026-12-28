using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The string functions defined by the data of the Unicode Character Database.
//
// upper, lower and foldCase are the default conversions of the Unicode
// Standard with the full mappings and the final sigma, which PostgreSQL 18
// computes in the collation pg_unicode_fast: with the data of Unicode 16.0, the
// interpreter's (UnicodeCaseData), for every code point and around every sigma.
// An older server has no such collation and fails the statement. A newer one has
// newer data, and maps the few code points a later version assigned or gave a
// mapping, which the interpreter keeps: PostgreSQL 19 has that of Unicode 17.0.
// The specification leaves the version open, and a statement cannot ask for it.
//
// removeDiacritics is the interpreter's own definition written in SQL: the
// nonspacing marks taken out of the decomposed text, and the rest composed.
// U+FFFE, which the interpreter normalizes around, has no mapping and composes
// with nothing, so NORMALIZE leaves it, and the texts beside it, apart.
internal static class UnicodeText
{
    // The code points of the general category Mn, by the data the interpreter
    // reads it from. One array, so that two calls are the same (Same).
    private static readonly ConstantExpression Marks = Expression.Constant(Nonspacing());

    private static readonly MethodInfo Normalize = typeof(string).GetMethod(
        nameof(string.Normalize),
        [typeof(NormalizationForm)]
    )!;

    // upper: UPPER(operand COLLATE "pg_unicode_fast").
    public static Expression Upper(MethodCallExpression call)
    {
        return Expression.Call(
            typeof(PostgreSqlText),
            nameof(PostgreSqlText.Upper),
            null,
            call.Arguments[0]
        );
    }

    // lower: LOWER(operand COLLATE "pg_unicode_fast").
    public static Expression Lower(MethodCallExpression call)
    {
        return Expression.Call(
            typeof(PostgreSqlText),
            nameof(PostgreSqlText.Lower),
            null,
            call.Arguments[0]
        );
    }

    // foldCase: CASEFOLD(operand COLLATE "pg_unicode_fast").
    public static Expression FoldCase(MethodCallExpression call)
    {
        return Expression.Call(
            typeof(PostgreSqlText),
            nameof(PostgreSqlText.Casefold),
            null,
            call.Arguments[0]
        );
    }

    // removeDiacritics: NORMALIZE(REGEXP_REPLACE(NORMALIZE(operand, NFD),
    // '[marks]', '', 'g'), NFC).
    public static Expression RemoveDiacritics(MethodCallExpression call)
    {
        return Normalized(
            Expression.Call(
                typeof(PostgreSqlText),
                nameof(PostgreSqlText.RemoveCharacters),
                null,
                Normalized(call.Arguments[0], NormalizationForm.FormD),
                Marks
            ),
            NormalizationForm.FormC
        );
    }

    // Whether a call is a function of these shapes, none of which fails for a
    // text.
    public static bool IsMapping(MethodCallExpression call)
    {
        return call.Method == Normalize
            || (
                call.Method.DeclaringType == typeof(PostgreSqlText)
                && call.Method.Name
                    is nameof(PostgreSqlText.Upper)
                        or nameof(PostgreSqlText.Lower)
                        or nameof(PostgreSqlText.Casefold)
                        or nameof(PostgreSqlText.RemoveCharacters)
            );
    }

    private static MethodCallExpression Normalized(
        Expression text,
        NormalizationForm form
    )
    {
        return Expression.Call(text, Normalize, Expression.Constant(form));
    }

    private static (Rune First, Rune Last)[] Nonspacing()
    {
        List<(Rune First, Rune Last)> ranges = [];
        int next = 0;

        for (int codePoint = 0; codePoint <= 0x10FFFF; codePoint++)
        {
            if (
                CharUnicodeInfo.GetUnicodeCategory(codePoint)
                == UnicodeCategory.NonSpacingMark
            )
            {
                Rune mark = new(codePoint);

                if (ranges.Count > 0 && codePoint == next)
                {
                    ranges[^1] = (ranges[^1].First, mark);
                }
                else
                {
                    ranges.Add((mark, mark));
                }

                next = codePoint + 1;
            }
        }

        return [.. ranges];
    }
}
