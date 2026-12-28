namespace RetroSharp.LanguageServer;

public enum DeclarationKind
{
    Function,
    Method,
    Struct,
    StaticClass,
    Enum,
    EnumMember,
    Interface,
    InterfaceMethod,
    Union,
    TypeAlias,
    Field,
    Constant,
    Variable,
    Parameter,
}

/// <summary>
/// A named declaration found in one source file. Members name their containing type in
/// <see cref="Container"/>; locals and parameters carry the source <see cref="Scope"/> they are visible in.
/// </summary>
/// <param name="IsStatic">A member reached through its type name rather than a value: an enum member, a constant, a static
/// function or any member of a static class.</param>
public sealed record Declaration(
    string Name,
    DeclarationKind Kind,
    string Path,
    TextRange NameRange,
    TextRange Range,
    string Signature,
    string? Container,
    TextRange? Scope,
    string? Documentation,
    bool IsStatic)
{
    public bool IsLocal => Scope is not null;
}
