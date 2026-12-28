using System.Linq.Expressions;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using Reading = (long Id, string Group, decimal? Amount);

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Rewriting;

// PureQLWindows.Over in, PostgreSqlWindows.Over out: each window function and
// each part of the window, and every window that stays as it is.
public sealed class WindowTests
{
    private static readonly IQueryable<Reading> Rows = Array
        .Empty<Reading>()
        .AsQueryable();

    private static readonly Expression Partitioned = Tree(rows =>
        rows.Over(
            row => new ValueTuple<string, long>(row.Group, row.Id),
            partition =>
                partition.OrderBy(row => row.Amount).ThenByDescending(row => row.Id),
            row => new ValueTuple<decimal?, long>(row.Amount, row.Id),
            PureQLFrame.Rows(2, 0),
            window => new ValueTuple<Reading, decimal?>(
                window.Row,
                window.Rows.Sum(row => row.Amount)
            )
        )
    );

    // The sum is held beside each row, and rounded in the last rows. The values
    // are rounded to 28 places, which changes none, for the translator, which
    // fits a sum of values the statement has rounded to a decimal.
    [Fact]
    public void WindowBecomesTheMarkerWithItsPartitionOrderAndFrame()
    {
        Assert.Equal(
            "PostgreSqlWindows.Over(PostgreSqlWindows.Over(rows, row => (object)(row.Item2, row.Item1), "
                + "partition => partition.OrderBy(row => row.Item3).ThenByDescending(row => row.Item1), "
                + "[ROWS BETWEEN 2 PRECEDING AND CURRENT ROW], "
                + "(row, window) => (row.Item1, row.Item2, row.Item3, window.Rows.Sum(row => "
                + "(decimal?)Math.Round(row.Item3.Value, 28, MidpointRounding.AwayFromZero)))), "
                + "null, null, null, (row, window) => ((row.Item1, row.Item2, row.Item3), "
                + "PostgreSqlNumeric.Round(row.Item4)))",
            Rewritten(Partitioned)
        );
    }

    [Fact]
    public void WindowWithoutPartitionOrOrderHasNeither()
    {
        Assert.Equal(
            "PostgreSqlWindows.Over(rows, null, null, null, "
                + "(row, window) => (row, window.Rows.LongCount()))",
            Rewritten(
                Tree(rows =>
                    rows.Over(
                        row => new ValueTuple(),
                        partition => partition,
                        row => new ValueTuple(),
                        PureQLFrame.Partition,
                        window => new ValueTuple<Reading, long>(
                            window.Row,
                            window.Rows.LongCount()
                        )
                    )
                )
            )
        );
    }

    public static TheoryData<Expression, string> Functions =>
        new()
        {
            {
                Ranked(window => new ValueTuple<Reading, long>(
                    window.Row,
                    window.RowNumber
                )),
                "(row, window) => (row, PostgreSqlWindows.RowNumber(window))"
            },
            {
                Ranked(window => new ValueTuple<Reading, long>(window.Row, window.Rank)),
                "(row, window) => (row, PostgreSqlWindows.Rank(window))"
            },
            {
                Ranked(window => new ValueTuple<Reading, long>(
                    window.Row,
                    window.DenseRank
                )),
                "(row, window) => (row, PostgreSqlWindows.DenseRank(window))"
            },
            {
                Ranked(window => new ValueTuple<Reading, long>(
                    window.Row,
                    window.Ntile(3L)
                )),
                "(row, window) => (row, (long)PostgreSqlWindows.Ntile(window, 3))"
            },
            {
                Ranked(window => new ValueTuple<Reading, long>(
                    window.Row,
                    window.Ntile(long.MaxValue)
                )),
                "(row, window) => (row, (long)PostgreSqlWindows.Ntile(window, 2147483647))"
            },
            {
                Ranked(window => new ValueTuple<Reading, decimal?>(
                    window.Row,
                    window.Has(-1L) ? window.At(-1L).Amount : null
                )),
                "(row, window) => (row, PostgreSqlWindows.Lag(window, other => other.Item3, 1, null))"
            },
            {
                Ranked(window => new ValueTuple<Reading, decimal?>(
                    window.Row,
                    window.Has(2L) ? window.At(2L).Amount : window.Row.Amount
                )),
                "(row, window) => (row, PostgreSqlWindows.Lead(window, other => other.Item3, 2, row.Item3))"
            },
            {
                Ranked(window => new ValueTuple<Reading, decimal?>(
                    window.Row,
                    window.Rows.Where(row => row.Id > 1).Max(row => row.Amount)
                )),
                "(row, window) => (row, window.Rows.Where(row => (row.Item1 > 1L)).Max(row => row.Item3))"
            },
            {
                Ranked(window => new ValueTuple<Reading, bool>(
                    window.Row,
                    window.Has(-1L)
                )),
                "(row, window) => (row, PostgreSqlWindows.Lag(window, other => true, 1, false))"
            },
        };

    [Theory]
    [MemberData(nameof(Functions))]
    public void FunctionBecomesTheMarkersFunction(Expression tree, string selector)
    {
        Assert.EndsWith(
            "[ROWS BETWEEN UNBOUNDED PRECEDING AND UNBOUNDED FOLLOWING], "
                + selector
                + ")",
            Rewritten(tree)
        );
    }

    [Fact]
    public void PercentRankIsDividedExactly()
    {
        Assert.EndsWith(
            "(row, window) => (row.Item1, row.Item2, row.Item3, window.Rows.LongCount(), "
                + "PostgreSqlWindows.Rank(window))), null, null, null, "
                + "(row, window) => ((row.Item1, row.Item2, row.Item3), "
                + "(((row.Item4 - 1L) == 0L) ? 0m : PostgreSqlNumeric.Divide("
                + "(decimal)(row.Item5 - 1L), (decimal)(row.Item4 - 1L)))))",
            Rewritten(
                Ranked(window => new ValueTuple<Reading, decimal>(
                    window.Row,
                    window.PercentRank
                ))
            )
        );
    }

    [Fact]
    public void CumulativeDistributionCountsThePeersFromCumeDist()
    {
        Assert.Contains(
            "PostgreSqlNumeric.Divide((decimal)(long)Math.Round((row.Item5 * (double)row.Item4)), (decimal)row.Item4)",
            Rewritten(
                Ranked(window => new ValueTuple<Reading, decimal>(
                    window.Row,
                    window.CumulativeDistribution
                ))
            )
        );
    }

    public static TheoryData<Expression> Kept =>
        [
            Ranked(window => new ValueTuple<Reading, double>(
                window.Row,
                window.Rows.Average(row => row.Id)
            )),
            Ranked(window => new ValueTuple<Reading, long>(window.Row, window.Ntile(0L))),
            Ranked(window => new ValueTuple<Reading, decimal?>(
                window.Row,
                window.Has(0L) ? window.At(0L).Amount : null
            )),
            Ranked(window => new ValueTuple<Reading, decimal?>(
                window.Row,
                window.Has(long.MinValue) ? window.At(long.MinValue).Amount : null
            )),
            Ranked(window => new ValueTuple<Reading, decimal?>(
                window.Row,
                window.Has(-1L) ? window.At(-2L).Amount : null
            )),
            Ranked(window => new ValueTuple<Reading, decimal?>(
                window.Row,
                window.Has(-1L) ? window.At(-1L).Amount + window.Row.Amount : null
            )),
            Ranked(window => new ValueTuple<Reading, decimal?>(
                window.Row,
                window.At(1L).Amount
            )),
            Ranked(window => new ValueTuple<Reading, bool>(window.Row, window.Has(0L))),
            Ranked(window => new ValueTuple<PureQLWindow<Reading>, int>(window, 1)),
            Framed(
                PureQLFrame.Rows(1, 0),
                window => new ValueTuple<Reading, decimal>(window.Row, window.PercentRank)
            ),
            Framed(
                PureQLFrame.Rows(1, 0),
                window => new ValueTuple<Reading, decimal>(
                    window.Row,
                    window.CumulativeDistribution
                )
            ),
            // Keys of a number have no days and months, and the rank of a row
            // is not of its frame's two sides.
            Framed(
                PureQLFrame.Range(
                    false,
                    1,
                    PureQLRangeUnit.Days,
                    1,
                    PureQLRangeUnit.Months
                ),
                window => new ValueTuple<Reading, long>(window.Row, window.Rank)
            ),
        ];

    [Theory]
    [MemberData(nameof(Kept))]
    public void WindowPostgreSqlComputesOtherwiseIsKept(Expression tree)
    {
        AssertKept(tree);
    }

    private static void AssertKept(Expression tree)
    {
        Assert.StartsWith(
            "PureQLWindows.Over(",
            Rewritten(tree),
            StringComparison.Ordinal
        );
    }

    // The sum and the count of the values are held beside each row, and the last
    // rows are the row and the quotient.
    [Fact]
    public void AverageIsTheSumDividedByTheCountOfTheValues()
    {
        Assert.Equal(
            "PostgreSqlWindows.Over(PostgreSqlWindows.Over(rows, "
                + "row => (object)row.Item1, partition => partition.OrderBy(row => row.Item3), "
                + "[ROWS BETWEEN UNBOUNDED PRECEDING AND UNBOUNDED FOLLOWING], "
                + "(row, window) => (row.Item1, row.Item2, row.Item3, window.Rows.Sum(row => "
                + "(decimal?)Math.Round(PostgreSqlNumeric.Divide(row.Item3, (decimal?)3m).Value, "
                + "28, MidpointRounding.AwayFromZero)), "
                + "window.Rows.LongCount(row => !(row.Item3 == null)))), null, null, null, "
                + "(row, window) => ((row.Item1, row.Item2, row.Item3), "
                + "PostgreSqlNumeric.Divide(row.Item4, "
                + "((row.Item5 == 0L) ? null : (decimal?)row.Item5))))",
            Rewritten(
                Ranked(window => new ValueTuple<Reading, decimal?>(
                    window.Row,
                    window.Rows.Average(row => row.Amount / 3m)
                ))
            )
        );
    }

    // PostgreSQL computes what a frame that moves folds whenever a row enters and
    // leaves it, so a rounded value is computed before, once for each row, in rows
    // that are numbered so that it is not written again where it is read.
    [Fact]
    public void RoundedValueAMovingFrameFoldsIsHeldBesideItsRow()
    {
        Expression moving = Framed(
            PureQLFrame.Rows(1, 0),
            window => new ValueTuple<Reading, decimal?>(
                window.Row,
                window.Rows.Sum(row => row.Amount * 1.5m)
            )
        );
        Expression growing = Framed(
            PureQLFrame.Rows(null, 0),
            window => new ValueTuple<Reading, decimal?>(
                window.Row,
                window.Rows.Sum(row => row.Amount * 1.5m)
            )
        );

        Assert.Contains(
            "PostgreSqlWindows.Over(rows, null, null, null, (row, window) => "
                + "(row.Item1, row.Item2, row.Item3, "
                + "PostgreSqlNumeric.Round((row.Item3 * (decimal?)1.5m)), "
                + "PostgreSqlWindows.RowNumber(window)))",
            Rewritten(moving),
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("RowNumber", Rewritten(growing), StringComparison.Ordinal);
    }

    // Read lazily what may fail stays in memory, but not where every row
    // evaluates it too.
    [Fact]
    public void LazyAverageEveryRowEvaluatesTooIsRewritten()
    {
        Expression lazy = Ranked(window => new ValueTuple<Reading, decimal?>(
            window.Row,
            window.Row.Id == 1 ? null : window.Rows.Average(row => row.Amount * 2m)
        ));

        AssertKept(lazy);
        Assert.DoesNotContain(
            "PureQL",
            Rewritten(
                Ranked(window => new ValueTuple<Reading, decimal?>(
                    window.Row,
                    window.Rows.Average(row => row.Amount * 2m) == null
                        ? null
                        : window.Rows.Average(row => row.Amount * 2m)
                ))
            ),
            StringComparison.Ordinal
        );
    }

    public static TheoryData<Expression, string> Firsts =>
        new()
        {
            {
                Framed(
                    PureQLFrame.Rows(2, 0),
                    window => new ValueTuple<Reading, long>(
                        window.Row,
                        window
                            .Rows.OrderBy(row => row.Amount)
                            .Select(row => row.Id)
                            .FirstOrDefault()
                    )
                ),
                "[ROWS BETWEEN 2 PRECEDING AND CURRENT ROW], (row, window) => "
                    + "(row, PostgreSqlWindows.FirstValue(window, row => row.Item1)))"
            },
            {
                Framed(
                    PureQLFrame.Rows(2, 0),
                    window => new ValueTuple<Reading, long>(
                        window.Row,
                        window
                            .Rows.OrderByDescending(row => row.Amount)
                            .Select(row => row.Id)
                            .FirstOrDefault()
                    )
                ),
                "[ROWS BETWEEN 2 PRECEDING AND CURRENT ROW], (row, window) => "
                    + "(row, PostgreSqlWindows.LastValue(window, row => row.Item1)))"
            },
            {
                Ranked(window => new ValueTuple<Reading, long>(
                    window.Row,
                    window
                        .Rows.OrderBy(row => row.Group)
                        .Select(row => row.Id)
                        .FirstOrDefault()
                )),
                "partition => partition.OrderBy(row => row.Item2), "
                    + "[ROWS BETWEEN UNBOUNDED PRECEDING AND UNBOUNDED FOLLOWING], "
                    + "(row, window) => (row.Item1, row.Item2, row.Item3, "
                    + "PostgreSqlWindows.FirstValue(window, row => row.Item1))), null, null, null, "
                    + "(row, window) => ((row.Item1, row.Item2, row.Item3), row.Item4))"
            },
        };

    [Theory]
    [MemberData(nameof(Firsts))]
    public void FirstIsTheFirstOrTheLastValueOfItsOrder(Expression tree, string window)
    {
        Assert.EndsWith(window, Rewritten(tree), StringComparison.Ordinal);
    }

    // Past the length of the names of its columns the rows are held in
    // tuples of their values, and each window reads through the last.
    [Fact]
    public void WindowOverRowsWhoseColumnNamesCollideHoldsThemInShorterTuples()
    {
        Expression tree = Tree(rows =>
            rows.Over(
                row => row.Id,
                partition => partition,
                row => row.Id,
                PureQLFrame.Partition,
                window => new ValueTuple<Reading, long>(
                    window.Row,
                    window.Rows.LongCount()
                )
            )
        );

        for (int pass = 0; pass < 20; pass++)
        {
            tree = Over(tree);
        }

        string rewritten = Rewritten(tree);

        Assert.DoesNotContain("PureQLWindows", rewritten, StringComparison.Ordinal);
        Assert.Equal(21, Count(rewritten, "PostgreSqlWindows.Over("));
        Assert.Equal(1, Count(rewritten, ".Select(held => "));
        Assert.DoesNotContain(
            string.Join(
                ".",
                Enumerable.Repeat("row", 1).Concat(Enumerable.Repeat("Item1", 11))
            ),
            rewritten,
            StringComparison.Ordinal
        );
        Assert.Equal(tree.Type, Rewriter.Rewritten(tree).Type);
    }

    // A filter over those rows reads the values they hold, and so does what
    // reads the filtered rows: another filter and another window.
    [Fact]
    public void FilterOfRowsHeldInShorterTuplesReadsWhatTheyHold()
    {
        Expression tree = Expression.Parameter(typeof(IQueryable<Reading>), "rows");

        for (int pass = 0; pass < 12; pass++)
        {
            tree = Over(tree);
        }

        string rewritten = Rewritten(Over(Filtered(Filtered(tree))));

        Assert.DoesNotContain("PureQLWindows", rewritten, StringComparison.Ordinal);
        Assert.Equal(2, Count(rewritten, ".Where(row => (row.Item3.Item1 > 1L))"));
        Assert.Equal(1, Count(rewritten, ".Select(held => "));
    }

    // A window that passes the rows of its frame through an operator that
    // gives rows cannot be read over other tuples.
    [Fact]
    public void WindowWhoseLambdaGivesARowIsKeptWhereItsRowsAreHeldOtherwise()
    {
        Expression tree = Ranked(window => new ValueTuple<Reading, decimal?>(
            window.Row,
            window.Rows.Select(row => row).Average(row => row.Amount)
        ));

        AssertKept(tree);
    }

    [Fact]
    public void WindowOverReferenceTuplesIsRewritten()
    {
        Expression<
            Func<
                IQueryable<Tuple<long, string>>,
                IQueryable<ValueTuple<Tuple<long, string>, long>>
            >
        > tree = rows =>
            rows.Over(
                row => row.Item1,
                partition => partition,
                row => row.Item1,
                PureQLFrame.Partition,
                window => new ValueTuple<Tuple<long, string>, long>(
                    window.Row,
                    window.Rows.LongCount()
                )
            );

        Assert.StartsWith(
            "PostgreSqlWindows.Over(",
            Rewritten(tree.Body),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void WindowOverAPlainSequenceIsKept()
    {
        Expression<
            Func<IEnumerable<Reading>, IEnumerable<ValueTuple<Reading, long>>>
        > tree = rows =>
            rows.Over(
                row => row.Id,
                partition => partition,
                row => row.Id,
                PureQLFrame.Partition,
                window => new ValueTuple<Reading, long>(
                    window.Row,
                    window.Rows.LongCount()
                )
            );

        Assert.Equal(TreeText.Of(tree.Body), Rewritten(tree.Body));
    }

    [Fact]
    public void ColumnNamesOfRowsAreTheirPaths()
    {
        Assert.True(ColumnNames.AreDistinct(typeof(long)));
        Assert.True(ColumnNames.AreDistinct(typeof(Tuple<long, string>)));
        Assert.True(
            ColumnNames.AreDistinct(typeof(ValueTuple<long, ValueTuple<long, string>>))
        );
    }

    [Fact]
    public void WindowsInEachOtherAreEachRewritten()
    {
        Assert.DoesNotContain(
            "PureQLWindows",
            Rewritten(Over(Partitioned)),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void FrameIsComputedFromAParameterValue()
    {
        Holder count = new() { Value = 3 };
        Expression tree = Tree(rows =>
            rows.Over(
                row => row.Id,
                partition => partition.OrderBy(row => row.Id),
                row => row.Id,
                PureQLFrame.Rows(count.Value, 0),
                window => new ValueTuple<Reading, long>(
                    window.Row,
                    window.Rows.LongCount()
                )
            )
        );

        Assert.Contains("[ROWS BETWEEN 3 PRECEDING AND CURRENT ROW]", Rewritten(tree));
    }

    // The frame fails where the query runs, in memory.
    [Fact]
    public void WindowOfAFrameThatFailsIsKept()
    {
        Holder count = new() { Value = -1 };
        Expression tree = Tree(rows =>
            rows.Over(
                row => row.Id,
                partition => partition.OrderBy(row => row.Id),
                row => row.Id,
                PureQLFrame.Rows(count.Value, 0),
                window => new ValueTuple<Reading, long>(
                    window.Row,
                    window.Rows.LongCount()
                )
            )
        );

        Assert.Equal(TreeText.Of(tree), Rewritten(tree));
    }

    private static Expression Ranked<TResult>(
        Expression<Func<PureQLWindow<Reading>, TResult>> result
    )
    {
        return Framed(PureQLFrame.Partition, result);
    }

    private static Expression Framed<TResult>(
        PureQLFrame frame,
        Expression<Func<PureQLWindow<Reading>, TResult>> result
    )
    {
        return Expression.Call(
            typeof(PureQLWindows)
                .GetMethods()
                .Single(method =>
                    method.Name == nameof(PureQLWindows.Over)
                    && method.GetParameters()[0].ParameterType.GetGenericTypeDefinition()
                        == typeof(IQueryable<>)
                )
                .MakeGenericMethod(
                    typeof(Reading),
                    typeof(long),
                    typeof(decimal?),
                    typeof(TResult)
                ),
            Expression.Parameter(typeof(IQueryable<Reading>), "rows"),
            Expression.Quote((Expression<Func<Reading, long>>)(row => row.Id)),
            Expression.Quote(
                (Expression<Func<IEnumerable<Reading>, IEnumerable<Reading>>>)(
                    partition => partition.OrderBy(row => row.Amount)
                )
            ),
            Expression.Quote((Expression<Func<Reading, decimal?>>)(row => row.Amount)),
            Expression.Constant(frame),
            Expression.Quote(result)
        );
    }

    // A window over the rows of another, counting them.
    private static Expression Over(Expression rows)
    {
        ParameterExpression source = Expression.Parameter(rows.Type, "source");
        Type element = rows.Type.GetGenericArguments()[0];

        return
            typeof(WindowTests)
                .GetMethod(
                    nameof(Counted),
                    System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Static
                )!
                .MakeGenericMethod(element)
                .Invoke(null, [rows])
                is Expression counted
            ? counted
            : source;
    }

    private static Expression Counted<TRow>(Expression rows)
    {
        Expression<Func<IQueryable<TRow>, IQueryable<ValueTuple<TRow, long>>>> tree =
            source =>
                source.Over(
                    row => 0L,
                    partition => partition,
                    row => 0L,
                    PureQLFrame.Partition,
                    window => new ValueTuple<TRow, long>(
                        window.Row,
                        window.Rows.LongCount()
                    )
                );

        return new Replaced(tree.Parameters[0], rows).Visit(tree.Body);
    }

    // The rows whose last count is above 1.
    private static Expression Filtered(Expression rows)
    {
        ParameterExpression row = Expression.Parameter(
            rows.Type.GetGenericArguments()[0],
            "row"
        );

        return Expression.Call(
            typeof(Queryable),
            nameof(Queryable.Where),
            [row.Type],
            rows,
            Expression.Quote(
                Expression.Lambda(
                    Expression.GreaterThan(
                        Expression.Field(row, "Item2"),
                        Expression.Constant(1L)
                    ),
                    row
                )
            )
        );
    }

    private static Expression Tree<TResult>(
        Expression<Func<IQueryable<Reading>, IQueryable<TResult>>> query
    )
    {
        return query.Body;
    }

    private static int Count(string text, string part)
    {
        return text.Split(part, StringSplitOptions.None).Length - 1;
    }

    private static string Rewritten(Expression tree)
    {
        return TreeText.Of(Rewriter.Rewritten(tree));
    }

    private sealed class Holder
    {
        public long Value { get; init; }
    }

    private sealed class Replaced(ParameterExpression parameter, Expression by)
        : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
        {
            return node == parameter ? by : node;
        }
    }
}
