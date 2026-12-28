using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// The aggregates of a window PostgreSQL has no window function for: first and
// last in an order of their own, min and max of strings, and countDistinct,
// over every form of a frame, with a predicate and without.
// Needs Docker.
public sealed class WindowValueTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private readonly PostgreSqlDatabase _database = database;

    private const string Keys = "\"orderBy\": [KEY(n), KEY(id)]";

    // Windows over n, whose rows are peers and null, and over id.
    public static TheoryData<string> Windows =>
        [
            "{\"partitionBy\": [FIELD(grp)]}",
            "{" + Keys + ", \"frame\": {\"preceding\": 1}}",
            "{" + Keys + ", \"frame\": {\"preceding\": 1, \"following\": 2}}",
            "{" + Keys + ", \"frame\": {\"preceding\": \"all\"}}",
            "{" + Keys + ", \"frame\": {\"preceding\": \"all\", \"following\": 1}}",
            "{\"partitionBy\": [FIELD(grp)], "
                + Keys
                + ", \"frame\": {\"following\": \"all\"}}",
            "{\"orderBy\": [KEY(n)], \"range\": {\"preceding\": \"all\"}}",
            "{\"orderBy\": [DESC(n)], \"range\": {\"following\": \"all\"}}",
            "{\"orderBy\": [KEY(day)], \"range\": {\"following\": {\"months\": 1}}}",
            "{\"orderBy\": [DESC(day)], \"range\": {\"following\": \"all\"}}",
        ];

    private const string TwoUnits =
        "{\"orderBy\": [KEY(day)], "
        + "\"range\": {\"preceding\": {\"days\": 40}, \"following\": {\"months\": 1}}}";

    [Theory]
    [MemberData(nameof(Windows))]
    [InlineData(TwoUnits)]
    public void FirstAndLastTakeAnyOrderAndPredicate(string over)
    {
        foreach (string name in new[] { "first", "last" })
        {
            foreach (string order in new[] { "KEY(id)", "DESC(label)", "KEY(amount)" })
            {
                string keys = order == "KEY(amount)" ? order + ", DESC(id)" : order;

                Translated(name, "decimal", "amount", $"\"orderBy\": [{keys}]", over);
                Translated(name, "string", "grp", $"\"orderBy\": [{keys}]", over);
            }
        }
    }

    // An order that reads no row is none: the first of peers, here all alike.
    [Theory]
    [InlineData("{\"partitionBy\": [FIELD(id)]}")]
    [InlineData(
        "{\"partitionBy\": [FIELD(id)], \"orderBy\": [KEY(n)], \"frame\": {\"preceding\": 1}}"
    )]
    public void FirstInNoOrderIsTranslated(string over)
    {
        string order = $"\"orderBy\": [{{\"expression\": {Literal("integer", "7")}}}]";

        foreach (string name in new[] { "first", "last" })
        {
            Translated(name, "decimal", "amount", order, over);
        }
    }

    [Theory]
    [MemberData(nameof(Windows))]
    [InlineData(TwoUnits)]
    public void ExtremeOfStringsIsByCodePoint(string over)
    {
        foreach (string name in new[] { "min", "max" })
        {
            Translated(name, "string", "label", null, over);
            Translated(name, "string", "grp", null, over);
        }
    }

    [Theory]
    [MemberData(nameof(Windows))]
    public void DistinctValuesOfAFrameAreCounted(string over)
    {
        foreach (string field in new[] { "n", "grp", "amount", "day", "at", "uid" })
        {
            Translated("countDistinct", "integer", field, null, over);
        }
    }

    // The predicate is null, so not true, in the reading the selector fails in:
    // NULL AND a condition evaluates the condition, and the aggregate does not.
    [Theory]
    [MemberData(nameof(Windows))]
    public void SelectorIsNotEvaluatedWhereThePredicateIsNull(string over)
    {
        string selector = Operation(
            "integerDivide",
            Type("integer"),
            $"\"left\": {Literal("integer", "10")}, \"right\": {Operation(
                "subtract",
                Type("integer"),
                $"\"values\": [{Field("id")}, {Literal("integer", "3")}]"
            )}"
        );
        string predicate = Operation(
            "greaterThan",
            Type("boolean"),
            $"\"left\": {Field("n")}, \"right\": {Literal("integer", "0")}"
        );

        foreach (
            (string name, string type) in new[]
            {
                ("countDistinct", Type("integer")),
                ("average", Type("decimal", true)),
                ("variancePopulation", Type("decimal", true)),
            }
        )
        {
            _ = Translation.Translated(
                _database,
                Valued(
                    Operation(
                        name,
                        type,
                        $"\"selector\": {selector}, \"predicate\": {predicate}, \"over\": {Written(over)}"
                    )
                )
            );
        }
    }

    // The two sides of such a range hold values of each other's.
    [Fact]
    public void DistinctValuesOfARangeOfTwoUnitsAreCountedInMemory()
    {
        _ = Translation.Refused(
            _database,
            Valued(Function("countDistinct", "integer", "n", null, TwoUnits, false))
        );
    }

    private void Translated(
        string name,
        string type,
        string field,
        string? operands,
        string over
    )
    {
        foreach (bool filtered in new[] { false, true })
        {
            _ = Translation.Translated(
                _database,
                Valued(Function(name, type, field, operands, over, filtered))
            );
        }
    }

    private static string Operation(string name, string type, string operands)
    {
        return $"{{\"operator\": \"{name}\", \"type\": {type}, {operands}}}";
    }

    private static string Function(
        string name,
        string type,
        string field,
        string? operands,
        string over,
        bool filtered
    )
    {
        bool nullable =
            name is not ("countDistinct" or "concatAll")
            && (filtered || field != "label");
        string predicate =
            $", \"predicate\": {{\"operator\": \"greaterThan\", \"type\": {Type("boolean")}, \"left\": {Field("n")}, \"right\": {Literal("integer", "0")}}}";

        return $"{{\"operator\": \"{name}\", \"type\": {Type(type, nullable)}, \"selector\": {Field(field)}"
            + (filtered ? predicate : string.Empty)
            + (operands is null ? string.Empty : ", " + Written(operands))
            + $", \"over\": {Written(over)}}}";
    }

    // KEY(field), DESC(field) and FIELD(field) in JSON.
    private static string Written(string text)
    {
        foreach (string field in new[] { "id", "grp", "n", "amount", "day", "label" })
        {
            text = text.Replace(
                    $"KEY({field})",
                    $"{{\"expression\": {Field(field)}}}",
                    StringComparison.Ordinal
                )
                .Replace(
                    $"DESC({field})",
                    $"{{\"expression\": {Field(field)}, \"direction\": \"desc\"}}",
                    StringComparison.Ordinal
                )
                .Replace($"FIELD({field})", Field(field), StringComparison.Ordinal);
        }

        return text;
    }
}
