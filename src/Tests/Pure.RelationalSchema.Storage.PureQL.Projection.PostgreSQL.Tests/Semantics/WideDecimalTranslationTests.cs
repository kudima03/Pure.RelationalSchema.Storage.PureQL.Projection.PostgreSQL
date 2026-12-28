using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using PureQL.CSharp.Model;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// Arithmetic over decimals PostgreSQL holds with all of their 28 digits, a
// ratio of a ranking function, a decimal read from a text and a statistic: a
// sum, a difference or a product of them has more digits than a decimal is read
// with, so it is rounded in the statement, or the query runs in memory. Needs
// Docker.
public sealed class WideDecimalTranslationTests(ConversionDatabase database)
    : IClassFixture<ConversionDatabase>
{
    private readonly ConversionDatabase _database = database;

    private static string Id { get; } = Field("id");

    private static string Third { get; } = Arithmetic("divide", Id, Integer("3"));

    // percentRank is k / 10 and cumulativeDistribution k / 11 over all rows, both
    // of more digits in the partitions of grp.
    public static TheoryData<string> Ratios =>
        [
            Ratio("percentRank", "id"),
            Ratio("percentRank", "grp"),
            Ratio("cumulativeDistribution", "id"),
            Ratio("cumulativeDistribution", "amount"),
            $$"""{"operator": "percentRank", "type": {{Type("decimal")}}, "over": {"partitionBy": [{{Field("grp")}}], "orderBy": [{"expression": {{Id}} }]} }""",
        ];

    [Theory]
    [MemberData(nameof(Ratios))]
    public void ArithmeticOverARatioIsRounded(string ratio)
    {
        string[] values =
        [
            ratio,
            Text(ratio),
            Arithmetic("add", Dec("100"), ratio),
            Arithmetic("subtract", Dec("100"), ratio),
            Arithmetic("multiply", ratio, Dec("100")),
            Arithmetic("multiply", ratio, Dec("0.7")),
            Arithmetic("multiply", ratio, ratio),
            Arithmetic("add", ratio, Id),
            Arithmetic("add", ratio, Third),
        ];

        foreach (string value in values)
        {
            _ = Translation.Translated(_database, Valued(value));
        }
    }

    [Theory]
    [MemberData(nameof(Ratios))]
    public void ArithmeticOverARatioOfASubqueryIsRounded(string ratio)
    {
        string inner = Inner("value");

        _ = Translation.Translated(
            _database,
            Over(ratio, Arithmetic("add", Dec("100"), inner))
        );
        _ = Translation.Translated(
            _database,
            Over(ratio, Arithmetic("multiply", inner, inner))
        );
    }

    // So many operations repeat the ratio too often.
    [Fact]
    public void LongArithmeticOverARatioRunsInMemory()
    {
        string ratio = Ratio("percentRank", "id");

        _ = Translation.Refused(
            _database,
            Valued(
                Arithmetic(
                    "add",
                    [ratio, .. Enumerable.Repeat(Arithmetic("add", Id, Dec("0.1")), 7)]
                )
            )
        );
    }

    private static string Ratio(string name, string key)
    {
        return $$"""{"operator": "{{name}}", "type": {{Type("decimal")}}, "over": {"orderBy": [{"expression": {{Field(key)}} }]} }""";
    }

    private static string Few { get; } =
        $$"""{"orderBy": [{"expression": {{Id}} }], "frame": {"preceding": 4} }""";

    // Decimals of up to 28 digits read from a text (Amounts), of different
    // places in every row, and a statistic of the readings.
    [Theory]
    [InlineData("add")]
    [InlineData("subtract")]
    [InlineData("multiply")]
    public void ArithmeticOverDecimalsOfTextsIsRounded(string operation)
    {
        _ = Translation.Translated(
            _database,
            OfAmounts(Arithmetic(operation, Amount("left"), Amount("right")))
        );
        _ = Translation.Translated(
            _database,
            OfAmounts(
                Arithmetic(
                    operation,
                    Arithmetic("subtract", Amount("left"), Dec("0.1")),
                    Amount("right")
                )
            )
        );
    }

    [Fact]
    public void SumOfDecimalsOfTextsIsRounded()
    {
        string group = Operands("modulo", AmountId, Integer("97"));
        string partition = $$"""{"partitionBy": [{{group}}]}""";
        string frame =
            $$"""{"partitionBy": [{{group}}], "orderBy": [{"expression": {{AmountId}} }], "frame": {"preceding": 3} }""";
        string sum = Aggregate("sum", Amount("left"));

        foreach (string window in new[] { partition, frame })
        {
            string over = Aggregate("sum", Amount("left"), window);
            _ = Translation.Translated(_database, OfAmounts(over));
            _ = Translation.Translated(
                _database,
                OfAmounts(Arithmetic("multiply", over, Dec("0.7")))
            );
        }

        _ = Translation.Translated(_database, Grouped("a.amounts", group, sum));
        _ = Translation.Translated(
            _database,
            Grouped("a.amounts", group, Arithmetic("subtract", sum, Dec("0.1")))
        );
        _ = Translation.Translated(
            _database,
            Query(
                $$"""
                {
                  "from": {"entity": "a.amounts"},
                  "where": {{Operands("lessThan", AmountId, Integer("15"), "boolean")}},
                  "aggregate": [{"alias": "value", "expression": {{sum}} }]
                }
                """
            )
        );
    }

    [Theory]
    [InlineData("variancePopulation")]
    [InlineData("covariancePopulation")]
    public void ArithmeticOverAStatisticIsRounded(string statistic)
    {
        string selector = Arithmetic("multiply", Id, Dec("1.1"));
        string value =
            statistic == "variancePopulation"
                ? Aggregate(statistic, selector)
                : $$"""{"operator": "{{statistic}}", "type": {{Type("decimal")}}, "left": {{selector}}, "right": {{Id}} }""";

        foreach (string operand in new[] { Dec("100"), Aggregate("sum", selector) })
        {
            _ = Translation.Translated(
                _database,
                Grouped(Arithmetic("add", value, operand))
            );
            _ = Translation.Translated(
                _database,
                Grouped(Arithmetic("multiply", value, operand))
            );
        }
    }

    // The sum of the values a subquery computed, over its rows.
    [Fact]
    public void SumOfStatisticsOfASubqueryIsRounded()
    {
        string over =
            $$"""{"orderBy": [{"expression": {{Id}} }], "frame": {"preceding": 2} }""";
        string inner =
            $$"""{"orderBy": [{"expression": {{Inner("id")}} }], "frame": {"preceding": 3} }""";

        _ = Translation.Translated(
            _database,
            Over(
                Aggregate("variancePopulation", Id, over),
                Aggregate("sum", Inner("value"), inner)
            )
        );
    }

    // What repeats a text of a decimal too often to be rounded in a statement.
    [Fact]
    public void ArithmeticOverADecimalOfAWrittenTextRunsInMemory()
    {
        string value = Parsed(Third);

        _ = Translation.Refused(_database, Valued(Arithmetic("multiply", value, value)));
        _ = Translation.Refused(_database, Valued(Aggregate("sum", value, Few)));
        _ = Translation.Refused(_database, Grouped(Aggregate("sum", value)));
    }

    // The rows of a recursion come from the rows before them, so its columns are
    // not followed to what computes them.
    [Fact]
    public void ArithmeticOverARecursionOfTextsRunsInMemory()
    {
        string field =
            $$"""{"source": "walk", "field": "value", "type": {{Type("decimal")}} }""";
        string depth =
            $$"""{"source": "walk", "field": "depth", "type": {{Type("integer")}} }""";

        _ = Translation.Refused(
            _database,
            Query(
                $$"""
                {
                  "subqueries": [{"name": "walk", "recursive": {
                    "seed": {
                      "from": {"entity": "a.amounts"},
                      "where": {{Operands(
                    "lessThan",
                    AmountId,
                    Integer("10"),
                    "boolean"
                )}},
                      "select": [
                        {"alias": "depth", "expression": {{Integer("0")}} },
                        {"alias": "value", "expression": {{Amount("left")}} }
                      ]
                    },
                    "next": {
                      "from": {"subquery": "walk"},
                      "where": {{Operands("lessThan", depth, Integer("2"), "boolean")}},
                      "select": [
                        {"alias": "depth", "expression": {"operator": "add", "type": {{Type(
                    "integer"
                )}}, "values": [{{depth}}, {{Integer("1")}}]} },
                        {"alias": "value", "expression": {{Arithmetic(
                    "multiply",
                    field,
                    Dec("0.3333333333333333333333333333")
                )}} }
                      ]
                    },
                    "maxDepth": 3
                  } }],
                  "from": {"subquery": "walk"},
                  "select": [{"alias": "value", "expression": {{field}} }],
                  "orderBy": [{"expression": {{field}} }]
                }
                """
            )
        );
    }

    private static string AmountId { get; } =
        $$"""{"source": "a.amounts", "field": "id", "type": {{Type("integer")}} }""";

    private static string Amount(string field)
    {
        return Unary(
            "asDecimal",
            "decimal",
            $$"""{"source": "a.amounts", "field": "{{field}}", "type": {{Type("string")}} }"""
        );
    }

    private static string Operands(
        string name,
        string left,
        string right,
        string type = "integer"
    )
    {
        return $$"""{"operator": "{{name}}", "type": {{Type(type)}}, "left": {{left}}, "right": {{right}} }""";
    }

    private static PureQLQuery OfAmounts(string value)
    {
        return Query(
            $$"""
            {
              "from": {"entity": "a.amounts"},
              "select": [
                {"alias": "id", "expression": {{AmountId}} },
                {"alias": "value", "expression": {{value}} }
              ],
              "orderBy": [{"column": "id"}]
            }
            """
        );
    }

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

    // A column of the subquery s: its id and the value it computes.
    private static string Inner(string column)
    {
        return $$"""{"source": "s", "field": "{{column}}", "type": {{Type(column == "id" ? "integer" : "decimal")}} }""";
    }

    private static PureQLQuery Over(string inner, string outer)
    {
        return Query(
            $$"""
            {
              "subqueries": [{"name": "s", "query": {
                "from": {"entity": "t.readings"},
                "select": [
                  {"alias": "id", "expression": {{Id}} },
                  {"alias": "value", "expression": {{inner}} }
                ]
              } }],
              "from": {"subquery": "s"},
              "select": [
                {"alias": "id", "expression": {{Inner("id")}} },
                {"alias": "value", "expression": {{outer}} }
              ],
              "orderBy": [{"column": "id"}]
            }
            """
        );
    }
}
