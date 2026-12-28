using System.Linq.Expressions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The provider of a RewritingTable: every tree it is given is rewritten
// (Rewriter), its aggregates written so that PostgreSQL evaluates only what
// the specification evaluates, or refused (Aggregates), its statistics as
// quotients of exact sums (Statistics), the months between two instants in a
// time zone counted (LocalMonths), what may fail kept from the rows it is not
// evaluated for (Fences), the cells it reads as decimals rounded as the
// interpreter reads them (Cells), and handed to the origin's provider, which runs
// it or refuses it with NotSupportedException, as it would the tree as it was.
internal sealed class RewritingProvider(IQueryProvider origin) : IQueryProvider
{
    private readonly IQueryProvider _origin = origin;

    public IQueryable CreateQuery(Expression expression)
    {
        return _origin.CreateQuery(Rewritten(expression));
    }

    public IQueryable<TElement> CreateQuery<TElement>(Expression expression)
    {
        return _origin.CreateQuery<TElement>(Rewritten(expression));
    }

    public object? Execute(Expression expression)
    {
        return _origin.Execute(Rewritten(expression));
    }

    public TResult Execute<TResult>(Expression expression)
    {
        return _origin.Execute<TResult>(Rewritten(expression));
    }

    private static Expression Rewritten(Expression expression)
    {
        return Cells.Rounded(
            Fences.Placed(
                LocalMonths.Rewritten(
                    Statistics.Rewritten(
                        GroupCalendar.Deferred(
                            Aggregates.Evaluated(Rewriter.Rewritten(expression))
                        )
                    )
                )
            )
        );
    }
}
