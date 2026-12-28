using System.Globalization;
using Pure.RelationalSchema.ColumnType;
using Pure.RelationalSchema.Storage.Abstractions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

// Pairs of decimals of up to 28 digits, entity a.amounts, as their literals
// (a double precision column holds 17 digits): pairs whose sum, difference,
// product or quotient has more digits than a decimal, is a midpoint or stands
// next to one, and small numbers with repeating quotients. Every operation of
// a pair and a second one with its right operand stay below 10^28.
internal static class Amounts
{
    private const string Smallest = "0.0000000000000000000000000001";

    private static readonly (string Left, string Right)[] Edges =
    [
        ("0", "5"),
        ("1", "3"),
        ("2", "3"),
        ("10", "3"),
        ("-1", "7"),
        ("100", "-7"),
        ("5", "536870912"),
        ("7", "536870912"),
        ("15", "268435456"),
        ("1.5", "-0.5"),
        ("1", "4999999999999999999999999999"),
        (Smallest, "2"),
        ("-" + Smallest, "2"),
        (Smallest, "3"),
        (Smallest, "0.5"),
        ("4999999999999999999999999999", "1.000000000000000000000000001"),
        ("0.9999999999999999999999999999", "0.9999999999999999999999999999"),
        ("9.999999999999999999999999999", "0.9999999999999999999999999999"),
        ("9.999999999999999999999999999", "1.000000000000000000000000001"),
        ("99999999999999.99999999999999", "0.00000000000005"),
        ("-99999999999999.99999999999999", "0.00000000000005"),
        ("1000000000000000000000000000", "0.5"),
        ("999999999999999999999999999.9", "0.15"),
        ("999999999999999999999999999.9", "0.25"),
    ];

    public static IStoredSchemaDataSet Dataset { get; } =
        new InlineTable(
            "a",
            "amounts",
            ("id", new LongColumnType()),
            ("left", new StringColumnType()),
            ("right", new StringColumnType())
        ).With([
            .. Edges
                .Concat(Generated())
                .Select((pair, index) => new[] { $"{index}", pair.Left, pair.Right }),
        ]);

    private static IEnumerable<(string Left, string Right)> Generated()
    {
        Random random = new(7);

        for (int index = 0; index < 1000; index++)
        {
            yield return (Digits(random), Digits(random));
            yield return (
                Written(random.Next(-1000000, 1000000) / 100m),
                Written(random.Next(1, 100000))
            );
        }
    }

    // A number of up to 28 digits, of magnitude 0.1 to 2 * 10^13, its fraction of
    // nines, zeros or any digits.
    private static string Digits(Random random)
    {
        int whole = random.Next(-1, 14);
        int fraction = random.Next(0, 27 - whole);
        int kind = random.Next(0, 3);
        string text =
            (whole < 0 ? "0.1" : "1")
            + string.Concat(
                Enumerable.Range(0, int.Max(whole, 0)).Select(_ => random.Next(0, 10))
            )
            + (whole < 0 ? "" : ".")
            + string.Concat(
                Enumerable
                    .Range(0, fraction)
                    .Select(_ =>
                        kind == 0 ? 9
                        : kind == 1 ? 0
                        : random.Next(0, 10)
                    )
            )
            + "1";
        decimal value = decimal.Parse(text, CultureInfo.InvariantCulture);

        return Written(random.Next(0, 2) == 0 ? value : -value);
    }

    private static string Written(decimal value)
    {
        return PureQLConversions.AsString(value);
    }
}
