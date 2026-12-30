namespace RetroSharp.Parser;

public class EnumSyntax : Syntax
{
    public EnumSyntax(string name, IList<EnumMemberSyntax> members)
    {
        Name = name;
        Members = members;
    }

    public string Name { get; private set; }

    /// <summary>The attributes written before the declaration, as <c>[opaque] enum Handle</c>.</summary>
    public IReadOnlyList<AttributeSyntax> Attributes { get; init; } = [];

    /// <summary>
    /// Whether the enum is opaque (<c>[opaque]</c>): a number or a value of another enum converts to it where it is
    /// stored, and a value of it converts to no other type without a cast and is no number.
    /// </summary>
    public bool IsOpaque => Attributes.Any(attribute => attribute.Name == OpaqueAttribute);

    /// <summary>The attribute that makes an enum opaque.</summary>
    public const string OpaqueAttribute = "opaque";

    internal void Rename(string name) => Name = name;
    public IList<EnumMemberSyntax> Members { get; }

    /// <summary>The declaration with other members.</summary>
    public EnumSyntax WithMembers(IList<EnumMemberSyntax> members) => new EnumSyntax(Name, members) { Attributes = Attributes }.From(this);

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitEnum(this);
    }
}
