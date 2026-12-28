using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The statistics that are one quotient of exact sums, variancePopulation,
// varianceSample, covariancePopulation, covarianceSample, regressionSlope,
// regressionIntercept and regressionRSquared, written as that quotient.
// PostgreSQL's own do not compute the specification's value (VAR_POP over
// numeric rounds to about 20 digits, COVAR_* and REGR_* are double
// precision), but its COUNT and its SUM of numerics and of their products
// are exact, and each statistic is one division of two polynomials in them
// (Moments), as the interpreter computes it, which Ratio rounds once.
//
// A statistic counts the non-null values, or the pairs of two non-null
// values; no value, one value for a sample form and one x for a regression
// give null.
//
// A quotient reads its sums many times, so they are the columns of a derived
// table it reads. The projection of groups, with their having and order, and
// that of a window are written in two for that, first the sums and then what
// reads them (Named). Over all rows each sum would be a query of its own, so
// there they are those of one, the rows as one group: rows.GroupBy(one)
// .Select(sums).Select(quotient).FirstOrDefault(), null for no rows as a
// statistic is.
//
// It runs last: Aggregates and WindowFunctions have already decided over
// which rows, or whether at all, PostgreSQL may compute the values the
// statistic is taken of, where the specification evaluates it lazily. The
// sums and the quotient of what was read cannot fail where the statistic is
// not read: a quotient is computed in the CASE that reads it.
//
// Left as they are, so that the query runs in memory:
// - standardDeviation* and correlation, which need a square root rounded
//   once to 28 digits, and median, the percentiles and mode, which need the
//   values in their order;
// - a statistic of values computed with a quotient or a mean (Quotients), in
//   its selector or in the rows it reads: PostgreSQL holds such a value in 29
//   digits where the specification holds 28 (4 / 3), and a statistic of it
//   ends in another digit.
internal sealed class Statistics : ExpressionVisitor
{
    private static readonly Dictionary<string, Func<Moments, Expression>> All = new()
    {
        [nameof(PureQLAggregates.VariancePopulation)] = Moments.VariancePopulation,
        [nameof(PureQLAggregates.VarianceSample)] = Moments.VarianceSample,
        [nameof(PureQLAggregates.CovariancePopulation)] = Moments.CovariancePopulation,
        [nameof(PureQLAggregates.CovarianceSample)] = Moments.CovarianceSample,
        [nameof(PureQLAggregates.RegressionSlope)] = Moments.RegressionSlope,
        [nameof(PureQLAggregates.RegressionIntercept)] = Moments.RegressionIntercept,
        [nameof(PureQLAggregates.RegressionRSquared)] = Moments.RegressionRSquared,
    };

    // The parameters of lambdas whose rows hold a value computed with a
    // quotient.
    private readonly HashSet<ParameterExpression> _quotients = [];

    // The selector being written in two, or none.
    private Named? _named;

    private static ConstantExpression One { get; } = Expression.Constant(1);

    private Statistics() { }

    public static Expression Rewritten(Expression tree)
    {
        return Found.In(tree) ? new Statistics().Visit(tree) : tree;
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        List<ParameterExpression> rows = [.. node.Arguments.SelectMany(Parameters)];

        if (rows.Count > 0 && Sources(node).Any(Holds))
        {
            _quotients.UnionWith(rows);
        }

        return IsStatistic(node) && !Holds(node.Arguments[0])
                ? Quotient(All[node.Method.Name], Visit(node.Arguments[0]))
            : IsProjection(node) && Projected(node) is Expression projected ? projected
            : base.VisitMethodCall(node);
    }

    // Whether an operator projects groups, which it, their having or their
    // order may read a statistic of, or the rows of a window.
    private static bool IsProjection(MethodCallExpression node)
    {
        return IsWindow(node)
            || (node.Method.Name == nameof(Queryable.Select) && IsOfGroups(node));
    }

    private static bool IsWindow(MethodCallExpression node)
    {
        return node.Method.DeclaringType == typeof(PostgreSqlWindows)
            && node.Method.Name == nameof(PostgreSqlWindows.Over);
    }

    // Whether an operator with a lambda reads groups one by one.
    private static bool IsOfGroups(MethodCallExpression node)
    {
        return node.Method.DeclaringType == typeof(Queryable)
            && node.Arguments.Count > 1
            && Lambda(node.Arguments[1]) is { Parameters: [ParameterExpression group] }
            && group.Type.IsGenericType
            && group.Type.GetGenericTypeDefinition() == typeof(IGrouping<,>)
            && node.Method.Name
                is nameof(Queryable.Select)
                    or nameof(Queryable.Where)
                    or nameof(Queryable.OrderBy)
                    or nameof(Queryable.OrderByDescending)
                    or nameof(Queryable.ThenBy)
                    or nameof(Queryable.ThenByDescending);
    }

    // The projection of groups, or of a window, in two steps (Named), or null
    // where it is left in one: it holds no statistic written as a quotient of
    // the sums of its own group or window, or cannot be split. Groups are
    // filtered and sorted in the second step too. The first is a derived table
    // where it aggregates; one that computes a window is kept apart by a
    // condition, true, as PostgreSQL filters no row before it computes a
    // window.
    private Expression? Projected(MethodCallExpression node)
    {
        bool window = IsWindow(node);
        List<MethodCallExpression> steps = [node];

        while (
            !window
            && steps[0].Arguments[0] is MethodCallExpression step
            && IsOfGroups(step)
        )
        {
            steps.Insert(0, step);
        }

        List<LambdaExpression> lambdas =
        [
            .. steps.Select(step => Lambda(step.Arguments[window ? ^1 : 1])!),
        ];

        if (!lambdas.Any(Found.In))
        {
            return null;
        }

        // Every lambda reads the groups the last one does.
        if (lambdas[^1].Parameters.Any(_quotients.Contains))
        {
            _quotients.UnionWith(lambdas[0].Parameters);
        }

        Named? outer = _named;
        Named named = new(lambdas[0].Parameters);
        _named = named;
        IReadOnlyList<Expression> bodies =
        [
            .. lambdas
                .Select(lambda =>
                    new Named.Replaced(
                        lambda
                            .Parameters.Zip(lambdas[0].Parameters)
                            .ToDictionary(
                                pair => pair.First,
                                Expression (pair) => pair.Second
                            )
                    ).Visit(lambda.Body)
                )
                .Select(Visit)!,
        ];
        _named = outer;

        if (
            named.IsEmpty
            || named.Split(bodies)
                is not
                (LambdaExpression values, IReadOnlyList<LambdaExpression> readings)
            || !ColumnNames.AreDistinct(values.ReturnType)
        )
        {
            return null;
        }

        if (window)
        {
            Expression rows = Expression.Call(
                node.Method.GetGenericMethodDefinition()
                    .MakeGenericMethod(values.Parameters[0].Type, values.ReturnType),
                [.. node.Arguments.SkipLast(1).Select(Visit)!, Expression.Quote(values)]
            );
            LambdaExpression any = Expression.Lambda(
                Expression.Constant(true),
                readings[0].Parameters
            );

            return Call(
                nameof(Queryable.Select),
                Call(nameof(Queryable.Where), rows, any),
                readings[0]
            );
        }

        return steps
            .Zip(readings)
            .Aggregate(
                Call(nameof(Queryable.Select), Visit(steps[0].Arguments[0]), values),
                (rows, step) =>
                    Call(
                        step.First.Method.Name,
                        rows,
                        step.Second,
                        [.. step.First.Arguments.Skip(2)]
                    )
            );
    }

    // What gives an operator the rows its lambdas read: its other arguments,
    // and for a recursive query also what its next computes.
    private static IEnumerable<Expression> Sources(MethodCallExpression node)
    {
        return node.Arguments.Where(argument =>
            node.Method.DeclaringType == typeof(PostgreSqlRecursion)
            || !Parameters(argument).Any()
        );
    }

    private bool Holds(Expression values)
    {
        return Quotients.In(values, _quotients);
    }

    private static IEnumerable<ParameterExpression> Parameters(Expression argument)
    {
        return Lambda(argument)?.Parameters ?? Enumerable.Empty<ParameterExpression>();
    }

    private static LambdaExpression? Lambda(Expression argument)
    {
        return argument is UnaryExpression { NodeType: ExpressionType.Quote } quote
            ? quote.Operand as LambdaExpression
            : argument as LambdaExpression;
    }

    private static bool IsStatistic(MethodCallExpression node)
    {
        return node.Method.DeclaringType == typeof(PureQLAggregates)
            && All.ContainsKey(node.Method.Name);
    }

    private Expression Quotient(Func<Moments, Expression> statistic, Expression values)
    {
        Type element = values
            .Type.GetInterfaces()
            .Append(values.Type)
            .Single(type =>
                type.IsGenericType
                && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)
            )
            .GetGenericArguments()[0];

        if (!values.Type.IsAssignableTo(typeof(IQueryable)))
        {
            IReadOnlyList<Expression> sums = Moments.Sums(values, element);

            return statistic(
                Moments.Of(
                    _named?.Holds(values) == true ? [.. sums.Select(_named.Name)] : sums
                )
            );
        }

        ParameterExpression all = Expression.Parameter(
            typeof(IGrouping<,>).MakeGenericType(typeof(int), element),
            "all"
        );
        Expression groups = Call(
            nameof(Queryable.GroupBy),
            values,
            Expression.Lambda(One, Expression.Parameter(element, "value"))
        );
        Named one = new([all]);
        Expression quotient = statistic(
            Moments.Of([.. Moments.Sums(all, element).Select(one.Name)])
        );
        (LambdaExpression named, IReadOnlyList<LambdaExpression> readings) = one.Split([
            quotient,
        ])!.Value;

        return Expression.Call(
            typeof(Queryable),
            nameof(Queryable.FirstOrDefault),
            [typeof(decimal?)],
            Call(
                nameof(Queryable.Select),
                Call(nameof(Queryable.Select), groups, named),
                readings[0]
            )
        );
    }

    // A query operator with a lambda of the element of the rows, and what it
    // takes after it (a comparer).
    private static MethodCallExpression Call(
        string name,
        Expression rows,
        LambdaExpression lambda,
        params Expression[] rest
    )
    {
        Type element = lambda.Parameters[0].Type;

        return Expression.Call(
            typeof(Queryable),
            name,
            name == nameof(Queryable.Where) ? [element] : [element, lambda.ReturnType],
            [rows, Expression.Quote(lambda), .. rest]
        );
    }

    // Whether a tree holds a statistic at all.
    private sealed class Found : ExpressionVisitor
    {
        private bool _found;

        public static bool In(Expression tree)
        {
            Found found = new();
            _ = found.Visit(tree);
            return found._found;
        }

        public override Expression? Visit(Expression? node)
        {
            _found |= node is MethodCallExpression call && IsStatistic(call);
            return _found ? node : base.Visit(node);
        }
    }
}
