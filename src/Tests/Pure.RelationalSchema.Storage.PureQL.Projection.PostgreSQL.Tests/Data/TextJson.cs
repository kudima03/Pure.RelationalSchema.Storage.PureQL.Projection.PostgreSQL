using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

// The string functions over the readings, written as JSON, of operands that are
// literals, parameters or computed in the row.
internal static class TextJson
{
    public static string NullText =>
        "{\"type\": " + Type("string", true) + ", \"value\": null}";

    // What no reading satisfies, and what each does.
    public static string Never => Compare("lessThan", Field("id"), Int("0"));

    private static string Always => Compare("greaterThan", Field("id"), Int("0"));

    public static string Text(string value)
    {
        return Literal("string", "\"" + value + "\"");
    }

    public static string Int(string value)
    {
        return Literal("integer", value);
    }

    // The text in every row, and a number, as a value of the row.
    public static string Row(string text)
    {
        return If("string", Always, Text(text), Text("-"));
    }

    public static string RowInt(string number)
    {
        return If("integer", Always, Int(number), Int("1"));
    }

    public static string If(string type, string condition, string then, string otherwise)
    {
        return $$"""{"operator": "if", "type": {{Type(type)}}, "condition": {{condition}}, "then": {{then}}, "else": {{otherwise}}}""";
    }

    public static string Compare(string comparison, string left, string right)
    {
        return $$"""{"operator": "{{comparison}}", "type": {"name": "boolean"}, "left": {{left}}, "right": {{right}}}""";
    }

    public static string Param(string name, string type, bool nullable = false)
    {
        return "{\"param\": \"" + name + "\", \"type\": " + Type(type, nullable) + "}";
    }

    public static string Length(string operand)
    {
        return Op("length", "integer", ("operand", operand));
    }

    public static string Subtracted(string left, string right)
    {
        return Op("subtract", "integer", ("values", $"[{left}, {right}]"));
    }

    public static string SplitPart(string operand, string delimiter, string index)
    {
        return Op(
            "splitPart",
            "string",
            ("operand", operand),
            ("delimiter", delimiter),
            ("index", index)
        );
    }

    public static string Repeat(string operand, string count)
    {
        return Op("repeat", "string", ("operand", operand), ("count", count));
    }

    // padStart or padEnd.
    public static string Pad(string name, string operand, string length, string fill)
    {
        return Op(
            name,
            "string",
            ("operand", operand),
            ("length", length),
            ("fill", fill)
        );
    }

    // trim, trimStart or trimEnd; it is null for a null operand only.
    public static string Trim(string name, string operand, params string[] removables)
    {
        return Op(
            name,
            "string",
            ("operand", operand),
            ("removables", $"[{string.Join(", ", removables)}]")
        );
    }

    // The operator's declared type is nullable when one of its operands is.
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
            + Type(type, nullable)
            + string.Concat(
                operands.Select(operand => $", \"{operand.Name}\": {operand.Value}")
            )
            + "}";
    }
}
