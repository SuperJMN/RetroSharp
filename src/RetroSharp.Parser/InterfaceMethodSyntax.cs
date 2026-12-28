namespace RetroSharp.Parser;

/// <summary>
/// A member of an interface: a requirement, which every conforming type writes, or a member with a <see cref="Body"/>,
/// which a conforming type that does not write it takes (#3023).
/// </summary>
public sealed class InterfaceMethodSyntax : Syntax, IMethodSignature
{
    public InterfaceMethodSyntax(
        string type,
        string name,
        IList<ParameterSyntax> parameters,
        bool isPure,
        FunctionSyntax? body = null,
        bool isInline = false,
        bool returnsRef = false)
    {
        Type = type;
        Name = name;
        Parameters = parameters;
        IsPure = isPure;
        Body = body;
        IsInline = isInline;
        ReturnsRef = returnsRef;
    }

    public string Type { get; internal set; }

    /// <inheritdoc />
    public TypeSyntax? WrittenType { get; internal set; }

    public string Name { get; }

    public IList<ParameterSyntax> Parameters { get; }

    public bool IsPure { get; }

    /// <summary>Whether the member is written <c>inline</c>, which only a member with a body may be.</summary>
    public bool IsInline { get; }

    /// <summary>Declared <c>ref T</c>: the member returns storage of the conforming type (#3039).</summary>
    public bool ReturnsRef { get; }

    /// <summary>
    /// The member's body as the method it is, with the member's type, name, parameters and modifiers; null for a
    /// requirement. Before the aggregates are lowered its receiver is implicit, as a struct method's is; after, it is the
    /// method's first parameter, of the interface's type.
    /// </summary>
    public FunctionSyntax? Body { get; }

    public override void Accept(ISyntaxVisitor visitor) => visitor.VisitInterfaceMethod(this);
}
