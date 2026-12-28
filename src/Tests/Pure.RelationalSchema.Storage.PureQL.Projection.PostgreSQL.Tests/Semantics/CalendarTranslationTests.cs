using Pure.Primitives.Date;
using Pure.Primitives.Number;
using Pure.Primitives.Time;
using Pure.RelationalSchema.Storage.PureQL.Projection.Parameters.Parameter;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using PureQL.CSharp.Model;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;
using DateTime = Pure.Primitives.DateTime.DateTime;
using IParameter = Pure.RelationalSchema.Storage.PureQL.Projection.Parameters.Abstractions.Parameter.IParameter;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// The ISO week, the months between and the time from parts, translated with
// exactly the interpreter's results: the week around every new year of the 400
// years after which the calendar repeats itself, the months between every two
// of the readings and from and to every day of a year, times of parts that
// PostgreSQL computes, rounded to the microsecond, and an error for a part out
// of its range, only for the rows that build a time from it. Needs Docker.
public sealed class CalendarTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private static readonly string K = Column("series", "k", "integer", false);

    private static readonly string V = Column("series", "v", "date", false);

    private readonly PostgreSqlDatabase _database = database;

    [Fact]
    public void WeekAroundEveryNewYearIsTranslatedAsInMemory()
    {
        string[] around =
        [
            .. Enumerable
                .Range(-4, 8)
                .Select(days =>
                    Op(
                        "dateAddDays",
                        "date",
                        ("operand", V),
                        ("days", Literal("integer", $"{days}"))
                    )
                ),
        ];

        IReadOnlyList<string> rows = Translation.Translated(
            _database,
            Series(
                "dateAddMonths",
                "months",
                12,
                400,
                [
                    .. around.Select(day => Op("week", "integer", ("operand", day))),
                    .. around.Select(day => Op("weekYear", "integer", ("operand", day))),
                ]
            )
        );

        Assert.Equal(402, rows.Count);
    }

    [Fact]
    public void WeekOfTheEndsOfTheCalendarIsTranslatedAsInMemory()
    {
        IReadOnlyList<string> weeks = Translation.Translated(
            _database,
            Valued(Op("week", "integer", ("operand", Field("day"))))
        );
        IReadOnlyList<string> years = Translation.Translated(
            _database,
            Valued(Op("weekYear", "integer", ("operand", Field("at"))))
        );

        Assert.Equal("8 | 1", weeks[8]);
        Assert.Equal("9 | 52", weeks[9]);
        Assert.Equal("8 | 1", years[8]);
        Assert.Equal("9 | 9999", years[9]);
    }

    // Every day from the first of January 2024 for more than a year, from and
    // to the end of a long month, a leap day and the ends of the calendar.
    [Fact]
    public void MonthsFromAndToEveryDayOfAYearAreTranslatedAsInMemory()
    {
        string[] ends =
        [
            "2024-01-31",
            "2024-02-29",
            "2023-02-28",
            "2024-11-30",
            "0001-01-01",
            "9999-12-31",
        ];

        IReadOnlyList<string> rows = Translation.Translated(
            _database,
            Series(
                "dateAddDays",
                "days",
                1,
                400,
                [
                    .. ends.Select(end => Months(V, Literal("date", $"\"{end}\""))),
                    .. ends.Select(end => Months(Literal("date", $"\"{end}\""), V)),
                ]
            )
        );

        Assert.Equal(402, rows.Count);
    }

    [Fact]
    public void MonthsBetweenEveryTwoReadingsAreTranslatedAsInMemory()
    {
        string left = Column("x", "id", "integer", false);
        string right = Column("y", "id", "integer", false);

        IReadOnlyList<string> rows = Translation.Translated(
            _database,
            Query(
                $$"""
                {
                  "from": {"entity": "t.readings", "alias": "x"},
                  "joins": [{"kind": "inner", "entity": "t.readings", "alias": "y", "on": {{Op(
                    "greaterThan",
                    "boolean",
                    ("left", right),
                    ("right", Literal("integer", "0"))
                )}}}],
                  "select": [
                    {"alias": "x", "expression": {{left}}},
                    {"alias": "y", "expression": {{right}}},
                    {"alias": "days", "expression": {{Months(
                    Column("x", "day", "date"),
                    Column("y", "day", "date")
                )}}},
                    {"alias": "instants", "expression": {{Op(
                    "datetimeDiffMonths",
                    "integer",
                    ("left", Column("x", "at", "datetime")),
                    ("right", Column("y", "at", "datetime"))
                )}}}
                  ],
                  "orderBy": [{"expression": {{left}}}, {"expression": {{right}}}]
                }
                """
            )
        );

        Assert.Equal(101, rows.Count);
    }

    // The time of day counts: a month from 2024-01-31T10:00:00Z is complete
    // at 10:00:00 of the last day of February, to the microsecond.
    [Fact]
    public void MonthsBetweenInstantsCountTheTimeOfDayAsInMemory()
    {
        string left = Op(
            "datetimeAddSeconds",
            "datetime",
            ("operand", Literal("datetime", "\"2024-02-29T09:59:59.999995Z\"")),
            ("seconds", PerId("\"0.000001\""))
        );

        IReadOnlyList<string> rows = Translation.Translated(
            _database,
            Valued(
                Op(
                    "datetimeDiffMonths",
                    "integer",
                    ("left", left),
                    ("right", Literal("datetime", "\"2024-01-31T10:00:00Z\""))
                )
            )
        );

        Assert.Equal("4 | 0", rows[4]);
        Assert.Equal("5 | 1", rows[5]);
    }

    public static TheoryData<string> Times =>
        [
            Time(Field("id"), Int("0"), Int("0")),
            Time(Int("23"), Field("id"), Dec("59.999999")),
            Time(Int("23"), Int("59"), PerId("\"5.9999995\"")),
            Time(Int("0"), Int("0"), PerId("\"0.0000001\"")),
            Time(Int("0"), Int("0"), PerId("\"0.00000049999999999999999999\"")),
            Time(Int("12"), Field("id"), Dec("0.0000005")),
            Time(Int("7"), Int("5"), Field("id")),
            Time(
                Op("hour", "integer", ("operand", Field("clock"))),
                Op("minute", "integer", ("operand", Field("clock"))),
                Op("second", "integer", ("operand", Field("clock")))
            ),
            Time(Null("integer"), Field("id"), Int("0")),
        ];

    [Theory]
    [MemberData(nameof(Times))]
    public void TimeFromPartsIsTranslatedAsInMemory(string time)
    {
        _ = Translation.Translated(_database, Valued(time));
    }

    public static TheoryData<string> OutOfRange =>
        [
            Time(Add(Field("id"), "14"), Int("0"), Int("0")),
            Time(Add(Field("id"), "-2"), Int("0"), Int("0")),
            Time(Add(Field("id"), "4294967296"), Int("0"), Int("0")),
            Time(Int("24"), Field("id"), Int("0")),
            Time(Int("4294967297"), Field("id"), Int("0")),
            Time(Int("0"), Add(Field("id"), "50"), Int("0")),
            Time(Int("0"), Add(Field("id"), "-2"), Int("0")),
            Time(Field("id"), Int("60"), Int("0")),
            Time(Field("id"), Int("-1"), Int("0")),
            Time(Int("0"), Int("0"), Add(Field("id"), "50")),
            Time(Int("0"), Int("0"), PerId("\"5.99999995\"")),
            Time(Int("0"), Int("0"), PerId("\"-0.0000000000000000000000000001\"")),
            Time(Field("id"), Int("0"), Dec("60")),
            Time(Field("id"), Int("0"), Dec("59.9999995")),
            Time(Field("id"), Int("0"), Dec("-0.0000001")),
            Time(Field("id"), Int("0"), Dec("9999999999999999999999999999")),
        ];

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void PartOutOfItsRangeFailsAsInMemory(string time)
    {
        Translation.Fails(_database, Valued(time));
    }

    // No row builds a time from the part out of range, so none fails, also
    // where the planner could compute it beforehand.
    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void PartOutOfItsRangeOfNoRowDoesNotFail(string time)
    {
        IReadOnlyList<string> rows = Translation.Translated(
            _database,
            Valued(
                Op(
                    "if",
                    "time",
                    (
                        "condition",
                        Op(
                            "greaterThan",
                            "boolean",
                            ("left", Field("id")),
                            ("right", Int("10"))
                        )
                    ),
                    ("then", time),
                    ("else", Literal("time", "\"12:00:00\""))
                )
            )
        );

        Assert.All(
            rows.Skip(1),
            row => Assert.EndsWith("12:00:00", row, StringComparison.Ordinal)
        );
    }

    public static TheoryData<string> OfParameters =>
        [
            Months(Param("day", "date"), Field("day")),
            Months(Field("day"), Param("day", "date")),
            Op(
                "datetimeDiffMonths",
                "integer",
                ("left", Param("at", "datetime")),
                ("right", Field("at"))
            ),
            Time(Param("hour", "integer"), Field("id"), Param("second", "decimal")),
            Time(Field("id"), Param("hour", "integer"), Param("second", "decimal")),
            Op("week", "integer", ("operand", Param("day", "date"))),
        ];

    [Theory]
    [MemberData(nameof(OfParameters))]
    public void FunctionOfAParameterIsTranslatedAsInMemory(string expression)
    {
        Assert.Equal(
            QueryExecution.Translated,
            SameWith(
                expression,
                new Dictionary<string, IParameter>
                {
                    ["day"] = new DateParameter(new Date(new DateOnly(2024, 2, 29))),
                    ["at"] = At(new TimeOnly(10, 0)),
                    ["hour"] = new IntegerParameter(new Long(23)),
                    ["second"] = new DecimalParameter(
                        new Primitives.Number.Decimal(59.9999994m)
                    ),
                }
            )
        );
    }

    // A null part or date makes the result null in every row.
    public static TheoryData<string> OfNullParameters =>
        [
            Months(Param("day", "date", true), Field("day")),
            Months(Field("day"), Param("day", "date", true)),
            Time(Param("hour", "integer", true), Field("id"), Int("0")),
            Time(Field("id"), Int("0"), Param("second", "decimal", true)),
        ];

    [Theory]
    [MemberData(nameof(OfNullParameters))]
    public void FunctionOfANullParameterIsNullAsInMemory(string expression)
    {
        _ = SameWith(
            expression,
            new Dictionary<string, IParameter>
            {
                ["day"] = new NullableDateParameter(),
                ["hour"] = new NullableIntegerParameter(),
                ["second"] = new NullableDecimalParameter(),
            }
        );
    }

    // A datetime parameter finer than a microsecond is no timestamp of
    // PostgreSQL's: the translator refuses it, and every tick counts.
    [Fact]
    public void MonthsFromAnInstantFinerThanAMicrosecondRunInMemory()
    {
        Assert.Equal(
            QueryExecution.InMemory,
            SameWith(
                Op(
                    "datetimeDiffMonths",
                    "integer",
                    ("left", Param("at", "datetime")),
                    ("right", Field("at"))
                ),
                new Dictionary<string, IParameter>
                {
                    ["at"] = At(new TimeOnly(359_999_999_999L)),
                }
            )
        );
    }

    private static DateTimeParameter At(TimeOnly time)
    {
        return new DateTimeParameter(
            new DateTime(new Date(new DateOnly(2024, 3, 31)), new Time(time))
        );
    }

    private QueryExecution SameWith(
        string expression,
        IReadOnlyDictionary<string, IParameter> parameters
    )
    {
        PureQLQuery query = Valued(expression);
        PureQLProjection translated = new(_database.Rewriting, query, parameters);

        Assert.Equal(
            ResultText.Of(
                new PureQLProjection(PostgreSqlDatabase.InMemory, query, parameters),
                true
            ),
            ResultText.Of(translated, true)
        );

        return translated.Execution;
    }

    // A recursive series of dates from 2024-01-01, the day of the reading 6,
    // each the one before plus a number of days or months, and the values of
    // each.
    private static PureQLQuery Series(
        string step,
        string unit,
        int amount,
        int steps,
        IReadOnlyList<string> values
    )
    {
        string seed = Op(
            "coalesce",
            "date",
            false,
            ("values", $"[{Field("day")}, {Literal("date", "\"2000-01-01\"")}]")
        );
        string next = Op(
            step,
            "date",
            ("operand", V),
            (unit, Literal("integer", $"{amount}"))
        );
        string selected = string.Join(
            ", ",
            values.Select(
                (value, index) => $$"""{"alias": "c{{index}}", "expression": {{value}}}"""
            )
        );

        return Query(
            $$"""
            {
              "subqueries": [{"name": "series", "recursive": {
                "seed": {
                  "from": {"entity": "t.readings"},
                  "where": {{Op(
                "equal",
                "boolean",
                ("left", Field("id")),
                ("right", Int("6"))
            )}},
                  "select": [
                    {"alias": "k", "expression": {{Int("0")}}},
                    {"alias": "v", "expression": {{seed}}}
                  ]
                },
                "next": {
                  "from": {"subquery": "series"},
                  "where": {{Op(
                "lessThan",
                "boolean",
                ("left", K),
                ("right", Int($"{steps}"))
            )}},
                  "select": [
                    {"alias": "k", "expression": {{Add(K, "1")}}},
                    {"alias": "v", "expression": {{next}}}
                  ]
                },
                "maxDepth": {{steps + 5}}
              } }],
              "from": {"subquery": "series"},
              "select": [{"alias": "k", "expression": {{K}}}, {{selected}}],
              "orderBy": [{"expression": {{K}}}]
            }
            """
        );
    }

    private static string Months(string left, string right)
    {
        return Op("dateDiffMonths", "integer", ("left", left), ("right", right));
    }

    private static string Time(string hour, string minute, string second)
    {
        return Op(
            "timeFromParts",
            "time",
            ("hour", hour),
            ("minute", minute),
            ("second", second)
        );
    }

    // The id times a decimal.
    private static string PerId(string step)
    {
        return Op(
            "multiply",
            "decimal",
            ("values", $"[{Field("id")}, {Literal("decimal", step)}]")
        );
    }

    private static string Add(string value, string amount)
    {
        return Op("add", "integer", ("values", $"[{value}, {Int(amount)}]"));
    }

    private static string Int(string value)
    {
        return Literal("integer", value);
    }

    private static string Dec(string value)
    {
        return Literal("decimal", $"\"{value}\"");
    }

    private static string Null(string type)
    {
        return $$"""{"type": {{Type(type, true)}}, "value": null}""";
    }

    private static string Param(string name, string type, bool nullable = false)
    {
        return $$"""{"param": "{{name}}", "type": {{Type(type, nullable)}}}""";
    }

    private static string Column(
        string source,
        string field,
        string type,
        bool nullable = true
    )
    {
        return $$"""{"source": "{{source}}", "field": "{{field}}", "type": {{Type(
            type,
            nullable
        )}}}""";
    }

    // The operator's declared type is nullable when one of its operands is, a
    // comparison excepted.
    private static string Op(
        string name,
        string type,
        params (string Name, string Value)[] operands
    )
    {
        return Op(
            name,
            type,
            type != "boolean"
                && operands.Any(operand =>
                    operand.Name != "condition"
                    && operand.Value.Contains(
                        "\"nullable\": true",
                        StringComparison.Ordinal
                    )
                ),
            operands
        );
    }

    private static string Op(
        string name,
        string type,
        bool nullable,
        params (string Name, string Value)[] operands
    )
    {
        return $$"""{"operator": "{{name}}", "type": {{Type(type, nullable)}}"""
            + string.Concat(
                operands.Select(operand => $", \"{operand.Name}\": {operand.Value}")
            )
            + "}";
    }
}
