using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// Whether a text is the literal of a type in its one spelling, which is what
// as... and tryAs... of a string read. A cast of PostgreSQL reads more (spaces,
// "+", leading zeros, exponents, other letter case, other date formats) and
// fails on the rest, so a text is cast only where one of these conditions
// holds. They are made of functions of text that fail for no text, as AND
// promises no order: RTRIM(text, '0123456789') is what stands before the last
// characters that are digits, LIKE compares the ends, SUBSTRING reads a part,
// and parts of digits of the same length compare as their numbers in the order
// of code points. Lengths and positions are in code points, which are the
// characters of every text that passes.
internal static class Spelling
{
    private static readonly char[] Digits = [.. "0123456789"];

    private static readonly char[] Hexadecimals = [.. "0123456789abcdef"];

    private static readonly string[] Signs = ["", "-"];

    // The days of a month of 30 days or of February past its last.
    private static readonly string[] Missing =
    [
        "02-30",
        "02-31",
        "04-31",
        "06-31",
        "09-31",
        "11-31",
    ];

    // The two digits that spell a multiple of four.
    private static readonly string[] Fours =
    [
        .. Enumerable.Range(0, 25).Select(four => $"{four * 4:D2}"),
    ];

    // "0", or digits that start with 1 to 9, "-" before a negative number, from
    // -2^63 to 2^63 - 1.
    public static Expression<Func<string, bool>> Integer { get; } =
        text =>
            Enumerable.Contains(Signs, text.TrimEnd(Digits))
            && text != ""
            && text != "-"
            && (text == "0" || !text.StartsWith('0'))
            && !text.StartsWith("-0", StringComparison.Ordinal)
            && (
                text.Length < 19
                || (
                    text.Length == 19
                    && (
                        text.StartsWith('-')
                        || PostgreSqlCollation.C.Compare(text, "9223372036854775807") <= 0
                    )
                )
                || (
                    text.Length == 20
                    && PostgreSqlCollation.C.Compare(text, "-9223372036854775808") <= 0
                )
            );

    // The whole part of an integer, then a fraction whose last digit is not 0;
    // at most 28 digits, without the 0 before the point, and never "-0".
    public static Expression<Func<string, bool>> Decimal { get; } =
        text =>
            Enumerable.Contains(Signs, text.Replace(".", "").TrimEnd(Digits))
            && text.Length - text.Replace(".", "").Length <= 1
            && text != ""
            && text != "-"
            && !text.StartsWith('.')
            && !text.StartsWith("-.", StringComparison.Ordinal)
            && !text.EndsWith('.')
            && (
                text == "0"
                || text.StartsWith("0.", StringComparison.Ordinal)
                || !text.StartsWith('0')
            )
            && (
                text.StartsWith("-0.", StringComparison.Ordinal)
                || !text.StartsWith("-0", StringComparison.Ordinal)
            )
            && !(text.Contains('.') && text.EndsWith('0'))
            && text.Replace("-", "").Replace(".", "").Length
                <= (
                    text.StartsWith("0.", StringComparison.Ordinal)
                    || text.StartsWith("-0.", StringComparison.Ordinal)
                        ? 29
                        : 28
                );

    public static Expression<Func<string, bool>> Boolean { get; } =
        text => text == "true" || text == "false";

    // YYYY-MM-DD, a day of the calendar from the year 0001. A year of a century
    // is a leap year where the century is a multiple of four.
    public static Expression<Func<string, bool>> Date { get; } =
        text =>
            text.Length == 10
            && text.Substring(4, 1) == "-"
            && text.Substring(7, 1) == "-"
            && text.Replace("-", "").Length == 8
            && text.Replace("-", "").TrimEnd(Digits) == ""
            && text.Substring(0, 4) != "0000"
            && PostgreSqlCollation.C.Compare(text.Substring(5, 2), "01") >= 0
            && PostgreSqlCollation.C.Compare(text.Substring(5, 2), "12") <= 0
            && PostgreSqlCollation.C.Compare(text.Substring(8, 2), "01") >= 0
            && PostgreSqlCollation.C.Compare(text.Substring(8, 2), "31") <= 0
            && !Enumerable.Contains(Missing, text.Substring(5, 5))
            && (
                text.Substring(5, 5) != "02-29"
                || Enumerable.Contains(
                    Fours,
                    text.Substring(2, 2) == "00"
                        ? text.Substring(0, 2)
                        : text.Substring(2, 2)
                )
            );

    // hh:mm:ss, then a point and 1 to 6 digits, the last not 0.
    public static Expression<Func<string, bool>> Time { get; } =
        text =>
            text.Length >= 8
            && text.Substring(2, 1) == ":"
            && text.Substring(5, 1) == ":"
            && text.Replace(":", "").Replace(".", "").TrimEnd(Digits) == ""
            && (
                text.Length == 8
                    ? text.Replace(":", "").Replace(".", "").Length == 6
                    : text.Length >= 10
                        && text.Length <= 15
                        && text.Substring(8, 1) == "."
                        && text.Replace(":", "").Replace(".", "").Length
                            == text.Length - 3
                        && !text.EndsWith('0')
            )
            && PostgreSqlCollation.C.Compare(text.Substring(0, 2), "23") <= 0
            && PostgreSqlCollation.C.Compare(text.Substring(3, 2), "59") <= 0
            && PostgreSqlCollation.C.Compare(text.Substring(6, 2), "59") <= 0;

    // 8-4-4-4-12 hexadecimal digits in lower case.
    public static Expression<Func<string, bool>> Uuid { get; } =
        text =>
            text.Length == 36
            && text.Substring(8, 1) == "-"
            && text.Substring(13, 1) == "-"
            && text.Substring(18, 1) == "-"
            && text.Substring(23, 1) == "-"
            && text.Replace("-", "").Length == 32
            && text.Replace("-", "").TrimEnd(Hexadecimals) == "";
}
