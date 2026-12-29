using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Rewriting;

// What may fail (2 * n) kept from the rows a query leaves out: which shapes are
// written over a derived table of the rows, and which are left as they are.
public sealed class FencesTests
{
    private const string Product = "(2L * ";

    private const string Derived = "PostgreSqlWindows.RowNumber(window))).Where(";

    private const string Numbered = "PostgreSqlWindows.RowNumber(window)";

    private static readonly string Large = Compare(Doubled(Field("n")), "1");

    private static readonly string OtherLarge = Compare(Doubled(Other("n")), "1");

    private static readonly string Early = Compare(Field("id"), "5", "lessThan");

    private static readonly string Matched = $$"""
        {"operator": "equal", "type": {"name": "boolean"}, "left": {{Other(
            "id"
        )}}, "right": {{Field("id")}} }
        """;

    // PostgreSQL reads one table and has no other condition to evaluate first.
    [Fact]
    public void OnlyConditionOfAStoredTableIsLeftAsItIs()
    {
        Assert.DoesNotContain(Numbered, Tree(where: Large));
    }

    // A condition that cannot fail stays with it: PostgreSQL may then read an index.
    [Fact]
    public void ConditionAfterOneThatMayFailStaysBesideIt()
    {
        string tree = Tree(where: And(Large, Early));

        Assert.DoesNotContain(Numbered, tree);
        Assert.Contains("> 1L) && (", tree);
    }

    [Fact]
    public void ConditionAfterAnotherFiltersADerivedTable()
    {
        string tree = Tree(where: And(Early, Large));

        Assert.Contains(Derived, tree);
        Assert.True(tree.IndexOf("< 5L", StringComparison.Ordinal) < Place(tree));
    }

    [Fact]
    public void SecondConditionThatMayFailIsUnderTheFirst()
    {
        string tree = Tree(where: And(Large, Early, Large));

        Assert.Contains(Derived, tree);
        Assert.Contains("> 1L) ? ((2L * ", tree);
        Assert.EndsWith(
            "> 1L) : false) && (t.readings.Item1 < 5L))).OrderBy(row => row.Item1)"
                + ".Select(row => (row.Item1, row.Item1))",
            Tree(where: And(Large, Large, Early))
        );
    }

    [Fact]
    public void ConditionOfAnInnerJoinFiltersTheJoinedRows()
    {
        string tree = Tree(joins: Join("inner", And(Matched, Large)));

        Assert.Contains(Derived, tree);
        Assert.True(tree.IndexOf(".Join(", StringComparison.Ordinal) < Place(tree));
    }

    [Theory]
    [InlineData("left")]
    [InlineData("full")]
    public void ConditionOfAnOuterJoinIsUnderItsKey(string kind)
    {
        string tree = Tree(joins: Join(kind, And(Matched, OtherLarge)));

        Assert.DoesNotContain(Numbered, tree);
        Assert.Contains(".Item1) ? ((2L * ", tree);
        Assert.Contains("> 1L) : false)", tree);
    }

    [Fact]
    public void ConditionOfAnInnerJoinWithoutAKeyFiltersThePairs()
    {
        string before = Compare(Other("id"), "5", "lessThan");

        Assert.Contains(Derived, Tree(joins: Join("inner", And(before, Large))));
        Assert.DoesNotContain(Numbered, Tree(joins: Join("inner", Large)));
        Assert.Contains("< 5L) ? ((2L * ", Tree(joins: Join("left", And(before, Large))));
    }

    // The side alone, and not the pairs, for each of which PostgreSQL would evaluate
    // the condition.
    [Theory]
    [InlineData("s", "t.readings")]
    [InlineData("t.readings", "s")]
    public void SideAFilterLeftIsADerivedTableUnderTheOnlyConditionOfAJoin(
        string left,
        string right
    )
    {
        const string held = Derived + "row => true)";
        string tree = Sided(left, right, Early);
        int join = tree.IndexOf(".SelectMany(", StringComparison.Ordinal);
        int side = tree.IndexOf(held, StringComparison.Ordinal);

        Assert.Equal(2, tree.Split(Numbered).Length);
        Assert.InRange(side, 0, tree.Length);
        Assert.Equal(left == "s", side < join);
        Assert.True(join < Place(tree));
        Assert.DoesNotContain(Numbered, Sided(left, right, null));
    }

    [Theory]
    [InlineData("count", ".LongCount()")]
    [InlineData("any", ".Any()")]
    public void PredicateAfterAFilterFiltersADerivedTable(string name, string read)
    {
        string tree = Tested(name, Large, Early);

        Assert.Contains(Derived, tree);
        Assert.Contains(read, tree);
        Assert.True(tree.IndexOf("< 5L", StringComparison.Ordinal) < Place(tree));
    }

    [Fact]
    public void PredicateOfAllAfterAFilterReadsADerivedTable()
    {
        string tree = Tested("all", Large, Early);

        Assert.Contains(Derived + "row => true)", tree);
        Assert.Contains(".All(row => ((2L * ", tree);
    }

    [Theory]
    [InlineData("count", ".LongCount(row => ((2L * ")]
    [InlineData("any", ".Any(row => ((2L * ")]
    [InlineData("all", ".All(row => ((2L * ")]
    public void PredicateOfAllRowsOrThatCannotFailIsLeftAsItIs(string name, string read)
    {
        string tree = Tested(name, Large, null);

        Assert.DoesNotContain(Numbered, tree);
        Assert.Contains(read, tree);
        Assert.DoesNotContain(Numbered, Tested(name, Early, Early));
    }

    // The rows of the subquery are of the type of those of the derived table.
    [Fact]
    public void SubqueryInAConditionOfADerivedTableKeepsItsRows()
    {
        string among = $$"""
            {"operator": "in", "type": {"name": "boolean"}, "operand": {{DoubledId(
                "t.readings"
            )}}, "list": {"subquery": "s", "field": "id", "type": {"name": "integer"} } }
            """;
        string tree = Text(
            $$"""
            {
              {{Subquery(Early)}}
              "from": {"entity": "t.readings"},
              "where": {{And(Early, among)}},
              "select": [{"alias": "id", "expression": {{Field("id")}} }]
            }
            """
        );

        Assert.Contains(Derived, tree);
        Assert.Contains(".Contains((2L * ", tree);
    }

    // PostgreSQL joins in the order it finds best.
    [Fact]
    public void RowsAJoinLeftAreADerivedTableUnderAKeyThatMayFail()
    {
        string key = $$"""
            {"operator": "equal", "type": {"name": "boolean"}, "left": {"source": "p", "field": "n", "type": {"name": "integer", "nullable": true} }, "right": {{Doubled(
                Field("n")
            )}} }
            """;
        string second = Join("inner", key).Replace("\"o\"", "\"p\"");

        Assert.Contains(Derived, Tree(joins: $"{Join("inner", Matched)}, {second}"));
        Assert.DoesNotContain(Numbered, Tree(joins: second));
    }

    [Fact]
    public void ColumnsOfAPageAreComputedOverThePage()
    {
        const string cut = ".Skip(1).Take(2).Where(row => true).Select(";

        Assert.Contains(cut, Tree(column: Doubled(Field("n")), page: true));
        Assert.DoesNotContain(cut, Tree(page: true));
    }

    // PostgreSQL 19 may aggregate the rows of a table before it joins them.
    [Fact]
    public void AggregateOfWhatMayFailReadsADerivedTableOfTheJoinedRows()
    {
        string sum = $$"""
            {"operator": "sum", "type": {"name": "integer"}, "selector": {{Doubled(
                Field("n")
            )}} }
            """;

        Assert.Contains(Derived, Grouped(sum, Join("inner", Matched)));
        Assert.DoesNotContain(Numbered, Grouped(sum, null));
        Assert.DoesNotContain(
            Numbered,
            Grouped(
                /*lang=json,strict*/"""{"operator": "count", "type": {"name": "integer"} }""",
                Join("inner", Matched)
            )
        );
    }

    // PostgreSQL moves a condition of the keys alone to the rows.
    [Fact]
    public void HavingOfAKeyReadsADerivedTableOfTheFilteredRows()
    {
        const string count = /*lang=json,strict*/
            """{"operator": "count", "type": {"name": "integer"} }""";
        string having = Compare(
            Doubled( /*lang=json,strict*/
                """{"key": "g", "type": {"name": "integer", "nullable": true} }"""
            ),
            "1"
        );

        Assert.Contains(Derived, Grouped(count, null, having, Early));
        Assert.DoesNotContain(Numbered, Grouped(count, null, having));
        Assert.DoesNotContain(Numbered, Grouped(count, null, null, Early));
    }

    private static int Place(string tree)
    {
        return tree.IndexOf(Product, StringComparison.Ordinal);
    }

    private static string Tree(
        string? where = null,
        string? joins = null,
        string? column = null,
        bool page = false
    )
    {
        return Text(
            $$"""
            {
              "from": {"entity": "t.readings"},
              {{(joins is null ? "" : $"\"joins\": [{joins}],")}}
              {{(where is null ? "" : $"\"where\": {where},")}}
              "select": [
                {"alias": "id", "expression": {{Id(joins)}} },
                {"alias": "v", "expression": {{column ?? Id(joins)}} }
              ],
              "orderBy": [{"expression": {{Id(joins)}} }]
              {{(page ? """, "pagination": {"skip": 1, "take": 2}""" : "")}}
            }
            """
        );
    }

    // A join whose only condition may fail, of the readings and a subquery s of them.
    private static string Sided(string left, string right, string? where)
    {
        string condition = Compare(DoubledId(left), "1");

        return Text(
            $$"""
            {
              {{Subquery(where)}}
              "from": { {{Named(left)}} },
              "joins": [{"kind": "inner", {{Named(right)}}, "on": {{condition}} }],
              "select": [{"alias": "id", "expression": {{Field("id")}} }]
            }
            """
        );
    }

    private static string Named(string source)
    {
        return source == "s" ? "\"subquery\": \"s\"" : $"\"entity\": \"{source}\"";
    }

    private static string Subquery(string? where)
    {
        return $$"""
            "subqueries": [{"name": "s", "query": {
              "from": {"entity": "t.readings"},
              {{(where is null ? "" : $"\"where\": {where},")}}
              "select": [{"alias": "id", "expression": {{Field("id")}} }]
            } }],
            """;
    }

    // An aggregate of all rows with a predicate.
    private static string Tested(string name, string predicate, string? where)
    {
        string type = name == "count" ? "integer" : "boolean";

        return Text(
            $$"""
            {
              "from": {"entity": "t.readings"},
              {{(where is null ? "" : $"\"where\": {where},")}}
              "aggregate": [{"alias": "v", "expression": {"operator": "{{name}}", "type": {"name": "{{type}}"}, "predicate": {{predicate}} } }]
            }
            """
        );
    }

    private static string Grouped(
        string column,
        string? joins,
        string? having = null,
        string? where = null
    )
    {
        return Text(
            $$"""
            {
              "from": {"entity": "t.readings"},
              {{(joins is null ? "" : $"\"joins\": [{joins}],")}}
              {{(where is null ? "" : $"\"where\": {where},")}}
              "groupBy": [{"alias": "g", "expression": {{Field("n")}} }],
              {{(having is null ? "" : $"\"having\": {having},")}}
              "select": [{"alias": "v", "expression": {{column}} }]
            }
            """
        );
    }

    private static string Text(string query)
    {
        return TreeText.Of(RewrittenTree.Of(Query(query)).Tree);
    }

    private static string Id(string? joins)
    {
        return joins?.Contains("\"full\"", StringComparison.Ordinal) == true
            ? /*lang=json,strict*/
            """{"source": "t.readings", "field": "id", "type": {"name": "integer", "nullable": true} }"""
            : Field("id");
    }

    private static string Other(string field)
    {
        return Field(field).Replace("t.readings", "o");
    }

    private static string Join(string kind, string on)
    {
        return $$"""{"kind": "{{kind}}", "entity": "t.readings", "alias": "o", "on": {{on}} }""";
    }

    private static string Doubled(string value)
    {
        return $$"""{"operator": "multiply", "type": {"name": "integer", "nullable": true}, "values": [{{Literal(
            "integer",
            "2"
        )}}, {{value}}]}""";
    }

    private static string DoubledId(string source)
    {
        return Doubled(Field("id"))
            .Replace("t.readings", source)
            .Replace(", \"nullable\": true", "");
    }

    private static string Compare(string left, string right, string name = "greaterThan")
    {
        return $$"""{"operator": "{{name}}", "type": {"name": "boolean"}, "left": {{left}}, "right": {{Literal(
            "integer",
            right
        )}} }""";
    }

    private static string And(params string[] conditions)
    {
        return $$"""{"operator": "and", "type": {"name": "boolean"}, "conditions": [{{string.Join(
            ", ",
            conditions
        )}}]}""";
    }
}
