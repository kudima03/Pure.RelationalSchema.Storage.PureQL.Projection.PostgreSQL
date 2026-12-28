using System.Globalization;
using System.Linq.Expressions;
using System.Text;
using Linq.Expressions.Translation.PostgreSql;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Rewriting;

// The markers of upper, lower and foldCase, the shape of removeDiacritics, and
// the calls of them the translator computes itself.
public sealed class UnicodeTextTests
{
    private static readonly string Captured = "Stra\u00DFe";

    public static TheoryData<Expression<Func<string, string>>, string> Mapped =>
        new()
        {
            { text => PureQLText.Upper(text), "PostgreSqlText.Upper(text)" },
            { text => PureQLText.Lower(text), "PostgreSqlText.Lower(text)" },
            { text => PureQLText.FoldCase(text), "PostgreSqlText.Casefold(text)" },
            {
                text => PureQLText.Upper(PureQLText.FoldCase(text.Trim())),
                "PostgreSqlText.Upper(PostgreSqlText.Casefold(text.Trim()))"
            },
        };

    [Theory]
    [MemberData(nameof(Mapped))]
    public void CaseFunctionBecomesItsMarker(
        Expression<Func<string, string>> call,
        string shape
    )
    {
        Assert.Equal(shape, TreeText.Of(Rewriter.Rewritten(call.Body)));
    }

    // The marks are the code points the interpreter drops, no more and no
    // fewer, in ascending ranges that do not touch.
    [Fact]
    public void RemoveDiacriticsTakesTheNonspacingMarksOutOfTheDecomposedText()
    {
        MethodCallExpression composed = Diacritics(text =>
            PureQLText.RemoveDiacritics(text)
        );
        MethodCallExpression removed = Assert.IsType<MethodCallExpression>(
            composed.Object,
            exactMatch: false
        );
        (Rune First, Rune Last)[] marks = Marks(removed);

        Assert.Equal("text.Normalize(FormD)", Normalized(removed.Arguments[0]));
        Assert.Equal(nameof(PostgreSqlText.RemoveCharacters), removed.Method.Name);
        Assert.Equal(
            NormalizationForm.FormC,
            Assert.IsType<ConstantExpression>(composed.Arguments[0]).Value
        );
        Assert.All(
            marks.Zip(marks.Skip(1)),
            pair => Assert.True(pair.First.Last.Value + 1 < pair.Second.First.Value)
        );
        Assert.Equal(
            Enumerable
                .Range(0, 0x110000)
                .Where(codePoint =>
                    CharUnicodeInfo.GetUnicodeCategory(codePoint)
                    == UnicodeCategory.NonSpacingMark
                ),
            marks.SelectMany(range =>
                Enumerable.Range(
                    range.First.Value,
                    range.Last.Value - range.First.Value + 1
                )
            )
        );
    }

    [Fact]
    public void TwoCallsOfRemoveDiacriticsAreTheSame()
    {
        ParameterExpression text = Expression.Parameter(typeof(string));

        Assert.True(Same.Is(Of(text), Of(text)));

        static Expression Of(Expression text)
        {
            return Rewriter.Rewritten(
                Expression.Call(
                    typeof(PureQLText),
                    nameof(PureQLText.RemoveDiacritics),
                    null,
                    text
                )
            );
        }
    }

    // What reads no row the translator computes in .NET, with the interpreter's
    // own function.
    public static TheoryData<Expression<Func<string, string>>> Kept =>
        [
            text => PureQLText.Upper(Captured),
            text => PureQLText.Lower("\u039F\u03A3"),
            text => PureQLText.FoldCase(Captured + "x"),
            text => PureQLText.RemoveDiacritics("\u00E9"),
        ];

    [Theory]
    [MemberData(nameof(Kept))]
    public void FunctionOfTextThatReadsNoRowIsKept(Expression<Func<string, string>> call)
    {
        Assert.Equal(TreeText.Of(call.Body), TreeText.Of(Rewriter.Rewritten(call.Body)));
    }

    private static MethodCallExpression Diacritics(Expression<Func<string, string>> call)
    {
        return Assert.IsType<MethodCallExpression>(
            Rewriter.Rewritten(call.Body),
            exactMatch: false
        );
    }

    private static (Rune First, Rune Last)[] Marks(MethodCallExpression removed)
    {
        return Assert.IsType<(Rune, Rune)[]>(
            Assert.IsType<ConstantExpression>(removed.Arguments[1]).Value
        );
    }

    private static string Normalized(Expression text)
    {
        MethodCallExpression call = Assert.IsType<MethodCallExpression>(
            text,
            exactMatch: false
        );
        NormalizationForm form = Assert.IsType<NormalizationForm>(
            Assert.IsType<ConstantExpression>(call.Arguments[0]).Value
        );

        return $"{TreeText.Of(call.Object!)}.{call.Method.Name}({form})";
    }
}
