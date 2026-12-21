using Pure.RelationalSchema.Storage.Abstractions;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.DataSet;

// The dataset has no equality, as its origin has none: Equals and GetHashCode
// throw NotSupportedException, for the same dataset too, and so does ToString.
public sealed class DatasetEqualityEdgeTests
{
    private static PureQLPostgreSqlSchemaDataSet Dataset(IStoredSchemaDataSet origin)
    {
        return new PureQLPostgreSqlSchemaDataSet(origin);
    }

    private static IStoredSchemaDataSet Origin()
    {
        return RefusingTable.Schema(Readings.Dataset, new RefusingProvider());
    }

    [Fact]
    public void EqualsThrowsForTheSameDataset()
    {
        PureQLPostgreSqlSchemaDataSet dataset = Dataset(Origin());

        _ = Assert.Throws<NotSupportedException>(() => dataset.Equals(dataset));
        _ = Assert.Throws<NotSupportedException>(() => dataset.Equals((object)dataset));
    }

    [Fact]
    public void EqualsThrowsForAnotherDatasetOfTheSameOrigin()
    {
        IStoredSchemaDataSet origin = Origin();

        _ = Assert.Throws<NotSupportedException>(() =>
            Dataset(origin).Equals(Dataset(origin))
        );
    }

    [Fact]
    public void EqualsThrowsForADatasetOfAnotherOrigin()
    {
        PureQLPostgreSqlSchemaDataSet first = Dataset(Origin());
        PureQLPostgreSqlSchemaDataSet second = Dataset(Origin());

        _ = Assert.Throws<NotSupportedException>(() => first.Equals(second));
        _ = Assert.Throws<NotSupportedException>(() => first != second);
    }

    [Fact]
    public void EqualsThrowsForNullAndForAnotherType()
    {
        PureQLPostgreSqlSchemaDataSet dataset = Dataset(Origin());

        _ = Assert.Throws<NotSupportedException>(() => dataset.Equals(null));
        _ = Assert.Throws<NotSupportedException>(() => dataset.Equals((object?)null));
        _ = Assert.Throws<NotSupportedException>(() => dataset.Equals("dataset"));
    }

    [Fact]
    public void GetHashCodeThrows()
    {
        PureQLPostgreSqlSchemaDataSet dataset = Dataset(Origin());

        _ = Assert.Throws<NotSupportedException>(() => dataset.GetHashCode());
    }

    [Fact]
    public void ToStringThrows()
    {
        PureQLPostgreSqlSchemaDataSet dataset = Dataset(Origin());

        _ = Assert.Throws<NotSupportedException>(dataset.ToString);
    }

    [Fact]
    public void CopyOfADatasetHoldsTheSameTables()
    {
        PureQLPostgreSqlSchemaDataSet dataset = Dataset(Origin());
        PureQLPostgreSqlSchemaDataSet copy = dataset with { };

        Assert.Same(dataset.Values.Single(), copy.Values.Single());
        Assert.Same(dataset.Schema, copy.Schema);
    }
}
