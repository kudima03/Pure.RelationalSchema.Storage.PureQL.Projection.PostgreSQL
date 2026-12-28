using System.Linq.Expressions;
using System.Reflection;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// A quotient of two exact numbers, rounded as the specification rounds a
// decimal result: once, half away from zero, to 28 significant digits and at
// most 28 decimal places. PostgreSQL's numeric division, and AVG, stop at a
// scale of their own, and the translator rounds them again to the places of
// a System.Decimal, which has 29 digits for some values; so the quotient is
// taken of a dividend less its remainder, a multiple of the divisor, which
// divides exactly (as WindowFunctions.Ratio does for a value up to 1):
//
//   unit     10^places, the places a quotient of its magnitude has: 28 for
//            |n / d| < 1, 27 below 10, ... 0 from 10^27
//   mantissa floor((2 x |n| x unit + d) / (2 x d))
//   value    mantissa / unit, with the sign of n
//
// A mantissa rounded up to 10^28 is a power of ten, which has the digits. The
// dividend and the divisor are taken 10^56 times as large, the dividend cut
// to a whole number: the exact sum of decimals and of products of two of
// them has no more places, and the translator, which rounds arithmetic over
// a quotient of its own to the places of a System.Decimal (a sum of them is
// one), leaves the arithmetic over the whole number exact.
//
// The numbers and the unit are read several times, so they are values the
// rows hold (WindowRows), and before them the dividend and the divisor
// (Operands) where they are arithmetic themselves.
internal sealed class Quotients : ExpressionVisitor
{
    // 10^28, the first power of ten with more than 28 digits.
    private const decimal Largest = 10_000_000_000_000_000_000_000_000_000m;

    private static readonly MethodInfo OfMethod = typeof(Quotients).GetMethod(
        nameof(Of),
        BindingFlags.NonPublic | BindingFlags.Static
    )!;

    private readonly List<Quotient> _found = [];

    // The dividends and the divisors of the quotients found that are not
    // values the rows hold already, each by a name.
    public IReadOnlyList<(ParameterExpression Name, Expression Value)> Operands =>
        [.. _found.SelectMany(quotient => quotient.Operands)];

    // The numbers the quotients found are computed from, each by a name.
    public IReadOnlyList<(ParameterExpression Name, Expression Value)> Values =>
        [.. _found.SelectMany(quotient => quotient.Values)];

    // The place of a quotient in a tree, null for a divisor of 0: Visit
    // writes the quotient there from the values it finds it needs.
    public static Expression Of(Expression dividend, Expression divisor)
    {
        return Expression.Call(
            OfMethod,
            Expression.Convert(dividend, typeof(decimal)),
            Expression.Convert(divisor, typeof(decimal))
        );
    }

    public static bool In(Expression node)
    {
        Quotients quotients = new();
        _ = quotients.Visit(node);
        return quotients._found.Count > 0;
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        if (node.Method != OfMethod)
        {
            return base.VisitMethodCall(node);
        }

        Quotient? quotient = _found.Find(found => Same.Is(found.Place, node));

        if (quotient is null)
        {
            quotient = new Quotient(node);
            _found.Add(quotient);
        }

        return quotient.Value;
    }

    private static decimal? Of(decimal dividend, decimal divisor)
    {
        throw new NotSupportedException($"The place of {dividend} / {divisor}.");
    }

    private sealed class Quotient(MethodCallExpression place)
    {
        private readonly Operand _over = new(place.Arguments[0]);

        private readonly Operand _by = new(place.Arguments[1]);

        private readonly ParameterExpression _dividend = Name("dividend");

        private readonly ParameterExpression _divisor = Name("divisor");

        private readonly ParameterExpression _unit = Name("unit");

        public MethodCallExpression Place => place;

        public IEnumerable<(ParameterExpression Name, Expression Value)> Operands =>
            [.. _over.Values, .. _by.Values];

        public IEnumerable<(ParameterExpression Name, Expression Value)> Values =>
            [
                (_dividend, Truncated(Scaled(Magnitude))),
                (_divisor, Scaled(_by.Read)),
                (_unit, Unit),
            ];

        public Expression Value
        {
            get
            {
                Expression whole = Expression.Multiply(Two, _divisor);
                Expression dividend = Expression.Add(
                    Expression.Multiply(Expression.Multiply(Two, _dividend), _unit),
                    _divisor
                );
                Expression mantissa = Truncated(
                    Expression.Divide(
                        Expression.Subtract(dividend, Expression.Modulo(dividend, whole)),
                        whole
                    )
                );

                return Expression.Condition(
                    Expression.Equal(_by.Read, Expression.Constant(0m)),
                    Expression.Constant(null, place.Type),
                    Expression.Convert(
                        Expression.Divide(
                            Expression.Multiply(
                                Expression.Condition(
                                    Expression.LessThan(
                                        _over.Read,
                                        Expression.Constant(0m)
                                    ),
                                    Expression.Constant(-1m),
                                    Expression.Constant(1m)
                                ),
                                mantissa
                            ),
                            _unit
                        ),
                        place.Type
                    )
                );
            }
        }

        private static ConstantExpression Two { get; } = Expression.Constant(2m);

        private Expression Magnitude =>
            Expression.Call(
                typeof(Math).GetMethod(nameof(Math.Abs), [typeof(decimal)])!,
                _over.Read
            );

        // 10^28 for |n| < d, 10^27 for |n| < 10 x d, ..., and 1 past them.
        private Expression Unit
        {
            get
            {
                Expression unit = Expression.Constant(1m);
                decimal power = 1m;

                while (power < Largest)
                {
                    power *= 10m;
                    unit = Expression.Condition(
                        Expression.LessThan(
                            Magnitude,
                            Expression.Multiply(
                                _by.Read,
                                Expression.Constant(Largest / power)
                            )
                        ),
                        Expression.Constant(power),
                        unit
                    );
                }

                return unit;
            }
        }

        private static ParameterExpression Name(string name)
        {
            return Expression.Parameter(typeof(decimal), name);
        }

        private static Expression Scaled(Expression number)
        {
            Expression unit = Expression.Constant(Largest);
            return Expression.Multiply(Expression.Multiply(number, unit), unit);
        }

        private static Expression Truncated(Expression number)
        {
            return Expression.Call(
                typeof(Math).GetMethod(nameof(Math.Truncate), [typeof(decimal)])!,
                number
            );
        }
    }

    // A number of a quotient: read as it is where the rows hold it, and by a
    // name they are to hold it by otherwise.
    private sealed class Operand(Expression value)
    {
        private readonly ParameterExpression? _name = IsHeld(value)
            ? null
            : Expression.Parameter(value.Type, "operand");

        public Expression Read => _name ?? value;

        public IEnumerable<(ParameterExpression Name, Expression Value)> Values =>
            _name is null ? [] : [(_name, value)];

        private static bool IsHeld(Expression value)
        {
            return value is ParameterExpression
                || (value is UnaryExpression conversion && IsHeld(conversion.Operand));
        }
    }
}
