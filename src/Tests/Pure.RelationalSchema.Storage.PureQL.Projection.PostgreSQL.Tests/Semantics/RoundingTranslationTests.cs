using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// round and truncate of a decimal with many digits to literal digits, whose
// value PostgreSQL fills with zeros up to the places it is rounded to: more
// digits than a decimal is read with where the value has many before its point.
// The operand reads the row, so nothing is computed beforehand. Needs Docker.
public sealed class RoundingTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private readonly PostgreSqlDatabase _database = database;

    public static TheoryData<string, string, string> Places
    {
        get
        {
            TheoryData<string, string, string> data = [];

            foreach (
                string value in new[]
                {
                    "12345678901234.56789012345678",
                    "-1234567890123456789012345.5",
                    "9999999999999999999999999999",
                    "0.0000000000000000000000000001",
                    "100",
                }
            )
            {
                foreach (
                    string digits in new[] { "1", "2", "16", "20", "27", "28", "30" }
                )
                {
                    data.Add("round", value, digits);
                    data.Add("roundEven", value, digits);
                    data.Add("truncate", value, digits);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Places))]
    public void ManyDigitsToLiteralPlacesAreRead(
        string function,
        string value,
        string digits
    )
    {
        _ = Translation.Translated(
            _database,
            Valued(Rounding(function, Row(value), digits))
        );
    }

    // A quotient has no zeros after its point, and one of 100 has them before it.
    [Theory]
    [InlineData("round")]
    [InlineData("roundEven")]
    [InlineData("truncate")]
    public void QuotientKeepsTheZerosBeforeItsPoint(string function)
    {
        _ = Translation.Translated(
            _database,
            Valued(Rounding(function, Arithmetic("divide", Row("300"), Dec("3")), "2"))
        );
    }

    private static string Rounding(string function, string operand, string digits)
    {
        string mode = function == "roundEven" ? "\"mode\": \"halfEven\", " : "";
        string name = function == "truncate" ? function : "round";

        return $$"""{"operator": "{{name}}", "type": {{Type("decimal")}}, {{mode}}"operand": {{operand}}, "digits": {{Literal("integer", digits)}} }""";
    }

    // A decimal the row gives: the value where the id is above 0 (every row),
    // otherwise 0.
    private static string Row(string value)
    {
        return $$"""{"operator": "if", "type": {{Type("decimal")}}, "condition": {{Compare("greaterThan", Field("id"), Literal("integer", "0"))}}, "then": {{Dec(value)}}, "else": {{Dec("0")}} }""";
    }

    private static string Dec(string value)
    {
        return Literal("decimal", "\"" + value + "\"");
    }

    private static string Arithmetic(string name, string left, string right)
    {
        return $$"""{"operator": "{{name}}", "type": {{Type("decimal")}}, "values": [{{left}}, {{right}}]}""";
    }

    private static string Compare(string comparison, string left, string right)
    {
        return $$"""{"operator": "{{comparison}}", "type": {{Type("boolean")}}, "left": {{left}}, "right": {{right}} }""";
    }
}
