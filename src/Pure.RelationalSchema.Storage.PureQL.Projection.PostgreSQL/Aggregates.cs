using System.Linq.Expressions;
using System.Reflection;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The aggregates of a tree, written so that PostgreSQL computes what may
// fail only where the specification evaluates it. The specification
// evaluates lazily (if only the branch it takes, coalesce, and and or up to
// the operand that decides them), and first and last read their selector in
// the row they take only. PostgreSQL computes every aggregate of a group,
// and an aggregate over all rows, before a CASE around it reads it, with
// what it aggregates for every row, and computes the selector of first and
// last for every row it sorts.
//
// So where an aggregate whose lambdas may fail (Fallible) is read in a part
// of a lambda not every group or row evaluates, and that lambda does not
// compute the same aggregate (Same) where every group or row evaluates it,
// in a condition or a lifted operation's check:
//
// - an aggregate over a group sees only the rows of the groups that evaluate
//   it: the conditions under which it is read become its rows' condition,
//   group.Where(row => conditions), FILTER in SQL, where PostgreSQL computes
//   nothing else for a row. A group either evaluates the aggregate, and
//   every row passes, or does not, and the aggregate is not read. So the
//   conditions must be values of the group (its key), not of its rows (an
//   aggregate), and unable to fail;
// - otherwise (an aggregate over all rows, a condition that reads an
//   aggregate) the aggregate is kept: a marker no provider knows (Kept), so
//   the provider refuses the tree, and the projection runs it in memory.
//
// first and last of a selector that may fail take every value it reads in
// the row they take, by first and last of the same rows, and compute it once
// from those values, f(rows.First().a, rows.First().b), or the default where
// the rows may be none; one whose selector reads a query is kept.
//
// A subquery an operand is in (Contains) runs once, before the query,
// whatever reads it (specification, Evaluation). A window is left as it is
// by WindowFunctions under the same rule.
internal sealed class Aggregates : ExpressionVisitor
{
    private static readonly MethodInfo Where = typeof(Enumerable)
        .GetMethods()
        .Single(method =>
            method.Name == nameof(Enumerable.Where)
            && method.GetParameters()[1].ParameterType.GetGenericArguments().Length == 2
        );

    private static readonly MethodInfo KeptMethod = typeof(Aggregates).GetMethod(
        nameof(Kept),
        BindingFlags.NonPublic | BindingFlags.Static,
        [Type.MakeGenericMethodParameter(0)]
    )!;

    // The conditions under which the part being visited is evaluated, in
    // the innermost lambda.
    private List<Expression> _conditions = [];

    // The aggregates the innermost lambda computes wherever PostgreSQL does.
    private IReadOnlyList<Expression> _evaluated = [];

    private Aggregates() { }

    public static Expression Evaluated(Expression tree)
    {
        return new Aggregates().Visit(tree);
    }

    protected override Expression VisitLambda<T>(Expression<T> node)
    {
        List<Expression> conditions = _conditions;
        IReadOnlyList<Expression> evaluated = _evaluated;

        _conditions = [];
        _evaluated = Eager.In(node.Body);
        Expression visited = base.VisitLambda(node);
        _conditions = conditions;
        _evaluated = evaluated;
        return visited;
    }

    protected override Expression VisitConditional(ConditionalExpression node)
    {
        Expression test = IsLifted(node) ? Checked(node.Test) : Visit(node.Test);

        return node.Update(
            test,
            Under(test, node.IfTrue),
            Under(Expression.Not(test), node.IfFalse)
        );
    }

    protected override Expression VisitBinary(BinaryExpression node)
    {
        if (
            node.NodeType
            is not (
                ExpressionType.AndAlso
                or ExpressionType.OrElse
                or ExpressionType.Coalesce
            )
        )
        {
            return base.VisitBinary(node);
        }

        // The right operand is evaluated where the left is null or decides
        // nothing: and goes on unless the left is false, or unless it is
        // true, coalesce where it is null.
        Expression left = Visit(node.Left);
        Expression condition =
            node.NodeType == ExpressionType.Coalesce
                ? Expression.Equal(left, Expression.Constant(null, left.Type))
                : Expression.NotEqual(
                    left,
                    Expression.Constant(node.NodeType == ExpressionType.OrElse, left.Type)
                );

        return node.Update(left, node.Conversion, Under(condition, node.Right));
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        if (!IsRows(node))
        {
            return IsKept(node) ? node : base.VisitMethodCall(node);
        }

        LambdaExpression? selector = First(node);

        return selector is null || !Fallible.Is(selector.Body) ? Rows(node)
            : Queries.In(selector.Body) ? Marked(node)
            : Taken(selector, (MethodCallExpression)node.Arguments[0]);
    }

    // The rows an aggregate reads, guarded where it is read under conditions
    // and may fail, or kept; its operands are computed where it is, and
    // guarded no more.
    private Expression Rows(MethodCallExpression node)
    {
        if (
            _conditions.Count > 0
            && node.Method.Name != nameof(Queryable.Contains)
            && Fallible.Is(node)
            && !_evaluated.Any(evaluated => Same.Is(evaluated, node))
        )
        {
            if (!IsGuarded(node))
            {
                return Marked(node);
            }

            node = (MethodCallExpression)Filtered(node, (ParameterExpression)Root(node));
        }

        List<Expression> conditions = _conditions;
        _conditions = [];
        Expression visited = base.VisitMethodCall(node);
        _conditions = conditions;
        return visited;
    }

    // The checks of a lifted operation, each visited as it is evaluated.
    private Expression Checked(Expression test)
    {
        return test is BinaryExpression { NodeType: ExpressionType.OrElse } checks
            ? checks.Update(Checked(checks.Left), null, Checked(checks.Right))
            : Visit(test);
    }

    private Expression Under(Expression condition, Expression node)
    {
        _conditions.Add(condition);
        Expression visited = Visit(node);
        _conditions.RemoveAt(_conditions.Count - 1);
        return visited;
    }

    // Whether the aggregate can be read over the rows of its group the
    // conditions keep: they are values of the group, which PostgreSQL computes
    // for each of its rows and which cannot fail.
    private bool IsGuarded(MethodCallExpression node)
    {
        return Root(node) is ParameterExpression group
            && IsGroup(group.Type)
            && !_conditions.Any(condition =>
                Queries.In(condition) || Fallible.Is(condition)
            );
    }

    // A value PostgreSQL would not compute as the specification does: an
    // aggregate it computes where the specification does not, or arithmetic of
    // more digits than a decimal is read with (Decimals). No provider runs the
    // marker, so the provider refuses the tree and the projection runs its own
    // in memory.
    internal static T Kept<T>(T value)
    {
        throw new NotSupportedException(
            "PostgreSQL computes an aggregate, and the selector of first and last, "
                + "for every group or row, also where the query does not read it, "
                + $"and decimals of more than 28 digits: {value}."
        );
    }

    public static MethodCallExpression Marked(Expression node)
    {
        return Expression.Call(KeptMethod.MakeGenericMethod(node.Type), node);
    }

    public static bool IsKept(MethodCallExpression node)
    {
        return node.Method.IsGenericMethod
            && node.Method.GetGenericMethodDefinition() == KeptMethod;
    }

    // The chain of operators with the group's rows filtered by the conditions
    // at its root.
    private Expression Filtered(Expression node, ParameterExpression group)
    {
        if (node == group)
        {
            Type element = Element(group.Type);

            return Expression.Call(
                Where.MakeGenericMethod(element),
                group,
                Expression.Lambda(
                    _conditions.Aggregate(Expression.AndAlso),
                    Expression.Parameter(element, "row")
                )
            );
        }

        MethodCallExpression call = (MethodCallExpression)node;
        return call.Update(
            call.Object,
            [Filtered(call.Arguments[0], group), .. call.Arguments.Skip(1)]
        );
    }

    // first or last, rows.Select(row => f(row.a, row.b)).FirstOrDefault(), as
    // f(rows.Select(row => row.a).FirstOrDefault(), ...): the largest parts of
    // the selector that read the row and cannot fail, each read in the row
    // taken. Where the rows may be none (filtered, or a subquery), it is the
    // default then, as first and last are.
    private Expression Taken(LambdaExpression selector, MethodCallExpression select)
    {
        Expression rows = Rows((MethodCallExpression)select.Arguments[0]);
        Expression value = new Values(selector.Parameters[0], rows, select.Method).Visit(
            selector.Body
        )!;
        Expression unsorted = Unsorted(rows);

        return unsorted is ParameterExpression group && IsGroup(group.Type)
            ? value
            : Expression.Condition(
                Expression.Call(
                    Method(
                        select.Method.DeclaringType!,
                        nameof(Enumerable.Any),
                        Element(unsorted.Type)
                    ),
                    unsorted
                ),
                value,
                Expression.Default(value.Type)
            );
    }

    // A lifted operation as the interpreter writes it, x == null || y == null
    // ? null : f(x.Value, y.Value): the specification evaluates every operand
    // of an operation, so the checks are not conditions of each other.
    public static bool IsLifted(ConditionalExpression node)
    {
        return node.IfTrue is ConstantExpression { Value: null } && IsCheck(node.Test);
    }

    private static bool IsCheck(Expression test)
    {
        return test switch
        {
            BinaryExpression { NodeType: ExpressionType.OrElse } checks => IsCheck(
                checks.Left
            ) && IsCheck(checks.Right),
            BinaryExpression
            {
                NodeType: ExpressionType.Equal,
                Right: ConstantExpression { Value: null },
            } => true,
            _ => false,
        };
    }

    // The selector of FirstOrDefault over Select of sorted rows, or null:
    // without an order, the first of the rows read for one value need not be
    // the first read for another.
    private static LambdaExpression? First(MethodCallExpression node)
    {
        return
            node.Method.Name == nameof(Enumerable.FirstOrDefault)
            && node.Arguments.Count == 1
            && node.Arguments[0] is MethodCallExpression select
            && select.Method.Name == nameof(Enumerable.Select)
            && select.Arguments.Count == 2
            && Unsorted(select.Arguments[0]) != select.Arguments[0]
            && Lambda(select.Arguments[1]) is { Parameters.Count: 1 } selector
            ? selector
            : null;
    }

    // The rows before the order they are sorted in.
    private static Expression Unsorted(Expression rows)
    {
        return
            rows is MethodCallExpression call
            && IsOperator(call.Method)
            && (
                call.Method.Name.StartsWith("OrderBy", StringComparison.Ordinal)
                || call.Method.Name.StartsWith("ThenBy", StringComparison.Ordinal)
            )
            ? Unsorted(call.Arguments[0])
            : rows;
    }

    // An operator over the rows of a group or of a subquery, not over the
    // values of a list or the rows of a window.
    private static bool IsRows(Expression node)
    {
        return node is MethodCallExpression call
            && IsOperator(call.Method)
            && (
                call.Method.DeclaringType == typeof(Queryable)
                || (Root(call) is ParameterExpression group && IsGroup(group.Type))
            );
    }

    private static Expression Root(Expression node)
    {
        return node is MethodCallExpression call && IsOperator(call.Method)
            ? Root(call.Arguments[0])
            : node;
    }

    private static bool IsGroup(Type type)
    {
        return type.IsGenericType
            && type.GetGenericTypeDefinition() == typeof(IGrouping<,>);
    }

    private static bool IsOperator(MethodInfo method)
    {
        return method.DeclaringType == typeof(Enumerable)
            || method.DeclaringType == typeof(Queryable);
    }

    // The element of a sequence, or the type itself.
    private static Type Element(Type sequence)
    {
        return sequence
                .GetInterfaces()
                .Append(sequence)
                .FirstOrDefault(type =>
                    type.IsGenericType
                    && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)
                )
                ?.GetGenericArguments()[0]
            ?? sequence;
    }

    // An operator of one sequence and no other argument: Any, FirstOrDefault.
    private static MethodInfo Method(Type owner, string name, Type element)
    {
        return owner
            .GetMethods()
            .Single(method => method.Name == name && method.GetParameters().Length == 1)
            .MakeGenericMethod(element);
    }

    private static LambdaExpression? Lambda(Expression node)
    {
        return node switch
        {
            UnaryExpression { NodeType: ExpressionType.Quote } quote => Lambda(
                quote.Operand
            ),
            LambdaExpression lambda => lambda,
            _ => null,
        };
    }

    // The aggregates an expression computes wherever it is computed: those
    // outside the parts of a condition, and of a lambda.
    private sealed class Eager : ExpressionVisitor
    {
        private readonly List<Expression> _found = [];

        public static IReadOnlyList<Expression> In(Expression node)
        {
            Eager eager = new();
            _ = eager.Visit(node);
            return eager._found;
        }

        protected override Expression VisitConditional(ConditionalExpression node)
        {
            _ = IsLifted(node) ? Checks(node.Test) : Visit(node.Test);
            return node;
        }

        // Every check of a lifted operation is evaluated.
        private Expression Checks(Expression test)
        {
            if (test is BinaryExpression { NodeType: ExpressionType.OrElse } checks)
            {
                _ = Checks(checks.Left);
                _ = Checks(checks.Right);
                return test;
            }

            return Visit(test);
        }

        protected override Expression VisitBinary(BinaryExpression node)
        {
            if (
                node.NodeType
                is ExpressionType.AndAlso
                    or ExpressionType.OrElse
                    or ExpressionType.Coalesce
            )
            {
                _ = Visit(node.Left);
                return node;
            }

            return base.VisitBinary(node);
        }

        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            return node;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (IsRows(node))
            {
                _found.Add(node);
                return node;
            }

            return base.VisitMethodCall(node);
        }
    }

    // Whether an expression holds a query: an operator of LINQ (an aggregate
    // of the group's rows, a subquery) or a lambda.
    private sealed class Queries : ExpressionVisitor
    {
        private bool _found;

        public static bool In(Expression node)
        {
            Queries queries = new();
            _ = queries.Visit(node);
            return queries._found;
        }

        public override Expression? Visit(Expression? node)
        {
            _found |=
                node is LambdaExpression
                || (node is MethodCallExpression call && IsOperator(call.Method));
            return _found ? node : base.Visit(node);
        }
    }

    // The largest parts of a selector that read the row and cannot fail, each
    // as its value in the first of the rows.
    private sealed class Values(
        ParameterExpression row,
        Expression rows,
        MethodInfo select
    ) : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node)
        {
            return node is null || !Reading.Of(node, row) ? node
                : Fallible.Is(node) ? base.Visit(node)
                : First(node);
        }

        private MethodCallExpression First(Expression value)
        {
            LambdaExpression selector = Expression.Lambda(value, row);
            Type owner = select.DeclaringType!;

            return Expression.Call(
                Method(owner, nameof(Enumerable.FirstOrDefault), value.Type),
                Expression.Call(
                    select
                        .GetGenericMethodDefinition()
                        .MakeGenericMethod(row.Type, value.Type),
                    rows,
                    owner == typeof(Queryable) ? Expression.Quote(selector) : selector
                )
            );
        }
    }

    // Whether an expression reads a parameter.
    private sealed class Reading(ParameterExpression parameter) : ExpressionVisitor
    {
        private bool _found;

        public static bool Of(Expression node, ParameterExpression parameter)
        {
            Reading reading = new(parameter);
            _ = reading.Visit(node);
            return reading._found;
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            _found |= node == parameter;
            return node;
        }
    }
}
