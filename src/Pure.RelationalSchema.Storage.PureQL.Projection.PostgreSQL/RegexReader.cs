using System.Globalization;
using System.Text;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// Reads a regular expression of the specification's dialect that the
// interpreter has accepted (PureQLText.RegexGroups), so it is well formed.
internal sealed class RegexReader
{
    private readonly string _pattern;

    private int _index;

    private int _groups;

    private RegexReader(string pattern)
    {
        _pattern = pattern;
    }

    public static RegexNode Read(string pattern)
    {
        return new RegexReader(pattern).Alternatives();
    }

    // The alternatives up to the end of the pattern or of the group.
    private RegexNode Alternatives()
    {
        List<RegexNode> branches = [Sequence()];

        while (Takes('|'))
        {
            branches.Add(Sequence());
        }

        return branches.Count == 1 ? branches[0] : new RegexAlternatives(branches);
    }

    private RegexNode Sequence()
    {
        List<RegexNode> parts = [];

        while (_index < _pattern.Length && _pattern[_index] is not ('|' or ')'))
        {
            parts.Add(Repeated(Part()));
        }

        return parts.Count == 1 ? parts[0] : new RegexSequence(parts);
    }

    private RegexNode Part()
    {
        if (Takes('('))
        {
            int number =
                _index < _pattern.Length && _pattern[_index] == '?' ? 0 : ++_groups;
            _index += number == 0 ? 2 : 0;
            RegexNode body = Alternatives();
            _index++;
            return number == 0 ? body : new RegexGroup(number, body);
        }

        return Takes('^') ? new RegexPosition('^')
            : Takes('$') ? new RegexPosition('$')
            : Takes('.') ? new RegexCharacter(RegexCodePoints.LineFeed.Inverse())
            : Takes('[') ? new RegexCharacter(Class())
            : Takes('\\') ? Escaped()
            : new RegexCharacter(Single(CodePoint()));
    }

    // A quantifier, if one follows the part, and the ? that makes it lazy.
    private RegexNode Repeated(RegexNode body)
    {
        (int Least, int? Most)? counts =
            Takes('*') ? (0, null)
            : Takes('+') ? (1, null)
            : Takes('?') ? (0, 1)
            : Takes('{') ? Counts()
            : null;

        return counts is (int least, _)
            ? new RegexRepetition(body, least, counts.Value.Most, Takes('?'))
            : body;
    }

    private (int Least, int? Most) Counts()
    {
        int least = Count();
        int? most =
            !Takes(',') ? least
            : _pattern[_index] == '}' ? null
            : Count();
        _index++;
        return (least, most);
    }

    private int Count()
    {
        int start = _index;

        while (char.IsAsciiDigit(_pattern[_index]))
        {
            _index++;
        }

        return int.Parse(_pattern[start.._index], CultureInfo.InvariantCulture);
    }

    private RegexNode Escaped()
    {
        return _pattern[_index] is 'b' or 'B'
            ? new RegexPosition(_pattern[_index++])
            : new RegexCharacter(EscapedSet());
    }

    // What an escape stands for: a set, or one code point.
    private RegexCodePoints EscapedSet()
    {
        return _pattern[_index++] switch
        {
            'd' => RegexCodePoints.Digits,
            'D' => RegexCodePoints.Digits.Inverse(),
            'w' => RegexCodePoints.WordCharacters,
            'W' => RegexCodePoints.WordCharacters.Inverse(),
            's' => RegexCodePoints.WhiteSpace,
            'S' => RegexCodePoints.WhiteSpace.Inverse(),
            't' => Single('\t'),
            'n' => Single('\n'),
            'r' => Single('\r'),
            char symbol => Single(symbol),
        };
    }

    // The members of a class up to its end. An escape that stands for several
    // code points starts no range.
    private RegexCodePoints Class()
    {
        bool negated = Takes('^');
        List<(int First, int Last)> ranges = [];

        while (!Takes(']'))
        {
            if (_pattern[_index] == '\\' && "dDwWsS".Contains(_pattern[_index + 1]))
            {
                _index++;
                ranges.AddRange(EscapedSet().Ranges);
                continue;
            }

            int first = Member();
            bool isRange = _pattern[_index] == '-' && _pattern[_index + 1] != ']';
            _index += isRange ? 1 : 0;
            ranges.Add((first, isRange ? Member() : first));
        }

        RegexCodePoints set = new(ranges);

        return negated ? set.Inverse() : set;
    }

    private int Member()
    {
        return Takes('\\')
            ? _pattern[_index++] switch
            {
                't' => '\t',
                'n' => '\n',
                'r' => '\r',
                char symbol => symbol,
            }
            : CodePoint();
    }

    // The code point at the index, a surrogate without its pair included.
    private int CodePoint()
    {
        int codePoint = Rune.TryGetRuneAt(_pattern, _index, out Rune rune)
            ? rune.Value
            : _pattern[_index];
        _index += codePoint > char.MaxValue ? 2 : 1;
        return codePoint;
    }

    private static RegexCodePoints Single(int codePoint)
    {
        return new RegexCodePoints([(codePoint, codePoint)]);
    }

    private bool Takes(char symbol)
    {
        bool taken = _index < _pattern.Length && _pattern[_index] == symbol;
        _index += taken ? 1 : 0;
        return taken;
    }
}
