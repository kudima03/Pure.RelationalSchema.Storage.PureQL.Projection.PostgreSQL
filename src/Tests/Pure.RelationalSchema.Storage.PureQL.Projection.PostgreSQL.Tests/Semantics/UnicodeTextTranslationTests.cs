using System.Globalization;
using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;
using Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;
using static Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data.Json;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Semantics;

// upper, lower, foldCase and removeDiacritics: every code point, alone and
// around a capital sigma or marks, and texts in every place of a query, with
// exactly the interpreter's result. The interpreter maps case with the data of
// Unicode 16.0, PostgreSQL 18 with the same and PostgreSQL 19 with that of
// Unicode 17.0: what the later version changed is listed here, and a server of
// a version not listed fails the tests, so that its differences are looked at.
// Needs Docker (PostgreSQL 18 or later).
public sealed class UnicodeTextTranslationTests(PostgreSqlDatabase database)
    : IClassFixture<PostgreSqlDatabase>
{
    // Between the code points of one text: neither cased nor ignored by the
    // rule of the final sigma, and nothing composes with it.
    private const string Separator = "\u0001";

    private const int Block = 256;

    private static readonly string[] Names =
    [
        "upper",
        "lower",
        "foldCase",
        "removeDiacritics",
    ];

    // What Unicode 17.0 maps and 16.0 does not: the capitals of U+A7CF, U+A7D3
    // and U+A7D5, and Beria Erfe, with the small letters and the capitals.
    private static readonly (int, int)[] SmallIn17 =
    [
        (0xA7CF, 0xA7CF),
        (0xA7D3, 0xA7D3),
        (0xA7D5, 0xA7D5),
        (0x16EBB, 0x16ED3),
    ];

    private static readonly (int, int)[] CapitalIn17 =
    [
        (0xA7CE, 0xA7CE),
        (0xA7D2, 0xA7D2),
        (0xA7D4, 0xA7D4),
        (0x16EA0, 0x16EB8),
    ];

    // What Unicode 17.0 takes for a cased letter or ignores around a sigma and
    // 16.0 does not, or the reverse (U+0295).
    private static readonly (int, int)[] AroundSigmaIn17 =
    [
        (0x0295, 0x0295),
        (0x1ACF, 0x1ADD),
        (0x1AE0, 0x1AEB),
        (0xA7CE, 0xA7CF),
        (0xA7D2, 0xA7D2),
        (0xA7D4, 0xA7D4),
        (0xA7F1, 0xA7F1),
        (0x10EC5, 0x10EC5),
        (0x10EFA, 0x10EFB),
        (0x11B60, 0x11B60),
        (0x11B62, 0x11B64),
        (0x11B66, 0x11B66),
        (0x11DD9, 0x11DD9),
        (0x16EA0, 0x16EB8),
        (0x16EBB, 0x16ED3),
        (0x16FF2, 0x16FF3),
        (0x1E6E3, 0x1E6E3),
        (0x1E6E6, 0x1E6E6),
        (0x1E6EE, 0x1E6EF),
        (0x1E6F5, 0x1E6F5),
        (0x1E6FF, 0x1E6FF),
    ];

    // The marks and the decomposed characters that came with Unicode 16.0 and
    // 17.0. The interpreter normalizes with the ICU of its host, of any of these
    // versions or an earlier one, as string.Normalize does.
    private static readonly (int, int)[] NormalizedSince16 =
    [
        (0x0897, 0x0897),
        (0x1ACF, 0x1ADD),
        (0x1AE0, 0x1AEB),
        (0x105C9, 0x105C9),
        (0x105E4, 0x105E4),
        (0x10D69, 0x10D6D),
        (0x10EFA, 0x10EFC),
        (0x11383, 0x11383),
        (0x11385, 0x11385),
        (0x1138E, 0x1138E),
        (0x11391, 0x11391),
        (0x113BB, 0x113C0),
        (0x113C5, 0x113C5),
        (0x113C7, 0x113C8),
        (0x113CE, 0x113D0),
        (0x113D2, 0x113D2),
        (0x113E1, 0x113E2),
        (0x11B60, 0x11B60),
        (0x11B62, 0x11B64),
        (0x11B66, 0x11B66),
        (0x11F5A, 0x11F5A),
        (0x1611E, 0x16129),
        (0x1612D, 0x1612F),
        (0x16D68, 0x16D6A),
        (0x1E5EE, 0x1E5EF),
        (0x1E6E3, 0x1E6E3),
        (0x1E6E6, 0x1E6E6),
        (0x1E6EE, 0x1E6EF),
        (0x1E6F5, 0x1E6F5),
    ];

    private readonly PostgreSqlDatabase _database = database;

    [Fact]
    public void UpperOfEveryCodePointIsTheInterpreters()
    {
        AssertDifferent(
            text => PureQLText.Upper(text),
            codePoint => codePoint,
            SmallIn17
        );
    }

    [Fact]
    public void FoldCaseOfEveryCodePointIsTheInterpreters()
    {
        AssertDifferent(
            text => PureQLText.FoldCase(text),
            codePoint => codePoint,
            CapitalIn17
        );
    }

    [Fact]
    public void LowerOfEveryCodePointIsTheInterpreters()
    {
        AssertDifferent(
            text => PureQLText.Lower(text),
            codePoint => codePoint,
            CapitalIn17
        );
    }

    // Every code point after and before a capital sigma, with a letter beyond it
    // and without: the ones the rule of the final sigma skips, and the ones that
    // make a word.
    [Fact]
    public void LowerOfEveryCodePointAroundASigmaIsTheInterpreters()
    {
        AssertDifferent(
            text => PureQLText.Lower(text),
            codePoint =>
                $"A\u03A3{codePoint}A {codePoint}\u03A3 A{codePoint}\u03A3 A\u03A3{codePoint}",
            AroundSigmaIn17
        );
    }

    // Every code point alone, after a letter that composes, and among marks that
    // NFD orders and removeDiacritics drops, and one it keeps (U+302E).
    [Fact]
    public void RemoveDiacriticsOfEveryCodePointIsTheInterpreters()
    {
        IReadOnlyList<int> different = Different(
            text => PureQLText.RemoveDiacritics(text),
            codePoint => $"{codePoint} e{codePoint}\u0323\u0301\u302E{codePoint}\u0315o",
            [.. CodePoints().Except(Expanded(NormalizedSince16))]
        );

        Assert.Equal([], Hexadecimal(different));
    }

    // Texts of code points that decompose, compose, are reordered, map to
    // several or decide a sigma, in random order: composed, decomposed and
    // neither, with Hangul in syllables and in letters.
    [Fact]
    public void RandomTextIsMappedAsInMemory()
    {
        string[] parts =
        [
            "\u03A3",
            "\u03C3",
            "\u03C2",
            "A",
            "e",
            " ",
            "'",
            ".",
            "\u00AD",
            "\u00DF",
            "\u1E9E",
            "\u0130",
            "\u0131",
            "I",
            "\u0149",
            "\uFB01",
            "\u0390",
            "\u1F80",
            "\u0345",
            "\u01C5",
            "\u00E9",
            "\u1EC7",
            "\u0301",
            "\u0323",
            "\u0307",
            "\u0327",
            "\u0338",
            "\u20DD",
            "\u302E",
            "\u212B",
            "\u2126",
            "\uAC01",
            "\uAC00",
            "\u1100",
            "\u1161",
            "\u11A8",
            "\u0915",
            "\u093C",
            "\u0958",
            "\u094D",
            "\uFFFE",
            "\uFFFF",
            "\u2FA1\u0301",
            "\U0001D15E",
            "\U0001D165",
            "\U0001D16D",
            "\U00010400",
            "\U00010428",
            "\U0001F600",
            "\U000E0041",
        ];
        Random random = new(16);
        string[] texts =
        [
            "",
            .. Enumerable
                .Range(0, 20_000)
                .Select(_ =>
                    string.Concat(
                        Enumerable
                            .Range(0, random.Next(1, 9))
                            .Select(_ => parts[random.Next(parts.Length)])
                    )
                ),
        ];

        Expression<Func<string, string>>[] functions =
        [
            text => PureQLText.Upper(text),
            text => PureQLText.Lower(text),
            text => PureQLText.FoldCase(text),
            text => PureQLText.RemoveDiacritics(text),
            text => PureQLText.RemoveDiacritics(PureQLText.FoldCase(text)),
            text => PureQLText.Upper(PureQLText.RemoveDiacritics(text)),
        ];

        Assert.All(
            functions,
            function =>
                Assert.Equal(texts.Select(function.Compile()), Computed(function, texts))
        );
    }

    public static TheoryData<string> Expressions =>
        [
            .. Names.SelectMany(name =>
                new[]
                {
                    Of(name, Field("label")),
                    Of(name, Field("grp"), true),
                    Of(name, Joined(Field("label"), "\\u0130\\u0301 \\u039F\\u03A3")),
                    Of(name, Of("upper", Of("foldCase", Field("label")))),
                    Of("lower", Of(name, Joined(Field("label"), "\\u039F\\u03A3"))),
                    Of("removeDiacritics", Of(name, Field("label"))),
                    Compared("equal", Of(name, Field("label")), Text("apple")),
                    Compared(
                        "lessThan",
                        Of(name, Field("label")),
                        Of(name, Joined(Field("label"), "\\uFB01"))
                    ),
                    Matched(
                        "contains",
                        Of(name, Field("label")),
                        Of(name, Field("grp"), true)
                    ),
                    Matched("startsWith", Of(name, Field("label")), Of(name, Text("A"))),
                    Extreme("min", Of(name, Field("label"))),
                }
            ),
        ];

    [Theory]
    [MemberData(nameof(Expressions))]
    public void FunctionIsComputedByPostgreSqlAsInMemory(string expression)
    {
        _ = Translation.Translated(_database, Valued(expression));
    }

    public static TheoryData<string> Functions => [.. Names];

    // A mapped text is grouped, joined, counted, filtered and ordered by its code
    // points: "Äpfel" and "Straße" sort after every ASCII text.
    [Theory]
    [MemberData(nameof(Functions))]
    public void MappedTextIsAKey(string name)
    {
        string key = Of(name, Field("label"));
        string id = Selected("id", Field("id"));
        string count = $$"""{"operator": "count", "type": {{Type("integer")}} }""";
        string different =
            $$"""{"operator": "countDistinct", "type": {{Type("integer")}}, "selector": {{Of(name, Field("grp"), true)}} }""";

        _ = Translation.Translated(
            _database,
            Query(
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "where": {{Compared("notEqual", key, Text("z"))}},
                  "select": [{{id}}, {{Selected("value", key)}}],
                  "orderBy": [{"expression": {{key}} }, {"column": "id"}]
                }
                """
            )
        );
        _ = Translation.Translated(
            _database,
            Query(
                $$"""
                {
                  "from": {"entity": "t.readings"},
                  "groupBy": [{{Selected("key", key)}}],
                  "select": [
                    {{Selected(
                    "key",
                    $$"""{"key": "key", "type": {{Type("string")}} }"""
                )}},
                    {{Selected("count", count)}},
                    {{Selected("different", different)}}
                  ],
                  "orderBy": [{"column": "key"}]
                }
                """
            )
        );
        _ = Translation.Translated(
            _database,
            Query(
                $$"""
                {
                  "subqueries": [
                    {
                      "name": "s",
                      "query": {
                        "from": {"entity": "t.readings"},
                        "select": [{{id}}, {{Selected("key", key)}}]
                      }
                    }
                  ],
                  "from": {"entity": "t.readings"},
                  "joins": [
                    {
                      "kind": "inner",
                      "subquery": "s",
                      "on": {{Compared("equal", key, Column("key", "string"))}}
                    }
                  ],
                  "select": [{{id}}, {{Selected("other", Column("id", "integer"))}}],
                  "orderBy": [{"column": "id"}, {"column": "other"}]
                }
                """
            )
        );
    }

    private static string Selected(string alias, string expression)
    {
        return $$"""{"alias": "{{alias}}", "expression": {{expression}} }""";
    }

    private static string Column(string name, string type)
    {
        return $$"""{"source": "s", "field": "{{name}}", "type": {{Type(type)}} }""";
    }

    // No text fails a function, so PostgreSQL may compute it for the rows that do
    // not evaluate it: a window and an aggregate of one read in a branch.
    [Theory]
    [MemberData(nameof(Functions))]
    public void MappedTextIsReadInABranch(string name)
    {
        string late = Compared("greaterThan", Field("id"), Literal("integer", "3"));
        string mapped = Of(name, Field("label"));
        string order = $$"""[{"expression": {{Field("id")}} }]""";
        string first =
            $$"""{"operator": "first", "type": {{Type("string")}}, "selector": {{mapped}}, "orderBy": {{order}}, "over": {"partitionBy": [{{Field("grp")}}]} }""";

        _ = Translation.Translated(
            _database,
            Valued(
                $$"""{"operator": "if", "type": {{Type("string")}}, "condition": {{late}}, "then": {{first}}, "else": {{Field("label")}} }"""
            )
        );
    }

    // No text of PostgreSQL holds U+0000: the translator refuses a literal of it.
    [Theory]
    [MemberData(nameof(Functions))]
    public void TextWithALiteralPostgreSqlCannotHoldIsMappedInMemory(string name)
    {
        _ = Translation.Refused(
            _database,
            Valued(Of(name, Joined(Field("label"), "\\u0000")))
        );
    }

    // The code points for which the statement gives another text than the
    // interpreter are exactly those the server's version of Unicode changed.
    private void AssertDifferent(
        Expression<Func<string, string>> function,
        Func<string, string> context,
        (int, int)[] since17
    )
    {
        string version = Assert.Single(_database.Strings("SELECT unicode_version()"));
        IEnumerable<int> expected = version switch
        {
            "16.0" => [],
            "17.0" => Expanded(since17),
            _ => throw new NotSupportedException(
                $"The differences of Unicode {version} from 16.0 are not listed."
            ),
        };

        Assert.Equal(
            Hexadecimal(expected),
            Hexadecimal(Different(function, context, [.. CodePoints()]))
        );
    }

    // The code points whose text in the context the statement maps otherwise.
    private IReadOnlyList<int> Different(
        Expression<Func<string, string>> function,
        Func<string, string> context,
        IReadOnlyList<int> codePoints
    )
    {
        string[][] texts =
        [
            .. codePoints
                .Select(codePoint => context(char.ConvertFromUtf32(codePoint)))
                .Chunk(Block),
        ];
        Func<string, string> interpreter = function.Compile();
        string[] results =
        [
            .. Computed(
                    function,
                    [.. texts.Select(block => string.Join(Separator, block))]
                )
                .SelectMany(result => result.Split(Separator)),
        ];

        Assert.Equal(codePoints.Count, results.Length);

        return
        [
            .. codePoints
                .Zip(texts.SelectMany(block => block), results)
                .Where(item => interpreter(item.Second) != item.Third)
                .Select(item => item.First),
        ];
    }

    // The function of each text, computed by the statement the rewritten
    // function becomes.
    private IReadOnlyList<string> Computed(
        Expression<Func<string, string>> function,
        string[] texts
    )
    {
        IQueryable<string> query = texts
            .AsQueryable()
            .Select(
                Expression.Lambda<Func<string, string>>(
                    Rewriter.Rewritten(function.Body),
                    function.Parameters
                )
            );

        return _database.Strings(new PostgreSqlQuery(query.Expression).TextValue);
    }

    // Every code point a text of PostgreSQL holds, but the separator.
    private static IEnumerable<int> CodePoints()
    {
        return Enumerable
            .Range(2, 0x10FFFE)
            .Where(codePoint => codePoint is < 0xD800 or > 0xDFFF);
    }

    private static IEnumerable<int> Expanded((int First, int Last)[] ranges)
    {
        return ranges.SelectMany(range =>
            Enumerable.Range(range.First, range.Last - range.First + 1)
        );
    }

    private static IEnumerable<string> Hexadecimal(IEnumerable<int> codePoints)
    {
        return codePoints.Select(codePoint =>
            codePoint.ToString("X4", CultureInfo.InvariantCulture)
        );
    }

    private static string Of(string name, string operand, bool nullable = false)
    {
        return $$"""{"operator": "{{name}}", "type": {{Type("string", nullable)}}, "operand": {{operand}} }""";
    }

    private static string Text(string value)
    {
        return Literal("string", $"\"{value}\"");
    }

    private static string Joined(string left, string right)
    {
        return $$"""{"operator": "concat", "type": {{Type("string")}}, "values": [{{left}}, {{Text(right)}}]}""";
    }

    private static string Compared(string name, string left, string right)
    {
        return $$"""{"operator": "{{name}}", "type": {{Type("boolean")}}, "left": {{left}}, "right": {{right}} }""";
    }

    private static string Matched(string name, string operand, string pattern)
    {
        return $$"""{"operator": "{{name}}", "type": {{Type("boolean")}}, "operand": {{operand}}, "pattern": {{pattern}} }""";
    }

    private static string Extreme(string name, string selector)
    {
        return $$"""{"operator": "{{name}}", "type": {{Type("string")}}, "selector": {{selector}}}""";
    }
}
