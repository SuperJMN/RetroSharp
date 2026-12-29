namespace RetroSharp.Parser;

/// <summary>An attribute written before a declaration, as <c>[target("gb")]</c>: its name and its arguments.</summary>
public sealed record AttributeSyntax(string Name, IReadOnlyList<ExpressionSyntax> Arguments)
{
    public RetroSharp.Core.SourceSpan Span { get; init; }
}

public class FunctionSyntax : Syntax, IMethodSignature
{
    public string Name { get; private set; }

    internal void Rename(string name) => Name = name;
    public IList<ParameterSyntax> Parameters { get; private set; }
    public BlockSyntax Block { get; private set; }
    public string Type { get; internal set; }

    /// <inheritdoc />
    public TypeSyntax? WrittenType { get; internal set; }
    public bool IsExpressionBodied { get; private set; }
    /// <summary>
    /// Whether each call is expanded where it stands, with no shared body: written <c>inline</c>, or decided by the
    /// compiler for a function a parameter of which each call must give as a constant (<see cref="AsInline"/>).
    /// </summary>
    public bool IsInline { get; private set; }
    public bool IsPure { get; }
    public bool IsExtern { get; }
    public IReadOnlyList<AttributeSyntax> Attributes { get; }

    /// <summary>
    /// Declared <c>ref T</c> (#3039): the function returns the storage its one <c>return ref</c> names, and each call
    /// of it is that storage written where the call is. Every pass that rebuilds a function passes it on.
    /// </summary>
    public bool ReturnsRef { get; }

    public FunctionSyntax(
        string type,
        string name,
        IList<ParameterSyntax> parameters,
        BlockSyntax block,
        bool isExpressionBodied = false,
        bool isInline = false,
        bool isPure = false,
        bool isExtern = false,
        IReadOnlyList<AttributeSyntax>? attributes = null,
        bool isCompilerGenerated = false,
        IReadOnlyList<TypeParameterSyntax>? typeParameters = null,
        bool returnsRef = false)
    {
        Type = type;
        Name = name;
        Parameters = parameters;
        Block = block;
        IsExpressionBodied = isExpressionBodied;
        IsInline = isInline;
        IsPure = isPure;
        IsExtern = isExtern;
        Attributes = attributes ?? [];
        IsCompilerGenerated = isCompilerGenerated;
        TypeParameters = typeParameters ?? [];
        ReturnsRef = returnsRef;
    }

    public IReadOnlyList<TypeParameterSyntax> TypeParameters { get; internal set; }

    /// <summary>
    /// The target this function is a variant for, written <c>[target("gb")]</c>, or null when it is for every target.
    /// Target selection keeps only the variants of the target it builds.
    /// </summary>
    public string? VariantTarget() =>
        AttributeReader.StringArgument(Attributes, "target", $"function '{Name}'", Span, RetroSharp.Core.DiagnosticCodes.ExternIntrinsicDeclaration, out _);

    /// <summary>
    /// Whether a build for <paramref name="target"/> keeps this function: one declared for no target, or for that one. A
    /// build for a target no variant names (null) keeps only those declared for no target.
    /// </summary>
    public bool IsKeptFor(string? target) => VariantTarget() is not { } own || string.Equals(own, target, StringComparison.Ordinal);

    /// <summary>The function with the body of <paramref name="other"/>, every other datum its own: its signature, attributes, spans and written types.</summary>
    public FunctionSyntax WithBodyOf(FunctionSyntax other)
    {
        var copy = WithBlock(other.Block);
        copy.IsExpressionBodied = other.IsExpressionBodied;
        copy.IsInline = other.IsInline;
        return copy;
    }

    /// <summary>The function with another block, every other datum its own, which a pass that rewrites a body builds.</summary>
    public FunctionSyntax WithBlock(BlockSyntax block)
    {
        var copy = (FunctionSyntax)Copy();
        copy.Block = block;
        return copy;
    }

    /// <summary>The function under another name, every other datum its own.</summary>
    public FunctionSyntax WithName(string name)
    {
        var copy = (FunctionSyntax)Copy();
        copy.Name = name;
        return copy;
    }

    /// <summary>The function expanded at each call, every other datum its own.</summary>
    public FunctionSyntax AsInline()
    {
        var copy = (FunctionSyntax)Copy();
        copy.IsInline = true;
        return copy;
    }

    /// <summary>The function with another parameter list, every other datum its own.</summary>
    public FunctionSyntax WithParameters(IList<ParameterSyntax> parameters)
    {
        var copy = (FunctionSyntax)Copy();
        copy.Parameters = parameters;
        return copy;
    }

    public override void Accept(ISyntaxVisitor visitor)
    {
        visitor.VisitFunction(this);
    }
}
