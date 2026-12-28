using Pure.RelationalSchema.ColumnType;
using Pure.RelationalSchema.Storage.Abstractions;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Rewriting;

// The months between two instants in a time zone as they are handed over, no
// Docker: the instants and their local times named by one-row derived tables
// where the operands read the columns of tables, written as often as they are
// read elsewhere, and the function left as it is where that would copy
// functions of a zone.
public sealed class LocalMonthsTests
{
    private const string Function = "PureQLTime.DiffMonths(";

    private const string Named = ".Distinct()";

    private const string Start = "\"2024-01-31T10:00:00Z\"";

    // No row, so that nothing is computed once the tree is handed over.
    private static readonly IStoredSchemaDataSet EmptyReadings = new InlineTable(
        "t",
        "readings",
        ("id", new LongColumnType()),
        ("grp", new StringColumnType()),
        ("at", new DateTimeColumnType())
    ).With();

    private const string Tokyo = "Asia/Tokyo";

    private static readonly IQueryable<Pair> Pairs = new Pair[]
    {
        new(DateTime.UnixEpoch, DateTime.UnixEpoch),
    }.AsQueryable();

    private static readonly List<Pair> Held = [.. Pairs];

    private static readonly Func<Pair, DateTime> HeldSelector = pair => pair.At;

    private static readonly string At = Field("at");

    private static readonly string Months = Between(At);

    private static readonly string Grp = Field("grp");

    private static readonly string Id = Field("id");

    private static readonly string FirstAt =
        $$"""{"operator": "min", "type": {{Type("datetime", true)}}, "selector": {{At}} }""";

    private static readonly string Count =
        $$"""{"operator": "count", "type": {{Type("integer")}} }""";

    public static TheoryData<string, string> OverColumns =>
        new()
        {
            { "select", Selected(Months) },
            { "nested", Selected(Between(StartOfDay(At))) },
            { "months in the operand", Selected(Between(Added(At, Months))) },
            { "where", Selected(Id, $"\"where\": {IsNotNull(Months)},") },
            {
                "group key",
                $$"""
                    {
                      "from": {"entity": "t.readings"},
                      "groupBy": [{"alias": "k", "expression": {{Months}} }],
                      "select": [{"alias": "c", "expression": {{Count}} }]
                    }
                    """
            },
            {
                "selector of an aggregate",
                Grouped(
                    $$"""{"operator": "max", "type": {{Type(
                        "integer",
                        true
                    )}}, "selector": {{Months}} }"""
                )
            },
            { "order beside a window", Selected(RowNumber(Id), order: Months) },
            { "order of a window", Selected(RowNumber(Months)) },
            { "inner join", Joined("inner") },
            { "left join", Joined("left") },
            {
                "subquery",
                OverSubquery(
                    $$"""
                    {
                      "from": {"entity": "t.readings"},
                      "select": [
                        {"alias": "id", "expression": {{Id}} },
                        {"alias": "at", "expression": {{At}} }
                      ],
                      "orderBy": [{"column": "id"}],
                      "pagination": {"skip": 1, "take": 5}
                    }
                    """
                )
            },
        };

    [Theory]
    [MemberData(nameof(OverColumns))]
    public void MonthsBetweenColumnsAreCountedOverNamedClocks(string clause, string json)
    {
        string tree = Tree(json);

        Assert.False(tree.Contains(Function, StringComparison.Ordinal), clause);
        Assert.True(tree.Contains(Named, StringComparison.Ordinal), clause);
    }

    public static TheoryData<string, string> OverGroups =>
        new()
        {
            { "aggregate", Grouped(Between(FirstAt)) },
            { "full join", Joined("full") },
            {
                "key",
                $$"""
                    {
                      "from": {"entity": "t.readings"},
                      "groupBy": [{"alias": "k", "expression": {{At}} }],
                      "select": [{"alias": "m", "expression": {{Between(Key("k"))}} }]
                    }
                    """
            },
            {
                "having",
                $$"""
                    {
                      "from": {"entity": "t.readings"},
                      "groupBy": [{"alias": "k", "expression": {{At}} }],
                      "having": {{IsNotNull(Between(Key("k")))}},
                      "select": [{"alias": "c", "expression": {{Count}} }]
                    }
                    """
            },
            {
                "total",
                $$"""
                    {
                      "from": {"entity": "t.readings"},
                      "aggregate": [{"alias": "m", "expression": {{Between(FirstAt)}} }]
                    }
                    """
            },
            {
                "subquery of distinct rows",
                OverSubquery(
                    $$"""
                    {
                      "from": {"entity": "t.readings"},
                      "select": [
                        {"alias": "id", "expression": {{Id}} },
                        {"alias": "at", "expression": {{At}} }
                      ],
                      "distinctBy": ["at"],
                      "orderBy": [{"column": "id"}],
                      "pagination": {"skip": 1, "take": 5}
                    }
                    """
                )
            },
            {
                "subquery of groups",
                OverSubquery(
                    $$"""
                    {
                      "from": {"entity": "t.readings"},
                      "groupBy": [{"alias": "k", "expression": {{Grp}} }],
                      "select": [{"alias": "at", "expression": {{FirstAt}} }]
                    }
                    """
                )
            },
            {
                "subquery of a window",
                OverSubquery(
                    $$"""
                    {
                      "from": {"entity": "t.readings"},
                      "select": [{"alias": "at", "expression": {"operator": "max",
                        "type": {{Type("datetime", true)}}, "selector": {{At}},
                        "over": {"partitionBy": [{{Grp}}]} } }]
                    }
                    """
                )
            },
            {
                "subquery of a set operation",
                OverSubquery(
                    $$"""
                    {
                      "unionAll": [
                        {
                          "from": {"entity": "t.readings"},
                          "select": [{"alias": "at", "expression": {{At}} }]
                        },
                        {
                          "from": {"entity": "t.readings"},
                          "select": [{"alias": "at", "expression": {{At}} }]
                        }
                      ]
                    }
                    """
                )
            },
        };

    [Theory]
    [MemberData(nameof(OverGroups))]
    public void MonthsBetweenOtherValuesAreCountedInPlace(string clause, string json)
    {
        string tree = Tree(json);

        Assert.False(tree.Contains(Function, StringComparison.Ordinal), clause);
        Assert.False(tree.Contains(Named, StringComparison.Ordinal), clause);
    }

    // The provider walks a row of all the windows for every operator of a subquery over
    // it, and each window multiplies the walk: beside four averages it takes minutes.
    [Theory]
    [InlineData(1, true)]
    [InlineData(4, false)]
    [InlineData(12, false)]
    public void MonthsBesideManyWindowsAreCountedInPlace(int windows, bool named)
    {
        string tree = Tree(BesideAverages(windows, Months));

        Assert.DoesNotContain(Function, tree, StringComparison.Ordinal);
        Assert.Equal(named, tree.Contains(Named, StringComparison.Ordinal));
    }

    [Fact]
    public void MonthsInAZoneBesideManyWindowsAreLeftToTheInterpreter()
    {
        string tree = Tree(BesideAverages(4, Between(StartOfDay(At))));

        Assert.Contains(Function, tree, StringComparison.Ordinal);
        Assert.DoesNotContain(Named, tree, StringComparison.Ordinal);
    }

    [Fact]
    public void MonthsBetweenKeysInAZoneAreLeftToTheInterpreter()
    {
        string tree = Tree(
            $$"""
            {
              "from": {"entity": "t.readings"},
              "groupBy": [{"alias": "k", "expression": {{At}} }],
              "select": [{"alias": "m", "expression": {{Between(
                StartOfDay(Key("k"))
            )}} }]
            }
            """
        );

        Assert.Contains(Function, tree, StringComparison.Ordinal);
        Assert.DoesNotContain(Named, tree, StringComparison.Ordinal);
    }

    // Rows of hand-written LINQ, through operators the interpreter does not write.
    public static TheoryData<IQueryable<long>> HandWrittenRows =>
        [
            Pairs.Select(
                (pair, index) => PureQLTime.DiffMonths(pair.At, pair.Other, Tokyo)
            ),
            Pairs
                .OrderBy(pair => pair.At)
                .ThenByDescending(pair => pair.Other)
                .Skip(1)
                .Take(2)
                .DefaultIfEmpty()
                .Select(pair =>
                    PureQLTime.DiffMonths(pair!.At, DateTime.UnixEpoch, Tokyo)
                ),
            Pairs
                .OrderByDescending(pair => pair.At)
                .ThenBy(pair => pair.Other)
                .Distinct()
                .Select(pair => PureQLTime.DiffMonths(pair.At, pair.Other, Tokyo)),
            Pairs
                .GroupJoin(
                    Pairs,
                    pair => pair.At,
                    other => other.At,
                    (pair, others) =>
                        new ValueTuple<Pair, IEnumerable<Pair>>(pair, others)
                )
                .Select(joined =>
                    PureQLTime.DiffMonths(joined.Item1.At, joined.Item1.Other, Tokyo)
                ),
        ];

    [Theory]
    [MemberData(nameof(HandWrittenRows))]
    public void MonthsBetweenColumnsOfHandWrittenRowsAreCountedOverNamedClocks(
        IQueryable<long> rows
    )
    {
        string tree = TreeText.Of(LocalMonths.Rewritten(rows.Expression));

        Assert.DoesNotContain(Function, tree, StringComparison.Ordinal);
        Assert.Equal(Derived(TreeText.Of(rows.Expression)) + 2, Derived(tree));
    }

    [Fact]
    public void MonthsBetweenValuesOfUnknownOriginAreCountedInPlace()
    {
        IQueryable<long>[] queries =
        [
            Pairs.Select(
                (pair, index) =>
                    PureQLTime.DiffMonths(pair.At, pair.At.AddDays(index), Tokyo)
            ),
            Pairs.Select(pair =>
                PureQLTime.DiffMonths(
                    Held.Select(HeldSelector).First(),
                    pair.Other,
                    Tokyo
                )
            ),
            Pairs.SelectMany(
                pair => Pairs.Where(other => other.At > pair.At),
                (pair, other) => PureQLTime.DiffMonths(pair.At, other.At, Tokyo)
            ),
            Pairs
                .Select(pair => pair.At)
                .Union(Pairs.Select(pair => pair.Other))
                .Select(at => PureQLTime.DiffMonths(at, DateTime.UnixEpoch, Tokyo)),
        ];

        Assert.All(
            queries,
            query =>
            {
                string tree = TreeText.Of(LocalMonths.Rewritten(query.Expression));

                Assert.DoesNotContain(Function, tree, StringComparison.Ordinal);
                Assert.Equal(0, Derived(tree));
            }
        );
    }

    // The translator computes what reads no row with the interpreter's function,
    // and a zone whose text fails is the interpreter's to fail.
    [Fact]
    public void MonthsOfLiteralsAndOfAZoneThatFailsAreLeftToTheInterpreter()
    {
        IQueryable<long>[] queries =
        [
            Pairs.Select(pair =>
                PureQLTime.DiffMonths(DateTime.UnixEpoch, DateTime.UnixEpoch, Tokyo)
            ),
            Pairs.Select(pair =>
                PureQLTime.DiffMonths(pair.At, pair.Other, PureQLText.Repeat("a", -1L))
            ),
        ];

        Assert.All(
            queries,
            query =>
                Assert.Equal(
                    TreeText.Of(query.Expression),
                    TreeText.Of(LocalMonths.Rewritten(query.Expression))
                )
        );
    }

    // The tree is read once for the operands of every call: an operand read
    // again at every level would take minutes at this depth.
    [Fact]
    public void OperatorsNestedInOneAnotherAreReadOnce()
    {
        const int depth = 40;
        string subqueries = string.Join(
            ", ",
            Enumerable
                .Range(0, depth)
                .Select(level =>
                    $$"""
                    {"name": "s{{level}}", "query": {
                      "from": {{(
                        level == 0
                            ? /*lang=json,strict*/ """{"entity": "t.readings"}"""
                            : $$"""{"subquery": "s{{level - 1}}"}"""
                    )}},
                      "select": [{"alias": "at", "expression": {"source": "{{(
                        level == 0 ? "t.readings" : $"s{level - 1}"
                    )}}", "field": "at", "type": {{Type("datetime", true)}} } }],
                      "distinctBy": ["at"]
                    } }
                    """
                )
        );

        Assert.DoesNotContain(
            Function,
            Tree(
                $$"""
                {
                  "subqueries": [{{subqueries}}],
                  "from": {"subquery": "s{{depth - 1}}"},
                  "select": [{"alias": "m", "expression": {{Between(
                    $$"""
                    {"source": "s{{depth - 1}}", "field": "at", "type": {{Type(
                        "datetime",
                        true
                    )}} }
                    """
                )}} }]
                }
                """
            ),
            StringComparison.Ordinal
        );
    }

    private static string Tree(string json)
    {
        RefusingProvider provider = new();
        PureQLProjection projection = new(
            [
                new PureQLPostgreSqlSchemaDataSet(
                    RefusingTable.Schema(EmptyReadings, provider)
                ),
            ],
            Query(json)
        );

        _ = projection.ToList();
        Assert.Equal(QueryExecution.InMemory, projection.Execution);

        return TreeText.Of(Assert.Single(provider.Queries));
    }

    private static int Derived(string tree)
    {
        return tree.Split(Named).Length - 1;
    }

    private static string Added(string operand, string months)
    {
        return $$"""
            {"operator": "datetimeAddMonths", "type": {{Type("datetime", true)}},
             "operand": {{operand}}, "months": {{months}},
             "zone": {{Literal("string", "\"Asia/Tokyo\"")}} }
            """;
    }

    private static string Between(string right)
    {
        return $$"""
            {"operator": "datetimeDiffMonths", "type": {{Type("integer", true)}},
             "left": {{Literal("datetime", Start)}}, "right": {{right}},
             "zone": {{Literal("string", "\"Asia/Tokyo\"")}} }
            """;
    }

    private static string StartOfDay(string operand)
    {
        return $$"""
            {"operator": "startOfDay", "type": {{Type("datetime", true)}},
             "operand": {{operand}}, "zone": {{Literal("string", "\"Asia/Tokyo\"")}} }
            """;
    }

    private static string IsNotNull(string value)
    {
        return $$"""
            {"operator": "notEqual", "type": {{Type("boolean")}}, "left": {{value}},
             "right": {"type": {{Type("integer", true)}}, "value": null} }
            """;
    }

    private static string RowNumber(string order)
    {
        return $$"""
            {"operator": "rowNumber", "type": {{Type("integer")}},
             "over": {"orderBy": [{"expression": {{order}} }]} }
            """;
    }

    private static string Key(string key)
    {
        return $$"""{"key": "{{key}}", "type": {{Type("datetime", true)}} }""";
    }

    private static string Selected(
        string value,
        string clauses = "",
        string? order = null
    )
    {
        return $$"""
            {
              "from": {"entity": "t.readings"},
              {{clauses}}
              "select": [{"alias": "v", "expression": {{value}} }],
              "orderBy": [{"expression": {{order ?? Id}} }]
            }
            """;
    }

    private static string Grouped(string value)
    {
        return $$"""
            {
              "from": {"entity": "t.readings"},
              "groupBy": [{"alias": "k", "expression": {{Grp}} }],
              "select": [{"alias": "v", "expression": {{value}} }]
            }
            """;
    }

    private static string BesideAverages(int windows, string value)
    {
        IEnumerable<string> averages = Enumerable
            .Range(1, windows)
            .Select(index =>
                $$"""{"alias": "a{{index}}", "expression": {"operator": "average", "type": {{Type("decimal")}}, "selector": {{Id}}, "over": {"orderBy": [{"expression": {{Id}} }], "frame": {"preceding": {{index}} } } } }"""
            );

        return $$"""
            {
              "from": {"entity": "t.readings"},
              "select": [{"alias": "m", "expression": {{value}} }, {{string.Join(
                ", ",
                averages
            )}}]
            }
            """;
    }

    private static string Joined(string kind)
    {
        return $$"""
            {
              "from": {"entity": "t.readings"},
              "joins": [{"kind": "{{kind}}", "entity": "t.readings", "alias": "o",
                "on": {"operator": "equal", "type": {{Type("boolean")}},
                  "left": {{Id}},
                  "right": {"source": "o", "field": "id", "type": {{Type("integer")}} } } }],
              "select": [{"alias": "v", "expression": {{Between(
                $$"""{"source": "o", "field": "at", "type": {{Type("datetime", true)}} }"""
            )}} }]
            }
            """;
    }

    private static string OverSubquery(string query)
    {
        return $$"""
            {
              "subqueries": [{"name": "s", "query": {{query}} }],
              "from": {"subquery": "s"},
              "select": [{"alias": "v", "expression": {{Between(
                $$"""{"source": "s", "field": "at", "type": {{Type("datetime", true)}} }"""
            )}} }]
            }
            """;
    }

    public sealed record Pair(DateTime At, DateTime Other);
}
