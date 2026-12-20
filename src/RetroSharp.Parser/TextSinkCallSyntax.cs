namespace RetroSharp.Parser;

/// <summary>
/// A call that passes text to a text sink, as its lowering writes it (#1224, #3404): the values evaluated once before the
/// sink starts, then a block for the sink's start (<see cref="Begin"/>), a block for each part of the text
/// (<see cref="Parts"/>), each a call of the member that writes it, and a block for the call itself (<see cref="Call"/>),
/// which receives the sink. It keeps which statements make the one call and what each is, as Roslyn binds interpolated
/// text passed to a handler as one node whose handler calls it lowers in place, so a reader takes the call as a unit
/// instead of regrouping its statements. To any other reader it is a block of those statements, in that order; each
/// part stands in a block of its own, so a pass that puts statements before one puts them in its block.
/// </summary>
public sealed class TextSinkCallSyntax : BlockSyntax
{
    public TextSinkCallSyntax(List<StatementSyntax> statements, int parts)
        : base(statements)
    {
        PartCount = parts;
    }

    /// <summary>How many parts the text has.</summary>
    public int PartCount { get; }

    /// <summary>The values evaluated once, in written order, before the sink starts.</summary>
    public IEnumerable<StatementSyntax> Evaluated => Statements.Take(Statements.Count - PartCount - 2);

    /// <summary>The call of the sink's start, with the arguments of the call it names.</summary>
    public BlockSyntax Begin => (BlockSyntax)Statements[^(PartCount + 2)];

    /// <summary>The calls that write each part of the text, in order.</summary>
    public IReadOnlyList<BlockSyntax> Parts => [.. Statements.Skip(Statements.Count - PartCount - 1).Take(PartCount).Cast<BlockSyntax>()];

    /// <summary>The call itself, which receives the sink.</summary>
    public BlockSyntax Call => (BlockSyntax)Statements[^1];

    public override BlockSyntax WithStatements(List<StatementSyntax> statements) => new TextSinkCallSyntax(statements, PartCount) { ExpandedFrom = ExpandedFrom }.From(this);
}
