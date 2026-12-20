namespace RetroSharp.Parser;

public enum DeclarationKind
{
    Type,
    StaticMethod,
    StaticField,
    InstanceMethod,
    Constant,
    Function,

    /// <summary>
    /// A local a lowering named apart from its author's name: <c>x::1</c>, by the lowering of classes (#2995), or a coined
    /// name, by the lowering of ref locals, for one that a ref local's target would be written into (#3473).
    /// </summary>
    Local,

    /// <summary>
    /// A declaration the compiler closed under a name it coined (#2706): a generic type or function closed over its type
    /// arguments, or a helper specialized for the concrete types of its interface parameters. Its owner is the declaration
    /// it closes, and a type's <see cref="DeclarationSymbol.TypeArguments"/> are the arguments it closes over.
    /// </summary>
    Specialization,
}

/// <summary>
/// A declaration under the name the compiler gave it, as its author wrote it: a type, a free function composition placed
/// in a namespace (<c>Game_Bar</c> for <c>Bar</c>, or <c>Main</c>, which keeps its name), or a member of a class that lowering turned into a function
/// (<c>Class::Method</c>), a variable (<c>Class::field</c>) or a constant or const array (<c>Class::Name</c>), a name no
/// source declaration can have, a local named apart from the variable it hides (<c>x::1</c>), a constant the target declares for an owner, such as <c>Viewport::Width</c>, or for
/// none, under its own name, or a declaration the compiler specialized (<see cref="DeclarationKind.Specialization"/>). An instance method, or a free function with a <c>this</c> receiver, has the receiver's type
/// as its owner, and its lowered name may equal the authored one; one in a namespace has a function entry too.
/// </summary>
/// <param name="Kind">What it is.</param>
/// <param name="Lowered">The name the declaration has in the lowered program.</param>
/// <param name="Owner">For a member, the name of its class in the program, or of its receiver's type for an instance method; for a target's constant, its owner, such as <c>Viewport</c>, or none; for a specialization, the name in the lowered program of the declaration it closes; empty for a type or a free function.</param>
/// <param name="Name">The name its author wrote, without its class or namespace; empty for a specialization, whose author wrote none.</param>
/// <param name="Namespace">For a type, the namespace of the file that declares it, when composition renamed it; for a free function, that of its file; otherwise empty.</param>
public sealed record DeclarationSymbol(DeclarationKind Kind, string Lowered, string Owner, string Name, string Namespace = "")
{
    /// <summary>
    /// For the specialization of a type, each type argument it closes over, as the lowered program names that type: a
    /// declared or built-in type by its name, a specialized one by its coined name, which has an entry of its own, a
    /// constant by its value. Empty for any other declaration.
    /// </summary>
    public IReadOnlyList<string> TypeArguments { get; init; } = [];

    /// <summary>The specialization the compiler coined as <paramref name="lowered"/> of the declaration named <paramref name="template"/>.</summary>
    public static DeclarationSymbol Specialization(string lowered, string template, IEnumerable<string>? typeArguments = null) =>
        new(DeclarationKind.Specialization, lowered, template, "") { TypeArguments = typeArguments?.ToList() ?? [] };
}
