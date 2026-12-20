namespace RetroSharp.Parser;

/// <summary>
/// One name. A path of names, such as <c>pool.slots</c>, is a <see cref="MemberAccessSyntax"/> over it, which readers
/// walk; no reader splits a name. A type pattern's start still holds its type's text (#2846).
/// </summary>
public class IdentifierSyntax : ExpressionSyntax
{
    public string Identifier { get; internal set; }

    /// <summary>Written after <c>global::</c>: the name is looked up in the global namespace only.</summary>
    public bool IsGlobal { get; init; }

    /// <summary>
    /// The compiler local the name reads, as its declaration says why the compiler declared it
    /// (<see cref="DeclarationSyntax.CompilerStorage"/>), as Roslyn's bound local refers to its symbol: the pass that writes
    /// the name links it (<see cref="Reads"/>), for the index of an element captured once, for a value evaluated ahead of
    /// its statement (<see cref="CompilerStorageOrigin.EvaluatedAhead"/>) and for each compiler local an expansion
    /// renames; null for any other name. A copy keeps it, and a pass that rebuilds the name without it only
    /// loses what it is linked for (#3158).
    /// </summary>
    public CompilerStorageOrigin? CompilerStorage { get; private set; }

    /// <summary>Links the name to the compiler local it reads (<see cref="CompilerStorage"/>), and returns it.</summary>
    public IdentifierSyntax Reads(CompilerStorageOrigin? local)
    {
        CompilerStorage = local;
        return this;
    }

    public IdentifierSyntax(string identifier)
    {
        Identifier = identifier;
    }

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitIdentifier(this);
    }
}