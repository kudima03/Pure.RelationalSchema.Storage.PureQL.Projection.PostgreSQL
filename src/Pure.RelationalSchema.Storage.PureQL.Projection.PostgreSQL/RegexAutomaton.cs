namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// The automaton of a regular expression, its counted repetitions written out:
// states that take one character, and between them the steps that take none,
// each with its choices in the order a backtracking matcher tries them.
// Characters no set of the expression tells apart are one symbol, so a run
// over every text is one over the few symbols.
internal sealed class RegexAutomaton
{
    // The end of the text, where a character would be next.
    public const int End = -1;

    private readonly List<State> _states = [];

    private readonly int _group;

    // For each symbol, a code point of it.
    private readonly int[] _symbols;

    private readonly bool[] _words;

    // For the set of each state that takes a character, the symbols in it.
    private readonly Dictionary<RegexCodePoints, bool[]> _members;

    // The automaton of the expression, which notes the start and the end of
    // the group.
    public RegexAutomaton(RegexNode node, int group)
    {
        _group = group;
        Start = Compiled(node, Add(new State(Step.Accept)));

        RegexCodePoints[] sets =
        [
            .. _states.Select(state => state.Set).OfType<RegexCodePoints>().Distinct(),
        ];

        _symbols = Representatives([RegexCodePoints.WordCharacters, .. sets]);
        _words = Members(RegexCodePoints.WordCharacters);
        _members = sets.ToDictionary(set => set, Members);
    }

    private enum Step
    {
        Accept,
        Character,
        Position,
        Choice,
        Open,
        Close,
    }

    // The places a match may start at: the start of the text, and a place
    // after a character that is a word character, or is not.
    public static IEnumerable<Place> Starts =>
        [new(true, false), new(false, false), new(false, true)];

    public int Start { get; }

    // The steps all runs have taken so far, those that lead nowhere included.
    public int Steps { get; private set; }

    public IEnumerable<int> Symbols => Enumerable.Range(0, _symbols.Length);

    // The place after a character.
    public Place After(int symbol)
    {
        return new Place(false, _words[symbol]);
    }

    // Where a run at the state gets to without taking a character, when next
    // is what follows the place, in the order a backtracking matcher tries it:
    // an accepted match (null), or the state after the next character taken.
    // Of several ways to one state the first is given.
    public IReadOnlyList<int?> Reached(int state, Place place, int next)
    {
        return [.. Ways(state, place, next, false).Select(way => way.Target)];
    }

    // The same with every way to a state that opens or closes the group
    // otherwise.
    public IReadOnlyList<(int? Target, string Group)> Marked(
        int state,
        Place place,
        int next
    )
    {
        return Ways(state, place, next, true);
    }

    private List<(int? Target, string Group)> Ways(
        int start,
        Place place,
        int next,
        bool marked
    )
    {
        List<(int? Target, string Group)> ways = [];
        HashSet<(int State, string Group)> seen = [];
        Stack<(int State, string Group)> left = new([(start, string.Empty)]);

        while (left.TryPop(out (int State, string Group) way))
        {
            Steps++;

            if (!seen.Add((way.State, marked ? way.Group : string.Empty)))
            {
                continue;
            }

            State state = _states[way.State];

            switch (state.Step)
            {
                case Step.Accept:
                    ways.Add((null, way.Group));
                    break;
                case Step.Character when next != End && _members[state.Set!][next]:
                    ways.Add((state.Next, way.Group));
                    break;
                case Step.Position when Holds(state.Kind, place, next):
                    left.Push((state.Next, way.Group));
                    break;
                case Step.Choice:
                    left.Push((state.Other, way.Group));
                    left.Push((state.Next, way.Group));
                    break;
                case Step.Open:
                    left.Push((state.Next, way.Group + "("));
                    break;
                case Step.Close:
                    left.Push((state.Next, way.Group + ")"));
                    break;
                case Step.Character:
                case Step.Position:
                default:
                    break;
            }
        }

        return ways;
    }

    private bool Holds(char position, Place place, int next)
    {
        bool isBoundary = place.AfterWord != (next != End && _words[next]);

        return position switch
        {
            '^' => place.IsStart,
            '$' => next == End,
            'b' => isBoundary,
            _ => !isBoundary,
        };
    }

    // The state a run of the part starts at, after which it goes on at next.
    private int Compiled(RegexNode node, int next)
    {
        return node switch
        {
            RegexCharacter character => Add(
                new State(Step.Character, next, Set: character.Set)
            ),
            RegexPosition position => Add(
                new State(Step.Position, next, Kind: position.Kind)
            ),
            RegexGroup capture when capture.Number != _group => Compiled(
                capture.Body,
                next
            ),
            RegexGroup capture => Add(
                new State(
                    Step.Open,
                    Compiled(capture.Body, Add(new State(Step.Close, next)))
                )
            ),
            RegexSequence sequence => sequence
                .Parts.Reverse()
                .Aggregate(next, (after, part) => Compiled(part, after)),
            RegexAlternatives alternatives => alternatives
                .Branches.Reverse()
                .Select(branch => Compiled(branch, next))
                .Aggregate((others, branch) => Choice(branch, others, false)),
            RegexRepetition repetition => Compiled(repetition, next),
            _ => throw new NotSupportedException(node.GetType().Name),
        };
    }

    private int Compiled(RegexRepetition repetition, int next)
    {
        int start = next;

        if (repetition.Most is int most)
        {
            // The parts that may be left out, each in the one before.
            for (int count = repetition.Least; count < most; count++)
            {
                start = Choice(Compiled(repetition.Body, start), next, repetition.Lazy);
            }
        }
        else
        {
            start = Add(new State(Step.Choice));
            int body = Compiled(repetition.Body, start);
            _states[start] = Chosen(body, next, repetition.Lazy);
        }

        for (int count = 0; count < repetition.Least; count++)
        {
            start = Compiled(repetition.Body, start);
        }

        return start;
    }

    private int Choice(int first, int second, bool swapped)
    {
        return Add(Chosen(first, second, swapped));
    }

    private static State Chosen(int first, int second, bool swapped)
    {
        return swapped
            ? new State(Step.Choice, second, first)
            : new State(Step.Choice, first, second);
    }

    private int Add(State state)
    {
        _states.Add(state);
        return _states.Count - 1;
    }

    // One code point for each way the sets have of holding it or not. All code
    // points between two bounds of ranges are in the same sets.
    private static int[] Representatives(IReadOnlyList<RegexCodePoints> sets)
    {
        return
        [
            .. sets.SelectMany(set => set.Ranges)
                .Append((First: 1, Last: 0))
                .SelectMany(range => new[] { range.First, range.Last + 1 })
                .Where(codePoint =>
                    !new RegexCodePoints([(codePoint, codePoint)]).IsEmpty
                )
                .Distinct()
                .DistinctBy(codePoint =>
                    string.Concat(sets.Select(set => set.Contains(codePoint) ? '1' : '0'))
                ),
        ];
    }

    private bool[] Members(RegexCodePoints set)
    {
        return [.. _symbols.Select(set.Contains)];
    }

    // Where a run is in the text: at its start, or after a character, which is
    // a word character or not.
    public readonly record struct Place(bool IsStart, bool AfterWord);

    private sealed record State(
        Step Step,
        int Next = 0,
        int Other = 0,
        RegexCodePoints? Set = null,
        char Kind = default
    );
}
