using System.Globalization;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using PureQL.CSharp.Model;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// The statistics that are one quotient of exact sums over the readings,
// translated, with exactly the interpreter's results in memory: over a
// group, over all rows of a total and of a plain query and over the frame of
// a window; of values whose sums need more digits than a decimal holds, of
// no, one and equal values, and of a result beyond the range of a decimal,
// which fails. The values are decimals the row's id chooses, or the nullable
// fields. Needs Docker.
public sealed class StatisticTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private static readonly string[] OfOne = ["variancePopulation", "varianceSample"];

    private static readonly string[] OfTwo =
    [
        "covariancePopulation",
        "covarianceSample",
        "regressionSlope",
        "regressionIntercept",
        "regressionRSquared",
    ];

    private readonly PostgreSqlDatabase _database = database;

    // The value of x and of y for each id from 1 to 10.
    public static TheoryData<string, string[], string[]> Values =>
        new()
        {
            {
                "thirds and sevenths, whose quotients never end",
                ["1", "2", "4", "8", "16", "32", "64", "128", "256", "512"],
                ["3", "-1", "4", "-1", "5", "-9", "2", "-6", "5", "-3"]
            },
            {
                "a sum and squares beyond 28 digits, a small spread",
                [
                    "4000000000000000000000000009",
                    "4000000000000000000000000008",
                    "4000000000000000000000000007",
                    "4000000000000000000000000009",
                    "4000000000000000000000000001",
                    "4000000000000000000000000000",
                    "4000000000000000000000000009",
                    "4000000000000000000000000003",
                    "4000000000000000000000000002",
                    "4000000000000000000000000009",
                ],
                ["1", "2", "3", "4", "5", "6", "7", "8", "9", "11"]
            },
            {
                "the smallest decimals, whose squares round to 0",
                [
                    "0.0000000000000000000000000001",
                    "0.0000000000000000000000000002",
                    "0.0000000000000000000000000003",
                    "0.0000000000000000000000000005",
                    "0.0000000000000000000000000007",
                    "0.0000000000000000000000000001",
                    "0.0000000000000000000000000004",
                    "0.0000000000000000000000000006",
                    "0.0000000000000000000000000009",
                    "0.0000000000000000000000000002",
                ],
                [
                    "0.0000000000000000000000000003",
                    "-0.0000000000000000000000000001",
                    "0.0000000000000000000000000004",
                    "0.0000000000000000000000000001",
                    "0.0000000000000000000000000005",
                    "-0.0000000000000000000000000009",
                    "0.0000000000000000000000000002",
                    "0.0000000000000000000000000006",
                    "0.0000000000000000000000000005",
                    "0.0000000000000000000000000003",
                ]
            },
            {
                "the same value in every row",
                ["7.1", "7.1", "7.1", "7.1", "7.1", "7.1", "7.1", "7.1", "7.1", "7.1"],
                ["7.1", "7.1", "7.1", "7.1", "7.1", "7.1", "7.1", "7.1", "7.1", "7.1"]
            },
            {
                "a flat line",
                ["1", "2", "3", "4", "5", "6", "7", "8", "9", "10"],
                ["0.3", "0.3", "0.3", "0.3", "0.3", "0.3", "0.3", "0.3", "0.3", "0.3"]
            },
            {
                "an exact falling line",
                ["1", "2", "3", "4", "5", "6", "7", "8", "9", "10"],
                ["-2", "-4", "-6", "-8", "-10", "-12", "-14", "-16", "-18", "-20"]
            },
            { "seven digits", Random(1, 7, 3), Random(2, 7, 5) },
            { "fourteen digits", Random(3, 14, 7), Random(4, 14, 14) },
            { "fourteen digits below 1", Random(5, 14, 14), Random(6, 14, 14) },
            { "28 digits, 20 of them places", Random(7, 28, 20), Random(8, 28, 20) },
            { "28 digits, 27 of them places", Random(9, 28, 27), Random(10, 28, 27) },
            { "28 places", Random(11, 28, 28), Random(12, 28, 28) },
            { "ten digits in the last places", Random(13, 10, 28), Random(14, 10, 27) },
            { "far apart magnitudes", Random(15, 24, 24), Random(16, 28, 16) },
        };

    [Theory]
    [MemberData(nameof(Values))]
    public void StatisticIsExact(string values, string[] x, string[] y)
    {
        Assert.NotEmpty(values);

        foreach (PureQLQuery query in Queries(ById(x), ById(y)))
        {
            _ = Translation.Translated(_database, query);
        }
    }

    // amount and n are null in some rows, of one group both in every pair but
    // one: a pair counts only when both are there.
    [Fact]
    public void StatisticCountsNonNullValuesAndPairs()
    {
        foreach (PureQLQuery query in Queries(Field("amount"), Field("n")))
        {
            _ = Translation.Translated(_database, query);
        }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("2")]
    public void StatisticOfTheRowsAPredicateKeeps(string last)
    {
        string kept =
            ", \"predicate\": "
            + Compare("lessThanOrEqual", Field("id"), Literal("integer", last));

        foreach (PureQLQuery query in Queries(Field("amount"), Field("id"), kept))
        {
            _ = Translation.Translated(_database, query);
        }
    }

    // The variance of +-10^14 is 10^28, and the slope of 10^14 over 10^-14.
    [Fact]
    public void StatisticBeyondTheRangeOfADecimalFails()
    {
        string[] large = Alternating("100000000000000");
        string[] small = Alternating("0.00000000000001");

        Translation.Fails(
            _database,
            Total([Statistic("variancePopulation", ById(large), "", "", true)])
        );
        Translation.Fails(
            _database,
            Total([Statistic("regressionSlope", ById(large), ById(small), "", true)])
        );
        _ = Translation.Translated(
            _database,
            Total([
                Statistic(
                    "variancePopulation",
                    ById(Alternating("99999999999999.9999")),
                    "",
                    "",
                    true
                ),
            ])
        );
    }

    // A filter reads the statistic as the specification rounds it: 14 / 3 of
    // the ids 1, 2, 3 and 9 less their mean is 9.6875, and a sample's
    // 12.916666666666666666666666667 has 28 digits.
    [Fact]
    public void StatisticInHavingIsTheRoundedOne()
    {
        IReadOnlyList<string> rows = Translation.Translated(
            _database,
            Having(
                Compare(
                    "equal",
                    Statistic("varianceSample", Field("id"), "", ""),
                    Literal("decimal", "\"12.91666666666666666666666667\"")
                )
            )
        );

        _ = Assert.Single(rows.Skip(1));
    }

    [Fact]
    public void StatisticBeyondTheRangeOfADecimalFailsInHaving()
    {
        Translation.Fails(
            _database,
            Having(
                Compare(
                    "greaterThan",
                    Statistic(
                        "varianceSample",
                        ById(Alternating("100000000000000")),
                        "",
                        ""
                    ),
                    Literal("decimal", "\"0\"")
                )
            )
        );
    }

    // integerDivide(10, n) fails for n = 0, whose group the condition keeps
    // from it.
    [Fact]
    public void StatisticOfWhatMayFailIsComputedForTheGroupsThatReadIt()
    {
        string key = $$"""{"key": "k", "type": {{Type("integer", true)}} }""";
        string value = If(
            Compare("equal", key, Literal("integer", "0")),
            Literal("decimal", "\"0\""),
            Statistic("varianceSample", Divided, "", "")
        );

        _ = Translation.Translated(
            _database,
            Query(
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "groupBy": [{"alias": "k", "expression": {{Field("n")}}}],
                  "select": [
                    {"alias": "k", "expression": {{key}}},
                    {"alias": "value", "expression": {{value}}}
                  ],
                  "orderBy": [{"column": "k"}]
                }
                """
            )
        );
    }

    [Fact]
    public void StatisticOfWhatMayFailOverAllRowsInABranchRunsInMemory()
    {
        _ = Translation.Refused(
            _database,
            Valued(
                If(
                    Compare("greaterThan", Field("id"), Literal("integer", "0")),
                    Literal("decimal", "\"0\""),
                    Statistic("varianceSample", Divided, "", "")
                )
            )
        );
    }

    // 4 / 3 has 29 digits in PostgreSQL and 28 in the specification, so a
    // statistic of it, or of a mean, would end in another digit.
    [Fact]
    public void StatisticOfAQuotientRunsInMemory()
    {
        foreach (PureQLQuery query in Queries(Third, Third))
        {
            _ = Translation.Refused(_database, query);
        }
    }

    [Theory]
    [InlineData("average", false)]
    [InlineData("sum", true)]
    [InlineData("varianceSample", true)]
    public void StatisticOfASubquery(string aggregate, bool translated)
    {
        string type = Type("decimal", true);
        string total = aggregate == "sum" ? Type("decimal") : type;
        PureQLQuery query = Query(
            $$"""
            {
              "subqueries": [{"name": "s", "query": {
                "from": {"entity": "t.readings"},
                "groupBy": [{"alias": "g", "expression": {{Field("grp")}}}],
                "select": [{"alias": "v", "expression": {"operator": "{{aggregate}}",
                  "type": {{total}}, "selector": {{Field("amount")}} } }]
              } }],
              "from": {"subquery": "s"},
              "aggregate": [{"alias": "value", "expression": {
                "operator": "variancePopulation", "type": {{type}},
                "selector": {"source": "s", "field": "v", "type": {{total}} } } }]
            }
            """
        );

        _ = translated
            ? Translation.Translated(_database, query)
            : Translation.Refused(_database, query);
    }

    // Groups filtered and sorted by a statistic, beside other aggregates, more
    // of them than one tuple holds: the statistic, the concatenation of the
    // labels, the key and the sums are read from one derived table.
    [Fact]
    public void StatisticInEveryClauseOfAGroupedQuery()
    {
        IReadOnlyList<string> rows = Translation.Translated(
            _database,
            Sorted("t.readings", Field("n"), Field("amount"))
        );

        Assert.Equal(4, rows.Count);
    }

    // The mean each group reads is of a subquery, also where the groups are
    // filtered and sorted before they are projected.
    [Fact]
    public void StatisticOfAMeanInEveryClauseOfAGroupedQueryRunsInMemory()
    {
        string mean =
            $$"""{"source": "s", "field": "v", "type": {{Type("decimal", true)}} }""";

        _ = Translation.Refused(
            _database,
            Sorted(
                "s",
                mean,
                mean,
                $$"""
                "subqueries": [{"name": "s", "query": {
                  "from": {"entity": "t.readings"},
                  "groupBy": [{"alias": "n", "expression": {{Field("n")}}}],
                  "select": [
                    {"alias": "grp", "expression": {"operator": "max",
                      "type": {{Type("string", true)}}, "selector": {{Field("grp")}} } },
                    {"alias": "label", "expression": {"operator": "max",
                      "type": {{Type("string")}}, "selector": {{Field("label")}} } },
                    {"alias": "v", "expression": {"operator": "average",
                      "type": {{Type("decimal", true)}},
                      "selector": {{Field("amount")}} } }
                  ]
                } }],
                """
            )
        );
    }

    // A condition only compares the quotient.
    [Fact]
    public void StatisticOfRowsAQuotientFiltersIsTranslated()
    {
        _ = Translation.Translated(
            _database,
            Query(
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "where": {{Compare("greaterThan", Third, Literal("integer", "1"))}},
                  "aggregate": [{"alias": "value", "expression": {{Statistic(
                    "varianceSample",
                    Field("amount"),
                    "",
                    ""
                )}}}]
                }
                """
            )
        );
    }

    // A square root, or the order of the values, is not one quotient.
    [Theory]
    [InlineData("standardDeviationPopulation")]
    [InlineData("standardDeviationSample")]
    [InlineData("median")]
    [InlineData("mode")]
    [InlineData("correlation")]
    public void OtherStatisticRunsInMemory(string name)
    {
        _ = Translation.Refused(
            _database,
            Total([
                Statistic(
                    name,
                    Field("amount"),
                    name == "correlation" ? Field("n") : "",
                    ""
                ),
            ])
        );
    }

    // The seven statistics of x, and of y and x, over every kind of rows.
    private static IEnumerable<PureQLQuery> Queries(string x, string y, string rest = "")
    {
        IReadOnlyList<string> All(string over, bool total = false)
        {
            return
            [
                .. OfOne.Select(name => Statistic(name, x, "", rest + over, total)),
                .. OfOne.Select(name => Statistic(name, y, "", rest + over, total)),
                .. OfTwo.Select(name => Statistic(name, y, x, rest + over, total)),
            ];
        }

        string id = "{\"expression\": " + Field("id") + "}";
        string window =
            ", \"over\": {\"partitionBy\": ["
            + Field("grp")
            + "], \"orderBy\": ["
            + id
            + "], \"frame\": ";

        yield return Total(All("", true));
        yield return Grouped(All(""));
        yield return Plain(All(""));
        yield return Plain(All(window + "{\"preceding\": 1, \"following\": 1}}"));
        yield return Plain(All(window + "{\"preceding\": \"all\"}}"));
    }

    private static PureQLQuery Total(IReadOnlyList<string> values)
    {
        return Query(
            $$"""
            {
              "from": {"entity": "t.readings"},
              "aggregate": [{{Columns(values)}}]
            }
            """
        );
    }

    private static PureQLQuery Plain(IReadOnlyList<string> values)
    {
        return Query(
            $$"""
            {
              "from": {"entity": "t.readings"},
              "select": [{{Columns(values)}}],
              "orderBy": [{"expression": {{Field("id")}}}]
            }
            """
        );
    }

    private static PureQLQuery Grouped(IReadOnlyList<string> values)
    {
        string key = $$"""{"key": "g", "type": {{Type("string", true)}} }""";

        return Query(
            $$"""
            {
              "from": {"entity": "t.readings"},
              "groupBy": [{"alias": "g", "expression": {{Field("grp")}}}],
              "select": [{"alias": "g", "expression": {{key}}}, {{Columns(values)}}],
              "orderBy": [{"column": "g"}]
            }
            """
        );
    }

    private static PureQLQuery Having(string condition)
    {
        string key = $$"""{"key": "g", "type": {{Type("string", true)}} }""";

        return Query(
            $$"""
            {
              "from": {"entity": "t.readings"},
              "groupBy": [{"alias": "g", "expression": {{Field("grp")}}}],
              "having": {{condition}},
              "select": [{"alias": "g", "expression": {{key}}}],
              "orderBy": [{"column": "g"}]
            }
            """
        );
    }

    // Grouped by grp of the source: filtered by a statistic of x, sorted by
    // one of y and x, both selected beside other aggregates.
    private static PureQLQuery Sorted(
        string source,
        string y,
        string x,
        string subqueries = ""
    )
    {
        string from = source == "s" ? "subquery" : "entity";
        string key = $$"""{"key": "g", "type": {{Type("string", true)}} }""";
        string group =
            $$"""{"source": "{{source}}", "field": "grp", "type": {{Type("string", true)}} }""";
        string label =
            $$"""{"source": "{{source}}", "field": "label", "type": {{Type("string")}} }""";
        string slope = Statistic("regressionSlope", y, x, "");
        string labels =
            $$"""{"operator": "concatAll", "type": {{Type("string")}}, "selector": {{label}}, "separator": {{Literal("string", "\", \"")}}, "orderBy": [{"expression": {{label}}}]}""";

        return Query(
            $$"""
            {
              {{subqueries}}
              "from": {"{{from}}": "{{source}}"},
              "groupBy": [{"alias": "g", "expression": {{group}}}],
              "having": {{Compare(
                "greaterThan",
                Statistic("varianceSample", x, "", ""),
                Literal("integer", "0")
            )}},
              "select": [
                {"alias": "g", "expression": {{key}}},
                {"alias": "labels", "expression": {{labels}}},
                {{Columns([
                    slope,
                    Statistic("varianceSample", y, "", ""),
                    $$"""{"operator": "count", "type": {{Type("integer")}}}""",
                    $$"""{"operator": "sum", "type": {{Type("decimal")}}, "selector": {{x}}}""",
                    $$"""{"operator": "max", "type": {{Type("decimal", true)}}, "selector": {{x}}}""",
                ])}}
              ],
              "orderBy": [{"expression": {{slope}}, "direction": "desc"}, {"column": "g"}]
            }
            """
        );
    }

    private static string Columns(IReadOnlyList<string> values)
    {
        return string.Join(
            ", ",
            values.Select(
                (value, index) => $$"""{"alias": "v{{index}}", "expression": {{value}}}"""
            )
        );
    }

    // variancePopulation and covariancePopulation of non-null values are non-null
    // but in a total query and under a predicate; the others are nullable.
    private static string Statistic(
        string name,
        string first,
        string second,
        string rest,
        bool total = false
    )
    {
        bool nullable =
            total
            || !name.EndsWith("Population", StringComparison.Ordinal)
            || (first + second).Contains("\"nullable\"", StringComparison.Ordinal)
            || rest.Contains("\"predicate\"", StringComparison.Ordinal);

        string operands = name switch
        {
            _ when second.Length == 0 => "\"selector\": " + first,
            _ when name.StartsWith("regression", StringComparison.Ordinal) => "\"y\": "
                + first
                + ", \"x\": "
                + second,
            _ => "\"left\": " + first + ", \"right\": " + second,
        };

        return $$"""{"operator": "{{name}}", "type": {{Type(
            "decimal",
            nullable
        )}}, {{operands}}{{rest}}}""";
    }

    // n / 3, no decimal of 28 digits where n is 5.
    private static string Third =>
        $$"""{"operator": "divide", "type": {{Type(
            "decimal",
            true
        )}}, "values": [{{Field("n")}}, {{Literal("integer", "3")}}]}""";

    // 10 / n truncated, which fails for n = 0.
    private static string Divided =>
        $$"""{"operator": "integerDivide", "type": {{Type(
            "integer",
            true
        )}}, "left": {{Literal("integer", "10")}}, "right": {{Field("n")}}}""";

    private static string ById(string[] values)
    {
        return values
            .Select(value => Literal("decimal", "\"" + value + "\""))
            .Index()
            .Reverse()
            .Aggregate(
                Literal("decimal", "\"0\""),
                (rest, value) =>
                    If(
                        Compare(
                            "equal",
                            Field("id"),
                            Literal(
                                "integer",
                                (value.Index + 1).ToString(CultureInfo.InvariantCulture)
                            )
                        ),
                        value.Item,
                        rest,
                        false
                    )
            );
    }

    private static string If(
        string condition,
        string then,
        string otherwise,
        bool nullable = true
    )
    {
        return $$"""{"operator": "if", "type": {{Type(
            "decimal",
            nullable
        )}}, "condition": {{condition}}, "then": {{then}}, "else": {{otherwise}}}""";
    }

    private static string Compare(string comparison, string left, string right)
    {
        return $$"""{"operator": "{{comparison}}", "type": {"name": "boolean"}, "left": {{left}}, "right": {{right}}}""";
    }

    private static string[] Alternating(string value)
    {
        return
        [
            .. Enumerable.Range(0, 10).Select(id => id % 2 == 0 ? value : "-" + value),
        ];
    }

    // Ten decimals of the number of digits, the last of them after the point.
    private static string[] Random(int seed, int digits, int places)
    {
        Random random = new(seed);

        return
        [
            .. Enumerable
                .Range(0, 10)
                .Select(_ =>
                {
                    string text = string.Concat(
                            Enumerable
                                .Range(0, digits)
                                .Select(_ => (char)('0' + random.Next(1, 10)))
                        )
                        .PadLeft(places + 1, '0');

                    return (random.Next(2) == 0 ? "" : "-")
                        + text[..^places]
                        + "."
                        + text[^places..];
                }),
        ];
    }
}
