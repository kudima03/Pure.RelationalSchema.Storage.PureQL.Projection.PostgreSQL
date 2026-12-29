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
    [Theory]
    [InlineData("value")]
    [InlineData("single")]
    public void DoubleOfMorePlacesThanADecimalIsReadAsInMemory(string field)
    {
        string value = Source("d.doubles", field, "decimal");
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
                        {"alias": "v", "expression": {{AsString(expression)}}},
                        {"alias": "read", "expression": {{expression}}}
                      ],
                      "where": {{Compare(
                        "greaterThanOrEqual",
                        expression,
                        Literal("decimal", "\"-0.0000000000000000000000000002\"")
                    )}},
                      "orderBy": [{"expression": {{expression}}}, {"column": "id"}]
                    }
                    """
                ),
                QueryExecution.Translated
            );
        }
    }

    // The shortest text of a large double is another one in PostgreSQL, where the
    // shortest in .NET is half way between two doubles. A result has 28 digits.
    [Theory]
    [InlineData("value")]
    [InlineData("single")]
    public void LargeDoubleIsReadAsInMemory(string field)
    {
        string value = Source("l.doubles", field, "decimal");
        string most = new('9', 28);

        IReadOnlyList<string> rows = Ran(
            Query(
                $$"""
                {
                  "from": {"entity": "l.doubles"},
                  "select": [
                    {"alias": "id", "expression": {{Source(
                    "l.doubles",
                    "id",
                    "integer"
                )}}},
                    {"alias": "read", "expression": {{value}}},
                    {"alias": "v", "expression": {{AsString(value)}}}
                  ],
                  "where": {{And(
                    Compare("lessThan", value, Literal("decimal", $"\"{most}\"")),
                    Compare("greaterThan", value, Literal("decimal", $"\"-{most}\""))
                )}},
                  "orderBy": [{"expression": {{value}}}, {"column": "id"}]
                }
                """
            ),
            QueryExecution.Translated
        );

        Assert.True(rows.Count > 10_000);
    }

    public static TheoryData<string, int> CellsBeyondTheDecimals
    {
        get
        {
            TheoryData<string, int> cells = [];

            for (int id = 0; id < LargeDoubles.Beyond.Count; id++)
            {
                cells.Add("value", id);
                cells.Add("single", id);
            }

            return cells;
        }
    }

    // The cell is not returned, only compared: reading it fails.
    [Theory]
    [MemberData(nameof(CellsBeyondTheDecimals))]
    public void CellNoDecimalHoldsFails(string field, int id)
    {
        string row = Source("b.doubles", "id", "integer");

        Fails(
            Query(
                $$"""
                {
                  "from": {"entity": "b.doubles"},
                  "select": [{"alias": "id", "expression": {{row}}}],
                  "where": {{And(
                    Compare("equal", row, Integer($"{id}")),
                    Compare(
                        "greaterThan",
                        Source("b.doubles", field, "decimal"),
                        Literal("decimal", "\"0\"")
                    )
                )}}
                }
                """
            )
        );
    }

    // The statement fails only for the rows that read the cell. In memory the scan reads
    // the fields of a query for every row, so there it fails.
    [Theory]
    [InlineData("value")]
    [InlineData("single")]
    public void CellNoDecimalHoldsIsLeftWhereItIsNotRead(string field)
    {
        string id = Source("b.doubles", "id", "integer");
        string value = Op(
            "if",
            "decimal",
            false,
            ("condition", Compare("lessThan", id, Integer("0"))),
            ("then", Source("b.doubles", field, "decimal")),
            ("else", Literal("decimal", "\"1\""))
        );

        PureQLProjection actual = new(
            _database.Rewriting,
            Query(
                $$"""
                {
                  "from": {"entity": "b.doubles"},
                  "select": [
                    {"alias": "id", "expression": {{id}}},
                    {"alias": "v", "expression": {{value}}}
                  ],
                  "orderBy": [{"column": "id"}]
                }
                """
            )
        );

        IReadOnlyList<string> rows = ResultText.Of(actual, true);

        Assert.Equal(
            LargeDoubles.Beyond.Select((_, index) => $"{index} | 1"),
            rows.Skip(1)
        );
        Assert.Equal(QueryExecution.Translated, actual.Execution);
    }

    // One reading of a cell is one expression to PostgreSQL in every condition, so
    // the second join takes the order of the first, whose rows are not sorted again.
    [Theory]
    [InlineData("value")]
    [InlineData("single")]
    public void JoinsByOneCellShareItsOrder(string field)
    {
        string key = Source("a", field, "decimal");

        try
        {
            _ = _database.Rewriting;
            _database.Run("SET enable_hashjoin = off;");
            _ = Ran(
                Query(
                    $$"""
                    {
                      "from": {"entity": "d.doubles", "alias": "a"},
                      "joins": [
                        {"kind": "inner", "entity": "d.doubles", "alias": "b", "on":
                          {{Compare("equal", key, Source("b", field, "decimal"))}} },
                        {"kind": "inner", "entity": "d.doubles", "alias": "c", "on":
                          {{Compare("equal", key, Source("c", field, "decimal"))}} }
                      ],
                      "select": [
                        {"alias": "id", "expression": {{Source("a", "id", "integer")}}}
                      ],
                      "orderBy": [{"column": "id"}]
                    }
                    """
                ),
                QueryExecution.Translated
            );
        }
        finally
        {
            _database.Run("RESET enable_hashjoin;");
        }

        // The nodes below the sort of the result, each with the one after it.
        string plan = _database.LastPlan();
        string[] nodes =
        [
            .. plan.Split('\n')
                .Where(line => line.StartsWith("->", StringComparison.Ordinal)),
        ];

        Assert.Equal(2, nodes.Count(IsJoin));
        Assert.False(
            nodes
                .Zip(nodes.Skip(1))
                .Any(pair =>
                    pair.First.StartsWith("->  Sort", StringComparison.Ordinal)
                    && IsJoin(pair.Second)
                ),
            plan
        );

        static bool IsJoin(string node)
        {
            return node.StartsWith("->  Merge Join", StringComparison.Ordinal);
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

    // A value a query below computes is the specification's, whatever computes
    // it.
    public static TheoryData<string, string> Below
    {
        get
        {
            string[] values =
            [
                Amount("left"),
                Product,
                Arithmetic("add", Amount("left"), Amount("right")),
                If(Product, Amount("left")),
                Coalesced(Amount("left"), Product),
                Rounded(Amount("left")),
                Ratio,
                If(Product, Ratio),
                Rounded(Product),
                Arithmetic("add", Product, Amount("right")),
            ];
            TheoryData<string, string> data = [];

            foreach (string place in Queries.Keys)
            {
                foreach (string value in values)
                {
                    data.Add(place, value);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Below))]
    public void ValueOfAQueryBelowIsWrittenAsInMemory(string place, string value)
    {
        _ = Ran(Query(Queries[place](value)), QueryExecution.Translated);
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

    [Fact]
    public void ValueOfARecursionIsWrittenAsInMemory()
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
            QueryExecution.Translated
        );
    }

    // Arithmetic of any depth, and a rounding to a number of digits each row has.
    [Fact]
    public void DeepAndRoundedValuesAreWrittenAsInMemory()
    {
        string deep = Enumerable
            .Repeat(Literal("decimal", "\"0.1\""), 40)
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

        _ = Ran(Written(deep), QueryExecution.Translated);
        _ = Ran(Written(digits), QueryExecution.Translated);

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

    // The terms of an aggregate whose text is written in PostgreSQL.
    public static TheoryData<string, string> Aggregates =>
        new()
        {
            { "sum", Amount("left") },
            { "sum", Product },
            { "sum", Seventh },
            { "average", Amount("left") },
            { "average", Product },
            { "average", Seventh },
            { "min", Amount("left") },
            { "min", Product },
            { "min", Seventh },
            { "max", Product },
            { "median", Amount("left") },
            { "median", Product },
        };

    [Theory]
    [MemberData(nameof(Aggregates))]
    public void AggregateIsWrittenAsTheSpecificationComputesIt(string name, string term)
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
            QueryExecution.Translated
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
