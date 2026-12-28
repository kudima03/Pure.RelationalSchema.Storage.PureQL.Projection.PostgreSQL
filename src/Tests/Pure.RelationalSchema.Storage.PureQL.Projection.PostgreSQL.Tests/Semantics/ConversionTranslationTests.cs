using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using PureQL.CSharp.Model;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// The conversions between a value and its text over texts a cast of PostgreSQL
// takes and the specification does not, and over decimals whose arithmetic has
// more digits than a decimal: translated with exactly the interpreter's result
// in memory, whatever the settings of the session, or failing in both, or left
// in memory. Needs Docker.
public sealed class ConversionTranslationTests(ConversionDatabase database)
    : IClassFixture<ConversionDatabase>
{
    private const string Largest = "9999999999999999999999999999";

    private readonly ConversionDatabase _database = database;

    public static TheoryData<string> Types =>
        ["integer", "decimal", "boolean", "date", "time", "datetime", "uuid"];

    // tryAs... of every text, and its value written again, which is the text.
    [Theory]
    [MemberData(nameof(Types))]
    public void TextIsReadWhereItIsTheLiteralOfTheType(string type)
    {
        IReadOnlyList<string> rows = Ran(Read(type), QueryExecution.Translated);

        Assert.True(
            rows.Count(row => !row.EndsWith(" |  | ", StringComparison.Ordinal)) > 2
        );
    }

    // DateStyle, IntervalStyle and TimeZone change what a cast of PostgreSQL
    // writes, and DateStyle what it reads.
    [Theory]
    [MemberData(nameof(Types))]
    public void SettingsOfTheSessionChangeNoText(string type)
    {
        try
        {
            _ = _database.Rewriting;
            _database.Run(
                "SET DateStyle = 'German, DMY'; SET IntervalStyle = 'sql_standard'; "
                    + "SET TimeZone = 'Pacific/Kiritimati'; "
                    + "SET extra_float_digits = 0;"
            );
            _ = Ran(Read(type), QueryExecution.Translated);
            _ = Ran(Valued(AsString(Field("amount"), true)), QueryExecution.Translated);
        }
        finally
        {
            _database.Run(
                "RESET DateStyle; RESET IntervalStyle; RESET TimeZone; "
                    + "RESET extra_float_digits;"
            );
        }
    }

    public static TheoryData<string, string> Wrong =>
        new()
        {
            { "asInteger", "integer" },
            { "asDecimal", "decimal" },
            { "asBoolean", "boolean" },
            { "asDate", "date" },
            { "asTime", "time" },
            { "asDatetime", "datetime" },
            { "asUuid", "uuid" },
        };

    // The labels are literals of no type: as... fails for a row that evaluates
    // it, and only for one.
    [Theory]
    [MemberData(nameof(Wrong))]
    public void TextThatIsNoLiteralFailsWhereItIsRead(string name, string type)
    {
        string read = Op(name, type, false, ("operand", Field("label")));
        string never = Op(
            "if",
            type,
            true,
            ("condition", Compare("lessThan", Field("id"), Literal("integer", "0"))),
            ("then", read),
            ("else", "{\"type\": " + Type(type, true) + ", \"value\": null}")
        );

        Fails(Valued(read));
        _ = Ran(Valued(never), QueryExecution.Translated);
    }

    // The only row of an inline subquery is a constant of the statement, which
    // PostgreSQL computes with while it plans, also what no row reads.
    [Fact]
    public void TextOfAnInlineRowIsReadOnlyWhereItIsEvaluated()
    {
        string text = Source("r", "k", "string");
        string none = Compare("lessThan", Source("r", "n", "integer"), Integer("0"));
        string all = Compare("greaterThan", Source("r", "n", "integer"), Integer("0"));

        PureQLQuery Of(string where)
        {
            return Query(
                $$"""
                {
                  "subqueries": [{"name": "r", "rows": [[
                    {"alias": "n", "expression": {{Integer("1")}}},
                    {"alias": "k", "expression": {{Literal("string", "\"gold\"")}}}
                  ]]}],
                  "from": {"entity": "t.readings"},
                  "joins": [{"kind": "inner", "subquery": "r", "on": {{where}}}],
                  "select": [{"alias": "v", "expression": {{Op(
                    "asInteger",
                    "integer",
                    false,
                    ("operand", text)
                )}}}]
                }
                """
            );
        }

        _ = Assert.Single(Ran(Of(none), QueryExecution.Translated));
        Fails(Of(all));
    }

    // Decimals of up to 28 digits, whose result has more: rounded once, half
    // away from zero, at every operation.
    [Theory]
    [InlineData("add")]
    [InlineData("subtract")]
    [InlineData("multiply")]
    [InlineData("divide")]
    public void ArithmeticIsRoundedAsTheSpecificationRoundsItInAText(string name)
    {
        string one = Arithmetic(name, Amount("left"), Amount("right"));
        string two = Arithmetic("subtract", one, Amount("right"));
        string rounded = Op(
            "round",
            "decimal",
            false,
            ("operand", one),
            ("digits", Integer("2"))
        );

        _ = Ran(
            Query(
                $$"""
                {
                  "from": {"entity": "a.amounts"},
                  "select": [
                    {"alias": "left", "expression": {{Source(
                    "a.amounts",
                    "left",
                    "string"
                )}}},
                    {"alias": "right", "expression": {{Source(
                    "a.amounts",
                    "right",
                    "string"
                )}}},
                    {"alias": "one", "expression": {{AsString(one)}}},
                    {"alias": "two", "expression": {{AsString(two)}}},
                    {"alias": "rounded", "expression": {{AsString(rounded)}}}
                  ],
                  "orderBy": [{"expression": {{Source("a.amounts", "id", "integer")}}}]
                }
                """
            ),
            QueryExecution.Translated
        );
    }

    [Theory]
    [InlineData("add", Largest, "0.4", true)]
    [InlineData("add", Largest, "0.5", false)]
    [InlineData("subtract", "-" + Largest, "0.4", true)]
    [InlineData("subtract", "-" + Largest, "0.5", false)]
    [InlineData("multiply", Largest, "1.000000000000000000000000001", false)]
    [InlineData("multiply", Largest, "-1", true)]
    [InlineData("divide", Largest, "0.9999999999999999999999999999", false)]
    [InlineData("divide", Largest, "-1", true)]
    [InlineData("divide", "1", "0", false)]
    public void ResultOfMoreThan28DigitsFailsInAText(
        string name,
        string left,
        string right,
        bool fits
    )
    {
        PureQLQuery query = Valued(AsString(Arithmetic(name, Row(left), Row(right))));

        if (fits)
        {
            _ = Ran(query, QueryExecution.Translated);
        }
        else
        {
            Fails(query);
        }
    }

    // A cell is rounded to 28 decimal places where it is read, before what is
    // computed with it.
    [Fact]
    public void DoubleOfMorePlacesThanADecimalIsWrittenAsInMemory()
    {
        string value = Source("d.doubles", "value", "decimal");
        string[] values =
        [
            value,
            Arithmetic("multiply", value, Integer("1000")),
            Arithmetic("add", value, value),
            Arithmetic("divide", value, Integer("3")),
        ];

        foreach (string expression in values)
        {
            _ = Ran(
                Query(
                    $$"""
                    {
                      "from": {"entity": "d.doubles"},
                      "select": [
                        {"alias": "id", "expression": {{Source(
                        "d.doubles",
                        "id",
                        "integer"
                    )}}},
                        {"alias": "v", "expression": {{AsString(expression)}}}
                      ],
                      "orderBy": [{"column": "id"}]
                    }
                    """
                ),
                QueryExecution.Translated
            );
        }
    }

    // A date and a datetime PostgreSQL computes beyond the year 9999, where the
    // specification fails, have no text.
    [Theory]
    [InlineData("date", "day", "dateAddDays", "1")]
    [InlineData("date", "day", "dateAddDays", "-1")]
    [InlineData("datetime", "at", "datetimeAddSeconds", "1000000")]
    [InlineData("datetime", "at", "datetimeAddSeconds", "-1")]
    public void TextOfADayOutsideTheCalendarFails(
        string type,
        string field,
        string name,
        string amount
    )
    {
        Fails(
            Valued(
                AsString(
                    Op(
                        name,
                        type,
                        true,
                        ("operand", Field(field)),
                        (type == "date" ? "days" : "seconds", Integer(amount))
                    ),
                    true
                )
            )
        );
    }

    private static string Product =>
        Arithmetic("multiply", Amount("left"), Amount("right"));

    private static string Ratio => Arithmetic("divide", Amount("left"), Amount("right"));

    private static string Seventh =>
        Arithmetic("divide", Amount("left"), Literal("decimal", "\"7\""));

    // What a query makes of the value v of the subquery s, by its place.
    private static readonly Dictionary<string, Func<string, string>> Queries = new()
    {
        ["read"] = value =>
            $$"""
                {
                  "subqueries": [{"name": "s", "query": {{Selected(value)}} }],
                  "from": {"subquery": "s"},
                  "select": [{"alias": "id", "expression": {{Id}}}, {"alias": "v", "expression": {{Written}}}],
                  "orderBy": [{"column": "id"}]
                }
                """,
        ["read of a page of distinct rows"] = value =>
            $$"""
            {
              "subqueries": [
                {"name": "r", "query": {{Selected(
                value,
                "\"distinctBy\": [\"v\"], \"orderBy\": [{\"column\": \"v\"}, {\"column\": \"id\"}], \"pagination\": {\"skip\": 3, \"take\": 90},"
            )}} },
                {"name": "s", "query": {
                  "from": {"subquery": "r"},
                  "select": [
                    {"alias": "id", "expression": {{Source("r", "id", "integer")}}},
                    {"alias": "v", "expression": {{Source("r", "v", "decimal")}}}
                  ]
                } }
              ],
              "from": {"subquery": "s"},
              "select": [{"alias": "id", "expression": {{Id}}}, {"alias": "v", "expression": {{Written}}}],
              "orderBy": [{"column": "id"}]
            }
            """,
        ["read of an outer join"] = value =>
            $$"""
            {
              "subqueries": [{"name": "s", "query": {{Selected(value)}} }],
              "from": {"entity": "a.amounts"},
              "joins": [{"kind": "left", "subquery": "s", "on": {{And(
                Compare("equal", Id, Source("a.amounts", "id", "integer")),
                Compare("lessThan", Id, Integer("20"))
            )}}}],
              "select": [
                {"alias": "id", "expression": {{Source("a.amounts", "id", "integer")}}},
                {"alias": "v", "expression": {{AsString(
                Source("s", "v", "decimal", true),
                true
            )}}}
              ],
              "orderBy": [{"column": "id"}]
            }
            """,
        ["read of a cross join"] = value =>
            $$"""
            {
              "subqueries": [
                {"name": "s", "query": {{Selected(value)}} },
                {"name": "r", "rows": [
                  [{"alias": "k", "expression": {{Integer("1")}}}],
                  [{"alias": "k", "expression": {{Integer("2")}}}]
                ]}
              ],
              "from": {"subquery": "r"},
              "joins": [{"kind": "inner", "subquery": "s", "on": {{Compare(
                "lessThan",
                Source("r", "k", "integer"),
                Id
            )}}}],
              "select": [
                {"alias": "k", "expression": {{Source("r", "k", "integer")}}},
                {"alias": "id", "expression": {{Id}}},
                {"alias": "v", "expression": {{Written}}}
              ],
              "orderBy": [{"column": "k"}, {"column": "id"}]
            }
            """,
        ["read of a union"] = value =>
            $$"""
                {
                  "subqueries": [{"name": "s", "query": {
                    "unionAll": [{{Selected(Amount("right"))}}, {{Selected(value)}}]
                  } }],
                  "from": {"subquery": "s"},
                  "select": [{"alias": "id", "expression": {{Id}}}, {"alias": "v", "expression": {{Written}}}],
                  "orderBy": [{"column": "id"}, {"column": "v"}]
                }
                """,
        ["the key of a group"] = value =>
            $$"""
            {
              "from": {"entity": "a.amounts"},
              "groupBy": [
                {"alias": "id", "expression": {{Source("a.amounts", "id", "integer")}}},
                {"alias": "v", "expression": {{value}}}
              ],
              "select": [
                {"alias": "id", "expression": {"key": "id", "type": {{Type("integer")}} } },
                {"alias": "v", "expression": {{AsString(
                "{\"key\": \"v\", \"type\": " + Type("decimal") + "}"
            )}}}
              ],
              "orderBy": [{"column": "id"}]
            }
            """,
        ["the largest of a group"] = value =>
            $$"""
            {
              "subqueries": [{"name": "s", "query": {{Selected(value)}} }],
              "from": {"subquery": "s"},
              "groupBy": [{"alias": "id", "expression": {{Id}}}],
              "select": [
                {"alias": "id", "expression": {"key": "id", "type": {{Type("integer")}} } },
                {"alias": "v", "expression": {{AsString(
                Op("max", "decimal", false, ("selector", Value))
            )}}}
              ],
              "orderBy": [{"column": "id"}]
            }
            """,
    };

    private static string Id => Source("s", "id", "integer");

    private static string Value => Source("s", "v", "decimal");

    private static string Written => AsString(Value);

    // A value a query below computes: exact, it is rounded where it is written.
    // A quotient it computed is not the specification's to the last digit, nor
    // is a sum that reads a product before it is rounded, and there is nothing
    // to round them from.
    public static TheoryData<string, string, bool> Below
    {
        get
        {
            TheoryData<string, string, bool> data = [];

            foreach (string place in Queries.Keys)
            {
                data.Add(place, Amount("left"), true);
                data.Add(place, Product, true);
                data.Add(place, Arithmetic("add", Amount("left"), Amount("right")), true);
                data.Add(place, If(Product, Amount("left")), true);
                data.Add(place, Coalesced(Amount("left"), Product), true);
                data.Add(place, Rounded(Amount("left")), true);
                data.Add(place, Ratio, false);
                data.Add(place, If(Product, Ratio), false);
                data.Add(place, Rounded(Product), false);
                data.Add(place, Arithmetic("add", Product, Amount("right")), false);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Below))]
    public void ValueOfAQueryBelowIsWrittenWhereItIsExact(
        string place,
        string value,
        bool exact
    )
    {
        _ = Ran(Query(Queries[place](value)), Execution(exact));
    }

    // The operand itself is chosen, or an integer: whatever the row takes is
    // computed as the specification does.
    [Fact]
    public void ChosenAndMixedOperandsAreWrittenAsInMemory()
    {
        string id = Source("a.amounts", "id", "integer");
        string[] values =
        [
            If(Product, Ratio),
            Coalesced(Ratio, Product),
            Arithmetic("add", Rounded(Ratio), id),
            Arithmetic("divide", id, Amount("right")),
            Op("abs", "decimal", false, ("operand", Ratio)),
        ];

        foreach (string value in values)
        {
            _ = Ran(
                Query(Selected(AsString(value), "\"orderBy\": [{\"column\": \"id\"}],")),
                QueryExecution.Translated
            );
        }
    }

    // Decimals of inline rows, as literals of the statement.
    [Fact]
    public void ValueOfAnInlineRowIsWrittenAsInMemory()
    {
        string value = Source("r", "k", "decimal");

        _ = Ran(
            Query(
                $$"""
                {
                  "subqueries": [{"name": "r", "rows": [
                    [{"alias": "k", "expression": {{Literal("decimal", "\"-0.25\"")}}}],
                    [{"alias": "k", "expression": {{Literal(
                    "decimal",
                    "\"1234567890.123456789012345678\""
                )}}}]
                  ]}],
                  "from": {"entity": "t.readings"},
                  "joins": [{"kind": "inner", "subquery": "r", "on": {{Compare(
                    "lessThan",
                    value,
                    Field("id")
                )}}}],
                  "select": [
                    {"alias": "id", "expression": {{Field("id")}}},
                    {"alias": "v", "expression": {{AsString(value)}}},
                    {"alias": "s", "expression": {{AsString(
                    Arithmetic("multiply", value, value)
                )}}}
                  ],
                  "orderBy": [{"column": "id"}]
                }
                """
            ),
            QueryExecution.Translated
        );
    }

    // A value of another row of a window, and the total of one: the previous
    // value is one of the rows' or the default.
    [Theory]
    [InlineData("previous", "operand")]
    [InlineData("sum", "selector")]
    [InlineData("max", "selector")]
    public void ValueOfAWindowIsWrittenAsInMemory(string name, string operand)
    {
        string value = Op(
            name,
            "decimal",
            name == "previous",
            (operand, Amount("left")),
            (
                "over",
                $$"""{"orderBy": [{"expression": {{Source("a.amounts", "id", "integer")}}}]{{(
                    name == "previous" ? "" : ", \"frame\": {\"preceding\": 3}"
                )}} }"""
            )
        );

        _ = Ran(
            Query(
                $$"""
                {
                  "from": {"entity": "a.amounts"},
                  "select": [
                    {"alias": "id", "expression": {{Source(
                    "a.amounts",
                    "id",
                    "integer"
                )}}},
                    {"alias": "v", "expression": {{AsString(value, name == "previous")}}}
                  ],
                  "orderBy": [{"column": "id"}]
                }
                """
            ),
            QueryExecution.Translated
        );
    }

    // The window's values are read from a stored column.
    [Theory]
    [InlineData("previous", "operand")]
    [InlineData("sum", "selector")]
    [InlineData("min", "selector")]
    public void WindowOverAStoredColumnIsWrittenAsInMemory(string name, string operand)
    {
        string value = Op(
            name,
            "decimal",
            name != "sum",
            (operand, Field("amount")),
            (
                "over",
                $$"""{"orderBy": [{"expression": {{Field("id")}}}]{{(
                    name == "previous" ? "" : ", \"frame\": {\"preceding\": 3}"
                )}} }"""
            )
        );

        _ = Ran(Valued(AsString(value, name != "sum")), QueryExecution.Translated);
    }

    // The levels of a recursion may add up what is not rounded: nothing says
    // how a value of one was computed.
    [Fact]
    public void ValueOfARecursionIsWrittenInMemory()
    {
        _ = Ran(
            Query(
                $$"""
                {
                  "subqueries": [{"name": "s", "recursive": {
                    "seed": {{Selected(Amount("left"))}},
                    "next": {
                      "from": {"subquery": "s"},
                      "where": {{Compare("lessThan", Id, Integer("5"))}},
                      "select": [
                        {"alias": "id", "expression": {{Op(
                    "add",
                    "integer",
                    false,
                    ("values", $"[{Id}, {Integer("1")}]")
                )}}},
                        {"alias": "v", "expression": {{Arithmetic("add", Value, Value)}}}
                      ]
                    },
                    "maxDepth": 9
                  } }],
                  "from": {"subquery": "s"},
                  "select": [{"alias": "id", "expression": {{Id}}}, {"alias": "v", "expression": {{Written}}}],
                  "orderBy": [{"column": "id"}, {"column": "v"}]
                }
                """
            ),
            QueryExecution.InMemory
        );
    }

    // Arithmetic so deep that its text would repeat its operands too often, and
    // a rounding to a number of digits each row has.
    [Fact]
    public void ValueWithoutAnExactShapeIsWrittenInMemory()
    {
        string deep = Enumerable
            .Repeat(Literal("decimal", "\"0.1\""), 4)
            .Aggregate(Amount("left"), (sum, term) => Arithmetic("add", sum, term));
        string digits = Op(
            "round",
            "decimal",
            false,
            ("operand", Amount("left")),
            (
                "digits",
                Op(
                    "modulo",
                    "integer",
                    false,
                    ("left", Source("a.amounts", "id", "integer")),
                    ("right", Integer("5"))
                )
            )
        );

        _ = Ran(Written(deep), QueryExecution.InMemory);
        _ = Ran(Written(digits), QueryExecution.InMemory);

        static PureQLQuery Written(string value)
        {
            return Query(
                $$"""
                {
                  "from": {"entity": "a.amounts"},
                  "select": [{"alias": "v", "expression": {{AsString(value)}}}],
                  "orderBy": [{"expression": {{Source("a.amounts", "id", "integer")}}}]
                }
                """
            );
        }
    }

    // The terms of an aggregate and whether its text is written in PostgreSQL: a
    // sum and an average compute their terms again, a quotient too, and an
    // average divides as a quotient does. The average of quotients is too much
    // text, and the smallest of them is a quotient of a row.
    public static TheoryData<string, string, bool> Aggregates =>
        new()
        {
            { "sum", Amount("left"), true },
            { "sum", Product, true },
            { "sum", Seventh, true },
            { "average", Amount("left"), true },
            { "average", Product, true },
            { "average", Seventh, false },
            { "min", Amount("left"), true },
            { "min", Product, true },
            { "min", Seventh, false },
            { "max", Product, true },
            { "median", Amount("left"), false },
        };

    [Theory]
    [MemberData(nameof(Aggregates))]
    public void AggregateIsWrittenAsTheSpecificationComputesIt(
        string name,
        string term,
        bool exact
    )
    {
        string aggregate = Op(name, "decimal", false, ("selector", term));
        string rounded = Op(
            "round",
            "decimal",
            false,
            ("operand", aggregate),
            ("digits", Integer("3"))
        );
        string key = Op(
            "modulo",
            "integer",
            false,
            ("left", Source("a.amounts", "id", "integer")),
            ("right", Integer("97"))
        );

        _ = Ran(
            Query(
                $$"""
                {
                  "from": {"entity": "a.amounts"},
                  "groupBy": [{"alias": "k", "expression": {{key}}}],
                  "select": [
                    {"alias": "k", "expression": {"key": "k", "type": {{Type(
                    "integer"
                )}} } },
                    {"alias": "v", "expression": {{AsString(aggregate)}}},
                    {"alias": "r", "expression": {{AsString(rounded)}}}
                  ],
                  "orderBy": [{"column": "k"}]
                }
                """
            ),
            Execution(exact)
        );
    }

    private static string Selected(string value, string rest = "")
    {
        return $$"""
            {
              "from": {"entity": "a.amounts"},
              {{rest}}
              "select": [
                {"alias": "id", "expression": {{Source("a.amounts", "id", "integer")}}},
                {"alias": "v", "expression": {{value}}}
              ]
            }
            """;
    }

    private static QueryExecution Execution(bool translated)
    {
        return translated ? QueryExecution.Translated : QueryExecution.InMemory;
    }

    private static PureQLQuery Read(string type)
    {
        string text = Source("t.texts", "text", "string");
        string read = Op(
            "tryAs" + char.ToUpperInvariant(type[0]) + type[1..],
            type,
            true,
            ("operand", text)
        );
        string written = type is "uuid" or "integer"
            ? Op("asString", "string", true, ("operand", read))
            : AsString(read, true);

        return Query(
            $$"""
            {
              "from": {"entity": "t.texts"},
              "select": [
                {"alias": "text", "expression": {{text}}},
                {"alias": "read", "expression": {{read}}},
                {"alias": "written", "expression": {{written}}}
              ],
              "orderBy": [{"expression": {{Source("t.texts", "id", "integer")}}}]
            }
            """
        );
    }

    private IReadOnlyList<string> Ran(PureQLQuery query, QueryExecution execution)
    {
        PureQLProjection actual = new(_database.Rewriting, query);
        IReadOnlyList<string> result = ResultText.Of(actual, true);
        IReadOnlyList<string> expected = ResultText.Of(
            new PureQLProjection(ConversionDatabase.InMemory, query),
            true
        );

        Assert.DoesNotContain(expected.Zip(result), row => row.First != row.Second);
        Assert.Equal(expected.Count, result.Count);
        Assert.True(execution == actual.Execution, $"{actual.FallbackReason}");

        return result;
    }

    private void Fails(PureQLQuery query)
    {
        PureQLProjection actual = new(_database.Rewriting, query);

        _ = Assert.ThrowsAny<Exception>(() =>
            new PureQLProjection(ConversionDatabase.InMemory, query).ToList()
        );
        _ = Assert.ThrowsAny<Exception>(() => actual.ToList());
        Assert.Null(actual.FallbackReason);
    }

    private static string Amount(string field)
    {
        return Op(
            "asDecimal",
            "decimal",
            false,
            ("operand", Source("a.amounts", field, "string"))
        );
    }

    private static string AsString(string operand, bool nullable = false)
    {
        return Op("asString", "string", nullable, ("operand", operand));
    }

    private static string Arithmetic(string name, string left, string right)
    {
        return Op(name, "decimal", false, ("values", $"[{left}, {right}]"));
    }

    // A decimal only the rows make a value of PostgreSQL.
    private static string Row(string value)
    {
        return Op(
            "if",
            "decimal",
            false,
            ("condition", Compare("greaterThan", Field("id"), Integer("0"))),
            ("then", Literal("decimal", $"\"{value}\"")),
            ("else", Literal("decimal", "\"1\""))
        );
    }

    // The first value in the rows of an even id, the other in the rest.
    private static string If(string even, string odd)
    {
        return Op(
            "if",
            "decimal",
            false,
            ("condition", Even),
            ("then", even),
            ("else", odd)
        );
    }

    // The same, the first value null in the rest.
    private static string Coalesced(string even, string odd)
    {
        return Op(
            "coalesce",
            "decimal",
            false,
            (
                "values",
                "["
                    + Op(
                        "if",
                        "decimal",
                        true,
                        ("condition", Even),
                        ("then", even),
                        (
                            "else",
                            "{\"type\": " + Type("decimal", true) + ", \"value\": null}"
                        )
                    )
                    + ", "
                    + odd
                    + "]"
            )
        );
    }

    private static string Even =>
        Compare(
            "equal",
            Op(
                "modulo",
                "integer",
                false,
                ("left", Source("a.amounts", "id", "integer")),
                ("right", Integer("2"))
            ),
            Integer("0")
        );

    private static string Rounded(string value)
    {
        return Op(
            "round",
            "decimal",
            false,
            ("operand", value),
            ("digits", Integer("3"))
        );
    }

    private static string Integer(string value)
    {
        return Literal("integer", value);
    }

    private static string Compare(string name, string left, string right)
    {
        return Op(name, "boolean", false, ("left", left), ("right", right));
    }

    private static string And(string left, string right)
    {
        return Op("and", "boolean", false, ("conditions", $"[{left}, {right}]"));
    }

    private static string Source(
        string source,
        string field,
        string type,
        bool nullable = false
    )
    {
        return $$"""{"source": "{{source}}", "field": "{{field}}", "type": {{Type(type, nullable)}} }""";
    }

    private static string Op(
        string name,
        string type,
        bool nullable,
        params (string Name, string Value)[] operands
    )
    {
        return "{\"operator\": \""
            + name
            + "\", \"type\": "
            + Type(type, nullable)
            + string.Concat(
                operands.Select(operand => $", \"{operand.Name}\": {operand.Value}")
            )
            + "}";
    }
}
