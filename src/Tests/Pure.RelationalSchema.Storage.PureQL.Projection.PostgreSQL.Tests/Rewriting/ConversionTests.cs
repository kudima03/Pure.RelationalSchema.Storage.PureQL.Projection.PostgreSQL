using System.Globalization;
using System.Linq.Expressions;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Rewriting;

// The conversions between a value and its text, in and out. The shapes of a
// reading are functions of text that .NET computes as PostgreSQL does, but for
// the casts, which are reached only by a literal: compiled, a rewritten reading
// takes and refuses exactly the texts the interpreter does.
public sealed class ConversionTests
{
    public static TheoryData<Expression<Func<Values, object>>, string> Written =>
        new()
        {
            {
                v => PureQLConversions.AsString(v.Truth),
                "(v.Truth ? \"true\" : \"false\")"
            },
            {
                v => PureQLConversions.AsString(v.Date),
                "(((((10000 + (((v.Date.Year >= 1) && (v.Date.Year <= 9999)) ? v.Date.Year : Int32.Parse(\"a year outside 0001 to 9999\", NumberStyles.Integer, Conversions.Invariant))).ToString().Substring(1) + \"-\") + (100 + v.Date.Month).ToString().Substring(1)) + \"-\") + (100 + v.Date.Day).ToString().Substring(1))"
            },
            {
                v => PureQLConversions.AsString(v.Time),
                "(((((100 + v.Time.Hour).ToString().Substring(1) + \":\") + (100 + v.Time.Minute).ToString().Substring(1)) + \":\") + (100m + ((decimal)(v.Time.Ticks % 600000000L) * 0.0000001m)).ToString().Substring(1).TrimEnd('0').TrimEnd('.'))"
            },
            {
                v => PureQLConversions.AsString(decimal.Parse(v.Text)),
                "Math.Round(Math.Round((Decimal.Parse(v.Text) + (((((Decimal.Parse(v.Text) % 0.0000000000000000000000000002m) + 0.0000000000000000000000000002m) % 0.0000000000000000000000000002m) - 0.0000000000000000000000000001m) * 0.0000000000000000000000000001m)), (int)28, MidpointRounding.AwayFromZero), 28, MidpointRounding.AwayFromZero).ToString().TrimEnd('0').TrimEnd('.')"
            },
            {
                v => PureQLConversions.AsString(decimal.Parse(v.Text) + 1m),
                "Math.Round(Math.Round((Math.Round((Decimal.Parse(v.Text) + (((((Decimal.Parse(v.Text) % 0.0000000000000000000000000002m) + 0.0000000000000000000000000002m) % 0.0000000000000000000000000002m) - 0.0000000000000000000000000001m) * 0.0000000000000000000000000001m)), (int)28, MidpointRounding.AwayFromZero) + 1m), (((Math.Abs((Math.Round((Decimal.Parse(v.Text) + (((((Decimal.Parse(v.Text) % 0.0000000000000000000000000002m) + 0.0000000000000000000000000002m) % 0.0000000000000000000000000002m) - 0.0000000000000000000000000001m) * 0.0000000000000000000000000001m)), (int)28, MidpointRounding.AwayFromZero) + 1m)) * 2m) < 19999999999999999999999999999m) ? (29 - (Math.Truncate(Math.Abs((Math.Round((Decimal.Parse(v.Text) + (((((Decimal.Parse(v.Text) % 0.0000000000000000000000000002m) + 0.0000000000000000000000000002m) % 0.0000000000000000000000000002m) - 0.0000000000000000000000000001m) * 0.0000000000000000000000000001m)), (int)28, MidpointRounding.AwayFromZero) + 1m))) * 10m).ToString().Length) : Int32.Parse(\"a decimal of magnitude 10^28 or more\", NumberStyles.Integer, Decimals.Invariant)), MidpointRounding.AwayFromZero), 28, MidpointRounding.AwayFromZero).ToString().TrimEnd('0').TrimEnd('.')"
            },
        };

    [Theory]
    [MemberData(nameof(Written))]
    public void ValueIsWrittenFromItsParts(
        Expression<Func<Values, object>> call,
        string shape
    )
    {
        Assert.Equal(shape, TreeText.Of(Rewriter.Rewritten(call.Body)));
    }

    // Decimals nothing says the digits of: a value from outside the tree, a
    // double, a function PostgreSQL computes otherwise, and hand-written
    // aggregates of values and of a captured delegate.
    public static TheoryData<Expression<Func<Values, object>>> Kept =>
        [
            v => PureQLConversions.AsString(v.Number),
            v => PureQLConversions.AsString((decimal)v.Double),
            v => PureQLConversions.AsString(PureQLMath.Sqrt(decimal.Parse(v.Text))),
            v => PureQLConversions.AsString(Math.Abs(v.Number)),
            v => PureQLConversions.AsString(v.Numbers.Sum()),
            v => PureQLConversions.AsString(v.Numbers.Sum(v.Selector) + 1m),
            v => PureQLConversions.AsString(1m + v.Numbers.Max()),
            v => PureQLConversions.AsString(v.Truth ? 1m : v.Number),
        ];

    [Theory]
    [MemberData(nameof(Kept))]
    public void DecimalOfUnknownDigitsIsKept(Expression<Func<Values, object>> call)
    {
        Assert.Equal(TreeText.Of(call.Body), TreeText.Of(Rewriter.Rewritten(call.Body)));
    }

    [Fact]
    public void TextIsReadWhereItIsTheLiteral()
    {
        Expression<Func<Values, bool?>> tried = v =>
            PureQLConversions.TryAsBoolean(v.Text);
        Expression<Func<Values, bool>> read = v => PureQLConversions.AsBoolean(v.Text);

        Assert.Equal(
            "(((v.Text == \"true\") || (v.Text == \"false\")) ? (bool?)Boolean.Parse(v.Text) : null)",
            TreeText.Of(Rewriter.Rewritten(tried.Body))
        );
        Assert.Equal(
            "(((v.Text == \"true\") || (v.Text == \"false\")) ? Boolean.Parse(v.Text) : Boolean.Parse(\"Not a boolean literal\"))",
            TreeText.Of(Rewriter.Rewritten(read.Body))
        );
    }

    public static TheoryData<
        Expression<Func<string, object?>>,
        Expression<Func<string, object>>
    > Readings =>
        new()
        {
            {
                text => PureQLConversions.TryAsInteger(text),
                text => PureQLConversions.AsInteger(text)
            },
            {
                text => PureQLConversions.TryAsDecimal(text),
                text => PureQLConversions.AsDecimal(text)
            },
            {
                text => PureQLConversions.TryAsBoolean(text),
                text => PureQLConversions.AsBoolean(text)
            },
            {
                text => PureQLConversions.TryAsDate(text),
                text => PureQLConversions.AsDate(text)
            },
            {
                text => PureQLConversions.TryAsTime(text),
                text => PureQLConversions.AsTime(text)
            },
            {
                text => PureQLConversions.TryAsDatetime(text),
                text => PureQLConversions.AsDatetime(text)
            },
            {
                text => PureQLConversions.TryAsUuid(text),
                text => PureQLConversions.AsUuid(text)
            },
        };

    [Theory]
    [MemberData(nameof(Readings))]
    public void ReadingTakesExactlyTheLiteralsOfItsType(
        Expression<Func<string, object?>> tried,
        Expression<Func<string, object>> read
    )
    {
        Func<string, object?> expected = tried.Compile();
        Func<string, object?> rewritten = Rewritten(tried).Compile();
        Func<string, object> required = Rewritten(read).Compile();
        string[] literals = [.. Texts.All.Where(text => expected(text) is not null)];

        Assert.True(literals.Length > 1);
        Assert.DoesNotContain(
            Texts.All,
            text => !Equals(expected(text), rewritten(text))
        );
        Assert.DoesNotContain(literals, text => !Equals(expected(text), required(text)));
        Assert.All(
            Texts.All.Except(literals).Take(500),
            text => Assert.Throws<FormatException>(() => required(text))
        );
    }

    public static TheoryData<string> Dates =>
        ["0001-01-01", "0099-02-28", "1900-10-09", "2024-02-29", "9999-12-31"];

    [Theory]
    [MemberData(nameof(Dates))]
    public void DateIsWrittenAsItsLiteral(string literal)
    {
        Expression<Func<DateOnly, object?>> call = day => PureQLConversions.AsString(day);

        Assert.Equal(
            literal,
            Rewritten(call)
                .Compile()(DateOnly.Parse(literal, CultureInfo.InvariantCulture))
        );
    }

    public static TheoryData<string> Times =>
        [
            "00:00:00",
            "09:05:01",
            "10:20:30",
            "23:59:59.999999",
            "00:00:00.000001",
            "12:00:10.1",
            "12:00:00.12",
        ];

    [Theory]
    [MemberData(nameof(Times))]
    public void TimeIsWrittenAsItsLiteral(string literal)
    {
        Expression<Func<TimeOnly, object?>> time = clock =>
            PureQLConversions.AsString(clock);
        Expression<Func<DateTime, object?>> datetime = moment =>
            PureQLConversions.AsString(moment);
        TimeOnly value = TimeOnly.Parse(literal, CultureInfo.InvariantCulture);

        Assert.Equal(literal, Rewritten(time).Compile()(value));
        Assert.Equal(
            $"0987-06-05T{literal}Z",
            Rewritten(datetime)
                .Compile()(new DateOnly(987, 6, 5).ToDateTime(value, DateTimeKind.Utc))
        );
    }

    private static Expression<T> Rewritten<T>(Expression<T> call)
    {
        return (Expression<T>)Rewriter.Rewritten(call);
    }

    public sealed record Values(
        string Text,
        bool Truth,
        DateOnly Date,
        TimeOnly Time,
        DateTime Instant,
        decimal Number,
        double Double,
        IEnumerable<decimal> Numbers,
        Func<decimal, decimal> Selector
    );
}
