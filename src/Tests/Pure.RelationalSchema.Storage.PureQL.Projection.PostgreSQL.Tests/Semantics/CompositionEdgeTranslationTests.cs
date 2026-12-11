using Pure.RelationalSchema.Abstractions.Table;
using Pure.RelationalSchema.Storage.Abstractions;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.DataSet;
using PureQL.CSharp.Model;
using PureQL.CSharp.Model.RowExpressions;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// The dataset composed with what is around it, over the fixtures stored in
// PostgreSQL: LINQ whose lambdas reach a table of the dataset in every way
// C# reaches a value (a local, a member of a captured object, a static, a
// call, an element), LINQ over a filtered table of the dataset, a query over
// two schemas of which one, both or none are read through the dataset,
// filtered datasets and datasets in each other, and LINQ over a projection.
// Each gives what the origin gives, or the interpreter's result in memory.
// Needs Docker.
public sealed class CompositionEdgeTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private const string Unreplaced =
        "Bug: a table of the dataset reached in a lambda otherwise than as a local "
        + "(a member of a captured object, a static, a call) stays a RewritingTable: "
        + "NotSupportedException (reads sources other than stored tables), expected "
        + "the count the origin gives over its own table";

    private static IStoredTableDataSet? _shared;

    private readonly PostgreSqlDatabase _database = database;

    private static IStoredTableDataSet Shared => _shared!;

    private IStoredSchemaDataSet Stored => _database.Datasets[2];

    private ITable ReadingsTable => Stored.Keys.Single();

    private IStoredTableDataSet Origin => Stored[ReadingsTable];

    private IStoredTableDataSet Table =>
        new PureQLPostgreSqlSchemaDataSet(Stored)[ReadingsTable];

    // A local of the table's own type, which LINQ captures as a field of a
    // closure.
    [Fact]
    public void TableOfALocalIsTheOrigins()
    {
        AssertSame(table => Queryable.Count(table, row => table.Any()));
    }

    [Fact]
    public void TableOfALocalTypedAsAQueryIsTheOrigins()
    {
        AssertSame(table =>
        {
            IQueryable<IRow> query = table;
            return Queryable.Count(table, row => Queryable.Any(query));
        });
    }

    [Fact]
    public void TableOfALocalTypedAsASequenceIsTheOrigins()
    {
        AssertSame(table =>
        {
            IEnumerable<IRow> rows = table;
            return Queryable.Count(table, row => rows.Any());
        });
    }

    // The table is a property of an object the lambda captures.
    // Rewriter.VisitMember replaces a table only where it is a field of a
    // closure constant; reached any other way the RewritingTable stays in the
    // tree, and the origin's provider, which evaluates the closed part to a
    // table it does not know, refuses a query it runs over its own table.
    [Fact(Skip = Unreplaced)]
    public void TableOfAPropertyOfACapturedObjectIsTheOrigins()
    {
        AssertSame(table =>
        {
            Holder holder = new(table);
            return Queryable.Count(table, row => holder.Table.Any());
        });
    }

    // The table is a field of an object the lambda captures: a member of a
    // member of the closure.
    // Rewriter.VisitMember replaces a table only where it is a field of a
    // closure constant; reached any other way the RewritingTable stays in the
    // tree, and the origin's provider, which evaluates the closed part to a
    // table it does not know, refuses a query it runs over its own table.
    [Fact(Skip = Unreplaced)]
    public void TableOfAFieldOfACapturedObjectIsTheOrigins()
    {
        AssertSame(table =>
        {
            Holder holder = new(table);
            return Queryable.Count(table, row => holder.Field.Any());
        });
    }

    // Rewriter.VisitMember replaces a table only where it is a field of a
    // closure constant; reached any other way the RewritingTable stays in the
    // tree, and the origin's provider, which evaluates the closed part to a
    // table it does not know, refuses a query it runs over its own table.
    [Fact(Skip = Unreplaced)]
    public void TableReturnedByAMethodOfACapturedObjectIsTheOrigins()
    {
        AssertSame(table =>
        {
            Holder holder = new(table);
            return Queryable.Count(table, row => holder.Found().Any());
        });
    }

    // Rewriter.VisitMember replaces a table only where it is a field of a
    // closure constant; reached any other way the RewritingTable stays in the
    // tree, and the origin's provider, which evaluates the closed part to a
    // table it does not know, refuses a query it runs over its own table.
    [Fact(Skip = Unreplaced)]
    public void TableOfAStaticFieldIsTheOrigins()
    {
        AssertSame(table =>
        {
            _shared = table;
            return Queryable.Count(table, row => _shared.Any());
        });
    }

    // Rewriter.VisitMember replaces a table only where it is a field of a
    // closure constant; reached any other way the RewritingTable stays in the
    // tree, and the origin's provider, which evaluates the closed part to a
    // table it does not know, refuses a query it runs over its own table.
    [Fact(Skip = Unreplaced)]
    public void TableOfAStaticPropertyIsTheOrigins()
    {
        AssertSame(table =>
        {
            _shared = table;
            return Queryable.Count(table, row => Shared.Any());
        });
    }

    // The origin's provider refuses an element of a captured array, also of
    // its own tables; so does the dataset's.
    [Fact]
    public void TableOfAnElementOfACapturedArrayIsRefusedAsTheOrigins()
    {
        AssertSame(table =>
        {
            IStoredTableDataSet[] tables = [table];
            return Queryable.Count(table, row => tables[0].Any());
        });
    }

    [Fact]
    public void TableConvertedInTheLambdaIsTheOrigins()
    {
        AssertSame(table =>
            Queryable.Count(table, row => ((IEnumerable<IRow>)table).Any())
        );
    }

    // The table is read from the dataset inside the lambda, as a query over
    // one table of a schema reads another.
    // Rewriter.VisitMember replaces a table only where it is a field of a
    // closure constant; reached any other way the RewritingTable stays in the
    // tree, and the origin's provider, which evaluates the closed part to a
    // table it does not know, refuses a query it runs over its own table.
    [Fact(Skip = Unreplaced)]
    public void TableReadFromTheCapturedDatasetIsTheOrigins()
    {
        IStoredSchemaDataSet dataset = new PureQLPostgreSqlSchemaDataSet(Stored);
        IStoredSchemaDataSet stored = Stored;
        ITable key = ReadingsTable;

        AssertSame(
            () => Queryable.Count(stored[key], row => stored[key].Any()),
            () => Queryable.Count(dataset[key], row => dataset[key].Any())
        );
    }

    // The origin's provider refuses a table found by LINQ to Objects inside
    // the lambda, also its own; so does the dataset's.
    [Fact]
    public void TableFoundInTheCapturedDatasetIsRefusedAsTheOrigins()
    {
        IStoredSchemaDataSet dataset = new PureQLPostgreSqlSchemaDataSet(Stored);
        IStoredSchemaDataSet stored = Stored;

        AssertSame(
            () => Queryable.Count(Origin, row => stored.Values.First().Any()),
            () => Queryable.Count(Table, row => dataset.Values.First().Any())
        );
    }

    // A subquery over the captured table that reads the outer row, as a
    // correlated subquery does.
    [Fact]
    public void CapturedTableReadWithTheOuterRowIsTheOrigins()
    {
        AssertSame(table =>
            Queryable.Count(
                table,
                row => table.Count(other => other.Cells.Count == row.Cells.Count) > 5
            )
        );
    }

    // The table captured in the lambda of a query over the table captured in
    // another.
    [Fact]
    public void TableCapturedInALambdaOfALambdaIsTheOrigins()
    {
        AssertSame(table =>
            Queryable.Count(
                table,
                row => table.Any(other => Queryable.Any(table, third => table.Any()))
            )
        );
    }

    // LINQ over a filtered table of the dataset is the filter in the store,
    // as LINQ over the filtered table itself is.
    [Fact]
    public void LinqOverAFilteredTableOfTheDatasetIsFiltered()
    {
        IStoredTableDataSet filtered = Filtered(Stored, PlumbingEdgeTests.SmallIds())[
            ReadingsTable
        ];
        IStoredTableDataSet table = new PureQLPostgreSqlSchemaDataSet(
            Filtered(Stored, PlumbingEdgeTests.SmallIds())
        )[ReadingsTable];

        Assert.Equal(6, Queryable.Count(filtered));
        Assert.Equal(6, Queryable.Count(table));
        Assert.Equal(6L, Queryable.LongCount(table));
        Assert.True(Queryable.Any(table));
        Assert.Equal(4, Queryable.Skip(table, 2).AsEnumerable().Count());
        Assert.Equal(6, Queryable.Count(table, row => row.Cells.Count > 0));
        Assert.Equal(6, table.AsEnumerable().Count());
    }

    // The filter holds a function only this package rewrites: the table of
    // the dataset is the rows it keeps, in the store.
    [Fact]
    public void LinqOverATableFilteredByARewrittenFunctionIsFiltered()
    {
        IStoredTableDataSet table = new PureQLPostgreSqlSchemaDataSet(
            Filtered(Stored, PlumbingEdgeTests.LongLabels())
        )[ReadingsTable];
        int expected = Readings.Dataset.Values.Single().AsEnumerable().Count() - 2;

        Assert.Equal(expected, Queryable.Count(table));
        Assert.Equal(expected, table.AsEnumerable().Count());
    }

    // Rewriter.Captured hands the provider the stored (here the filtered)
    // table as a constant where the lambda holds the table by its own type,
    // which the origin's expression is not: the filter is then the filtered
    // table's own, not rewritten, and the provider refuses its function.
    [Fact(
        Skip = "Bug: the filter of a filtered table of the dataset captured in a lambda "
            + "is not rewritten: NotSupportedException (PureQLText.Length), expected 8"
    )]
    public void CapturedTableFilteredByARewrittenFunctionIsFiltered()
    {
        IStoredTableDataSet table = new PureQLPostgreSqlSchemaDataSet(
            Filtered(Stored, PlumbingEdgeTests.LongLabels())
        )[ReadingsTable];

        Assert.Equal(8, Queryable.Count(table, row => table.Any()));
    }

    [Fact]
    public async Task FilteredTableOfTheDatasetIsReadAsynchronously()
    {
        IStoredTableDataSet table = new PureQLPostgreSqlSchemaDataSet(
            Filtered(Stored, PlumbingEdgeTests.LongLabels())
        )[ReadingsTable];
        int rows = 0;

        await foreach (IRow _ in table)
        {
            rows++;
        }

        Assert.Equal(8, rows);
    }

    // The filtered table of the dataset captured in a lambda: the origin of
    // the dataset's table is the filtered table, a query.
    [Fact]
    public void CapturedFilteredTableOfTheDatasetIsFiltered()
    {
        IStoredTableDataSet filtered = Filtered(Stored, PlumbingEdgeTests.SmallIds())[
            ReadingsTable
        ];
        IStoredTableDataSet table = new PureQLPostgreSqlSchemaDataSet(
            Filtered(Stored, PlumbingEdgeTests.SmallIds())
        )[ReadingsTable];

        Assert.Equal(
            Queryable.Count(filtered, row => filtered.Count() == 6),
            Queryable.Count(table, row => table.Count() == 6)
        );
    }

    // Two filters, one outside and one inside the dataset, and a dataset
    // outside both: a row is one both conditions keep.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void FiltersAroundAndInsideTheDatasetBothApply(int order)
    {
        BooleanRow small = PlumbingEdgeTests.SmallIds();
        BooleanRow longer = PlumbingEdgeTests.LongLabels();
        IStoredSchemaDataSet dataset = order switch
        {
            0 => Filtered(
                new PureQLPostgreSqlSchemaDataSet(Filtered(Stored, small)),
                longer
            ),
            1 => new PureQLPostgreSqlSchemaDataSet(
                Filtered(
                    new PureQLPostgreSqlSchemaDataSet(Filtered(Stored, small)),
                    longer
                )
            ),
            2 => new PureQLPostgreSqlSchemaDataSet(
                Filtered(Filtered(Stored, longer), small)
            ),
            _ => Filtered(
                Filtered(new PureQLPostgreSqlSchemaDataSet(Stored), small),
                longer
            ),
        };
        PureQLQuery query = PlumbingEdgeTests.WindowedQuery();
        PureQLProjection actual = new([dataset], query);

        Assert.Equal(
            ResultText.Of(
                new PureQLProjection(
                    [
                        new PureQLFilteredSchemaDataSet(
                            new PureQLFilteredSchemaDataSet(
                                Readings.Dataset,
                                [
                                    KeyValuePair.Create(
                                        Readings.Dataset.Keys.Single(),
                                        small
                                    ),
                                ]
                            ),
                            [KeyValuePair.Create(Readings.Dataset.Keys.Single(), longer)]
                        ),
                    ],
                    query
                ),
                true
            ),
            ResultText.Of(actual, true)
        );
        Assert.Equal(QueryExecution.Translated, actual.Execution);
    }

    // A query over two schemas of one database, each read through the
    // dataset or not: whichever table the projection takes the provider of,
    // the result is the interpreter's.
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, false, false)]
    public void QueryOverTwoSchemasGivesTheInterpretersResult(
        bool users,
        bool readings,
        bool function
    )
    {
        IStoredSchemaDataSet[] datasets =
        [
            users
                ? new PureQLPostgreSqlSchemaDataSet(_database.Datasets[0])
                : _database.Datasets[0],
            _database.Datasets[1],
            readings ? new PureQLPostgreSqlSchemaDataSet(Stored) : Stored,
        ];

        foreach (bool first in new[] { true, false })
        {
            PureQLQuery query = TwoSchemas(first, function);
            PureQLProjection actual = new(datasets, query);

            Assert.Equal(
                ResultText.Of(
                    new PureQLProjection(PostgreSqlDatabase.InMemory, query),
                    true
                ),
                ResultText.Of(actual, true)
            );

            if (actual.Execution == QueryExecution.InMemory)
            {
                _ = Assert.IsType<NotSupportedException>(actual.FallbackReason);
            }
        }
    }

    // Both schemas through the dataset: the function this package rewrites
    // runs in PostgreSQL, whichever table comes first.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void QueryOverTwoSchemasOfTheDatasetIsTranslated(bool first)
    {
        PureQLProjection actual = new(_database.Rewriting, TwoSchemas(first, true));

        _ = actual.ToList();

        Assert.Equal(QueryExecution.Translated, actual.Execution);
    }

    // LINQ composed over a projection runs in memory over its rows, which
    // the store computed.
    [Fact]
    public void LinqOverAProjectionReadsTheTranslatedRows()
    {
        PureQLQuery query = PlumbingEdgeTests.WindowedQuery();
        PureQLProjection actual = new(_database.Rewriting, query);
        PureQLProjection expected = new(PostgreSqlDatabase.InMemory, query);

        Assert.Equal(Queryable.Count(expected), Queryable.Count(actual));
        Assert.Equal(
            Queryable.Take(expected, 3).AsEnumerable().Select(Text),
            Queryable.Take(actual, 3).AsEnumerable().Select(Text)
        );
        Assert.Equal(QueryExecution.Translated, actual.Execution);
    }

    // The projection enumerated twice, and by two readers at once, runs the
    // query each time with the same rows.
    [Fact]
    public void ProjectionEnumeratedAgainGivesTheSameRows()
    {
        PureQLQuery query = PlumbingEdgeTests.WindowedQuery();
        PureQLProjection actual = new(_database.Rewriting, query);
        IReadOnlyList<string> first = ResultText.Of(actual, true);

        Assert.Equal(first, ResultText.Of(actual, true));
        Assert.Equal(
            first,
            ResultText.Of(new PureQLProjection(PostgreSqlDatabase.InMemory, query), true)
        );
        Assert.Equal(QueryExecution.Translated, actual.Execution);
    }

    private static string Text(IRow row)
    {
        return string.Join(
            "|",
            row.Cells.OrderBy(cell => cell.Key.Name.TextValue, StringComparer.Ordinal)
                .Select(cell => cell.Value.Value.TextValue)
        );
    }

    // The readings left joined to the users whose name is a reading's label
    // (none is), or the users left joined to the readings; with the length
    // of the label, which only this package makes PostgreSQL compute.
    private static PureQLQuery TwoSchemas(bool readingsFirst, bool function)
    {
        string name = /*lang=json,strict*/
            """{"source": "schema_with_foreign_keys.users", "field": "user_name", "type": {"name": "string"}}""";
        string label = Field("label");
        string on =
            $$"""{"operator": "equal", "type": {"name": "boolean"}, "left": {{name}}, "right": {{label}}}""";
        string first = readingsFirst ? "t.readings" : "schema_with_foreign_keys.users";
        string second = readingsFirst ? "schema_with_foreign_keys.users" : "t.readings";
        string value = function
            ? $$"""{"operator": "length", "type": {"name": "integer", "nullable": true}, "operand": {{Nullable(
                readingsFirst ? name : label
            )}}}"""
            : Nullable(readingsFirst ? name : label);
        string key = readingsFirst ? label : name;

        return Query(
            $$"""
            {
              "from": {"entity": "{{first}}"},
              "joins": [{"kind": "left", "entity": "{{second}}", "on": {{on}}}],
              "select": [
                {"alias": "key", "expression": {{key}}},
                {"alias": "value", "expression": {{value}}}
              ],
              "orderBy": [{"expression": {{key}}}]
            }
            """
        );
    }

    // A field of the optional side of a left join, which may be null.
    private static string Nullable(string field)
    {
        return field.Replace(
            /*lang=json,strict*/"{\"name\": \"string\"}",
            /*lang=json,strict*/"{\"name\": \"string\", \"nullable\": true}",
            StringComparison.Ordinal
        );
    }

    // What the origin gives for LINQ over its own table: the same rows over
    // the dataset's table, or the same refusal.
    private void AssertSame(Func<IStoredTableDataSet, int> rows)
    {
        AssertSame(() => rows(Origin), () => rows(Table));
    }

    private static void AssertSame(Func<int> origin, Func<int> dataset)
    {
        Exception? refused = Record.Exception(() => _ = origin());

        if (refused is null)
        {
            Assert.Equal(origin(), dataset());
        }
        else
        {
            _ = Assert.IsType<NotSupportedException>(refused);
            _ = Assert.Throws<NotSupportedException>(() => _ = dataset());
        }
    }

    private PureQLFilteredSchemaDataSet Filtered(
        IStoredSchemaDataSet origin,
        BooleanRow condition
    )
    {
        return new PureQLFilteredSchemaDataSet(
            origin,
            [KeyValuePair.Create(ReadingsTable, condition)]
        );
    }

    private sealed class Holder(IStoredTableDataSet table)
    {
#pragma warning disable CA1051, IDE1006, S1104
        public readonly IStoredTableDataSet Field = table;
#pragma warning restore CA1051, IDE1006, S1104

        public IStoredTableDataSet Table { get; } = table;

        public IStoredTableDataSet Found()
        {
            return Table;
        }
    }
}
