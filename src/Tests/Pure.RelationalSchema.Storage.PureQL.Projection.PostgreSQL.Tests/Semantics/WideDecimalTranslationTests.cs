using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using PureQL.CSharp.Model;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// Decimals whose value PostgreSQL holds with all of their 28 digits: read from a
// text, or written to one. Needs Docker.
public sealed class WideDecimalTranslationTests(ConversionDatabase database)
    : IClassFixture<ConversionDatabase>
{
    private readonly ConversionDatabase _database = database;

    private static string Id { get; } = Field("id");

    private static string Third { get; } = Arithmetic("divide", Id, Integer("3"));

    // The text of a decimal reads its operand several times, and asDecimal its
    // text again for every rule of its spelling: a text of a decimal read from a
    // text would be read thousands of times, which took PostgreSQL longer than
    // the timeout of a command.
    [Fact]
    public void TextOverATextOfADecimalRunsInMemory()
    {
        string half = Arithmetic("add", Id, Dec("0.5"));
        string product = Arithmetic("multiply", half, Third);
        string[] values =
        [
            Text(Aggregate("average", Parsed(Third))),
            Text(Aggregate("average", Parsed(half))),
            Text(Aggregate("sum", Parsed(product))),
        ];

        foreach (string value in values)
        {
            _ = Translation.Refused(_database, Grouped(value));
        }

        _ = Translation.Refused(_database, Valued(Text(Parsed(Parsed(Third)))));
    }

    [Fact]
    public void TextOverATextOfAnIntegerIsTranslated()
    {
        _ = Translation.Translated(_database, Valued(Text(Parsed(Id))));
    }

    // A decimal read from the text of a value.
    private static string Parsed(string value)
    {
        return Unary("asDecimal", "decimal", Text(value));
    }

    private static string Aggregate(string name, string selector, string over = "")
    {
        string window = over.Length == 0 ? "" : $$""", "over": {{over}}""";
        return $$"""{"operator": "{{name}}", "type": {{Type("decimal")}}, "selector": {{selector}}{{window}} }""";
    }

    // A value of each group of grp.
    private static PureQLQuery Grouped(string value)
    {
        return Grouped("t.readings", Field("grp"), value, Type("string", true));
    }

    // A value of each group of the rows of an entity.
    private static PureQLQuery Grouped(
        string entity,
        string key,
        string value,
        string? type = null
    )
    {
        return Query(
            $$"""
            {
              "from": {"entity": "{{entity}}"},
              "groupBy": [{"alias": "g", "expression": {{key}} }],
              "select": [
                {"alias": "g", "expression": {"key": "g", "type": {{type
                ?? Type("integer")}} } },
                {"alias": "value", "expression": {{value}} }
              ],
              "orderBy": [{"column": "g"}]
            }
            """
        );
    }

    private static string Text(string value)
    {
        return Unary("asString", "string", value);
    }

    private static string Unary(string name, string type, string value)
    {
        return $$"""{"operator": "{{name}}", "type": {{Type(type)}}, "operand": {{value}} }""";
    }

    private static string Integer(string value)
    {
        return Literal("integer", value);
    }

    private static string Dec(string value)
    {
        return Literal("decimal", "\"" + value + "\"");
    }

    private static string Arithmetic(string name, params string[] values)
    {
        return $$"""{"operator": "{{name}}", "type": {{Type("decimal")}}, "values": [{{string.Join(", ", values)}}]}""";
    }
}
