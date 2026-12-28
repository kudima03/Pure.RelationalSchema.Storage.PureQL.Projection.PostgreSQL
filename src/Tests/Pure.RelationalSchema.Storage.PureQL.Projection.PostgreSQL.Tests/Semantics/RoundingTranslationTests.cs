using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using PureQL.CSharp.Model;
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

    // round to digits below 0 of a value within half a unit of 10^28 reaches it,
    // which is an error, also where the rounded value is only compared.
    [Theory]
    [InlineData("round", "9999999999999999999999999999", "-1")]
    [InlineData("roundEven", "9999999999999999999999999999", "-1")]
    [InlineData("round", "-9999999999999999999999999995", "-1")]
    [InlineData("roundEven", "9999999999999999999999999995", "-1")]
    [InlineData("round", "9500000000000000000000000000", "-27")]
    [InlineData("round", "5000000000000000000000000000", "-28")]
    [InlineData("roundEven", "5000000000000000000000000001", "-28")]
    public void RoundThatReaches10To28Fails(string function, string value, string digits)
    {
        string rounded = Rounding(function, Row(value), digits);

        Translation.Fails(_database, Valued(rounded));
        Translation.Fails(_database, Filtered(rounded));
    }

    [Theory]
    [InlineData("round", "9999999999999999999999999994", "-1")]
    [InlineData("roundEven", "-9999999999999999999999999994", "-1")]
    [InlineData("round", "9499999999999999999999999999", "-27")]
    [InlineData("round", "4999999999999999999999999999", "-28")]
    [InlineData("roundEven", "5000000000000000000000000000", "-28")]
    public void RoundBelow10To28IsKept(string function, string value, string digits)
    {
        string rounded = Rounding(function, Row(value), digits);

        _ = Translation.Translated(_database, Valued(rounded));
        _ = Translation.Translated(_database, Filtered(rounded));
    }

    // The check of each rounding reads its operand without the checks inside it.
    [Fact]
    public void RoundOfRoundsFailsWhereAnInnerOneDoes()
    {
        string rounded = Row("9999999999999999999999999999");

        for (int level = 0; level < 12; level++)
        {
            rounded = Rounding("round", rounded, "-1");
        }

        Translation.Fails(_database, Filtered(rounded));
    }

    // The ids of the readings whose value is not 0.
    private static PureQLQuery Filtered(string value)
    {
        return Query(
            $$"""
            {
              "from": {"entity": "t.readings"},
              "where": {{Compare("notEqual", value, Dec("0"))}},
              "select": [{"alias": "id", "expression": {{Field("id")}} }],
              "orderBy": [{"expression": {{Field("id")}} }]
            }
            """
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
