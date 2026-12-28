using System.Linq.Expressions;
using Linq.Expressions.Translation.PostgreSql;

namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// matchesRegex, extractRegex and replaceRegex by PostgreSQL's regular
// expressions, for the patterns that mean the same there. A pattern and the
// number of a group are literals or parameters, so what a query runs with is
// known when its tree is rewritten: the pattern is read, written as one of
// PostgreSQL's (RegexWriter), and the call left as it is where PostgreSQL
// might find another match.
//
// Whether a pattern matches at all depends on neither the order of its
// alternatives nor on how greedy it is, so matchesRegex takes every pattern
// PostgreSQL can read. What is extracted or replaced is the match PostgreSQL
// finds, the longest at the leftmost place or, asked for, the shortest: a
// pattern whose match by the specification's rule, that of a backtracking
// matcher, is always one of the two (RegexMatches).
internal static class RegularExpressions
{
    // How large a pattern PostgreSQL is given. It fails the statement for an
    // expression whose automaton takes too much of its memory, and one of a
    // few hundred optional characters in a row takes it a second to read.
    private const int Largest = 500;

    // The same for one with positions (^ $ \b \B) but at its ends, by their
    // number: PostgreSQL moves each of them through the automaton, which
    // doubles with each. Sixteen in a row are too many for it.
    private const int LargestAroundPositions = 300;

    private const int MostPositions = 8;

    // No pattern of that size needs a longer text but one of many ranges, and
    // reading one goes as deep as its groups.
    private const int LongestText = 2000;

    // matchesRegex: operand COLLATE "C" ~ pattern.
    public static Expression? Matches(MethodCallExpression call)
    {
        return IsHeld(call.Arguments[0]) && Read(call.Arguments[1]) is RegexNode pattern
            ? Expression.Call(
                typeof(PostgreSqlRegex).GetMethod(nameof(PostgreSqlRegex.RegexpLike))!,
                call.Arguments[0],
                Expression.Constant(new RegexWriter(0).Written(pattern))
            )
            : null;
    }

    // extractRegex(operand, pattern[, group]): REGEXP_SUBSTR, the first match,
    // or the one group of the pattern written that captures.
    public static Expression? Extract(MethodCallExpression call)
    {
        return
            IsHeld(call.Arguments[0])
            && Read(call.Arguments[1]) is RegexNode pattern
            && Group(call) is int group
            && Written(pattern, group) is string written
            ? Extracted(call.Arguments[0], written, group > 0)
            : null;
    }

    // replaceRegex: REGEXP_REPLACE of every match. The replacement is literal
    // text, and a backslash in it, which PostgreSQL reads as the start of a
    // reference to a group, is doubled.
    public static Expression? Replace(MethodCallExpression call)
    {
        return
            IsHeld(call.Arguments[0])
            && IsHeld(call.Arguments[2])
            && Read(call.Arguments[1]) is RegexNode pattern
            && Written(pattern, 0) is string written
            ? Expression.Call(
                typeof(PostgreSqlRegex).GetMethod(nameof(PostgreSqlRegex.RegexpReplace))!,
                call.Arguments[0],
                Expression.Constant(written),
                Literal(call.Arguments[2])
            )
            : null;
    }

    // The group asked for, 0 for the whole match, or null for one the pattern
    // does not have, which fails in memory, or that is not known here.
    private static int? Group(MethodCallExpression call)
    {
        return call.Arguments.Count == 2 ? 0
            : Closed.TryValue(call.Arguments[2], out long group)
            && group >= 1
            && group <= PureQLText.RegexGroups(Closed.Value<string>(call.Arguments[1]))
                ? (int)group
            : null;
    }

    private static MethodCallExpression Extracted(
        Expression operand,
        string pattern,
        bool isGroup
    )
    {
        return isGroup
            ? Expression.Call(
                typeof(PostgreSqlRegex).GetMethod(
                    nameof(PostgreSqlRegex.RegexpSubstr),
                    [typeof(string), typeof(string), typeof(int)]
                )!,
                operand,
                Expression.Constant(pattern),
                Expression.Constant(1)
            )
            : Expression.Call(
                typeof(PostgreSqlRegex).GetMethod(
                    nameof(PostgreSqlRegex.RegexpSubstr),
                    [typeof(string), typeof(string)]
                )!,
                operand,
                Expression.Constant(pattern)
            );
    }

    private static string? Written(RegexNode pattern, int group)
    {
        RegexMatches matches = new(pattern, group);
        bool longest = matches.AreLongest();

        return
            (longest || matches.AreShortest())
            && (group == 0 || matches.HoldTheSameGroup())
            ? new RegexWriter(group).Written(pattern, !longest)
            : null;
    }

    // The pattern, or null where PostgreSQL cannot be given it: it is no
    // literal or parameter, not one of the dialect (which fails in memory),
    // repeats a part more often than PostgreSQL counts, takes too much of its
    // memory, or matches a code point no text in PostgreSQL holds.
    //
    // Nor is one that repeats a part that may be empty, or in which a matcher
    // may have to go back into more than the repetitions of one character. The
    // regular expressions of .NET, with which the interpreter matches, do not
    // always go back there, and miss matches that PostgreSQL finds:
    // (?:[bc]{1,3}|)+[^a]+[^a] in "\u00E9b", (?:b(?:a|ac)?){2} in "bacb". A
    // query gives the same result wherever it runs, so these stay in memory.
    private static RegexNode? Read(Expression pattern)
    {
        if (
            !Closed.TryValue(pattern, out string? text)
            || text.Length > LongestText
            || !IsPattern(text)
        )
        {
            return null;
        }

        RegexNode node = RegexReader.Read(text);

        return IsSmall(node) && IsWritable(node, false) ? node : null;
    }

    private static bool IsSmall(RegexNode node)
    {
        IReadOnlyList<RegexNode> parts = node is RegexSequence sequence
            ? sequence.Parts
            : [node];
        long ends =
            (parts is [RegexPosition { Kind: '^' }, _, ..] ? 1 : 0)
            + (parts is [_, .., RegexPosition { Kind: '$' }] ? 1 : 0);

        return node.Size <= Largest
            && node.Positions <= MostPositions
            && node.Size * (node.Positions - ends) <= LargestAroundPositions;
    }

    private static bool IsPattern(string text)
    {
        try
        {
            _ = PureQLText.RegexGroups(text);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool IsWritable(RegexNode node, bool isRepeated)
    {
        return node switch
        {
            RegexCharacter character => !character.Set.IsEmpty,
            RegexSequence sequence => sequence.Parts.All(part =>
                IsWritable(part, isRepeated)
            ),
            RegexAlternatives alternatives => alternatives.Branches.All(branch =>
                IsWritable(branch, isRepeated)
            ) && !(isRepeated && !IsOneChoice(alternatives)),
            RegexGroup group => IsWritable(group.Body, isRepeated),
            RegexRepetition repetition => repetition.Least <= RegexRepetition.LargestCount
                && repetition.Most is null or <= RegexRepetition.LargestCount
                && !(repetition.IsRepeating && repetition.Body.IsNullable)
                && !(isRepeated && repetition.Body is not RegexCharacter)
                && IsWritable(repetition.Body, isRepeated || repetition.IsRepeating),
            _ => true,
        };
    }

    // Whether at most one of the alternatives matches at any place, and in one
    // way: each is a row of characters, and no two start with the same one.
    private static bool IsOneChoice(RegexAlternatives alternatives)
    {
        RegexCodePoints?[] firsts = [.. alternatives.Branches.Select(FirstOfARow)];

        return firsts.All(first => first is not null)
            && firsts
                .Index()
                .All(first =>
                    firsts.Take(first.Index).All(other => AreApart(first.Item!, other!))
                );
    }

    private static RegexCodePoints? FirstOfARow(RegexNode node)
    {
        return node switch
        {
            RegexCharacter character => character.Set,
            RegexGroup group => FirstOfARow(group.Body),
            RegexSequence { Parts: [RegexNode first, ..] } sequence
                when sequence.Parts.All(part => FirstOfARow(part) is not null) =>
                FirstOfARow(first),
            _ => null,
        };
    }

    private static bool AreApart(RegexCodePoints one, RegexCodePoints other)
    {
        return one.Ranges.All(range =>
            other.Ranges.All(apart =>
                range.Last < apart.First || apart.Last < range.First
            )
        );
    }

    // Whether a text is computed by the statement or, given to it, is one it
    // can hold: no U+0000 and no surrogate without its pair.
    private static bool IsHeld(Expression text)
    {
        return !Closed.TryValue(text, out string? value)
            || (
                !value.Contains('\0')
                && value.Count(char.IsSurrogate)
                    == 2 * value.EnumerateRunes().Count(rune => !rune.IsBmp)
            );
    }

    private static Expression Literal(Expression replacement)
    {
        return Closed.TryValue(replacement, out string? value) && !value.Contains('\\')
            ? replacement
            : Expression.Call(
                replacement,
                typeof(string).GetMethod(
                    nameof(string.Replace),
                    [typeof(string), typeof(string)]
                )!,
                Expression.Constant(@"\"),
                Expression.Constant(@"\\")
            );
    }
}
