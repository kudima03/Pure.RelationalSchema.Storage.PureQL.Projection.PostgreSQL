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
    [Fact(
        Skip = "Decimal sums, differences and products are PostgreSQL's "
            + "unrounded numeric, not rounded to 28 digits. Issue #19"
    )]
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
    [Fact(
        Skip = "Decimal sums, differences and products are PostgreSQL's "
            + "unrounded numeric, not rounded to 28 digits. Issue #19"
    )]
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
    [Fact(
        Skip = "Decimal sums, differences and products are PostgreSQL's "
            + "unrounded numeric, not rounded to 28 digits. Issue #19"
    )]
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
    [Fact(
        Skip = "Decimal sums, differences and products are PostgreSQL's "
            + "unrounded numeric, not rounded to 28 digits. Issue #19"
    )]
    public void SumRoundedToTheIntegerIsReadAsTheInteger()
    {
        _ = Translation.Translated(
            _database,
            Valued(Arithmetic("add", Dec(Smallest), Field("id")))
        );
    }

    // id - 10^-28 has 29 digits from id 2 and rounds to id, as read back.
    [Fact(
        Skip = "Decimal sums, differences and products are PostgreSQL's "
            + "unrounded numeric, not rounded to 28 digits. Issue #19"
    )]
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
    [Fact(
        Skip = "A decimal product of magnitude 10^28 or more is PostgreSQL's numeric, "
            + "no error. Issue #19"
    )]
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
    // kept. The translator rounds a quotient to the places of a System.Decimal,
    // 1.3333333333333333333333333333.
    [Fact(Skip = SkipQuotient)]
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
    // digit is 5. The translator rounds it to 28 places, ...5455, and the
    // interpreter that to 28 digits as it reads it, ...546: also a selected
    // quotient can differ in its last digit (README, Known gaps). Issue #19.
    [Fact]
    public void SelectedQuotientIsRoundedTwice()
    {
        PureQLQuery query = Valued(Arithmetic("divide", Row("17"), Dec("11")));
        PureQLProjection translated = new(_database.Rewriting, query);

        Assert.All(
            ResultText.Of(translated, true).Skip(1),
            row => Assert.EndsWith("1.545454545454545454545454546", row)
        );
        Assert.Equal(QueryExecution.Translated, translated.Execution);
        Assert.All(
            ResultText
                .Of(new PureQLProjection(PostgreSqlDatabase.InMemory, query), true)
                .Skip(1),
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
    [Fact(Skip = SkipTotals)]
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
    [Fact(Skip = SkipTotals)]
    public void AverageRoundedTo28DigitsIsEqualInHaving()
    {
        IReadOnlyList<string> rows = Translation.Translated(
            _database,
            Having("average", "4", Dec("1.333333333333333333333333333"))
        );

        _ = Assert.Single(rows.Skip(1));
    }

    private const string SkipQuotient =
        "A decimal quotient is rounded to the places of a System.Decimal, 29 digits "
        + "below 7.9 x 10^k, not to 28. Issue #19";

    private const string SkipTotals =
        "Decimal sums are PostgreSQL's unrounded numeric, and averages are rounded "
        + "to the places of a System.Decimal, not to 28 digits. Issue #19";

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
