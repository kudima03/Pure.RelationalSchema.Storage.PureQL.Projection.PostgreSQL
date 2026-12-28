using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// A window of PostgreSQL over the rows of a query: the parameter its
// functions read it by, the keys of its partition as an object and its order
// (none for null), and its frame clause.
internal sealed record Window(
    ParameterExpression Parameter,
    LambdaExpression? Partition,
    LambdaExpression? Order,
    PostgreSqlFrame? Frame
);
