using Pure.RelationalSchema.ColumnType;
using Pure.RelationalSchema.Storage.Abstractions;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using PureQL.CSharp.Model;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// The functions of a time zone translated with exactly the interpreter's
// results: over clocks set forward, set back, set back over the end of a
// month, by half an hour, by a part of a minute, and over a day the clocks
// left out, in the zone of each row and in a literal one; in every clause; for
// texts that name no zone, and at the ends of the calendar, where the query
// fails as in memory. The instants are those of 1972 to 2024, of rules no
// release of the time zone database is likely to change. Needs Docker.
public sealed class ZoneTranslationTests(ZoneTranslationTests.Database database)
    : IClassFixture<ZoneTranslationTests.Database>
{
    private const string Source = "z.visits";

    private const string FailingSource = "f.visits";

    // Of each row: the zone, null in one; the same, never null; two instants; a
    // local date and time; months.
    private static readonly string[][] Rows =
    [
        .. new string[][]
        {
            ["Europe/Berlin", "2024-03-31 00:59:59.999999", "2023-10-29 01:30:00"],
            ["Europe/Berlin", "2024-03-31 01:00:00", "2024-10-27 00:30:00"],
            ["Europe/Berlin", "2024-10-27 00:30:00", "2024-10-27 01:30:00"],
            ["Europe/Berlin", "2024-10-27 01:00:00", "2020-02-29 12:00:00"],
            ["America/New_York", "2024-11-03 05:30:00", "2024-12-03 06:30:00"],
            ["America/New_York", "2024-11-03 06:30:00.000001", "2025-01-01 04:59:59"],
            ["America/New_York", "2024-03-10 07:00:00", "2024-02-10 07:30:00"],
            ["America/St_Johns", "2009-11-01 02:30:30", "2009-10-01 02:30:15"],
            ["America/St_Johns", "2009-11-01 02:31:00", "2009-10-01 02:30:30"],
            ["America/St_Johns", "2009-11-01 03:30:59", "2008-11-01 02:31:00"],
            ["Pacific/Apia", "2011-12-30 09:59:59", "2011-12-30 10:00:00"],
            ["Pacific/Apia", "2011-12-30 10:00:00", "2011-11-30 09:30:00"],
            ["Australia/Lord_Howe", "2024-04-06 14:45:00", "2024-04-06 15:15:00"],
            ["Australia/Lord_Howe", "2024-10-05 15:30:00", "2024-04-06 15:00:00"],
            ["Asia/Kathmandu", "2024-02-29 18:14:59", "2024-01-31 18:15:00"],
            ["Etc/GMT-3", "2024-12-31 21:00:00", "2024-12-31 20:59:59"],
            ["Africa/Monrovia", "1972-01-07 00:44:29", "1972-01-07 00:44:30"],
            ["Africa/Cairo", "2024-04-25 22:00:00", "2024-10-31 21:30:00"],
            ["UTC", "2024-01-31 10:00:00", "2023-02-28 10:00:00"],
            ["Asia/Tokyo", "", "2024-05-05 05:05:05"],
            ["Asia/Tokyo", "2024-05-05 05:05:05", ""],
            ["", "2024-05-05 05:05:05", "2024-06-05 05:05:05"],
        }.Select(
            (row, index) =>
                new string[]
                {
                    $"{index + 1}",
                    row[0],
                    row[0] == "" ? "UTC" : row[0],
                    row[1],
                    row[2],
                    LocalDates[index % LocalDates.Length],
                    LocalTimes[index % LocalTimes.Length],
                    $"{(index * 5 % 31) - 15}",
                    $"g{index % 3}",
                }
        ),
    ];

    private static string[] LocalDates =>
        ["2024-03-31", "2024-10-27", "2011-12-30", "2024-11-03", "2009-11-01"];

    private static string[] LocalTimes =>
        ["02:30:00", "01:30:00.000001", "00:00:30", "23:59:59.999999"];

    // Rows read one at a time, each of a zone and an instant that fail.
    private static readonly (string Zone, string At)[] Failing =
    [
        ("Nowhere", ""),
        ("US/Eastern", "2024-05-05 05:05:05"),
        ("europe/berlin", "2024-05-05 05:05:05"),
        ("GMT", "2024-05-05 05:05:05"),
        ("EST", "2024-05-05 05:05:05"),
        ("Etc/UTC", "2024-05-05 05:05:05"),
        ("UTC+3", "2024-05-05 05:05:05"),
        ("+03:00", "2024-05-05 05:05:05"),
        ("Europe/Berlin ", "2024-05-05 05:05:05"),
        ("Nowhere", "2024-05-05 05:05:05"),
        ("America/New_York", "0001-01-01 00:00:00"),
        ("Asia/Tokyo", "0001-01-01 00:00:00"),
        ("Asia/Tokyo", "9999-12-31 20:00:00"),
        ("UTC", "9999-12-20 20:00:00"),
    ];

    private static readonly string Zone = Column("zone", "string", true);

    private static readonly string Sure = Column("sure", "string");

    private static readonly string At = Column("at", "datetime", true);

    private static readonly string Other = Column("other", "datetime", true);

    private static readonly string Id = Column("id", "integer");

    private static readonly string Grp = Column("grp", "string");

    private static readonly string Berlin = Literal("string", "\"Europe/Berlin\"");

    private static readonly string Count =
        $$"""{"operator": "count", "type": {{Type("integer")}} }""";

    private readonly Database _database = database;

    private static readonly string[] Names =
    [
        "asDate",
        "asTime",
        "year",
        "quarter",
        "month",
        "day",
        "dayOfWeek",
        "dayOfYear",
        "week",
        "weekYear",
        "hour",
        "minute",
        "second",
        "startOfYear",
        "startOfQuarter",
        "startOfMonth",
        "startOfWeek",
        "startOfDay",
        "startOfHour",
        "startOfMinute",
        "asDatetime",
        "datetimeFromParts",
        "datetimeAddMonths",
        "datetimeDiffMonths",
    ];

    public static TheoryData<string> Functions => [.. Names];

    [Theory]
    [MemberData(nameof(Functions))]
    public void FunctionInTheZoneOfEachRowIsTranslated(string function)
    {
        Same(QueryExecution.Translated, Valued(InZone(function, Zone, true)));
        Same(QueryExecution.Translated, Valued(InZone(function, Sure, true)));
    }

    [Theory]
    [MemberData(nameof(Functions))]
    public void FunctionInALiteralZoneIsTranslated(string function)
    {
        foreach (string zone in Rows.Select(row => row[2]).Distinct())
        {
            if (zone != "UTC")
            {
                Same(
                    QueryExecution.Translated,
                    Valued(InZone(function, Literal("string", $"\"{zone}\""), true))
                );
            }
        }
    }

    public static TheoryData<string, string> Clauses =>
        new()
        {
            { "where", Valued(Id, $"\"where\": {IsNotNull(Months(At))},") },
            { "order", Valued(Id, order: Months(At)) },
            { "max over all rows", Valued(Of("max", "integer", Months(At))) },
            { "nested in the operand", Valued(Months(Added(At, Months(At)))) },
            { "nested", Valued(Months(StartOfMonth(At))) },
            { "nested in the months added", Valued(Added(Added(At))) },
            { "group", Grouped(Months(At), "integer") },
            { "group of a period", Grouped(StartOfMonth(At), "datetime") },
            { "max", Aggregated(Of("max", "integer", Months(At))) },
            { "months of an aggregate", Aggregated(Months(Of("min", "datetime", At))) },
            {
                "window",
                Valued(
                    Of(
                        "max",
                        "integer",
                        Months(At),
                        $$""", "over": {"partitionBy": [{{Grp}}]}"""
                    )
                )
            },
            {
                "beside a window",
                Valued(
                    Months(At),
                    order: $$"""{"operator": "rowNumber", "type": {{Type("integer")}}, "over": {"orderBy": [{"expression": {{StartOfMonth(At)}} }, {"expression": {{Id}} }]} }"""
                )
            },
            { "months of a key", Keyed(At, Months(Key("k", "datetime"))) },
            {
                "months of a computed key",
                Keyed(StartOfMonth(At), Months(Key("k", "datetime")))
            },
            {
                "having",
                Keyed(
                    StartOfMonth(At),
                    Count,
                    $"\"having\": {IsNotNull(Months(Key("k", "datetime")))},"
                )
            },
            { "subquery of groups", OverGroups(StartOfMonth(At)) },
        };

    [Theory]
    [MemberData(nameof(Clauses))]
    public void MonthsInAZoneAreTranslatedInEveryClause(string clause, string json)
    {
        Assert.NotEmpty(clause);
        Same(QueryExecution.Translated, json);
    }

    // The months between keys that are periods of a zone themselves would be a
    // statement of megabytes (LocalMonths).
    [Fact]
    public void MonthsBetweenPeriodsOfKeysRunInMemory()
    {
        Same(
            QueryExecution.InMemory,
            Keyed(At, Months(StartOfMonth(Key("k", "datetime"))))
        );
    }

    // PostgreSQL knows most of these texts as zones; the specification does not.
    [Theory]
    [InlineData("US/Eastern")]
    [InlineData("europe/berlin")]
    [InlineData("GMT")]
    [InlineData("EST")]
    [InlineData("Etc/UTC")]
    [InlineData("UTC+3")]
    [InlineData("+03:00")]
    [InlineData("Europe/Berlin ")]
    [InlineData("Nowhere")]
    public void TextThatNamesNoZoneFailsAsInMemory(string zone)
    {
        Assert.All(
            Names,
            function => Fails(One((zone, "2024-05-05 05:05:05"), function))
        );
    }

    [Theory]
    [InlineData("0001-01-01 00:00:00", "America/New_York", "startOfDay")]
    [InlineData("0001-01-01 00:00:00", "America/New_York", "datetimeDiffMonths")]
    [InlineData("0001-01-01 00:00:00", "Asia/Tokyo", "startOfDay")]
    [InlineData("9999-12-31 20:00:00", "Asia/Tokyo", "asDate")]
    [InlineData("9999-12-31 20:00:00", "Asia/Tokyo", "datetimeDiffMonths")]
    [InlineData("9999-12-20 20:00:00", "UTC", "datetimeAddMonths")]
    public void LocalTimeOutOfTheCalendarFailsAsInMemory(
        string at,
        string zone,
        string function
    )
    {
        Fails(One((zone, at), function));
    }

    // A null instant is not read in its zone, nor one a condition leaves out.
    [Fact]
    public void TextThatNamesNoZoneIsReadOnlyWhereItIsReached()
    {
        Same(QueryExecution.Translated, One(("Nowhere", ""), "startOfDay"));
        Same(
            QueryExecution.Translated,
            Valued(
                    $$"""
                    {"operator": "if", "type": {{Type("datetime", true)}},
                     "condition": {"operator": "greaterThan", "type": {{Type("boolean")}},
                       "left": {{Id}}, "right": {{Literal("integer", "100")}} },
                     "then": {{InZone("startOfDay", Sure, true)}},
                     "else": {{At}} }
                    """
                )
                .Replace(Source, FailingSource, StringComparison.Ordinal)
        );
    }

    // The clocks of the session are not those of the query.
    [Fact]
    public void ZoneOfTheSessionChangesNothing()
    {
        _database.Run("SET TimeZone = 'Pacific/Kiritimati'");

        try
        {
            Assert.All(
                Names,
                function =>
                    Same(QueryExecution.Translated, Valued(InZone(function, Zone, true)))
            );
        }
        finally
        {
            _database.Run("RESET TimeZone");
        }
    }

    private void Same(QueryExecution execution, string json)
    {
        PureQLQuery query = Query(json);
        PureQLProjection translated = new(_database.Stored, query);
        IReadOnlyList<string> rows = ResultText.Of(translated, true);

        Assert.Equal(ResultText.Of(new PureQLProjection(InMemory, query), true), rows);
        Assert.Equal(execution, translated.Execution);
    }

    private void Fails(string json)
    {
        PureQLQuery query = Query(json);
        PureQLProjection translated = new(_database.Stored, query);

        _ = Assert.ThrowsAny<Exception>(() =>
            new PureQLProjection(InMemory, query).ToList()
        );
        _ = Assert.ThrowsAny<Exception>(() => translated.ToList());
        Assert.NotEqual(QueryExecution.InMemory, translated.Execution);
    }

    // The function over one of the failing rows alone.
    private static string One((string Zone, string At) row, string function)
    {
        int id = Array.IndexOf(Failing, row) + 1;

        Assert.NotEqual(0, id);

        return Valued(
                InZone(function, Sure, true),
                $$"""
                "where": {"operator": "equal", "type": {{Type("boolean")}},
                  "left": {{Id}}, "right": {{Literal("integer", $"{id}")}} },
                """
            )
            .Replace(Source, FailingSource, StringComparison.Ordinal);
    }

    private static IReadOnlyList<IStoredSchemaDataSet> InMemory { get; } =
    [
        Table("z", Rows),
        Table(
            "f",
            [
                .. Failing.Select(
                    (row, index) =>
                        new string[]
                        {
                            $"{index + 1}",
                            row.Zone,
                            row.Zone,
                            row.At,
                            row.At,
                            "2024-05-05",
                            "05:05:05",
                            "3",
                            "g",
                        }
                ),
            ]
        ),
    ];

    private static IStoredSchemaDataSet Table(string schema, string[][] rows)
    {
        return new InlineTable(
            schema,
            "visits",
            ("id", new LongColumnType()),
            ("zone", new StringColumnType()),
            ("sure", new StringColumnType()),
            ("at", new DateTimeColumnType()),
            ("other", new DateTimeColumnType()),
            ("day", new DateColumnType()),
            ("clock", new TimeColumnType()),
            ("n", new LongColumnType()),
            ("grp", new StringColumnType())
        ).With(rows);
    }

    private static string Column(string field, string type, bool nullable = false)
    {
        return $$"""{"source": "{{Source}}", "field": "{{field}}", "type": {{Type(
            type,
            nullable
        )}} }""";
    }

    private static string InZone(string function, string zone, bool nullable)
    {
        string type = function switch
        {
            "asDate" => "date",
            "asTime" => "time",
            "asDatetime" or "datetimeFromParts" or "datetimeAddMonths" => "datetime",
            _ => function.StartsWith("startOf", StringComparison.Ordinal)
                ? "datetime"
                : "integer",
        };
        string operands = function switch
        {
            "asDatetime" => $"\"operand\": {Column("day", "date", nullable)}",
            "datetimeFromParts" =>
                $"\"date\": {Column("day", "date", nullable)}, \"time\": {Column(
                    "clock",
                    "time",
                    nullable
                )}",
            "datetimeAddMonths" =>
                $"\"operand\": {At}, \"months\": {Column("n", "integer")}",
            "datetimeDiffMonths" => $"\"left\": {At}, \"right\": {Other}",
            _ => $"\"operand\": {At}",
        };

        return $$"""{"operator": "{{function}}", "type": {{Type(
            type,
            nullable
        )}}, {{operands}}, "zone": {{zone}} }""";
    }

    private static string Months(string right)
    {
        return $$"""
            {"operator": "datetimeDiffMonths", "type": {{Type("integer", true)}},
             "left": {{Literal("datetime", "\"2019-03-31T01:30:00Z\"")}},
             "right": {{right}}, "zone": {{Berlin}} }
            """;
    }

    private static string StartOfMonth(string operand)
    {
        return $$"""
            {"operator": "startOfMonth", "type": {{Type("datetime", true)}},
             "operand": {{operand}}, "zone": {{(operand == At ? Sure : Berlin)}} }
            """;
    }

    private static string Added(string operand, string? months = null)
    {
        return $$"""
            {"operator": "datetimeAddMonths", "type": {{Type("datetime", true)}},
             "operand": {{operand}}, "months": {{months ?? Column("n", "integer")}},
             "zone": {{Sure}} }
            """;
    }

    private static string IsNotNull(string value)
    {
        return $$"""
            {"operator": "notEqual", "type": {{Type("boolean")}}, "left": {{value}},
             "right": {"type": {{Type("integer", true)}}, "value": null} }
            """;
    }

    private static string Of(
        string aggregate,
        string type,
        string selector,
        string over = ""
    )
    {
        return $$"""
            {"operator": "{{aggregate}}", "type": {{Type(type, true)}},
             "selector": {{selector}}{{over}} }
            """;
    }

    private static string Key(string key, string type)
    {
        return $$"""{"key": "{{key}}", "type": {{Type(type, true)}} }""";
    }

    private static string Valued(string value, string clauses = "", string? order = null)
    {
        return $$"""
            {
              "from": {"entity": "{{Source}}"},
              {{clauses}}
              "select": [
                {"alias": "id", "expression": {{Id}} },
                {"alias": "value", "expression": {{value}} }
              ],
              "orderBy": [{"expression": {{order ?? Id}} }, {"expression": {{Id}} }]
            }
            """;
    }

    private static string Grouped(string key, string type)
    {
        return $$"""
            {
              "from": {"entity": "{{Source}}"},
              "groupBy": [{"alias": "k", "expression": {{key}} }],
              "select": [
                {"alias": "k", "expression": {{Key("k", type)}} },
                {"alias": "count", "expression": {{Count}} }
              ],
              "orderBy": [{"column": "k"}]
            }
            """;
    }

    private static string Keyed(string key, string value, string clauses = "")
    {
        return $$"""
            {
              "from": {"entity": "{{Source}}"},
              "groupBy": [{"alias": "k", "expression": {{key}} }],
              {{clauses}}
              "select": [
                {"alias": "k", "expression": {{Key("k", "datetime")}} },
                {"alias": "value", "expression": {{value}} }
              ],
              "orderBy": [{"column": "k"}]
            }
            """;
    }

    private static string Aggregated(string value)
    {
        return $$"""
            {
              "from": {"entity": "{{Source}}"},
              "groupBy": [{"alias": "g", "expression": {{Grp}} }],
              "select": [
                {"alias": "g", "expression": {"key": "g", "type": {{Type("string")}} } },
                {"alias": "value", "expression": {{value}} }
              ],
              "orderBy": [{"column": "g"}]
            }
            """;
    }

    private static string OverGroups(string key)
    {
        string k =
            $$"""{"source": "s", "field": "k", "type": {{Type("datetime", true)}} }""";

        return $$"""
            {
              "subqueries": [{"name": "s", "query": {
                "from": {"entity": "{{Source}}"},
                "groupBy": [{"alias": "k", "expression": {{key}} }],
                "select": [{"alias": "k", "expression": {{Key("k", "datetime")}} }]
              } }],
              "from": {"subquery": "s"},
              "where": {{IsNotNull(Months(k))}},
              "select": [
                {"alias": "k", "expression": {{k}} },
                {"alias": "value", "expression": {{Months(k)}} }
              ],
              "orderBy": [{"column": "k"}]
            }
            """;
    }

    // The tables stored in one database, for every test of the class.
    public sealed class Database : IDisposable
    {
        private readonly PostgreSqlDatabase _database = new();

        private readonly Lazy<IReadOnlyList<IStoredSchemaDataSet>> _stored;

        public Database()
        {
            _stored = new Lazy<IReadOnlyList<IStoredSchemaDataSet>>(() =>
                [.. InMemory.Select(_database.Rewritten)]
            );
        }

        public IReadOnlyList<IStoredSchemaDataSet> Stored => _stored.Value;

        public void Run(string statement)
        {
            _ = Stored;
            _database.Run(statement);
        }

        public void Dispose()
        {
            _database.Dispose();
        }
    }
}
