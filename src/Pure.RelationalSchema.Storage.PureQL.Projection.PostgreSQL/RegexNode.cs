namespace Pure.RelationalSchema.Storage.PureQL.Projection.PostgreSQL;

// A part of a regular expression of the specification's dialect.
internal abstract record RegexNode
{
    // Whether the part may match the empty text.
    public abstract bool IsNullable { get; }

    // How large the part is with its counted repetitions written out: its
    // characters, positions and alternatives.
    public abstract long Size { get; }

    // How many positions it holds then.
    public abstract long Positions { get; }
}

// One code point of a set.
internal sealed record RegexCharacter(RegexCodePoints Set) : RegexNode
{
    public override bool IsNullable => false;

    public override long Size => 1;

    public override long Positions => 0;
}

// A position: ^ and $, the ends of the text, b, a word boundary, and B, a
// position that is none.
internal sealed record RegexPosition(char Kind) : RegexNode
{
    public override bool IsNullable => true;

    public override long Size => 1;

    public override long Positions => 1;
}

// Parts one after another; of none, the empty text.
internal sealed record RegexSequence(IReadOnlyList<RegexNode> Parts) : RegexNode
{
    public override bool IsNullable => Parts.All(part => part.IsNullable);

    public override long Size => Parts.Sum(part => part.Size);

    public override long Positions => Parts.Sum(part => part.Positions);
}

// Alternatives, the first that lets the whole expression match taken.
internal sealed record RegexAlternatives(IReadOnlyList<RegexNode> Branches) : RegexNode
{
    public override bool IsNullable => Branches.Any(branch => branch.IsNullable);

    public override long Size => Branches.Sum(branch => branch.Size + 1);

    public override long Positions => Branches.Sum(branch => branch.Positions);
}

// A capturing group, numbered from 1 by its opening parenthesis.
internal sealed record RegexGroup(int Number, RegexNode Body) : RegexNode
{
    public override bool IsNullable => Body.IsNullable;

    public override long Size => Body.Size;

    public override long Positions => Body.Positions;
}

// A part from Least to Most times, or without an end; as many as possible
// first, or as few when it is lazy.
internal sealed record RegexRepetition(RegexNode Body, int Least, int? Most, bool Lazy)
    : RegexNode
{
    // The largest count PostgreSQL reads (DUPMAX).
    public const int LargestCount = 255;

    public override bool IsNullable => Least == 0 || Body.IsNullable;

    public override long Size => WrittenOut(Body.Size);

    public override long Positions => WrittenOut(Body.Positions);

    // Whether the body may match more than once.
    public bool IsRepeating => Most is null or > 1;

    // Whether it matters that the quantifier is lazy.
    public bool IsLazy => Lazy && Least != Most;

    // A size once for each repetition, up to a bound no expression that is
    // written reaches: repetitions of repetitions multiply.
    private long WrittenOut(long size)
    {
        return Math.Min(int.MaxValue, size) * Math.Max(1, Most ?? (Least + 1));
    }
}
