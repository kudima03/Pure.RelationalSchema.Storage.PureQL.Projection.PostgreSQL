using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using PureQL.CSharp.Model;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// Powers, roots, logarithms and trigonometry, rounded once to 28 digits by
// PostgreSqlNumeric: over a thousand pairs of decimals, read and written,
// filtered and sorted by, aggregated and computed with, and at the ends of what a
// decimal holds and of what a function is defined for. Needs Docker.
public sealed class PowerTranslationTests(ConversionDatabase database)
    : IClassFixture<ConversionDatabase>
{
    private const string Smallest = "0.0000000000000000000000000001";

    private const string Largest = "9999999999999999999999999999";

    private readonly ConversionDatabase _database = database;

    private static string Id { get; } = Source("id", "integer");

    private static string Left { get; } = Amount("left");

    private static string Right { get; } = Amount("right");

    // A number above 0, one from -1 to 1 and one below 50.
    private static string Positive { get; } =
        Op(
            "greatest",
            ("values", $"[{Op("abs", ("operand", Left))}, {Dec("0.0000000001")}]")
        );

    private static string Unit { get; } =
        Op("divide", ("values", $"[{Op("sin", ("operand", Right))}, {Dec("1.5")}]"));

    private static string Short { get; } =
        Op("modulo", ("left", Left), ("right", Dec("50")));

    public static TheoryData<string, string> Functions =>
        new()
        {
            { "sqrt", Op("sqrt", ("operand", Positive)) },
            { "exp", Op("exp", ("operand", Short)) },
            { "ln", Op("ln", ("operand", Positive)) },
            { "log10", Op("log10", ("operand", Positive)) },
            {
                "log",
                Op(
                    "log",
                    ("operand", Positive),
                    (
                        "base",
                        Op(
                            "add",
                            ("values", $"[{Op("abs", ("operand", Right))}, {Dec("1.5")}]")
                        )
                    )
                )
            },
            { "power", Op("power", ("operand", Positive), ("exponent", Unit)) },
            { "sin", Op("sin", ("operand", Left)) },
            { "cos", Op("cos", ("operand", Left)) },
            { "tan", Op("tan", ("operand", Left)) },
            { "asin", Op("asin", ("operand", Unit)) },
            { "acos", Op("acos", ("operand", Unit)) },
            { "atan", Op("atan", ("operand", Left)) },
            { "atan2", Op("atan2", ("y", Left), ("x", Right)) },
        };

    [Theory]
    [MemberData(nameof(Functions))]
    public void FunctionHasTheDigitsOfTheSpecification(string name, string value)
    {
        Assert.NotEmpty(name);

        string text = Op("asString", "string", ("operand", value));
        string half = Op("divide", ("values", $"[{value}, {Dec("2")}]"));
        string group = Op("modulo", "integer", ("left", Id), ("right", Integer("97")));

        _ = Translation.Translated(
            _database,
            Selected(
                $$"""{"alias": "v", "expression": {{value}} }, {"alias": "t", "expression": {{text}} }""",
                $$"""{"expression": {{value}} }, {"expression": {{Id}} }""",
                "\"where\": "
                    + Op("greaterThan", "boolean", ("left", value), ("right", half))
                    + ","
            )
        );
        _ = Translation.Translated(
            _database,
            Selected(
                $$"""{"alias": "g", "expression": {"key": "g", "type": {{Type("integer")}} } }, {"alias": "v", "expression": {{Op("sum", ("selector", value))}} }, {"alias": "a", "expression": {{Op("average", ("selector", value))}} }""",
                /*lang=json,strict*/
                """{"column": "g"}""",
                "\"groupBy\": [{\"alias\": \"g\", \"expression\": " + group + "}],"
            )
        );
    }

    [Theory]
    [InlineData("sqrt", "0")]
    [InlineData("sqrt", Largest)]
    [InlineData("sqrt", Smallest)]
    [InlineData("exp", "0")]
    [InlineData("exp", "64.47")]
    [InlineData("exp", "-64")]
    [InlineData("exp", "-1000000")]
    [InlineData("exp", "-" + Largest)]
    [InlineData("ln", "1")]
    [InlineData("ln", Largest)]
    [InlineData("ln", Smallest)]
    [InlineData("log10", "1000")]
    [InlineData("log10", "0.001")]
    [InlineData("sin", "0")]
    [InlineData("sin", Largest)]
    [InlineData("cos", "0")]
    [InlineData("cos", "-" + Largest)]
    [InlineData("tan", "1.570796326794896619231321692")]
    [InlineData("tan", Largest)]
    [InlineData("asin", "1")]
    [InlineData("asin", "-1")]
    [InlineData("asin", "0.9999999999999999999999999999")]
    [InlineData("acos", "-1")]
    [InlineData("acos", "0.9999999999999999999999999999")]
    [InlineData("atan", Largest)]
    [InlineData("atan", Smallest)]
    public void FunctionAtAnEndOfItsDomainIsExact(string name, string operand)
    {
        _ = Translation.Translated(
            _database,
            Valued(Op(name, ("operand", Row(operand))))
        );
    }

    [Theory]
    [InlineData("power", "0", "0")]
    [InlineData("power", "-2", "3")]
    [InlineData("power", "10", "27")]
    [InlineData("power", "10", "-28")]
    [InlineData("power", "10", "-29")]
    [InlineData("power", "4", "0.5")]
    [InlineData("power", "2", "0.3333333333333333333333333333")]
    [InlineData("log", "8", "2")]
    [InlineData("log", "1", "5")]
    [InlineData("atan2", "0", "-1")]
    [InlineData("atan2", "-1", "0")]
    [InlineData("atan2", Smallest, "-" + Largest)]
    public void FunctionOfTwoAtAnEndOfItsDomainIsExact(
        string name,
        string first,
        string second
    )
    {
        _ = Translation.Translated(_database, Valued(Two(name, first, second)));
    }

    // What the specification fails for: a value of no real number, or of 10^28 or
    // more.
    [Theory]
    [InlineData("sqrt", "-1", "")]
    [InlineData("exp", "64.48", "")]
    [InlineData("exp", Largest, "")]
    [InlineData("ln", "0", "")]
    [InlineData("ln", "-3", "")]
    [InlineData("log10", "0", "")]
    [InlineData("asin", "1.0000000000000000000000001", "")]
    [InlineData("acos", "-2", "")]
    [InlineData("power", "0", "-1")]
    [InlineData("power", "-2", "0.5")]
    [InlineData("power", "10", "28")]
    [InlineData("log", "8", "1")]
    [InlineData("log", "0", "2")]
    [InlineData("atan2", "0", "0")]
    public void FunctionOutsideItsDomainFails(string name, string first, string second)
    {
        PureQLQuery query = Valued(
            second.Length == 0
                ? Op(name, ("operand", Row(first)))
                : Two(name, first, second)
        );

        _ = Assert.ThrowsAny<Exception>(() =>
            new PureQLProjection(ConversionDatabase.InMemory, query).ToList()
        );
        PureQLProjection stored = new(_database.Rewriting, query);
        _ = Assert.Throws<Npgsql.PostgresException>(() => stored.ToList());
    }

    private static string Two(string name, string first, string second)
    {
        (string left, string right) = name switch
        {
            "power" => ("operand", "exponent"),
            "log" => ("operand", "base"),
            _ => ("y", "x"),
        };

        return Op(name, (left, Row(first)), (right, Dec(second)));
    }

    private static PureQLQuery Selected(string columns, string order, string clause)
    {
        return Query(
            $$"""
            {
              "from": {"entity": "a.amounts"},
              {{clause}}
              "select": [{{columns}}],
              "orderBy": [{{order}}]
            }
            """
        );
    }

    // The value in every reading, chosen by its id.
    private static string Row(string value)
    {
        return Op(
            "if",
            (
                "condition",
                Op(
                    "greaterThan",
                    "boolean",
                    ("left", Field("id")),
                    ("right", Integer("0"))
                )
            ),
            ("then", Dec(value)),
            ("else", Dec("1"))
        );
    }

    private static string Amount(string field)
    {
        return Op("asDecimal", ("operand", Source(field, "string")));
    }

    private static string Source(string field, string type)
    {
        return $$"""{"source": "a.amounts", "field": "{{field}}", "type": {{Type(type)}} }""";
    }

    private static string Integer(string value)
    {
        return Literal("integer", value);
    }

    private static string Dec(string value)
    {
        return Literal("decimal", "\"" + value + "\"");
    }

    private static string Op(string name, params (string Name, string Value)[] operands)
    {
        return Op(name, "decimal", operands);
    }

    private static string Op(
        string name,
        string type,
        params (string Name, string Value)[] operands
    )
    {
        return $$"""{"operator": "{{name}}", "type": {{Type(type)}}{{string.Concat(
            operands.Select(operand => $", \"{operand.Name}\": {operand.Value}")
        )}} }""";
    }
}
