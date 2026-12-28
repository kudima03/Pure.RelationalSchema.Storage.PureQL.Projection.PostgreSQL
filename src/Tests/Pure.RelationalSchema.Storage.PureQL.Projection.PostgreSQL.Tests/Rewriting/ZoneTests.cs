using System.Linq.Expressions;
using System.Reflection;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Rewriting;

// The functions of a time zone as they are handed over, no Docker: each over
// the markers of PostgreSqlTimeZone, with the zone a literal, a choice of zones
// or a text of the row; and the names a zone may have, which are the
// interpreter's.
public sealed class ZoneTests
{
    private const string Local =
        "PostgreSqlTimeZone.LocalTime((DateTimeOffset)DateTime.SpecifyKind(v.At,"
        + " DateTimeKind.Utc), \"Asia/Tokyo\")";

    public static TheoryData<Expression<Func<Values, object>>, string> Shapes =>
        new()
        {
            {
                v => PureQLTime.LocalDate(v.At, "Asia/Tokyo"),
                $"DateOnly.FromDateTime({Local})"
            },
            {
                v => PureQLTime.LocalTime(v.At, "Asia/Tokyo"),
                $"TimeOnly.FromDateTime({Local})"
            },
            {
                v => PureQLTime.DatetimeFromParts(v.Date, v.Time, "Asia/Tokyo"),
                First("v.Date.ToDateTime(v.Time)")
            },
            {
                v => PureQLTime.AddMonths(v.At, v.Months, "Asia/Tokyo"),
                First(
                    $"PostgreSqlTimeZone.LocalTime((DateTimeOffset)DateTime.SpecifyKind({Local}.AddMonths(checked((int)v.Months)), DateTimeKind.Utc), \"UTC\")"
                )
            },
            {
                v => PureQLTime.StartOfYear(v.At, "Asia/Tokyo"),
                First($"{Local}.Date.AddDays((double)(1 - {Local}.DayOfYear))")
            },
            {
                v => PureQLTime.StartOfQuarter(v.At, "Asia/Tokyo"),
                First(
                    $"{Local}.Date.AddDays((double)(1 - {Local}.Day)).AddMonths(-(({Local}.Month - 1) % 3))"
                )
            },
            {
                v => PureQLTime.StartOfMonth(v.At, "Asia/Tokyo"),
                First($"{Local}.Date.AddDays((double)(1 - {Local}.Day))")
            },
            {
                v => PureQLTime.StartOfWeek(v.At, "Asia/Tokyo"),
                First(
                    $"{Local}.Date.AddDays((double)-(((int){Local}.DayOfWeek + 6) % 7))"
                )
            },
            { v => PureQLTime.StartOfDay(v.At, "Asia/Tokyo"), First($"{Local}.Date") },
            {
                v => PureQLTime.StartOfHour(v.At, "Asia/Tokyo"),
                First($"{Local}.Date.AddHours((double){Local}.Hour)")
            },
            {
                v => PureQLTime.StartOfMinute(v.At, "Asia/Tokyo"),
                First(
                    $"{Local}.Date.AddHours((double){Local}.Hour).AddMinutes((double){Local}.Minute)"
                )
            },
        };

    [Theory]
    [MemberData(nameof(Shapes))]
    public void FunctionOfAZoneReadsItsLocalTime(
        Expression<Func<Values, object>> call,
        string shape
    )
    {
        Assert.Equal($"(object){shape}", Rewritten(call));
    }

    // PostgreSQL reads these texts as zones and the specification does not: the
    // statement names a zone neither of them knows, so it fails as the
    // interpreter does, for the rows that reach it.
    [Theory]
    [InlineData("US/Eastern")]
    [InlineData("asia/tokyo")]
    [InlineData("GMT")]
    [InlineData("Etc/UTC")]
    [InlineData("MSK")]
    [InlineData("")]
    public void LiteralThatIsNoNameOfAZoneNamesNone(string zone)
    {
        Expression<Func<Values, DateOnly>> call = v => PureQLTime.LocalDate(v.At, "zone");
        Expression named = new Replaced("zone", zone).Visit(call.Body);

        Assert.Contains(
            $", \"not a time zone name of PureQL: {zone}\")",
            TreeText.Of(Rewriter.Rewritten(named)),
            StringComparison.Ordinal
        );
    }

    // The list of names is looked up once, however often the function reads the
    // zone: the first text that is no name fails the row.
    [Fact]
    public void ZoneOfARowIsLookedUpOnceInEveryFunction()
    {
        string shape = Rewritten(v => PureQLTime.StartOfQuarter(v.At, v.Zone));

        Assert.Equal(1, Occurrences(shape, "ZoneNames.All"));
        Assert.Contains(
            "ZoneNames.All), v.Zone) ? v.Zone : (\"not a time zone name of PureQL: \" +"
                + " v.Zone))).UtcDateTime",
            shape,
            StringComparison.Ordinal
        );
        Assert.Contains("DateTimeKind.Utc), v.Zone)", shape, StringComparison.Ordinal);
    }

    [Fact]
    public void ChoiceOfLiteralZonesNeedsNoListOfNames()
    {
        Assert.EndsWith(
            ", (v.Choice ? \"Asia/Tokyo\" : \"not a time zone name of PureQL: Tokyo\")))",
            Rewritten(v => PureQLTime.LocalDate(v.At, v.Choice ? "Asia/Tokyo" : "Tokyo")),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void NullZoneOfAChoiceStaysNull()
    {
        Expression<Func<Values, DateOnly>> call = v =>
            PureQLTime.LocalDate(v.At, v.Choice ? "Asia/Tokyo" : null!);

        Assert.EndsWith(
            ", (v.Choice ? \"Asia/Tokyo\" : null)))",
            TreeText.Of(Rewriter.Rewritten(call.Body)),
            StringComparison.Ordinal
        );
    }

    // A text computed of literals that fails has no value to name a zone by: the
    // call is left as it is, so that the interpreter fails.
    [Fact]
    public void ZoneWhoseLiteralsFailIsLeftToTheInterpreter()
    {
        Expression<Func<Values, object>>[] calls =
        [
            v => PureQLTime.LocalDate(v.At, PureQLText.Repeat("a", -1L)),
            v =>
                PureQLTime.LocalDate(
                    v.At,
                    v.Choice ? "UTC" : PureQLText.Repeat("a", -1L)
                ),
            v =>
                PureQLTime.LocalDate(
                    v.At,
                    v.Choice ? PureQLText.Repeat("a", -1L) : "UTC"
                ),
        ];

        Assert.All(calls, call => Assert.Equal(TreeText.Of(call.Body), Rewritten(call)));
    }

    // The translator computes what reads no row with the interpreter's function.
    [Fact]
    public void FunctionOfLiteralsIsLeftToTheInterpreter()
    {
        Expression<Func<Values, object>> call = v =>
            PureQLTime.StartOfDay(DateTime.UnixEpoch, "Asia/Tokyo");

        Assert.Equal(TreeText.Of(call.Body), Rewritten(call));
    }

    [Fact]
    public void NamesOfZonesAreThoseOfTheInterpreter()
    {
        object names = typeof(PureQLTime)
            .Assembly.GetTypes()
            .Single(type => type.Name == "TimeZoneNames")
            .GetProperty("All", BindingFlags.Public | BindingFlags.Static)!
            .GetValue(null)!;

        Assert.Equal(
            [.. ((IEnumerable<string>)names).Append("UTC").Order(StringComparer.Ordinal)],
            [.. ZoneNames.All.Order(StringComparer.Ordinal)]
        );
        Assert.All(ZoneNames.All, name => Assert.True(PureQLTime.IsZone(name)));
    }

    private static string First(string local)
    {
        return $"PostgreSqlTimeZone.FirstInstant({local}, \"Asia/Tokyo\").UtcDateTime";
    }

    private static string Rewritten(Expression<Func<Values, object>> call)
    {
        return TreeText.Of(Rewriter.Rewritten(call.Body));
    }

    private static int Occurrences(string text, string part)
    {
        return text.Split(part).Length - 1;
    }

    public sealed record Values(
        DateTime At,
        DateOnly Date,
        TimeOnly Time,
        long Months,
        string Zone,
        bool Choice
    );

    // A constant text in the place of another.
    private sealed class Replaced(string text, string by) : ExpressionVisitor
    {
        protected override Expression VisitConstant(ConstantExpression node)
        {
            return text.Equals(node.Value) ? Expression.Constant(by) : node;
        }
    }
}
