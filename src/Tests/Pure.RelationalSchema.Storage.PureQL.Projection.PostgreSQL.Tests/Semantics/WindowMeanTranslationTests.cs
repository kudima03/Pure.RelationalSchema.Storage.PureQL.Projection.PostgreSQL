using System.Globalization;
using System.Numerics;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using PureQL.CSharp.Model;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// Averages over windows, one exact quotient rounded once to 28 digits,
// translated with the digits the interpreter
// computes in memory: over values of every scale and sign chosen by the id of
// the row, null in some, so that neither side computes them beforehand.
// Needs Docker.
public sealed class WindowMeanTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private readonly PostgreSqlDatabase _database = database;

    // The frames of a window: the partition, all rows, and rows around the
    // current one, of 1 to 10 rows.
    private static string[] Windows =>
        [
            "{\"partitionBy\": [" + Field("grp") + "]}",
            "{\"partitionBy\": [" + Literal("integer", "1") + "]}",
            Framed( /*lang=json,strict*/
                """{"preceding": "all"}"""
            ),
            Framed( /*lang=json,strict*/
                """{"preceding": 2, "following": 4}"""
            ),
            Framed( /*lang=json,strict*/
                """{"following": 6}"""
            ),
        ];

    public static TheoryData<int> Seeds => [.. Enumerable.Range(1, 12)];

    [Theory]
    [MemberData(nameof(Seeds))]
    public void AverageHasTheDigitsOfTheSpecification(int seed)
    {
        string values = Values(new Random(seed));

        _ = Translation.Translated(
            _database,
            Selected([.. Windows.Select(over => Aggregate("average", over, values))])
        );
    }

    // Quotients at the digits that decide the rounding: thirds, sevenths, a
    // half in the 29th digit either side of zero, and a mean rounded up to a
    // power of ten.
    [Theory]
    [InlineData("0.0000000000000000000000000001", "0", "1")]
    [InlineData("0.0000000000000000000000000001", "0", "-1")]
    [InlineData("9999999999999999999999999999", "9999999999999999999999999998", "1")]
    [InlineData("9999999999999999999999999999", "9999999999999999999999999998", "-1")]
    [InlineData("0.9999999999999999999999999999", "1", "1")]
    [InlineData("9.999999999999999999999999999", "9.999999999999999999999999998", "1")]
    [InlineData("8.000000000000000000000000001", "8", "-1")]
    public void MeanOfTwoValuesIsRoundedHalfAwayFromZero(
        string first,
        string second,
        string sign
    )
    {
        string values = If(
            Compare(
                "equal",
                "{\"operator\": \"modulo\", \"type\": "
                    + Type("integer")
                    + ", \"left\": "
                    + Field("id")
                    + ", \"right\": "
                    + Literal("integer", "2")
                    + "}",
                Literal("integer", "0")
            ),
            Row(Signed(first, sign)),
            Row(Signed(second, sign))
        );

        _ = Translation.Translated(
            _database,
            Selected([
                Aggregate(
                    "average",
                    Framed( /*lang=json,strict*/
                        """{"preceding": 1}"""
                    ),
                    values
                ),
                Aggregate(
                    "average",
                    Framed( /*lang=json,strict*/
                        """{"preceding": 2}"""
                    ),
                    values
                ),
            ])
        );
    }

    // The mean of an integer, with a predicate no row of some frames passes,
    // and inside arithmetic, where the translator keeps it a decimal.
    [Fact]
    public void AverageOfIntegersWithAPredicateIsTranslated()
    {
        foreach (string over in Windows)
        {
            string mean =
                "{\"operator\": \"average\", \"type\": "
                + Type("decimal", true)
                + ", \"selector\": "
                + Field("n")
                + ", \"predicate\": "
                + Compare("greaterThan", Field("id"), Literal("integer", "3"))
                + ", \"over\": "
                + over
                + "}";

            IReadOnlyList<string> rows = Translation.Translated(
                _database,
                Selected([
                    mean,
                    "{\"operator\": \"add\", \"type\": "
                        + Type("decimal", true)
                        + ", \"values\": ["
                        + mean
                        + ", "
                        + Dec("100")
                        + "]}",
                ])
            );

            Assert.Equal(11, rows.Count);
        }
    }

    [Theory]
    [InlineData("date", "day")]
    [InlineData("datetime", "at")]
    [InlineData("time", "clock")]
    public void MeanOfDatesAndTimesIsTheSpecifications(string type, string field)
    {
        _ = Translation.Translated(
            _database,
            Selected([
                .. Windows.Select(over =>
                    "{\"operator\": \"average\", \"type\": "
                    + Type(type, true)
                    + ", \"selector\": "
                    + Field(field)
                    + ", \"over\": "
                    + over
                    + "}"
                ),
            ])
        );
    }

    // PostgreSQL rounds the quotients an average is of at another digit.
    [Fact]
    public void AverageOfQuotientsRunsInMemory()
    {
        string quotient =
            "{\"operator\": \"divide\", \"type\": "
            + Type("decimal")
            + ", \"values\": ["
            + Field("id")
            + ", "
            + Literal("integer", "7")
            + "]}";

        _ = Translation.Refused(
            _database,
            Selected([Aggregate("average", Windows[0], Nullable(quotient))])
        );
    }

    // The same quotients read from a column of a subquery: selected as it is,
    // through a window of its own, or of a group.
    [Theory]
    [InlineData("quotient", false)]
    [InlineData("sum", false)]
    [InlineData("mean", true)]
    [InlineData("id", true)]
    public void AverageOfAColumnOfQuotientsRunsInMemory(string column, bool translated)
    {
        string quotient =
            "{\"operator\": \"divide\", \"type\": "
            + Type("decimal")
            + ", \"values\": ["
            + Field("id")
            + ", "
            + Literal("integer", "7")
            + "]}";
        string all = "{\"partitionBy\": [" + Literal("integer", "1") + "]}";
        string read =
            "{\"source\": \"s\", \"field\": \""
            + column
            + "\", \"type\": "
            + Type(column == "id" ? "integer" : "decimal")
            + "}";
        string id = /*lang=json,strict*/
            """{"source": "s", "field": "id", "type": {"name": "integer"}}""";
        PureQLQuery query = Query(
            $$"""
            {
              "subqueries": [{"name": "s", "query": {
                "from": {"entity": "t.readings"},
                "select": [
                  {"alias": "id", "expression": {{Field("id")}}},
                  {"alias": "quotient", "expression": {{quotient}}},
                  {"alias": "sum", "expression": {{NonNull("sum", quotient, all)}}},
                  {"alias": "mean", "expression": {{NonNull("average", Field("id"), all)}}}
                ]
              } }],
              "from": {"subquery": "s"},
              "select": [
                {"alias": "id", "expression": {{id}}},
                {"alias": "value", "expression": {{NonNull(
                "average",
                read,
                "{\"orderBy\": [{\"expression\": "
                    + id
                    + "}], \"frame\": {\"preceding\": 2}}"
            )}} }
              ],
              "orderBy": [{"expression": {{id}}}]
            }
            """
        );

        _ = translated
            ? Translation.Translated(_database, query)
            : Translation.Refused(_database, query);
    }

    private static string NonNull(string name, string selector, string over)
    {
        return "{\"operator\": \""
            + name
            + "\", \"type\": "
            + Type("decimal")
            + ", \"selector\": "
            + selector
            + ", \"over\": "
            + over
            + "}";
    }

    private static string Null =>
        "{\"type\": " + Type("decimal", true) + ", \"value\": null}";

    private static string Aggregate(string name, string over, string selector)
    {
        return "{\"operator\": \""
            + name
            + "\", \"type\": "
            + Type("decimal", true)
            + ", \"selector\": "
            + selector
            + ", \"over\": "
            + over
            + "}";
    }

    private static string Framed(string frame)
    {
        return "{\"orderBy\": [{\"expression\": "
            + Field("id")
            + "}], \"frame\": "
            + frame
            + "}";
    }

    // The value of a row by its id, null for some: if(id = 1, v1, if(id = 2,
    // ...)).
    private static string Values(Random random)
    {
        string values = Null;

        for (int id = 1; id <= 10; id++)
        {
            values = If(
                Compare(
                    "equal",
                    Field("id"),
                    Literal("integer", id.ToString(CultureInfo.InvariantCulture))
                ),
                random.Next(6) == 0 ? Null : Dec(Number(random)),
                values
            );
        }

        return values;
    }

    // A decimal of up to 28 digits, of any of its places, or a small one of
    // few digits.
    private static string Number(Random random)
    {
        int digits = random.Next(3) == 0 ? random.Next(1, 4) : random.Next(1, 29);
        int places = random.Next(2) == 0 ? digits : random.Next(0, 29);
        string text = string.Concat(
            Enumerable.Range(0, digits).Select(_ => (char)('0' + random.Next(10)))
        );
        string mantissa = BigInteger
            .Parse(text, CultureInfo.InvariantCulture)
            .ToString(CultureInfo.InvariantCulture)
            .PadLeft(places + 1, '0');
        string number =
            places == 0 ? mantissa : mantissa[..^places] + "." + mantissa[^places..];
        string shortest = places == 0 ? number : number.TrimEnd('0').TrimEnd('.');

        return random.Next(2) == 0 || shortest == "0" ? shortest : "-" + shortest;
    }

    private static string Signed(string value, string sign)
    {
        return sign == "1" || value == "0" ? value : "-" + value;
    }

    private static string Dec(string value)
    {
        return Literal("decimal", "\"" + value + "\"");
    }

    // The value in every row, nullable.
    private static string Row(string value)
    {
        return Nullable(Dec(value));
    }

    private static string Nullable(string value)
    {
        return If(
            Compare("greaterThan", Field("id"), Literal("integer", "0")),
            value,
            Null
        );
    }

    private static string If(string condition, string then, string otherwise)
    {
        return "{\"operator\": \"if\", \"type\": "
            + Type("decimal", true)
            + ", \"condition\": "
            + condition
            + ", \"then\": "
            + then
            + ", \"else\": "
            + otherwise
            + "}";
    }

    private static string Compare(string comparison, string left, string right)
    {
        return $$"""{"operator": "{{comparison}}", "type": {"name": "boolean"}, "left": {{left}}, "right": {{right}}}""";
    }

    // The readings in the order of id, each with its id and the values.
    private static PureQLQuery Selected(IReadOnlyList<string> values)
    {
        string columns = string.Join(
            ", ",
            values.Select(
                (value, index) =>
                    "{\"alias\": \"v"
                    + index.ToString(CultureInfo.InvariantCulture)
                    + "\", \"expression\": "
                    + value
                    + "}"
            )
        );

        return Query(
            "{\"from\": {\"entity\": \"t.readings\"}, \"select\": [{\"alias\": \"id\", "
                + "\"expression\": "
                + Field("id")
                + "}, "
                + columns
                + "], \"orderBy\": [{\"expression\": "
                + Field("id")
                + "}]}"
        );
    }
}
