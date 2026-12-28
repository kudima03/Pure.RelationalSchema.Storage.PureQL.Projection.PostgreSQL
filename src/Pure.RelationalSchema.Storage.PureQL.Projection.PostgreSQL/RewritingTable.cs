using System.Collections;
using System.Linq.Expressions;
using Pure.RelationalSchema.Abstractions.Table;
using Pure.RelationalSchema.Storage.Abstractions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// A stored table whose provider rewrites a tree before the origin's provider
// runs it (RewritingProvider). A projection's tree holds the table as a
// constant, which is how the projection finds the provider to give the tree
// to; the rewritten tree holds the origin's own expression in its place, so
// the origin's provider finds its tables. Enumerated, it is the origin's rows.
// It is a class, not a record, as the text of a record would print its
// expression.
internal sealed class RewritingTable : IStoredTableDataSet
{
    private RewritingTable(IStoredTableDataSet origin)
    {
        Origin = origin;
    }

    public IStoredTableDataSet Origin { get; }

    // The table below every rewriting table: the one a dataset of a dataset
    // holds at its end.
    public IStoredTableDataSet Stored =>
        Origin is RewritingTable table ? table.Stored : Origin;

    public ITable TableSchema => Origin.TableSchema;

    public Type ElementType => typeof(IRow);

    public Expression Expression => Expression.Constant(this, typeof(IQueryable<IRow>));

    // The provider of an origin that rewrites itself, a table of a dataset of a
    // dataset, rewrites the tree once, down to the last origin.
    public IQueryProvider Provider =>
        Origin.Provider as RewritingProvider ?? new RewritingProvider(Origin.Provider);

    // The table a schema dataset holds for an origin's table: the origin
    // itself when its provider runs a tree in .NET, where the projection
    // runs the tree as it is, and the markers and shapes meant for
    // PostgreSQL would be computed with .NET's meaning or not at all. Such a
    // provider is LINQ to Objects' (a table held in memory) and the
    // interpreter's own (a projection read as a table).
    public static IStoredTableDataSet Of(IStoredTableDataSet origin)
    {
        IQueryProvider provider = origin.Provider;

        return
            provider is EnumerableQuery
            || provider.GetType().Assembly == typeof(PureQLProjection).Assembly
            ? origin
            : new RewritingTable(origin);
    }

    public IEnumerator<IRow> GetEnumerator()
    {
        return Rows().GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }

    public IAsyncEnumerator<IRow> GetAsyncEnumerator(
        CancellationToken cancellationToken = default
    )
    {
        IEnumerable<IRow> rows = Rows();

        return (
            rows as IAsyncEnumerable<IRow> ?? rows.ToAsyncEnumerable()
        ).GetAsyncEnumerator(cancellationToken);
    }

    // The origin's rows. A stored table is read as it reads itself; an
    // origin that is a query over one (a filtered table, the Where of its
    // condition) is read by the origin's provider from its expression,
    // rewritten as any tree is, so a condition PostgreSQL computes once
    // rewritten filters in the store here too.
    private IEnumerable<IRow> Rows()
    {
        Expression rows = Origin.Expression;

        return rows is ConstantExpression ? Origin : Provider.CreateQuery<IRow>(rows);
    }
}
