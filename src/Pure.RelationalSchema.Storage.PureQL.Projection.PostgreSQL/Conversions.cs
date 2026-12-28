using System.Globalization;
using System.Linq.Expressions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The conversions between a value and its text. The text of a boolean, a date,
// a time and a datetime is written from its parts, as a cast of PostgreSQL
// follows the session (DateStyle) and writes a year below 1000 and a datetime
// otherwise; the parts are integers and a numeric, whose text no setting of the
// session changes. A text is read by a cast (or TO_DATE) only where it is the
// literal of the type (Spelling); any other is null for tryAs... and fails as
// as... does, as the cast of a message that is no value of the type.
//
// PostgreSQL's dates and timestamps go beyond the years 0001 to 9999, where an
// operation of the specification fails: a year outside them has no text here
// but fails.
internal static class Conversions
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    // "true" or "false".
    public static Expression Boolean(MethodCallExpression call)
    {
        return Shape.Of((bool value) => value ? "true" : "false", call.Arguments[0]);
    }

    // YYYY-MM-DD: each part added to a power of ten, whose first digit is cut.
    public static Expression Date(MethodCallExpression call)
    {
        return Shape.Of(
            (DateOnly day) =>
                (
                    10000
                    + (
                        day.Year >= 1 && day.Year <= 9999
                            ? day.Year
                            : int.Parse(OutOfRange, NumberStyles.Integer, Invariant)
                    )
                )
                    .ToString()
                    .Substring(1)
                + "-"
                + (100 + day.Month).ToString().Substring(1)
                + "-"
                + (100 + day.Day).ToString().Substring(1),
            call.Arguments[0]
        );
    }

    // hh:mm:ss and the fraction without its trailing zeros: the seconds are
    // those of the ticks past the minute, a numeric of seven decimal places,
    // whose zeros end at the point.
    public static Expression Time(MethodCallExpression call)
    {
        return Shape.Of(
            (TimeOnly time) =>
                (100 + time.Hour).ToString().Substring(1)
                + ":"
                + (100 + time.Minute).ToString().Substring(1)
                + ":"
                + (100m + (time.Ticks % TimeSpan.TicksPerMinute * 0.0000001m))
                    .ToString()
                    .Substring(1)
                    .TrimEnd('0')
                    .TrimEnd('.'),
            call.Arguments[0]
        );
    }

    // The date, "T", the time, "Z": a datetime is a timestamp in UTC inside the
    // statement.
    public static Expression Datetime(MethodCallExpression call)
    {
        return Shape.Of(
            (DateTime moment) =>
                (
                    10000
                    + (
                        moment.Year >= 1 && moment.Year <= 9999
                            ? moment.Year
                            : int.Parse(OutOfRange, NumberStyles.Integer, Invariant)
                    )
                )
                    .ToString()
                    .Substring(1)
                + "-"
                + (100 + moment.Month).ToString().Substring(1)
                + "-"
                + (100 + moment.Day).ToString().Substring(1)
                + "T"
                + (100 + moment.Hour).ToString().Substring(1)
                + ":"
                + (100 + moment.Minute).ToString().Substring(1)
                + ":"
                + (100m + (moment.Ticks % TimeSpan.TicksPerMinute * 0.0000001m))
                    .ToString()
                    .Substring(1)
                    .TrimEnd('0')
                    .TrimEnd('.')
                + "Z",
            call.Arguments[0]
        );
    }

    public static Expression AsInteger(MethodCallExpression call)
    {
        return Read(
            call,
            Spelling.Integer,
            text => long.Parse(text, NumberStyles.Integer, Invariant),
            "Not an integer literal"
        );
    }

    public static Expression AsDecimal(MethodCallExpression call)
    {
        return Read(
            call,
            Spelling.Decimal,
            text => decimal.Parse(text, NumberStyles.Number, Invariant),
            "Not a decimal literal"
        );
    }

    public static Expression AsBoolean(MethodCallExpression call)
    {
        return Read(
            call,
            Spelling.Boolean,
            text => bool.Parse(text),
            "Not a boolean literal"
        );
    }

    public static Expression AsDate(MethodCallExpression call)
    {
        return Read(
            call,
            Spelling.Date,
            text => DateOnly.Parse(text, Invariant),
            "Not a date literal"
        );
    }

    public static Expression AsTime(MethodCallExpression call)
    {
        return Read(
            call,
            Spelling.Time,
            text => TimeOnly.Parse(text, Invariant),
            "Not a time literal"
        );
    }

    // A date, "T", a time and "Z", read apart. The time ends where the only "Z"
    // stands, as the length of the text says.
    public static Expression AsDatetime(MethodCallExpression call)
    {
        ParameterExpression text = Expression.Parameter(typeof(string), "text");
        Expression date = Shape.Of((string value) => value.Substring(0, 10), text);
        Expression time = Shape.Of(
            (string value) => value.Substring(11).Replace("Z", ""),
            text
        );
        Expression<Func<string, bool>> ends = value =>
            value.Length >= 20
            && value.Substring(10, 1) == "T"
            && value.EndsWith('Z')
            && value.Length == value.Substring(11).Replace("Z", "").Length + 12;

        Expression<Func<string, string, DateTime>> instant = (day, clock) =>
            DateOnly
                .Parse(day, Invariant)
                .ToDateTime(TimeOnly.Parse(clock, Invariant), DateTimeKind.Utc);

        return Read(
            call,
            Expression.Lambda<Func<string, bool>>(
                Expression.AndAlso(
                    Shape.Of(ends, text),
                    Expression.AndAlso(
                        Shape.Of(Spelling.Date, date),
                        Shape.Of(Spelling.Time, time)
                    )
                ),
                text
            ),
            Expression.Lambda<Func<string, DateTime>>(
                Shape.Of(instant, date, time),
                text
            ),
            "Not a datetime literal"
        );
    }

    public static Expression AsUuid(MethodCallExpression call)
    {
        return Read(call, Spelling.Uuid, text => Guid.Parse(text), "Not a uuid literal");
    }

    private const string OutOfRange = "a year outside 0001 to 9999";

    // as... of a text and tryAs... of one that may be null, told apart by the
    // type of the call: a text that is a literal is read; of any other tryAs...
    // is null, as it is of null, and as... reads the message, which fails.
    private static ConditionalExpression Read<T>(
        MethodCallExpression call,
        Expression<Func<string, bool>> spelled,
        Expression<Func<string, T>> read,
        string message
    )
        where T : struct
    {
        Expression text = call.Arguments[0];
        Expression value = Shape.Of(read, text);

        return call.Type == typeof(T)
            ? Expression.Condition(
                Shape.Of(spelled, text),
                value,
                Shape.Of(read, Expression.Constant(message))
            )
            : Expression.Condition(
                Shape.Of(spelled, text),
                Expression.Convert(value, call.Type),
                Expression.Constant(null, call.Type)
            );
    }
}
