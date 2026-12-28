using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// first and last over windows: of any order over the whole partition, and of
// the order of the window, its first keys or their reverse over a frame,
// translated with exactly the interpreter's results; of any other order over
// a frame, and with a predicate, in memory. Needs Docker.
public sealed class WindowFirstTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    private readonly PostgreSqlDatabase _database = database;

    public static TheoryData<string, string> Fields =>
        new()
        {
            { "amount", "decimal" },
            { "n", "integer" },
            { "day", "date" },
            { "at", "datetime" },
            { "clock", "time" },
            { "grp", "string" },
        };

    [Theory]
    [MemberData(nameof(Fields))]
    public void FirstAndLastOfThePartitionTakeAnyOrder(string field, string type)
    {
        string[] orders =
        [
            Key("id", false),
            Key("id", true),
            Key("amount", false) + ", " + Key("id", true),
            Key("day", true) + ", " + Key("id", false),
            Key("label", false),
        ];

        foreach (string partition in new[] { Field("grp"), Literal("integer", "1") })
        {
            foreach (string order in orders)
            {
                foreach (string name in new[] { "first", "last" })
                {
                    _ = Translation.Translated(
                        _database,
                        Valued(
                            Function(
                                name,
                                Field(field),
                                type,
                                order,
                                "{\"partitionBy\": [" + partition + "]}"
                            )
                        )
                    );
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(Fields))]
    public void FirstAndLastOfAFrameTakeTheOrderOfItsRows(string field, string type)
    {
        string keys = Key("day", false) + ", " + Key("id", true);
        string[] frames =
        [
            /*lang=json,strict*/
            """{"preceding": "all"}""",
            /*lang=json,strict*/
            """{"preceding": 1, "following": 2}""",
            /*lang=json,strict*/
            """{"following": 1}""",
        ];

        foreach (string frame in frames)
        {
            string over = "{\"orderBy\": [" + keys + "], \"frame\": " + frame + "}";

            foreach (string name in new[] { "first", "last" })
            {
                foreach (
                    string order in new[]
                    {
                        keys,
                        Key("day", true) + ", " + Key("id", false),
                    }
                )
                {
                    _ = Translation.Translated(
                        _database,
                        Valued(Function(name, Field(field), type, order, over))
                    );
                }
            }
        }
    }

    // The rows of a frame are not in another order, FIRST_VALUE has no
    // FILTER, and PostgreSQL has no window over a part of a frame.
    [Theory]
    [InlineData("n", false)]
    [InlineData("id", true)]
    public void FirstOfAFrameInAnotherOrderRunsInMemory(string field, bool descending)
    {
        string over =
            "{\"orderBy\": ["
            + Key("day", false)
            + ", "
            + Key("id", false)
            + "], \"frame\": {\"preceding\": 2}}";

        _ = Translation.Refused(
            _database,
            Valued(
                Function(
                    "first",
                    Field("amount"),
                    "decimal",
                    Key(field, descending) + ", " + Key("label", false),
                    over
                )
            )
        );
    }

    [Fact]
    public void FirstWithAPredicateRunsInMemory()
    {
        string first = Function(
            "first",
            Field("amount"),
            "decimal",
            Key("id", false),
            "{\"partitionBy\": [" + Field("grp") + "]}"
        );

        _ = Translation.Refused(
            _database,
            Valued(
                first[..^1]
                    + ", \"predicate\": {\"operator\": \"greaterThan\", \"type\": "
                    + Type("boolean")
                    + ", \"left\": "
                    + Field("n")
                    + ", \"right\": "
                    + Literal("integer", "0")
                    + "}}"
            )
        );
    }

    private static string Function(
        string name,
        string selector,
        string type,
        string order,
        string over
    )
    {
        return "{\"operator\": \""
            + name
            + "\", \"type\": "
            + Type(type, true)
            + ", \"selector\": "
            + selector
            + ", \"orderBy\": ["
            + order
            + "], \"over\": "
            + over
            + "}";
    }

    private static string Key(string field, bool descending)
    {
        return "{\"expression\": "
            + Field(field)
            + (descending ? ", \"direction\": \"desc\"}" : "}");
    }
}
