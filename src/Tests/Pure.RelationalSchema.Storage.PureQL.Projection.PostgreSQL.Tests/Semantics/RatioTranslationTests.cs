using System.Linq.Expressions;
using System.Numerics;
using Linq.Expressions.Translation.PostgreSql;
using Npgsql;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// One division of two exact numerics (Ratio), computed by PostgreSQL over
// rows of a VALUES list, against the specification's rounding computed here
// in big integers: half away from zero, once, to the most decimal places
// that fit 28 digits. A row is (a, b, c, d), the quotient (a b + c) / d.
// Needs Docker.
public sealed class RatioTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private const int Rows = 1_000;

    private const decimal Smallest = 0.0000000000000000000000000001m;

    private static readonly BigInteger Limit = BigInteger.Pow(10, 28);

    private readonly PostgreSqlDatabase _database = database;

    // Quotients at a bound between two decimals, half a unit of their last
    // place, and the least a dividend can be off it to both sides, with every
    // number of digits before the point and both signs.
    [Fact]
    public void QuotientAtABoundIsRoundedOnce()
    {
        Random random = new(28);
        List<(decimal A, decimal B, decimal C, decimal D)> rows = [];

        for (int digits = 0; digits < 28; digits++)
        {
            foreach (decimal divisor in (decimal[])[1m, 3m, 0.7m, 20m, 60m, 123456.789m])
            {
                // Half a unit of the last place, times the divisor.
                decimal half = Scaled(0.5m * divisor, 28 - digits);

                foreach (BigInteger mantissa in Mantissas(random))
                {
                    decimal halves = (decimal)((2 * mantissa) + 1);

                    foreach (decimal off in (decimal[])[-Smallest, 0m, Smallest])
                    {
                        rows.Add((halves, half, off, divisor));
                        rows.Add((-halves, half, off, divisor));
                    }
                }
            }
        }

        AssertRoundedOnce([.. rows.Where(row => row.B != 0m)]);
    }

    [Fact]
    public void QuotientOfRandomSidesIsRoundedOnce()
    {
        Random random = new(29);

        AssertRoundedOnce([
            .. Enumerable
                .Range(0, Rows)
                .Select(_ =>
                    (
                        Decimal(random),
                        Decimal(random) / 1_000_000_000_000_000m,
                        Decimal(random),
                        Math.Max(Smallest, Math.Abs(Decimal(random)))
                    )
                ),
        ]);
    }

    // Quotients just below 1.2345678901234567890123456785, whose 29th digit
    // is a 4 that nines follow, with the point after each digit: the division
    // of a tree, rounded to the 29 digits of a System.Decimal, goes up to
    // ...85, and the interpreter's 28 digits of that go up again.
    [Fact]
    public void QuotientTwoRoundingsTakeUpIsRoundedDown()
    {
        List<(decimal, decimal, decimal, decimal)> rows =
        [
            .. Enumerable
                .Range(1, 26)
                .SelectMany(digits =>
                    new[] { 1m, -1m }.Select(sign =>
                        (
                            sign * 12345678901234567890123456785m,
                            Scaled(3m, 29 - digits),
                            -sign * Smallest,
                            3m
                        )
                    )
                ),
        ];

        AssertRoundedOnce(rows);
        Assert.All(
            rows.Zip(Computed(rows, Expression.Divide)),
            pair => Assert.NotEqual(Rounded(pair.First), Twice(pair.Second))
        );
    }

    [Theory]
    [InlineData("9999999999999999999999999999")]
    [InlineData("-9999999999999999999999999999")]
    public void QuotientJustBelowTheLimitIsAValue(string value)
    {
        decimal whole = decimal.Parse(
            value,
            System.Globalization.CultureInfo.InvariantCulture
        );

        AssertRoundedOnce(
            [
                (whole, 1m, 0m, 1m),
                (whole, 1m, Math.Sign(whole) * 0.4999999999999999999999999999m, 1m),
            ],
            Bounded
        );
    }

    // 10^28 - 1/2 rounds to 10^28, which no decimal of the specification is.
    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void QuotientOfTheLimitFails(int sign)
    {
        foreach (decimal rest in (decimal[])[0.5m, 1m, 1_000_000m, 1e28m])
        {
            PostgresException failure = Assert.Throws<PostgresException>(() =>
                Computed(
                    [
                        (sign * 9999999999999999999999999999m, 1m, sign * rest, 1m),
                        (1m, 1m, 1m, 1m),
                    ],
                    Bounded
                )
            );

            Assert.Equal(PostgresErrorCodes.NumericValueOutOfRange, failure.SqlState);
        }
    }

    private static Expression Once(Expression dividend, Expression divisor)
    {
        return Ratio.Of(dividend, divisor, 1);
    }

    private static Expression Bounded(Expression dividend, Expression divisor)
    {
        return Ratio.Bounded(dividend, divisor, 1);
    }

    // A decimal read from the store as the interpreter rounds it.
    private static decimal? Twice(decimal value)
    {
        return Rounded((value, 1m, 0m, 1m));
    }

    private void AssertRoundedOnce(
        IReadOnlyList<(decimal, decimal, decimal, decimal)> rows,
        Func<Expression, Expression, Expression>? quotient = null
    )
    {
        List<(decimal A, decimal B, decimal C, decimal D)> held =
        [
            .. rows.Where(row => Rounded(row) is not null),
        ];

        Assert.NotEmpty(held);
        Assert.Equal(
            held.Select(row => Rounded(row)!.Value),
            Computed(held, quotient ?? Once)
        );
    }

    private IReadOnlyList<decimal> Computed(
        List<(decimal A, decimal B, decimal C, decimal D)> rows,
        Func<Expression, Expression, Expression> quotient
    )
    {
        ParameterExpression row = Expression.Parameter(
            typeof((decimal, decimal, decimal, decimal)),
            "row"
        );
        Expression dividend = Expression.Add(
            Expression.Multiply(
                Expression.Field(row, "Item1"),
                Expression.Field(row, "Item2")
            ),
            Expression.Field(row, "Item3")
        );
        Expression divisor = Expression.Field(row, "Item4");
        IQueryable<decimal> query = rows.AsQueryable()
            .Select(
                Expression.Lambda<Func<(decimal, decimal, decimal, decimal), decimal>>(
                    quotient(dividend, divisor),
                    row
                )
            );

        return _database.Decimals(new PostgreSqlQuery(query.Expression).TextValue);
    }

    // The specification's quotient, or null where it fails: the mantissa with
    // the most places that is below 10^28.
    private static decimal? Rounded((decimal A, decimal B, decimal C, decimal D) row)
    {
        BigInteger dividend = (Units(row.A) * Units(row.B)) + (Units(row.C) * Limit);
        BigInteger divisor = Units(row.D) * Limit;

        for (int places = 28; places >= 0; places--)
        {
            BigInteger mantissa =
                ((2 * BigInteger.Abs(dividend) * BigInteger.Pow(10, places)) + divisor)
                / (2 * divisor);

            if (mantissa < Limit)
            {
                return (decimal)(dividend.Sign * mantissa) * Scaled(1m, places);
            }
        }

        return null;
    }

    // A decimal in units of 10^-28.
    private static BigInteger Units(decimal value)
    {
        int[] bits = decimal.GetBits(value);
        BigInteger mantissa =
            ((BigInteger)(uint)bits[2] << 64)
            | ((BigInteger)(uint)bits[1] << 32)
            | (uint)bits[0];

        return (bits[3] < 0 ? -mantissa : mantissa)
            * BigInteger.Pow(10, 28 - ((bits[3] >> 16) & 0xFF));
    }

    // value x 10^-places, or 0 where no decimal holds it.
    private static decimal Scaled(decimal value, int places)
    {
        // Divided by one of 28 places, a decimal loses its trailing zeros.
        int[] bits = decimal.GetBits(value / 1.0000000000000000000000000000m);
        int scale = ((bits[3] >> 16) & 0xFF) + places;

        return scale > 28
            ? 0m
            : new decimal(bits[0], bits[1], bits[2], bits[3] < 0, (byte)scale);
    }

    private static IEnumerable<BigInteger> Mantissas(Random random)
    {
        BigInteger least = BigInteger.Pow(10, 27);

        yield return least;
        yield return Limit - 1;
        yield return Limit - 2;
        yield return BigInteger.Parse("7922816251426433759354395033");
        yield return BigInteger.Parse("7922816251426433759354395034");

        for (int index = 0; index < 3; index++)
        {
            yield return least
                + (
                    (BigInteger)random.NextInt64()
                    * random.NextInt64(1_000_000_000)
                    % (Limit - least)
                );
        }
    }

    // A decimal of any number of digits and places.
    private static decimal Decimal(Random random)
    {
        BigInteger mantissa =
            (BigInteger)random.NextInt64()
            * random.NextInt64(1_000_000_000)
            % BigInteger.Pow(10, random.Next(1, 29));

        return Scaled((decimal)mantissa, random.Next(0, 29))
            * (random.Next(2) == 0 ? 1 : -1);
    }
}
