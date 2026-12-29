namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// A library's binder of the declarations of one of its resources, the "bind its resources" stage of ADR 0019: the typed
/// declaration it makes of the host's view of one declaration, whose handle it keeps. The library's compile-time assembly
/// hands the binders to <see cref="SdkResourceBinder.Bind"/> by resource id (#3424).
/// </summary>
public delegate SdkTypedResourceDeclaration SdkResourceDeclarationBinder(SdkResourceDeclaration declaration);

/// <summary>
/// One resource declaration as the host hands it to its library's binder: the host has resolved its factory, checked its
/// type and its name and made its handle, and reads its operands by the factory's forms.
/// </summary>
public sealed class SdkResourceDeclaration(
    DeclarationSyntax syntax,
    SdkResourceFactoryContract contract,
    SdkResourceHandle handle,
    SdkResourceDeclarationRegistry registry,
    IReadOnlyList<DeclarationSymbol> declarations,
    NameBinding binding,
    string? baseDirectory,
    string targetId)
{
    public SdkResourceFactoryContract Contract => contract;

    public SdkResourceHandle Handle => handle;

    /// <summary>The name the declaration declares.</summary>
    public string Name => syntax.Name;

    /// <summary>
    /// The name the program gives the type a library writes as <paramref name="writtenType"/> (its namespace and name),
    /// which an operand naming a member of that type is written with; null when the program has no such type.
    /// </summary>
    public string? LoweredType(string writtenType) => SdkProgramIndex.LoweredType(declarations, writtenType);

    /// <summary>Whether the bind gives <paramref name="expression"/> the type a library writes as <paramref name="writtenType"/>.</summary>
    public bool IsOf(ExpressionSyntax expression, string writtenType) =>
        LoweredType(writtenType) is { } type && binding.TypeOf(expression)?.Name == type;

    /// <summary>The handle of the top-level resource <paramref name="expression"/> names, or null when it names none.</summary>
    public SdkResourceHandle? Resource(ExpressionSyntax expression) =>
        binding.SymbolOf(expression is NamedArgumentSyntax argument ? argument.Expression : expression) is { Declarations: [{ Node: DeclarationSyntax named }, ..] }
        && SdkResourceBinder.BoundFactory(named, binding, registry) is { } factory
            ? SdkResourceBinder.TopLevelHandleOf(named, factory.Contract)
            : null;

    /// <summary>Whether <paramref name="expression"/> is a string.</summary>
    public bool IsText(ExpressionSyntax expression) =>
        binding.TypeOf(expression is NamedArgumentSyntax argument ? argument.Expression : expression)?.Name == "string";

    /// <summary>The target the program is built for.</summary>
    public string TargetId => targetId;

    /// <summary>The factory call, where an error about the declaration as a whole is reported.</summary>
    public SourceSpan Span => SdkResourceBinder.FactorySpan(syntax);

    /// <summary>The arguments of the factory call, as written.</summary>
    public IReadOnlyList<ExpressionSyntax> Arguments => SdkResourceBinder.FactoryArguments(syntax);

    /// <summary>
    /// The file the declaration names, the value of its asset path operand; an error at that operand, which names the
    /// declaration as <paramref name="kind"/>, when it is missing, not a compile-time constant string or blank.
    /// </summary>
    public string AssetPath(string kind) => SdkResourceBinder.AssetPath(syntax, contract, kind, binding);

    /// <summary>The file at <paramref name="path"/>, a declared path, resolved against the program's base directory.</summary>
    public string Resolve(string path) => SdkHostPathResolver.Resolve(path, baseDirectory);

    /// <summary>The value of the declaration's text operand, such as a font's characters, or an error at it as <see cref="AssetPath"/> says.</summary>
    public string Text(string kind) => SdkResourceBinder.StringOperand(syntax, contract, SdkResourceFactoryOperandRole.Text, kind, binding);

    /// <summary>
    /// The value of an operand that must be a compile-time constant string (<see cref="SdkCallReader.StringValue"/>);
    /// <paramref name="context"/> names it in its error.
    /// </summary>
    public string Text(ExpressionSyntax expression, string context) => SdkCallReader.StringValue(expression, context, binding);

    /// <summary>The form of the factory that takes <paramref name="argumentCount"/> arguments, or an error at the call.</summary>
    public SdkResourceFactoryForm Form(int argumentCount) => SdkResourceBinder.ResolveForm(argumentCount, syntax, contract);

    /// <summary>The arguments of <paramref name="form"/>, by the name of the operand each is given to.</summary>
    public IReadOnlyDictionary<string, ExpressionSyntax> Operands(IReadOnlyList<ExpressionSyntax> arguments, SdkResourceFactoryForm form) =>
        SdkResourceBinder.MapFactoryOperands(arguments, form, syntax.Name, contract);

    /// <summary>
    /// The value of an operand that must be a compile-time constant integer, any constant expression of the language over
    /// the bind's names (<see cref="SdkCallReader.ConstValue"/>); <paramref name="context"/> names it in its error.
    /// </summary>
    public int Constant(ExpressionSyntax expression, string context) => SdkCallReader.ConstValue(expression, context, binding);
}
