using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using PureQL.CSharp.Model;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// A window function read lazily whose operands, or whose keys, fail for some
// rows (the reading 10 divided by n, which is 0 in one of them): the query
// fails where a row that reaches the function has a failing one in its frame,
// and only there, over every form of a window. Needs Docker.
public sealed class WindowReachTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private readonly PostgreSqlDatabase _database = database;

    private static string Quotient =>
        Operator(
            "integerDivide",
            Type("integer", true),
            $"\"left\": {Literal("integer", "10")}, \"right\": {Field("n")}"
        );

    // Every reading, and none.
    private static readonly string[] Ids =
    [
        "1",
        "2",
        "3",
        "4",
        "5",
        "6",
        "7",
        "8",
        "9",
        "10",
        "100",
    ];

    // Fails in the reading 5.
    private static string Remainder =>
        Operator(
            "modulo",
            Type("integer"),
            $"\"left\": {Literal("integer", "10")}, \"right\": {Operator(
                "subtract",
                Type("integer"),
                $"\"values\": [{Field("id")}, {Literal("integer", "5")}]"
            )}"
        );

    private static string Ordered =>
        $"\"orderBy\": [{Key(Field("n"))}, {Key(Field("id"))}]";

    private static string Partition => $"\"partitionBy\": [{Field("grp")}]";

    public static TheoryData<string> Windows =>
        [
            $"{{{Partition}}}",
            $"{{{Ordered}, \"frame\": {{\"preceding\": 1}}}}",
            $"{{{Ordered}, \"frame\": {{\"following\": 2}}}}",
            $"{{{Ordered}, \"frame\": {{\"preceding\": 1, \"following\": 1}}}}",
            $"{{{Partition}, {Ordered}, \"frame\": {{\"preceding\": \"all\"}}}}",
            $"{{{Ordered}, \"frame\": {{\"following\": \"all\"}}}}",
            $"{{\"orderBy\": [{Key(Field("n"))}], \"range\": {{\"preceding\": 3}}}}",
            $"{{{Partition}, \"orderBy\": [{Key(Field("n"), true)}], \"range\": {{\"following\": \"all\"}}}}",
            $"{{\"orderBy\": [{Key(Field("day"))}], \"range\": {{\"preceding\": {{\"months\": 1}}}}}}",
            $"{{\"orderBy\": [{Key(Field("day"))}], \"range\": {{\"preceding\": {{\"days\": 40}}, \"following\": {{\"months\": 1}}}}}}",
        ];

    [Theory]
    [MemberData(nameof(Windows))]
    public void OperandIsEvaluatedForTheFramesOfTheRowsThatReachIt(string over)
    {
        Assert.NotEqual(
            0,
            Same(
                [
                    ("sum", "integer", false, $"\"selector\": {Quotient}"),
                    ("average", "decimal", true, $"\"selector\": {Quotient}"),
                    ("max", "integer", true, $"\"selector\": {Quotient}"),
                ],
                over
            )
        );
    }

    // The statistics and the number of the values of a frame, but for a range of
    // two units, which reads the rows of its two sides.
    [Theory]
    [MemberData(nameof(Windows))]
    public void ValuesAreEvaluatedForTheFramesOfTheRowsThatReachIt(string over)
    {
        if (!over.Contains("days", StringComparison.Ordinal))
        {
            Assert.NotEqual(
                0,
                Same(
                    [
                        (
                            "regressionSlope",
                            "decimal",
                            true,
                            $"\"x\": {Quotient}, \"y\": {Field("id")}"
                        ),
                        ("countDistinct", "integer", false, $"\"selector\": {Quotient}"),
                        (
                            "standardDeviationPopulation",
                            "decimal",
                            true,
                            $"\"selector\": {Quotient}"
                        ),
                    ],
                    over
                )
            );
        }
    }

    // first and last read their selector in the row they take only, previous and
    // next in the row before and after.
    [Theory]
    [MemberData(nameof(Windows))]
    public void SelectorIsEvaluatedInTheRowTaken(string over)
    {
        string byId = $"\"orderBy\": [{Key(Field("id"))}]";
        string byN = $"\"orderBy\": [{Key(Field("n"))}, {Key(Field("id"))}]";

        _ = Same(
            [
                ("first", "integer", true, $"\"selector\": {Quotient}, {byId}"),
                ("last", "integer", true, $"\"selector\": {Quotient}, {byId}"),
                ("first", "integer", true, $"\"selector\": {Quotient}, {byN}"),
                ("last", "integer", true, $"\"selector\": {Quotient}, {byN}"),
            ],
            over
        );
    }

    [Fact]
    public void NeighbourIsEvaluatedInItsOwnRow()
    {
        string over = $"{{{Partition}, {Ordered}}}";

        Assert.NotEqual(
            0,
            Same(
                [
                    ("previous", "integer", true, $"\"operand\": {Quotient}"),
                    (
                        "next",
                        "integer",
                        true,
                        $"\"operand\": {Quotient}, \"offset\": {Literal("integer", "2")}, \"default\": {Remainder}"
                    ),
                ],
                over
            )
        );
    }

    // A key of a window is evaluated for every row once a row reaches the
    // function, and for none before.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void KeysOfAWindowNoRowReachesAreNotEvaluated(bool order)
    {
        string over = order
            ? $"{{\"orderBy\": [{Key(Quotient)}, {Key(Field("id"))}], \"frame\": {{\"preceding\": 1}}}}"
            : $"{{\"partitionBy\": [{Quotient}]}}";
        string sum = Aggregate(
            "sum",
            "integer",
            false,
            $"\"selector\": {Field("id")}",
            over
        );

        _ = Translation.Translated(_database, Valued(Under(IdIs("100"), "integer", sum)));
        Translation.Fails(_database, Valued(Under(IdIs("1"), "integer", sum)));
    }

    // any and all stop at the row that decides them, which no window function
    // does: where a row they do not read fails, they run in memory.
    [Theory]
    [InlineData("any")]
    [InlineData("all")]
    public void AnyAndAllOfWhatMayFailRunInMemory(string name)
    {
        string failing = Operator(
            "greaterThan",
            Type("boolean"),
            $"\"left\": {Quotient}, \"right\": {Literal("integer", "1")}"
        );

        _ = Translation.Refused(
            _database,
            Valued(
                Under(
                    IdIs("1"),
                    "boolean",
                    Aggregate(
                        name,
                        "boolean",
                        false,
                        $"\"predicate\": {failing}",
                        $"{{{Partition}}}"
                    )
                )
            )
        );
    }

    // Each function read by each reading alone, and by none: with the same
    // result, or failing, as in memory. The number of those that fail.
    private int Same(
        (string Name, string Type, bool Nullable, string Operands)[] functions,
        string over
    )
    {
        int results = 0;
        int failures = 0;

        foreach ((string name, string type, bool nullable, string operands) in functions)
        {
            string function = Aggregate(name, type, nullable, operands, over);

            foreach (string id in Ids)
            {
                PureQLQuery query = Valued(Under(IdIs(id), type, function));

                if (IsFailing(query))
                {
                    Translation.Fails(_database, query);
                    failures++;
                }
                else
                {
                    _ = Translation.Translated(_database, query);
                    results++;
                }
            }

            Assert.Equal(
                IsFailing(Valued(function)),
                Record.Exception(() =>
                    new PureQLProjection(_database.Rewriting, Valued(function)).ToList()
                )
                    is not null
            );
        }

        Assert.NotEqual(0, results);
        return failures;
    }

    private static bool IsFailing(PureQLQuery query)
    {
        return Record.Exception(() =>
            new PureQLProjection(PostgreSqlDatabase.InMemory, query).ToList()
        )
            is not null;
    }

    private static string Under(string condition, string type, string value)
    {
        return Operator(
            "if",
            Type(type, true),
            $"\"condition\": {condition}, \"then\": {value}, \"else\": {{\"type\": {Type(type, true)}, \"value\": null}}"
        );
    }

    private static string IdIs(string id)
    {
        return Operator(
            "equal",
            Type("boolean"),
            $"\"left\": {Field("id")}, \"right\": {Literal("integer", id)}"
        );
    }

    private static string Aggregate(
        string name,
        string type,
        bool nullable,
        string operands,
        string over
    )
    {
        return Operator(name, Type(type, nullable), $"{operands}, \"over\": {over}");
    }

    private static string Operator(string name, string type, string operands)
    {
        return $"{{\"operator\": \"{name}\", \"type\": {type}, {operands}}}";
    }

    private static string Key(string expression, bool descending = false)
    {
        return $"{{\"expression\": {expression}{(descending ? ", \"direction\": \"desc\"" : string.Empty)}}}";
    }
}
