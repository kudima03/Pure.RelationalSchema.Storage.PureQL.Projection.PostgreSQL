using Pure.RelationalSchema.ColumnType;
using Pure.RelationalSchema.Storage.Abstractions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

// Doubles with more decimal places than a decimal has, entity d.doubles, which
// the reading of their cells rounds: at a midpoint of the 28th place, next to
// one, and below it; and singles with as many.
internal static class SmallDoubles
{
    public static IStoredSchemaDataSet Dataset { get; } =
        new InlineTable(
            "d",
            "doubles",
            ("id", new LongColumnType()),
            ("value", new DoubleColumnType()),
            ("single", new FloatColumnType())
        ).With(
            ["1", "0.00000000000000000000000000015", "0.00000000000000000000000000015"],
            ["2", "0.00000000000000000000000000025", "0.00000000000000000000000000025"],
            ["3", "-0.00000000000000000000000000025", "-0.00000000000000000000000000025"],
            ["4", "0.00000000000000000000000000005", "0.00000000000000000000000000005"],
            ["5", "0.000000000000000000000000000049", "0.000000000000000000000000000049"],
            ["6", "0.0000000000000012345678901234565", "0.000000000000001234567"],
            ["7", "0.0000000000000012345678901234575", "-0.0000000000012345"],
            ["8", "-0.0000000000012345678901234567", "0"],
            ["9", "0.000000000000000000000000000001", "0.000000000000000000000000000001"],
            ["10", "123456789012.1234", "1234.125"]
        );
}
