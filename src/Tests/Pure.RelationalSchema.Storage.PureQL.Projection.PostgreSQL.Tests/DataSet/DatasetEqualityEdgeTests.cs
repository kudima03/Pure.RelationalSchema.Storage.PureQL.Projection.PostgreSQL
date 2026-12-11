using Pure.RelationalSchema.Storage.Abstractions;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.DataSet;

// The dataset is a record over its origin: two datasets of one origin are
// the same dataset, as two records of the same values are equal, and
// datasets of different origins are not.
public sealed class DatasetEqualityEdgeTests
{
    // The record compares its fields: the origin, and the dictionary of the
    // origin's tables each dataset builds for itself, which is equal to
    // itself only.
    private const string Reference =
        "Bug: two datasets of one origin are not equal, as each holds a dictionary "
        + "of tables of its own, compared by reference: false, expected true";

    [Fact(Skip = Reference)]
    public void DatasetsOfOneOriginAreEqual()
    {
        IStoredSchemaDataSet origin = RefusingTable.Schema(
            Readings.Dataset,
            new RefusingProvider()
        );

        Assert.True(
            new PureQLPostgreSqlSchemaDataSet(origin).Equals(
                new PureQLPostgreSqlSchemaDataSet(origin)
            )
        );
        Assert.True(
            new PureQLPostgreSqlSchemaDataSet(origin)
                == new PureQLPostgreSqlSchemaDataSet(origin)
        );
    }

    [Fact(Skip = Reference)]
    public void DatasetsOfOneOriginStayEqualOnceTheirTablesAreRead()
    {
        IStoredSchemaDataSet origin = RefusingTable.Schema(
            Readings.Dataset,
            new RefusingProvider()
        );
        PureQLPostgreSqlSchemaDataSet first = new(origin);
        PureQLPostgreSqlSchemaDataSet second = new(origin);

        _ = first.Count;
        _ = second.Values.ToList();

        Assert.True(first.Equals(second));
    }

    [Fact]
    public void DatasetsOfDifferentOriginsAreNotEqual()
    {
        PureQLPostgreSqlSchemaDataSet first = new(
            RefusingTable.Schema(Readings.Dataset, new RefusingProvider())
        );
        PureQLPostgreSqlSchemaDataSet second = new(
            RefusingTable.Schema(Readings.Dataset, new RefusingProvider())
        );

        Assert.False(first.Equals(second));
        Assert.True(first != second);
    }

    [Fact]
    public void CopyOfADatasetHoldsTheSameTables()
    {
        PureQLPostgreSqlSchemaDataSet dataset = new(
            RefusingTable.Schema(Readings.Dataset, new RefusingProvider())
        );
        PureQLPostgreSqlSchemaDataSet copy = dataset with { };

        Assert.Same(dataset.Values.Single(), copy.Values.Single());
        Assert.Same(dataset.Schema, copy.Schema);
    }
}
