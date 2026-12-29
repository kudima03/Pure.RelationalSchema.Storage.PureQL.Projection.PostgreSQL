using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using PureQL.CSharp.Model;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// A value that fails for a row (a date or a datetime moved past either end of the
// calendar, a division by zero) in every place of a query that reads one without
// returning it: the statement fails where the interpreter does, and gives its result
// where a filter, a join or a page leaves the failing row out, whatever PostgreSQL
// would evaluate first. Needs Docker.
public sealed class FailingValueTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private readonly PostgreSqlDatabase _database = database;

    // The type of a value, itself, a constant to compare it with, and the field it is
    // computed of. The readings hold both ends of the calendar and an n of 0.
    private static readonly Dictionary<string, Value> Values = new()
    {
        ["the day after"] = Date("dateAddDays", "days", 1),
        ["the day before"] = Date("dateAddDays", "days", -1),
        ["the month after"] = Date("dateAddMonths", "months", 1),
        ["the month before"] = Date("dateAddMonths", "months", -1),
        ["the day after and back"] = Date("dateAddDays", "days", 1) with
        {
            Json = Op(
                "dateAddDays",
                "date",
                true,
                ("operand", Date("dateAddDays", "days", 1).Json),
                ("days", Integer(-1))
            ),
        },
        ["the second after"] = Moment("datetimeAddSeconds", "seconds", 86400),
        ["the second before"] = Moment("datetimeAddSeconds", "seconds", -1),
        ["the month after of a moment"] = Moment("datetimeAddMonths", "months", 1),
        ["a quotient"] = new(
            "integer",
            Op(
                "integerDivide",
                "integer",
                true,
                ("left", Integer(10)),
                ("right", Field("n"))
            ),
            Integer(1),
            "n"
        ),
    };

    // The query that reads a value, over the rows the clauses leave.
    private static readonly Dictionary<string, Func<Value, Rows, string>> Readers = new()
    {
        ["min"] = (value, rows) => Total(rows, Aggregate("min", value)),
        ["average"] = (value, rows) =>
            Total(
                rows,
                Op(
                    "average",
                    value.Type == "integer" ? "decimal" : value.Type,
                    true,
                    ("selector", value.Json)
                )
            ),
        ["mode"] = (value, rows) => Total(rows, Aggregate("mode", value)),
        ["countDistinct"] = (value, rows) =>
            Total(rows, Op("countDistinct", "integer", false, ("selector", value.Json))),
        ["count with a predicate"] = (value, rows) =>
            Total(rows, Op("count", "integer", false, ("predicate", value.Compared))),
        ["last in its order"] = (value, rows) =>
            Total(
                rows,
                Op(
                    "last",
                    "integer",
                    true,
                    ("selector", Field("n")),
                    ("orderBy", $"[{Key(value.Json)}]")
                )
            ),
        ["max of a group"] = (value, rows) =>
            Grouped(rows, Field("grp"), "string", Aggregate("max", value)),
        ["group key"] = (value, rows) => Grouped(rows, value.Json, value.Type, Count),
        ["group key under having"] = (value, rows) =>
            Grouped(
                rows,
                value.Json,
                value.Type,
                Count,
                Compare("greaterThan", GroupKey(value.Type), value.Constant)
            ),
        ["having"] = (value, rows) =>
            Grouped(
                rows,
                Field(value.Field),
                value.Type,
                Count,
                Compare(
                    "greaterThan",
                    value.Json.Replace(Field(value.Field), GroupKey(value.Type)),
                    value.Constant
                )
            ),
        ["rank"] = (value, rows) =>
            Plain(
                rows,
                Op(
                    "rank",
                    "integer",
                    false,
                    ("over", $$"""{"orderBy": [{{Key(value.Json)}}]}""")
                )
            ),
        ["partition"] = (value, rows) =>
            Plain(
                rows,
                Op(
                    "count",
                    "integer",
                    false,
                    ("over", $$"""{"partitionBy": [{{value.Json}}]}""")
                )
            ),
        ["last of a partition in its order"] = (value, rows) =>
            Plain(
                rows,
                Op(
                    "last",
                    "integer",
                    true,
                    ("selector", Field("n")),
                    ("orderBy", $"[{Key(value.Json)}]"),
                    ("over", $$"""{"partitionBy": [{{Field("grp")}}]}""")
                )
            ),
        ["max of a frame"] = (value, rows) =>
            Plain(
                rows,
                Op(
                    "max",
                    value.Type,
                    true,
                    ("selector", value.Json),
                    (
                        "over",
                        $$"""{"orderBy": [{{Key(Field("id"))}}], "frame": {"preceding": 1} }"""
                    )
                )
            ),
        ["order"] = (value, rows) => Plain(rows, Field("id"), order: Key(value.Json)),
        ["where"] = (value, rows) =>
            Plain(rows with { Where = [.. rows.Where, value.Compared] }, Field("id")),
        ["where in a subquery"] = (value, rows) =>
            Plain(
                rows with
                {
                    Where = [.. rows.Where, In(value.Json, value)],
                    With = Subquery(
                        $$"""{"alias": "x", "expression": {{Field(value.Field)}} }""",
                        new Rows()
                    ),
                },
                Field("id")
            ),
        ["subquery of in"] = (value, rows) =>
            Plain(
                new Rows
                {
                    Where = [In(Field(value.Field), value)],
                    With = Subquery(
                        $$"""{"alias": "x", "expression": {{value.Json}} }""",
                        rows
                    ),
                },
                Field("id")
            ),
        ["distinctBy"] = (value, rows) =>
            $$"""
                {
                  "from": {"entity": "t.readings"}, {{rows.Clauses}}
                  "select": [{"alias": "v", "expression": {{value.Json}}}],
                  "distinctBy": ["v"],
                  "orderBy": [{{Key(Field("id"))}}]
                }
                """,
        ["inner join key"] = (value, rows) => Joined("inner", value, rows),
        ["left join key"] = (value, rows) => Joined("left", value, rows),
        ["key of a joined subquery"] = (value, rows) =>
            $$"""
            {
              {{Subquery(
                $$"""
                {"alias": "id", "expression": {{Field("id")}}},
                {"alias": "x", "expression": {{value.Json}}}
                """,
                rows
            )}}
              "from": {"entity": "t.readings"},
              "joins": [{"kind": "inner", "subquery": "s", "on": {{Compare(
                "equal",
                Field(value.Field),
                Source("s", "x", value.Type, true)
            )}} }],
              "select": [{"alias": "id", "expression": {{Field("id")}} }],
              "orderBy": [{"column": "id"}]
            }
            """,
    };

    public static TheoryData<string, string> Cases
    {
        get
        {
            TheoryData<string, string> cases = [];

            foreach (string reader in Readers.Keys)
            {
                foreach (string value in Values.Keys)
                {
                    cases.Add(reader, value);
                }
            }

            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ValueThatFailsFailsWhereverItIsRead(string reader, string value)
    {
        Translation.Fails(_database, Query(Readers[reader](Values[value], new Rows())));
    }

    // A filter that costs PostgreSQL less than the value, one that costs it more, a
    // join, and a join and a filter of both its sides.
    [Theory]
    [MemberData(nameof(Cases))]
    public void ValueOfARowLeftOutIsNotComputed(string reader, string value)
    {
        string first = Compare("lessThan", Field("id"), Integer(5));
        Rows[] left =
        [
            new() { Where = [first] },
            new() { Joins = Fifth("") },
            new()
            {
                Joins = Fifth(""),
                Where =
                [
                    Compare("greaterThan", Source("o", "id", "integer"), Field("id")),
                ],
            },
        ];

        // The interpreter filters by what may fail, a replacement of a text, after the
        // join, for which it has computed the key.
        if (!reader.EndsWith("join key", StringComparison.Ordinal))
        {
            left = [.. left, new() { Where = [Costly] }];
        }

        foreach (Rows rows in left)
        {
            _ = Translation.Translated(
                _database,
                Query(Readers[reader](Values[value], rows))
            );
        }
    }

    public static TheoryData<string> Named => [.. Values.Keys];

    // The conditions of a join before the value, the key first, for the rows of
    // either side.
    [Theory]
    [MemberData(nameof(Named))]
    public void ValueInAConditionOfAJoinIsComputedForThePairsLeft(string name)
    {
        Value value = Values[name];

        foreach (string kind in (string[])["inner", "left", "full"])
        {
            foreach (
                string compared in (string[])[value.Compared, Of("o", value.Compared)]
            )
            {
                string id = Source("t.readings", "id", "integer", kind == "full");
                string other = Source("o", "id", "integer", kind != "inner");

                _ = Translation.Translated(
                    _database,
                    Query(
                        $$"""
                        {
                          "from": {"entity": "t.readings"},
                          "joins": [{"kind": "{{kind}}", "entity": "t.readings", "alias": "o", "on": {{And(
                            Compare(
                                "equal",
                                Source("o", "id", "integer"),
                                Field("id")
                            ),
                            Compare("lessThan", Field("id"), Integer(5)),
                            compared
                        )}} }],
                          "select": [
                            {"alias": "id", "expression": {{id}}},
                            {"alias": "o", "expression": {{other}}}
                          ],
                          "orderBy": [{"column": "id"}, {"column": "o"}]
                        }
                        """
                    )
                );
            }
        }
    }

    [Theory]
    [MemberData(nameof(Named))]
    public void ValueInAJoinWithoutAKeyIsComputedForThePairsLeft(string name)
    {
        Value value = Values[name];

        foreach (string kind in (string[])["inner", "left"])
        {
            _ = Translation.Translated(
                _database,
                Query(
                    $$"""
                    {
                      "from": {"entity": "t.readings"},
                      "joins": [{"kind": "{{kind}}", "entity": "t.readings", "alias": "o", "on": {{And(
                        Compare("lessThan", Source("o", "id", "integer"), Field("id")),
                        Compare("lessThan", Field("id"), Integer(5)),
                        value.Compared,
                        Of("o", value.Compared)
                    )}} }],
                      "select": [
                        {"alias": "id", "expression": {{Field("id")}}},
                        {"alias": "o", "expression": {{Source(
                        "o",
                        "id",
                        "integer",
                        kind == "left"
                    )}}}
                      ],
                      "orderBy": [{"column": "id"}, {"column": "o"}]
                    }
                    """
                )
            );
        }
    }

    // One that is true for the rows left and one that is false, for which any and all
    // read every row.
    [Theory]
    [MemberData(nameof(Named))]
    public void ValueInAPredicateIsComputedForTheRowsAFilterLeft(string name)
    {
        string compared = Values[name].Compared;
        string other = compared.Replace("\"greaterThan\"", "\"lessThanOrEqual\"");

        foreach (string where in (string[])[Costly, Long])
        {
            foreach (string aggregate in (string[])["count", "any", "all"])
            {
                foreach (string predicate in (string[])[compared, other])
                {
                    _ = Translation.Translated(
                        _database,
                        Query(
                            Total(
                                new Rows { Where = [where] },
                                Op(
                                    aggregate,
                                    aggregate == "count" ? "integer" : "boolean",
                                    false,
                                    ("predicate", predicate)
                                )
                            )
                        )
                    );
                }
            }
        }
    }

    // The only condition of a join, of a side that a filter left, the left and the
    // right one.
    [Theory]
    [MemberData(nameof(Named))]
    public void ValueInTheOnlyConditionOfAJoinIsComputedForTheRowsAFilterLeft(string name)
    {
        Value value = Values[name];
        const string table = """ "entity": "t.readings" """;
        const string filtered = """ "subquery": "s" """;

        foreach (string where in (string[])[Costly, Long])
        {
            foreach (string kind in (string[])["inner", "left"])
            {
                foreach (
                    (string left, string right) in (IEnumerable<(string, string)>)
                        [(filtered, table), (table, filtered)]
                )
                {
                    string id = Source("t.readings", "id", "integer", false);
                    string other = Source("s", "id", "integer", false);

                    _ = Translation.Translated(
                        _database,
                        Query(
                            $$"""
                            {
                              {{Subquery(
                                $$"""
                                {"alias": "id", "expression": {{Field("id")}}},
                                {"alias": "{{value.Field}}", "expression": {{Field(
                                    value.Field
                                )}}}
                                """,
                                new Rows { Where = [where] }
                            )}}
                              "from": { {{left}} },
                              "joins": [{"kind": "{{kind}}", {{right}}, "on": {{Of(
                                "s",
                                value.Compared
                            )}} }],
                              "select": [
                                {"alias": "id", "expression": {{(
                                kind == "left" && right == table
                                    ? Source("t.readings", "id", "integer", true)
                                    : id
                            )}}},
                                {"alias": "s", "expression": {{(
                                kind == "left" && right == filtered
                                    ? Source("s", "id", "integer", true)
                                    : other
                            )}}}
                              ],
                              "orderBy": [{"column": "id"}, {"column": "s"}]
                            }
                            """
                        )
                    );
                }
            }
        }
    }

    // PostgreSQL evaluates a condition that reads one side once for a row of it, below
    // the join, and not for every pair.
    [Fact]
    public void ConditionOfAJoinThatReadsOneSideIsEvaluatedBelowTheJoin()
    {
        Value value = Values["a quotient"];

        _ = Translation.Translated(
            _database,
            Query(
                $$"""
                {
                  {{Subquery(
                    $$"""
                    {"alias": "id", "expression": {{Field("id")}}},
                    {"alias": "n", "expression": {{Field("n")}}}
                    """,
                    new Rows { Where = [Long] }
                )}}
                  "from": {"subquery": "s"},
                  "joins": [{"kind": "inner", "entity": "t.readings", "on": {{Of(
                    "s",
                    value.Compared
                )}} }],
                  "select": [
                    {"alias": "s", "expression": {{Source("s", "id", "integer")}}},
                    {"alias": "id", "expression": {{Field("id")}}}
                  ],
                  "orderBy": [{"column": "s"}, {"column": "id"}]
                }
                """
            )
        );

        string plan = _database.LastPlan();
        int join = plan.IndexOf("Nested Loop", StringComparison.Ordinal);
        int rows = plan.IndexOf("Subquery Scan", StringComparison.Ordinal);

        Assert.True(join >= 0 && join < rows, plan);
        Assert.DoesNotContain("Join Filter", plan);
    }

    // A full join without a key runs in memory: the rows of either side without a
    // match are those for which no row of the other passes a condition that may fail.
    [Theory]
    [MemberData(nameof(Named))]
    public void FullJoinOfFilteredRowsByAValueRunsInMemory(string name)
    {
        Value value = Values[name];
        string columns = $$"""
            {"alias": "id", "expression": {{Field("id")}}},
            {"alias": "{{value.Field}}", "expression": {{Field(value.Field)}}}
            """;
        string first = Subquery(columns, new Rows { Where = [Long] });
        string both = first.Replace(
            "} }],",
            "} }, " + first[(first.IndexOf('[') + 1)..].Replace("\"s\"", "\"z\"")
        );

        _ = Translation.Refused(
            _database,
            Query(
                $$"""
                {
                  {{both}}
                  "from": {"subquery": "s"},
                  "joins": [{"kind": "full", "subquery": "z", "on": {{Of(
                    "s",
                    value.Compared
                )}} }],
                  "select": [
                    {"alias": "s", "expression": {{Source("s", "id", "integer", true)}}},
                    {"alias": "z", "expression": {{Source("z", "id", "integer", true)}}}
                  ],
                  "orderBy": [{"column": "s"}, {"column": "z"}]
                }
                """
            )
        );
    }

    // The columns of a page, of rows, of the rows of a window and of groups.
    [Theory]
    [MemberData(nameof(Named))]
    public void ColumnIsComputedForTheRowsOfThePage(string name)
    {
        Value value = Values[name];
        const string page = """, "pagination": {"skip": 1, "take": 2}""";
        string rank = Op(
            "rank",
            "integer",
            false,
            ("over", $$"""{"orderBy": [{{Key(Field(value.Field))}}]}""")
        );
        string[] queries =
        [
            Plain(new Rows(), value.Json, after: page),
            Plain(
                new Rows(),
                $$"""{{value.Json}} }, {"alias": "r", "expression": {{rank}}""",
                after: page
            ),
            Grouped(
                new Rows(),
                Field("id"),
                "integer",
                value.Json.Replace(
                    Field(value.Field),
                    Op("max", value.Type, true, ("selector", Field(value.Field)))
                ),
                after: page
            ),
        ];

        foreach (string query in queries)
        {
            _ = Translation.Translated(_database, Query(query));
        }
    }

    public static TheoryData<string> Moved =>
        [.. Values.Keys.Where(name => Values[name].Field != "n")];

    // PostgreSQL computes the aggregates of every group: one of a date outside the
    // calendar fails only for a group that having and the page leave.
    [Theory]
    [MemberData(nameof(Moved))]
    public void AggregateOfAGroupLeftOutDoesNotFail(string name)
    {
        Value value = Values[name];
        string early = Compare("lessThan", Field("id"), Integer(5));
        string late = Compare("greaterThan", Field("id"), Integer(4));
        string greatest = Op("max", "integer", false, ("selector", Field("id")));
        const string first = ", \"pagination\": {\"take\": 4}";
        const string last = ", \"pagination\": {\"skip\": 6, \"take\": 4}";
        Value lazy = value with
        {
            Json = Op(
                "if",
                value.Type,
                true,
                ("condition", late),
                ("then", value.Json),
                (
                    "else",
                    Op(
                        "coalesce",
                        value.Type,
                        true,
                        ("values", $"[{Field(value.Field)}, {value.Json}]")
                    )
                )
            ),
        };
        string[] aggregates =
        [
            Aggregate("min", value),
            Aggregate("max", lazy),
            Aggregate("average", value),
            Aggregate("mode", value),
            Aggregate("median", value),
            Op("countDistinct", "integer", false, ("selector", value.Json)),
            Op("count", "integer", false, ("predicate", And(late, value.Compared))),
            Op("count", "integer", false, ("predicate", Or(early, value.Compared))),
            Op(
                "last",
                "integer",
                true,
                ("selector", Field("n")),
                ("orderBy", $"[{Key(value.Json)}]")
            ),
            Op(
                "min",
                value.Type,
                true,
                ("selector", Field(value.Field)),
                ("predicate", value.Compared)
            ),
            Op(
                "first",
                value.Type,
                true,
                ("selector", value.Json),
                ("orderBy", $"[{Key(value.Json)}]")
            ),
        ];

        foreach (string aggregate in aggregates)
        {
            PureQLQuery Of(string? having, string after)
            {
                return Query(
                    Grouped(new Rows(), Field("id"), "integer", aggregate, having, after)
                );
            }

            _ = Translation.Translated(
                _database,
                Of(Compare("lessThan", greatest, Integer(5)), "")
            );
            _ = Translation.Translated(_database, Of(null, first));
            Translation.Fails(
                _database,
                Of(Compare("greaterThan", greatest, Integer(5)), "")
            );
            Translation.Fails(_database, Of(null, last));
        }
    }

    // One in having, after a condition of the key that leaves the group out, and one
    // whose selector is computed for the row it takes only.
    [Theory]
    [MemberData(nameof(Moved))]
    public void AggregateInHavingFailsForTheGroupsBeforeIt(string name)
    {
        Value value = Values[name];
        string key = $$"""{"key": "g", "type": {{Type("integer")}} }""";
        string compared = Compare("greaterThan", Aggregate("max", value), value.Constant);
        string first = Op(
            "first",
            value.Type,
            true,
            ("selector", value.Json),
            ("orderBy", $"[{Key(Field("id"))}]")
        );

        _ = Translation.Translated(
            _database,
            Query(
                Grouped(
                    new Rows(),
                    Field("id"),
                    "integer",
                    first,
                    And(Compare("lessThan", key, Integer(5)), compared)
                )
            )
        );
        Translation.Fails(
            _database,
            Query(Grouped(new Rows(), Field("id"), "integer", Count, compared))
        );
    }

    // Distinct by a column that cannot fail, the page is cut before the others.
    [Theory]
    [MemberData(nameof(Named))]
    public void ColumnIsComputedForThePageOfDistinctRows(string name)
    {
        _ = Translation.Translated(
            _database,
            Query(
                Plain(
                    new Rows(),
                    Values[name].Json,
                    after: """, "distinctBy": ["id"], "pagination": {"take": 2}"""
                )
            )
        );
    }

    // The first and the last day and moment of the calendar, from the other end, and
    // what is one day, month or microsecond further.
    [Theory]
    [InlineData("dateAddDays", "days", 8, "3652058", "3652059")]
    [InlineData("dateAddDays", "days", 9, "-3652058", "-3652059")]
    [InlineData("dateAddMonths", "months", 8, "119987", "119988")]
    [InlineData("dateAddMonths", "months", 9, "-119987", "-119988")]
    [InlineData("datetimeAddMonths", "months", 8, "119987", "119988")]
    [InlineData("datetimeAddSeconds", "seconds", 9, "0.999999", "1")]
    [InlineData("datetimeAddSeconds", "seconds", 8, "0", "-0.000001")]
    public void EndsOfTheCalendarAreItsLastValues(
        string name,
        string amount,
        int id,
        string within,
        string beyond
    )
    {
        PureQLQuery Of(string count)
        {
            bool date = name.StartsWith("dateA", StringComparison.Ordinal);
            string type = date ? "date" : "datetime";
            string moved = Op(
                name,
                type,
                true,
                ("operand", Field(date ? "day" : "at")),
                (
                    amount,
                    amount == "seconds"
                        ? Literal("decimal", $"\"{count}\"")
                        : Literal("integer", count)
                )
            );

            return Query(
                Plain(
                    new Rows { Where = [Compare("equal", Field("id"), Integer(id))] },
                    Op(
                        "countDistinct",
                        "integer",
                        false,
                        ("selector", moved),
                        ("over", $$"""{"partitionBy": [{{Field("id")}}]}""")
                    )
                )
            );
        }

        Assert.Equal(2, Translation.Translated(_database, Of(within)).Count);
        Translation.Fails(_database, Of(beyond));
    }

    private static string Count => /*lang=json,strict*/
        """{"operator": "count", "type": {"name": "integer"}}""";

    // A condition true for the readings 1 and 2, dearer to PostgreSQL than a sum.
    private static string Costly
    {
        get
        {
            string label = Field("label");

            foreach (
                (string pattern, string replacement) in (IEnumerable<(string, string)>)
                    [("l", "m"), ("m", "n"), ("n", "o"), ("A", "a"), ("P", "p")]
            )
            {
                label = Op(
                    "replace",
                    "string",
                    false,
                    ("operand", label),
                    ("pattern", Literal("string", $"\"{pattern}\"")),
                    ("replacement", Literal("string", $"\"{replacement}\""))
                );
            }

            return Compare("equal", label, Literal("string", "\"appoe\""));
        }
    }

    // The same of conditions that cannot fail.
    private static string Long =>
        Or([
            .. "Apple,apple,b,c,d,e,f,g,h,i,j,k,l,m,n,o"
                .Split(',')
                .Select(label =>
                    Compare("equal", Field("label"), Literal("string", $"\"{label}\""))
                ),
        ]);

    // The readings 1 to 5, each with the one five after it.
    private static string Fifth(string alias)
    {
        return $$"""
            "joins": [{"kind": "inner", "entity": "t.readings", "alias": "o{{alias}}", "on": {{Compare(
                "equal",
                Source($"o{alias}", "id", "integer"),
                Op("add", "integer", false, ("values", $"[{Field("id")}, {Integer(5)}]"))
            )}} }{0}],
            """;
    }

    private static string Joined(string kind, Value value, Rows rows)
    {
        string join = $$"""
            {"kind": "{{kind}}", "entity": "t.readings", "alias": "z", "on": {{Compare(
                "equal",
                Source("z", value.Field, value.Type, true),
                value.Json
            )}} }
            """;

        return $$"""
            {
              "from": {"entity": "t.readings"},
              {{rows.With}}
              {{(
                rows.Joins.Length == 0
                    ? $"\"joins\": [{join}],"
                    : rows.Joins.Replace("{0}", $", {join}")
            )}}
              {{rows.Condition}}
              "select": [
                {"alias": "id", "expression": {{Field("id")}}},
                {"alias": "z", "expression": {{Source(
                "z",
                "id",
                "integer",
                kind == "left"
            )}}}
              ],
              "orderBy": [{"column": "id"}, {"column": "z"}]
            }
            """;
    }

    private static string Plain(
        Rows rows,
        string value,
        string? order = null,
        string after = ""
    )
    {
        return $$"""
            {
              {{rows.With}}
              "from": {"entity": "t.readings"}, {{rows.Clauses}}
              "select": [
                {"alias": "id", "expression": {{Field("id")}}},
                {"alias": "v", "expression": {{value}}}
              ],
              "orderBy": [{{(order is null ? "" : order + ", ")}}{{Key(Field("id"))}}]
              {{after}}
            }
            """;
    }

    private static string Total(Rows rows, string value)
    {
        return $$"""
            {
              "from": {"entity": "t.readings"}, {{rows.Clauses}}
              "aggregate": [{"alias": "v", "expression": {{value}}}]
            }
            """;
    }

    private static string Grouped(
        Rows rows,
        string key,
        string type,
        string value,
        string? having = null,
        string after = ""
    )
    {
        return $$"""
            {
              "from": {"entity": "t.readings"}, {{rows.Clauses}}
              "groupBy": [{"alias": "g", "expression": {{key}}}],
              {{(having is null ? "" : $"\"having\": {having},")}}
              "select": [
                {"alias": "g", "expression": {{(
                key == Field("id")
                    ? $$"""{"key": "g", "type": {{Type("integer")}} }"""
                    : GroupKey(type)
            )}}},
                {"alias": "v", "expression": {{value}}}
              ],
              "orderBy": [{"column": "g"}]
              {{after}}
            }
            """;
    }

    private static string Subquery(string columns, Rows rows)
    {
        return $$"""
            "subqueries": [{"name": "s", "query": {
              "from": {"entity": "t.readings"}, {{rows.Clauses}}
              "select": [{{columns}}]
            } }],
            """;
    }

    private static string In(string operand, Value value)
    {
        return Op(
            "in",
            "boolean",
            false,
            ("operand", operand),
            (
                "list",
                $$"""{"subquery": "s", "field": "x", "type": {{Type(value.Type, true)}} }"""
            )
        );
    }

    private static string Aggregate(string name, Value value)
    {
        return Op(name, value.Type, true, ("selector", value.Json));
    }

    private static string GroupKey(string type)
    {
        return $$"""{"key": "g", "type": {{Type(type, true)}} }""";
    }

    private static string Key(string expression)
    {
        return $$"""{"expression": {{expression}} }""";
    }

    private static string Of(string source, string expression)
    {
        return expression.Replace("\"t.readings\"", $"\"{source}\"");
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

    private static Value Date(string name, string amount, long count)
    {
        return new Value(
            "date",
            Op(name, "date", true, ("operand", Field("day")), (amount, Integer(count))),
            Literal("date", "\"2024-02-01\""),
            "day"
        );
    }

    private static Value Moment(string name, string amount, long count)
    {
        return new Value(
            "datetime",
            Op(
                name,
                "datetime",
                true,
                ("operand", Field("at")),
                (amount, Integer(count))
            ),
            Literal("datetime", "\"2024-02-01T00:00:00Z\""),
            "at"
        );
    }

    private static string Integer(long value)
    {
        return Literal("integer", $"{value}");
    }

    private static string And(params string[] conditions)
    {
        return Op(
            "and",
            "boolean",
            false,
            ("conditions", $"[{string.Join(", ", conditions)}]")
        );
    }

    private static string Or(params string[] conditions)
    {
        return And(conditions).Replace("\"operator\": \"and\"", "\"operator\": \"or\"");
    }

    private static string Compare(string name, string left, string right)
    {
        return Op(name, "boolean", false, ("left", left), ("right", right));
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

    private sealed record Value(string Type, string Json, string Constant, string Field)
    {
        public string Compared => Compare("greaterThan", Json, Constant);
    }

    // The clauses that decide which rows a query reads.
    private sealed record Rows
    {
        public IReadOnlyList<string> Where { get; init; } = [];

        public string Joins { get; init; } = "";

        public string With { get; init; } = "";

        public string Condition =>
            Where.Count switch
            {
                0 => "",
                1 => $"\"where\": {Where[0]},",
                _ => $"\"where\": {And([.. Where])},",
            };

        public string Clauses => Joins.Replace("{0}", "") + Condition;
    }
}
