using System.Collections;
using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// What may fail (Fallible), evaluated for no row the tree does not evaluate it for.
// PostgreSQL evaluates the conditions of a statement in the order of their cost, those
// of one table before it joins it, joins tables in the order it finds best, computes a
// value a subquery selects where it is read, and the columns of a page before it cuts
// the page. A value that fails for a row the query leaves out would fail the statement:
// - the rows a join or a filter left are a derived table that numbers them (WindowRows)
//   under a condition after another one, also one a count, any or all takes or a join
//   without a key, a condition or a key of a further join, a condition of the keys of
//   their groups and, joined, an aggregate that may fail (18 and before aggregate after
//   the join). No condition moves into such a table, as it would change the numbers,
//   which nothing reads, so PostgreSQL does not compute them;
// - a condition of an outer join, which decides what is matched and not which rows
//   there are, is under a CASE of the keys the join matches: it then reads both
//   sides, so it is evaluated for the pairs joined and not for the rows of a side;
// - the columns of a page are computed over the rows of the page.
// The conditions that cannot fail stay below, where an index serves them. So one that
// may fail is not evaluated for a row a later one drops, for which the interpreter
// fails (README, Known gaps).
internal sealed class Fences : ExpressionVisitor
{
    private Fences() { }

    public static Expression Placed(Expression tree)
    {
        return new Fences().Visit(tree);
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        if (node.Method.DeclaringType != typeof(Queryable))
        {
            return base.VisitMethodCall(node);
        }

        if ((Page(node) ?? Paired(node)) is Expression moved)
        {
            return Visit(moved);
        }

        Expression visited = base.VisitMethodCall(Joined(Sided(Matched(node))));

        return visited is not MethodCallExpression { Arguments.Count: > 1 } read ? visited
            : read.Method.Name == nameof(Queryable.Contains)
            && IsComputed(read.Arguments[0])
                ? read.Update(null, [Held(read.Arguments[0]), read.Arguments[1]])
            : Lambda(read.Arguments[1])
                is not { Parameters: [ParameterExpression row] } lambda
                ? read
            : IsGroup(row.Type) ? Grouped(read, lambda)
            : read.Method.Name == nameof(Queryable.Where) ? Filtered(read, lambda)
            : Tested(read, lambda);
    }

    // rows.Select(f).Skip(a).Take(b) as rows.Skip(a).Take(b).Select(f), over a
    // derived table of the page: a condition, true, keeps f out of it.
    private static Expression? Page(MethodCallExpression node)
    {
        Stack<MethodCallExpression> cuts = [];
        Expression rows = node;

        while (rows is MethodCallExpression cut && IsCut(cut))
        {
            cuts.Push(cut);
            rows = cut.Arguments[0];
        }

        MethodCallExpression? distinct = rows
            is MethodCallExpression { Method.Name: nameof(Queryable.DistinctBy) } by
            ? by
            : null;
        rows = distinct?.Arguments[0] ?? rows;

        if (
            cuts.Count == 0
            || rows
                is not MethodCallExpression
                {
                    Method.Name: nameof(Queryable.Select)
                } select
            || Lambda(select.Arguments[1])
                is not { Parameters: [ParameterExpression row] } f
            || !IsFallible(f.Body)
        )
        {
            return null;
        }

        if (distinct is not null)
        {
            return IsSequence(row.Type)
                ? null
                : Distinct(select.Arguments[0], distinct, cuts, f);
        }

        if (!IsSequence(row.Type))
        {
            return Paged(select.Arguments[0], cuts, f);
        }

        // Of groups, what the columns read of each is computed below the page.
        Named named = new([row]);

        return
            IsGroup(row.Type)
            && named.Split([f.Body])
                is (LambdaExpression values, [LambdaExpression reading])
            && !named.IsEmpty
            && IsFallible(reading.Body)
            ? Paged(
                Expression.Call(
                    typeof(Queryable),
                    nameof(Queryable.Select),
                    [row.Type, values.ReturnType],
                    select.Arguments[0],
                    Quoted(values)
                ),
                cuts,
                reading
            )
            : null;
    }

    // The rows distinct by columns that cannot fail, and then the columns of the page.
    private static Expression? Distinct(
        Expression rows,
        MethodCallExpression distinct,
        IEnumerable<MethodCallExpression> cuts,
        LambdaExpression columns
    )
    {
        LambdaExpression by = Lambda(distinct.Arguments[1])!;
        Expression key = Tuples.Read(Shape.Of(by, columns.Body));

        return IsFallible(key)
            ? null
            : Paged(
                Expression.Call(
                    typeof(Queryable),
                    nameof(Queryable.DistinctBy),
                    [columns.Parameters[0].Type, key.Type],
                    rows,
                    Quoted(Expression.Lambda(key, columns.Parameters))
                ),
                cuts,
                columns
            );
    }

    private static MethodCallExpression Paged(
        Expression rows,
        IEnumerable<MethodCallExpression> cuts,
        LambdaExpression columns
    )
    {
        Type row = columns.Parameters[0].Type;
        Expression page = cuts.Aggregate(
            rows,
            (source, cut) =>
                Expression.Call(
                    typeof(Queryable),
                    cut.Method.Name,
                    [row],
                    source,
                    cut.Arguments[1]
                )
        );

        return Expression.Call(
            typeof(Queryable),
            nameof(Queryable.Select),
            [row, columns.ReturnType],
            Where(page, All(row)),
            Quoted(columns)
        );
    }

    // A join of rows that another join left, by a key that may fail: PostgreSQL joins
    // in the order it finds best, so those rows are a derived table. So are the rows
    // a value that may fail is selected of, which the key may be.
    private static MethodCallExpression Joined(MethodCallExpression node)
    {
        if (!IsJoin(node))
        {
            return node;
        }

        bool keyed = node.Method.Name != nameof(Queryable.SelectMany);

        return node.Update(
            null,
            [
                .. node.Arguments.Select(
                    (argument, index) =>
                        index <= (keyed ? 1 : 0)
                        && IsJoined(argument)
                        && (
                            IsComputed(argument)
                            || (
                                keyed
                                && IsFallible(Lambda(node.Arguments[index + 2])!.Body)
                            )
                        )
                            ? Held(argument)
                            : argument
                ),
            ]
        );
    }

    // An inner join without a key, whose condition is evaluated for some pairs, as
    // all the pairs and then the condition: left.SelectMany(l => rows.Where(r => c),
    // (l, r) => (l, r)) is left.SelectMany(l => rows, (l, r) => (l, r)).Where(pair => c).
    private static Expression? Paired(MethodCallExpression node)
    {
        if (
            Conditioned(node) is not MethodCallExpression filter
            || Lambda(filter.Arguments[1]) is not LambdaExpression condition
            || (
                !IsGuarded(condition)
                && !(
                    IsFallible(condition.Body)
                    && (IsJoined(node.Arguments[0]) || IsJoined(filter.Arguments[0]))
                )
            )
            || Lambda(node.Arguments[2])
                is not { Body: NewExpression { Arguments: [var first, var second] } } pair
            || first != pair.Parameters[0]
            || second != pair.Parameters[1]
        )
        {
            return null;
        }

        LambdaExpression collection = Lambda(node.Arguments[1])!;
        ParameterExpression row = Expression.Parameter(pair.ReturnType, "row");

        return Where(
            node.Update(
                null,
                [
                    node.Arguments[0],
                    Expression.Quote(
                        Expression.Lambda(
                            collection.Type,
                            filter.Arguments[0],
                            collection.Parameters
                        )
                    ),
                    node.Arguments[2],
                ]
            ),
            Expression.Lambda(
                new Named.Replaced(
                    new Dictionary<ParameterExpression, Expression>
                    {
                        [collection.Parameters[0]] = Expression.Field(row, "Item1"),
                        [condition.Parameters[0]] = Expression.Field(row, "Item2"),
                    }
                ).Visit(condition.Body),
                row
            )
        );
    }

    // An inner join without a key, by a condition that may fail: PostgreSQL evaluates
    // one that reads one side beside the conditions of its rows, so a side a filter
    // left is a derived table. The pairs are not one: the condition would be evaluated
    // for each of them, and not once for a row of the side it reads.
    private static MethodCallExpression Sided(MethodCallExpression node)
    {
        if (
            Conditioned(node) is not MethodCallExpression filter
            || !IsFallible(Lambda(filter.Arguments[1])!.Body)
            || IsSequence(Element(node.Arguments[0]))
        )
        {
            return node;
        }

        LambdaExpression collection = Lambda(node.Arguments[1])!;

        return node.Update(
            null,
            [
                Held(node.Arguments[0]),
                Expression.Quote(
                    Expression.Lambda(
                        collection.Type,
                        filter.Update(
                            null,
                            [Held(filter.Arguments[0]), filter.Arguments[1]]
                        ),
                        collection.Parameters
                    )
                ),
                node.Arguments[2],
            ]
        );
    }

    // The rows and the condition of an inner join without a key, rows.Where(r => c) of
    // left.SelectMany(l => rows.Where(r => c), ...), where c reads the left side.
    private static MethodCallExpression? Conditioned(MethodCallExpression node)
    {
        return
            node.Method.Name == nameof(Queryable.SelectMany)
            && node.Arguments.Count == 3
            && Lambda(node.Arguments[1])?.Body
                is MethodCallExpression { Method.Name: nameof(Queryable.Where) } filter
            && filter.Method.DeclaringType == typeof(Queryable)
            && !Closed.Is(filter)
            ? filter
            : null;
    }

    // What reads the groups of a GroupJoin, with the conditions of their rows under
    // the keys that joined them.
    private static MethodCallExpression Matched(MethodCallExpression node)
    {
        return
            node.Arguments.Count > 1
            && node.Arguments[0]
                is MethodCallExpression { Method.Name: nameof(Queryable.GroupJoin) } join
            && Lambda(node.Arguments[1])
                is { Parameters: [ParameterExpression match] } read
            ? node.Update(
                null,
                [
                    join,
                    Quoted((LambdaExpression)new Matches(match, join).Visit(read)),
                    .. node.Arguments.Skip(2),
                ]
            )
            : node;
    }

    // What reads groups. PostgreSQL filters the rows and not the groups by a condition
    // of the keys alone, and may aggregate the rows of one table before it joins them.
    private static MethodCallExpression Grouped(
        MethodCallExpression node,
        LambdaExpression lambda
    )
    {
        bool filters = node.Method.Name == nameof(Queryable.Where);
        IReadOnlyList<Expression> all = filters
            ? [.. Conjuncts(lambda.Body)]
            : [lambda.Body];

        return node.Update(
            null,
            [
                Grouping(
                    node.Arguments[0],
                    all.Any(IsFallible),
                    filters && all.Any(part => !Aggregated.In(part, lambda.Parameters[0]))
                ),
                filters
                    ? Quoted(Expression.Lambda(InTurn(all), lambda.Parameters))
                    : node.Arguments[1],
                .. node.Arguments.Skip(2),
            ]
        );
    }

    // The groups, those of rows in a derived table where a value that may fail is read
    // of rows a join left, or by a condition of the keys of those a filter left.
    private static Expression Grouping(Expression groups, bool fallible, bool ofKeys)
    {
        if (groups is not MethodCallExpression { Arguments.Count: > 1 } call)
        {
            return groups;
        }

        if (call.Method.Name != nameof(Queryable.GroupBy))
        {
            return IsGroup(Element(groups))
                ? call.Update(
                    null,
                    [
                        Grouping(call.Arguments[0], fallible, ofKeys),
                        .. call.Arguments.Skip(1),
                    ]
                )
                : groups;
        }

        Expression rows = call.Arguments[0];

        return
            (fallible && IsJoined(rows))
            || (
                ofKeys
                && !IsWhole(rows)
                && (
                    fallible
                    || IsFallible(Lambda(call.Arguments[1])!.Body)
                    || IsComputed(rows)
                )
            )
            ? call.Update(null, [Held(rows), .. call.Arguments.Skip(1)])
            : groups;
    }

    private static Expression Filtered(MethodCallExpression node, LambdaExpression lambda)
    {
        Expression rows = node.Arguments[0];
        IReadOnlyList<Expression> all = [.. Conjuncts(lambda.Body)];
        IReadOnlyList<Expression> failing = [.. all.Where(IsFallible)];
        ParameterExpression row = lambda.Parameters[0];

        if (failing.Count == 0)
        {
            return IsComputed(rows)
                ? node.Update(null, [Held(rows), Quoted(lambda)])
                : node;
        }

        if (IsSequence(row.Type) || !Closed.Is(node))
        {
            return Where(
                IsComputed(rows) ? Held(rows) : rows,
                Expression.Lambda(InTurn(all), row)
            );
        }

        IReadOnlyList<Expression> safe = [.. all.Except(failing)];

        return IsGuarded(lambda) || !IsWhole(rows)
                ? Apart(
                    safe.Count == 0
                        ? rows
                        : Where(
                            rows,
                            Expression.Lambda(safe.Aggregate(Expression.AndAlso), row)
                        ),
                    Expression.Lambda(InTurn(failing), row)
                )
            : failing.Count == 1 ? node
            : Where(
                rows,
                Expression.Lambda(
                    safe.Aggregate(InTurn(failing), Expression.AndAlso),
                    row
                )
            );
    }

    // A count of the rows of a condition, or whether there is one, is that of the rows
    // filtered by it; whether it is true for all of them reads those in a derived table.
    // PostgreSQL has the condition beside those of the rows.
    private static Expression Tested(MethodCallExpression node, LambdaExpression lambda)
    {
        Expression rows = node.Arguments[0];
        ParameterExpression row = lambda.Parameters[0];

        if (IsSequence(row.Type) || !Closed.Is(node))
        {
            return node;
        }

        if (node.Method.Name == nameof(Queryable.All))
        {
            return IsFallible(lambda.Body) || IsComputed(rows)
                ? node.Update(null, [Held(rows), node.Arguments[1]])
                : node;
        }

        if (
            node.Method.Name
            is not (
                nameof(Queryable.Any)
                or nameof(Queryable.Count)
                or nameof(Queryable.LongCount)
            )
        )
        {
            return node;
        }

        MethodCallExpression filter = Where(rows, lambda);
        Expression filtered = Filtered(filter, lambda);

        return filtered == filter
            ? node
            : Expression.Call(typeof(Queryable), node.Method.Name, [row.Type], filtered);
    }

    // Whether rows are values that may fail, of rows a join or a filter left:
    // PostgreSQL computes such a value where it is read.
    private static bool IsComputed(Expression rows)
    {
        return rows
                is MethodCallExpression { Method.Name: nameof(Queryable.Select) } select
            && Lambda(select.Arguments[1])
                is { Parameters: [ParameterExpression row] } value
            && !IsSequence(row.Type)
            && !IsWhole(select.Arguments[0])
            && (IsFallible(value.Body) || IsComputed(select.Arguments[0]));
    }

    // The rows in a derived table, or the values that may fail of such rows.
    private static Expression Held(Expression rows)
    {
        return IsComputed(rows)
                ? ((MethodCallExpression)rows).Update(
                    null,
                    [
                        Held(((MethodCallExpression)rows).Arguments[0]),
                        ((MethodCallExpression)rows).Arguments[1],
                    ]
                )
            : IsWhole(rows) ? rows
            : Apart(rows, All(Element(rows)));
    }

    // Whether a condition that may fail comes after one that cannot.
    private static bool IsGuarded(LambdaExpression condition)
    {
        return Conjuncts(condition.Body)
            .Select(IsFallible)
            .SkipWhile(fallible => fallible)
            .Any(fallible => fallible);
    }

    // The rows in a derived table no condition moves into, and those of a condition.
    private static Expression Apart(Expression rows, LambdaExpression condition)
    {
        return WindowRows
            .Of(rows)
            .Computing(Expression.Parameter(Element(rows), "row"), [])
            .Where(condition);
    }

    // Whether PostgreSQL has every row of the rows, or no way to move a condition over
    // them to where it has others: nothing joins or filters them but below a page, a
    // window over all of them or a recursion.
    private static bool IsWhole(Expression rows)
    {
        return rows is not MethodCallExpression call
            || IsCut(call)
            || call.Method.DeclaringType == typeof(PostgreSqlRecursion)
            || (
                call.Method.Name == nameof(PostgreSqlWindows.Over)
                && call.Arguments[1] is ConstantExpression
            )
            || (
                !IsJoin(call)
                && (call.Method.Name != nameof(Queryable.Where) || IsAll(call))
                && call.Arguments.Where(IsQuery).All(IsWhole)
            );
    }

    // Whether a join left the rows, which PostgreSQL may join in another order.
    private static bool IsJoined(Expression rows)
    {
        return !IsWhole(rows)
            && rows is MethodCallExpression call
            && (IsJoin(call) || call.Arguments.Where(IsQuery).Any(IsJoined));
    }

    private static bool IsJoin(MethodCallExpression call)
    {
        return call.Method.DeclaringType == typeof(Queryable)
            && (
                call.Method.Name is nameof(Queryable.Join) or nameof(Queryable.GroupJoin)
                || (
                    call.Method.Name == nameof(Queryable.SelectMany)
                    && call.Arguments.Count == 3
                )
            );
    }

    private static LambdaExpression All(Type row)
    {
        return Expression.Lambda(
            Expression.Constant(true),
            Expression.Parameter(row, "row")
        );
    }

    private static bool IsAll(MethodCallExpression filter)
    {
        return Lambda(filter.Arguments[1])?.Body is ConstantExpression { Value: true };
    }

    // The conditions, each evaluated only where those before it are true.
    private static Expression InTurn(IEnumerable<Expression> conditions)
    {
        return conditions.Aggregate(Fallible.Both);
    }

    private static IEnumerable<Expression> Conjuncts(Expression condition)
    {
        return condition is BinaryExpression { NodeType: ExpressionType.AndAlso } both
            ? Conjuncts(both.Left).Concat(Conjuncts(both.Right))
            : [condition];
    }

    // Whether a value may fail for a row; a query it reads that is the same for every
    // row is computed once.
    private static bool IsFallible(Expression value)
    {
        return Fallible.Is(new Queries().Visit(value));
    }

    private static MethodCallExpression Where(Expression rows, LambdaExpression condition)
    {
        return Expression.Call(
            typeof(Queryable),
            nameof(Queryable.Where),
            [condition.Parameters[0].Type],
            rows,
            Expression.Quote(condition)
        );
    }

    private static bool IsCut(MethodCallExpression call)
    {
        return call.Method.DeclaringType == typeof(Queryable)
            && call.Method.Name is nameof(Queryable.Skip) or nameof(Queryable.Take);
    }

    // Whether an element is of many rows: a group, or a row and those joined to it.
    private static bool IsSequence(Type element)
    {
        return (element != typeof(string) && element.IsAssignableTo(typeof(IEnumerable)))
            || (Tuples.Is(element) && element.GetGenericArguments().Any(IsSequence));
    }

    private static bool IsGroup(Type element)
    {
        return element.IsGenericType
            && element.GetGenericTypeDefinition() == typeof(IGrouping<,>);
    }

    private static bool IsQuery(Expression argument)
    {
        return argument.Type.IsAssignableTo(typeof(IQueryable));
    }

    private static Type Element(Expression rows)
    {
        return rows.Type.GetGenericArguments()[0];
    }

    private static UnaryExpression Quoted(LambdaExpression lambda)
    {
        return Expression.Quote(lambda);
    }

    private static LambdaExpression? Lambda(Expression argument)
    {
        return argument is UnaryExpression { NodeType: ExpressionType.Quote } quote
            ? quote.Operand as LambdaExpression
            : argument as LambdaExpression;
    }

    // An expression without the queries that read none of its rows.
    private sealed class Queries : ExpressionVisitor
    {
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            return node.Method.DeclaringType == typeof(Queryable) && Closed.Is(node)
                ? Expression.Default(node.Type)
                : base.VisitMethodCall(node);
        }
    }

    // Whether an expression reads more of a group than its key.
    private sealed class Aggregated(ParameterExpression group) : ExpressionVisitor
    {
        private bool _found;

        public static bool In(Expression value, ParameterExpression group)
        {
            Aggregated aggregated = new(group);
            _ = aggregated.Visit(value);
            return aggregated._found;
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            return node.Expression == group ? node : base.VisitMember(node);
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            _found |= node == group;
            return node;
        }
    }

    // The conditions of the rows a GroupJoin matched to one.
    private sealed class Matches(ParameterExpression match, MethodCallExpression join)
        : ExpressionVisitor
    {
        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (
                node.Method.DeclaringType != typeof(Enumerable)
                || node.Method.Name != nameof(Enumerable.Where)
                || node.Arguments
                    is not [
                        MemberExpression { Member.Name: "Item2" } rows,
                        LambdaExpression condition,
                    ]
                || rows.Expression != match
                || !IsFallible(condition.Body)
            )
            {
                return base.VisitMethodCall(node);
            }

            ParameterExpression row = condition.Parameters[0];
            Expression left = Shape.Of(
                Lambda(join.Arguments[2])!,
                Expression.Field(match, "Item1")
            );
            Expression right = Shape.Of(Lambda(join.Arguments[3])!, row);

            return node.Update(
                null,
                [
                    rows,
                    Expression.Lambda(
                        InTurn([
                            .. Tuples
                                .Values(left)
                                .Zip(Tuples.Values(right), Expression.Equal),
                            .. Conjuncts(condition.Body),
                        ]),
                        row
                    ),
                ]
            );
        }
    }
}
