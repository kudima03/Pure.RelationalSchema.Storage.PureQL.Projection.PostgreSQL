using System.Linq.Expressions;
using Pure.RelationalSchema.Storage.Abstractions;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Rewriting;

// A table of the dataset a lambda reads otherwise than as a local: the
// rewriter evaluates the closed part that holds it, as the origin's provider
// evaluates a captured query, and writes the origin's table in its place.
// What holds no table of the dataset is left for the provider, a method that
// refuses to be called too, and a method that gives a query of a call to
// itself is not called without end.
public sealed class CapturedTableEdgeTests
{
    private static IStoredTableDataSet? _shared;

    private static IStoredTableDataSet Shared => _shared!;

    [Fact]
    public void TableOfAPropertyOfACapturedObjectBecomesTheOrigins()
    {
        Holder holder = new(Table());
        Expression<Func<bool>> read = () => holder.Table.Any();

        AssertReadsTheOrigin(read.Body);
    }

    [Fact]
    public void TableReturnedByAMethodBecomesTheOrigins()
    {
        Holder holder = new(Table());
        Expression<Func<bool>> read = () => holder.Get().Any();

        AssertReadsTheOrigin(read.Body);
        Assert.Equal(1, holder.Calls);
    }

    [Fact]
    public void TableReturnedByADelegateBecomesTheOrigins()
    {
        IStoredTableDataSet table = Table();
        Func<IStoredTableDataSet> get = () => table;
        Expression<Func<bool>> read = () => get().Any();

        AssertReadsTheOrigin(read.Body);
    }

    [Fact]
    public void TableOfAStaticMemberBecomesTheOrigins()
    {
        _shared = Table();
        Expression<Func<bool>> field = () => _shared.Any();
        Expression<Func<bool>> property = () => Shared.Any();

        AssertReadsTheOrigin(field.Body);
        AssertReadsTheOrigin(property.Body);
    }

    [Fact]
    public void TableHeldAsAnObjectAndConvertedBecomesTheOrigins()
    {
        Holder holder = new(Table());
        Expression<Func<bool>> read = () => ((IEnumerable<IRow>)holder.Untyped).Any();

        AssertReadsTheOrigin(read.Body);
    }

    [Fact]
    public void TableReadWithAParameterIsLeftAsItIs()
    {
        Holder holder = new(Table());
        Expression<Func<int, bool>> read = shift => holder.Shifted(shift).Any();

        Assert.Equal(TreeText.Of(read.Body), TreeText.Of(Rewriter.Rewritten(read.Body)));
        Assert.Equal(0, holder.Calls);
    }

    [Fact]
    public void QueryThatIsNoTableOfTheDatasetIsLeftAsItIs()
    {
        Holder holder = new(Table());
        Expression<Func<bool>> read = () => holder.Rows().Any();

        Assert.Equal(TreeText.Of(read.Body), TreeText.Of(Rewriter.Rewritten(read.Body)));
    }

    [Fact]
    public void MethodThatRefusesToBeCalledIsLeftAsItIs()
    {
        Holder holder = new(Table());
        Expression<Func<bool>> read = () => holder.Refusing().Any();

        Assert.Equal(TreeText.Of(read.Body), TreeText.Of(Rewriter.Rewritten(read.Body)));
    }

    // The method builds its query with the table's provider, the rewriting
    // one, from a call to itself: rewriting that tree calls the method, which
    // builds the query again. The rewriter that is asked while a capture is
    // being evaluated evaluates none.
    [Fact]
    public void MethodGivingAQueryOfACallToItselfIsNotCalledWithoutEnd()
    {
        Self self = new(Table());

        _ = self.Query();

        Assert.Equal(2, self.Calls);
    }

    private static void AssertReadsTheOrigin(Expression tree)
    {
        Expression rewritten = Rewriter.Rewritten(tree);

        Assert.Contains(
            Nodes.Of(rewritten).OfType<ConstantExpression>(),
            constant => constant.Value is PassingTable
        );
        Assert.DoesNotContain(
            Nodes.Of(rewritten),
            node => node is MemberExpression or InvocationExpression
        );
        Assert.DoesNotContain(
            Nodes.Of(rewritten).OfType<MethodCallExpression>(),
            call => call.Method.DeclaringType == typeof(Holder)
        );
    }

    // The readings as a table of the dataset, over a provider that runs
    // every tree.
    private static IStoredTableDataSet Table()
    {
        IStoredTableDataSet table = new PureQLPostgreSqlSchemaDataSet(
            PassingTable.Schema(Readings.Dataset, new PassingTable.Recorder())
        ).Values.Single();

        _ = Assert.IsType<RewritingTable>(table);
        return table;
    }

    private sealed class Holder(IStoredTableDataSet table)
    {
        public int Calls { get; private set; }

        public IStoredTableDataSet Table { get; } = table;

        public object Untyped => Table;

        public IStoredTableDataSet Get()
        {
            Calls++;
            return Table;
        }

        public IStoredTableDataSet Shifted(int shift)
        {
            Calls += shift + 1;
            return Table;
        }

        public IQueryable<IRow> Rows()
        {
            return Table.AsEnumerable().ToList().AsQueryable();
        }

        public IQueryable<IRow> Refusing()
        {
            throw new NotSupportedException(Table.ToString());
        }
    }

    private sealed class Nodes : ExpressionVisitor
    {
        private readonly List<Expression> _nodes = [];

        public static IReadOnlyList<Expression> Of(Expression tree)
        {
            Nodes nodes = new();
            _ = nodes.Visit(tree);
            return nodes._nodes;
        }

        public override Expression? Visit(Expression? node)
        {
            if (node is not null)
            {
                _nodes.Add(node);
            }

            return base.Visit(node);
        }
    }

    private sealed class Self(IStoredTableDataSet table)
    {
        public int Calls { get; private set; }

        public IQueryable<IRow> Query()
        {
            Calls++;
            return table.Provider.CreateQuery<IRow>(
                Expression.Call(
                    Expression.Constant(this),
                    typeof(Self).GetMethod(nameof(Query))!
                )
            );
        }
    }
}
