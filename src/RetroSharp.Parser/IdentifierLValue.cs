namespace RetroSharp.Parser;

public class IdentifierLValue : LValue
{
    public IdentifierLValue(string identifier)
    {
        Identifier = identifier;
    }

    public string Identifier { get; internal set; }

    /// <summary>Written after <c>global::</c>: the name is looked up in the global namespace only.</summary>
    public bool IsGlobal { get; init; }

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitIdentifierLValue(this);
    }
}