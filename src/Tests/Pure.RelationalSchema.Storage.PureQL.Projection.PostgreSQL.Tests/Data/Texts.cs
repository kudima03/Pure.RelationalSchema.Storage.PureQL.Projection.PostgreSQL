using Pure.RelationalSchema.ColumnType;
using Pure.RelationalSchema.Storage.Abstractions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

// Texts that are the literal of a type, and texts that are not by one
// character, entity t.texts: every literal of Literals with each of its
// characters removed, doubled and replaced by each character a literal of some
// type holds or a cast of PostgreSQL reads.
internal static class Texts
{
    private const string Replacements = "0123569-+.:TZeaAf _x";

    // The literals of each type at the edges of its range, and texts beyond
    // them or in another spelling.
    private static readonly string[] Literals =
    [
        "0",
        "-1",
        "10",
        "9223372036854775807",
        "9223372036854775808",
        "-9223372036854775808",
        "-9223372036854775809",
        "999999999999999999",
        "1000000000000000000",
        "10000000000000000000",
        "-99999999999999999999",
        "00000000000000000001",
        "0.5",
        "-0.5",
        "-10.25",
        "100.001",
        "9999999999999999999999999999",
        "-9999999999999999999999999999",
        "10000000000000000000000000000",
        "0.0000000000000000000000000001",
        "-0.9999999999999999999999999999",
        "0.00000000000000000000000000001",
        "9.999999999999999999999999999",
        "9.9999999999999999999999999999",
        "true",
        "false",
        "0001-01-01",
        "0000-12-31",
        "9999-12-31",
        "2024-02-29",
        "2023-02-29",
        "2000-02-29",
        "1900-02-29",
        "2024-02-30",
        "2024-04-31",
        "2024-06-31",
        "2024-09-31",
        "2024-11-31",
        "2024-10-31",
        "2024-01-32",
        "2024-13-01",
        "2024-00-10",
        "2024-10-00",
        "00:00:00",
        "23:59:59",
        "24:00:00",
        "12:60:00",
        "12:00:60",
        "18:30:00.125",
        "18:30:00.000001",
        "18:30:00.999999",
        "18:30:00.9999999",
        "18:30:00.120",
        "2024-01-31T18:30:00Z",
        "0001-01-01T00:00:00Z",
        "9999-12-31T23:59:59.999999Z",
        "2024-02-30T18:30:00Z",
        "2024-01-31T18:30:00.125Z",
        "2024-01-31T24:00:00Z",
        "2024-01-31T18:30:00+00:00",
        "2024-01-31 18:30:00",
        "0a1b2c3d-4e5f-6071-8293-a4b5c6d7e8f9",
        "0A1B2C3D-4E5F-6071-8293-A4B5C6D7E8F9",
        "00000000-0000-0000-0000-000000000000",
        "{0a1b2c3d-4e5f-6071-8293-a4b5c6d7e8f9}",
        "0a1b2c3d4e5f60718293a4b5c6d7e8f9",
        "0a1b2c3d4e5f-6071-8293-a4b5-c6d7e8f9",
        "infinity",
        "now",
        "NaN",
        "January 8, 1999",
        "t",
        "yes",
        "1_000",
        "0x1A",
        "1e3",
        "٣",
        "१२",
        "😀",
        "1\n",
        "\t1",
        "not a literal",
    ];

    public static IReadOnlyList<string> All { get; } =
    [.. Literals.Concat(Literals.SelectMany(Changed)).Distinct()];

    public static IStoredSchemaDataSet Dataset { get; } =
        new InlineTable(
            "t",
            "texts",
            ("id", new LongColumnType()),
            ("text", new StringColumnType())
        ).With([.. All.Select((text, index) => new[] { $"{index}", text })]);

    private static IEnumerable<string> Changed(string literal)
    {
        return Enumerable
            .Range(0, literal.Length)
            .SelectMany(index =>
                Replacements
                    .Select(letter => literal[..index] + letter + literal[(index + 1)..])
                    .Append(literal[..index] + literal[(index + 1)..])
                    .Append(literal[..index] + literal[index] + literal[index..])
            )
            .Where(text => !text.Any(char.IsSurrogate) || text == literal);
    }
}
