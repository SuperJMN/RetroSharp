using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>A method as source spells it, such as <c>Geometry.Axis</c>, and its lowered helper.</summary>
internal sealed record MethodSpelling(string Owner, string Method, string LoweredName)
{
    public override string ToString() => $"{Owner}.{Method}";
}

/// <summary>
/// The static methods that classes declare, each with its class as the author wrote it. Instance methods and
/// plain struct helpers are not static methods.
/// It also spells any function as its author does (<see cref="Spell"/>), and a static field's variable or a class's
/// constant or const array (<see cref="SpellVariable"/>).
/// </summary>
internal sealed class StaticMethodSpellings
{
    private readonly ILookup<string, MethodSpelling> byLoweredName;
    private readonly IReadOnlyDictionary<string, MethodSpelling> receiverMethods;
    private readonly IReadOnlyDictionary<string, string> authoredNames;
    private readonly IReadOnlyDictionary<string, string> writtenNames;
    private readonly IReadOnlyDictionary<string, string> namespaces;
    private readonly IReadOnlyDictionary<string, string> types;
    private readonly IReadOnlyDictionary<string, string> variables;
    // Every name the compiler coined for a specialization (DeclarationKind.Specialization), so the receiver type of a
    // method of a generic class's specialization is among them.
    private readonly IReadOnlySet<string> specializations;
    // The value function each function lowered from one stands for, by that function's name: it is spelled as the
    // value function is (ParameterSyntax.ResultOf).
    private readonly IReadOnlyDictionary<string, string> valueFunctions;

    private StaticMethodSpellings(
        IReadOnlyCollection<MethodSpelling> methods,
        IReadOnlyDictionary<string, MethodSpelling> receiverMethods,
        IReadOnlyDictionary<string, string> authoredNames,
        IReadOnlyDictionary<string, string> writtenNames,
        IReadOnlyDictionary<string, string> namespaces,
        IReadOnlyDictionary<string, string> types,
        IReadOnlyDictionary<string, string> variables,
        IReadOnlySet<string> specializations,
        IReadOnlyDictionary<string, string> valueFunctions)
    {
        this.valueFunctions = valueFunctions;
        byLoweredName = methods.ToLookup(method => method.LoweredName, StringComparer.Ordinal);
        this.receiverMethods = receiverMethods;
        this.authoredNames = authoredNames;
        this.writtenNames = writtenNames;
        this.namespaces = namespaces;
        this.types = types;
        this.variables = variables;
        this.specializations = specializations;
    }

    public static StaticMethodSpellings Build(ProgramSyntax program)
    {
        // A struct or enum the lowering made after the declarations were recorded is spelled by its declared name, and a
        // specialization by the declaration it closes and its type arguments, each spelled so: Box<Pair<Mark, Sign>>. A
        // method two receivers declare is lowered to a unique name and spelled with its receiver's type, as Crawler.Draw
        // for the Draw of Runner_Crawler; one lowered under its own name, a namespace's coined one included, is spelled
        // as any function is.
        var typeSpellings = TypeSpellings(program.Declarations);
        var specializations = program.Declarations
            .Where(symbol => symbol.Kind == DeclarationKind.Specialization)
            .ToDictionary(symbol => symbol.Lowered, StringComparer.Ordinal);
        string SpellOf(string type) =>
            typeSpellings.GetValueOrDefault(type)
            ?? (specializations.TryGetValue(type, out var closed)
                ? Spelled(ClosedTypeReference.Named(closed.Owner, closed.TypeArguments.Select(argument => ClosedTypeReference.Named(argument))), SpellOf)
                : type);
        var staticFunctions = program.Functions
            .Where(function => function.Parameters.FirstOrDefault() is not { IsReceiver: true })
            .Select(function => function.Name)
            .ToHashSet(StringComparer.Ordinal);
        var methods = program.Declarations
            .Where(symbol => symbol.Kind == DeclarationKind.StaticMethod && staticFunctions.Contains(symbol.Lowered))
            .Select(symbol => new MethodSpelling(SpellOf(symbol.Owner), symbol.Name, symbol.Lowered))
            .ToList();
        var typeNames = typeSpellings.Keys
            .Concat(program.Structs.Select(structure => structure.Name))
            .Concat(program.Unions.Select(union => union.Name))
            .Concat(program.Enums.Select(enumeration => enumeration.Name))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var functionEntries = FunctionEntries(program.Declarations);
        var writtenNames = WrittenNames(program.Declarations);
        var receiverMethods = program.Declarations
            .Where(symbol => symbol.Kind == DeclarationKind.InstanceMethod && symbol.Lowered != symbol.Name && !writtenNames.ContainsKey(symbol.Lowered))
            .ToDictionary(symbol => symbol.Lowered, symbol => new MethodSpelling(SpellOf(symbol.Owner), symbol.Name, symbol.Lowered), StringComparer.Ordinal);
        // A function specialization is spelled as the declaration it closes, which the specializer drops from the program:
        // one body, one name, whatever it was closed over. A specialization can close another, as an interface parameter
        // closes a generic function's specialization, and is spelled as the declaration the first one closes.
        var authored = AuthoredSpellings(functionEntries);
        var templates = program.Declarations
            .Where(symbol => symbol.Kind == DeclarationKind.StaticMethod)
            .DistinctBy(symbol => symbol.Lowered, StringComparer.Ordinal)
            .ToDictionary(symbol => symbol.Lowered, symbol => new MethodSpelling(SpellOf(symbol.Owner), symbol.Name, symbol.Lowered).ToString(), StringComparer.Ordinal);
        var functionNames = program.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
        var specializedFunctions = specializations.Values
            .Where(symbol => functionNames.Contains(symbol.Lowered))
            .Select(symbol => KeyValuePair.Create(symbol.Lowered, SpellClosed(symbol.Owner)));
        string SpellClosed(string declaration) =>
            templates.GetValueOrDefault(declaration)
            ?? authored.GetValueOrDefault(declaration)
            ?? (specializations.TryGetValue(declaration, out var inner) ? SpellClosed(inner.Owner) : declaration);
        return new StaticMethodSpellings(
            methods,
            receiverMethods,
            authored.Concat(specializedFunctions).ToDictionary(StringComparer.Ordinal),
            writtenNames,
            functionEntries.ToDictionary(symbol => symbol.Lowered, symbol => symbol.Namespace, StringComparer.Ordinal),
            typeNames.ToDictionary(name => name, SpellOf, StringComparer.Ordinal),
            program.Declarations
                .Where(symbol => symbol.Kind == DeclarationKind.StaticField || symbol is { Kind: DeclarationKind.Constant, Owner.Length: > 0 })
                .DistinctBy(symbol => symbol.Lowered, StringComparer.Ordinal)
                .ToDictionary(symbol => symbol.Lowered, symbol => $"{SpellOf(symbol.Owner)}.{symbol.Name}", StringComparer.Ordinal)
                .Concat(AuthoredLocals(program.Declarations))
                .ToDictionary(StringComparer.Ordinal),
            specializations.Keys.ToHashSet(StringComparer.Ordinal),
            program.Functions
                .Select(function => (function.Name, Value: InlineValueStatementLowerer.ResultParameter(function)?.ResultOf))
                .Where(function => function.Value is not null)
                .DistinctBy(function => function.Name, StringComparer.Ordinal)
                .ToDictionary(function => function.Name, function => function.Value!, StringComparer.Ordinal));
    }

    /// <summary>
    /// Each local a lowering named apart from its author's name (<see cref="DeclarationKind.Local"/>), by that
    /// name, as its author wrote it: <c>x</c> for <c>x::1</c>.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> AuthoredLocals(IEnumerable<DeclarationSymbol> declarations) =>
        declarations.Where(symbol => symbol.Kind == DeclarationKind.Local)
            .DistinctBy(symbol => symbol.Lowered, StringComparer.Ordinal)
            .ToDictionary(symbol => symbol.Lowered, symbol => symbol.Name, StringComparer.Ordinal);

    /// <summary>
    /// Each type the declarations record, by its lowered name, as its author wrote it, with its namespace where another
    /// type of the program has the same name: <c>Game.Effect</c>, not its lowered name, for <c>Game_Effect</c> beside
    /// another <c>Effect</c>.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> TypeSpellings(IEnumerable<DeclarationSymbol> declarations)
    {
        var declared = declarations.Where(symbol => symbol.Kind == DeclarationKind.Type).ToList();
        var authoredCount = declared.GroupBy(symbol => symbol.Name, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        return declared.ToDictionary(
            symbol => symbol.Lowered,
            symbol => symbol.Namespace.Length > 0 && authoredCount[symbol.Name] > 1 ? $"{symbol.Namespace}.{symbol.Name}" : symbol.Name,
            StringComparer.Ordinal);
    }

    /// <summary>
    /// Each function composition renamed, by its name in the composed program, spelled by its bare name, with its
    /// namespace where another namespace declares the same name.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> AuthoredSpellings(IEnumerable<DeclarationSymbol> declarations)
    {
        var renamed = FunctionEntries(declarations).Where(symbol => symbol.Lowered != symbol.Name).ToList();
        var authoredCount = renamed.GroupBy(symbol => symbol.Name, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        return renamed.ToDictionary(
            symbol => symbol.Lowered,
            symbol => authoredCount[symbol.Name] == 1 ? symbol.Name : $"{symbol.Namespace}.{symbol.Name}",
            StringComparer.Ordinal);
    }

    /// <summary>
    /// Each free function composition placed in a namespace, by its name in the composed program, under the name its
    /// author wrote: <c>Touch</c> for <c>Boxes_Touch</c>. A receiver function is a member of its type under that name
    /// (<see cref="ReceiverMethodIdentity.Of"/>). The entries are the program's declarations after the lowering of classes,
    /// and the binder's own during the bind.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> WrittenNames(IEnumerable<DeclarationSymbol> declarations) =>
        FunctionEntries(declarations).ToDictionary(symbol => symbol.Lowered, symbol => symbol.Name, StringComparer.Ordinal);

    // The free functions composition placed in a namespace (DeclarationKind.Function), one entry for the target variants of one.
    private static IReadOnlyList<DeclarationSymbol> FunctionEntries(IEnumerable<DeclarationSymbol> declarations) =>
        declarations.Where(symbol => symbol.Kind == DeclarationKind.Function).DistinctBy(symbol => symbol.Lowered, StringComparer.Ordinal).ToList();

    /// <summary>
    /// A function as its author spells it: a static method as <c>Geometry.Move</c>, a method two classes declare as
    /// <c>B.Sync</c>, a function a physical namespace renamed as its author wrote it, a specialization as the declaration
    /// it closes, and any other function under its own name.
    /// </summary>
    public string Spell(string loweredName) =>
        Of(loweredName)?.ToString() ?? receiverMethods.GetValueOrDefault(Written(loweredName))?.ToString() ?? authoredNames.GetValueOrDefault(Written(loweredName)) ?? Written(loweredName);

    // The function an author wrote that a lowered one stands for: itself, or the value function it was lowered from.
    private string Written(string loweredName) => valueFunctions.GetValueOrDefault(loweredName) ?? loweredName;

    /// <summary>
    /// The method a call on a receiver names, as its author wrote it, without its type or namespace: <c>Get</c> for the
    /// helper of <c>Bar.Get</c> that another type's Get renamed, <c>Kind</c> for <c>Game_Kind</c>, a receiver function of
    /// namespace Game; any other function under its own name. No call on a receiver names a static method.
    /// </summary>
    public string ReceiverMethodName(string loweredName) =>
        receiverMethods.GetValueOrDefault(Written(loweredName))?.Method ?? WrittenName(loweredName);

    /// <summary>
    /// A free function's name as its author wrote it, without its namespace: <c>Draw</c> for <c>Game_Frame_Draw</c>; any
    /// other function under its own name.
    /// </summary>
    public string WrittenName(string function) => writtenNames.GetValueOrDefault(Written(function)) ?? Written(function);

    /// <summary>
    /// The namespace composition placed a free function in, as <c>Boxes</c> for <c>Boxes_Touch</c>; empty for a function
    /// of the global namespace, which composition does not rename.
    /// </summary>
    public string Namespace(string function) => namespaces.GetValueOrDefault(function) ?? "";

    /// <summary>The written name of each function composition renamed (<see cref="WrittenNames"/>), by its lowered name.</summary>
    public IReadOnlyDictionary<string, string> FunctionWrittenNames => writtenNames;

    /// <summary>
    /// A function as its author spells it (<see cref="Spell"/>), a specialization as the declaration it closes, or null for
    /// one the compiler made, whose name the author never wrote: one its declaration marks so
    /// (<see cref="Syntax.IsCompilerGenerated"/>), or a method of a generic class's specialization, whose type the
    /// specializer records (<see cref="DeclarationKind.Specialization"/>).
    /// </summary>
    public string? AuthoredName(FunctionSyntax function) =>
        function.IsCompilerGenerated || function.Parameters.FirstOrDefault() is { IsReceiver: true } receiver && specializations.Contains(receiver.Type)
            ? null
            : Spell(function.Name);

    /// <summary>
    /// A type the program declares as its author spells it, as <c>Shape</c> for <c>Library_Geometry_Shape</c>; null for
    /// any other name.
    /// </summary>
    public string? SpellType(string loweredName) => types.GetValueOrDefault(loweredName);

    /// <summary>A type as a message quotes it: a declared type as its author spells it, any other under its own name.</summary>
    public string TypeName(string type) => SpellType(type) ?? type;

    /// <summary>A closed type as its author spells it: its name and each of its type arguments, as <c>Box&lt;Coin&gt;</c>.</summary>
    public string SpellType(ClosedTypeReference type) => Spelled(type, TypeName);

    private static string Spelled(ClosedTypeReference type, Func<string, string> name) =>
        name(type.Name) + (type.TypeArguments.Count == 0 ? "" : $"<{string.Join(", ", type.TypeArguments.Select(argument => Spelled(argument, name)))}>");

    /// <summary>
    /// A static field's variable, or a class's constant or const array, as its author spells it, as <c>Limits.Few</c>
    /// for <c>Limits::Few</c>, or a local named apart from its author's name, as <c>x</c> for <c>x::1</c>; null for any
    /// other name.
    /// </summary>
    public string? SpellVariable(string name) => variables.GetValueOrDefault(name);

    /// <summary>A variable, or a path that starts with one, as its author spells it (<see cref="SpellVariable"/>).</summary>
    public string Variable(string path) => LanguageFrontend.SpellVariable(path, variables) ?? path;

    public MethodSpelling? Of(string loweredName) => byLoweredName[Written(loweredName)].FirstOrDefault();
}
