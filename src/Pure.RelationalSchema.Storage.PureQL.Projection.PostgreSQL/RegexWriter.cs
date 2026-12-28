using System.Globalization;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// Writes a regular expression as an advanced regular expression (ARE) of
// PostgreSQL that matches the same texts. Every quantifier is greedy and no
// group captures but the one that is read: which of several matches is found
// is not left to PostgreSQL's rules for a mix of them.
internal sealed class RegexWriter(int group)
{
    // The expression, which takes the longest match, or with shortest the
    // shortest: PostgreSQL gives a whole expression the preference of the
    // quantifier {1,1} or {1,1}? around it.
    public string Written(RegexNode node, bool shortest = false)
    {
        return shortest ? $"(?:{Of(node)}){{1,1}}?" : Of(node);
    }

    private string Of(RegexNode node)
    {
        return node switch
        {
            RegexCharacter character => character.Set.Written(),
            RegexPosition position => position.Kind switch
            {
                'b' => @"\y",
                'B' => @"\Y",
                char end => end.ToString(),
            },
            RegexSequence sequence => string.Concat(sequence.Parts.Select(Part)),
            RegexAlternatives alternatives => string.Join(
                '|',
                alternatives.Branches.Select(Of)
            ),
            RegexGroup capture => capture.Number == group
                ? $"({Of(capture.Body)})"
                : Of(capture.Body),
            RegexRepetition repetition => Atom(repetition.Body) + Quantifier(repetition),
            _ => throw new NotSupportedException(node.GetType().Name),
        };
    }

    // A part of a sequence: alternatives are held together by a group.
    private string Part(RegexNode node)
    {
        return Uncaptured(node) is RegexAlternatives ? $"(?:{Of(node)})" : Of(node);
    }

    // What a quantifier repeats: a character, the group that is read, or a
    // group around anything else.
    private string Atom(RegexNode node)
    {
        RegexNode body = Uncaptured(node);

        return body is RegexCharacter or RegexGroup ? Of(body) : $"(?:{Of(body)})";
    }

    private RegexNode Uncaptured(RegexNode node)
    {
        return node is RegexGroup capture && capture.Number != group
            ? Uncaptured(capture.Body)
            : node;
    }

    private static string Quantifier(RegexRepetition repetition)
    {
        string least = repetition.Least.ToString(CultureInfo.InvariantCulture);

        return (repetition.Least, repetition.Most) switch
        {
            (0, null) => "*",
            (1, null) => "+",
            (0, 1) => "?",
            (_, null) => $"{{{least},}}",
            (int from, int to) when from == to => $"{{{least}}}",
            (_, int most) => $"{{{least},{most.ToString(CultureInfo.InvariantCulture)}}}",
        };
    }
}
