using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using PureQL.CSharp.Model;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// Strings are ordered and compared by code point, as the specification says.
// The translator orders StringComparer.Ordinal by UTF-16 code unit, where a
// character beyond U+FFFF (U+1F600 of the reading 5) comes before U+FFFD, so
// the rewriter names the order of code points (PostgreSqlCollation.C). The
// rows are those the interpreter computes in memory. Needs Docker.
public sealed class CodePointOrderTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private readonly PostgreSqlDatabase _database = database;

    // U+FFFD is below U+1F600 by code point and above it by UTF-16 code unit.
    [Fact]
    public void StringComparisonBeyondTheBasicPlaneIsByCodePoint()
    {
        IReadOnlyList<string> rows = Translation.Translated(
            _database,
            Query(
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "where": {"operator": "greaterThan", "type": {"name": "boolean"},
                            "left": {{Field("label")}}, "right": {{Replacement()}}},
                  "select": [{"alias": "id", "expression": {{Field("id")}}}],
                  "orderBy": [{"expression": {{Field("id")}}}]
                }
                """
            )
        );

        Assert.Equal(["id:long", "5"], rows);
    }

    // Reading 3 is keyed U+FFFD and reading 5 "😀x": 5 is the last by code
    // point, and 3 the one before it.
    [Fact]
    public void StringsSortByCodePointAscending()
    {
        IReadOnlyList<string> rows = Translation.Translated(_database, Sorted(""));

        Assert.Equal(["3", "5"], rows.TakeLast(2));
    }

    [Fact]
    public void StringsSortByCodePointDescending()
    {
        IReadOnlyList<string> rows = Translation.Translated(
            _database,
            Sorted(", \"direction\": \"desc\"")
        );

        Assert.Equal(["id:long", "5", "3"], rows.Take(3));
    }

    // Of the readings above 2, first and last take the one the order puts first
    // ("Straße", 4) and last ("😀x", 5; U+FFFD, of 3, is before it).
    [Fact]
    public void FirstAndLastOfAStringOrderAreByCodePoint()
    {
        IReadOnlyList<string> rows = Translation.Translated(
            _database,
            Query(
                $$$"""
                {
                  "from": {"entity": "t.readings"},
                  "where": {"operator": "greaterThan", "type": {"name": "boolean"},
                            "left": {{{Field("id")}}}, "right": {{{Literal(
                    "integer",
                    "2"
                )}}}},
                  "aggregate": [
                    {"alias": "first", "expression": {"operator": "first",
                      "type": {{{Type("integer", true)}}}, "selector": {{{Field("id")}}},
                      "orderBy": [{"expression": {{{Keyed()}}}}]}},
                    {"alias": "last", "expression": {"operator": "last",
                      "type": {{{Type("integer", true)}}}, "selector": {{{Field("id")}}},
                      "orderBy": [{"expression": {{{Keyed()}}}}]}}
                  ]
                }
                """
            )
        );

        Assert.Equal("4 | 5", rows[1]);
    }

    // min and max of strings are by code point: max is "😀x" over U+FFFD.
    [Fact]
    public void MinAndMaxOfStringsAreByCodePoint()
    {
        IReadOnlyList<string> rows = Translation.Translated(
            _database,
            Query(
                $$$"""
                {
                  "from": {"entity": "t.readings"},
                  "aggregate": [
                    {"alias": "min", "expression": {"operator": "min",
                      "type": {{{Type("string", true)}}}, "selector": {{{Keyed()}}}}},
                    {"alias": "max", "expression": {"operator": "max",
                      "type": {{{Type("string", true)}}}, "selector": {{{Keyed()}}}}}
                  ]
                }
                """
            )
        );

        Assert.EndsWith("😀x", rows[1], StringComparison.Ordinal);
    }

    private static PureQLQuery Sorted(string direction)
    {
        return Query(
            $$"""
            {
              "from": {"entity": "t.readings"},
              "select": [{"alias": "id", "expression": {{Field("id")}}}],
              "orderBy": [{"expression": {{Keyed()}}{{direction}}}]
            }
            """
        );
    }

    private static string Replacement()
    {
        return Literal("string", "\"\\uFFFD\"");
    }

    // The label, and U+FFFD for the reading 3.
    private static string Keyed()
    {
        return $$"""
            {"operator": "if", "type": {"name": "string"},
             "condition": {"operator": "equal", "type": {"name": "boolean"},
                           "left": {{Field("id")}}, "right": {{Literal("integer", "3")}}},
             "then": {{Replacement()}}, "else": {{Field("label")}}}
            """;
    }
}
