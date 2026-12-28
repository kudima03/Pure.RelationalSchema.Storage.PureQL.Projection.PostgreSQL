using System.Globalization;
using Pure.Primitives.Number;
using Pure.RelationalSchema.Abstractions.Table;
using Pure.RelationalSchema.Storage.Abstractions;
using Pure.RelationalSchema.Storage.PureQL.Projection.Parameters.Parameter;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.DataSet;
using PureQL.CSharp.Model;
using PureQL.CSharp.Model.RowExpressions;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;
using IParameter = Pure.RelationalSchema.Storage.PureQL.Projection.Parameters.Abstractions.Parameter.IParameter;
using String = Pure.Primitives.String.String;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// The dataset's plumbing over the readings stored in PostgreSQL: the
// interpreter's filtered dataset outside and inside it, a dataset of a
// dataset, LINQ composed over its tables, and functions of closed operands
// (parameters), which the translator computes in .NET before it writes the
// statement. Needs Docker.
public sealed class PlumbingEdgeTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private readonly PostgreSqlDatabase _database = database;

    private IStoredSchemaDataSet Stored => _database.Datasets[2];

    private ITable ReadingsTable => Stored.Keys.Single();

    [Fact]
    public void FilteredDatasetOverTheDatasetIsTranslated()
    {
        PureQLProjection actual = new(
            [
                Filtered(
                    new PureQLPostgreSqlSchemaDataSet(Stored),
                    PlumbingEdgeTests.LongLabels()
                ),
            ],
            PlumbingEdgeTests.WindowedQuery()
        );

        AssertFilteredResult(actual, PlumbingEdgeTests.LongLabels());
        Assert.Equal(QueryExecution.Translated, actual.Execution);
    }

    [Fact]
    public void DatasetOverAFilteredDatasetIsTranslated()
    {
        PureQLProjection actual = new(
            [
                new PureQLPostgreSqlSchemaDataSet(
                    Filtered(Stored, PlumbingEdgeTests.SmallIds())
                ),
            ],
            PlumbingEdgeTests.WindowedQuery()
        );

        AssertFilteredResult(actual, PlumbingEdgeTests.SmallIds());
        Assert.Equal(QueryExecution.Translated, actual.Execution);
    }

    [Fact]
    public void FilteredDatasetOverTheDatasetWithAFilterKeptInMemoryRunsInMemory()
    {
        PureQLProjection actual = new(
            [Filtered(new PureQLPostgreSqlSchemaDataSet(Stored), TrimmedApple())],
            PlumbingEdgeTests.WindowedQuery()
        );

        AssertFilteredResult(actual, TrimmedApple());
        Assert.Equal(QueryExecution.InMemory, actual.Execution);
    }

    // The filter's length is rewritten with the rest of the tree, so the
    // window query is translated, as in the other order
    // (FilteredDatasetOverTheDatasetIsTranslated).
    [Fact]
    public void DatasetOverAFilteredDatasetWithARewrittenFunctionIsTranslated()
    {
        PureQLProjection actual = new(
            [
                new PureQLPostgreSqlSchemaDataSet(
                    Filtered(Stored, PlumbingEdgeTests.LongLabels())
                ),
            ],
            PlumbingEdgeTests.WindowedQuery()
        );

        AssertFilteredResult(actual, PlumbingEdgeTests.LongLabels());
        Assert.Equal(QueryExecution.Translated, actual.Execution);
    }

    // The query is refused (trim of a computed text), and the fallback reads the
    // filtered table, which is read from PostgreSQL under a filter it cannot
    // translate: the query fails, as a read of the filtered table does. It
    // runs in memory without the rewriting dataset
    // (FilteredDatasetWithAFilterKeptInMemoryRunsInMemoryWithoutTheDataset)
    // and with the filtered dataset outside it
    // (FilteredDatasetOverTheDatasetWithAFilterKeptInMemoryRunsInMemory),
    // where the interpreter filters the stored rows itself, which it does
    // for its own filtered table only (the README's known gap).
    [Fact]
    public void DatasetOverAFilteredDatasetWithAFilterPostgreSqlRefusesFailsAsTheTable()
    {
        IStoredSchemaDataSet filtered = Filtered(Stored, TrimmedApple());

        _ = Assert.Throws<NotSupportedException>(() =>
            filtered[ReadingsTable].AsEnumerable().Count()
        );
        _ = Assert.Throws<NotSupportedException>(() =>
            new PureQLProjection(
                [new PureQLPostgreSqlSchemaDataSet(filtered)],
                PlumbingEdgeTests.WindowedQuery()
            ).ToList()
        );
    }

    // A query PostgreSQL refuses (trim of a computed text) over a filtered table
    // whose filter it computes once rewritten (length): the fallback reads the table from
    // PostgreSQL with the filter rewritten, where the filtered table's own
    // read, which names the interpreter's length, is refused.
    [Fact]
    public void DatasetOverAFilteredDatasetWithARewrittenFilterIsReadInMemory()
    {
        PureQLQuery query = Valued(FirstTrimmed);
        IStoredSchemaDataSet filtered = Filtered(Stored, PlumbingEdgeTests.LongLabels());
        PureQLProjection actual = new(
            [new PureQLPostgreSqlSchemaDataSet(filtered)],
            query
        );

        Assert.Equal(
            ResultText.Of(
                new PureQLProjection(
                    [
                        new PureQLFilteredSchemaDataSet(
                            Readings.Dataset,
                            [
                                KeyValuePair.Create(
                                    Readings.Dataset.Keys.Single(),
                                    PlumbingEdgeTests.LongLabels()
                                ),
                            ]
                        ),
                    ],
                    query
                ),
                true
            ),
            ResultText.Of(actual, true)
        );
        Assert.Equal(QueryExecution.InMemory, actual.Execution);
        _ = Assert.Throws<NotSupportedException>(() =>
            filtered[ReadingsTable].AsEnumerable().Count()
        );
    }

    [Fact]
    public void FilteredDatasetWithAFilterKeptInMemoryRunsInMemoryWithoutTheDataset()
    {
        PureQLProjection actual = new(
            [Filtered(Stored, TrimmedApple())],
            PlumbingEdgeTests.WindowedQuery()
        );

        AssertFilteredResult(actual, TrimmedApple());
        Assert.Equal(QueryExecution.InMemory, actual.Execution);
    }

    [Fact]
    public void DatasetOfADatasetIsTranslated()
    {
        PureQLQuery query = PlumbingEdgeTests.WindowedQuery();
        PureQLProjection actual = new(
            [
                new PureQLPostgreSqlSchemaDataSet(
                    new PureQLPostgreSqlSchemaDataSet(Stored)
                ),
            ],
            query
        );

        Assert.Equal(
            ResultText.Of(new PureQLProjection(PostgreSqlDatabase.InMemory, query), true),
            ResultText.Of(actual, true)
        );
        Assert.Equal(QueryExecution.Translated, actual.Execution);
    }

    [Fact]
    public async Task LinqOverATableHasTheOriginsResult()
    {
        IStoredTableDataSet origin = Stored[ReadingsTable];
        IStoredTableDataSet table = new PureQLPostgreSqlSchemaDataSet(Stored)[
            ReadingsTable
        ];
        int rows = 0;

        await foreach (IRow _ in table)
        {
            rows++;
        }

        Assert.Equal(Queryable.Count(origin), Queryable.Count(table));
        Assert.Equal(Queryable.LongCount(origin), Queryable.LongCount(table));
        Assert.Equal(Queryable.Any(origin), Queryable.Any(table));
        Assert.Equal(
            Queryable.Take(origin, 3).AsEnumerable().Count(),
            Queryable.Take(table, 3).AsEnumerable().Count()
        );
        Assert.Equal(origin.AsEnumerable().Count(), rows);
    }

    // A subquery of LINQ over another table of the dataset, captured in the
    // lambda as LINQ captures it: the translator reads the captured table,
    // which the rewriter has replaced by the origin's, as LINQ composed over
    // a table runs on the origin's provider.
    [Fact]
    public void LinqWithACapturedTableHasTheOriginsResult()
    {
        IStoredTableDataSet origin = Stored[ReadingsTable];
        IStoredTableDataSet table = new PureQLPostgreSqlSchemaDataSet(Stored)[
            ReadingsTable
        ];

        Assert.Equal(
            Queryable.Count(Queryable.Where(origin, row => origin.Any())),
            Queryable.Count(Queryable.Where(table, row => table.Any()))
        );
    }

    [Fact]
    public void LinqWithACapturedTableOfTheOriginRuns()
    {
        IStoredTableDataSet origin = Stored[ReadingsTable];

        Assert.Equal(10, Queryable.Count(Queryable.Where(origin, row => origin.Any())));
    }

    // Functions of closed operands. The translator computes a closed part of
    // a tree in .NET, where the BCL shape of a rewritten function would have
    // .NET's meaning, so a function of parameters alone stays the
    // interpreter's, and the translator computes it with that: the length of
    // "😀x" is 2, as in memory, not 3 (UTF-16 units).
    [Fact]
    public void LengthOfAParameterCountsCodePoints()
    {
        IReadOnlyList<string> result = Same(
            Valued(
                /*lang=json,strict*/"""{"operator": "length", "type": {"name": "integer"}, "operand": {"param": "text", "type": {"name": "string"} } }"""
            ),
            Text("😀x")
        );

        Assert.All(
            result.Skip(1),
            row => Assert.EndsWith(" | 2", row, StringComparison.Ordinal)
        );
    }

    // The position of "x" in "😀x" is 2, not 3.
    [Fact]
    public void PositionInAParameterCountsCodePoints()
    {
        IReadOnlyList<string> result = Same(
            Valued(
                /*lang=json,strict*/"""{"operator": "position", "type": {"name": "integer"}, "operand": {"param": "text", "type": {"name": "string"}}, "pattern": {"type": {"name": "string"}, "value": "x"}}"""
            ),
            Text("😀x")
        );

        Assert.All(
            result.Skip(1),
            row => Assert.EndsWith(" | 2", row, StringComparison.Ordinal)
        );
    }

    // A soft hyphen is not in "abc": position 0. .NET's IndexOf(string)
    // compares by the current culture, which ignores it, and would find it
    // at 1.
    [Fact]
    public void PositionOfAnIgnorableCharacterInAParameterIsByCodePoints()
    {
        IReadOnlyList<string> result = Same(
            Valued(
                /*lang=json,strict*/"""{"operator": "position", "type": {"name": "integer"}, "operand": {"param": "text", "type": {"name": "string"}}, "pattern": {"type": {"name": "string"}, "value": "­"}}"""
            ),
            Text("abc")
        );

        Assert.All(
            result.Skip(1),
            row => Assert.EndsWith(" | 0", row, StringComparison.Ordinal)
        );
    }

    // "-12" under sv-SE too, as in memory, where long.ToString() writes
    // "−12" (U+2212, the culture's minus sign).
    [Fact]
    public void AsStringOfANegativeParameterIsItsLiteralInAnyCulture()
    {
        CultureInfo culture = CultureInfo.CurrentCulture;

        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("sv-SE");

            IReadOnlyList<string> result = Same(
                Valued(
                    /*lang=json,strict*/"""{"operator": "asString", "type": {"name": "string"}, "operand": {"param": "number", "type": {"name": "integer"}}}"""
                ),
                new Dictionary<string, IParameter>
                {
                    ["number"] = new IntegerParameter(new Long(-12)),
                }
            );

            Assert.All(
                result.Skip(1),
                row => Assert.EndsWith(" | -12", row, StringComparison.Ordinal)
            );
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void ReplaceOfAnEmptyPatternInAParameterLeavesIt()
    {
        _ = Same(
            Valued(
                /*lang=json,strict*/"""{"operator": "replace", "type": {"name": "string"}, "operand": {"param": "text", "type": {"name": "string"}}, "pattern": {"type": {"name": "string"}, "value": ""}, "replacement": {"type": {"name": "string"}, "value": "-"}}"""
            ),
            Text("abc")
        );
    }

    // 0, as in memory (and as PostgreSQL's % computes it), where .NET's
    // long % -1 overflows for long.MinValue: the remainder of two parameters
    // is the interpreter's Modulo when the translator computes it.
    [Fact]
    public void ModuloOfTheSmallestIntegerByMinusOneIsZero()
    {
        _ = Same(
            Valued(
                $$$"""{"operator": "modulo", "type": {"name": "integer"}, "left": {"param": "number", "type": {"name": "integer"}}, "right": {{{Literal("integer", "-1")}}}}"""
            ),
            new Dictionary<string, IParameter>
            {
                ["number"] = new IntegerParameter(new Long(long.MinValue)),
            }
        );
    }

    [Fact]
    public void LengthOfAColumnCountsCodePoints()
    {
        IReadOnlyList<string> result = Same(
            Valued(
                $$$"""{"operator": "length", "type": {"name": "integer"}, "operand": {{{Field("label")}}}}"""
            ),
            new Dictionary<string, IParameter>()
        );

        Assert.Contains("5 | 2", result);
    }

    // The label without the text of its own first character around it, which no
    // set of characters given to BTRIM is.
    private static string FirstTrimmed =>
        $$$"""{"operator": "trim", "type": {"name": "string"}, "operand": {{{Field("label")}}}, "removables": [{"operator": "substring", "type": {"name": "string"}, "operand": {{{Field("label")}}}, "start": {"type": {"name": "integer"}, "value": 1}, "length": {"type": {"name": "integer"}, "value": 1}}]}""";

    private static BooleanRow TrimmedApple()
    {
        return PlumbingEdgeTests.Condition(
            $$$"""{"operator": "equal", "type": {"name": "boolean"}, "left": {{{FirstTrimmed}}}, "right": {"type": {"name": "string"}, "value": "pple"}}"""
        );
    }

    private static Dictionary<string, IParameter> Text(string value)
    {
        return new Dictionary<string, IParameter>
        {
            ["text"] = new StringParameter(new String(value)),
        };
    }

    private IReadOnlyList<string> Same(
        PureQLQuery query,
        IReadOnlyDictionary<string, IParameter> parameters
    )
    {
        PureQLProjection actual = new(_database.Rewriting, query, parameters);
        IReadOnlyList<string> result = ResultText.Of(actual, true);

        Assert.Equal(
            ResultText.Of(
                new PureQLProjection(PostgreSqlDatabase.InMemory, query, parameters),
                true
            ),
            result
        );

        return result;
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

    private static void AssertFilteredResult(
        PureQLProjection actual,
        BooleanRow condition
    )
    {
        Assert.Equal(
            ResultText.Of(
                new PureQLProjection(
                    [
                        new PureQLFilteredSchemaDataSet(
                            Readings.Dataset,
                            [
                                KeyValuePair.Create(
                                    Readings.Dataset.Keys.Single(),
                                    condition
                                ),
                            ]
                        ),
                    ],
                    PlumbingEdgeTests.WindowedQuery()
                ),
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
