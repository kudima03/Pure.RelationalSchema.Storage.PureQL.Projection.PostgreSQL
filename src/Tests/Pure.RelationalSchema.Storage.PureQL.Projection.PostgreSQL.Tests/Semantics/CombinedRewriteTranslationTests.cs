using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// Operators rewritten by different rules in one expression, over the rows of
// a window: each rule takes what the others have written, so the statement
// has exactly the result in memory, or the query stays there where one of
// them needs digits PostgreSQL does not hold. Needs Docker.
public sealed class CombinedRewriteTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private readonly PostgreSqlDatabase _database = database;

    private static string Id { get; } = Field("id");

    private static string Amount { get; } = Field("amount");

    private static string Frame { get; } =
        $$"""{"orderBy": [{"expression": {{Id}}}], "frame": {"preceding": 2} }""";

    // "10001" for the id 1.
    private static string Padded { get; } =
        Op(
            "padEnd",
            "string",
            false,
            ("operand", Op("asString", "string", false, ("operand", Id))),
            ("length", Literal("integer", "5")),
            ("fill", Literal("string", "\"0\""))
        );

    public static TheoryData<string> Translated =>
        [
            Over(
                "average",
                "decimal",
                false,
                Op("asDecimal", "decimal", false, ("operand", Padded))
            ),
            Over(
                "varianceSample",
                "decimal",
                true,
                Op("asDecimal", "decimal", false, ("operand", Padded))
            ),
            Over("average", "decimal", true, Truncated("1")),
            Over("variancePopulation", "decimal", true, Truncated("1")),
            Over(
                "average",
                "decimal",
                true,
                Op("week", "integer", true, ("operand", Field("day")))
            ),
            Op(
                "asString",
                "string",
                true,
                ("operand", Over("average", "datetime", true, Field("at")))
            ),
            Op(
                "round",
                "decimal",
                true,
                ("operand", Over("average", "decimal", true, Amount)),
                ("digits", Over("min", "integer", false, Id))
            ),
            Op(
                "subtract",
                "decimal",
                false,
                (
                    "values",
                    $"[{Over("variancePopulation", "decimal", false, Id)}, "
                        + $"{Over("average", "decimal", false, Id)}]"
                )
            ),
        ];

    [Theory]
    [MemberData(nameof(Translated))]
    public void RulesTakeWhatTheOthersHaveWritten(string expression)
    {
        _ = Translation.Translated(_database, Valued(expression));
    }

    // truncate to computed digits divides, as far as the average and the
    // statistics can tell, and the text of a statistic has no computation of
    // its own (Decimals).
    public static TheoryData<string> Kept =>
        [
            Over("average", "decimal", true, Truncated(null)),
            Over("variancePopulation", "decimal", true, Truncated(null)),
            Op(
                "asString",
                "string",
                true,
                ("operand", Over("variancePopulation", "decimal", true, Amount))
            ),
            Op("asString", "string", true, ("operand", Truncated("1"))),
        ];

    [Theory]
    [MemberData(nameof(Kept))]
    public void DigitsNoRuleCanTellRunInMemory(string expression)
    {
        _ = Translation.Refused(_database, Valued(expression));
    }

    // amount truncated to literal digits, or to those of the row's id.
    private static string Truncated(string? digits)
    {
        return Op(
            "truncate",
            "decimal",
            true,
            ("operand", Amount),
            ("digits", digits is null ? Id : Literal("integer", digits))
        );
    }

    private static string Over(string name, string type, bool nullable, string selector)
    {
        return $$"""
            {"operator": "{{name}}", "type": {{Type(type, nullable)}},
             "selector": {{selector}}, "over": {{Frame}} }
            """;
    }

    private static string Op(
        string name,
        string type,
        bool nullable,
        params (string Name, string Value)[] operands
    )
    {
        return $$"""{"operator": "{{name}}", "type": {{Type(type, nullable)}}, """
            + string.Join(
                ", ",
                operands.Select(operand => $"\"{operand.Name}\": {operand.Value}")
            )
            + "}";
    }
}
