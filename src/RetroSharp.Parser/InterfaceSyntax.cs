namespace RetroSharp.Parser;

public sealed class InterfaceSyntax : Syntax
{
    public InterfaceSyntax(
        string name,
        IList<string> composedInterfaces,
        IList<InterfaceMethodSyntax> methods)
    {
        Name = name;
        ComposedInterfaces = composedInterfaces;
        Methods = methods;
    }

    public string Name { get; private set; }


    internal void Rename(string name) => Name = name;

    public IList<string> ComposedInterfaces { get; internal set; }

    /// <summary>The composed interfaces as the parser read them (<see cref="IWrittenType"/>); empty on a node a pass builds.</summary>
    public IReadOnlyList<TypeSyntax> WrittenComposedInterfaces { get; internal set; } = [];

    public IList<InterfaceMethodSyntax> Methods { get; }

    public override void Accept(ISyntaxVisitor visitor) => visitor.VisitInterface(this);
}
