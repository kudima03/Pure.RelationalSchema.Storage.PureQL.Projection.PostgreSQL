using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using PureQL.CSharp.Model;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// Sums, differences and products of decimals over the readings, inside a
// statement: the specification rounds a decimal result half away from zero to
// 28 digits at every step and fails a result of magnitude 10^28 or more, so a
// filter on such a result keeps the rows it keeps in memory, an overflowing
// result fails the query, and a selected result reads back as a decimal. The
// operands read the row (a value chosen by a condition on its id), so neither
// the interpreter nor the translator computes them beforehand. Needs Docker.
public sealed class DecimalArithmeticTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private const string Smallest = "0.0000000000000000000000000001";

    private const string Largest = "9999999999999999999999999999";

    private readonly PostgreSqlDatabase _database = database;

    // 10^-28 · 0.1 rounds to 0: every row is kept.
    [Fact]
    public void ProductRoundedToZeroIsZeroInAFilter()
    {
        IReadOnlyList<string> rows = Translation.Translated(
            _database,
            Filtered(
                Compare(
                    "equal",
                    Arithmetic("multiply", Dec(Smallest), Row("0.1")),
                    Dec("0")
                )
            )
        );

        Assert.Equal(11, rows.Count);
    }

    // 10^-28 · 0.1 + 10^-28 · 0.1 is 0 + 0 in the specification.
    [Fact]
    public void ProductRoundedToZeroIsNotAboveZeroInAFilter()
    {
        IReadOnlyList<string> rows = Translation.Translated(
            _database,
            Filtered(
                Compare(
                    "greaterThan",
                    Arithmetic("multiply", Dec(Smallest), Row("0.1")),
                    Dec("0")
                )
            )
        );

        _ = Assert.Single(rows);
    }

    // 10^-28 · 1 needs no rounding.
    [Fact]
    public void ExactProductIsKeptInAFilter()
    {
        IReadOnlyList<string> rows = Translation.Translated(
            _database,
            Filtered(
                Compare(
                    "equal",
                    Arithmetic("multiply", Dec(Smallest), Row("1")),
                    Dec(Smallest)
                )
            )
        );

        Assert.Equal(11, rows.Count);
    }

    // id + 10^-28 has 29 digits and rounds to id: every row is kept.
    [Fact]
    public void SumRoundedToTheIntegerEqualsTheIntegerInAFilter()
    {
        IReadOnlyList<string> rows = Translation.Translated(
            _database,
            Filtered(
                Compare(
                    "equal",
                    Arithmetic("add", Dec(Smallest), Field("id")),
                    Arithmetic("add", Dec("0"), Field("id"))
                )
            )
        );

        Assert.Equal(11, rows.Count);
    }

    // 0.5 + 10^-28 has 28 digits: no row is kept.
    [Fact]
    public void ExactSumDiffersFromItsTermInAFilter()
    {
        IReadOnlyList<string> rows = Translation.Translated(
            _database,
            Filtered(
                Compare("equal", Arithmetic("add", Dec(Smallest), Row("0.5")), Row("0.5"))
            )
        );

        _ = Assert.Single(rows);
    }

    // id + 10^-28 read back is id, as the specification rounds it.
    [Fact]
    public void SumRoundedToTheIntegerIsReadAsTheInteger()
    {
        _ = Translation.Translated(
            _database,
            Valued(Arithmetic("add", Dec(Smallest), Field("id")))
        );
    }

    // id - 10^-28 has 29 digits from id 2 and rounds to id, as read back.
    [Fact]
    public void DifferenceRoundedToTheIntegerIsReadAsTheInteger()
    {
        _ = Translation.Translated(
            _database,
            Valued(Arithmetic("subtract", Field("id"), Dec(Smallest)))
        );
    }

    // 1 - 10^-28 has 28 digits and reads back exactly.
    [Fact]
    public void ExactDifferenceIsRead()
    {
        _ = Translation.Translated(
            _database,
            Valued(Arithmetic("subtract", Row("1"), Dec(Smallest)))
        );
    }

    // (10^28 - 1) · id is 10^28 or more for every id from 2: the query fails.
    [Fact]
    public void ProductOfMagnitude10To28FailsInAFilter()
    {
        Translation.Fails(
            _database,
            Filtered(
                Compare(
                    "greaterThan",
                    Arithmetic("multiply", Dec(Largest), Field("id")),
                    Dec("0")
                )
            )
        );
    }

    // (10^28 - 1) · 1 is the largest decimal: every row is kept.
    [Fact]
    public void ProductOfTheLargestDecimalIsKeptInAFilter()
    {
        IReadOnlyList<string> rows = Translation.Translated(
            _database,
            Filtered(
                Compare(
                    "greaterThan",
                    Arithmetic("multiply", Dec(Largest), Row("1")),
                    Dec("0")
                )
            )
        );

        Assert.Equal(11, rows.Count);
    }

    // 4 · 1 / 3 is 1.333333333333333333333333333, 28 digits: every row is
    // kept.
    [Fact]
    public void QuotientRoundedTo28DigitsIsEqualInAFilter()
    {
        IReadOnlyList<string> rows = Translation.Translated(
            _database,
            Filtered(
                Compare(
                    "equal",
                    Arithmetic("divide", Row("4"), Dec("3")),
                    Dec("1.333333333333333333333333333")
                )
            )
        );

        Assert.Equal(11, rows.Count);
    }

    // 17 / 11 is 1.545454545454545454545454545|4545...: rounded once, its last
    // digit is 5, where 28 decimal places and then 28 digits round it to 6.
    [Fact]
    public void SelectedQuotientIsRoundedOnce()
    {
        IReadOnlyList<string> rows = Translation.Translated(
            _database,
            Valued(Arithmetic("divide", Row("17"), Dec("11")))
        );

        Assert.All(
            rows.Skip(1),
            row => Assert.EndsWith("1.545454545454545454545454545", row)
        );
    }

    // 4 / 3, whose 29th digit rounds nothing up, is read as the specification
    // rounds it.
    [Fact]
    public void SelectedQuotientBelowAMidpointIsReadExactly()
    {
        _ = Translation.Translated(
            _database,
            Valued(Arithmetic("divide", Row("4"), Dec("3")))
        );
    }

    // The sum over ids 1 to 5 of 10^-28 for id 1 and 1 otherwise is 4 + 10^-28,
    // 29 digits, rounded once to 4: the group is kept.
    [Fact]
    public void SumRoundedTo28DigitsIsEqualInHaving()
    {
        IReadOnlyList<string> rows = Translation.Translated(
            _database,
            Having("sum", "6", Dec("4"))
        );

        _ = Assert.Single(rows.Skip(1));
    }

    // The average over ids 1 to 3 of 2 for id 1 and 1 otherwise is 4 / 3,
    // rounded once to 28 digits: the group is kept.
    [Fact]
    public void AverageRoundedTo28DigitsIsEqualInHaving()
    {
        IReadOnlyList<string> rows = Translation.Translated(
            _database,
            Having("average", "4", Dec("1.333333333333333333333333333"))
        );

        _ = Assert.Single(rows.Skip(1));
    }

    // 10^-28 + 10 has 30 digits, and 10^-28 · 0.1 none a decimal holds: each is
    // rounded in the statement, and read.
    [Fact]
    public void ArithmeticOverLongDecimalsIsRead()
    {
        IReadOnlyList<string> sum = Translation.Translated(
            _database,
            Valued(Arithmetic("add", Row(Smallest), Dec("10")))
        );
        IReadOnlyList<string> product = Translation.Translated(
            _database,
            Valued(Arithmetic("multiply", Row(Smallest), Dec("0.1")))
        );

        Assert.All(
            sum.Skip(1),
            row => Assert.EndsWith(" 10", row, StringComparison.Ordinal)
        );
        Assert.All(
            product.Skip(1),
            row => Assert.EndsWith(" 0", row, StringComparison.Ordinal)
        );
    }

    // Each step is rounded before the next one reads it.
    [Theory]
    [InlineData("add", "0.4999999999999999999999999999")]
    [InlineData("subtract", "0.0000000000000000000000000005")]
    [InlineData("multiply", "1.000000000000000000000000005")]
    [InlineData("divide", "0.9999999999999999999999999999")]
    [InlineData("divide", "3")]
    [InlineData("divide", "8")]
    public void ChainedOperationsAreRoundedAtEveryStep(string name, string right)
    {
        foreach (
            string left in new[] { "17.05", "0.7", "-999999999999999999999999999.5" }
        )
        {
            string once = Arithmetic(name, Row(left), Row(right));

            _ = Translation.Translated(
                _database,
                Valued(Arithmetic(name, once, Row(right)))
            );
            _ = Translation.Translated(
                _database,
                Valued(Arithmetic("subtract", once, Row(left)))
            );
            _ = Translation.Translated(
                _database,
                Filtered(Compare("equal", once, Arithmetic(name, once, Row("1"))))
            );
        }
    }

    // 10^28 - 1 + 0.4999... rounds to the largest decimal, with 0.5 to 10^28.
    [Theory]
    [InlineData("add", Largest, "0.4999999999999999999999999999", false)]
    [InlineData("add", Largest, "0.5", true)]
    [InlineData("subtract", "-" + Largest, "0.5", true)]
    [InlineData("multiply", "100000000000000", "100000000000000", true)]
    [InlineData("multiply", "100000000000000", "99999999999999", false)]
    [InlineData("divide", "1", Smallest, true)]
    [InlineData("divide", "9", "0.000000000000000000000000001", false)]
    [InlineData("divide", Largest, "0.9999999999999999999999999999", true)]
    [InlineData("divide", "1", "0", true)]
    public void ResultNextToTheLimitIsAValueAndOneAtItFails(
        string name,
        string left,
        string right,
        bool fails
    )
    {
        string result = Arithmetic(name, Row(left), Row(right));

        foreach (
            PureQLQuery query in new[]
            {
                Valued(result),
                Filtered(Compare("notEqual", result, Dec("7"))),
            }
        )
        {
            if (fails)
            {
                Translation.Fails(_database, query);
            }
            else
            {
                _ = Translation.Translated(_database, query);
            }
        }
    }

    // The groups of the ids below the bound and of the others whose aggregate
    // equals the value: the aggregate of 10^-28 for id 1 and 1 otherwise for
    // sum, of 2 for id 1 and 1 otherwise for average.
    private static PureQLQuery Having(string aggregate, string bound, string value)
    {
        string first = aggregate == "sum" ? "0.0000000000000000000000000001" : "2";
        string selector =
            $$"""{"operator": "if", "type": {{Type(
            "decimal"
        )}}, "condition": {{Compare(
            "equal",
            Field("id"),
            Literal("integer", "1")
        )}}, "then": {{Dec(first)}}, "else": {{Dec("1")}}}""";
        string below = Compare("lessThan", Field("id"), Literal("integer", bound));
        string total =
            $$"""{"operator": "{{aggregate}}", "type": {{Type(
            "decimal"
        )}}, "selector": {{selector}}}""";

        return Query(
            $$"""
            {
              "from": {"entity": "t.readings"},
              "groupBy": [{"alias": "g", "expression": {{below}} }],
              "having": {{Compare("equal", total, value)}},
              "select": [{"alias": "g", "expression": {"key": "g", "type": {{Type(
                "boolean"
            )}} } }]
            }
            """
        );
    }

    // The ids of the readings the condition keeps, in the order of id.
    private static PureQLQuery Filtered(string condition)
    {
        return Query(
            $$"""
            {
              "from": {"entity": "t.readings"},
              "where": {{condition}},
              "select": [{"alias": "id", "expression": {{Field("id")}}}],
              "orderBy": [{"expression": {{Field("id")}}}]
            }
            """
        );
    }

    // A decimal the row gives: the value where the id is above 0 (every row),
    // otherwise 0.
    private static string Row(string value)
    {
        return $$"""{"operator": "if", "type": {{Type(
            "decimal"
        )}}, "condition": {{Compare(
            "greaterThan",
            Field("id"),
            Literal("integer", "0")
        )}}, "then": {{Dec(value)}}, "else": {{Dec("0")}}}""";
    }

    private static string Dec(string value)
    {
        return Literal("decimal", "\"" + value + "\"");
    }

    private static string Arithmetic(string name, string left, string right)
    {
        return $$"""{"operator": "{{name}}", "type": {{Type(
            "decimal"
        )}}, "values": [{{left}}, {{right}}]}""";
    }

    private static string Compare(string comparison, string left, string right)
    {
        return $$"""{"operator": "{{comparison}}", "type": {"name": "boolean"}, "left": {{left}}, "right": {{right}}}""";
    }
}
