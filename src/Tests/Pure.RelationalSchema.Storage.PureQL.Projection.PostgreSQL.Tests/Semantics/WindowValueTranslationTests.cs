using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// The aggregates of a window PostgreSQL has no window function for: first and
// last in an order of their own, and min and max of strings,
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
