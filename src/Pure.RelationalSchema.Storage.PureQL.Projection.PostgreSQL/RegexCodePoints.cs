using System.Text;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// A set of the code points a text in PostgreSQL can hold, which are all but
// U+0000 and the surrogates: what a literal, a class or an escape of a
// regular expression matches. The ranges given may overlap, in any order.
internal sealed class RegexCodePoints(IEnumerable<(int First, int Last)> ranges)
{
    private const int Largest = 0x10FFFF;

    // The parts of the code points a text can hold.
    private static readonly (int First, int Last)[] Held =
    [
        (0x1, 0xD7FF),
        (0xE000, Largest),
    ];

    private readonly (int First, int Last)[] _ranges =
    [
        .. Merged(ranges.SelectMany(Possible)),
    ];

    public static RegexCodePoints Digits { get; } = new([('0', '9')]);

    public static RegexCodePoints WordCharacters { get; } =
        new([('0', '9'), ('A', 'Z'), ('_', '_'), ('a', 'z')]);

    // Tab, line feed, vertical tab, form feed, carriage return and space.
    public static RegexCodePoints WhiteSpace { get; } = new([('\t', '\r'), (' ', ' ')]);

    public static RegexCodePoints LineFeed { get; } = new([('\n', '\n')]);

    public IReadOnlyList<(int First, int Last)> Ranges => _ranges;

    public bool IsEmpty => _ranges.Length == 0;

    // The code points a text can hold that are not in the set.
    public RegexCodePoints Inverse()
    {
        List<(int First, int Last)> inverse = [];
        int next = 0;

        foreach ((int first, int last) in _ranges)
        {
            inverse.Add((next, first - 1));
            next = last + 1;
        }

        return new RegexCodePoints(inverse.Append((next, Largest)));
    }

    public bool Contains(int codePoint)
    {
        return _ranges.Any(range => range.First <= codePoint && codePoint <= range.Last);
    }

    // The set in PostgreSQL's regular expressions: a character, the dot, which
    // matches any one there, or a class; of the set and its inverse the one
    // that does not reach to the last code point.
    public string Written()
    {
        RegexCodePoints inverse = Inverse();

        return inverse.IsEmpty ? "."
            : _ranges is [(int first, int last)] && first == last
                ? Character(first, false)
            : Contains(Largest) ? $"[^{inverse.Members()}]"
            : $"[{Members()}]";
    }

    private string Members()
    {
        return string.Concat(
            _ranges.Select(range =>
                range.First == range.Last ? Character(range.First, true)
                : range.First + 1 == range.Last
                    ? Character(range.First, true) + Character(range.Last, true)
                : $"{Character(range.First, true)}-{Character(range.Last, true)}"
            )
        );
    }

    // A code point that stands for itself: a backslash before one that has a
    // meaning there, and an escape for one that is not seen.
    private static string Character(int codePoint, bool inClass)
    {
        return codePoint switch
        {
            '\t' => @"\t",
            '\n' => @"\n",
            '\r' => @"\r",
            < ' ' or 0x7F => $@"\u{codePoint:x4}",
            _ when (inClass ? @"\[]^-" : @"\()[]{}*+?|^$.").Contains((char)codePoint)
                    && codePoint < 0x7F => $@"\{(char)codePoint}",
            _ => new Rune(codePoint).ToString(),
        };
    }

    private static IEnumerable<(int First, int Last)> Possible(
        (int First, int Last) range
    )
    {
        return Held.Select(held =>
                (
                    First: Math.Max(range.First, held.First),
                    Last: Math.Min(range.Last, held.Last)
                )
            )
            .Where(part => part.First <= part.Last);
    }

    // The ranges in ascending order, those that touch or overlap joined.
    private static List<(int First, int Last)> Merged(
        IEnumerable<(int First, int Last)> ranges
    )
    {
        List<(int First, int Last)> merged = [];

        foreach ((int first, int last) in ranges.Order())
        {
            if (merged.Count > 0 && first <= merged[^1].Last + 1)
            {
                merged[^1] = (merged[^1].First, Math.Max(merged[^1].Last, last));
            }
            else
            {
                merged.Add((first, last));
            }
        }

        return merged;
    }
}
