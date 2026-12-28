using Pure.RelationalSchema.Storage.Abstractions;
using Pure.RelationalSchema.Storage.PureQL.Projection.Parameters.Abstractions.Parameter;
using PureQL.CSharp.Model;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

// The words, in PostgreSQL through the rewriting dataset and in memory.
public sealed class WordDatabase : IDisposable
{
    private readonly PostgreSqlDatabase _database = new();

    private readonly Lazy<IStoredSchemaDataSet> _words;

    public WordDatabase()
    {
        _words = new Lazy<IStoredSchemaDataSet>(() => _database.Rewritten(Words.Dataset));
    }

    // The query gives in PostgreSQL exactly the cells it gives in memory, and
    // ran there or, refused, in memory.
    public IReadOnlyList<string> AssertSame(
        PureQLQuery query,
        QueryExecution execution,
        IReadOnlyDictionary<string, IParameter>? parameters = null
    )
    {
        parameters ??= new Dictionary<string, IParameter>();
        PureQLProjection actual = new([_words.Value], query, parameters);
        IReadOnlyList<string> result = ResultText.Of(actual, true);

        Assert.Equal(
            ResultText.Of(new PureQLProjection([Words.Dataset], query, parameters), true),
            result
        );
        Assert.Equal(execution, actual.Execution);

        return result;
    }

    public void Dispose()
    {
        _database.Dispose();
    }
}
