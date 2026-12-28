using Pure.RelationalSchema.ColumnType;
using Pure.RelationalSchema.Storage.Abstractions;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL.Tests.Data;

// Texts regular expressions are matched against, entity t.words: every
// character of ASCII but U+0000 on its own and characters beyond it, every
// text of up to four of a few characters, random ones of more, lines, and a
// null.
internal static class Words
{
    public static IReadOnlyList<string> All { get; } = [.. Made().Distinct()];

    public static IStoredSchemaDataSet Dataset { get; } =
        new InlineTable(
            "t",
            "words",
            ("id", new LongColumnType()),
            ("word", new StringColumnType())
        ).With([.. All.Select((word, index) => new[] { $"{index}", word })]);

    private static IEnumerable<string> Made()
    {
        yield return string.Empty;

        for (char character = '\u0001'; character <= '\u00A0'; character++)
        {
            yield return character.ToString();
        }

        foreach (
            string character in (string[])
                [
                    "é",
                    "ß",
                    "İ",
                    "ı",
                    "ſ",
                    "\u0301",
                    "\u0663",
                    "\u2028",
                    "\u212A",
                    "\u3000",
                    "\uD7FF",
                    "\uE000",
                    "\uFFFD",
                    "\uFFFF",
                    "\U00010000",
                    "😀",
                    "😁",
                    "😂",
                    "\U0010FFFF",
                ]
        )
        {
            yield return character;
            yield return $"a{character}b";
        }

        List<string> texts = [string.Empty];

        for (int length = 1; length <= 4; length++)
        {
            texts = [.. texts.SelectMany(text => "ab-".Select(last => text + last))];

            foreach (string text in texts)
            {
                yield return text;
            }
        }

        yield return "ann@example.com";
        yield return "ann@bob@example.co.uk";
        yield return "AB-123 xy_9";
        yield return "a line\nand another\n";
        yield return "\n";
        yield return "a\r\nb";
        yield return "<a><b>c</b></a>";
        yield return "\"a\" and \"b\"";
        yield return @"\1 $1 \\ $&";

        Random random = new(42);
        string[] characters = ["a", "b", "c", "a", "b", "1", "_", " ", "é", "😀", "\n"];

        for (int count = 0; count < 150; count++)
        {
            yield return string.Concat(
                Enumerable
                    .Range(0, random.Next(5, 13))
                    .Select(_ => characters[random.Next(characters.Length)])
            );
        }
    }
}
