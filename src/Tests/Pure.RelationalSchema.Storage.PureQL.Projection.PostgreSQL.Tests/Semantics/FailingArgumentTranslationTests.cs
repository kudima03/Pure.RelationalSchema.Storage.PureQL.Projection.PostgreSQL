using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using PureQL.CSharp.Model;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// Digits of round and truncate that read no row and have no value, as computing
// them fails: the specification computes them for the rows that evaluate the
// function only, so a query where no row does is no error. The statement needs
// their value beforehand, so such a query runs in memory, but for the round of a
// decimal half away from zero, whose digits PostgreSQL computes in the row where
// it computes them at all. Needs Docker.
public sealed class FailingArgumentTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private readonly PostgreSqlDatabase _database = database;

    public static TheoryData<string, string, string> Functions
    {
        get
        {
            string[] digits =
            [
                Operands("modulo", "left", Integer("1"), "right", Integer("0")),
                Operands("integerDivide", "left", Integer("1"), "right", Integer("0")),
                $$"""{"operator": "multiply", "type": {{Type("integer")}}, "values": [{{Integer(
                    "9223372036854775807"
                )}}, {{Integer("2")}}]}""",
                $$"""{"operator": "asInteger", "type": {{Type("integer")}}, "operand": {{Literal(
                    "string",
                    "\"x\""
                )}} }""",
            ];
            TheoryData<string, string, string> data = [];

            foreach (string places in digits)
            {
                foreach (string type in new[] { "decimal", "integer" })
                {
                    data.Add("round", type, places);
                    data.Add("truncate", type, places);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Functions))]
    public void FunctionNoRowEvaluatesIsNoError(
        string function,
        string type,
        string digits
    )
    {
        string operand = Operand(type);
        string call = Operands(function, "operand", operand, "digits", digits, type);
        string never = Compare("lessThan", Field("id"), Integer("0"));

        Func<PostgreSqlDatabase, PureQLQuery, IReadOnlyList<string>> run =
            function == "round"
            && type == "decimal"
            && !digits.Contains("asInteger", StringComparison.Ordinal)
                ? Translation.Translated
                : Translation.Refused;

        _ = Assert.Single(run(_database, Where(never, call)));
        _ = run(
            _database,
            Valued(
                $$"""{"operator": "if", "type": {{Type(type)}}, "condition": {{never}}, "then": {{call}}, "else": {{operand}} }"""
            )
        );
    }

    [Theory]
    [MemberData(nameof(Functions))]
    public void FunctionARowEvaluatesFails(string function, string type, string digits)
    {
        string operand = Operand(type);

        Translation.Fails(
            _database,
            Valued(Operands(function, "operand", operand, "digits", digits, type))
        );
    }

    // A value of the row: its id, and a half for a decimal.
    private static string Operand(string type)
    {
        return type == "integer"
            ? Field("id")
            : $$"""{"operator": "add", "type": {{Type(type)}}, "values": [{{Field("id")}}, {{Literal(type, "\"0.5\"")}}]}""";
    }

    private static PureQLQuery Where(string condition, string value)
    {
        return Query(
            $$"""
            {
              "from": {"entity": "t.readings"},
              "where": {{condition}},
              "select": [{"alias": "value", "expression": {{value}} }]
            }
            """
        );
    }

    private static string Integer(string value)
    {
        return Literal("integer", value);
    }

    private static string Compare(string name, string left, string right)
    {
        return Operands(name, "left", left, "right", right, "boolean");
    }

    private static string Operands(
        string name,
        string first,
        string left,
        string second,
        string right,
        string type = "integer"
    )
    {
        return $$"""{"operator": "{{name}}", "type": {{Type(type)}}, "{{first}}": {{left}}, "{{second}}": {{right}} }""";
    }
}
