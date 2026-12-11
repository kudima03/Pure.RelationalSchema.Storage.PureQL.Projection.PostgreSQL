using System.Linq.Expressions;
using System.Reflection;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using Reading = (long Id, System.DateOnly? Day, string Label, decimal? Amount);

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Rewriting;

// Windows of trees written by hand, whose lambdas are not written in place:
// a lambda held as a constant or read from a captured variable, and a sort
// key that is a captured delegate. The interpreter writes none of them; the
// rewriter keeps what it cannot read, as it keeps any other call, and the
// provider then refuses the tree.
public sealed class HandWrittenWindowEdgeTests
{
    private const string Marker = "PostgreSqlWindows.Over(";

    private const string Cast =
        "Bug: Windows.Lambda casts a lambda argument that is not written in place "
        + "(a constant, a captured variable, a captured delegate as a sort key): "
        + "InvalidCastException, expected the window rewritten or kept";

    private static readonly Expression<Func<Reading, long>> PartitionBy = row => row.Id;

    private static readonly Expression<
        Func<IEnumerable<Reading>, IEnumerable<Reading>>
    > OrderBy = partition => partition.OrderBy(row => row.Day).ThenBy(row => row.Id);

    private static readonly Expression<Func<Reading, (DateOnly?, long)>> Peers =
        row => new ValueTuple<DateOnly?, long>(row.Day, row.Id);

    private static readonly Expression<
        Func<PureQLWindow<Reading>, (Reading, long)>
    > Result = window => new ValueTuple<Reading, long>(window.Row, window.RowNumber);

    // Each lambda of the window the rewriter reads (the partition, the
    // order, the result) in turn held as a constant, where a tree written in
    // place holds a quote. Windows.Lambda takes an argument that is no lambda
    // for a quote of one and casts it.
    [Theory(Skip = Cast)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public void WindowWhoseLambdaIsAConstantIsRewrittenOrKept(int constant)
    {
        Expression tree = Window(index =>
            index == constant
                ? Expression.Constant(Lambdas[index], Lambdas[index].GetType())
                : Expression.Quote(Lambdas[index])
        );

        AssertRewrittenOrKept(tree);
    }

    // Each of them in turn read from a variable the tree captures.
    [Theory(Skip = Cast)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public void WindowWhoseLambdaIsCapturedIsRewrittenOrKept(int captured)
    {
        Captured holder = new() { Lambda = Lambdas[captured] };
        Expression tree = Window(index =>
            index == captured
                ? Expression.Convert(
                    Expression.Field(
                        Expression.Constant(holder),
                        nameof(Captured.Lambda)
                    ),
                    Lambdas[index].GetType()
                )
                : Expression.Quote(Lambdas[index])
        );

        AssertRewrittenOrKept(tree);
    }

    // The sort key of the window's order is a delegate the lambda captures,
    // not a lambda of the tree: Windows.Key reads it as a lambda.
    [Fact(Skip = Cast)]
    public void WindowWhoseSortKeyIsACapturedDelegateIsRewrittenOrKept()
    {
        Func<Reading, long> key = row => row.Id;
        Expression<Func<IEnumerable<Reading>, IEnumerable<Reading>>> orderBy =
            partition => partition.OrderBy(key);
        Expression tree = Window(index =>
            Expression.Quote(index == 2 ? orderBy : Lambdas[index])
        );

        AssertRewrittenOrKept(tree);
    }

    // The peers are the rows equal on every sort key, which the marker's
    // order says itself: the rewriter does not read that lambda, so it may
    // be held in any way.
    [Fact]
    public void WindowWhosePeersAreNotWrittenInPlaceIsRewritten()
    {
        Captured holder = new() { Lambda = Peers };
        Expression constant = Window(index =>
            index == 3
                ? Expression.Constant(Peers, Peers.GetType())
                : Expression.Quote(Lambdas[index])
        );
        Expression captured = Window(index =>
            index == 3
                ? Expression.Convert(
                    Expression.Field(
                        Expression.Constant(holder),
                        nameof(Captured.Lambda)
                    ),
                    Peers.GetType()
                )
                : Expression.Quote(Lambdas[index])
        );

        Assert.Contains(
            Marker,
            TreeText.Of(Rewriter.Rewritten(constant)),
            StringComparison.Ordinal
        );
        Assert.Contains(
            Marker,
            TreeText.Of(Rewriter.Rewritten(captured)),
            StringComparison.Ordinal
        );
    }

    private static Dictionary<int, LambdaExpression> Lambdas { get; } =
        new()
        {
            [1] = PartitionBy,
            [2] = OrderBy,
            [3] = Peers,
            [5] = Result,
        };

    private static void AssertRewrittenOrKept(Expression tree)
    {
        string rewritten = TreeText.Of(Rewriter.Rewritten(tree));

        Assert.True(
            rewritten.Contains(Marker, StringComparison.Ordinal)
                || rewritten == TreeText.Of(tree),
            rewritten
        );
    }

    private static MethodCallExpression Window(Func<int, Expression> lambda)
    {
        MethodInfo over = typeof(PureQLWindows)
            .GetMethods()
            .Single(method =>
                method.Name == nameof(PureQLWindows.Over)
                && method.GetParameters()[0].ParameterType.GetGenericTypeDefinition()
                    == typeof(IQueryable<>)
            )
            .MakeGenericMethod(
                typeof(Reading),
                typeof(long),
                typeof(ValueTuple<DateOnly?, long>),
                typeof(ValueTuple<Reading, long>)
            );

        return Expression.Call(
            over,
            Expression.Parameter(typeof(IQueryable<Reading>), "rows"),
            lambda(1),
            lambda(2),
            lambda(3),
            Expression.Constant(PureQLFrame.Partition),
            lambda(5)
        );
    }

    private sealed class Captured
    {
#pragma warning disable CA1051, IDE1006, S1104
        public LambdaExpression? Lambda;
#pragma warning restore CA1051, IDE1006, S1104
    }
}
