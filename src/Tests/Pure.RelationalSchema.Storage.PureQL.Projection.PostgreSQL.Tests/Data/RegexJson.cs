using System.Text.Json;
using PureQL.CSharp.Model;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

// matchesRegex, extractRegex and replaceRegex over the words, as JSON.
internal static class RegexJson
{
    private static readonly string Id =
        $$"""{"source": "t.words", "field": "id", "type": {{Json.Type("integer")}} }""";

    public static string Word { get; } =
        $$"""{"source": "t.words", "field": "word", "type": {{Json.Type("string", true)}} }""";

    public static string Matches(string pattern, string? operand = null)
    {
        return Operator("matchesRegex", "boolean", false, operand ?? Word, pattern);
    }

    // "null" where nothing matches: a result does not tell a null from an
    // empty text.
    public static string Extract(string pattern, string? group = null)
    {
        string extracted = Operator(
            "extractRegex",
            "string",
            true,
            Word,
            pattern,
            group is null ? string.Empty : $", \"group\": {group}"
        );

        return $$"""{"operator": "coalesce", "type": {"name": "string"}, "values": [{{extracted}}, {{Text("null")}}] }""";
    }

    public static string Replace(
        string pattern,
        string replacement,
        string? operand = null
    )
    {
        return Operator(
            "replaceRegex",
            "string",
            true,
            operand ?? Word,
            pattern,
            $", \"replacement\": {replacement}"
        );
    }

    public static string Text(string value)
    {
        return Json.Literal("string", JsonSerializer.Serialize(value));
    }

    public static string Group(int number)
    {
        return Json.Literal("integer", $"{number}");
    }

    public static string Parameter(string name, string type)
    {
        return $$"""{"param": "{{name}}", "type": {{Json.Type(type)}} }""";
    }

    // The words in the order of their numbers, each with values.
    public static PureQLQuery Valued(params IEnumerable<string> values)
    {
        string columns = string.Concat(
            values.Select(
                (value, index) =>
                    $$$""", {"alias": "v{{{index}}}", "expression": {{{value}}}}"""
            )
        );

        return Json.Query(
            $$"""
            {
              "from": {"entity": "t.words"},
              "select": [{"alias": "id", "expression": {{Id}} }{{columns}}],
              "orderBy": [{"expression": {{Id}} }]
            }
            """
        );
    }

    private static string Operator(
        string name,
        string type,
        bool nullable,
        string operand,
        string pattern,
        string rest = ""
    )
    {
        return $$"""{"operator": "{{name}}", "type": {{Json.Type(type, nullable)}}, "operand": {{operand}}, "pattern": {{pattern}}{{rest}} }""";
    }
}
