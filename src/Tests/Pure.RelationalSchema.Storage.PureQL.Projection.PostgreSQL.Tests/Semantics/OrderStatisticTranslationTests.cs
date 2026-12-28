using System.Globalization;
using Pure.RelationalSchema.Storage.PureQL.Projection.Parameters.Abstractions.Parameter;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using PureQL.CSharp.Model;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// median, the percentiles and mode over the readings, translated, with exactly the
// interpreter's results in memory: of every type in its order, over a group, all
// rows and the frames of a window; of no, one, equal and null values; and a failing
// value, which fails the query only where the specification reads it. Needs Docker.
public sealed class OrderStatisticTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private const string Least = "0.0000000000000000000000000001";

    private const string Most = "0.9999999999999999999999999999";

    private readonly PostgreSqlDatabase _database = database;

    // Each type, a value of it and whether that may be null.
    public static TheoryData<string, string, bool> Values =>
        new()
        {
            { "integer", Field("n"), true },
            { "decimal", Field("amount"), true },
            { "decimal", Divided(Field("amount"), "7"), true },
            { "date", Field("day"), true },
            { "datetime", Field("at"), true },
            { "time", Field("clock"), true },
            { "string", Field("label"), false },
            { "string", Field("grp"), true },
            { "uuid", Field("uid"), false },
            { "boolean", Compare("greaterThan", Field("id"), Integer(4)), false },
            { "decimal", Divided(Field("id"), "3"), false },
            { "integer", Integer(7), false },
            { "string", Literal("string", "\"a\""), false },
            { "date", Literal("date", "\"2024-02-29\""), false },
        };

    [Theory]
    [MemberData(nameof(Values))]
    public void StatisticIsTheOneOfTheOrderedValues(
        string type,
        string value,
        bool nullable
    )
    {
        foreach (PureQLQuery query in Queries(type, value, nullable))
        {
            _ = Translation.Translated(_database, query);
        }
    }

    // No row, one row and rows whose values are all null, of a group and of a frame.
    [Theory]
    [MemberData(nameof(Values))]
    public void StatisticOfTheRowsAPredicateKeeps(
        string type,
        string value,
        bool nullable
    )
    {
        Assert.NotNull(nullable.ToString());

        foreach (int last in new[] { 0, 1, 4 })
        {
            string kept =
                ", \"predicate\": "
                + Compare("lessThanOrEqual", Field("id"), Integer(last));

            foreach (PureQLQuery query in Queries(type, value, true, kept))
            {
                _ = Translation.Translated(_database, query);
            }
        }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("0.35")]
    [InlineData("1")]
    public void FractionOfAParameterIsItsValue(string fraction)
    {
        string parameter = $$"""{"param": "f", "type": {{Type("decimal")}} }""";
        PureQLQuery query = Total([
            Statistic(
                "percentileContinuous",
                "decimal",
                Field("amount"),
                true,
                parameter
            ),
            Statistic("percentileDiscrete", "decimal", Field("amount"), true, parameter),
        ]);
        Dictionary<string, IParameter> values = new()
        {
            ["f"] = new Parameters.Parameter.DecimalParameter(
                new Primitives.Number.Decimal(
                    decimal.Parse(fraction, CultureInfo.InvariantCulture)
                )
            ),
        };
        PureQLProjection translated = new(_database.Rewriting, query, values);

        Assert.Equal(
            ResultText.Of(
                new PureQLProjection(PostgreSqlDatabase.InMemory, query, values),
                true
            ),
            ResultText.Of(translated, true)
        );
        Assert.Equal(QueryExecution.Translated, translated.Execution);
    }

    // The statistic is read by the row, by another statistic and beside the moments
    // of the same frame, and filters and sorts groups.
    [Fact]
    public void StatisticIsReadInArithmeticAndEveryClause()
    {
        string median = Median(Field("amount"), Moving);
        string variance = Statistic(
            "variancePopulation",
            "decimal",
            Field("amount"),
            true,
            null,
            Moving
        );

        _ = Translation.Translated(
            _database,
            Plain([
                Subtract(Field("amount"), median),
                Subtract(Subtract(Field("amount"), median), variance),
                Subtract(median, Median(Field("amount"), Partition)),
                variance,
            ])
        );
        _ = Translation.Translated(
            _database,
            Query(
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "groupBy": [{"alias": "g", "expression": {{Field("grp")}}}],
                  "having": {{Compare("greaterThan", Median(Field("n")), Integer(-4))}},
                  "select": [
                    {"alias": "g", "expression":
                      {"key": "g", "type": {{Type("string", true)}} } },
                    {"alias": "value", "expression": {{Median(Field("amount"))}}}
                  ],
                  "orderBy": [
                    {"expression": {{Median(Field("amount"))}}, "direction": "desc"},
                    {"column": "g"}
                  ]
                }
                """
            )
        );
    }

    // The same names of long windows and statistics, held apart.
    [Fact]
    public void ManyStatisticsOfManyWindowsAreTranslated()
    {
        string[] fractions = ["0", "0.1", "0.2", "0.3", "0.4", "0.5", "0.6", "0.7"];

        _ = Translation.Translated(
            _database,
            Plain([
                .. new[] { Partition, Moving, Growing }.SelectMany(over =>
                    fractions.Select(fraction =>
                        Statistic(
                            "percentileContinuous",
                            "decimal",
                            Field("amount"),
                            true,
                            Fraction(fraction),
                            over
                        )
                    )
                ),
            ])
        );
    }

    // integerDivide(10, n) fails for n = 0.
    [Theory]
    [InlineData("")]
    [InlineData(", \"over\": {\"partitionBy\": [{{grp}}]}")]
    public void StatisticOfAFailingValueFails(string over)
    {
        string window = over.Replace("{{grp}}", Field("grp"), StringComparison.Ordinal);

        Translation.Fails(_database, Plain([Median(Failing, window)]));
        _ = Translation.Translated(
            _database,
            Plain([
                Median(
                    Failing,
                    ", \"predicate\": "
                        + Compare("notEqual", Field("n"), Integer(0))
                        + window
                ),
            ])
        );
    }

    // PostgreSQL computes a window function for every row, but the value only for the
    // frames of the rows that read it, and an aggregate of a group whose condition reads none for the groups
    // that do.
    [Fact]
    public void FailingValueFailsOnlyWhereItIsRead()
    {
        string never = Compare("greaterThan", Field("id"), Integer(100));
        string key = $$"""{"key": "k", "type": {{Type("integer", true)}} }""";

        _ = Translation.Translated(
            _database,
            Plain([If(never, Median(Failing, Partition), Null("decimal"))])
        );
        _ = Translation.Translated(
            _database,
            Plain([If(never, Median(Field("n"), Partition), Null("decimal"))])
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
                    {"alias": "value", "expression": {{If(
                    Compare("equal", key, Integer(0)),
                    Null("decimal"),
                    Median(Failing)
                )}}}
                  ],
                  "orderBy": [{"column": "k"}]
                }
                """
            )
        );
    }

    // A date moved beyond the year 9999 or before the year 1, where PostgreSQL's go
    // on, fails the statistic, also one of other values.
    [Theory]
    [InlineData("dateAddDays", "day", "days", 1)]
    [InlineData("dateAddDays", "day", "days", -1)]
    [InlineData("datetimeAddMonths", "at", "months", 1)]
    [InlineData("datetimeAddMonths", "at", "months", -1)]
    public void DateBeyondTheCalendarFails(
        string operation,
        string field,
        string amount,
        int by
    )
    {
        string type = field == "day" ? "date" : "datetime";
        string moved =
            $$"""{"operator": "{{operation}}", "type": {{Type(
                type,
                true
            )}}, "operand": {{Field(field)}}, "{{amount}}": {{Integer(by)}}}""";
        string within =
            ", \"predicate\": " + Compare("lessThan", Field("id"), Integer(4));

        foreach (string over in new[] { "", Partition, Moving })
        {
            foreach (string name in new[] { "median", "mode" })
            {
                Translation.Fails(
                    _database,
                    Plain([Statistic(name, type, moved, true, null, over)])
                );
                _ = Translation.Translated(
                    _database,
                    Plain([Statistic(name, type, moved, true, null, within + over)])
                );
            }
        }
    }

    // The mean of a constant is its value, beside the statistics of one.
    [Fact]
    public void AverageOfAConstantIsItsValue()
    {
        string average =
            $$"""{"operator": "average", "type": {{Type("decimal")}}, "selector": {{Integer(
            7
        )}}}""";

        _ = Translation.Translated(
            _database,
            Query(
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "groupBy": [{"alias": "g", "expression": {{Field("grp")}}}],
                  "select": [{"alias": "value", "expression": {{average}}}],
                  "orderBy": [{"expression": {"key": "g", "type": {{Type(
                    "string",
                    true
                )}} } }]
                }
                """
            )
        );
    }

    private static string Partition => Over(null, null);

    private static string Growing => Over("all", null);

    private static string Moving => Over(2, 1);

    private static string Failing =>
        $$"""{"operator": "integerDivide", "type": {{Type(
            "integer",
            true
        )}}, "left": {{Integer(10)}}, "right": {{Field("n")}}}""";

    // Every statistic of a value over every kind of rows.
    private static IEnumerable<PureQLQuery> Queries(
        string type,
        string value,
        bool nullable,
        string rest = ""
    )
    {
        yield return Total(Statistics(type, value, true, rest));
        yield return Grouped(Statistics(type, value, nullable, rest));

        foreach (string over in new[] { "", Partition, Growing, Moving })
        {
            yield return Plain(Statistics(type, value, nullable, rest + over));
        }
    }

    private static IReadOnlyList<string> Statistics(
        string type,
        string value,
        bool nullable,
        string rest
    )
    {
        string[] fractions = ["0", Least, "0.3", "0.5", Most, "1"];
        IEnumerable<string> discrete =
        [
            Statistic("mode", type, value, nullable, null, rest),
            .. fractions.Select(fraction =>
                Statistic(
                    "percentileDiscrete",
                    type,
                    value,
                    nullable,
                    Fraction(fraction),
                    rest
                )
            ),
        ];
        string mean = type == "integer" ? "decimal" : type;

        return type is "string" or "uuid" or "boolean"
            ? [.. discrete]
            :
            [
                .. discrete,
                Statistic("median", mean, value, nullable, null, rest),
                .. fractions.Select(fraction =>
                    Statistic(
                        "percentileContinuous",
                        mean,
                        value,
                        nullable,
                        Fraction(fraction),
                        rest
                    )
                ),
            ];
    }

    private static string Statistic(
        string name,
        string type,
        string value,
        bool nullable,
        string? fraction = null,
        string rest = ""
    )
    {
        return $$"""{"operator": "{{name}}", "type": {{Type(
            type,
            nullable
        )}}, "selector": {{value}}{{(
            fraction is null ? "" : ", \"fraction\": " + fraction
        )}}{{rest}}}""";
    }

    private static string Median(string value, string rest = "")
    {
        return Statistic("median", "decimal", value, true, null, rest);
    }

    private static string Fraction(string fraction)
    {
        return Literal("decimal", "\"" + fraction + "\"");
    }

    // The rows of the group, those before and after the row, or all of them.
    private static string Over(object? preceding, int? following)
    {
        string before = preceding is string all ? $"\"{all}\"" : $"{preceding}";
        string after = following is null ? "" : $$""", "following": {{following}}""";
        string order = preceding is null
            ? ""
            : $$""", "orderBy": [{"expression": {{Field(
                "id"
            )}}}], "frame": {"preceding": {{before}}{{after}}}""";

        return ", \"over\": {\"partitionBy\": [" + Field("grp") + "]" + order + "}";
    }

    private static string Integer(int value)
    {
        return Literal("integer", value.ToString(CultureInfo.InvariantCulture));
    }

    private static string Null(string type)
    {
        return $$"""{"type": {{Type(type, true)}}, "value": null}""";
    }

    private static string Divided(string value, string by)
    {
        return $$"""{"operator": "divide", "type": {{Type(
            "decimal",
            value.Contains("nullable", StringComparison.Ordinal)
        )}}, "values": [{{value}}, {{Literal("integer", by)}}]}""";
    }

    private static string Subtract(string left, string right)
    {
        return $$"""{"operator": "subtract", "type": {{Type(
            "decimal",
            true
        )}}, "values": [{{left}}, {{right}}]}""";
    }

    private static string Compare(string comparison, string left, string right)
    {
        return $$"""{"operator": "{{comparison}}", "type": {"name": "boolean"}, "left": {{left}}, "right": {{right}}}""";
    }

    private static string If(string condition, string then, string otherwise)
    {
        return $$"""{"operator": "if", "type": {{Type(
            "decimal",
            true
        )}}, "condition": {{condition}}, "then": {{then}}, "else": {{otherwise}}}""";
    }

    private static PureQLQuery Total(IReadOnlyList<string> values)
    {
        return Query(
            $$"""{"from": {"entity": "t.readings"}, "aggregate": [{{Columns(values)}}]}"""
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
        return Query(
            $$"""
            {
              "from": {"entity": "t.readings"},
              "groupBy": [{"alias": "g", "expression": {{Field("grp")}}}],
              "select": [{{Columns(values)}}],
              "orderBy": [{"expression": {"key": "g", "type": {{Type(
                "string",
                true
            )}} } }]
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
}
