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
    [Fact]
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
    [Fact]
    public void LastEvaluatesItsSelectorOnlyForTheRowItTakes()
    {
        _ = Translation.Translated(_database, Taken("last", SixthOfTheLargest));
    }

    // In the group of the ids from 6, the first by id ascending is id 6.
    [Fact]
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

    // The group of n = 0 has one row and takes the branch that reads no sum;
    // the condition reads an aggregate, which no row of the group can be
    // filtered by, so the query runs in memory.
    [Fact]
    public void SumUnderAConditionOnAnAggregateRunsInMemory()
    {
        _ = Translation.Refused(
            _database,
            Grouped(
                Op(
                    "if",
                    "integer",
                    ("condition", Compare("greaterThan", Count, Literal("integer", "1"))),
                    ("then", Sum(Divided)),
                    ("else", Literal("integer", "0"))
                )
            )
        );
    }

    // and reads the sum only in the groups whose n is not 0.
    [Fact]
    public void SumAfterAndIsNotComputedWhereTheKeyDecides()
    {
        _ = Translation.Translated(
            _database,
            Grouped(
                Op(
                    "and",
                    "boolean",
                    (
                        "conditions",
                        "["
                            + Compare("notEqual", KeyOrZero, Literal("integer", "0"))
                            + ", "
                            + Compare(
                                "greaterThan",
                                Sum(Divided),
                                Literal("integer", "0")
                            )
                            + "]"
                    )
                )
            )
        );
    }

    // or reads the sum only in the groups whose n is not 0.
    [Fact]
    public void SumAfterOrIsNotComputedWhereTheKeyDecides()
    {
        _ = Translation.Translated(
            _database,
            Grouped(
                Op(
                    "or",
                    "boolean",
                    (
                        "conditions",
                        "["
                            + Compare("equal", KeyOrZero, Literal("integer", "0"))
                            + ", "
                            + Compare(
                                "greaterThan",
                                Sum(Divided),
                                Literal("integer", "0")
                            )
                            + "]"
                    )
                )
            )
        );
    }

    // A sum over all rows in a branch no row takes: PostgreSQL computes it once
    // for the statement, so the query runs in memory.
    [Fact]
    public void SumOverAllRowsInABranchNotTakenRunsInMemory()
    {
        _ = Translation.Refused(
            _database,
            Valued(
                Op(
                    "if",
                    "integer",
                    (
                        "condition",
                        Compare("lessThan", Field("id"), Literal("integer", "0"))
                    ),
                    ("then", Sum(Divided)),
                    ("else", Literal("integer", "0"))
                )
            )
        );
    }

    // A total query reads the sum only where no reading has n = 0: it has one,
    // and the query runs in memory.
    [Fact]
    public void SumInABranchOfATotalQueryRunsInMemory()
    {
        string zeros =
            $$"""{"operator": "count", "type": {{Type(
            "integer"
        )}}, "predicate": {{Compare("equal", Field("id"), Literal("integer", "6"))}}}""";

        _ = Translation.Refused(
            _database,
            Query(
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "aggregate": [{"alias": "value", "expression": {{Op(
                    "if",
                    "integer",
                    ("condition", Compare("greaterThan", zeros, Literal("integer", "0"))),
                    ("then", Literal("integer", "0")),
                    ("else", Sum(Divided))
                )}}}]
                }
                """
            )
        );
    }

    // first over all rows, in every row: id 1 is taken, whose product is a
    // 64-bit integer, and the product of id 7 is not.
    [Fact]
    public void FirstOverAllRowsEvaluatesItsSelectorOnlyForTheRowItTakes()
    {
        string order = "[{\"expression\": " + Field("id") + "}]";

        _ = Translation.Translated(
            _database,
            Valued(
                $$"""
                {"operator": "first", "type": {{Type("integer")}},
                  "selector": {{Product(SixthOfTheLargest)}}, "orderBy": {{order}}}
                """
            )
        );
    }

    // first of a total query over the rows a predicate keeps, which may be
    // none: id 1 is taken, and the products of ids 7 and 8 are not 64-bit
    // integers.
    [Fact]
    public void FirstInATotalQueryEvaluatesItsSelectorOnlyForTheRowItTakes()
    {
        string predicate = Compare("lessThan", Field("id"), Literal("integer", "9"));

        _ = Translation.Translated(
            _database,
            Query(
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "aggregate": [{"alias": "value", "expression": {"operator": "first",
                    "type": {{Type("integer", true)}}, "selector": {{Product(
                    SixthOfTheLargest
                )}},
                    "orderBy": [{"expression": {{Field("id")}}}],
                    "predicate": {{predicate}} } }]
                }
                """
            )
        );
    }

    // last of the rows of a group a predicate keeps, which may be none: in the
    // group of the ids from 6, id 6 is taken among 6, 8, 9 and 10.
    [Fact]
    public void LastOfFilteredRowsEvaluatesItsSelectorOnlyForTheRowItTakes()
    {
        _ = Translation.Translated(
            _database,
            Taken(
                "last",
                SixthOfTheLargest,
                Compare("notEqual", Field("id"), Literal("integer", "7"))
            )
        );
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
    // in its reverse order, of factor · id, over the rows the predicate keeps.
    private static PureQLQuery Taken(
        string function,
        string factor,
        string? predicate = null
    )
    {
        string order =
            function == "first"
                ? "{\"expression\": " + Field("id") + "}"
                : "{\"expression\": " + Field("id") + ", \"direction\": \"desc\"}";
        string filter = predicate is null ? "" : ", \"predicate\": " + predicate;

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
                  "type": {{Type("integer", predicate is not null)}},
                  "selector": {{Product(factor)}}, "orderBy": [{{order}}]{{filter}}} }
              ],
              "orderBy": [{"column": "g"}]
            }
            """
        );
    }

    // Under a condition on an aggregate, a product with a tenth of a value at most
    // is in range for every row, and so is one of few digits: it is computed for
    // the groups that do not read it. One with more may fail for them.
    [Theory]
    [InlineData("amount", "0.1", true)]
    [InlineData("amount", "-0.05", true)]
    [InlineData("amount", "0.2", false)]
    [InlineData("amount", "10", false)]
    [InlineData("id", "2.5", true)]
    [InlineData("id", "1234567890.5", false)]
    public void ProductInRangeUnderAConditionOnAnAggregateIsTranslated(
        string field,
        string factor,
        bool translated
    )
    {
        string product = Op(
            "multiply",
            "decimal",
            (
                "values",
                "[" + Field(field) + ", " + Literal("decimal", $"\"{factor}\"") + "]"
            )
        );
        PureQLQuery query = Grouped(
            Op(
                "if",
                "decimal",
                ("condition", Compare("greaterThan", Count, Literal("integer", "1"))),
                (
                    "then",
                    $$"""{"operator": "sum", "type": {{Type("decimal")}}, "selector": {{product}}}"""
                ),
                ("else", Literal("decimal", "\"0\""))
            )
        );

        _ = translated
            ? Translation.Translated(_database, query)
            : Translation.Refused(_database, query);
    }

    // The predicate is null, so not true, in the reading the selector fails in.
    [Fact]
    public void MeanOfAGroupReadsNoValueWhereThePredicateIsNull()
    {
        string selector = $$"""
            {"operator": "integerDivide", "type": {{Type("integer")}},
              "left": {{Literal("integer", "10")}},
              "right": {"operator": "subtract", "type": {{Type("integer")}},
                "values": [{{Field("id")}}, {{Literal("integer", "3")}}]} }
            """;

        _ = Translation.Translated(
            _database,
            Query(
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "groupBy": [{"alias": "g", "expression": {{Field("grp")}} }],
                  "select": [{"alias": "g", "expression": {"key": "g", "type": {{Type("string", true)}} } }, {"alias": "mean", "expression": {
                    "operator": "average",
                    "type": {{Type("decimal", true)}},
                    "selector": {{selector}},
                    "predicate": {{Compare(
                    "greaterThan",
                    Field("n"),
                    Literal("integer", "0")
                )}}
                  } }],
                  "orderBy": [{"column": "g"}]
                }
                """
            )
        );
    }

    // The mean of a value that reads no row is the value, null of no rows.
    [Theory]
    [InlineData("2.5", 0)]
    [InlineData("-0.3333333333333333333333333333", 0)]
    [InlineData("2.5", 100)]
    public void MeanOfAConstantOverAllRowsIsTranslated(string value, int above)
    {
        IReadOnlyList<string> result = Translation.Translated(
            _database,
            Query(
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "aggregate": [{"alias": "mean", "expression": {
                    "operator": "average",
                    "type": {{Type("decimal", true)}},
                    "selector": {{Literal("decimal", $"\"{value}\"")}},
                    "predicate": {{Compare(
                    "greaterThan",
                    Field("id"),
                    Literal("integer", $"{above}")
                )}}
                  } }]
                }
                """
            )
        );

        Assert.Equal(
            above == 0,
            string.Concat(result).Contains(value, StringComparison.Ordinal)
        );
    }

    private static string Key => $$"""{"key": "k", "type": {{Type("integer", true)}} }""";

    private static string KeyOrZero =>
        Op(
            "coalesce",
            "integer",
            ("values", "[" + Key + ", " + Literal("integer", "0") + "]")
        );

    private static string Count =>
        $$"""{"operator": "count", "type": {{Type("integer")}}}""";

    // 10 divided by n, 0 where n is null; n = 0 fails.
    private static string Divided =>
        Coalesce(
            Op(
                "integerDivide",
                "integer",
                ("left", Literal("integer", "10")),
                ("right", Field("n"))
            )
        );

    private static string Sum(string selector)
    {
        return $$"""{"operator": "sum", "type": {{Type(
            "integer"
        )}}, "selector": {{selector}}}""";
    }

    private static string Product(string factor)
    {
        return Op(
            "multiply",
            "integer",
            ("values", "[" + Literal("integer", factor) + ", " + Field("id") + "]")
        );
    }

    // Grouped by n: n and the value.
    private static PureQLQuery Grouped(string value)
    {
        return Query(
            $$"""
            {
              "from": {"entity": "t.readings"},
              "groupBy": [{"alias": "k", "expression": {{Field("n")}}}],
              "select": [
                {"alias": "n", "expression": {{Key}}},
                {"alias": "value", "expression": {{value}}}
              ],
              "orderBy": [{"column": "n"}]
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

    // An operator, nullable where an operand is, but for those whose operands
    // here make them non-null.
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
            + Type(type, nullable && name is not ("coalesce" or "if" or "and" or "or"))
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
