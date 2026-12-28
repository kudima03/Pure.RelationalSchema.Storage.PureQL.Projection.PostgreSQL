using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using Deep = (
    ((((((((((int, int), int), int), int), int), int), int), int), int), int),
    int
);

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Rewriting;

// The statistics of the sorted values of a tree (OrderStatistic) read by position
// from a group, from the one group of all rows, and from the array of a frame
// (FrameValues), and what is left as it is.
public sealed class OrderStatisticTests
{
    private const string Kept = "PureQLAggregates.";

    private static IQueryable<T> Rows<T>()
    {
        return Array.Empty<T>().AsQueryable();
    }

    private static IQueryable<IGrouping<int, T>> Groups<T>()
    {
        return Rows<T>().GroupBy(row => 1);
    }

    // The two values next to the position, each once, in a tuple of what is read.
    [Fact]
    public void MedianOfAGroupReadsItsValuesByPosition()
    {
        string rewritten = Rewritten(
            Groups<decimal?>().Select(group => PureQLAggregates.Median(group)).Expression
        );

        Assert.DoesNotContain(Kept, rewritten);
        Assert.Equal(2, Count(rewritten, "group.OrderDescending().ElementAtOrDefault("));
        Assert.Contains("PostgreSqlNumeric.Round(", rewritten);
    }

    // The least and the greatest value need no arithmetic of the fraction, and a
    // discrete percentile one value.
    [Fact]
    public void ValueOfAGroupIsReadAtOnePosition()
    {
        string greatest = Rewritten(
            Groups<long?>()
                .Select(group => PureQLAggregates.PercentileDiscrete(group, 1m))
                .Expression
        );
        string least = Rewritten(
            Groups<long?>()
                .Select(group => PureQLAggregates.PercentileDiscrete(group, 0m))
                .Expression
        );
        string third = Rewritten(
            Groups<long?>()
                .Select(group => PureQLAggregates.PercentileDiscrete(group, 0.3m))
                .Expression
        );

        Assert.Contains("group.OrderDescending().ElementAtOrDefault(0)", greatest);
        Assert.DoesNotContain("Math.", least);
        Assert.Contains("Math.Ceiling((0.3m * ", third);
        Assert.All(
            [greatest, least, third],
            text => Assert.Equal(1, Count(text, "ElementAtOrDefault"))
        );
    }

    // Strings are sorted by code point; the most frequent value, and the least of
    // several.
    [Fact]
    public void ModeIsTheLeastOfTheLargestGroups()
    {
        string rewritten = Rewritten(
            Groups<string>().Select(group => PureQLAggregates.Mode(group)).Expression
        );

        Assert.Contains(".GroupBy(value => value).Where(equal => ", rewritten);
        Assert.Contains(
            ".OrderByDescending(equal => equal.LongCount()).ThenBy(equal => equal.Key, ",
            rewritten
        );
        Assert.Contains(".Select(equal => equal.Key).FirstOrDefault()", rewritten);
        Assert.Contains(
            "group.OrderDescending(CodePoints)",
            Rewritten(
                Groups<string>()
                    .Select(group => PureQLAggregates.PercentileDiscrete(group, 0.5m))
                    .Expression
            )
        );
    }

    [Fact]
    public void StatisticOfAllRowsIsOneOfOneGroup()
    {
        Expression<Func<decimal?>> median = () =>
            PureQLAggregates.Median(Rows<decimal?>());
        Expression<Func<Guid?>> mode = () => PureQLAggregates.Mode(Rows<Guid?>());

        Assert.Contains(".GroupBy(value => 1).Select(all => ", Rewritten(median));
        Assert.EndsWith(".FirstOrDefault()", Rewritten(median));
        Assert.Contains(".GroupBy(value => value).Where(equal => ", Rewritten(mode));
    }

    // A frame that moves is an array in each row; a whole partition's is in the first
    // row, whose statistic every row reads.
    [Fact]
    public void StatisticOfAFrameIsThatOfItsArray()
    {
        string moving = Rewritten(
            Over(
                PostgreSqlFrame.Rows(-2, 0),
                window => PureQLAggregates.Median(window.Rows)
            )
        );
        string whole = Rewritten(
            Over(null, window => PureQLAggregates.Median(window.Rows), false)
        );

        Assert.Equal(1, Count(moving, ".ToArray()"));
        Assert.Contains(".Where(values => true).Select(values => ", moving);
        Assert.DoesNotContain("FirstValue", moving);
        Assert.Equal(1, Count(whole, ".ToArray()"));
        Assert.Contains(
            "((PostgreSqlWindows.RowNumber(window) == 1L) ? window.Rows.ToArray() : null)",
            whole
        );
        Assert.Contains("PostgreSqlWindows.FirstValue(window, ", whole);
    }

    // A decimal cell of double precision is read once for its row, before the frames
    // that hold the row list it.
    [Fact]
    public void DecimalsOfAFrameAreComputedOnceForEachRow()
    {
        string median =
            "{\"operator\": \"median\", \"type\": "
            + Json.Type("decimal", true)
            + ", \"selector\": "
            + Json.Field("amount")
            + ", \"over\": {\"orderBy\": [{\"expression\": "
            + Json.Field("id")
            + "}], \"frame\": {\"preceding\": 6}}}";
        string rewritten = TreeText.Of(RewrittenTree.Of(Json.Valued(median)).Tree);

        Assert.Contains(
            "(row.Item1, row.Item2, row.Item2, PostgreSqlWindows.RowNumber(window))",
            rewritten
        );
        Assert.Contains("(window.Rows.Select(row => row.Item3).ToArray(), ", rewritten);
    }

    // The same statistic of the same frame is computed once.
    [Fact]
    public void StatisticReadTwiceIsComputedOnce()
    {
        string once = Rewritten(
            Over(
                PostgreSqlFrame.Rows(-2, 0),
                window => PureQLAggregates.Median(window.Rows)
            )
        );
        string twice = Rewritten(
            Over(
                PostgreSqlFrame.Rows(-2, 0),
                window =>
                    PureQLAggregates.Median(window.Rows)
                    ?? PureQLAggregates.Median(window.Rows)
            )
        );

        Assert.Equal(
            Count(once, "ElementAtOrDefault"),
            Count(twice, "ElementAtOrDefault")
        );
    }

    // Two statistics of one selector are read from the array of the one frame.
    [Fact]
    public void StatisticsOfOneFrameShareItsArray()
    {
        string rewritten = Rewritten(
            Over(
                PostgreSqlFrame.Rows(-2, 0),
                window =>
                    PureQLAggregates.Median(window.Rows)
                    ?? PureQLAggregates.Mode(window.Rows)
            )
        );

        Assert.Equal(1, Count(rewritten, ".ToArray()"));
        Assert.Contains(".Select(values => (values.Item1 ?? values.Item2))", rewritten);
    }

    // Columns whose names share 63 characters cannot be held in a derived table.
    [Fact]
    public void StatisticBesideColumnsOfOneNameIsLeftAsItIs()
    {
        Expression<Func<IQueryable<(decimal?, Deep)>>> tree = () =>
            PostgreSqlWindows.Over(
                Rows<Deep>(),
                null,
                rows => rows.OrderBy(row => 1),
                PostgreSqlFrame.Rows(-1, 0),
                (row, window) =>
                    new ValueTuple<decimal?, Deep>(
                        PureQLAggregates.Median(
                            window.Rows.Select(one => (decimal?)one.Item2)
                        ),
                        PostgreSqlWindows.FirstValue(window, one => one)
                    )
            );

        Assert.Contains(Kept, Rewritten(tree));
    }

    // An array has no kind of the datetimes in it: they are of none there, and of UTC
    // again as they are read.
    [Fact]
    public void DatetimesOfAFrameHaveNoKindInItsArray()
    {
        Expression<Func<IQueryable<DateTime?>>> tree = () =>
            PostgreSqlWindows.Over(
                Rows<DateTime?>(),
                null,
                rows => rows.OrderBy(row => row),
                PostgreSqlFrame.Rows(-1, 0),
                (row, window) => PureQLAggregates.Mode(window.Rows)
            );
        string rewritten = Rewritten(tree);

        Assert.Contains("DateTime.SpecifyKind(value.Value, ", rewritten);
        Assert.Contains("DateTime.SpecifyKind(equal.Key.Value, ", rewritten);
    }

    // The window is read otherwise than by its rows and its functions.
    [Fact]
    public void StatisticOfAFrameReadOtherwiseIsLeftAsItIs()
    {
        Assert.Contains(
            Kept,
            Rewritten(
                Over(
                    PostgreSqlFrame.Rows(-2, 0),
                    window =>
                        window.Equals(null) ? null : PureQLAggregates.Median(window.Rows)
                )
            )
        );
    }

    // A fraction beyond 0 and 1, or one a row computes, and values PureQL has no type
    // of.
    [Fact]
    public void StatisticWithoutAPositionIsLeftAsItIs()
    {
        IQueryable<decimal?>[] trees =
        [
            Groups<decimal?>()
                .Select(group => PureQLAggregates.PercentileDiscrete(group, 1.1m)),
            Groups<decimal?>()
                .Select(group => PureQLAggregates.PercentileContinuous(group, -0.1m)),
            Groups<decimal?>()
                .Select(group => PureQLAggregates.PercentileDiscrete(group, group.Key)),
        ];

        Assert.All(
            trees,
            tree => Assert.Equal(TreeText.Of(tree.Expression), Rewritten(tree.Expression))
        );

        Expression mode = Groups<int?>()
            .Select(group => PureQLAggregates.Mode(group))
            .Expression;

        Assert.Equal(TreeText.Of(mode), Rewritten(mode));
    }

    // A value that reads no row is the statistic where there is a row.
    [Fact]
    public void StatisticOfAConstantIsItsValue()
    {
        Assert.EndsWith(
            ".Select(group => (group.Any() ? 7m : null))",
            Rewritten(
                Groups<decimal?>()
                    .Select(group =>
                        PureQLAggregates.Median(group.Select(row => (decimal?)7m))
                    )
                    .Expression
            )
        );

        Expression<Func<decimal?>> all = () =>
            PureQLAggregates.Median(Rows<long>().Select(row => default(decimal?)));

        Assert.EndsWith(".Any() ? null : null)", Rewritten(all));
    }

    // Only a tree that adds to a date may hold one beyond the calendar.
    [Fact]
    public void DatesAreCheckedWhereATreeMovesOne()
    {
        const string year = ".Year";

        Assert.DoesNotContain(
            year,
            Rewritten(
                Groups<DateOnly?>()
                    .Select(group => PureQLAggregates.Median(group))
                    .Expression
            )
        );
        Assert.Contains(
            year,
            Rewritten(
                Groups<DateOnly?>()
                    .Select(group =>
                        PureQLAggregates.Mode(
                            group.Select(row => row == null ? row : row.Value.AddDays(1))
                        )
                    )
                    .Expression
            )
        );
        Assert.Contains(
            year,
            Rewritten(
                Groups<DateTime?>()
                    .Select(group =>
                        PureQLAggregates.Median(
                            group.Select(row =>
                                row == null ? row : row.Value.AddMonths(1)
                            )
                        )
                    )
                    .Expression
            )
        );
        Assert.DoesNotContain(
            year,
            Rewritten(
                Groups<DateOnly>()
                    .Select(group =>
                        PureQLAggregates.Median(
                            group.Select(row =>
                                (decimal?)(decimal)row.AddDays(1).DayNumber
                            )
                        )
                    )
                    .Expression
            )
        );
        Assert.DoesNotContain(
            year,
            Rewritten(
                Groups<DateTime>()
                    .Select(group =>
                        PureQLAggregates.Median(
                            group.Select(row =>
                                (DateTime?)
                                    PostgreSqlTimeZone
                                        .FirstInstant(row.AddDays(1), "Asia/Tokyo")
                                        .UtcDateTime
                            )
                        )
                    )
                    .Expression
            )
        );
    }

    private static Expression Over(
        PostgreSqlFrame? frame,
        Expression<Func<PostgreSqlWindow<decimal?>, decimal?>> statistic,
        bool ordered = true
    )
    {
        Expression<Func<IEnumerable<decimal?>, IOrderedEnumerable<decimal?>>> order =
            rows => rows.OrderBy(row => row);

        return Expression.Call(
            typeof(PostgreSqlWindows),
            nameof(PostgreSqlWindows.Over),
            [typeof(decimal?), typeof(decimal?)],
            Rows<decimal?>().Expression,
            Expression.Constant(null, typeof(Expression<Func<decimal?, object?>>)),
            ordered
                ? Expression.Quote(order)
                : Expression.Constant(
                    null,
                    typeof(Expression<
                        Func<IEnumerable<decimal?>, IOrderedEnumerable<decimal?>>
                    >)
                ),
            Expression.Constant(frame, typeof(PostgreSqlFrame)),
            Expression.Quote(
                Expression.Lambda(
                    statistic.Body,
                    Expression.Parameter(typeof(decimal?), "row"),
                    statistic.Parameters[0]
                )
            )
        );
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
