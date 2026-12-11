using System.Globalization;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using PureQL.CSharp.Model;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// The edges of a range of values: keys at the two ends of an integer and of a
// decimal, further apart than the largest distance of their type, with "all"
// and with the largest distance; fractions of a microsecond over datetimes a
// microsecond apart; "all" over keys that are never null; and distances at and
// around the limits of the calendar and of PostgreSQL's timestamps over dates
// and datetimes, nullable and not, on either side and in either direction.
// Every query gives exactly the interpreter's result in memory. Needs Docker.
public sealed class RangeEdgeTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private const string Least = "-9223372036854775808";

    private const string Greatest = "9223372036854775807";

    private const string Nines = "9999999999999999999999999999";

    private readonly PostgreSqlDatabase _database = database;

    // n, but the least integer in the first reading and the greatest in the
    // second: keys up to 2^64 - 1 apart, and null in the third.
    private static string Integers =>
        If(
            "integer",
            IdIs(1),
            Literal("integer", Least),
            If("integer", IdIs(2), Literal("integer", Greatest), Field("n"), true),
            true
        );

    // amount, but the least decimal in the first reading and the greatest in
    // the second, and null in the fourth and the ninth.
    private static string Decimals =>
        If(
            "decimal",
            IdIs(1),
            Number("-" + Nines),
            If("decimal", IdIs(2), Number(Nines), Field("amount"), true),
            true
        );

    // The first four readings one microsecond after each other, at instants
    // no other reading has; the others as they are stored.
    private static string Instants =>
        If(
            "datetime",
            IdIs(1),
            Instant("2024-01-05T00:00:00Z"),
            If(
                "datetime",
                IdIs(2),
                Instant("2024-01-05T00:00:00.000001Z"),
                If(
                    "datetime",
                    IdIs(3),
                    Instant("2024-01-05T00:00:00.000002Z"),
                    If(
                        "datetime",
                        IdIs(4),
                        Instant("2024-01-05T00:00:00.000003Z"),
                        Field("at"),
                        true
                    ),
                    true
                ),
                true
            ),
            true
        );

    // "All" is every row on that side whose key is not null, however far its
    // key is: the least integer is 2^63 + 5 below 5, further than the largest
    // integer distance. Frames.Numbers writes "all" over an integer key that
    // may be null as the distance 9223372036854775807, which PostgreSQL adds
    // to a bigint key: the rows further away are left out (issue #13). The
    // translator orders a bigint key as a numeric for a distance past a
    // bigint, so the distance is to be one no two integers are apart by.
    [Theory(
        Skip = "Bug (#13): \"all\" over an integer key is the distance "
            + "9223372036854775807, which leaves out the rows further away: count 6 "
            + "for the greatest integer, expected 9"
    )]
    [InlineData("preceding", false)]
    [InlineData("following", true)]
    [InlineData("following", false)]
    [InlineData("preceding", true)]
    public void AllOverIntegersFurtherApartThanAnIntegerReachesEveryRow(
        string side,
        bool descending
    )
    {
        foreach (bool partitioned in new[] { false, true })
        {
            string over = Ranged(
                partitioned,
                Integers,
                descending,
                "{\"" + side + "\": \"all\"}"
            );

            Assert.Equal(QueryExecution.Translated, Same(Count(over)).Execution);
            Assert.Equal(QueryExecution.Translated, Same(Sum(over)).Execution);
        }
    }

    // The same rows written with the largest distance an integer key takes
    // instead of "all": a bound past an integer reaches the end of the
    // partition, but the least integer is still further from 5 than that.
    [Theory]
    [InlineData( /*lang=json,strict*/
        """{"preceding": 9223372036854775807}""",
        false
    )]
    [InlineData( /*lang=json,strict*/
        """{"following": 9223372036854775807}""",
        false
    )]
    [InlineData( /*lang=json,strict*/
        """{"preceding": 9223372036854775807}""",
        true
    )]
    [InlineData( /*lang=json,strict*/
        """{"following": 9223372036854775807}""",
        true
    )]
    [InlineData( /*lang=json,strict*/
        """{"preceding": 9223372036854775807, "following": 9223372036854775807}""",
        false
    )]
    [InlineData( /*lang=json,strict*/
        """{"preceding": 1, "following": 9223372036854775806}""",
        true
    )]
    public void LargestDistanceOverIntegersAtTheEndsOfAnIntegerIsExact(
        string range,
        bool descending
    )
    {
        foreach (string key in new[] { Integers, Coalesce("integer", Integers, "0") })
        {
            string over = Ranged(true, key, descending, range);

            Assert.Equal(QueryExecution.Translated, Same(Count(over)).Execution);
            Assert.Equal(QueryExecution.Translated, Same(Sum(over)).Execution);
        }
    }

    // A value of a tree is nullable whatever the query declares, so a key
    // that is never null (coalesce) is written as one that may be: the same
    // distance, and the same rows left out (issue #13).
    [Theory(
        Skip = "Bug (#13): \"all\" over an integer key that is never null is the "
            + "distance 9223372036854775807 too: count 3 for the least integer "
            + "descending, expected 10"
    )]
    [InlineData("preceding", false)]
    [InlineData("following", false)]
    [InlineData("preceding", true)]
    [InlineData("following", true)]
    public void AllOverIntegersThatAreNeverNullReachesEveryRow(
        string side,
        bool descending
    )
    {
        string over = Ranged(
            false,
            Coalesce("integer", Integers, "0"),
            descending,
            "{\"" + side + "\": \"all\"}"
        );

        Assert.Equal(QueryExecution.Translated, Same(Count(over)).Execution);
    }

    // Two decimals are at most 2 x (10^28 - 1) apart, less than the distance
    // "all" is written as over a decimal key that may be null.
    [Theory]
    [InlineData( /*lang=json,strict*/
        """{"preceding": "all"}""",
        false
    )]
    [InlineData( /*lang=json,strict*/
        """{"following": "all"}""",
        false
    )]
    [InlineData( /*lang=json,strict*/
        """{"preceding": "all"}""",
        true
    )]
    [InlineData( /*lang=json,strict*/
        """{"following": "all"}""",
        true
    )]
    [InlineData( /*lang=json,strict*/
        """{"preceding": {"type": {"name": "decimal"}, "value": "9999999999999999999999999999"}}""",
        false
    )]
    [InlineData( /*lang=json,strict*/
        """{"following": {"type": {"name": "decimal"}, "value": "9999999999999999999999999999"}, "preceding": 1}""",
        true
    )]
    [InlineData( /*lang=json,strict*/
        """{"preceding": {"type": {"name": "decimal"}, "value": "0.0000000000000000000000000001"}}""",
        false
    )]
    public void RangeOverDecimalsAtTheEndsOfADecimalIsExact(string range, bool descending)
    {
        foreach (string key in new[] { Decimals, Coalesce("decimal", Decimals, "\"0\"") })
        {
            string over = Ranged(true, key, descending, range);

            Assert.Equal(QueryExecution.Translated, Same(Count(over)).Execution);
            Assert.Equal(QueryExecution.Translated, Same(Sum(over)).Execution);
        }
    }

    // Seconds are added as datetimeAddSeconds adds them, rounded half away
    // from zero to the microsecond: 0.0000004 reaches no other instant,
    // 0.0000005 the one a microsecond away, 0.0000015 the one two away.
    [Theory]
    [InlineData("0.0000004", 1)]
    [InlineData("0.0000005", 2)]
    [InlineData("0.000001", 2)]
    [InlineData("0.0000014", 2)]
    [InlineData("0.0000015", 3)]
    [InlineData("0.0000024", 3)]
    [InlineData("0.0000025", 4)]
    [InlineData("0.000003", 4)]
    public void FractionOfAMicrosecondIsRoundedAsAddedSecondsAre(
        string seconds,
        int reached
    )
    {
        string distance =
            "{\"seconds\": {\"type\": {\"name\": \"decimal\"}, \"value\": \""
            + seconds
            + "\"}}";

        foreach (bool descending in new[] { false, true })
        {
            foreach (string side in new[] { "preceding", "following" })
            {
                PureQLProjection actual = Same(
                    Count(
                        Ranged(
                            false,
                            Instants,
                            descending,
                            "{\"" + side + "\": " + distance + "}"
                        )
                    )
                );
                bool towardsFirst = descending != (side == "preceding");

                Assert.Equal(QueryExecution.Translated, actual.Execution);
                Assert.Equal(
                    (towardsFirst ? "4" : "1")
                        + " | "
                        + reached.ToString(CultureInfo.InvariantCulture),
                    ResultText.Of(actual, true)[towardsFirst ? 4 : 1]
                );
            }
        }
    }

    // A key that is never null: "all" has no null keys to keep out. Whether
    // PostgreSQL computes it or not, the result is the interpreter's.
    public static TheoryData<string, string, bool> NeverNull
    {
        get
        {
            TheoryData<string, string, bool> data = [];
            string[] keys =
            [
                Coalesce("date", Field("day"), "\"2000-02-29\""),
                Coalesce("datetime", Field("at"), "\"2000-02-29T12:00:00Z\""),
                Coalesce("decimal", Field("amount"), "\"0.5\""),
                Coalesce("integer", Field("n"), "0"),
                Field("id"),
            ];

            foreach (string key in keys)
            {
                foreach (string side in new[] { "preceding", "following" })
                {
                    data.Add(key, "{\"" + side + "\": \"all\"}", false);
                    data.Add(key, "{\"" + side + "\": \"all\"}", true);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(NeverNull))]
    public void AllOverAKeyThatIsNeverNullGivesTheInterpretersResult(
        string key,
        string range,
        bool descending
    )
    {
        foreach (bool partitioned in new[] { false, true })
        {
            string over = Ranged(partitioned, key, descending, range);

            _ = Same(Count(over));
            _ = Same(Sum(over));
            _ = Same(Extreme("min", over));
        }
    }

    // Distances of days, seconds and months at and around what PostgreSQL
    // subtracts from the first day of the calendar within its timestamps, and
    // around the length of the calendar, over the readings' dates and
    // datetimes (0001-01-01 and 9999-12-31 among them), which may be null,
    // and over the same with a value in place of null.
    public static TheoryData<string, string, bool> Calendar
    {
        get
        {
            TheoryData<string, string, bool> data = [];
            string[] days =
            [
                "1",
                "31",
                "366",
                "1721000",
                "1721001",
                "3652058",
                "3652059",
                "3652060",
            ];
            string[] months =
            [
                "1",
                "2",
                "3",
                "12",
                "56000",
                "56001",
                "119987",
                "119988",
                "119989",
            ];
            string[] seconds =
            [
                "1",
                "86400",
                /*lang=json,strict*/
                """{"type": {"name": "decimal"}, "value": "0.5"}""",
                "148694400000",
                "148694400001",
                "315537897599",
                "315537897600",
                "315537897601",
            ];
            (string Key, string Unit, string[] Distances)[] ranges =
            [
                (Field("day"), "days", days),
                (Field("day"), "months", months),
                (Coalesce("date", Field("day"), "\"2000-02-29\""), "days", days),
                (Coalesce("date", Field("day"), "\"2000-02-29\""), "months", months),
                (Field("at"), "seconds", seconds),
                (Field("at"), "months", months),
                (
                    Coalesce("datetime", Field("at"), "\"2000-02-29T12:00:00Z\""),
                    "seconds",
                    seconds
                ),
                (
                    Coalesce("datetime", Field("at"), "\"2000-02-29T12:00:00Z\""),
                    "months",
                    months
                ),
            ];

            foreach ((string key, string unit, string[] distances) in ranges)
            {
                foreach (string distance in distances)
                {
                    foreach (string side in new[] { "preceding", "following" })
                    {
                        string range =
                            "{\"" + side + "\": {\"" + unit + "\": " + distance + "}}";

                        data.Add(key, range, false);
                        data.Add(key, range, true);
                    }
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Calendar))]
    public void DistanceAroundTheLimitsOfTheCalendarGivesTheInterpretersResult(
        string key,
        string range,
        bool descending
    )
    {
        string over = Ranged(false, key, descending, range);

        _ = Same(Count(over));
        _ = Same(Extreme("max", over));
    }

    // A distance with "all" on the other side, and distances of two units
    // of one kind on the two sides.
    [Theory]
    [InlineData( /*lang=json,strict*/
        """{"preceding": {"days": 1721000}, "following": "all"}"""
    )]
    [InlineData( /*lang=json,strict*/
        """{"preceding": "all", "following": {"days": 3652059}}"""
    )]
    [InlineData( /*lang=json,strict*/
        """{"preceding": {"months": 56000}, "following": {"months": 119988}}"""
    )]
    [InlineData( /*lang=json,strict*/
        """{"preceding": {"months": 1}, "following": {"days": 1}}"""
    )]
    [InlineData( /*lang=json,strict*/
        """{"preceding": {"days": 31}, "following": {"months": 1}}"""
    )]
    public void RangeOfTwoSidesOverDatesGivesTheInterpretersResult(string range)
    {
        foreach (bool descending in new[] { false, true })
        {
            foreach (
                string key in new[]
                {
                    Field("day"),
                    Coalesce("date", Field("day"), "\"2000-02-29\""),
                }
            )
            {
                _ = Same(Count(Ranged(true, key, descending, range)));
            }
        }
    }

    // A range in a query that filters its rows, with a predicate on the
    // aggregate: the window holds the rows the query keeps, the predicate
    // filters the rows of the frame.
    [Fact]
    public void RangeOfAFilteredQueryWithAPredicateIsTranslated()
    {
        string over = Ranged(
            true,
            Integers,
            false, /*lang=json,strict*/
            """{"preceding": 9223372036854775807, "following": 2}"""
        );
        string positive = Compare("greaterThan", Field("id"), Literal("integer", "2"));
        PureQLQuery query = Query(
            $$"""
            {
              "from": {"entity": "t.readings"},
              "where": {{Compare("notEqual", Field("id"), Literal("integer", "7"))}},
              "select": [
                {"alias": "id", "expression": {{Field("id")}}},
                {"alias": "value", "expression": {"operator": "count", "type": {{Type(
                "integer"
            )}}, "predicate": {{positive}}, "over": {{over}} } }
              ],
              "orderBy": [{"expression": {{Field("id")}}}]
            }
            """
        );

        Assert.Equal(QueryExecution.Translated, Same(query).Execution);
    }

    private PureQLProjection Same(string value)
    {
        return Same(Valued(value));
    }

    private PureQLProjection Same(PureQLQuery query)
    {
        PureQLProjection actual = new(_database.Rewriting, query);

        Assert.Equal(
            ResultText.Of(new PureQLProjection(PostgreSqlDatabase.InMemory, query), true),
            ResultText.Of(actual, true)
        );

        if (actual.Execution == QueryExecution.InMemory)
        {
            _ = Assert.IsType<NotSupportedException>(actual.FallbackReason);
        }

        return actual;
    }

    private static string Count(string over)
    {
        return $$"""{"operator": "count", "type": {{Type("integer")}}, "over": {{over}}}""";
    }

    private static string Sum(string over)
    {
        return $$"""{"operator": "sum", "type": {{Type("integer")}}, "selector": {{Field("id")}}, "over": {{over}}}""";
    }

    private static string Extreme(string name, string over)
    {
        return $$"""{"operator": "{{name}}", "type": {{Type("integer")}}, "selector": {{Field("id")}}, "over": {{over}}}""";
    }

    // A window over the readings, partitioned by grp or not, in the order of
    // one key, with a range.
    private static string Ranged(
        bool partitioned,
        string key,
        bool descending,
        string range
    )
    {
        string partition = partitioned ? "\"partitionBy\": [" + Field("grp") + "], " : "";
        string direction = descending ? ", \"direction\": \"desc\"" : "";

        return "{"
            + partition
            + "\"orderBy\": [{\"expression\": "
            + key
            + direction
            + "}], \"range\": "
            + range
            + "}";
    }

    private static string IdIs(int id)
    {
        return Compare(
            "equal",
            Field("id"),
            Literal("integer", id.ToString(CultureInfo.InvariantCulture))
        );
    }

    private static string Number(string value)
    {
        return Literal("decimal", "\"" + value + "\"");
    }

    private static string Instant(string value)
    {
        return Literal("datetime", "\"" + value + "\"");
    }

    private static string Compare(string comparison, string left, string right)
    {
        return $$"""{"operator": "{{comparison}}", "type": {"name": "boolean"}, "left": {{left}}, "right": {{right}}}""";
    }

    private static string If(
        string type,
        string condition,
        string then,
        string otherwise,
        bool nullable
    )
    {
        return $$"""{"operator": "if", "type": {{Type(
            type,
            nullable
        )}}, "condition": {{condition}}, "then": {{then}}, "else": {{otherwise}}}""";
    }

    // The value, or a literal of its type where it is null.
    private static string Coalesce(string type, string value, string fallback)
    {
        return $$"""{"operator": "coalesce", "type": {{Type(
            type
        )}}, "values": [{{value}}, {{Literal(type, fallback)}}]}""";
    }
}
