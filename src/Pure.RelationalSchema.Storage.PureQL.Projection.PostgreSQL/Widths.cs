using System.Linq.Expressions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// Which decimals of the interpreter's tree this package has PostgreSQL compute
// to all of their 28 digits: a text read as a decimal, a statistic, and the
// ratio of a ranking function. PostgreSQL's numeric keeps every digit of a sum,
// a difference or a product of one, more than a System.Decimal is read with, so
// that arithmetic has to be rounded where it is computed (Decimals). A value is
// followed through the operations that keep its digits and the columns of the
// queries below (Origins).
//
// The arithmetic of any other decimal is the translator's own rendering: a
// stored cell has 17 digits at most, and a quotient and an average, and what is
// computed from one, are rounded to the places of a System.Decimal.
internal sealed class Widths(Origins origins, Expression tree)
{
    // The statistics that are one quotient of exact sums (Statistics).
    private static readonly HashSet<string> Statistics =
    [
        nameof(PureQLAggregates.VariancePopulation),
        nameof(PureQLAggregates.VarianceSample),
        nameof(PureQLAggregates.CovariancePopulation),
        nameof(PureQLAggregates.CovarianceSample),
        nameof(PureQLAggregates.RegressionSlope),
        nameof(PureQLAggregates.RegressionIntercept),
        nameof(PureQLAggregates.RegressionRSquared),
    ];

    private readonly Origins _origins = origins;

    // The rows of a recursion come from the rows before them, which are not
    // followed: they hold what the queries of the recursion compute.
    private readonly Lazy<bool> _recursion = new(() => Recursions.In(tree));

    private readonly Dictionary<Expression, bool> _wide = [];

    // Whether arithmetic over a value may have more digits than 28.
    public bool IsWide(Expression value)
    {
        if (!_wide.TryGetValue(value, out bool wide))
        {
            // A value read again while it is followed adds nothing to itself.
            _wide[value] = false;
            wide = _origins.Of(value).Any(Origin);
            _wide[value] = wide;
        }

        return wide;
    }

    public static bool IsStatistic(MethodCallExpression call)
    {
        return call.Method.DeclaringType == typeof(PureQLAggregates)
            && Statistics.Contains(call.Method.Name);
    }

    private bool Origin(Expression value)
    {
        return value switch
        {
            MemberExpression member => Source(member.Member.Name) ?? _recursion.Value,
            BinaryExpression { NodeType: ExpressionType.Divide } => false,
            BinaryExpression operation => IsWide(operation.Left)
                || IsWide(operation.Right),
            NewArrayExpression list => list.Expressions.Any(IsWide),
            MethodCallExpression call => Source(call.Method.Name)
                ?? call.Arguments.Any(Argument),
            _ => false,
        };
    }

    // What a function or an aggregate reads: a decimal, a list of them, or what
    // a lambda gives of a row.
    private bool Argument(Expression argument)
    {
        return Origins.Lambda(argument) is LambdaExpression selector
            ? Argument(selector.Body)
            : (
                IsDecimal(argument.Type)
                || argument is NewArrayExpression
                || argument
                    is MethodCallExpression { Method.Name: nameof(Enumerable.Select) }
            ) && IsWide(argument);
    }

    // Whether a method or a member computes all of the 28 digits, or null of one
    // that has the digits of what it reads.
    private static bool? Source(string name)
    {
        return name switch
        {
            nameof(PureQLWindow<>.PercentRank)
            or nameof(PureQLWindow<>.CumulativeDistribution)
            or nameof(PureQLConversions.AsDecimal)
            or nameof(PureQLConversions.TryAsDecimal) => true,
            nameof(Queryable.Average) or nameof(decimal.Parse) => false,
            _ => Statistics.Contains(name) ? true : null,
        };
    }

    private static bool IsDecimal(Type type)
    {
        return (Nullable.GetUnderlyingType(type) ?? type) == typeof(decimal);
    }

    // Whether a recursion of a tree computes one, wherever it does.
    private sealed class Recursions : ExpressionVisitor
    {
        private bool _found;

        private int _depth;

        public static bool In(Expression tree)
        {
            Recursions recursions = new();
            _ = recursions.Visit(tree);
            return recursions._found;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            int inner = node.Method.DeclaringType == typeof(PureQLRecursion) ? 1 : 0;

            _depth += inner;
            Read(node, node.Method.Name);
            _ = base.VisitMethodCall(node);
            _depth -= inner;
            return node;
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            Read(node, node.Member.Name);
            return base.VisitMember(node);
        }

        private void Read(Expression node, string name)
        {
            _found |= _depth > 0 && IsDecimal(node.Type) && Source(name) == true;
        }
    }
}
