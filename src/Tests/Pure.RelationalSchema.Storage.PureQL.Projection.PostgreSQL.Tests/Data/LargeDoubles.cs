using System.Globalization;
using Pure.RelationalSchema.ColumnType;
using Pure.RelationalSchema.Storage.Abstractions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

// The doubles and the singles whose shortest text .NET and PostgreSQL may write
// otherwise, entity l.doubles, a pair in each row, each cell the text .NET writes: every
// power of two up to the last a decimal holds and its neighbours, numbers of few
// digits, integers of every size, both signs, a zero of each and the least ones; and
// those a decimal does not hold, entity b.doubles.
internal static class LargeDoubles
{
    private const int Randoms = 3000;

    public static IStoredSchemaDataSet Dataset { get; } =
        Table("l").With([.. Rows(Doubles(), Singles())]);

    public static IReadOnlyList<string> Beyond { get; } =
    [
        "7.9228162514264338E+28",
        "-7.9228162514264338E+28",
        "1.7976931348623157E+308",
        "NaN",
        "Infinity",
        "-Infinity",
    ];

    public static IStoredSchemaDataSet BeyondDataset { get; } =
        Table("b")
            .With([
                .. Beyond.Select(
                    (text, index) =>
                        (string[])
                            [
                                $"{index}",
                                text,
                                text.StartsWith("1.79", StringComparison.Ordinal)
                                    ? "3.4028235E+38"
                                    : text.Replace("7.9228162514264338", "7.9228163"),
                            ]
                ),
            ]);

    private static InlineTable Table(string schema)
    {
        return new InlineTable(
            schema,
            "doubles",
            ("id", new LongColumnType()),
            ("value", new DoubleColumnType()),
            ("single", new FloatColumnType())
        );
    }

    private static IEnumerable<string[]> Rows(
        IReadOnlyList<double> doubles,
        IReadOnlyList<float> singles
    )
    {
        return Enumerable
            .Range(0, Math.Max(doubles.Count, singles.Count))
            .Select(index =>
                (string[])
                    [
                        $"{index}",
                        Text(doubles[index % doubles.Count]),
                        Text(singles[index % singles.Count]),
                    ]
            );
    }

    private static string Text(IFormattable number)
    {
        return number.ToString(null, CultureInfo.InvariantCulture);
    }

    private static IReadOnlyList<double> Doubles()
    {
        Random random = new(1);
        IEnumerable<double> numbers =
        [
            -4.262035726225952E+18,
            3.765368540196386E+16,
            double.Epsilon,
            .. Enumerable
                .Range(-20, 116)
                .Select(power => Math.ScaleB(1, power))
                .SelectMany(power =>
                    (double[])
                        [
                            Math.BitDecrement(Math.BitDecrement(power)),
                            Math.BitDecrement(power),
                            power,
                            Math.BitIncrement(power),
                            Math.BitIncrement(Math.BitIncrement(power)),
                        ]
                ),
            .. Enumerable
                .Range(0, Randoms)
                .Select(_ => Math.ScaleB(1 + random.NextDouble(), random.Next(50, 96))),
            .. Enumerable
                .Range(0, Randoms)
                .Select(_ =>
                    random.NextInt64(1, (long)Math.Pow(10, random.Next(1, 17)))
                    * Math.Pow(10, random.Next(1, 12))
                ),
        ];

        return [0d, -0d, .. numbers.SelectMany(number => (double[])[number, -number])];
    }

    private static IReadOnlyList<float> Singles()
    {
        Random random = new(2);
        IEnumerable<float> numbers =
        [
            float.Epsilon,
            .. Enumerable
                .Range(-20, 116)
                .Select(power => MathF.ScaleB(1, power))
                .SelectMany(power =>
                    (float[])
                        [
                            MathF.BitDecrement(MathF.BitDecrement(power)),
                            MathF.BitDecrement(power),
                            power,
                            MathF.BitIncrement(power),
                            MathF.BitIncrement(MathF.BitIncrement(power)),
                        ]
                ),
            .. Enumerable
                .Range(0, Randoms)
                .Select(_ => MathF.ScaleB(1 + random.NextSingle(), random.Next(22, 96))),
            .. Enumerable
                .Range(0, Randoms)
                .Select(_ =>
                    (float)(
                        random.NextInt64(1, (long)Math.Pow(10, random.Next(1, 9)))
                        * Math.Pow(10, random.Next(1, 12))
                    )
                ),
        ];

        return [0f, -0f, .. numbers.SelectMany(number => (float[])[number, -number])];
    }
}
