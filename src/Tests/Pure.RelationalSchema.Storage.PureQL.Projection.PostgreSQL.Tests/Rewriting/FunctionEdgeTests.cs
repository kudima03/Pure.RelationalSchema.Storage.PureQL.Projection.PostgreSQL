using System.Linq.Expressions;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Rewriting;

// The edges of the number and text rules, in and out: digits at the bounds
// of a decimal (28 places, 10^28) and of a 64-bit integer (10^18 the largest
// power of ten it holds), the extreme digits, digits computed from closed
// values, modes PostgreSQL has no form of, and functions in each other.
public sealed class FunctionEdgeTests
{
    private static readonly Holder Bound = new() { Digits = 2, Missing = null };

    public static TheoryData<Expression<Func<Values, object>>, string> Rewritten =>
        new()
        {
            {
                v => PureQLMath.Round(v.Integer, -28L, MidpointRounding.AwayFromZero),
                "(object)(long)(Math.Round(((decimal)v.Integer * 0.0000000000000000000000000001m), 0, MidpointRounding.AwayFromZero) * 10000000000000000000000000000m)"
            },
            {
                v => PureQLMath.Round(v.Integer, -19L, MidpointRounding.ToEven),
                "(object)(long)(Math.Round(((decimal)v.Integer * 0.0000000000000000001m), 0, MidpointRounding.ToEven) * 10000000000000000000m)"
            },
            {
                v => PureQLMath.Round(v.Integer, 0L, MidpointRounding.ToEven),
                "(object)v.Integer"
            },
            {
                v => PureQLMath.Round(v.Integer, long.MaxValue, MidpointRounding.ToEven),
                "(object)v.Integer"
            },
            {
                v => PureQLMath.Round(v.Decimal, 27L, MidpointRounding.ToEven),
                "(object)Decimal.Parse(Math.Round(Math.Round(v.Decimal, 27, MidpointRounding.ToEven), (int)27, MidpointRounding.AwayFromZero).ToString().TrimEnd('0'), NumberStyles.Number, CultureInfo.InvariantCulture)"
            },
            {
                v => PureQLMath.Round(v.Decimal, 0L, MidpointRounding.AwayFromZero),
                "(object)Math.Round(v.Decimal, 0, MidpointRounding.AwayFromZero)"
            },
            {
                v => PureQLMath.Round(v.Decimal, -1L, MidpointRounding.ToEven),
                "(object)(Math.Round((v.Decimal * 0.1m), 0, MidpointRounding.ToEven) * 10m)"
            },
            {
                v => PureQLMath.Round(v.Decimal, -28L, MidpointRounding.AwayFromZero),
                "(object)(Math.Round((v.Decimal * 0.0000000000000000000000000001m), 0, MidpointRounding.AwayFromZero) * 10000000000000000000000000000m)"
            },
            {
                v => PureQLMath.Round(v.Decimal, long.MaxValue, MidpointRounding.ToEven),
                "(object)v.Decimal"
            },
            {
                v =>
                    PureQLMath.Round(
                        v.Integer,
                        Bound.Digits - 3L,
                        MidpointRounding.ToEven
                    ),
                "(object)(long)(Math.Round(((decimal)v.Integer * 0.1m), 0, MidpointRounding.ToEven) * 10m)"
            },
            {
                v => PureQLMath.Truncate(v.Integer, -18L),
                "(object)(v.Integer - (v.Integer % 1000000000000000000L))"
            },
            {
                v => PureQLMath.Truncate(v.Integer, -1L),
                "(object)(v.Integer - (v.Integer % 10L))"
            },
            { v => PureQLMath.Truncate(v.Integer, long.MaxValue), "(object)v.Integer" },
            {
                v => PureQLMath.Truncate(v.Decimal, 27L),
                "(object)Decimal.Parse(Math.Round((v.Decimal - (v.Decimal % 0.000000000000000000000000001m)), (int)27, MidpointRounding.AwayFromZero).ToString().TrimEnd('0'), NumberStyles.Number, CultureInfo.InvariantCulture)"
            },
            { v => PureQLMath.Truncate(v.Decimal, 28L), "(object)v.Decimal" },
            {
                v => PureQLMath.Truncate(v.Decimal, 0L),
                "(object)(v.Decimal - (v.Decimal % 1m))"
            },
            {
                v => PureQLMath.Truncate(v.Decimal, -28L),
                "(object)(v.Decimal - (v.Decimal % 10000000000000000000000000000m))"
            },
            {
                v => PureQLMath.Truncate(v.Decimal, Bound.Digits * -1L),
                "(object)(v.Decimal - (v.Decimal % 100m))"
            },
            {
                v => PureQLMath.Round(v.Integer, -29L, MidpointRounding.AwayFromZero),
                "(object)(v.Integer * 0L)"
            },
            {
                v => PureQLMath.Round(v.Decimal, long.MinValue, MidpointRounding.ToEven),
                "(object)(v.Decimal * 0m)"
            },
            { v => PureQLMath.Truncate(v.Integer, -19L), "(object)(v.Integer * 0L)" },
            {
                v => PureQLMath.Truncate(v.Integer, long.MinValue),
                "(object)(v.Integer * 0L)"
            },
            {
                v => PureQLMath.Truncate(v.Decimal, -Bound.Digits * 15L),
                "(object)(v.Decimal * 0m)"
            },
            {
                v => PureQLMath.Modulo(v.Integer, long.MinValue),
                "(object)(v.Integer % -9223372036854775808L)"
            },
            {
                v => PureQLMath.Modulo(v.Decimal, -0.0000000000000000000000000001m),
                "(object)(v.Decimal % -0.0000000000000000000000000001m)"
            },
            {
                v =>
                    PureQLMath.IntegerDivide(
                        PureQLMath.Modulo(v.Decimal, 3m),
                        PureQLMath.Truncate(v.Decimal2, 1L)
                    ),
                "(object)(long)(((v.Decimal % 3m) - ((v.Decimal % 3m) % Decimal.Parse(Math.Round((v.Decimal2 - (v.Decimal2 % 0.1m)), (int)1, MidpointRounding.AwayFromZero).ToString().TrimEnd('0'), NumberStyles.Number, CultureInfo.InvariantCulture))) / Decimal.Parse(Math.Round((v.Decimal2 - (v.Decimal2 % 0.1m)), (int)1, MidpointRounding.AwayFromZero).ToString().TrimEnd('0'), NumberStyles.Number, CultureInfo.InvariantCulture))"
            },
            {
                v =>
                    PureQLMath.Round(
                        PureQLMath.Truncate(v.Integer, -2L),
                        -1L,
                        MidpointRounding.AwayFromZero
                    ),
                "(object)(long)(Math.Round(((decimal)(v.Integer - (v.Integer % 100L)) * 0.1m), 0, MidpointRounding.AwayFromZero) * 10m)"
            },
            {
                v => PureQLText.Position(PureQLText.Replace(v.Text, v.Other, "x"), "x"),
                "(object)(long)(v.Text.Replace(v.Other, \"x\").IndexOf(\"x\") + 1)"
            },
            {
                v => PureQLConversions.AsString(PureQLText.Length(v.Text)),
                "(long)v.Text.Length.ToString()"
            },
            {
                v => PureQLConversions.AsString(PureQLMath.Modulo(v.Integer, -1L)),
                "(v.Integer % -1L).ToString()"
            },
        };

    [Theory]
    [MemberData(nameof(Rewritten))]
    public void FunctionAtAnEdgeBecomesItsBclShape(
        Expression<Func<Values, object>> call,
        string shape
    )
    {
        Assert.Equal(shape, TreeText.Of(Rewriter.Rewritten(call.Body)));
    }

    // Digits a row computes: within the bounds that change nothing, and
    // their power of ten the product of those of their bits.
    public static TheoryData<Expression<Func<Values, object>>, string> OfARow =>
        new()
        {
            {
                v => PureQLMath.Truncate(v.Decimal, v.Integer),
                $"(object)((v.Decimal - (v.Decimal % {Unit("v.Integer", 28)})) / 1m)"
            },
            {
                v => PureQLMath.Truncate(v.Integer, Bound.Digits + v.Other2),
                "(object)(long)((decimal)v.Integer - ((decimal)v.Integer % "
                    + Unit("(FunctionEdgeTests.Bound.Digits + v.Other2)", 0)
                    + "))"
            },
            {
                v => PureQLMath.Round(v.Integer, v.Other2, MidpointRounding.ToEven),
                "(object)(long)(Math.Round(((decimal)v.Integer * "
                    + Scale("v.Other2", 0)
                    + "), 0, MidpointRounding.ToEven) * "
                    + Unit("v.Other2", 0)
                    + ")"
            },
            {
                v =>
                    PureQLMath.Round(v.Decimal, v.Integer, MidpointRounding.AwayFromZero),
                "(object)((Math.Round((v.Decimal * "
                    + Scale("v.Integer", 28)
                    + "), 0, MidpointRounding.AwayFromZero) * "
                    + Unit("v.Integer", 28)
                    + ") / 1m)"
            },
            {
                v =>
                    Math.Round(
                        v.Decimal,
                        (int)Math.Min(v.Integer, 28L),
                        MidpointRounding.ToEven
                    ),
                "(object)((Math.Round((v.Decimal * "
                    + Large("(long)(int)Math.Min(v.Integer, 28L)")
                    + "), 0, MidpointRounding.ToEven) * "
                    + Small("(long)(int)Math.Min(v.Integer, 28L)")
                    + ") / 1m)"
            },
            { v => (decimal)Math.Pow(10, -v.Integer), $"(object){Large("-v.Integer")}" },
        };

    [Theory]
    [MemberData(nameof(OfARow))]
    public void DigitsOfARowScaleByTheProductOfThePowersOfTheirBits(
        Expression<Func<Values, object>> call,
        string shape
    )
    {
        Assert.Equal(shape, TreeText.Of(Rewriter.Rewritten(call.Body)));
    }

    // The power of ten the interpreter scales a decimal by, of a digits
    // parameter: .NET's and PostgreSQL's Pow are doubles, which have no 10^23.
    [Fact]
    public void PowerOfTenOfAValueIsExact()
    {
        Expression<Func<decimal>> power = () => (decimal)Math.Pow(10, Bound.Digits + 21L);

        Assert.Equal(
            "100000000000000000000000m",
            TreeText.Of(Rewriter.Rewritten(power.Body))
        );
    }

    public static TheoryData<Expression<Func<Values, object>>> OtherPowers =>
        [
            v => (decimal)Math.Pow(2, v.Integer),
            v => (decimal)Math.Pow(v.Other2, v.Integer),
            v => (decimal)Math.Pow(10, -(double)v.Integer),
            v => (decimal)Math.Pow(10, (int)v.Integer),
            v => (decimal)Math.Pow(10, 0.5),
            v => (decimal)Math.Pow(10, -Bound.Digits),
            v => (decimal)Math.Pow(10, Bound.Digits * 15L),
            v => (decimal)Math.Pow(10, Bound.Missing!.Value),
            v => (decimal)Math.Sqrt(v.Integer),
            v => (long)Math.Pow(10, v.Integer),
        ];

    // Another base or exponent is no power of ten of digits, and one outside
    // 0 to 28, or without a value, is read by no row.
    [Theory]
    [MemberData(nameof(OtherPowers))]
    public void PowerThatIsNotOfTheDigitsIsKept(Expression<Func<Values, object>> call)
    {
        Assert.Equal(TreeText.Of(call.Body), TreeText.Of(Rewriter.Rewritten(call.Body)));
    }

    // 10^digits and 10^-digits, for digits up to the most a value has.
    private static string Scale(string digits, int most)
    {
        string bounded = $"Math.Clamp({digits}, -29L, {most}L)";
        return $"(({bounded} < 0L) ? {Small("-" + bounded)} : {Large(bounded)})";
    }

    private static string Unit(string digits, int most)
    {
        string bounded = $"Math.Clamp({digits}, -29L, {most}L)";
        return $"(({bounded} < 0L) ? {Large("-" + bounded)} : {Small(bounded)})";
    }

    private static string Large(string exponent)
    {
        return Product(exponent, "10", "100", "10000", "100000000", "10000000000000000");
    }

    private static string Small(string exponent)
    {
        return Product(
            exponent,
            "0.1",
            "0.01",
            "0.0001",
            "0.00000001",
            "0.0000000000000001"
        );
    }

    private static string Product(string exponent, params string[] powers)
    {
        return powers
            .Select(
                (power, bit) => $"((({exponent} & {1 << bit}L) == 0L) ? 1m : {power}m)"
            )
            .Aggregate((left, right) => $"({left} * {right})");
    }

    public static TheoryData<Expression<Func<Values, object>>> Kept =>
        [
            v => PureQLMath.Round(v.Integer, 3L, MidpointRounding.ToZero),
            v => PureQLMath.Round(v.Decimal, 30L, MidpointRounding.ToPositiveInfinity),
            v => PureQLMath.Round(v.Integer, -1L, MidpointRounding.ToNegativeInfinity),
            v => PureQLMath.Round(v.Integer, v.Other2, MidpointRounding.ToZero),
            v => Math.Round(v.Decimal, (int)v.Integer, MidpointRounding.ToZero),
            v => Math.Round(v.Decimal, v.Text.Length, MidpointRounding.AwayFromZero),
        ];

    [Theory]
    [MemberData(nameof(Kept))]
    public void FunctionAtAnEdgePostgreSqlComputesOtherwiseIsKept(
        Expression<Func<Values, object>> call
    )
    {
        Assert.Equal(TreeText.Of(call.Body), TreeText.Of(Rewriter.Rewritten(call.Body)));
    }

    public static TheoryData<Expression<Func<Values, object>>> NullDigits =>
        [
            v =>
                PureQLMath.Round(
                    v.Integer,
                    Bound.Missing!.Value,
                    MidpointRounding.ToEven
                ),
            v => PureQLMath.Truncate(v.Integer, Bound.Missing!.Value),
            v => PureQLMath.Truncate(v.Decimal, Bound.Missing!.Value),
        ];

    // Digits that are closed but have no value (the interpreter reads a null
    // parameter as @digits.Value under a null check): the rule has no value
    // to choose its shape by, and the call is kept, as for any digits the
    // rule cannot take.
    [Theory]
    [MemberData(nameof(NullDigits))]
    public void DigitsWithoutAValueAreKept(Expression<Func<Values, object>> call)
    {
        Assert.Equal(TreeText.Of(call.Body), TreeText.Of(Rewriter.Rewritten(call.Body)));
    }

    public sealed record Values(
        string Text,
        string Other,
        long Integer,
        long Other2,
        decimal Decimal,
        decimal Decimal2,
        Guid Uuid,
        DateOnly Date,
        TimeOnly Time,
        DateTime Instant
    );

    private sealed class Holder
    {
        public long Digits { get; init; }

        public long? Missing { get; init; }
    }
}
