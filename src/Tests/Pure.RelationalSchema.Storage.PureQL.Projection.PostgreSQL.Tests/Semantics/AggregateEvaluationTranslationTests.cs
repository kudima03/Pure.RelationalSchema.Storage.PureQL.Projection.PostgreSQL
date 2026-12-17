using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using PureQL.CSharp.Model;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// Aggregates of a grouped query whose selector may fail, over the readings:
// the specification evaluates an aggregate only where it is read (in the
// branch of an if a group takes) and first and last evaluate their selector
// only for the row they take, so a group that reads no failing value gives
// its result, in PostgreSQL as in memory. Needs Docker.
public sealed class AggregateEvaluationTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    // 2^63 / 6, rounded down: its product with an id up to 6 is a 64-bit
    // integer, with an id from 7 it is not.
    private const string SixthOfTheLargest = "1537228672809129301";

    private readonly PostgreSqlDatabase _database = database;

    // The group of n = 0 (and that of a null n) takes the branch that reads no
    // sum; every other group divides by its own n.
    [Fact(
        Skip = "PostgreSQL computes every aggregate of a group, also one in a "
            + "branch of if the group does not take. Issue #20"
    )]
    public void SumInABranchNotTakenIsNotComputed()
    {
        _ = Translation.Translated(
            _database,
            ByN(
                Coalesce(
                    Op(
                        "integerDivide",
                        "integer",
                        ("left", Literal("integer", "10")),
                        ("right", Field("n"))
                    )
                )
            )
        );
    }

    // The sum's selector fails for no row: the sum is computed in PostgreSQL
    // for every group, the branch not taken included.
    [Fact]
    public void SumThatCannotFailInABranchNotTakenIsTranslated()
    {
        _ = Translation.Translated(
            _database,
            ByN(
                Coalesce(
                    Op(
                        "multiply",
                        "integer",
                        (
                            "values",
                            "[" + Field("n") + ", " + Literal("integer", "2") + "]"
                        )
                    )
                )
            )
        );
    }

    // In the group of the ids from 6, the last by id descending is id 6, whose
    // product is a 64-bit integer; those of ids 7 to 10 are not.
    [Fact(
        Skip = "PostgreSQL evaluates the selector of first and last for every row of the "
            + "group, not only the row taken. Issue #20"
    )]
    public void LastEvaluatesItsSelectorOnlyForTheRowItTakes()
    {
        _ = Translation.Translated(_database, Taken("last", SixthOfTheLargest));
    }

    // In the group of the ids from 6, the first by id ascending is id 6.
    [Fact(
        Skip = "PostgreSQL evaluates the selector of first and last for every row of the "
            + "group, not only the row taken. Issue #20"
    )]
    public void FirstEvaluatesItsSelectorOnlyForTheRowItTakes()
    {
        _ = Translation.Translated(_database, Taken("first", SixthOfTheLargest));
    }

    // No product overflows: last is computed in PostgreSQL.
    [Fact]
    public void LastOfASelectorThatCannotFailIsTranslated()
    {
        _ = Translation.Translated(_database, Taken("last", "1000"));
    }

    // The product of id 6, a row last takes, overflows: the query fails in both.
    [Fact]
    public void LastWhoseTakenRowFailsFails()
    {
        Translation.Fails(_database, Taken("last", "1537228672809129302"));
    }

    // Grouped by n: n, and 0 where n is 0 or null, otherwise the sum of the
    // selector over the group.
    private static PureQLQuery ByN(string selector)
    {
        string key = $$"""{"key": "k", "type": {{Type("integer", true)}} }""";
        string zero = Literal("integer", "0");
        string untaken = Compare(
            "equal",
            Op(
                "coalesce",
                "integer",
                ("values", "[" + key + ", " + Literal("integer", "0") + "]")
            ),
            zero
        );
        string sum =
            $$"""{"operator": "sum", "type": {{Type(
            "integer"
        )}}, "selector": {{selector}}}""";

        return Query(
            $$"""
            {
              "from": {"entity": "t.readings"},
              "groupBy": [{"alias": "k", "expression": {{Field("n")}}}],
              "select": [
                {"alias": "n", "expression": {{key}}},
                {"alias": "value", "expression": {"operator": "if", "type": {{Type(
                "integer"
            )}}, "condition": {{untaken}}, "then": {{zero}}, "else": {{sum}}} }
              ],
              "orderBy": [{"column": "n"}]
            }
            """
        );
    }

    // Grouped by whether the id is below 6: first in the order of id, or last
    // in its reverse order, of factor · id.
    private static PureQLQuery Taken(string function, string factor)
    {
        string order =
            function == "first"
                ? "{\"expression\": " + Field("id") + "}"
                : "{\"expression\": " + Field("id") + ", \"direction\": \"desc\"}";
        string product = Op(
            "multiply",
            "integer",
            ("values", "[" + Literal("integer", factor) + ", " + Field("id") + "]")
        );

        return Query(
            $$"""
            {
              "from": {"entity": "t.readings"},
              "groupBy": [{"alias": "g", "expression": {{Compare(
                "lessThan",
                Field("id"),
                Literal("integer", "6")
            )}}}],
              "select": [
                {"alias": "g", "expression": {"key": "g", "type": {{Type("boolean")}} } },
                {"alias": "value", "expression": {"operator": "{{function}}",
                  "type": {{Type("integer")}}, "selector": {{product}},
                  "orderBy": [{{order}}]} }
              ],
              "orderBy": [{"column": "g"}]
            }
            """
        );
    }

    // The value, or 0 where it is null.
    private static string Coalesce(string value)
    {
        return Op(
            "coalesce",
            "integer",
            ("values", "[" + value + ", " + Literal("integer", "0") + "]")
        );
    }

    private static string Op(
        string name,
        string type,
        params (string Name, string Value)[] operands
    )
    {
        bool nullable = operands.Any(operand =>
            operand.Value.Contains("\"nullable\": true", StringComparison.Ordinal)
        );

        return "{\"operator\": \""
            + name
            + "\", \"type\": "
            + Type(type, nullable && name != "coalesce")
            + string.Concat(
                operands.Select(operand => $", \"{operand.Name}\": {operand.Value}")
            )
            + "}";
    }

    private static string Compare(string comparison, string left, string right)
    {
        return $$"""{"operator": "{{comparison}}", "type": {"name": "boolean"}, "left": {{left}}, "right": {{right}}}""";
    }
}
