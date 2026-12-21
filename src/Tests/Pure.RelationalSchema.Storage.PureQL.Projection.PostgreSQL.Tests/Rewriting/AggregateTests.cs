using System.Linq.Expressions;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Rewriting;

// The aggregates of a tree as PostgreSQL is to compute them (Aggregates): over
// the rows of the groups that read them where they are read under a condition
// and may fail, first and last of what may fail from the values of the row
// they take, and kept otherwise; and what is the same aggregate (Same).
public sealed class AggregateTests
{
    private static readonly IQueryable<long> Rows = Array.Empty<long>().AsQueryable();

    [Fact]
    public void AggregateInABranchIsOverTheRowsOfTheGroupsThatTakeIt()
    {
        Expression<Func<IGrouping<long, long>, long>> tree = group =>
            group.Key == 0 ? 0 : group.Sum(row => 10 / row);

        Assert.Equal(
            "group => ((group.Key == 0L) ? 0L : group.Where(row => !(group.Key == 0L))"
                + ".Sum(row => (10L / row)))",
            Rewritten(tree)
        );
    }

    [Fact]
    public void AggregateAfterCoalesceIsOverTheRowsOfTheGroupsThatReadIt()
    {
        Expression<Func<IGrouping<long?, long>, long?>> tree = group =>
            group.Key ?? group.Sum(row => 10 / row);

        Assert.Equal(
            "group => (long?)(group.Key ?? group.Where(row => (group.Key == null))"
                + ".Sum(row => (10L / row)))",
            Rewritten(tree)
        );
    }

    [Fact]
    public void AggregateThatCannotFailIsLeftAsItIs()
    {
        Expression<Func<IGrouping<long, long>, long>> tree = group =>
            group.Key == 0 ? 0 : group.Sum(row => row);

        Assert.Equal(TreeText.Of(tree), Rewritten(tree));
    }

    // The same sum is computed for every group by the check of a lifted
    // operation, which reads every operand.
    [Fact]
    public void AggregateTheLambdaComputesAnywayIsLeftAsItIs()
    {
        Expression<Func<IGrouping<long, long>, long?>> tree = group =>
            group.Sum(row => (long?)(10 / row)) == null
                ? null
                : group.Sum(row => (long?)(10 / row))!.Value * 2;

        Assert.Equal(TreeText.Of(tree), Rewritten(tree));
    }

    [Fact]
    public void AggregateUnderAConditionOnAnAggregateIsKept()
    {
        Expression<Func<IGrouping<long, long>, long>> tree = group =>
            group.LongCount() > 1 ? group.Sum(row => 10 / row) : 0;

        Assert.Contains("Aggregates.Kept(group.Sum(", Rewritten(tree));
    }

    [Fact]
    public void AggregateOverAllRowsInABranchIsKept()
    {
        Expression<Func<long, long>> tree = id => id < 0 ? Rows.Sum(row => 10 / row) : 0;

        Assert.Contains("Aggregates.Kept(", Rewritten(tree));
    }

    // A subquery an operand is in runs once, before the query.
    [Fact]
    public void SubqueryAnOperandIsInIsLeftAsItIs()
    {
        Expression<Func<long, bool>> tree = id =>
            id > 0 && Rows.Select(row => 10 / row).Contains(id);

        Assert.Equal(TreeText.Of(tree), Rewritten(tree));
    }

    [Fact]
    public void FirstOfWhatMayFailIsComputedFromTheValuesOfTheRowItTakes()
    {
        Expression<Func<IGrouping<long, long>, long>> tree = group =>
            group.OrderBy(row => row).Select(row => row * 3).FirstOrDefault();

        Assert.Equal(
            "group => (group.OrderBy(row => row).Select(row => row).FirstOrDefault()"
                + " * 3L)",
            Rewritten(tree)
        );
    }

    [Fact]
    public void FirstOfRowsThatMayBeNoneIsTheDefaultThen()
    {
        Expression<Func<long, long>> tree = id =>
            Rows.OrderBy(row => row).Select(row => row * 3).FirstOrDefault();

        Assert.Equal(
            "id => (AggregateTests.Rows.Any() ? (AggregateTests.Rows.OrderBy(row => row)"
                + ".Select(row => row).FirstOrDefault() * 3L) : default(long))",
            Rewritten(tree)
        );
    }

    [Fact]
    public void FirstWithoutAnOrderIsLeftAsItIs()
    {
        Expression<Func<IGrouping<long, long>, long>> tree = group =>
            group.Select(row => row * 3).FirstOrDefault();

        Assert.Equal(TreeText.Of(tree), Rewritten(tree));
    }

    [Fact]
    public void FirstOfASelectorReadingAQueryIsKept()
    {
        Expression<Func<IGrouping<long, long>, long>> tree = group =>
            group
                .OrderBy(row => row)
                .Select(row => row * group.LongCount())
                .FirstOrDefault();

        Assert.Contains("Aggregates.Kept(group.OrderBy(", Rewritten(tree));
    }

    [Fact]
    public void KeptAggregateIsLeftAsItIsWhenRewrittenAgain()
    {
        Expression<Func<IGrouping<long, long>, long>> tree = group =>
            group.LongCount() > 1 ? group.Sum(row => 10 / row) : 0;
        Expression once = Aggregates.Evaluated(tree);

        Assert.Equal(TreeText.Of(once), TreeText.Of(Aggregates.Evaluated(once)));
    }

    [Fact]
    public void KeptIsNotComputed()
    {
        _ = Assert.Throws<NotSupportedException>(() => Aggregates.Kept(1L));
    }

    [Fact]
    public void TreesBuiltTwiceAreTheSame()
    {
        Assert.True(Same.Is(Built(), Built()));
    }

    [Fact]
    public void DefaultsOfOneTypeAreTheSame()
    {
        Assert.True(
            Same.Is(Expression.Default(typeof(long)), Expression.Default(typeof(long)))
        );
    }

    [Fact]
    public void TreesOfAnotherConstantAreNotTheSame()
    {
        Expression<Func<long[], long>> left = values => values.Sum(value => value + 1);
        Expression<Func<long[], long>> right = values => values.Sum(value => value + 2);

        Assert.False(Same.Is(left, right));
    }

    [Fact]
    public void ParametersOfTwoLambdasAreNotTheSame()
    {
        Assert.False(
            Same.Is(
                Expression.Parameter(typeof(long), "a"),
                Expression.Parameter(typeof(long), "a")
            )
        );
    }

    [Fact]
    public void NodesOfAnotherKindAreNotTheSame()
    {
        Expression<Func<long, long>> left = value => value;
        Expression<Func<long, long>> right = value => value;
        Expression invoked = Expression.Invoke(left, Expression.Constant(1L));

        Assert.False(Same.Is(invoked, Expression.Invoke(right, Expression.Constant(1L))));
        Assert.False(Same.Is(Expression.Constant(1L), Expression.Constant(1)));
    }

    [Fact]
    public void EqualValuesAreTheSame()
    {
        Assert.True(Same.Is(Expression.Constant(2.5m), Expression.Constant(2.5m)));
        Assert.True(
            Same.Is(
                Expression.Constant(new string('a', 2)),
                Expression.Constant(new string('a', 2))
            )
        );
        Assert.True(
            Same.Is(
                Expression.Constant(DayOfWeek.Monday),
                Expression.Constant(DayOfWeek.Monday)
            )
        );
        Assert.True(
            Same.Is(
                Expression.Constant(null, typeof(string)),
                Expression.Constant(null, typeof(string))
            )
        );
    }

    [Fact]
    public void NullIsNotTheSameAsAValue()
    {
        Assert.False(
            Same.Is(Expression.Constant(null, typeof(string)), Expression.Constant("a"))
        );
    }

    // A dataset has no equality: two are not the same, and never asked.
    [Fact]
    public void ConstantsWithNoEqualityAreNotTheSame()
    {
        Assert.False(
            Same.Is(Expression.Constant(Dataset()), Expression.Constant(Dataset()))
        );
    }

    [Fact]
    public void ConstantIsTheSameAsItself()
    {
        PureQLPostgreSqlSchemaDataSet dataset = Dataset();

        Assert.True(Same.Is(Expression.Constant(dataset), Expression.Constant(dataset)));
    }

    // A tuple and a value of another assembly compare what they hold, which
    // may have no equality: each is the same as itself only.
    [Fact]
    public void ValuesThatHoldOthersAreNotTheSame()
    {
        Assert.False(
            Same.Is(Expression.Constant((1L, 2L)), Expression.Constant((1L, 2L)))
        );
        Assert.False(
            Same.Is(Expression.Constant(new Held(1)), Expression.Constant(new Held(1)))
        );
    }

    private static PureQLPostgreSqlSchemaDataSet Dataset()
    {
        return new PureQLPostgreSqlSchemaDataSet(
            RefusingTable.Schema(Readings.Dataset, new RefusingProvider())
        );
    }

    // Every kind of node the interpreter writes: members, conversions, a
    // constructor, an array, a default, a conditional and calls.
    private static Expression Built()
    {
        Expression<Func<long?[], DateOnly?, decimal?>> tree = (values, day) =>
            day == null
                ? null
                : values
                    .Where(value => value != null)
                    .Sum(value => (decimal?)value!.Value)
                    + new[]
                    {
                        day.Value.DayNumber,
                        new DateOnly(2024, 1, 1).DayNumber,
                    }.Max();

        return tree;
    }

    private static string Rewritten(Expression tree)
    {
        return TreeText.Of(Aggregates.Evaluated(tree));
    }

    private readonly record struct Held(long Value);
}
