using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The functions of PureQLTime that read an instant in a time zone, or build
// one from the clocks of a zone: AT TIME ZONE, by the markers of
// PostgreSqlTimeZone. The local date and time of an instant is LocalTime, a
// period starts at the first instant whose local time is its first one, and
// the way back from a local time is always FirstInstant, the specification's
// rule for a time that occurs twice or never: the first instant at which the
// clocks show it or a later time. Both fail the statement for a result
// outside the years 0001-9999, as the interpreter does. A shape reads the
// local time as few times as it can, as PostgreSQL computes it as often as it
// is written; FirstInstant writes its operand once.
//
// PostgreSQL reads more texts as a zone than the specification does: older
// names (US/Eastern), names in another letter case, GMT. A literal or a
// parameter is checked here, with the interpreter's own IsZone. A zone a row
// computes is checked in the statement, against the list of names, once in
// every function: a text that is not in it is given to PostgreSQL as one that
// names no zone, which fails the statement for the rows that reach it.
//
// The months between two instants are LocalMonths'.
//
// The rules of a zone are those of the server's time zone database here, and
// those of the client's where the interpreter computes them (README, Known
// gaps).
internal static class Zones
{
    // Put before a text that is no name of a zone, it makes one that names
    // none to PostgreSQL either, and says so in its error.
    private const string Nameless = "not a time zone name of PureQL: ";

    public static Expression? Rewritten(MethodCallExpression call)
    {
        return
            call.Method.DeclaringType == typeof(PureQLTime)
            && call.Arguments.Count > 1
            && call.Arguments[^1].Type == typeof(string)
            && !call.Arguments.All(Closed.IsFolded)
            && Named(call.Arguments[^1]) is Expression zone
            ? Shaped(call, zone)
            : null;
    }

    private static Expression? Shaped(MethodCallExpression call, Expression zone)
    {
        Expression operand = call.Arguments[0];
        Expression name = zone is ConstantExpression ? zone : call.Arguments[^1];

        return call.Method.Name switch
        {
            nameof(PureQLTime.LocalDate) => Shape.Of<DateTime, DateOnly>(
                local => DateOnly.FromDateTime(local),
                Local(operand, zone)
            ),
            nameof(PureQLTime.LocalTime) => Shape.Of<DateTime, TimeOnly>(
                local => TimeOnly.FromDateTime(local),
                Local(operand, zone)
            ),
            nameof(PureQLTime.DatetimeFromParts) => First(
                (DateOnly date, TimeOnly time) => date.ToDateTime(time),
                zone,
                operand,
                call.Arguments[1]
            ),
            nameof(PureQLTime.AddMonths) => First(
                (DateTime local, long months) =>
                    PostgreSqlTimeZone.LocalTime(
                        DateTime.SpecifyKind(
                            local.AddMonths(checked((int)months)),
                            DateTimeKind.Utc
                        ),
                        "UTC"
                    ),
                zone,
                Local(operand, name),
                call.Arguments[1]
            ),
            nameof(PureQLTime.StartOfYear) => First(
                (DateTime local) => local.Date.AddDays(1 - local.DayOfYear),
                zone,
                Local(operand, name)
            ),
            nameof(PureQLTime.StartOfQuarter) => First(
                (DateTime local) =>
                    local.Date.AddDays(1 - local.Day).AddMonths(-((local.Month - 1) % 3)),
                zone,
                Local(operand, name)
            ),
            nameof(PureQLTime.StartOfMonth) => First(
                (DateTime local) => local.Date.AddDays(1 - local.Day),
                zone,
                Local(operand, name)
            ),
            nameof(PureQLTime.StartOfWeek) => First(
                (DateTime local) => local.Date.AddDays(-(((int)local.DayOfWeek + 6) % 7)),
                zone,
                Local(operand, name)
            ),
            nameof(PureQLTime.StartOfDay) => First(
                (DateTime local) => local.Date,
                zone,
                Local(operand, name)
            ),
            nameof(PureQLTime.StartOfHour) => First(
                (DateTime local) => local.Date.AddHours(local.Hour),
                zone,
                Local(operand, name)
            ),
            nameof(PureQLTime.StartOfMinute) => First(
                (DateTime local) =>
                    local.Date.AddHours(local.Hour).AddMinutes(local.Minute),
                zone,
                Local(operand, name)
            ),
            _ => null,
        };
    }

    // What names the zone in the statement: the value of a literal or a
    // parameter, or the text of the row where it is a name; of a choice, that of
    // each branch. A closed text that has no value (an operation that fails) is
    // left to the interpreter.
    public static Expression? Named(Expression zone)
    {
        return zone switch
        {
            ConstantExpression { Value: null } => zone,
            _ when Closed.TryValue(zone, out string? given) => Expression.Constant(
                PureQLTime.IsZone(given) ? given : Nameless + given
            ),
            ConditionalExpression choice => Named(choice.IfTrue) is Expression first
            && Named(choice.IfFalse) is Expression second
                ? choice.Update(choice.Test, first, second)
                : null,
            _ when !Closed.IsFolded(zone) => Shape.Of<string, string>(
                name => ZoneNames.All.Contains(name) ? name : Nameless + name,
                zone
            ),
            _ => null,
        };
    }

    // The local date and time of an instant. A datetime of a tree is one in
    // UTC, whatever kind the translator knows of it.
    public static Expression Local(Expression instant, Expression zone)
    {
        return Shape.Of(
            (DateTime at, string name) =>
                PostgreSqlTimeZone.LocalTime(
                    DateTime.SpecifyKind(at, DateTimeKind.Utc),
                    name
                ),
            instant,
            zone
        );
    }

    // The first instant of a local time, a shape over values, as a datetime in
    // UTC.
    private static Expression First(
        LambdaExpression shape,
        Expression zone,
        params Expression[] values
    )
    {
        return Shape.Of(
            (DateTime local, string name) =>
                PostgreSqlTimeZone.FirstInstant(local, name).UtcDateTime,
            Shape.Of(shape, values),
            zone
        );
    }
}
