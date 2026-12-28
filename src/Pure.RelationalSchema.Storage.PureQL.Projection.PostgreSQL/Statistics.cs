using System.Linq.Expressions;
using System.Reflection;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The statistics that are one quotient of exact sums, or the root of one:
// variancePopulation, varianceSample, standardDeviationPopulation,
// standardDeviationSample, covariancePopulation, covarianceSample, correlation,
// regressionSlope, regressionIntercept and regressionRSquared.
// PostgreSQL's own do not compute the specification's value (VAR_POP over
// numeric rounds to about 20 digits, COVAR_* and REGR_* are double
// precision), but its COUNT and its SUM of numerics and of their products
// are exact, and each statistic is one division of two polynomials in them
// (Moments), as the interpreter computes it, which PostgreSqlNumeric rounds
// once, with its root where it has one.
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
// median, the percentiles and mode need the values in their order: they are read by
// position from the sorted values of the same rows (OrderStatistic), over a window
// from an array of its frame (FrameValues).
internal sealed class Statistics : ExpressionVisitor
{
    private static readonly Dictionary<string, Func<Moments, Expression>> All = new()
    {
        [nameof(PureQLAggregates.VariancePopulation)] = Moments.VariancePopulation,
        [nameof(PureQLAggregates.VarianceSample)] = Moments.VarianceSample,
        [nameof(PureQLAggregates.StandardDeviationPopulation)] =
            Moments.StandardDeviationPopulation,
        [nameof(PureQLAggregates.StandardDeviationSample)] =
            Moments.StandardDeviationSample,
        [nameof(PureQLAggregates.CovariancePopulation)] = Moments.CovariancePopulation,
        [nameof(PureQLAggregates.CovarianceSample)] = Moments.CovarianceSample,
        [nameof(PureQLAggregates.Correlation)] = Moments.Correlation,
        [nameof(PureQLAggregates.RegressionSlope)] = Moments.RegressionSlope,
        [nameof(PureQLAggregates.RegressionIntercept)] = Moments.RegressionIntercept,
        [nameof(PureQLAggregates.RegressionRSquared)] = Moments.RegressionRSquared,
    };

    // The selector being written in two, or none.
    private Named? _named;

    // The statistics of the sorted values of the frame that selector reads, where it
    // is that of a window.
    private FrameValues? _frame;

    private static ConstantExpression One { get; } = Expression.Constant(1);

    // Whether the tree adds to dates, so that one may be beyond the calendar.
    private readonly bool _moves;

    private Statistics(bool moves)
    {
        _moves = moves;
    }

    public static Expression Rewritten(Expression tree)
    {
        return Found.In(tree) ? new Statistics(Moved.In(tree)).Visit(tree) : tree;
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        return OrderStatistic.Of(node) is OrderStatistic order
                ? Ordered(node, order, Visit(node.Arguments[0]))
            : IsStatistic(node)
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

        Named? outer = _named;
        FrameValues? around = _frame;
        Named named = new(lambdas[0].Parameters);
        FrameValues? frame = window ? new(named, node, lambdas[0].Parameters) : null;
        _named = named;
        _frame = frame;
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
        _frame = around;

        if (frame?.IsEmpty == false)
        {
            return frame.Rows(Visit(node.Arguments[0]), bodies[0]);
        }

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

        Expression groups = Call(
            nameof(Queryable.Select),
            Visit(steps[0].Arguments[0]),
            values
        );

        if (steps.Zip(lambdas).Any(step => IsFilter(step.First) && Found.In(step.Second)))
        {
            (groups, readings) = Apart(groups, readings);
        }

        return steps
            .Zip(readings)
            .Aggregate(
                groups,
                (rows, step) =>
                    Call(
                        step.First.Method.Name,
                        rows,
                        step.Second,
                        [.. step.First.Arguments.Skip(2)]
                    )
            );
    }

    private static bool IsFilter(MethodCallExpression step)
    {
        return step.Method.Name == nameof(Queryable.Where);
    }

    // The values of groups in a derived table that numbers them, and the lambdas over
    // it: the translator writes a filter of the values of groups as HAVING, with every
    // value where it is read, but not one of values that stand beside a window. A
    // statistic reads its sums and its sorted values dozens of times, and a value
    // computed of the time zone of a row takes 10 KB each time.
    private static (Expression Rows, IReadOnlyList<LambdaExpression> Readings) Apart(
        Expression groups,
        IReadOnlyList<LambdaExpression> readings
    )
    {
        Type type = readings[0].Parameters[0].Type;
        ParameterExpression values = Expression.Parameter(type, "values");
        ParameterExpression window = Expression.Parameter(
            typeof(PostgreSqlWindow<>).MakeGenericType(type),
            "window"
        );
        Expression numbered = Tuples.Of([
            values,
            Expression.Call(
                typeof(PostgreSqlWindows),
                nameof(PostgreSqlWindows.RowNumber),
                [type],
                window
            ),
        ]);
        ParameterExpression held = Expression.Parameter(numbered.Type, "held");
        MethodInfo over = typeof(PostgreSqlWindows)
            .GetMethod(nameof(PostgreSqlWindows.Over))!
            .MakeGenericMethod(type, numbered.Type);

        return (
            Expression.Call(
                over,
                [
                    groups,
                    .. over.GetParameters()[1..^1]
                        .Select(none => Expression.Constant(null, none.ParameterType)),
                    Expression.Quote(Expression.Lambda(numbered, values, window)),
                ]
            ),
            [
                .. readings.Select(reading =>
                    Expression.Lambda(
                        new Named.Replaced(
                            new Dictionary<ParameterExpression, Expression>
                            {
                                [reading.Parameters[0]] = Expression.Field(
                                    held,
                                    nameof(ValueTuple<,>.Item1)
                                ),
                            }
                        ).Visit(reading.Body),
                        held
                    )
                ),
            ]
        );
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

    // A statistic of the sorted values: of all rows, of the frame of a window
    // (FrameValues), or of a group, whose values are read by position, each once. One
    // of a frame that is not written in steps stays as it is.
    private Expression Ordered(
        MethodCallExpression node,
        OrderStatistic statistic,
        Expression rows
    )
    {
        Expression values = _moves ? OrderStatistic.InCalendar(rows) : rows;

        return OrderStatistic.Constant(rows) is Expression constant ? constant
            : values.Type.IsAssignableTo(typeof(IQueryable)) ? statistic.Over(values)
            : _frame is not null && _named?.Holds(values) == true
                ? _frame.Name(statistic, values)
            : Named.IsOfFrame(values)
                ? node.Update(null, [rows, .. node.Arguments.Skip(1)])
            : statistic.Read([
                .. statistic
                    .Values(values)
                    .Select(value =>
                        _named?.Holds(values) == true ? _named.Name(value) : value
                    ),
            ]);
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
            _found |=
                node is MethodCallExpression call
                && (IsStatistic(call) || OrderStatistic.Of(call) is not null);
            return _found ? node : base.Visit(node);
        }
    }

    // Whether a tree adds to a date or a datetime, otherwise than in a function of a
    // time zone, which fails for a result beyond the calendar itself (Zones).
    private sealed class Moved : ExpressionVisitor
    {
        private bool _found;

        public static bool In(Expression tree)
        {
            Moved moved = new();
            _ = moved.Visit(tree);
            return moved._found;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType == typeof(PostgreSqlTimeZone))
            {
                return node;
            }

            _found |=
                node.Method.DeclaringType is Type type
                && (type == typeof(DateOnly) || type == typeof(DateTime))
                && node.Method.Name.StartsWith("Add", StringComparison.Ordinal);
            return base.VisitMethodCall(node);
        }
    }
}
