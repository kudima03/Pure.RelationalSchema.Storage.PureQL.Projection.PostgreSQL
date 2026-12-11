using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using PureQL.CSharp.Model;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// Window functions where a query takes them besides a column of its select:
// in its orderBy, under if, coalesce, and and or (lazily: a window that fails
// is no error for a row that does not evaluate it), with rewritten functions
// in their keys, selectors and predicates, over the rows of set operations
// and of grouped subqueries, and the aggregates PostgreSQL has no window
// form for; and the order of strings and uuids by code point and by value in
// every place that orders them, with a character above U+FFFF next to one in
// U+E000..U+FFFF, which UTF-16 code units order the other way. Every query
// gives exactly the interpreter's result in memory. Needs Docker.
public sealed class WindowContextTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private readonly PostgreSqlDatabase _database = database;

    // The label, but "～z" (U+FF5E) in the first reading and "😀a"
    // (U+1F600) in the second: by code point the first is the smaller, by
    // UTF-16 code unit the second.
    private static string Texts =>
        If(
            "string",
            IdIs("1"),
            Text("\\uff5ez"),
            If("string", IdIs("2"), Text("😀a"), Field("label"))
        );

    // The uid, but uuids whose every field has its highest bit set in the
    // first two readings.
    private static string Uuids =>
        If(
            "uuid",
            IdIs("1"),
            Literal("uuid", "\"ffffffff-ffff-ffff-ffff-ffffffffffff\""),
            If(
                "uuid",
                IdIs("2"),
                Literal("uuid", "\"80000000-8000-8000-8000-800000000000\""),
                Field("uid")
            )
        );

    private static string ByIdDescending => "{\"orderBy\": [" + Desc(Field("id")) + "]}";

    private static string Partitioned => "{\"partitionBy\": [" + Field("grp") + "]}";

    private static string ByGroup =>
        "{\"partitionBy\": ["
        + Field("grp")
        + "], \"orderBy\": ["
        + Asc(Field("id"))
        + "]}";

    // A window function as a key of the query's order.
    [Fact]
    public void WindowInTheOrderOfAQueryIsTranslated()
    {
        PureQLQuery query = Query(
            $$"""
            {
              "from": {"entity": "t.readings"},
              "select": [{"alias": "id", "expression": {{Field("id")}}}],
              "orderBy": [
                {"expression": {{Function(
                "denseRank",
                "{\"orderBy\": [" + Desc(Field("grp")) + "]}"
            )}}},
                {"expression": {{Function("rowNumber", ByGroup)}}, "direction": "desc"}
              ]
            }
            """
        );

        Assert.Equal(QueryExecution.Translated, Same(query).Execution);
    }

    [Fact]
    public void WindowInTheOrderAndTheSelectWithPaginationIsTranslated()
    {
        PureQLQuery query = Query(
            $$"""
            {
              "from": {"entity": "t.readings"},
              "select": [
                {"alias": "id", "expression": {{Field("id")}}},
                {"alias": "running", "expression": {{Count(
                "{\"orderBy\": ["
                    + Asc(Field("id"))
                    + "], \"frame\": {\"preceding\": \"all\"}}"
            )}}}
              ],
              "orderBy": [{"expression": {{Function("rowNumber", ByIdDescending)}}}],
              "pagination": {"skip": 2, "take": 5}
            }
            """
        );

        Assert.Equal(QueryExecution.Translated, Same(query).Execution);
    }

    // Laziness: if evaluates only the branch it takes. The window divides by
    // n, which is 0 in the partition of the null group only, and the rows of
    // that partition do not evaluate it. PostgreSQL computes a window
    // function for every row of the query, whatever reads it, and would
    // divide by zero: a window read lazily that aggregates what may fail
    // stays in memory.
    [Fact]
    public void WindowThatFailsOnlyWhereItIsNotEvaluatedIsNoError()
    {
        string window =
            "{\"operator\": \"sum\", \"type\": "
            + Type("integer")
            + ", \"selector\": "
            + Divided()
            + ", \"over\": {\"partitionBy\": ["
            + Field("grp")
            + "]}}";

        Assert.Equal(
            QueryExecution.InMemory,
            Same(
                Valued(
                    If(
                        "integer",
                        Compare("notEqual", Field("grp"), Null("string")),
                        window,
                        Literal("integer", "0")
                    )
                )
            ).Execution
        );
    }

    // The same under coalesce, and and or: the window is the operand that is
    // not reached for the rows of the partition it fails in.
    [Fact]
    public void WindowThatFailsOnlyBehindAnEarlierOperandIsNoError()
    {
        string window =
            "{\"operator\": \"sum\", \"type\": "
            + Type("integer")
            + ", \"selector\": "
            + Divided()
            + ", \"over\": {\"partitionBy\": ["
            + Field("grp")
            + "]}}";
        string guarded =
            "{\"operator\": \"and\", \"type\": "
            + Type("boolean")
            + ", \"conditions\": ["
            + Compare("notEqual", Field("grp"), Null("string"))
            + ", "
            + Compare("greaterThan", window, Literal("integer", "0"))
            + "]}";

        Assert.Equal(QueryExecution.InMemory, Same(Valued(guarded)).Execution);
    }

    // An aggregate of values that are only read cannot fail, so the window
    // is PostgreSQL's also where it is read lazily; previous too.
    [Theory]
    [InlineData("sum")]
    [InlineData("max")]
    [InlineData("count")]
    [InlineData("previous")]
    public void WindowReadLazilyThatCannotFailIsTranslated(string function)
    {
        bool previous = function == "previous";
        string window =
            "{\"operator\": \""
            + function
            + "\", \"type\": "
            + Type("integer", previous)
            + (
                previous ? ", \"operand\": " + Field("n")
                : function == "count" ? ""
                : ", \"selector\": " + Field("id")
            )
            + ", \"over\": "
            + (previous ? ByGroup : Partitioned)
            + "}";

        Assert.Equal(
            QueryExecution.Translated,
            Same(
                Valued(
                    If(
                        "integer",
                        Compare("notEqual", Field("grp"), Null("string")),
                        window,
                        Literal("integer", "0"),
                        previous
                    )
                )
            ).Execution
        );
    }

    // previous of what may fail, read lazily, stays in memory as an
    // aggregate does.
    [Fact]
    public void PreviousOfWhatMayFailReadLazilyRunsInMemory()
    {
        string window =
            "{\"operator\": \"previous\", \"type\": "
            + Type("integer", true)
            + ", \"operand\": "
            + Divided()
            + ", \"over\": "
            + ByGroup
            + "}";

        Assert.Equal(
            QueryExecution.InMemory,
            Same(
                Valued(
                    If(
                        "integer",
                        Compare("notEqual", Field("grp"), Null("string")),
                        window,
                        Literal("integer", "0"),
                        true
                    )
                )
            ).Execution
        );
    }

    // What may fail aggregated by a window every row evaluates is
    // PostgreSQL's: it fails for the rows it fails for in memory.
    [Fact]
    public void WindowThatMayFailReadByEveryRowIsTranslated()
    {
        string window =
            "{\"operator\": \"sum\", \"type\": "
            + Type("integer")
            + ", \"selector\": {\"operator\": \"integerDivide\", \"type\": "
            + Type("integer")
            + ", \"left\": "
            + Literal("integer", "100")
            + ", \"right\": "
            + Field("id")
            + "}, \"over\": "
            + Partitioned
            + "}";

        Assert.Equal(QueryExecution.Translated, Same(Valued(window)).Execution);
    }

    // Under if with a window that fails nowhere, the query is translated.
    [Fact]
    public void WindowUnderAConditionIsTranslated()
    {
        Assert.Equal(
            QueryExecution.Translated,
            Same(
                Valued(
                    If(
                        "integer",
                        Compare("notEqual", Field("grp"), Null("string")),
                        Function("rank", ByGroup),
                        Literal("integer", "0")
                    )
                )
            ).Execution
        );
    }

    // The aggregates PostgreSQL has no window form for, or computes
    // otherwise, run in memory.
    [Theory]
    [InlineData("countDistinct", "integer", false)]
    [InlineData("average", "decimal", true)]
    [InlineData("median", "decimal", true)]
    public void AggregateWithoutAWindowFormRunsInMemory(
        string aggregate,
        string type,
        bool nullable
    )
    {
        string window =
            "{\"operator\": \""
            + aggregate
            + "\", \"type\": "
            + Type(type, nullable)
            + ", \"selector\": "
            + Field("n")
            + ", \"over\": {\"partitionBy\": ["
            + Field("grp")
            + "]}}";

        Assert.Equal(QueryExecution.InMemory, Same(Valued(window)).Execution);
    }

    // One window PostgreSQL computes and one that stays in memory in the
    // same select: the whole query runs in memory, from the interpreter's
    // own tree.
    [Fact]
    public void RewrittenWindowBesideAKeptOneRunsInMemory()
    {
        PureQLQuery query = Query(
            $$"""
            {
              "from": {"entity": "t.readings"},
              "select": [
                {"alias": "id", "expression": {{Field("id")}}},
                {"alias": "rank", "expression": {{Function("rank", ByGroup)}}},
                {"alias": "mean", "expression": {"operator": "average", "type": {{Type(
                "decimal",
                true
            )}}, "selector": {{Field("amount")}}, "over": {"partitionBy": [{{Field(
                "grp"
            )}}]} } }
              ],
              "orderBy": [{"expression": {{Field("id")}}}]
            }
            """
        );

        Assert.Equal(QueryExecution.InMemory, Same(query).Execution);
    }

    // Rewritten functions in the partition, the order, the selector and the
    // predicate of a window.
    [Fact]
    public void WindowWithFunctionsInEveryPartIsTranslated()
    {
        string length =
            "{\"operator\": \"length\", \"type\": "
            + Type("integer")
            + ", \"operand\": "
            + Field("label")
            + "}";
        string quarter =
            "{\"operator\": \"quarter\", \"type\": "
            + Type("integer", true)
            + ", \"operand\": "
            + Field("day")
            + "}";
        string modulo =
            "{\"operator\": \"modulo\", \"type\": "
            + Type("integer")
            + ", \"left\": "
            + Field("id")
            + ", \"right\": "
            + Literal("integer", "3")
            + "}";
        string over =
            "{\"partitionBy\": ["
            + quarter
            + "], \"orderBy\": ["
            + Asc(length)
            + ", "
            + Desc(Field("id"))
            + "], \"frame\": {\"preceding\": 1, \"following\": 1}}";
        string window =
            "{\"operator\": \"sum\", \"type\": "
            + Type("integer")
            + ", \"selector\": "
            + length
            + ", \"predicate\": "
            + Compare("notEqual", modulo, Literal("integer", "0"))
            + ", \"over\": "
            + over
            + "}";

        Assert.Equal(QueryExecution.Translated, Same(Valued(window)).Execution);
    }

    // A window over the rows of a set operation, and a window in each input
    // of one.
    [Theory]
    [InlineData("unionAll")]
    [InlineData("union")]
    [InlineData("intersect")]
    [InlineData("except")]
    public void WindowOverAndInsideASetOperationGivesTheInterpretersResult(
        string operation
    )
    {
        string input =
            "{\"from\": {\"entity\": \"t.readings\"}, \"where\": "
            + Compare("lessThanOrEqual", Field("id"), Literal("integer", "7"))
            + ", \"select\": [{\"alias\": \"id\", \"expression\": "
            + Field("id")
            + "}, {\"alias\": \"n\", \"expression\": "
            + Function("rowNumber", ByIdDescending)
            + "}]}";
        string other =
            "{\"from\": {\"entity\": \"t.readings\"}, \"where\": "
            + Compare("greaterThan", Field("id"), Literal("integer", "3"))
            + ", \"select\": [{\"alias\": \"id\", \"expression\": "
            + Field("id")
            + "}, {\"alias\": \"n\", \"expression\": "
            + Function("rowNumber", "{\"orderBy\": [" + Asc(Field("id")) + "]}")
            + "}]}";
        string id = /*lang=json,strict*/
            """{"source": "s", "field": "id", "type": {"name": "integer"}}""";
        string n = /*lang=json,strict*/
            """{"source": "s", "field": "n", "type": {"name": "integer"}}""";
        PureQLQuery query = Query(
            $$"""
            {
              "subqueries": [{"name": "s", "query": {"{{operation}}": [{{input}}, {{other}}]} }],
              "from": {"subquery": "s"},
              "select": [
                {"alias": "id", "expression": {{id}}},
                {"alias": "n", "expression": {{n}}},
                {"alias": "rank", "expression": {{Function(
                "rank",
                "{\"orderBy\": [" + Asc(n) + ", " + Desc(id) + "]}"
            )}}}
              ],
              "orderBy": [{"expression": {{id}}}, {"expression": {{n}}}]
            }
            """
        );

        _ = Same(query);
    }

    // A window over the groups of a grouped subquery.
    [Fact]
    public void WindowOverAGroupedSubqueryIsTranslated()
    {
        string grp = /*lang=json,strict*/
            """{"source": "s", "field": "grp", "type": {"name": "string", "nullable": true}}""";
        string rows = /*lang=json,strict*/
            """{"source": "s", "field": "rows", "type": {"name": "integer"}}""";
        PureQLQuery query = Query(
            $$"""
            {
              "subqueries": [{"name": "s", "query": {
                "from": {"entity": "t.readings"},
                "groupBy": [{"alias": "g", "expression": {{Field("grp")}}}],
                "select": [
                  {"alias": "grp", "expression": {"key": "g", "type": {{Type(
                "string",
                true
            )}} } },
                  {"alias": "rows", "expression": {"operator": "count", "type": {{Type(
                "integer"
            )}} } }
                ]
              } }],
              "from": {"subquery": "s"},
              "select": [
                {"alias": "grp", "expression": {{grp}}},
                {"alias": "share", "expression": {{Function(
                "cumulativeDistribution",
                "{\"orderBy\": [" + Asc(rows) + "]}",
                "decimal"
            )}}},
                {"alias": "before", "expression": {"operator": "previous", "type": {{Type(
                "string",
                true
            )}}, "operand": {{grp}}, "over": {"orderBy": [{{Asc(grp)}}]} } }
              ],
              "orderBy": [{"expression": {{grp}}}]
            }
            """
        );

        Assert.Equal(QueryExecution.Translated, Same(query).Execution);
    }

    // Strings in the order of code points, in every place that orders them:
    // "～z" before "😀a".
    public static TheoryData<string> StringOrders =>
        [
            "order",
            "order descending",
            "window order",
            "window partition",
            "group extremes",
            "total extremes",
            "greatest and least",
            "comparison",
            "first and last",
            "distinct by",
        ];

    [Theory]
    [MemberData(nameof(StringOrders))]
    public void StringsAreOrderedByCodePointEverywhere(string place)
    {
        _ = Same(Ordered(place, Texts, "string"));
    }

    // The places PostgreSQL orders the strings of in the "C" collation.
    [Theory]
    [InlineData("order")]
    [InlineData("order descending")]
    [InlineData("window order")]
    [InlineData("window partition")]
    [InlineData("comparison")]
    [InlineData("distinct by")]
    public void StringsOrderedByCodePointAreOrderedByPostgreSql(string place)
    {
        Assert.Equal(
            QueryExecution.Translated,
            Same(Ordered(place, Texts, "string")).Execution
        );
    }

    // Uuids in the order of their value, as their text orders them, in every
    // place that orders them.
    [Theory]
    [MemberData(nameof(StringOrders))]
    public void UuidsAreOrderedByValueEverywhere(string place)
    {
        _ = Same(Ordered(place, Uuids, "uuid"));
    }

    [Theory]
    [InlineData("order")]
    [InlineData("order descending")]
    [InlineData("window order")]
    [InlineData("window partition")]
    [InlineData("comparison")]
    public void UuidsOrderedByValueAreOrderedByPostgreSql(string place)
    {
        Assert.Equal(
            QueryExecution.Translated,
            Same(Ordered(place, Uuids, "uuid")).Execution
        );
    }

    // A query that orders or compares the value in a place.
    private static PureQLQuery Ordered(string place, string value, string type)
    {
        string bound =
            type == "string"
                ? Text("\\uffff")
                : Literal("uuid", "\"90000000-0000-0000-0000-000000000000\"");

        return place switch
        {
            "order" => Query(
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "select": [{"alias": "id", "expression": {{Field(
                    "id"
                )}}}, {"alias": "value", "expression": {{value}}}],
                  "orderBy": [{"expression": {{value}}}]
                }
                """
            ),
            "order descending" => Query(
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "select": [{"alias": "id", "expression": {{Field("id")}}}],
                  "orderBy": [{"expression": {{value}}, "direction": "desc"}],
                  "pagination": {"take": 4}
                }
                """
            ),
            "window order" => Valued(
                Function("rank", "{\"orderBy\": [" + Desc(value) + "]}")
            ),
            "window partition" => Valued(
                Function(
                    "rowNumber",
                    "{\"partitionBy\": ["
                        + value
                        + "], \"orderBy\": ["
                        + Asc(Field("id"))
                        + "]}"
                )
            ),
            "group extremes" => Query(
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "groupBy": [{"alias": "g", "expression": {{Compare(
                    "lessThan",
                    Field("id"),
                    Literal("integer", "6")
                )}}}],
                  "select": [
                    {"alias": "g", "expression": {"key": "g", "type": {{Type("boolean")}} } },
                    {"alias": "least", "expression": {"operator": "min", "type": {{Type(
                    type
                )}}, "selector": {{value}} } },
                    {"alias": "greatest", "expression": {"operator": "max", "type": {{Type(
                    type
                )}}, "selector": {{value}} } }
                  ],
                  "orderBy": [{"column": "g"}]
                }
                """
            ),
            "total extremes" => Query(
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "aggregate": [
                    {"alias": "least", "expression": {"operator": "min", "type": {{Type(
                    type,
                    true
                )}}, "selector": {{value}} } },
                    {"alias": "greatest", "expression": {"operator": "max", "type": {{Type(
                    type,
                    true
                )}}, "selector": {{value}} } }
                  ]
                }
                """
            ),
            "greatest and least" => Query(
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "select": [
                    {"alias": "id", "expression": {{Field("id")}}},
                    {"alias": "least", "expression": {"operator": "least", "type": {{Type(
                    type
                )}}, "values": [{{value}}, {{bound}}]} },
                    {"alias": "greatest", "expression": {"operator": "greatest", "type": {{Type(
                    type
                )}}, "values": [{{value}}, {{bound}}]} }
                  ],
                  "orderBy": [{"expression": {{Field("id")}}}]
                }
                """
            ),
            "comparison" => Query(
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "where": {{Compare("greaterThanOrEqual", value, bound)}},
                  "select": [
                    {"alias": "id", "expression": {{Field("id")}}},
                    {"alias": "below", "expression": {{Compare(
                    "lessThan",
                    bound,
                    value
                )}}}
                  ],
                  "orderBy": [{"expression": {{Field("id")}}}]
                }
                """
            ),
            "first and last" => Query(
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "groupBy": [{"alias": "g", "expression": {{Compare(
                    "lessThan",
                    Field("id"),
                    Literal("integer", "6")
                )}}}],
                  "select": [
                    {"alias": "g", "expression": {"key": "g", "type": {{Type("boolean")}} } },
                    {"alias": "first", "expression": {"operator": "first", "type": {{Type(
                    "integer"
                )}}, "selector": {{Field("id")}}, "orderBy": [{{Asc(value)}}]} },
                    {"alias": "last", "expression": {"operator": "last", "type": {{Type(
                    "integer"
                )}}, "selector": {{Field("id")}}, "orderBy": [{{Asc(value)}}]} }
                  ],
                  "orderBy": [{"column": "g"}]
                }
                """
            ),
            _ => Query(
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "select": [
                    {"alias": "g", "expression": {{Field("grp")}}},
                    {"alias": "id", "expression": {{Field("id")}}}
                  ],
                  "orderBy": [{"expression": {{value}}, "direction": "desc"}],
                  "distinctBy": ["g"]
                }
                """
            ),
        };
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

    // 100 divided by n, in integers: an error where n is 0.
    private static string Divided()
    {
        return "{\"operator\": \"integerDivide\", \"type\": "
            + Type("integer", true)
            + ", \"left\": "
            + Literal("integer", "100")
            + ", \"right\": "
            + Field("n")
            + "}";
    }

    private static string Function(string name, string over, string type = "integer")
    {
        return $$"""{"operator": "{{name}}", "type": {{Type(type)}}, "over": {{over}}}""";
    }

    private static string Count(string over)
    {
        return Function("count", over);
    }

    private static string Asc(string key)
    {
        return "{\"expression\": " + key + "}";
    }

    private static string Desc(string key)
    {
        return "{\"expression\": " + key + ", \"direction\": \"desc\"}";
    }

    private static string IdIs(string id)
    {
        return Compare("equal", Field("id"), Literal("integer", id));
    }

    private static string Text(string value)
    {
        return Literal("string", "\"" + value + "\"");
    }

    private static string Null(string type)
    {
        return "{\"type\": " + Type(type, true) + ", \"value\": null}";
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
        bool nullable = false
    )
    {
        return $$"""{"operator": "if", "type": {{Type(
            type,
            nullable
        )}}, "condition": {{condition}}, "then": {{then}}, "else": {{otherwise}}}""";
    }
}
