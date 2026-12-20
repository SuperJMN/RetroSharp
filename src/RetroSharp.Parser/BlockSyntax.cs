namespace RetroSharp.Parser;

public class BlockSyntax : StatementSyntax
{
    public BlockSyntax(List<StatementSyntax> statements)
    {
        Statements = statements;
    }

    public List<StatementSyntax> Statements { get; }

    /// <summary>The function whose body a lowering expanded in place into this block, if any.</summary>
    public FunctionSyntax? ExpandedFrom { get; init; }

    /// <summary>
    /// The block a pass rebuilds from this one with <paramref name="statements"/>, of the same kind: a pass that rewrites
    /// an existing block writes it with this, so a block that holds more than its statements, such as a call that passes
    /// text to a sink (<see cref="TextSinkCallSyntax"/>) or an expanded function's origin (<see cref="ExpandedFrom"/>),
    /// keeps it.
    /// </summary>
    public virtual BlockSyntax WithStatements(List<StatementSyntax> statements) =>
        new BlockSyntax(statements) { ExpandedFrom = ExpandedFrom };

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitBlock(this);
    }
}
