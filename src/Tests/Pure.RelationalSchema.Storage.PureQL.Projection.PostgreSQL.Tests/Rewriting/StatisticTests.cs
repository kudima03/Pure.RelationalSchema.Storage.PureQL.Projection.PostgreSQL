using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Rewriting;

// The statistics of a tree as quotients of exact sums (Statistics): where the
// sums are computed, once, for a group, a window and all rows, and what is
// left as it is.
public sealed class StatisticTests
{
    private const string X =
        "Math.Round(value.Value, (int)28, MidpointRounding.AwayFromZero)";

    private static readonly IQueryable<decimal?> Rows = Array
        .Empty<decimal?>()
        .AsQueryable();

    private static readonly IQueryable<IGrouping<int, decimal?>> Groups = Rows.GroupBy(
        row => 1
    );

    // n, the sum and the sum of the squares of the values that are not null.
    private static string Sums(string rows)
    {
        return $"{rows}.Sum(value => ((value != null) ? 1m : 0m)), "
            + $"{rows}.Sum(value => ((value != null) ? {X} : 0m)), "
            + $"{rows}.Sum(value => ((value != null) ? ({X} * {X}) : 0m))";
    }

    [Fact]
    public void StatisticOfAGroupReadsItsSumsFromATupleOfThem()
    {
        IQueryable<(int, decimal?)> tree = Groups.Select(group => new ValueTuple<
            int,
            decimal?
        >(group.Key, PureQLAggregates.VariancePopulation(group)));
        string rewritten = Rewritten(tree.Expression);

        Assert.Contains($".Select(group => ({Sums("group")}, group.Key))", rewritten);
        Assert.Contains(
            ".Select(values => (values.Item4, ((values.Item1 <= 0m) ? null : ",
            rewritten
        );
        Assert.Equal(3, Count(rewritten, ".Sum("));
    }

    // having and the order are of the values, after them.
    [Fact]
    public void GroupsAreFilteredAndSortedByTheValues()
    {
        IQueryable<int> tree = Groups
            .Where(filtered => PureQLAggregates.VarianceSample(filtered) > 1)
            .OrderBy(sorted => PureQLAggregates.VarianceSample(sorted))
            .ThenByDescending(sorted => sorted.Max())
            .Select(group => group.Key);
        string rewritten = Rewritten(tree.Expression);

        Assert.Contains(
            $".Select(filtered => ({Sums("filtered")}, filtered.Max(), filtered.Key))"
                + ".Where(values => ",
            rewritten
        );
        Assert.EndsWith(
            ".ThenByDescending(values => values.Item4).Select(values => values.Item5)",
            rewritten
        );
        Assert.Equal(3, Count(rewritten, ".Sum("));
    }

    // Eight values are two tuples of a tuple.
    [Fact]
    public void ValuesBeyondATupleAreInTuplesOfThem()
    {
        IQueryable<long> tree = Groups.Select(group =>
            PureQLAggregates.VarianceSample(group) > 0
            && group.Any()
            && group.Max() > group.Min()
            && group.Count() > 1
            && string.Join(",", group.Select(row => "a")) != ""
                ? group.LongCount()
                : group.Key
        );

        Assert.Contains(
            "? values.Item2.Item2 : (long)values.Item2.Item3)",
            Rewritten(tree.Expression)
        );
    }

    // The group is read otherwise than by its key and its aggregates: the
    // sums are where the quotient reads them.
    [Fact]
    public void StatisticOfAGroupReadOtherwiseIsWrittenInPlace()
    {
        IQueryable<bool> tree = Groups.Select(group =>
            PureQLAggregates.VarianceSample(group) == null && group.Equals(null)
        );
        string rewritten = Rewritten(tree.Expression);

        Assert.DoesNotContain("values", rewritten);
        Assert.DoesNotContain(nameof(PureQLAggregates), rewritten);
        Assert.Contains("group.Equals(null)", rewritten);
        Assert.True(Count(rewritten, ".Sum(") > 3);
    }

    // Every sum of a window is computed in it, and the quotient in a query of
    // the window's rows, kept apart by a condition.
    [Fact]
    public void StatisticOfAWindowReadsItsSumsFromItsRows()
    {
        Expression<Func<IQueryable<(decimal?, decimal?)>>> tree = () =>
            PostgreSqlWindows.Over(
                Rows,
                null,
                rows => rows.OrderBy(row => row),
                PostgreSqlFrame.Rows(null, 0),
                (row, window) =>
                    new ValueTuple<decimal?, decimal?>(
                        row,
                        PureQLAggregates.VariancePopulation(window.Rows)
                    )
            );
        string rewritten = Rewritten(tree);

        Assert.Contains(
            $"(row, window) => ({Sums("window.Rows")}, row)).Where(values => true)"
                + ".Select(values => (values.Item4, ",
            rewritten
        );
        Assert.Equal(3, Count(rewritten, ".Sum("));
    }

    // Over all rows the sums are those of one group of every row.
    [Fact]
    public void StatisticOfAllRowsIsOneQueryOfTheSums()
    {
        Expression<Func<decimal?>> tree = () =>
            PureQLAggregates.VariancePopulation(Rows.Where(row => row > 0));
        string rewritten = Rewritten(tree);

        Assert.Contains(
            $".Where(row => (row > (decimal?)(decimal)0)).GroupBy(value => 1).Select(all => ({Sums(
                "all"
            )})).Select(values => ",
            rewritten
        );
        Assert.EndsWith(".FirstOrDefault()", rewritten);
    }

    [Fact]
    public void TreeWithoutAStatisticIsLeftAsItIs()
    {
        Expression tree = Groups.Select(group => group.Sum()).Expression;

        Assert.Same(tree, Statistics.Rewritten(tree));
    }

    [Fact]
    public void StatisticThatNeedsARootOrAnOrderIsLeftAsItIs()
    {
        AssertKept(Groups.Select(group => PureQLAggregates.Median(group)));
        AssertKept(
            Groups.Select(group => PureQLAggregates.StandardDeviationSample(group))
        );
    }

    // A quotient, or a mean, in the selector, in the rows, in the rows of a
    // window, and in the rows a recursion computes from its own.
    [Fact]
    public void StatisticOfAQuotientIsLeftAsItIs()
    {
        AssertKept(
            Groups.Select(group =>
                PureQLAggregates.VarianceSample(group.Select(row => row / 3))
            )
        );
        AssertKept(
            Rows.Select(row => row / 3)
                .GroupBy(row => 1)
                .Where(filtered => filtered.Any())
                .Select(group => PureQLAggregates.VarianceSample(group))
        );
        AssertKept(
            Groups
                .Select(group => group.Average())
                .GroupBy(row => 1)
                .Select(group => PureQLAggregates.VarianceSample(group))
        );
        AssertKept(() =>
            PostgreSqlWindows.Over(
                Rows.Select(row => row / 3),
                null,
                null,
                null,
                (row, window) => PureQLAggregates.VarianceSample(window.Rows)
            )
        );
        AssertKept(() =>
            PostgreSqlRecursion.WithRecursive(
                Rows,
                level => level.Select(row => PureQLAggregates.VarianceSample(level) / 3),
                2
            )
        );
    }

    // A condition only compares the quotient, an integer one is an integer,
    // and a multiple of a divisor divides exactly.
    [Fact]
    public void StatisticOfAnExactValueIsAQuotientOfSums()
    {
        AssertRewritten(
            Rows.Where(row => row / 3 > 1)
                .GroupBy(row => 1)
                .Select(group => PureQLAggregates.VarianceSample(group))
        );
        AssertRewritten(
            Groups.Select(group =>
                PureQLAggregates.VarianceSample(group.Select(row => (decimal?)(7 / 2)))
            )
        );
        AssertRewritten(
            Groups.Select(group =>
                PureQLAggregates.VarianceSample(
                    group.Select(row => (row - (row % 3)) / 3)
                )
            )
        );
        // The multiple of another divisor does not.
        AssertKept(
            Groups.Select(group =>
                PureQLAggregates.VarianceSample(
                    group.Select(row => (row - (row % 3)) / 7)
                )
            )
        );
    }

    private static void AssertKept(IQueryable tree)
    {
        Assert.Equal(TreeText.Of(tree.Expression), Rewritten(tree.Expression));
    }

    private static void AssertKept(Expression<Func<IQueryable<decimal?>>> tree)
    {
        Assert.Equal(TreeText.Of(tree), Rewritten(tree));
    }

    private static void AssertRewritten(IQueryable tree)
    {
        Assert.DoesNotContain(nameof(PureQLAggregates), Rewritten(tree.Expression));
    }

    private static string Rewritten(Expression tree)
    {
        return TreeText.Of(Statistics.Rewritten(tree));
    }

    private static int Count(string text, string part)
    {
        return text.Split(part, StringSplitOptions.None).Length - 1;
    }
}
