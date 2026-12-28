namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// Which of the matches of a regular expression that start at one place the
// specification finds, over every text. It tries alternatives from left to
// right, a greedy quantifier with as many repetitions as possible first and a
// lazy one with as few, where PostgreSQL finds the longest match, or the
// shortest one; the leftmost start is the same in both. The questions are
// answered by running the automaton of the expression over every text at once:
// a yes is a proof, and an expression that would take too many steps gets a no.
// No part that may be empty is repeated: a backtracking matcher ends a repetition
// that takes nothing, which the automaton does not say.
internal sealed class RegexMatches(RegexNode node, int group)
{
    // The most steps of the automaton the questions about it take.
    private const int Limit = 50_000;

    private readonly RegexNode _node = node;

    private readonly int _group = group;

    private readonly RegexAutomaton _automaton = new(node, group);

    // The one way every match starts.
    private IEnumerable<(Way[] Ways, RegexAutomaton.Place Place)> First =>
        RegexAutomaton.Starts.Select(start =>
            (new Way[] { new(_automaton.Start, false) }, start)
        );

    // Whether the match found is always the longest one. The ways a match may
    // still take are held in the order they are tried, each state once, as the
    // first way to a state has every match a later one has. Once a way has
    // matched, those after it are never taken: none of them may match where
    // no way before that match does.
    public bool AreLongest()
    {
        return Holds(First, Key, Longer);
    }

    // Whether the match found is always the shortest one: where a way first
    // matches, none that goes on is tried before it.
    public bool AreShortest()
    {
        return Holds(First, Key, Shorter);
    }

    // Whether what the group holds follows from where the match starts and
    // ends, or is found by the same rule in both.
    public bool HoldTheSameGroup()
    {
        return !IsSkippedInARepetition(_node, false)
            && (IsGreedyRow(_node) || IsOneWay());
    }

    // A greedy quantifier over one character each, one after another, with
    // positions and groups between them: each takes as much as it can while
    // the others still match, from left to right, in both. PostgreSQL divides
    // a match among its parts so, the earlier ones first, and here the part
    // before a group, the group and the rest are each as long as any match of
    // that length makes them.
    private static bool IsGreedyRow(RegexNode node)
    {
        return node switch
        {
            RegexCharacter or RegexPosition => true,
            RegexSequence sequence => sequence.Parts.All(IsGreedyRow),
            RegexGroup group => IsGreedyRow(group.Body),
            RegexRepetition repetition => repetition.Body is RegexCharacter
                && !repetition.IsLazy,
            _ => false,
        };
    }

    // Whether any two ways to match the same text open and close the group at
    // the same places.
    private bool IsOneWay()
    {
        return Holds<(int First, int Second, bool Differ)>(
            [
                .. RegexAutomaton.Starts.Select(start =>
                    ((_automaton.Start, _automaton.Start, false), start)
                ),
            ],
            pair => $"{pair.First} {pair.Second} {pair.Differ}",
            Paired
        );
    }

    private IReadOnlyList<(int First, int Second, bool Differ)>? Paired(
        (int First, int Second, bool Differ) pair,
        RegexAutomaton.Place place,
        int next
    )
    {
        List<(int First, int Second, bool Differ)> pairs = [];
        IReadOnlyList<(int? Target, string Group)> seconds = _automaton.Marked(
            pair.Second,
            place,
            next
        );

        foreach ((int? first, string one) in _automaton.Marked(pair.First, place, next))
        {
            foreach ((int? second, string other) in seconds)
            {
                bool differ = pair.Differ || one != other;

                if (first is null && second is null && differ)
                {
                    return null;
                }

                if (first is int left && second is int right)
                {
                    pairs.Add((Math.Min(left, right), Math.Max(left, right), differ));
                }
            }
        }

        return pairs;
    }

    private IReadOnlyList<Way[]>? Longer(Way[] ways, RegexAutomaton.Place place, int next)
    {
        List<Way> after = [];
        HashSet<int?> reached = [];
        bool matched = false;

        foreach (Way way in ways)
        {
            foreach (int? target in _automaton.Reached(way.State, place, next))
            {
                bool late = way.IsLate || matched;

                if (target is int state)
                {
                    if (reached.Add(state))
                    {
                        after.Add(new Way(state, late));
                    }
                }
                else if (!matched)
                {
                    if (late)
                    {
                        return null;
                    }

                    matched = true;
                }
            }
        }

        return after.Count == 0
            ? []
            :
            [
                [.. after],
            ];
    }

    private IReadOnlyList<Way[]>? Shorter(
        Way[] ways,
        RegexAutomaton.Place place,
        int next
    )
    {
        List<int?> targets =
        [
            .. ways.SelectMany(way => _automaton.Reached(way.State, place, next))
                .Distinct(),
        ];
        int match = targets.IndexOf(null);

        return match > 0 ? null
            : match == 0 || targets.Count == 0 ? []
            :
            [
                [.. targets.Select(target => new Way(target!.Value, false))],
            ];
    }

    // Whether no run fails: next gives the runs after one more character, or
    // null for one that fails.
    private bool Holds<TRun>(
        IEnumerable<(TRun Run, RegexAutomaton.Place Place)> starts,
        Func<TRun, string> key,
        Func<TRun, RegexAutomaton.Place, int, IReadOnlyList<TRun>?> next
    )
    {
        HashSet<(string Run, RegexAutomaton.Place Place)> seen = [];
        Stack<(TRun Run, RegexAutomaton.Place Place)> left = new(starts);

        while (left.TryPop(out (TRun Run, RegexAutomaton.Place Place) run))
        {
            if (!seen.Add((key(run.Run), run.Place)))
            {
                continue;
            }

            if (
                _automaton.Steps > Limit
                || next(run.Run, run.Place, RegexAutomaton.End) is null
            )
            {
                return false;
            }

            foreach (int symbol in _automaton.Symbols)
            {
                if (next(run.Run, run.Place, symbol) is not IReadOnlyList<TRun> following)
                {
                    return false;
                }

                foreach (TRun after in following)
                {
                    left.Push((after, _automaton.After(symbol)));
                }
            }
        }

        return true;
    }

    private static string Key(Way[] ways)
    {
        return string.Join(' ', ways.Select(way => way.IsLate ? ~way.State : way.State));
    }

    // Whether the group is in a repetition that may leave it out: the
    // specification keeps what it held in an earlier repetition, PostgreSQL
    // nothing. A group that is never reached is no group there either.
    private bool IsSkippedInARepetition(RegexNode node, bool isRepeated)
    {
        return node switch
        {
            RegexSequence sequence => sequence.Parts.Any(part =>
                IsSkippedInARepetition(part, isRepeated)
            ),
            RegexAlternatives alternatives => alternatives.Branches.Any(branch =>
                (isRepeated && Holds(branch)) || IsSkippedInARepetition(branch, false)
            ),
            RegexGroup group => IsSkippedInARepetition(group.Body, isRepeated),
            RegexRepetition repetition => (
                Holds(repetition.Body)
                && (repetition.Most == 0 || (isRepeated && repetition.Least == 0))
            )
                || IsSkippedInARepetition(
                    repetition.Body,
                    isRepeated || repetition.IsRepeating
                ),
            _ => false,
        };
    }

    // Whether the group is in the part.
    private bool Holds(RegexNode node)
    {
        return node switch
        {
            RegexSequence sequence => sequence.Parts.Any(Holds),
            RegexAlternatives alternatives => alternatives.Branches.Any(Holds),
            RegexGroup group => group.Number == _group || Holds(group.Body),
            RegexRepetition repetition => Holds(repetition.Body),
            _ => false,
        };
    }

    // A way a match may go on: the state it is at, and whether another way was
    // tried before it and has matched.
    private readonly record struct Way(int State, bool IsLate);
}
