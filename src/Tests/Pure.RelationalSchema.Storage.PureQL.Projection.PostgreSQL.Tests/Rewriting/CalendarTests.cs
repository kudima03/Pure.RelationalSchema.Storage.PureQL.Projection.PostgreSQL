using System.Linq.Expressions;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Rewriting;

// A date and a datetime an operation moves, moved on to the ends of PostgreSQL's own
// range and back, so that one beyond the calendar fails where it is computed.
public sealed class CalendarTests
{
    private const string Days =
        ".AddDays(2142110009).AddDays(-2143831435).AddDays(1721426)";

    private const string Hours =
        ".AddHours(2491921032).AddHours(-2533235256).AddHours(41314224)";

    public static TheoryData<Expression<Func<DateOnly, DateOnly>>, string> Dates =>
        new()
        {
            { day => day.AddDays(1), $"day.AddDays(1){Days}" },
            { day => day.AddMonths(-1), $"day.AddMonths(-1){Days}" },
            {
                day => day.AddDays(1).AddDays(-1),
                $"day.AddDays(1){Days}.AddDays(-1){Days}"
            },
            {
                day => PureQLTime.StartOfMonth(day),
                "new DateOnly(day.Year, day.Month, 1)"
            },
            {
                day => new DateOnly(9999, 12, 31).AddDays(1),
                "new DateOnly(9999, 12, 31).AddDays(1)"
            },
        };

    [Theory]
    [MemberData(nameof(Dates))]
    public void MovedDateIsHeldInTheCalendar(
        Expression<Func<DateOnly, DateOnly>> value,
        string held
    )
    {
        Assert.Equal(held, TreeText.Of(Rewriter.Rewritten(value.Body)));
    }

    public static TheoryData<Expression<Func<DateTime, DateTime>>, string> Moments =>
        new()
        {
            { moment => moment.AddTicks(10), $"moment.AddTicks(10L){Hours}" },
            { moment => moment.AddMonths(1), $"moment.AddMonths(1){Hours}" },
        };

    [Theory]
    [MemberData(nameof(Moments))]
    public void MovedMomentIsHeldInTheCalendar(
        Expression<Func<DateTime, DateTime>> value,
        string held
    )
    {
        Assert.Equal(held, TreeText.Of(Rewriter.Rewritten(value.Body)));
    }

    // Only what .NET adds to a date or a datetime: a time wraps around midnight.
    [Fact]
    public void MovedTimeIsLeftAsItIs()
    {
        Expression<Func<TimeOnly, TimeOnly>> value = time => time.AddHours(1);

        Assert.Equal("time.AddHours(1)", TreeText.Of(Rewriter.Rewritten(value.Body)));
    }
}
