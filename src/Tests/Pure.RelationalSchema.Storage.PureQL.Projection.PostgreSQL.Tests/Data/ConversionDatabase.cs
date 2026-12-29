using Pure.RelationalSchema.Storage.Abstractions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

// The texts, the pairs of decimals, the small doubles and the large ones beside the
// fixtures, in PostgreSQL through the rewriting dataset and in memory.
public sealed class ConversionDatabase : IDisposable
{
    private readonly PostgreSqlDatabase _database = new();

    private readonly Lazy<IReadOnlyList<IStoredSchemaDataSet>> _datasets;

    public ConversionDatabase()
    {
        _datasets = new Lazy<IReadOnlyList<IStoredSchemaDataSet>>(() =>
            [
                .. _database.Rewriting,
                _database.Rewritten(Texts.Dataset),
                _database.Rewritten(Amounts.Dataset),
                _database.Rewritten(SmallDoubles.Dataset),
                _database.Rewritten(LargeDoubles.Dataset),
                _database.Rewritten(LargeDoubles.BeyondDataset),
            ]
        );
    }

    public IReadOnlyList<IStoredSchemaDataSet> Rewriting => _datasets.Value;

    public static IReadOnlyList<IStoredSchemaDataSet> InMemory =>
        [
            .. PostgreSqlDatabase.InMemory,
            Texts.Dataset,
            Amounts.Dataset,
            SmallDoubles.Dataset,
            LargeDoubles.Dataset,
            LargeDoubles.BeyondDataset,
        ];

    // A statement run in the session the queries run in.
    public void Run(string statement)
    {
        _database.Run(statement);
    }

    // The plan of the last statement the server ran.
    public string LastPlan()
    {
        return _database.LastPlan();
    }

    public void Dispose()
    {
        _database.Dispose();
    }
}
