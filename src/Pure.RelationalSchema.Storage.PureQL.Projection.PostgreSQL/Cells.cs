using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using Pure.Primitives.Abstractions.String;
using Pure.RelationalSchema.Abstractions.Column;
using Pure.RelationalSchema.Storage.Abstractions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The decimals read from stored cells. A cell of double precision (or real) may
// have more than the 28 decimal places of a decimal, which decimal.Parse rounds
// half to even as the interpreter reads the cell; PostgreSQL reads all of them. It
// has at most 17 digits, so only one closer to 0 than 10^-12 may: such a cell is
// rounded, and any other is read as it is, after a comparison of the double.
//
// The text of a cell is the shortest that reads back as its double. The provider
// writes PostgreSQL's with the exponents .NET writes, which changes no number: a
// cell of double precision is read from PostgreSQL's own text of it, where a NULL is
// still no number (the empty text), as in memory.
//
// PostgreSQL takes no text exactly half way between two doubles, and .NET takes one
// that reads back, which it does where the double is even: the double
// 37653685401963856 is 37653685401963860 in .NET. Only one of 2^54 or more (2^25 of
// real) has such a text: half way between two smaller ones is an odd integer or a
// fraction, which has more digits than they have. There the cell is its text rounded
// to the fewest digits that read back: 15 to 17, 6 to 9 of real.
// A cell a decimal cannot hold, NaN and the infinities too, fails where it is read.
//
// The last to visit a tree: what tells a cell by its shape (Fallible) has then
// read it.
internal sealed class Cells : ExpressionVisitor
{
    // The last decimal place of a decimal.
    private const decimal Unit = 0.0000000000000000000000000001m;

    // The most a cell of more than 28 decimal places is.
    private const double Smallest = 1e-12;

    // The least cells whose texts differ in .NET and in PostgreSQL, 2^54 and 2^25.
    private const double LeastEven = 18_014_398_509_481_984;

    private const double LeastEvenSingle = 33_554_432;

    // The least double beyond the decimals, 2^96.
    private const double Beyond = 79_228_162_514_264_337_593_543_950_336d;

    // Before the text of the cell, which makes no number of it. A message alone would
    // be a subquery, (SELECT 'message'), and each one is another expression to
    // PostgreSQL: joins by one cell would not share its order.
    private const string OutOfRange = "a cell outside the decimals: ";

    private static readonly MethodInfo Number = typeof(double).GetMethod(
        nameof(double.Parse),
        [typeof(string), typeof(NumberStyles), typeof(IFormatProvider)]
    )!;

    private Cells() { }

    public static Expression Rounded(Expression tree)
    {
        return new Cells().Visit(tree);
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        if (!IsCell(node, out string? type))
        {
            return base.VisitMethodCall(node);
        }

        Expression number = Expression.Call(Number, node.Arguments);
        Expression value =
            type == "double"
                ? Shape.Of(
                    (double cell) =>
                        decimal.Parse(
                            cell.ToString() ?? "",
                            NumberStyles.Float,
                            CultureInfo.InvariantCulture
                        ),
                    number
                )
                : node;

        return Expression.Condition(
            Shape.Of((double cell) => cell != 0 && Math.Abs(cell) < Smallest, number),
            HalfToEven(value),
            type == "double"
                ? Shape.Of(
                    (double cell, decimal text, int digits) =>
                        Math.Abs(cell) < LeastEven ? text
                        : Math.Abs(cell) < Beyond
                            ? Math.Round(
                                text,
                                digits - Math.Abs(text).ToString().Length,
                                MidpointRounding.AwayFromZero
                            )
                        : decimal.Parse(
                            OutOfRange + (cell.ToString() ?? ""),
                            NumberStyles.Float,
                            CultureInfo.InvariantCulture
                        ),
                    number,
                    value,
                    Fewest([15, 16], 17, number, value, typeof(double))
                )
                : Shape.Of(
                    (double cell, decimal text, int digits) =>
                        Math.Abs(cell) < LeastEvenSingle ? text
                        : Math.Abs(cell) < Beyond
                            ? Math.Round(
                                text,
                                digits - Math.Abs(text).ToString().Length,
                                MidpointRounding.AwayFromZero
                            )
                        : decimal.Parse(
                            OutOfRange + (cell.ToString() ?? ""),
                            NumberStyles.Float,
                            CultureInfo.InvariantCulture
                        ),
                    number,
                    value,
                    Fewest([6, 7, 8], 9, number, value, typeof(float))
                )
        );
    }

    // The first of the numbers of digits that reads back as the cell, of an integer,
    // or the most a text has.
    private static Expression Fewest(
        IEnumerable<int> counts,
        int most,
        Expression number,
        Expression value,
        Type type
    )
    {
        return counts
            .Reverse()
            .Aggregate(
                (Expression)Expression.Constant(most),
                (more, count) =>
                    Expression.Condition(
                        Expression.Equal(
                            Expression.Convert(
                                Shape.Of(
                                    (decimal text, int digits) =>
                                        Math.Round(
                                            text,
                                            digits - Math.Abs(text).ToString().Length,
                                            MidpointRounding.AwayFromZero
                                        ),
                                    value,
                                    Expression.Constant(count)
                                ),
                                type
                            ),
                            type == number.Type
                                ? number
                                : Expression.Convert(number, type)
                        ),
                        Expression.Constant(count),
                        more
                    )
            );
    }

    // ROUND rounds half away from zero, so the cell is moved first towards its
    // even neighbour, by less than any other cell is away from a midpoint: by a
    // part of its distance from the odd number of units of the 28th place it
    // stands next to.
    private static Expression HalfToEven(Expression value)
    {
        return Shape.Of(
            (decimal cell) =>
                Math.Round(
                    cell
                        + (
                            ((((cell % (2m * Unit)) + (2m * Unit)) % (2m * Unit)) - Unit)
                            * Unit
                        ),
                    Numbers.Places,
                    MidpointRounding.AwayFromZero
                ),
            value
        );
    }

    // decimal.Parse(row.Cells[column].Value.TextValue, styles, culture) of a column
    // of double precision or real.
    private static bool IsCell(
        MethodCallExpression call,
        [NotNullWhen(true)] out string? type
    )
    {
        type =
            call.Method.DeclaringType == typeof(decimal)
            && call.Method.Name == nameof(decimal.Parse)
            && call.Arguments.Count == 3
            && call.Arguments[0]
                is MemberExpression { Member.Name: nameof(IString.TextValue) } text
            && text.Expression
                is MemberExpression { Expression: MethodCallExpression cell }
            && cell.Method.DeclaringType == typeof(IReadOnlyDictionary<IColumn, ICell>)
            && cell.Arguments[0] is ConstantExpression { Value: IColumn column }
                ? column.Type.Name.TextValue
                : null;
        return type is "double" or "float";
    }
}
