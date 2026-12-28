using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// Every rewritten function in every place of a query that takes an
// expression: conditions, keys of joins (hashed and not), groups and orders,
// the selectors and predicates of aggregates, totals, distinct rows, lists
// and subqueries read by in, subqueries read by from, inline rows, the
// inputs of every set operation, the branches of if, coalesce, nullIfEqual,
// greatest and least, and the condition of a filtered table on either side
// of the dataset. Each query through the rewriting dataset gives exactly the
// interpreter's result in memory, and runs in PostgreSQL. Needs Docker.
public sealed class FunctionContextTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private const string Readings = "t.readings";

    private readonly PostgreSqlDatabase _database = database;

    // A value computed from a reading by rewritten functions: its type, a
    // literal of that type some readings compare below, at and above, and
    // the expression over a source whose fields are all nullable on the
    // optional side of an outer join.
    private static readonly Dictionary<string, Value> Values = new()
    {
        ["length(label)"] = new("integer", "5", (s, o) => Length(Col(s, "label", o))),
        ["length(grp)"] = new("integer", "1", (s, o) => Length(Col(s, "grp", o))),
        ["position(label, 'p')"] = new(
            "integer",
            "2",
            (s, o) => Position(Col(s, "label", o), Text("p"))
        ),
        ["position(label, grp)"] = new(
            "integer",
            "1",
            (s, o) => Position(Col(s, "label", o), Col(s, "grp", o))
        ),
        ["position(label, 'p', id)"] = new(
            "integer",
            "2",
            (s, o) => PositionFrom(Col(s, "label", o), Text("p"), Col(s, "id", o))
        ),
        ["substring(label, 2, id)"] = new(
            "string",
            "\"p\"",
            (s, o) => Substring(Col(s, "label", o), Integer("2"), Col(s, "id", o))
        ),
        ["trim(label, ['a', 'b', 'z'])"] = new(
            "string",
            "\"pple\"",
            (s, o) => Trim(Col(s, "label", o), "a", "b", "z")
        ),
        ["concatWith('-', grp, label)"] = new(
            "string",
            "\"a-apple\"",
            (s, o) => ConcatWith("-", Col(s, "grp", o), Col(s, "label", o))
        ),
        ["padStart(label, 5, '.')"] = new(
            "string",
            "\"....z\"",
            (s, o) => Pad("padStart", Col(s, "label", o), Integer("5"), Text("."))
        ),
        ["padEnd(label, id, grp)"] = new(
            "string",
            "\"apple\"",
            (s, o) => Pad("padEnd", Col(s, "label", o), Col(s, "id", o), Col(s, "grp", o))
        ),
        ["repeat(label, id)"] = new(
            "string",
            "\"appleapple\"",
            (s, o) => Repeat(Col(s, "label", o), Col(s, "id", o))
        ),
        ["splitPart(label, 'p', id)"] = new(
            "string",
            "\"A\"",
            (s, o) => SplitPart(Col(s, "label", o), Text("p"), Col(s, "id", o))
        ),
        ["trimEnd(label, ['ple', 'e', 'p'])"] = new(
            "string",
            "\"a\"",
            (s, o) => TrimEnd(Col(s, "label", o), "ple", "e", "p")
        ),
        ["replace(label, 'p', 'q')"] = new(
            "string",
            "\"aqqle\"",
            (s, o) => Replace(Col(s, "label", o), Text("p"), Text("q"))
        ),
        ["replace(label, grp, '-')"] = new(
            "string",
            "\"-pple\"",
            (s, o) => Replace(Col(s, "label", o), Col(s, "grp", o), Text("-"))
        ),
        ["replace(label, 'a', label)"] = new(
            "string",
            "\"z\"",
            (s, o) => Replace(Col(s, "label", o), Text("a"), Col(s, "label", o))
        ),
        ["asString(id)"] = new("string", "\"5\"", (s, o) => AsString(Col(s, "id", o))),
        ["asString(n)"] = new("string", "\"-3\"", (s, o) => AsString(Col(s, "n", o))),
        ["asString(uid)"] = new(
            "string",
            "\"00000005-0000-0000-0000-000000000000\"",
            (s, o) => AsString(Col(s, "uid", o))
        ),
        ["modulo(n, 4)"] = new(
            "integer",
            "1",
            (s, o) => Modulo("integer", Col(s, "n", o), Literal("integer", "4"))
        ),
        ["modulo(amount, 0.7)"] = new(
            "decimal",
            "\"0.1\"",
            (s, o) => Modulo("decimal", Col(s, "amount", o), Decimal("0.7"))
        ),
        ["modulo(amount, id)"] = new(
            "decimal",
            "\"1.5\"",
            (s, o) => Modulo("decimal", Col(s, "amount", o), Col(s, "id", o))
        ),
        ["integerDivide(amount, 0.7)"] = new(
            "integer",
            "2",
            (s, o) => IntegerDivide(Col(s, "amount", o), Decimal("0.7"))
        ),
        ["integerDivide(amount, id)"] = new(
            "integer",
            "0",
            (s, o) => IntegerDivide(Col(s, "amount", o), Col(s, "id", o))
        ),
        ["round(n, -1)"] = new(
            "integer",
            "10",
            (s, o) => Round("integer", Col(s, "n", o), "-1", null)
        ),
        ["round(id, -1, halfEven)"] = new(
            "integer",
            "0",
            (s, o) => Round("integer", Col(s, "id", o), "-1", "halfEven")
        ),
        ["round(amount, 1)"] = new(
            "decimal",
            "\"2.3\"",
            (s, o) => Round("decimal", Col(s, "amount", o), "1", null)
        ),
        ["truncate(amount, 1)"] = new(
            "decimal",
            "\"2.2\"",
            (s, o) => Truncate("decimal", Col(s, "amount", o), "1")
        ),
        ["truncate(amount, -1)"] = new(
            "decimal",
            "\"0\"",
            (s, o) => Truncate("decimal", Col(s, "amount", o), "-1")
        ),
        ["truncate(n, -1)"] = new(
            "integer",
            "0",
            (s, o) => Truncate("integer", Col(s, "n", o), "-1")
        ),
        ["quarter(day)"] = new(
            "integer",
            "1",
            (s, o) => Unary("quarter", "integer", Col(s, "day", o))
        ),
        ["dayOfWeek(at)"] = new(
            "integer",
            "3",
            (s, o) => Unary("dayOfWeek", "integer", Col(s, "at", o))
        ),
        ["microsecond(clock)"] = new(
            "integer",
            "250000",
            (s, o) => Unary("microsecond", "integer", Col(s, "clock", o))
        ),
        ["startOfYear(day)"] = new(
            "date",
            "\"2024-01-01\"",
            (s, o) => Unary("startOfYear", "date", Col(s, "day", o))
        ),
        ["startOfQuarter(at)"] = new(
            "datetime",
            "\"2024-01-01T00:00:00Z\"",
            (s, o) => Unary("startOfQuarter", "datetime", Col(s, "at", o))
        ),
        ["startOfMonth(day)"] = new(
            "date",
            "\"2024-01-01\"",
            (s, o) => Unary("startOfMonth", "date", Col(s, "day", o))
        ),
        ["startOfWeek(at)"] = new(
            "datetime",
            "\"2024-01-29T00:00:00Z\"",
            (s, o) => Unary("startOfWeek", "datetime", Col(s, "at", o))
        ),
        ["startOfDay(at)"] = new(
            "datetime",
            "\"2024-01-31T00:00:00Z\"",
            (s, o) => Unary("startOfDay", "datetime", Col(s, "at", o))
        ),
        ["startOfHour(clock)"] = new(
            "time",
            "\"05:00:00\"",
            (s, o) => Unary("startOfHour", "time", Col(s, "clock", o))
        ),
        ["startOfMinute(at)"] = new(
            "datetime",
            "\"2024-01-31T10:00:00Z\"",
            (s, o) => Unary("startOfMinute", "datetime", Col(s, "at", o))
        ),
        ["startOfSecond(clock)"] = new(
            "time",
            "\"10:30:15\"",
            (s, o) => Unary("startOfSecond", "time", Col(s, "clock", o))
        ),
        ["round(modulo(amount, 0.7), 1)"] = new(
            "decimal",
            "\"0.1\"",
            (s, o) =>
                Round(
                    "decimal",
                    Modulo("decimal", Col(s, "amount", o), Decimal("0.7")),
                    "1",
                    null
                )
        ),
        ["length(replace(label, 'a', asString(id)))"] = new(
            "integer",
            "5",
            (s, o) =>
                Length(Replace(Col(s, "label", o), Text("a"), AsString(Col(s, "id", o))))
        ),
        ["startOfMonth(startOfQuarter(day))"] = new(
            "date",
            "\"2024-01-01\"",
            (s, o) =>
                Unary(
                    "startOfMonth",
                    "date",
                    Unary("startOfQuarter", "date", Col(s, "day", o))
                )
        ),
        ["asString(amount)"] = new(
            "string",
            "\"2.25\"",
            (s, o) => AsString(Col(s, "amount", o))
        ),
        ["asString(day)"] = new(
            "string",
            "\"2024-01-01\"",
            (s, o) => AsString(Col(s, "day", o))
        ),
        ["asString(clock)"] = new(
            "string",
            "\"05:00:00.000001\"",
            (s, o) => AsString(Col(s, "clock", o))
        ),
        ["asString(startOfMinute(at))"] = new(
            "string",
            "\"2024-01-31T10:00:00Z\"",
            (s, o) => AsString(Unary("startOfMinute", "datetime", Col(s, "at", o)))
        ),
        ["asDecimal(asString(amount))"] = new(
            "decimal",
            "\"2.25\"",
            (s, o) => Unary("asDecimal", "decimal", AsString(Col(s, "amount", o)))
        ),
        ["asDate(asString(day))"] = new(
            "date",
            "\"2024-01-01\"",
            (s, o) => Unary("asDate", "date", AsString(Col(s, "day", o)))
        ),
        ["asInteger(asString(n))"] = new(
            "integer",
            "5",
            (s, o) => Unary("asInteger", "integer", AsString(Col(s, "n", o)))
        ),
        ["asString(modulo(length(label), 2))"] = new(
            "string",
            "\"1\"",
            (s, o) =>
                AsString(
                    Modulo("integer", Length(Col(s, "label", o)), Literal("integer", "2"))
                )
        ),
        ["integerDivide(truncate(amount, 0), length(label))"] = new(
            "integer",
            "0",
            (s, o) =>
                IntegerDivide(
                    Truncate("decimal", Col(s, "amount", o), "0"),
                    Length(Col(s, "label", o))
                )
        ),
        ["quarter(startOfWeek(day))"] = new(
            "integer",
            "1",
            (s, o) =>
                Unary(
                    "quarter",
                    "integer",
                    Unary("startOfWeek", "date", Col(s, "day", o))
                )
        ),
    };

    // A query holding the value in one place, and whether its rows come in
    // an order.
    private static readonly Dictionary<
        string,
        Func<Value, (string Query, bool Ordered)>
    > Contexts = new()
    {
        ["select"] = value =>
            (
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "select": [
                    {"alias": "id", "expression": {{Col(Readings, "id")}}},
                    {"alias": "value", "expression": {{value.In()}}}
                  ],
                  "orderBy": [{"expression": {{Col(Readings, "id")}}}]
                }
                """,
                true
            ),
        ["where below"] = value =>
            (
                Where(Compare("lessThanOrEqual", value.In(), value.Pivot), value.In()),
                true
            ),
        ["where other"] = value =>
            (Where(Compare("notEqual", value.In(), value.Pivot), value.In()), true),
        ["where and"] = value =>
            (
                Where(
                    And(
                        Compare("greaterThan", Col(Readings, "id"), Integer("2")),
                        Compare("greaterThanOrEqual", value.In(), value.Pivot)
                    ),
                    value.In()
                ),
                true
            ),
        ["order by"] = value =>
            (
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "select": [{"alias": "id", "expression": {{Col(Readings, "id")}}}],
                  "orderBy": [
                    {"expression": {{value.In()}}},
                    {"expression": {{Col(Readings, "id")}}}
                  ]
                }
                """,
                true
            ),
        ["order by descending, paged"] = value =>
            (
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "select": [{"alias": "id", "expression": {{Col(Readings, "id")}}}],
                  "orderBy": [
                    {"expression": {{value.In()}}, "direction": "desc"},
                    {"expression": {{Col(Readings, "id")}}, "direction": "desc"}
                  ],
                  "pagination": {"skip": 2, "take": 5}
                }
                """,
                true
            ),
        ["order by its column"] = value =>
            (
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "select": [
                    {"alias": "id", "expression": {{Col(Readings, "id")}}},
                    {"alias": "value", "expression": {{value.In()}}}
                  ],
                  "orderBy": [{"column": "value"}, {"column": "id"}]
                }
                """,
                true
            ),
        ["distinct by"] = value =>
            (
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "select": [{"alias": "value", "expression": {{value.In()}}}],
                  "orderBy": [{"column": "value"}],
                  "distinctBy": ["value"]
                }
                """,
                true
            ),
        ["group by"] = value =>
            (
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "groupBy": [{"alias": "k", "expression": {{value.In()}}}],
                  "select": [
                    {"alias": "k", "expression": {{value.Key("k")}}},
                    {"alias": "count", "expression": {{CountAll}}}
                  ],
                  "orderBy": [{"expression": {{value.Key("k")}}}]
                }
                """,
                true
            ),
        ["group by, having on the key"] = value =>
            (
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "groupBy": [{"alias": "k", "expression": {{value.In()}}}],
                  "having": {{Compare(
                    "lessThanOrEqual",
                    value.Key("k"),
                    value.Pivot
                )}},
                  "select": [
                    {"alias": "k", "expression": {{value.Key("k")}}},
                    {"alias": "ids", "expression": {{Aggregate(
                    "sum",
                    "integer",
                    false,
                    ("selector", Col(Readings, "id"))
                )}}}
                  ],
                  "orderBy": [{"column": "k", "direction": "desc"}]
                }
                """,
                true
            ),
        ["aggregates of"] = value =>
            (
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "groupBy": [{"alias": "g", "expression": {{Col(Readings, "grp")}}}],
                  "select": [
                    {"alias": "g", "expression": {"key": "g", "type": {{Type(
                    "string",
                    true
                )}} } },
                    {"alias": "below", "expression": {{Aggregate(
                    "count",
                    "integer",
                    false,
                    ("predicate", Compare("lessThanOrEqual", value.In(), value.Pivot))
                )}}},
                    {"alias": "distinct", "expression": {{Aggregate(
                    "countDistinct",
                    "integer",
                    false,
                    ("selector", value.In())
                )}}},
                    {"alias": "any", "expression": {{Aggregate(
                    "any",
                    "boolean",
                    false,
                    ("predicate", Compare("equal", value.In(), value.Pivot))
                )}}}
                  ],
                  "orderBy": [{"column": "g"}]
                }
                """,
                true
            ),
        ["totals of"] = value =>
            (
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "aggregate": [
                    {"alias": "below", "expression": {{Aggregate(
                    "count",
                    "integer",
                    false,
                    ("predicate", Compare("lessThanOrEqual", value.In(), value.Pivot))
                )}}},
                    {"alias": "distinct", "expression": {{Aggregate(
                    "countDistinct",
                    "integer",
                    false,
                    ("selector", value.In())
                )}}},
                    {"alias": "all", "expression": {{Aggregate(
                    "all",
                    "boolean",
                    false,
                    ("predicate", Compare("notEqual", value.In(), value.Pivot))
                )}}}
                  ]
                }
                """,
                true
            ),
        ["in a list"] = value =>
            (
                Where(
                    Op("in", "boolean", ("operand", value.In()), ("list", value.List))
                        .Replace(
                            "\"type\": {\"name\": \"boolean\", \"nullable\": true}",
                            "\"type\": {\"name\": \"boolean\"}",
                            StringComparison.Ordinal
                        ),
                    value.In()
                ),
                true
            ),
        ["in a subquery"] = value =>
            (
                $$"""
                {
                  "subqueries": [{"name": "s", "query": {
                    "from": {"entity": "t.readings"},
                    "where": {{Compare(
                    "lessThanOrEqual",
                    Col(Readings, "id"),
                    Integer("4")
                )}},
                    "select": [{"alias": "v", "expression": {{value.In()}}}]
                  } }],
                  "from": {"entity": "t.readings"},
                  "where": {"operator": "in", "type": {"name": "boolean"}, "operand": {{value.In()}}, "list": {"subquery": "s", "field": "v", "type": {{value.Typed()}} } },
                  "select": [{"alias": "id", "expression": {{Col(Readings, "id")}}}],
                  "orderBy": [{"expression": {{Col(Readings, "id")}}}]
                }
                """,
                true
            ),
        ["from a subquery"] = value =>
            (
                $$"""
                {
                  "subqueries": [{"name": "s", "query": {
                    "from": {"entity": "t.readings"},
                    "select": [
                      {"alias": "id", "expression": {{Col(Readings, "id")}}},
                      {"alias": "v", "expression": {{value.In()}}}
                    ]
                  } }],
                  "from": {"subquery": "s"},
                  "where": {{Compare(
                    "greaterThanOrEqual",
                    value.Read("s", "v"),
                    value.Pivot
                )}},
                  "select": [
                    {"alias": "id", "expression": {{Col("s", "id")}}},
                    {"alias": "v", "expression": {{value.Read("s", "v")}}}
                  ],
                  "orderBy": [{"column": "v"}, {"column": "id"}]
                }
                """,
                true
            ),
        ["join on equal values"] = value =>
            (
                Joined(
                    "inner",
                    And(
                        Compare("equal", value.In("x"), value.In("y")),
                        Compare("lessThan", Col("x", "id"), Col("y", "id"))
                    ),
                    false
                ),
                true
            ),
        ["join on a smaller value"] = value =>
            (
                Joined(
                    "inner",
                    And(
                        Compare("lessThan", value.In("x"), value.In("y")),
                        Compare("lessThanOrEqual", Col("x", "id"), Integer("3"))
                    ),
                    false
                ),
                true
            ),
        ["left join on equal values"] = value =>
            (
                $$"""
                {
                  "from": {"entity": "t.readings", "alias": "x"},
                  "joins": [{"kind": "left", "entity": "t.readings", "alias": "y", "on": {{And(
                    Compare("equal", value.In("x"), value.In("y")),
                    Compare("lessThan", Col("y", "id"), Col("x", "id"))
                )}}}],
                  "select": [
                    {"alias": "a", "expression": {{Col("x", "id")}}},
                    {"alias": "b", "expression": {{Col("y", "id", true)}}},
                    {"alias": "v", "expression": {{value.In("y", true)}}}
                  ],
                  "orderBy": [{"column": "a"}, {"column": "b"}]
                }
                """,
                true
            ),
        ["join to inline rows"] = value =>
            (
                $$"""
                {
                  "subqueries": [{"name": "r", "rows": [
                    [{"alias": "k", "expression": {{value.Pivot}}}]
                  ]}],
                  "from": {"entity": "t.readings"},
                  "joins": [{"kind": "inner", "subquery": "r", "on": {{Compare(
                    "equal",
                    value.In(),
                    "{\"source\": \"r\", \"field\": \"k\", \"type\": "
                        + Type(value.Type)
                        + "}"
                )}}}],
                  "select": [{"alias": "id", "expression": {{Col(Readings, "id")}}}],
                  "orderBy": [{"column": "id"}]
                }
                """,
                true
            ),
        ["union all"] = value => (Combined("unionAll", value, false), false),
        ["union"] = value => (Combined("union", value, false), false),
        ["intersect"] = value => (Combined("intersect", value, false), false),
        ["except"] = value => (Combined("except", value, false), false),
        ["union with a literal"] = value => (Combined("union", value, true), false),
        ["except a literal"] = value => (Combined("except", value, true), false),
        ["if"] = value =>
            (
                Valued(
                    If(
                        Compare("greaterThan", Col(Readings, "id"), Integer("5")),
                        value.In(),
                        Null(value.Type)
                    )
                ),
                true
            ),
        ["coalesce"] = value =>
            (
                Valued(
                    Coalesce(
                        If(
                            Compare("greaterThan", Col(Readings, "id"), Integer("5")),
                            value.In(),
                            Null(value.Type)
                        ),
                        value.Pivot
                    )
                ),
                true
            ),
        ["nullIfEqual"] = value =>
            (
                Valued(
                    "{\"operator\": \"nullIfEqual\", \"type\": "
                        + Type(value.Type, true)
                        + ", \"left\": "
                        + value.In()
                        + ", \"right\": "
                        + value.Pivot
                        + "}"
                ),
                true
            ),
        ["greatest"] = value =>
            (
                Valued(
                    Op(
                            "greatest",
                            value.Type,
                            ("values", $"[{value.In()}, {value.Pivot}]")
                        )
                        .Replace(
                            "\"operator\": \"greatest\", \"type\": {\"name\": \""
                                + value.Type
                                + "\"}",
                            "\"operator\": \"greatest\", \"type\": " + value.Typed(),
                            StringComparison.Ordinal
                        )
                ),
                true
            ),
        ["least"] = value =>
            (
                Valued(
                    Op("least", value.Type, ("values", $"[{value.In()}, {value.Pivot}]"))
                        .Replace(
                            "\"operator\": \"least\", \"type\": {\"name\": \""
                                + value.Type
                                + "\"}",
                            "\"operator\": \"least\", \"type\": " + value.Typed(),
                            StringComparison.Ordinal
                        )
                ),
                true
            ),
    };

    public static TheoryData<string, string> Placed
    {
        get
        {
            TheoryData<string, string> data = [];

            foreach (string value in Values.Keys)
            {
                foreach (string context in Contexts.Keys)
                {
                    if (!IsOfTwoKinds(value, context))
                    {
                        data.Add(value, context);
                    }
                }
            }

            return data;
        }
    }

    public static TheoryData<string, string> OfTwoKinds
    {
        get
        {
            TheoryData<string, string> data = [];

            foreach (string value in Values.Keys)
            {
                foreach (string context in Contexts.Keys)
                {
                    if (IsOfTwoKinds(value, context))
                    {
                        data.Add(value, context);
                    }
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Placed))]
    public void FunctionInAPlaceOfAQueryIsComputedByPostgreSqlAsInMemory(
        string value,
        string context
    )
    {
        (string query, bool ordered) = Contexts[context](Values[value]);
        PureQLProjection translated = new(_database.Rewriting, Query(query));

        Assert.Equal(
            ResultText.Of(
                new PureQLProjection(PostgreSqlDatabase.InMemory, Query(query)),
                ordered
            ),
            ResultText.Of(translated, ordered)
        );
        Assert.True(
            translated.Execution == QueryExecution.Translated,
            translated.FallbackReason?.ToString()
        );
    }

    // The start of a period of a datetime next to another datetime in one
    // value (a literal in coalesce, greatest, least, or in the same column of
    // another input of a set operation): the translator refuses a value that
    // is of the kind Utc on some rows and Unspecified on others, so
    // Temporal builds a datetime of the kind Utc, as every other datetime of
    // a tree is.
    [Theory]
    [MemberData(nameof(OfTwoKinds))]
    public void StartOfADatetimeBesideAnotherDatetimeIsComputedByPostgreSql(
        string value,
        string context
    )
    {
        FunctionInAPlaceOfAQueryIsComputedByPostgreSqlAsInMemory(value, context);
    }

    private static bool IsOfTwoKinds(string value, string context)
    {
        return value is "startOfMinute(at)" or "startOfQuarter(at)"
            && context
                is "coalesce"
                    or "greatest"
                    or "least"
                    or "union with a literal"
                    or "except a literal";
    }

    private static string CountAll { get; } =
        /*lang=json,strict*/
        """{"operator": "count", "type": {"name": "integer"}}""";

    private static string Where(string condition, string value)
    {
        return $$"""
            {
              "from": {"entity": "t.readings"},
              "where": {{condition}},
              "select": [
                {"alias": "id", "expression": {{Col(Readings, "id")}}},
                {"alias": "value", "expression": {{value}}}
              ],
              "orderBy": [{"expression": {{Col(Readings, "id")}}}]
            }
            """;
    }

    private static string Valued(string value)
    {
        return $$"""
            {
              "from": {"entity": "t.readings"},
              "select": [
                {"alias": "id", "expression": {{Col(Readings, "id")}}},
                {"alias": "value", "expression": {{value}}}
              ],
              "orderBy": [{"expression": {{Col(Readings, "id")}}}]
            }
            """;
    }

    private static string Joined(string kind, string on, bool outer)
    {
        return $$"""
            {
              "from": {"entity": "t.readings", "alias": "x"},
              "joins": [{"kind": "{{kind}}", "entity": "t.readings", "alias": "y", "on": {{on}}}],
              "select": [
                {"alias": "a", "expression": {{Col("x", "id")}}},
                {"alias": "b", "expression": {{Col("y", "id", outer)}}}
              ],
              "orderBy": [{"column": "a"}, {"column": "b"}]
            }
            """;
    }

    // Two inputs of a set operation: the value of the first six readings and
    // of the last seven, or a literal of its type in every reading.
    private static string Combined(string operation, Value value, bool literal)
    {
        string first = $$"""
            {
              "from": {"entity": "t.readings"},
              "where": {{Compare("lessThanOrEqual", Col(Readings, "id"), Integer("6"))}},
              "select": [{"alias": "v", "expression": {{value.In()}}}]
            }
            """;
        string second = $$"""
            {
              "from": {"entity": "t.readings"},
              "where": {{Compare("greaterThanOrEqual", Col(Readings, "id"), Integer("4"))}},
              "select": [{"alias": "v", "expression": {{(
                literal ? value.Pivot : value.In()
            )}}}]
            }
            """;

        return $$"""{"{{operation}}": [{{first}}, {{second}}]}""";
    }

    private static string Col(string source, string name, bool outer = false)
    {
        (string type, bool nullable) = name switch
        {
            "id" => ("integer", false),
            "label" => ("string", false),
            "uid" => ("uuid", false),
            "grp" => ("string", true),
            "n" => ("integer", true),
            "amount" => ("decimal", true),
            "day" => ("date", true),
            "at" => ("datetime", true),
            _ => ("time", true),
        };

        return $$"""{"source": "{{source}}", "field": "{{name}}", "type": {{Type(
            type,
            nullable || outer
        )}}}""";
    }

    private static string Integer(string value)
    {
        return Literal("integer", value);
    }

    private static string Decimal(string value)
    {
        return Literal("decimal", "\"" + value + "\"");
    }

    private static string Text(string value)
    {
        return Literal("string", "\"" + value + "\"");
    }

    private static string Null(string type)
    {
        return "{\"type\": " + Type(type, true) + ", \"value\": null}";
    }

    private static string Length(string operand)
    {
        return Op("length", "integer", ("operand", operand));
    }

    private static string Position(string operand, string pattern)
    {
        return Op("position", "integer", ("operand", operand), ("pattern", pattern));
    }

    private static string Replace(string operand, string pattern, string replacement)
    {
        return Op(
            "replace",
            "string",
            ("operand", operand),
            ("pattern", pattern),
            ("replacement", replacement)
        );
    }

    private static string PositionFrom(string operand, string pattern, string start)
    {
        return Op(
            "position",
            "integer",
            ("operand", operand),
            ("pattern", pattern),
            ("start", start)
        );
    }

    private static string Substring(string operand, string start, string length)
    {
        return Op(
            "substring",
            "string",
            ("operand", operand),
            ("start", start),
            ("length", length)
        );
    }

    private static string Trim(string operand, params string[] removables)
    {
        return Trim("trim", operand, removables);
    }

    private static string TrimEnd(string operand, params string[] removables)
    {
        return Trim("trimEnd", operand, removables);
    }

    private static string Trim(string name, string operand, string[] removables)
    {
        return "{\"operator\": \""
            + name
            + "\", \"type\": "
            + Type("string", IsNullable(operand))
            + ", \"operand\": "
            + operand
            + ", \"removables\": ["
            + string.Join(", ", removables.Select(Text))
            + "]}";
    }

    // Never null: a null value is left out.
    private static string ConcatWith(string separator, params string[] values)
    {
        return "{\"operator\": \"concatWith\", \"type\": "
            + Type("string")
            + ", \"separator\": "
            + Text(separator)
            + ", \"values\": ["
            + string.Join(", ", values)
            + "]}";
    }

    private static string Pad(string name, string operand, string length, string fill)
    {
        return Op(
            name,
            "string",
            ("operand", operand),
            ("length", length),
            ("fill", fill)
        );
    }

    private static string Repeat(string operand, string count)
    {
        return Op("repeat", "string", ("operand", operand), ("count", count));
    }

    private static string SplitPart(string operand, string delimiter, string index)
    {
        return Op(
            "splitPart",
            "string",
            ("operand", operand),
            ("delimiter", delimiter),
            ("index", index)
        );
    }

    private static string AsString(string operand)
    {
        return Op("asString", "string", ("operand", operand));
    }

    private static string Modulo(string type, string left, string right)
    {
        return Op("modulo", type, ("left", left), ("right", right));
    }

    private static string IntegerDivide(string left, string right)
    {
        return Op("integerDivide", "integer", ("left", left), ("right", right));
    }

    private static string Round(string type, string operand, string digits, string? mode)
    {
        return mode is null
            ? Op("round", type, ("operand", operand), ("digits", Integer(digits)))
            : Op(
                "round",
                type,
                ("operand", operand),
                ("digits", Integer(digits)),
                ("mode", "\"" + mode + "\"")
            );
    }

    private static string Truncate(string type, string operand, string digits)
    {
        return Op("truncate", type, ("operand", operand), ("digits", Integer(digits)));
    }

    private static string Unary(string name, string type, string operand)
    {
        return Op(name, type, ("operand", operand));
    }

    private static string Compare(string comparison, string left, string right)
    {
        return $$"""{"operator": "{{comparison}}", "type": {"name": "boolean"}, "left": {{left}}, "right": {{right}}}""";
    }

    private static string And(params string[] conditions)
    {
        return "{\"operator\": \"and\", \"type\": {\"name\": \"boolean\"}, \"conditions\": ["
            + string.Join(", ", conditions)
            + "]}";
    }

    private static string If(string condition, string then, string otherwise)
    {
        return "{\"operator\": \"if\", \"type\": "
            + Type(TypeName(then), IsNullable(then) || IsNullable(otherwise))
            + ", \"condition\": "
            + condition
            + ", \"then\": "
            + then
            + ", \"else\": "
            + otherwise
            + "}";
    }

    private static string Coalesce(params string[] values)
    {
        return "{\"operator\": \"coalesce\", \"type\": "
            + Type(TypeName(values[0]), IsNullable(values[^1]))
            + ", \"values\": ["
            + string.Join(", ", values)
            + "]}";
    }

    private static string Aggregate(
        string name,
        string type,
        bool nullable,
        params (string Name, string Value)[] parts
    )
    {
        return "{\"operator\": \""
            + name
            + "\", \"type\": "
            + Type(type, nullable)
            + string.Concat(parts.Select(part => $", \"{part.Name}\": {part.Value}"))
            + "}";
    }

    // An operator that is null when an operand is: its declared type is
    // nullable when the declared type of one of its operands is.
    private static string Op(
        string name,
        string type,
        params (string Name, string Value)[] operands
    )
    {
        return "{\"operator\": \""
            + name
            + "\", \"type\": "
            + Type(type, operands.Any(operand => IsNullable(operand.Value)))
            + string.Concat(
                operands.Select(operand => $", \"{operand.Name}\": {operand.Value}")
            )
            + "}";
    }

    // Whether an expression declares a nullable type: its own, the first
    // type written in it.
    private static bool IsNullable(string expression)
    {
        return Declared(expression).Contains("nullable", StringComparison.Ordinal);
    }

    private static string TypeName(string expression)
    {
        string declared = Declared(expression);
        int start =
            declared.IndexOf("\"name\": \"", StringComparison.Ordinal)
            + "\"name\": \"".Length;

        return declared[start..declared.IndexOf('"', start)];
    }

    private static string Declared(string expression)
    {
        int start = expression.IndexOf("\"type\": {", StringComparison.Ordinal);

        return expression.StartsWith('[')
                ? string.Concat(
                    Elements(expression).Select(Declared).Where(IsNullableText).Take(1)
                )
            : start < 0 ? ""
            : expression[start..(expression.IndexOf('}', start) + 1)];
    }

    private static bool IsNullableText(string declared)
    {
        return declared.Contains("nullable", StringComparison.Ordinal);
    }

    // The expressions of a list of two: "[a, b]" as it is written here.
    private static IEnumerable<string> Elements(string list)
    {
        int depth = 0;
        int start = 1;

        for (int index = 1; index < list.Length - 1; index++)
        {
            depth += list[index] switch
            {
                '{' => 1,
                '}' => -1,
                _ => 0,
            };

            if (depth == 0 && list[index] == ',')
            {
                yield return list[start..index].Trim();
                start = index + 1;
            }
        }

        yield return list[start..^1].Trim();
    }

    private sealed record Value(string Type, string Raw, Func<string, bool, string> Of)
    {
        // A literal of the type.
        public string Pivot => Literal(Type, Raw);

        public string List =>
            "{\"type\": {\"name\": \"" + Type + "List\"}, \"value\": [" + Raw + "]}";

        public string In(string source = Readings, bool outer = false)
        {
            return Of(source, outer);
        }

        // The declared type of the value over the readings.
        public string Typed()
        {
            return Json.Type(Type, IsNullable(In()));
        }

        public string Key(string alias)
        {
            return "{\"key\": \"" + alias + "\", \"type\": " + Typed() + "}";
        }

        // A column of a subquery that holds the value.
        public string Read(string subquery, string field)
        {
            return "{\"source\": \""
                + subquery
                + "\", \"field\": \""
                + field
                + "\", \"type\": "
                + Typed()
                + "}";
        }
    }
}
