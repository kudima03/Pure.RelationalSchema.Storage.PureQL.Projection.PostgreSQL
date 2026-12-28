using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// A date or a datetime an operation moves, which has to stay in the years 0001 to
// 9999 of the specification: PostgreSQL's go from 4714 BC to far beyond, so a value
// past either end would be an error only where the statement returns it, and not
// where it is compared, sorted, grouped, joined or aggregated. So the operation
// itself fails, whatever reads it.
//
// The value is moved up to where PostgreSQL's type ends as the calendar does, down
// to where it starts likewise, and back: each step fails past the end of the type
// (SQLSTATE 22008), and the value is written once, so operations nest without
// growing the statement. The steps are integer additions. A function of a time zone
// is held in the same way by the translator (PostgreSqlTimeZone). What an aggregate of
// a group that a query leaves out reads is not held (GroupCalendar).
internal static class Calendar
{
    // The days from 9999-12-31 to the last date of PostgreSQL, 5874898-06-02, and
    // from its first one, 4714-11-24 BC, to 0001-01-01.
    private const int DaysAfter = 2_142_110_009;

    private const int DaysBefore = 1_721_426;

    // The hours from 10000-01-01 to where the timestamps of PostgreSQL end,
    // 294277-01-01, and from their first one, 4714-11-24 BC, to 0001-01-01.
    private const double HoursAfter = 2_491_921_032;

    private const double HoursBefore = 41_314_224;

    // An addition to a date or a datetime, held in the calendar; null for any other
    // call. One that reads no row the translator computes in .NET, where it fails.
    public static Expression? Rewritten(MethodCallExpression call)
    {
        return
            call.Object is not null
            && call.Method.Name.StartsWith("Add", StringComparison.Ordinal)
            && !Closed.IsFolded(call)
            ? Held(call)
            : null;
    }

    // The value an expression holds in the calendar, or null for any other one.
    public static Expression? Moved(Expression value)
    {
        return
            IsStep(value, DaysBefore, HoursBefore, out Expression? up)
            && IsStep(
                up,
                -DaysAfter - DaysBefore,
                -HoursAfter - HoursBefore,
                out Expression? down
            )
            && IsStep(down, DaysAfter, HoursAfter, out Expression? moved)
            ? moved
            : null;
    }

    private static bool IsStep(
        Expression value,
        int days,
        double hours,
        [NotNullWhen(true)] out Expression? from
    )
    {
        from =
            value is MethodCallExpression { Arguments: [ConstantExpression step] } call
            && (days.Equals(step.Value) || hours.Equals(step.Value))
                ? call.Object
                : null;
        return from is not null;
    }

    private static Expression? Held(MethodCallExpression moved)
    {
        return moved.Type == typeof(DateOnly)
                ? Shape.Of(
                    (DateOnly day) =>
                        day.AddDays(DaysAfter)
                            .AddDays(-DaysAfter - DaysBefore)
                            .AddDays(DaysBefore),
                    moved
                )
            : moved.Type == typeof(DateTime)
                ? Shape.Of(
                    (DateTime moment) =>
                        moment
                            .AddHours(HoursAfter)
                            .AddHours(-HoursAfter - HoursBefore)
                            .AddHours(HoursBefore),
                    moved
                )
            : null;
    }
}
