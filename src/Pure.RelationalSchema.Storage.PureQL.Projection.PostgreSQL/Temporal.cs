using System.Linq.Expressions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The parts and periods of dates and times without a zone, the ISO week, the
// months between and a time from parts, built from the parts PostgreSQL
// extracts (EXTRACT, as integers), its date and interval arithmetic and the
// constructors the translator writes as MAKE_DATE, MAKE_TIME and
// MAKE_TIMESTAMP, which fail for a part out of range: a datetime is
// read and built in UTC, as a timestamp holds it, and of the kind Utc, as
// every datetime of a tree is: one value of two kinds (a coalesce, a column
// of a union) is a column of no type to the translator.
internal static class Temporal
{
    // quarter: (month - 1) / 3 + 1, in integers.
    public static Expression Quarter(MethodCallExpression call)
    {
        return Expression.Convert(
            Expression.Add(
                Expression.Divide(
                    Expression.Subtract(Part(call.Arguments[0], "Month"), One),
                    Expression.Constant(3)
                ),
                One
            ),
            typeof(long)
        );
    }

    // dayOfWeek: Monday 1 to Sunday 7, from the day of the week counted from
    // Sunday, 0.
    public static Expression DayOfWeek(MethodCallExpression call)
    {
        return Expression.Convert(
            Expression.Add(FromMonday(call.Arguments[0]), One),
            typeof(long)
        );
    }

    // week: the ISO week is the one its Thursday is in, counted from the
    // first Thursday of the year: (day of the year of the Thursday - 1) / 7
    // + 1.
    public static Expression Week(MethodCallExpression call)
    {
        return Expression.Convert(
            Expression.Add(
                Expression.Divide(
                    Expression.Subtract(
                        Part(Thursday(call.Arguments[0]), "DayOfYear"),
                        One
                    ),
                    Expression.Constant(7)
                ),
                One
            ),
            typeof(long)
        );
    }

    // weekYear: the year of the Thursday of the ISO week.
    public static Expression WeekYear(MethodCallExpression call)
    {
        return Expression.Convert(
            Part(Thursday(call.Arguments[0]), "Year"),
            typeof(long)
        );
    }

    // The whole months from right to left: those from the earlier to the
    // later, negative when left is the earlier.
    public static Expression DiffMonths(MethodCallExpression call)
    {
        Expression left = call.Arguments[0];
        Expression right = call.Arguments[1];

        return Expression.Convert(
            Expression.Condition(
                Expression.GreaterThanOrEqual(left, right),
                Months(right, left),
                Expression.Negate(Months(left, right))
            ),
            typeof(long)
        );
    }

    // timeFromParts: the time of the hour and the minute plus the second,
    // rounded half away from zero to a microsecond, as an exact number of
    // ticks. MAKE_TIME fails for an hour and a minute out of range, and is
    // given the minute -1 where the second is below 0, also one that rounds
    // to 0, or is 60 once rounded.
    public static Expression TimeFromParts(MethodCallExpression call)
    {
        Expression second = call.Arguments[2];
        Expression rounded = Expression.Call(
            typeof(Math).GetMethod(
                nameof(Math.Round),
                [typeof(decimal), typeof(int), typeof(MidpointRounding)]
            )!,
            second,
            Expression.Constant(6),
            Expression.Constant(MidpointRounding.AwayFromZero)
        );
        Expression minute = Expression.Condition(
            Expression.AndAlso(
                Expression.GreaterThanOrEqual(second, Expression.Constant(0m)),
                Expression.LessThan(rounded, Expression.Constant(60m))
            ),
            Expression.ConvertChecked(call.Arguments[1], typeof(int)),
            Expression.Constant(-1)
        );

        return Expression.Call(
            Expression.New(
                typeof(TimeOnly).GetConstructor([typeof(int), typeof(int)])!,
                Expression.ConvertChecked(call.Arguments[0], typeof(int)),
                minute
            ),
            typeof(TimeOnly).GetMethod(nameof(TimeOnly.Add), [typeof(TimeSpan)])!,
            Expression.Call(
                typeof(TimeSpan).GetMethod(nameof(TimeSpan.FromTicks), [typeof(long)])!,
                Expression.Convert(
                    Expression.Multiply(
                        rounded,
                        Expression.Constant((decimal)TimeSpan.TicksPerSecond)
                    ),
                    typeof(long)
                )
            )
        );
    }

    // microsecond: the fraction of the second in microseconds, its
    // milliseconds and the microseconds of the millisecond.
    public static Expression Microsecond(MethodCallExpression call)
    {
        return Expression.Convert(
            Expression.Add(
                Expression.Multiply(
                    Part(call.Arguments[0], "Millisecond"),
                    Expression.Constant(1000)
                ),
                Part(call.Arguments[0], "Microsecond")
            ),
            typeof(long)
        );
    }

    public static Expression StartOfYear(MethodCallExpression call)
    {
        Expression operand = call.Arguments[0];
        return Day(operand, Part(operand, "Year"), One, One);
    }

    // The first day of January, April, July or October: month - (month - 1)
    // % 3.
    public static Expression StartOfQuarter(MethodCallExpression call)
    {
        Expression operand = call.Arguments[0];
        Expression month = Part(operand, "Month");

        return Day(
            operand,
            Part(operand, "Year"),
            Expression.Subtract(
                month,
                Expression.Modulo(Expression.Subtract(month, One), Expression.Constant(3))
            ),
            One
        );
    }

    public static Expression StartOfMonth(MethodCallExpression call)
    {
        Expression operand = call.Arguments[0];
        return Day(operand, Part(operand, "Year"), Part(operand, "Month"), One);
    }

    // The Monday on or before the day: the day less the days since Monday.
    public static Expression StartOfWeek(MethodCallExpression call)
    {
        Expression operand = call.Arguments[0];
        Expression day =
            operand.Type == typeof(DateTime)
                ? Expression.Property(operand, nameof(DateTime.Date))
                : operand;

        return Expression.Call(
            day,
            operand.Type.GetMethod(
                nameof(DateOnly.AddDays),
                [operand.Type == typeof(DateTime) ? typeof(double) : typeof(int)]
            )!,
            operand.Type == typeof(DateTime)
                ? Expression.Convert(
                    Expression.Negate(FromMonday(operand)),
                    typeof(double)
                )
                : Expression.Negate(FromMonday(operand))
        );
    }

    // Midnight of the day.
    public static Expression StartOfDay(MethodCallExpression call)
    {
        return Expression.Property(call.Arguments[0], nameof(DateTime.Date));
    }

    public static Expression StartOfHour(MethodCallExpression call)
    {
        return Clock(call.Arguments[0], "Hour");
    }

    public static Expression StartOfMinute(MethodCallExpression call)
    {
        return Clock(call.Arguments[0], "Hour", "Minute");
    }

    public static Expression StartOfSecond(MethodCallExpression call)
    {
        return Clock(call.Arguments[0], "Hour", "Minute", "Second");
    }

    private static ConstantExpression One { get; } = Expression.Constant(1);

    private static Expression Part(Expression operand, string name)
    {
        return Expression.Property(operand, name);
    }

    // The days since Monday: (day of the week + 6) % 7.
    private static Expression FromMonday(Expression operand)
    {
        return Expression.Modulo(
            Expression.Add(
                Expression.Convert(Part(operand, "DayOfWeek"), typeof(int)),
                Expression.Constant(6)
            ),
            Expression.Constant(7)
        );
    }

    // The Thursday of the ISO week of a date: 0001-01-01 is a Monday, so the
    // whole weeks since it are added to its Thursday. It is a date also for
    // the last day, 9999-12-31, a Friday.
    private static Expression Thursday(Expression operand)
    {
        ConstantExpression week = Expression.Constant(7);

        return Expression.Call(
            Expression.Constant(new DateOnly(1, 1, 4)),
            typeof(DateOnly).GetMethod(nameof(DateOnly.AddDays), [typeof(int)])!,
            Expression.Multiply(
                Expression.Divide(Part(operand, nameof(DateOnly.DayNumber)), week),
                week
            )
        );
    }

    // The largest number of months that, added to a date or a datetime with
    // the day clamped to the end of the month, give one not later than
    // another, which is not earlier: the calendar months between the two,
    // less one when they lead past it.
    private static Expression Months(Expression from, Expression to)
    {
        Expression months = Expression.Subtract(Month(to), Month(from));

        return Expression.Subtract(
            months,
            Expression.Condition(
                Expression.GreaterThan(
                    Expression.Call(
                        from,
                        from.Type.GetMethod(nameof(DateOnly.AddMonths), [typeof(int)])!,
                        months
                    ),
                    to
                ),
                One,
                Zero
            )
        );
    }

    // The calendar months since the year 0: year * 12 + month.
    private static Expression Month(Expression operand)
    {
        return Expression.Add(
            Expression.Multiply(Part(operand, "Year"), Expression.Constant(12)),
            Part(operand, "Month")
        );
    }

    private static ConstantExpression Zero { get; } = Expression.Constant(0);

    // A day of the operand's type, a date or midnight of a datetime.
    private static Expression Day(
        Expression operand,
        Expression year,
        Expression month,
        Expression day
    )
    {
        return operand.Type == typeof(DateTime)
            ? Instant(year, month, day, Zero, Zero, Zero)
            : Expression.New(
                typeof(DateOnly).GetConstructor([typeof(int), typeof(int), typeof(int)])!,
                year,
                month,
                day
            );
    }

    // new DateTime(year, month, day, hour, minute, second, DateTimeKind.Utc).
    private static Expression Instant(params Expression[] parts)
    {
        return Expression.New(
            typeof(DateTime).GetConstructor([
                typeof(int),
                typeof(int),
                typeof(int),
                typeof(int),
                typeof(int),
                typeof(int),
                typeof(DateTimeKind),
            ])!,
            [.. parts, Expression.Constant(DateTimeKind.Utc)]
        );
    }

    // The time or the datetime with its clock parts after the named ones zero:
    // new TimeOnly(hour, minute, second) or new DateTime(year, month, day,
    // hour, minute, second, DateTimeKind.Utc).
    private static Expression Clock(Expression operand, params string[] parts)
    {
        string[] clock = ["Hour", "Minute", "Second"];
        Expression[] kept =
        [
            .. clock.Select(part => parts.Contains(part) ? Part(operand, part) : Zero),
        ];

        return operand.Type == typeof(TimeOnly)
            ? Expression.New(
                typeof(TimeOnly).GetConstructor([typeof(int), typeof(int), typeof(int)])!,
                kept
            )
            : Instant([
                Part(operand, "Year"),
                Part(operand, "Month"),
                Part(operand, "Day"),
                .. kept,
            ]);
    }
}
