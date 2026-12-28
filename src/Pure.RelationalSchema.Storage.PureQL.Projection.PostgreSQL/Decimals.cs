using System.Globalization;
using System.Linq.Expressions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// asString of a decimal, rewritten before the rest of the tree, where the
// arithmetic of its operand is still as the interpreter wrote it. A numeric of
// PostgreSQL is not rounded to the 28 digits of the specification, and the
// translator rounds a quotient to the 29 digits a System.Decimal may hold; the
// interpreter rounds a decimal it reads, but not one that is part of a text. So
// the operand is computed again as the specification does, every operation of it
// exactly and rounded once, half away from zero, to the most decimal places
// that fit in 28 digits, and failing from 10^28 on.
//
// That takes the operands of an operation, whose own digits are those of the
// specification where they are read from a stored cell, a text, an integer or a
// constant (Grade follows a column of the row to what computes it in the
// queries below, Origins). A sum, a difference, a product or a sum of rows that
// a query below computed is still exact, and is rounded here. A quotient or an
// average it computed was rounded otherwise, and cannot be rounded again to the
// right digit; a function PostgreSQL computes otherwise has no digits to keep:
// asString of what holds one is left, and the query runs in memory. So is
// asString of arithmetic so deep that its text would repeat a value too often,
// as a rounding reads its value three times, and a quotient its operands more.
//
// Arithmetic over decimals PostgreSQL holds with all of their 28 digits (Widths)
// is computed so also where no text reads it, since it has more digits than a
// decimal is read with; where it cannot be, it is kept.
internal sealed class Decimals : ExpressionVisitor
{
    // How often a value may be repeated: PostgreSQL plans a few hundred of a
    // long operand for seconds, longer than the query takes in memory.
    private const int MaxCopies = 150;

    // The last decimal place of a decimal.
    private const decimal Unit = 0.0000000000000000000000000001m;

    private const string TooLarge = "a decimal of magnitude 10^28 or more";

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private readonly Origins _origins;

    private readonly Widths _widths;

    private readonly Dictionary<Expression, Digits> _grades = [];

    // The arithmetic and the texts written so far, and how often each repeats
    // what it reads.
    private readonly Dictionary<Expression, int> _written = [];

    // The roundings written otherwise than the interpreter wrote them, each with
    // the rounding it was, which a text computes.
    private readonly Dictionary<Expression, Expression> _roundings = [];

    // The aggregates the texts written in the lambda being visited read, which
    // the tree did not hold.
    private List<Expression> _aggregates = [];

    // Whether what is being computed is arithmetic, and no text.
    private bool _fitting;

    private Decimals(Expression tree)
    {
        _origins = Origins.In(tree);
        _widths = new Widths(_origins, tree);
    }

    // How PostgreSQL's value of an expression stands to the specification's: the
    // same, exact and to be rounded once, a statistic or the average of a window,
    // rounded once from values PostgreSQL may hold exactly, or neither.
    // Arithmetic takes the third as it is; a text does not.
    private enum Digits
    {
        Same,
        Exact,
        Given,
        Other,
    }

    // The specification's value of an operand that is not null, and how many
    // times it repeats what it reads.
    private sealed record Computation(Expression Value, int Copies);

    public static Expression Written(Expression tree)
    {
        return new Decimals(tree).Visit(tree);
    }

    protected override Expression VisitLambda<T>(Expression<T> node)
    {
        List<Expression> aggregates = _aggregates;

        _aggregates = [];
        Expression visited = base.VisitLambda(node);
        _aggregates = aggregates;
        return visited;
    }

    // A lifted operation, x == null ? null : f(x.Value): the aggregates f now
    // reads instead of x are read by a check too (none is null where x is not),
    // so PostgreSQL computes them wherever it computes x, and they are no
    // aggregates only some rows evaluate (Aggregates).
    protected override Expression VisitConditional(ConditionalExpression node)
    {
        // A rounding this has limited already.
        if (IsFailure(node.IfFalse))
        {
            return node;
        }

        Expression test = Visit(node.Test);
        Expression first = Visit(node.IfTrue);
        int read = _aggregates.Count;
        Expression second = Visit(node.IfFalse);

        if (Aggregates.IsLifted(node))
        {
            test = _aggregates
                .Skip(read)
                .Aggregate(
                    test,
                    (checks, aggregate) =>
                        Expression.OrElse(
                            checks,
                            Expression.Equal(
                                aggregate,
                                Expression.Constant(null, aggregate.Type)
                            )
                        )
                );
            _aggregates.RemoveRange(read, _aggregates.Count - read);
        }

        return node.Update(test, first, second);
    }

    protected override Expression VisitBinary(BinaryExpression node)
    {
        Expression visited = base.VisitBinary(node);

        return Underlying(node.Type) != typeof(decimal)
            || !IsExact(node.NodeType)
            || Closed.IsFolded(node)
                ? visited
            : IsScaledBack(node) ? Limited((BinaryExpression)visited)
            : Fitting(node, visited);
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        if (IsWritten(node))
        {
            return node;
        }

        MethodCallExpression call = (MethodCallExpression)base.VisitMethodCall(node);

        return Closed.IsFolded(node) ? call
            : IsSum(node) && Underlying(node.Type) == typeof(decimal)
                ? Fitting(node, call)
            : IsRoundingToPlaces(node) ? Trimmed(call)
            : node.Method.DeclaringType == typeof(PureQLConversions)
            && node.Method.Name == nameof(PureQLConversions.AsString)
            && node.Arguments[0].Type == typeof(decimal)
            && !Closed.IsFolded(node.Arguments[0])
                ? Written(call)
            : call;
    }

    private Expression Written(MethodCallExpression call)
    {
        int read = _aggregates.Count;

        if (Computed(call.Arguments[0]) is { Copies: <= MaxCopies } operand)
        {
            Expression text = Text(operand.Value);
            _written[text] = operand.Copies;
            return text;
        }

        _aggregates.RemoveRange(read, _aggregates.Count - read);
        return call;
    }

    // A sum, a difference, a product or a sum of rows of operands of 28 digits
    // (Widths), which numeric gives more digits than a decimal is read with:
    // computed and rounded as in a text, or, where that cannot be, kept, so that
    // the query runs in memory.
    private Expression Fitting(Expression node, Expression visited)
    {
        if (!_widths.IsWide(node))
        {
            return visited;
        }

        int read = _aggregates.Count;

        _fitting = true;
        Computation? computed = Computed(visited);
        _fitting = false;

        if (computed is not { Copies: <= MaxCopies } rounded)
        {
            _aggregates.RemoveRange(read, _aggregates.Count - read);
            return Aggregates.Marked(visited);
        }

        _written[rounded.Value] = rounded.Copies;
        return visited.Type == typeof(decimal)
            ? rounded.Value
            : Lifted(visited, rounded, read);
    }

    // The rounded value, or null where an operand, or the sum of the rows, is.
    private Expression Lifted(Expression visited, Computation rounded, int read)
    {
        IReadOnlyList<Expression> nullable =
        [
            .. visited is BinaryExpression operation
                ? new[] { operation.Left, operation.Right }.Where(operand =>
                    Nullable.GetUnderlyingType(operand.Type) is not null
                )
                : [],
            .. _aggregates.Skip(read),
        ];

        _aggregates.RemoveRange(read, _aggregates.Count - read);

        return Expression.Condition(
            nullable
                .Select(operand =>
                    (Expression)
                        Expression.Equal(operand, Expression.Constant(null, operand.Type))
                )
                .Aggregate(Expression.OrElse),
            Expression.Constant(null, visited.Type),
            Expression.Convert(rounded.Value, visited.Type)
        );
    }

    // round to decimal places given beforehand, without the zeros ROUND fills
    // them with, which may be more digits than a decimal is read with.
    private Expression Trimmed(MethodCallExpression rounding)
    {
        Expression trimmed = Numbers.WithoutZeros(
            rounding,
            Numbers.Fixed(Closed.Value<int>(rounding.Arguments[1]))
        );
        _roundings[trimmed] = rounding;
        return trimmed;
    }

    // round to a power of ten above 1, Math.Round(value / power, mode) * power,
    // which fails where it reaches 10^28, as the value is less than half of the
    // power away from it. Half of 10^28 itself is half to even 0. The check reads
    // the value without the checks inside it, which fail where it is computed, so
    // that a rounding of a rounding does not repeat them at every level.
    private Expression Limited(BinaryExpression rounding)
    {
        MethodCallExpression rounded = (MethodCallExpression)rounding.Left;
        BinaryExpression scaled = (BinaryExpression)rounded.Arguments[0];
        Expression operand = new Replaced(_roundings).Visit(scaled.Left)!;
        Expression within = Shape.Of(
            (decimal value, decimal power) =>
                (Math.Abs(value) * 2m) + power < 20000000000000000000000000000m,
            operand,
            scaled.Right
        );

        if (rounded.Arguments[1] is ConstantExpression { Value: MidpointRounding.ToEven })
        {
            within = Expression.OrElse(
                within,
                Shape.Of(
                    (decimal value, decimal power) =>
                        power == 10000000000000000000000000000m
                        && Math.Abs(value) == 5000000000000000000000000000m,
                    operand,
                    scaled.Right
                )
            );
        }

        Expression<Func<string, decimal>> failure = text =>
            decimal.Parse(text, NumberStyles.Number, Invariant);
        Expression limited = Expression.Condition(
            within,
            rounding,
            Shape.Of(failure, Expression.Constant(TooLarge))
        );
        _roundings[limited] = rounding;
        return limited;
    }

    // Written with 28 decimal places, so that there is a point, at which the
    // trailing zeros end. PostgreSQL writes a numeric without an exponent and
    // zero without a sign, whatever the locale.
    private static Expression Text(Expression operand)
    {
        return Shape.Of(
            (decimal value) =>
                Math.Round(value, 28, MidpointRounding.AwayFromZero)
                    .ToString()
                    .TrimEnd('0')
                    .TrimEnd('.'),
            operand
        );
    }

    // The computation of the specification's value of an operand, or null where
    // there is none.
    private Computation? Computed(Expression value)
    {
        return _written.TryGetValue(value, out int copies)
                ? new Computation(value, copies)
            : _roundings.TryGetValue(value, out Expression? rounding) ? Computed(rounding)
            : Operand(value);
    }

    private Computation? Operand(Expression value)
    {
        return value switch
        {
            UnaryExpression { NodeType: ExpressionType.Convert } conversion
                when Underlying(conversion.Operand.Type) == typeof(decimal) => Computed(
                conversion.Operand
            ),
            MemberExpression { Expression: Expression owner }
                when Nullable.GetUnderlyingType(owner.Type) is not null => Computed(
                owner
            ),
            ConditionalExpression conditional => Chosen(
                conditional.Test,
                conditional.IfTrue,
                conditional.IfFalse
            ),
            BinaryExpression { NodeType: ExpressionType.Coalesce } coalesce => Chosen(
                Expression.Equal(
                    coalesce.Left,
                    Expression.Constant(null, coalesce.Left.Type)
                ),
                coalesce.Right,
                coalesce.Left
            ),
            BinaryExpression binary => Computed(binary),
            MethodCallExpression call when IsRounding(call) => Computed(call.Arguments[0])
                is Computation operand
                ? new Computation(
                    Expression.Call(
                        call.Method,
                        [operand.Value, .. call.Arguments.Skip(1)]
                    ),
                    operand.Copies
                )
                : null,
            MethodCallExpression call when IsSum(call) || IsAverage(call) => Aggregated(
                call
            ),
            _ => Read(value),
        };
    }

    // What is not computed here, by the digits it has.
    private Computation? Read(Expression value)
    {
        Digits digits = Grade(value);

        return digits == Digits.Other || (digits == Digits.Given && !_fitting) ? null
            : digits != Digits.Same && !_origins.Of(value).All(IsGiven)
                ? Rounded(new Computation(Required(value), 1))
            : _origins.Of(value).Any(IsCell) ? Cell(value)
            : new Computation(Required(value), Math.Max(1, Repeated.In(value, _written)));
    }

    // A cell as the interpreter reads it: a double precision column may hold more
    // than 28 decimal places, which decimal.Parse rounds half to even. ROUND
    // rounds half away from zero, so the cell is moved first towards its even
    // neighbour, by less than any other cell is away from a midpoint: by a part
    // of its distance from the odd number of units of the 28th place it stands
    // next to.
    private static Computation Cell(Expression value)
    {
        return new Computation(
            Shape.Of(
                (decimal cell, int places) =>
                    Math.Round(
                        cell
                            + (
                                (
                                    (((cell % (2m * Unit)) + (2m * Unit)) % (2m * Unit))
                                    - Unit
                                ) * Unit
                            ),
                        places,
                        MidpointRounding.AwayFromZero
                    ),
                Required(value),
                Numbers.Fixed(28)
            ),
            2
        );
    }

    // The branches of a conditional; one that is null is never taken, as the
    // operand is not null.
    private Computation? Chosen(Expression test, Expression first, Expression second)
    {
        return first is ConstantExpression { Value: null } ? Computed(second)
            : second is ConstantExpression { Value: null } ? Computed(first)
            : Computed(first) is Computation one && Computed(second) is Computation other
                ? new Computation(
                    Expression.Condition(test, one.Value, other.Value),
                    one.Copies + other.Copies
                )
            : null;
    }

    private Computation? Computed(BinaryExpression operation)
    {
        return Computed(operation.Left) is not Computation left
            || Computed(operation.Right) is not Computation right
                ? null
            : operation.NodeType == ExpressionType.Divide ? Quotient(left, right)
            : Rounded(
                new Computation(
                    Expression.MakeBinary(operation.NodeType, left.Value, right.Value),
                    left.Copies + right.Copies
                )
            );
    }

    // The exact sum of terms, each computed as the specification computes it,
    // rounded once; an average is that sum divided by the number of terms that
    // are not null.
    private Computation? Aggregated(MethodCallExpression aggregate)
    {
        if (
            Selector(aggregate) is not LambdaExpression selector
            || Computed(selector.Body) is not Computation term
        )
        {
            return null;
        }

        Expression missing = Expression.Constant(null, typeof(decimal?));
        Expression? isMissing = IsMissing(selector.Body);
        Expression given = Expression.Convert(term.Value, typeof(decimal?));
        Expression sum = Aggregate(
            aggregate,
            nameof(Queryable.Sum),
            selector,
            isMissing is null ? given : Expression.Condition(isMissing, missing, given)
        );
        Computation exact = new(Required(sum), term.Copies);
        _aggregates.Add(sum);

        if (IsSum(aggregate))
        {
            return Rounded(exact);
        }

        Expression count = Expression.Convert(
            Aggregate(
                aggregate,
                nameof(Queryable.LongCount),
                selector,
                isMissing is null ? Expression.Constant(true) : Expression.Not(isMissing)
            ),
            typeof(long?)
        );
        _aggregates.Add(count);

        return Quotient(
            exact,
            new Computation(Expression.Convert(Required(count), typeof(decimal)), 1)
        );
    }

    // Whether a term is null, or null of one that cannot be: a lifted operation
    // is where its check says.
    private static Expression? IsMissing(Expression term)
    {
        return Nullable.GetUnderlyingType(term.Type) is null ? null
            : term is ConditionalExpression operation
            && operation.IfFalse
                is UnaryExpression { NodeType: ExpressionType.Convert } value
            && value.Operand.Type == typeof(decimal)
            && Aggregates.IsLifted(operation)
                ? operation.Test
            : Expression.Equal(term, Expression.Constant(null, term.Type));
    }

    // Another aggregate of the same rows.
    private static MethodCallExpression Aggregate(
        MethodCallExpression aggregate,
        string name,
        LambdaExpression selector,
        Expression body
    )
    {
        return Expression.Call(
            aggregate.Method.DeclaringType!,
            name,
            [selector.Parameters[0].Type],
            aggregate.Arguments[0],
            Expression.Lambda(body, selector.Parameters)
        );
    }

    // An exact value rounded once: 28 digits less those of its whole part are
    // decimal places, 28 for a value below 1.
    private static Computation Rounded(Computation exact)
    {
        return new Computation(
            Shape.Of(
                (decimal value) =>
                    Math.Round(
                        value,
                        Math.Abs(value) * 2m < 19999999999999999999999999999m
                            ? 29
                                - (Math.Truncate(Math.Abs(value)) * 10m).ToString().Length
                            : int.Parse(TooLarge, NumberStyles.Integer, Invariant),
                        MidpointRounding.AwayFromZero
                    ),
                exact.Value
            ),
            3 * exact.Copies
        );
    }

    // The quotient, which no division gives exactly: its whole part is an exact
    // multiple divided (as integerDivide is), whose digits say how many decimal
    // places are kept; the dividend times that power of ten, and half of the
    // divisor away from zero, holds the divisor as many whole times as the
    // rounded quotient has units of the last place. The last rounding changes
    // nothing: it tells the translator that the value is not one of its own
    // quotients, whose sums and products it rounds.
    private static Computation Quotient(Computation left, Computation right)
    {
        Expression<Func<decimal, decimal, decimal>> scale = (dividend, divisor) =>
            decimal.Parse(
                "1e"
                    + (
                        Math.Abs(dividend) * 2m
                        < Math.Abs(divisor) * 19999999999999999999999999999m
                            ? 29
                                - (
                                    Math.Truncate(
                                        Math.Abs(
                                            (dividend - (dividend % divisor)) / divisor
                                        )
                                    ) * 10m
                                )
                                    .ToString()
                                    .Length
                            : int.Parse(TooLarge, NumberStyles.Integer, Invariant)
                    ).ToString(),
                NumberStyles.Float,
                Invariant
            );
        Expression<Func<decimal, decimal, decimal, decimal>> units = (
            dividend,
            divisor,
            power
        ) => (dividend * power) + (Math.Sign(dividend) * Math.Abs(divisor) * 0.5m);
        Expression<Func<decimal, decimal, decimal, int, decimal>> quotient = (
            numerator,
            divisor,
            power,
            places
        ) =>
            Math.Round(
                (numerator - (numerator % divisor)) / divisor / power,
                places,
                MidpointRounding.AwayFromZero
            );

        Expression power = Shape.Of(scale, left.Value, right.Value);
        Expression numerator = Shape.Of(units, left.Value, right.Value, power);

        return new Computation(
            Shape.Of(quotient, numerator, right.Value, power, Numbers.Fixed(28)),
            (11 * left.Copies) + (13 * right.Copies)
        );
    }

    private Digits Grade(Expression value)
    {
        if (!_grades.TryGetValue(value, out Digits grade))
        {
            grade = _origins.Of(value).Select(Origin).DefaultIfEmpty(Digits.Other).Max();
            _grades.Add(value, grade);
        }

        return grade;
    }

    private Digits Origin(Expression value)
    {
        return value switch
        {
            _ when _written.ContainsKey(value) => Digits.Same,
            ConstantExpression or DefaultExpression => Digits.Same,
            // A ratio, which a window function rounds as the specification does.
            MemberExpression
            {
                Member.Name: nameof(PureQLWindow<>.PercentRank)
                    or nameof(PureQLWindow<>.CumulativeDistribution)
            } => Digits.Same,
            UnaryExpression { NodeType: ExpressionType.Convert } conversion => Underlying(
                conversion.Operand.Type
            ) == typeof(long)
                ? Digits.Same
                : Digits.Other,
            BinaryExpression
            {
                NodeType: ExpressionType.Add
                    or ExpressionType.Subtract
                    or ExpressionType.Multiply
            } operation => Exactly(Grade(operation.Left), Grade(operation.Right)),
            MethodCallExpression call when IsSum(call) => Exactly(Terms(call)),
            MethodCallExpression call when IsElement(call) => Terms(call),
            MethodCallExpression call when IsGiven(call) => Given(
                (Widths.IsStatistic(call) ? call.Arguments[0] : call)
                    is MethodCallExpression { Arguments.Count: 2 } rows
                    ? rows.Arguments[1]
                    : null
            ),
            MethodCallExpression call when IsRounding(call) => Grade(call.Arguments[0])
            == Digits.Same
                ? Digits.Same
                : Digits.Other,
            // The text of a cell, or of a decimal literal.
            MethodCallExpression call => call.Method.Name
                is nameof(decimal.Parse)
                    or nameof(PureQLConversions.AsDecimal)
                    or nameof(PureQLConversions.TryAsDecimal)
                ? Digits.Same
                : Digits.Other,
            _ => Digits.Other,
        };
    }

    // The values a statistic, rows.Select(row => value or (value, value)), or
    // an average of a window reads are not computed otherwise.
    private Digits Given(Expression? values)
    {
        return
            Origins.Lambda(values ?? Expression.Empty())?.Body is Expression value
            && (value is NewExpression pair ? pair.Arguments : [value]).All(operand =>
                Grade(operand) != Digits.Other
            )
            ? Digits.Given
            : Digits.Other;
    }

    private Digits Terms(MethodCallExpression call)
    {
        return Selector(call) is LambdaExpression selector
            ? Grade(selector.Body)
            : Digits.Other;
    }

    // What an aggregate reads of a row, unless it is given none in place.
    private static LambdaExpression? Selector(MethodCallExpression call)
    {
        return call.Arguments.Count == 2 ? Origins.Lambda(call.Arguments[1]) : null;
    }

    private static Digits Exactly(params Digits[] operands)
    {
        Digits largest = operands.Max();

        return largest == Digits.Same ? Digits.Exact
            : largest is Digits.Given ? Digits.Given
            : Digits.Other;
    }

    // The parsed text of a stored cell.
    private static bool IsCell(Expression value)
    {
        return value is MethodCallExpression { Method.Name: nameof(decimal.Parse) };
    }

    // What this has written already, in a tree that is rewritten twice: a value
    // rounded to its places, one without the zeros after them, a text, or a value
    // that is kept.
    private static bool IsWritten(MethodCallExpression call)
    {
        return Aggregates.IsKept(call)
            || (
                call.Method.Name == nameof(Math.Round)
                && call.Arguments.Count == 3
                && call.Arguments[1] is ConditionalExpression places
                && IsFailure(places.IfFalse)
            )
            || (
                call.Method.Name == nameof(decimal.Parse)
                && call.Type == typeof(decimal)
                && call.Arguments[0] is MethodCallExpression number
                && IsRoundedText(number)
            )
            || IsRoundedText(call);
    }

    // The text of a rounded decimal, without its last zeros and its point.
    private static bool IsRoundedText(MethodCallExpression text)
    {
        return text.Method.Name == nameof(string.TrimEnd)
            && text.Object is MethodCallExpression trimmed
            && (
                IsRoundedText(trimmed)
                || (
                    trimmed.Method.Name == nameof(ToString)
                    && trimmed.Object
                        is MethodCallExpression { Method.Name: nameof(Math.Round) }
                )
            );
    }

    private static bool IsFailure(Expression value)
    {
        return value is MethodCallExpression call
            && call.Method.Name == nameof(decimal.Parse)
            && call.Arguments[0] is ConstantExpression { Value: TooLarge };
    }

    // round to decimal places given beforehand, above 0; not one of a rounding
    // this package writes (Numbers.Fixed).
    private static bool IsRoundingToPlaces(MethodCallExpression call)
    {
        return call.Method.DeclaringType == typeof(Math)
            && call.Method.Name == nameof(Math.Round)
            && call.Type == typeof(decimal)
            && call.Arguments.Count == 3
            && call.Arguments[1]
                is not UnaryExpression { Operand: ConstantExpression { Value: int } }
            && Closed.TryValue(call.Arguments[1], out int places)
            && places > 0;
    }

    // Math.Round(value / power, mode) * power, as the interpreter writes round to
    // digits below 0.
    private static bool IsScaledBack(BinaryExpression operation)
    {
        return operation.NodeType == ExpressionType.Multiply
            && operation.Left is MethodCallExpression rounded
            && rounded.Method.DeclaringType == typeof(Math)
            && rounded.Method.Name == nameof(Math.Round)
            && rounded.Arguments.Count == 2
            && rounded.Arguments[0]
                is BinaryExpression { NodeType: ExpressionType.Divide };
    }

    // The operations whose result numeric holds exactly.
    private static bool IsExact(ExpressionType operation)
    {
        return operation
            is ExpressionType.Add
                or ExpressionType.Subtract
                or ExpressionType.Multiply;
    }

    // abs, and round to a number of decimal places that is a constant: a decimal
    // of 28 digits stays one.
    private static bool IsRounding(MethodCallExpression call)
    {
        return call.Method.DeclaringType == typeof(Math)
            && call.Type == typeof(decimal)
            && (
                call.Method.Name == nameof(Math.Abs)
                || (
                    call.Method.Name == nameof(Math.Round)
                    && call.Arguments.Skip(1)
                        .All(argument => argument is ConstantExpression)
                )
            );
    }

    private static bool IsSum(MethodCallExpression call)
    {
        return call.Method.Name == nameof(Queryable.Sum) && IsLinq(call);
    }

    private static bool IsAverage(MethodCallExpression call)
    {
        return call.Method.Name == nameof(Queryable.Average)
            && call.Type != typeof(double)
            && IsLinq(call);
    }

    // What is written as one quotient rounded once: a statistic (Statistics), and
    // the average of a window's rows (Means).
    private static bool IsGiven(Expression value)
    {
        return value is MethodCallExpression call
            && (
                Widths.IsStatistic(call)
                || (
                    IsAverage(call)
                    && call.Arguments[0] is MemberExpression rows
                    && rows.Member.Name == nameof(PureQLWindow<>.Rows)
                    && rows.Member.DeclaringType?.Name == typeof(PureQLWindow<>).Name
                )
            );
    }

    // The aggregates that give the value of a row.
    private static bool IsElement(MethodCallExpression call)
    {
        return call.Method.Name is nameof(Queryable.Min) or nameof(Queryable.Max)
            && IsLinq(call);
    }

    private static bool IsLinq(MethodCallExpression call)
    {
        return call.Method.DeclaringType == typeof(Enumerable)
            || call.Method.DeclaringType == typeof(Queryable);
    }

    private static Expression Required(Expression value)
    {
        return value switch
        {
            ConstantExpression { Value: object constant } => Expression.Constant(
                constant
            ),
            _ when Nullable.GetUnderlyingType(value.Type) is not null =>
                Expression.Property(value, nameof(Nullable<>.Value)),
            _ => value,
        };
    }

    private static Type Underlying(Type type)
    {
        return Nullable.GetUnderlyingType(type) ?? type;
    }

    // An expression with others in the place of some of its parts.
    private sealed class Replaced(IReadOnlyDictionary<Expression, Expression> parts)
        : ExpressionVisitor
    {
        public override Expression? Visit(Expression? node)
        {
            return node is not null && parts.TryGetValue(node, out Expression? part)
                ? Visit(part)
                : base.Visit(node);
        }
    }

    // How often a value repeats what the texts of decimals inside it read:
    // asDecimal reads its text again for every rule of the spelling of a decimal
    // (Spelling.Decimal), and to cast it.
    private sealed class Repeated(IReadOnlyDictionary<Expression, int> written)
        : ExpressionVisitor
    {
        private const int Spelled = 20;

        private int _copies;

        public static int In(
            Expression value,
            IReadOnlyDictionary<Expression, int> written
        )
        {
            Repeated repeated = new(written);
            _ = repeated.Visit(value);
            return repeated._copies;
        }

        public override Expression? Visit(Expression? node)
        {
            if (node is not null && written.TryGetValue(node, out int copies))
            {
                _copies = Math.Min(MaxCopies + 1, _copies + (Spelled * copies));
                return node;
            }

            return base.Visit(node);
        }
    }
}
