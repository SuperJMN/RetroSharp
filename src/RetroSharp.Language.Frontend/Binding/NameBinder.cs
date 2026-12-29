using System.Diagnostics.CodeAnalysis;
using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Finds what each authored name of a program refers to, without changing the program: an identifier or a target, the
/// first name of a member access, of a call's qualifier, of an index or of a <c>countof</c>, a qualified static member,
/// an unqualified call and each name of a type as written (<see cref="TypeSyntax"/>). It looks a name up through one chain of scopes, innermost first: the
/// blocks, loops and switch cases of a function, its parameters and type parameters, the receiver of an instance method,
/// the members of its declaring type, the program's aggregates and its top-level names, with those the pipeline declares later when
/// it binds the whole program. Binding is lexical, as in C# (#2705): a function never sees a variable of a function that
/// calls it. In the whole program, a name of a source document that no scope declares, a type written as a value, or a
/// member written after a value that the value's type does not declare, is an error at the name, and so is a call no
/// scope declares. It also reports, in
/// every program, the forms the grammar reads and the language forbids, on their nodes: an instance member of a static
/// class, a member of a struct named like an earlier one, a parameter named like an earlier one of its list, a
/// static field declared by a generic struct, a <c>where</c> clause with no type parameter list, a ref local that aliases
/// nothing, a repeated default arm and an <c>op=</c> expression whose target calls or writes something.
/// </summary>
internal sealed partial class NameBinder : SyntaxWalker
{
    private readonly Dictionary<Syntax, NameSymbol> symbols = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Syntax, IReadOnlyList<NameSymbol>> candidates = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Syntax, Scope> scopes = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, NameSymbol> declared;
    private readonly Dictionary<FunctionSyntax, ReceiverSymbol> receivers = new(ReferenceEqualityComparer.Instance);
    // The bare calls that name a member of their method's type, with the receiver they name it through.
    private readonly Dictionary<Syntax, ReceiverSymbol> onReceiver = new(ReferenceEqualityComparer.Instance);
    // The receiver functions each type writes outside its declaration (Conformance.ReceiverFunctions), once the
    // functions' signatures are bound.
    private ILookup<TypeIdentity, (string Name, FunctionSyntax Function)> receiverFunctions =
        Enumerable.Empty<(TypeIdentity Type, (string Name, FunctionSyntax Function) Written)>().ToLookup(entry => entry.Type, entry => entry.Written);
    private readonly List<Diagnostic> errors = [];
    private readonly HashSet<(SourceSpan, string)> reported = [];
    private readonly IReadOnlyDictionary<string, string> types;
    private readonly IReadOnlyDictionary<string, string> namespaces;
    private readonly IReadOnlyDictionary<string, string> functions;
    private readonly IReadOnlyDictionary<string, DeclarationSymbol> authored;
    private readonly UndeclaredCallMessage? undeclared;
    private readonly NamespaceScopes? namespaceScopes;
    private readonly IReadOnlyList<DeclarationSymbol> declarations;
    private readonly HashSet<FunctionSyntax>? boundLater;
    // The target the whole program is built for, whose choice of each call's function the bind judges (WholeProgram.Target).
    private readonly string? buildTarget;
    private Scope scope;
    private Caller caller = Caller.None;
    private ReceiverSymbol? receiver;
    private string? defaultOf;
    private bool inBody;
    // In an argument of a top-level declaration's factory call (BindInitializer).
    private bool inInitializer;
    // The factory arguments of the declaration BindInitializer binds now; each declaration assigns its own, and nothing
    // visits a declaration's arguments after its bind, so the last one's are left as they are.
    private HashSet<ExpressionSyntax> initializerArguments = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<string> ended = new(StringComparer.Ordinal);
    // The values a body's names were bound to, in order, so a declaration finds those its initializer or bounds read.
    private readonly List<(string Name, NameSymbol Symbol)> read = [];
    // How many declarations of its name each local of a body hides along its scopes.
    private readonly Dictionary<NameSymbol, int> depths = new(ReferenceEqualityComparer.Instance);
    // The locals the lowered program names apart from their authors' names (StaticMemberName.OfHidingLocal), each with
    // its entry among the program's declarations.
    private readonly Dictionary<NameSymbol, DeclarationSymbol> renamed = new(ReferenceEqualityComparer.Instance);
    // The names of the program's enums, which the passes after the bind read 'E.M' through as a member of the enum: a value
    // of a body named so is named apart (NameApart).
    private readonly HashSet<string> enumNames;
    // The types no scope declares that a written type may still name: the built-in ones and their C# names (byte for u8),
    // and those the pipeline gives the whole program (WholeProgram.ScalarFields), such as the SDK's resource types.
    private readonly HashSet<string> givenTypes;
    private readonly HashSet<Syntax> roots = new(ReferenceEqualityComparer.Instance);
    // The global namespace, which a name after 'global::' is found in: in a program with namespaces, the declarations of
    // the files without one; otherwise the program's top-level scope.
    private readonly Scope global;
    private readonly ILookup<string, string> typeMembers;
    // The member accesses on a value, which the value's type judges once every name is bound (JudgeValueMembers), and an
    // instantiation of the function they are in once its type parameters have arguments (MemberErrorsOf).
    private readonly List<ValueMember> valueMembers = [];
    // The types written with arguments, whose constant arguments the generic they name judges (JudgeTypeArguments), each
    // with the function the walk found it in, if any.
    private readonly List<(TypeSyntax Type, FunctionSyntax? Within)> writtenGenerics = [];
    // The calls the walk meets, which a pass after it judges (JudgeCalls), and the function the walk is in, if any.
    private readonly List<JudgedCall> calls = [];
    // The functions and interface members whose parameter list declares a name twice (CheckParameterNames): a call's
    // arguments bind to a list by name, so a call of one is not judged.
    private readonly HashSet<Syntax> misdeclared = new(ReferenceEqualityComparer.Instance);
    // Those calls by node, which a pass after the bind asks the error of (ErrorOf), built at the first ask once the walk is
    // over; one compile reads a binding from one thread.
    private Dictionary<Syntax, JudgedCall>? walkedCalls;
    private FunctionSyntax? within;
    // Each free function composition placed in a namespace, by its name in the composed program, under its author's name.
    private readonly IReadOnlyDictionary<string, string> writtenNames;

    private NameBinder(
        Scope aggregates,
        Dictionary<object, NameSymbol> declared,
        ProgramSyntax program,
        IReadOnlyList<DeclarationSymbol> declarations,
        ILookup<string, string> typeMembers,
        WholeProgram? whole,
        NamespaceScopes? namespaceScopes)
    {
        scope = aggregates;
        global = namespaceScopes?.Global ?? aggregates;
        this.namespaceScopes = namespaceScopes;
        this.declarations = declarations;
        this.declared = declared;
        this.typeMembers = typeMembers;
        types = StaticMethodSpellings.TypeSpellings(declarations);
        namespaces = declarations
            .Where(symbol => symbol.Kind == DeclarationKind.Type && symbol.Namespace.Length > 0)
            .GroupBy(symbol => symbol.Lowered, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Namespace, StringComparer.Ordinal);
        authored = declarations.Where(symbol => symbol.Kind == DeclarationKind.Function)
            .DistinctBy(symbol => symbol.Lowered, StringComparer.Ordinal)
            .ToDictionary(symbol => symbol.Lowered, StringComparer.Ordinal);
        functions = StaticMethodSpellings.AuthoredSpellings(declarations);
        writtenNames = StaticMethodSpellings.WrittenNames(declarations);
        undeclared = whole is null ? null : new UndeclaredCallMessage(program, types, namespaces, functions, authored);
        boundLater = whole?.ArgumentsBoundLater.ToHashSet<FunctionSyntax>(ReferenceEqualityComparer.Instance);
        buildTarget = whole?.Target;
        enumNames = program.Enums.Select(enumeration => enumeration.Name).ToHashSet(StringComparer.Ordinal);
        givenTypes = ArgumentApplicability.BuiltInTypes.Concat(TypeAliasResolver.BuiltInAliasNames).Concat(whole?.ScalarFields.Keys ?? []).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Binds the names of <paramref name="program"/>, whose aggregates are still as written, where
    /// <paramref name="declarations"/> record every type of the program and <paramref name="members"/> are the
    /// constants, const arrays, static fields and static methods its aggregates declare, with their entries. <paramref name="whole"/> says the
    /// program is the merged whole one, and what the pipeline declares in it later; <paramref name="targetConstants"/>
    /// are the constants the target declares in it later, such as <c>Viewport::Width</c>, and
    /// <paramref name="targetValues"/> the declarations of those whose values it already knows, by lowered name.
    /// </summary>
    public static NameBinding Bind(
        ProgramSyntax program,
        IReadOnlyList<DeclarationSymbol> declarations,
        IReadOnlyList<AggregateMember> members,
        WholeProgram? whole,
        IReadOnlyList<DeclarationSymbol> targetConstants,
        NamespaceCoinage? namespaces = null,
        IReadOnlyList<ConstDeclarationSyntax>? targetValues = null)
    {
        var definitions = new Dictionary<NameSymbol, ConstDeclarationSyntax>(ReferenceEqualityComparer.Instance);
        // Each declaration's symbol, by its node (or its type parameter): one object, however often a scope declares it.
        var declared = new Dictionary<object, NameSymbol>(ReferenceEqualityComparer.Instance);
        var aggregateSymbols = new Dictionary<string, AggregateSymbol>(StringComparer.Ordinal);
        foreach (var sources in program.Aggregates.GroupBy(source => source.Name, StringComparer.Ordinal))
        {
            aggregateSymbols[sources.Key] = Aggregate(sources.ToList(), members, declared);
        }

        var top = TopLevel(program, declarations, whole, targetConstants, targetValues ?? [], definitions, aggregateSymbols, declared);
        var aggregates = new Scope(top);
        foreach (var (name, symbol) in aggregateSymbols)
        {
            aggregates.Names[name] = symbol;
        }

        // The values each type name declares: an enum's members, a type's constants, const arrays and static fields, and
        // the constants the target declares for an owner.
        var typeMembers = program.Enums.SelectMany(declared => declared.Members.Select(member => (Type: declared.Name, member.Name)))
            .Concat(members.Select(member => member.Entry).Concat(targetConstants)
                .Where(member => member.Kind is DeclarationKind.Constant or DeclarationKind.StaticField && member.Owner.Length > 0)
                .Select(member => (Type: member.Owner, member.Name)))
            .ToLookup(member => member.Type, member => member.Name, StringComparer.Ordinal);
        var scopes = namespaces is null ? null : new NamespaceScopes(program, namespaces, aggregates);
        // A top-level declaration's names are found from its file's namespace, in a program with namespaces.
        Scope TopLevelOf(SourceFile? document) => scopes?.ScopeOf(document) ?? aggregates;
        Scope Outer(Syntax declaration) => TopLevelOf(declaration.Span.Document);
        var binder = new NameBinder(aggregates, declared, program, declarations, typeMembers, whole, scopes);
        foreach (var (declaration, parameters) in ParameterLists(program))
        {
            binder.CheckParameterNames(declaration, parameters);
        }

        binder.CheckEntry(program);

        // The aliases first, so a conformance or a composition written through one names its interface wherever the
        // interfaces a type conforms to are walked (Conformance).
        foreach (var alias in program.TypeAliases)
        {
            binder.In(Outer(alias), Caller.None, null, () => binder.Visit(alias));
        }

        // The interfaces before the aggregates, whose methods reach the bodies of the interfaces their type conforms to
        // through the composition lists this binds.
        foreach (var method in program.Interfaces.SelectMany(contract => contract.Methods.GroupBy(method => method.Name, StringComparer.Ordinal)))
        {
            Declare(declared, method, new InstanceMemberSymbol(method.Key, method.Select(SymbolDeclaration.Of).ToList()));
            foreach (var parameter in method.SelectMany(declaration => declaration.Parameters))
            {
                declared[parameter] = new LocalSymbol([SymbolDeclaration.Of(parameter)]);
            }
        }

        foreach (var contract in program.Interfaces)
        {
            binder.In(Outer(contract), Caller.None, null, () => binder.Visit(contract));
        }

        // The functions' signatures before the aggregates, as Roslyn binds members' signatures before their bodies: a type's
        // members include the receiver functions written for it, which their receivers' bound types name.
        foreach (var declaration in program.Functions)
        {
            binder.BindDefaults(declaration, null, Outer(declaration), binder.CallerOf(declaration));
        }

        binder.receiverFunctions = Conformance.ReceiverFunctions(
            program.Functions,
            written => binder.symbols.GetValueOrDefault(written) is { } symbol && AliasTarget.Of(symbol, node => binder.symbols.GetValueOrDefault(node)) is { } type
                ? TypeIdentity.Of(type)
                : null,
            binder.writtenNames);
        foreach (var source in program.Aggregates)
        {
            binder.CheckMembers(source);
            binder.BindAggregate(source, (AggregateSymbol)aggregates.Names[source.Name], Outer(source));
        }

        foreach (var structure in program.Structs)
        {
            binder.CheckMemberNames($"Struct '{binder.SpellType(structure.Name)}'", structure.Fields.Select(field => new Member(field, field.Name, "field", null)));
        }

        // A struct's fields, and an interface's methods and their parameters (above), are declarations no scope holds: a
        // member reached through a value names them (NameBinding.MemberOf).
        foreach (var field in program.Structs.SelectMany(structure => structure.Fields.GroupBy(field => field.Name, StringComparer.Ordinal)))
        {
            Declare(declared, field, new InstanceMemberSymbol(field.Key, field.Select(SymbolDeclaration.Of).ToList()));
        }

        foreach (var parameters in program.TypeParameterLists)
        {
            binder.CheckConstraintClauses(parameters);
        }

        foreach (var declaration in program.Constants.Concat<Syntax>(program.TopLevelDeclarations)
                     .Concat(program.Enums).Concat(program.Unions).Concat(program.Structs))
        {
            if (declaration is DeclarationSyntax topLevel)
            {
                binder.In(Outer(declaration), new Caller(topLevel.Name, null, null) { IsDeclaration = true }, null, () => binder.BindInitializer(topLevel));
            }
            else
            {
                binder.In(Outer(declaration), Caller.None, null, () => binder.Visit(declaration));
            }
        }

        foreach (var contract in program.Interfaces)
        {
            binder.BindInterface(contract, Outer(contract));
        }

        foreach (var declaration in program.Functions)
        {
            binder.BindFunction(declaration, null, Outer(declaration), binder.CallerOf(declaration), null);
        }

        var binding = new NameBinding(program, binder.symbols, declared, binder.receivers, binder.onReceiver, binder.candidates, binder.scopes, TopLevelOf)
        {
            RenamedLocals = binder.renamed,
            Misdeclared = binder.misdeclared,
            ParametersBoundLater = whole?.ParametersBoundLater.ToHashSet<ParameterSyntax>(ReferenceEqualityComparer.Instance) ?? [],
            Entries = (declarations, members),
            TargetConstants = targetConstants,
            TargetValues = definitions,
            Target = whole?.Target,
            ScalarFields = whole?.ScalarFields ?? new Dictionary<string, string>(),
            CallErrors = binder.ErrorOf,
            MemberErrors = binder.MemberErrorsOf,
            TypeNames = top.Types,
            Spell = binder.Spell,
            Unaliased = binder.Unaliased,
            ConstraintError = (bound, owner, refusal) => binder.BrokenArgument(
                bound,
                refusal.Constraint.Parameter,
                refusal.Constraint.Argument,
                refusal.Constraint.Unmet,
                $"text sink '{binder.SpellType(owner.Name)}.Value'"),
        };
        binder.JudgeValueMembers(binding);
        binder.JudgeCalls(binding);
        binder.JudgeTypeArguments(binding);
        binder.JudgeReservedNames();
        binder.JudgeAliasCycles(program, binding);
        binder.errors.AddRange(ValuePositions.Judge(binding));
        binder.errors.AddRange(ArrayIndexRange.Judge(binding));
        binder.errors.AddRange(InterpolatedText.Judge(binding));
        binding.Errors = SourceSpan.InSourceOrder(binder.errors, error => error.Location, whole?.Documents ?? []).ToList();
        return binding;
    }

    // The functions, with the externs, the globals, the constants and the types the program declares at top level, and
    // those the pipeline declares later: a project table's lookup, a constant the target declares, such as
    // Viewport.Width, and the zero form of storage.
    private static Scope TopLevel(
        ProgramSyntax program,
        IReadOnlyList<DeclarationSymbol> declarations,
        WholeProgram? whole,
        IReadOnlyList<DeclarationSymbol> targetConstants,
        IReadOnlyList<ConstDeclarationSyntax> targetValues,
        Dictionary<NameSymbol, ConstDeclarationSyntax> definitions,
        IReadOnlyDictionary<string, AggregateSymbol> aggregates,
        Dictionary<object, NameSymbol> declared)
    {
        var topLevel = new Scope(null);

        // A function is one symbol by its declaration's identity, as the receiver methods' catalog judges duplicates: a
        // receiver function by its receiver's type and its name, any other by its name, so the [target] variants of one
        // are one symbol. A name
        // that several of them share is a group that names none of them alone: which one a call names takes its
        // receiver's type. So is a name a struct's instance method shares, which a call such as 'Move(actor, 3)' names
        // when its first argument is of that type, so the group holds that method too.
        foreach (var function in program.Functions.GroupBy(ReceiverMethodIdentity.Declared))
        {
            Declare(declared, function, new TopLevelSymbol(function.Select(SymbolDeclaration.Of).ToList(), NameSymbolKind.Function));
        }

        var instanceMethods = program.Aggregates.SelectMany(source => source.InstanceMethods)
            .ToLookup(method => method.Name, method => declared[method], StringComparer.Ordinal);
        foreach (var name in program.Functions.GroupBy(function => function.Name, StringComparer.Ordinal))
        {
            topLevel.Methods[name.Key] = name.Select(function => declared[function]).Concat(instanceMethods[name.Key]).Distinct().ToList();
        }

        foreach (var name in (whole?.Functions ?? []).Append(StorageZeroLowerer.FormName))
        {
            topLevel.Methods.TryAdd(name, [new TopLevelSymbol([], NameSymbolKind.Function)]);
        }

        var values = program.Constants.Cast<StatementSyntax>().Concat(program.TopLevelDeclarations)
            .GroupBy(value => value is ConstDeclarationSyntax constant ? constant.Name : ((DeclarationSyntax)value).Name, StringComparer.Ordinal);
        foreach (var value in values)
        {
            topLevel.Names[value.Key] = Declare(declared, value, new TopLevelSymbol(
                value.Select(SymbolDeclaration.Of).ToList(), value.First() is ConstDeclarationSyntax or DeclarationSyntax { IsImmutable: true } ? NameSymbolKind.Constant : NameSymbolKind.Global));
        }

        foreach (var enumeration in program.Enums)
        {
            foreach (var member in enumeration.Members)
            {
                declared[member] = new EnumMemberSymbol(SymbolDeclaration.Of(member), enumeration);
            }
        }

        // A type by the name the program gives it; a type's records the type. The coinage writes every name it binds to a
        // coined type as that name, so the author's name of one is found only through its namespace.
        var nodes = program.TypeDeclarations.ToLookup(type => type.Name, type => type.Node, StringComparer.Ordinal);
        var types = new Dictionary<string, TypeSymbol>(StringComparer.Ordinal);
        foreach (var type in declarations.Where(symbol => symbol.Kind == DeclarationKind.Type))
        {
            if (!types.ContainsKey(type.Lowered))
            {
                types[type.Lowered] = aggregates.TryGetValue(type.Lowered, out var owner)
                    ? new TypeSymbol(owner)
                    : Declare(declared, nodes[type.Lowered], new TypeSymbol(nodes[type.Lowered].Select(SymbolDeclaration.Of).ToList()));
                topLevel.Names.TryAdd(type.Lowered, types[type.Lowered]);
                topLevel.Types[type.Lowered] = types[type.Lowered];
            }
        }

        // A target constant has no declaration in the program; one whose value the pipeline knows has its definition.
        var known = targetValues.ToDictionary(value => value.Name, StringComparer.Ordinal);
        NameSymbol Defined(DeclarationSymbol constant, NameSymbol symbol)
        {
            if (known.TryGetValue(constant.Lowered, out var definition))
            {
                definitions[symbol] = definition;
            }

            return symbol;
        }

        foreach (var owner in targetConstants.GroupBy(constant => constant.Owner, StringComparer.Ordinal))
        {
            if (owner.Key.Length == 0)
            {
                foreach (var constant in owner)
                {
                    topLevel.Names[constant.Lowered] = Defined(constant, new TopLevelSymbol([], NameSymbolKind.Constant) { Entry = constant });
                }
            }
            else
            {
                topLevel.Names[owner.Key] = new AggregateSymbol(
                    [],
                    owner.ToDictionary(constant => constant.Name, constant => Defined(constant, new StaticValueSymbol(constant, [])), StringComparer.Ordinal),
                    new Dictionary<string, StaticMethodSymbol>());
            }
        }

        return topLevel;
    }

    private static T Declare<T>(Dictionary<object, NameSymbol> declared, IEnumerable<object> nodes, T symbol) where T : NameSymbol
    {
        foreach (var node in nodes)
        {
            declared[node] = symbol;
        }

        return symbol;
    }

    // A top-level function as its author spells it, in the namespace of its file, and its 'this' parameter.
    private Caller CallerOf(FunctionSyntax declaration) => new(
        functions.GetValueOrDefault(declaration.Name) ?? declaration.Name,
        authored.GetValueOrDefault(declaration.Name)?.Namespace,
        declaration.Parameters.FirstOrDefault() is { IsReceiver: true } self ? new CallerReceiver(self.Type, self.Name) : null);

    // A method as its author spells it, after its type, in its type's namespace; an instance method has its type's
    // receiver, which it does not name.
    private Caller CallerOf(AggregateSyntax source, FunctionSyntax method, bool instance) => new(
        MethodSpelling(source.Name, method.Name),
        namespaces.GetValueOrDefault(source.Name),
        instance ? new CallerReceiver(source.Name, null) : null);

    private string MethodSpelling(string owner, string method) => $"{types.GetValueOrDefault(owner) ?? owner}.{method}";

    // A type is one symbol for the declarations of its name, a duplicate one included, whose error comes later; each
    // static member is one symbol per entry, declared at each of its nodes, and each declaration's instance methods of
    // one name one symbol, which the top-level group of a function of that name holds too. Of a constant and a static
    // field that share a name, an error of the type's, the type's name reaches the first, and the other keeps a symbol
    // of its own.
    private static AggregateSymbol Aggregate(IReadOnlyList<AggregateSyntax> sources, IReadOnlyList<AggregateMember> members, Dictionary<object, NameSymbol> declared)
    {
        var statics = new Dictionary<string, NameSymbol>(StringComparer.Ordinal);
        var methods = new Dictionary<string, StaticMethodSymbol>(StringComparer.Ordinal);
        foreach (var member in members.Where(member => sources.Contains(member.Owner)).GroupBy(member => member.Entry))
        {
            var nodes = member.Select(entry => entry.Node).ToList();
            var at = nodes.Select(SymbolDeclaration.Of).ToList();
            if (member.Key.Kind == DeclarationKind.StaticMethod)
            {
                methods.TryAdd(member.Key.Name, Declare(declared, nodes, new StaticMethodSymbol(member.Key, at)));
            }
            else
            {
                statics.TryAdd(member.Key.Name, Declare(declared, nodes, new StaticValueSymbol(member.Key, at)));
            }
        }

        foreach (var method in sources.SelectMany(source => source.InstanceMethods.GroupBy(method => method.Name, StringComparer.Ordinal)))
        {
            Declare(declared, method, new InstanceMemberSymbol(method.Key, method.Select(SymbolDeclaration.Of).ToList()));
        }

        return Declare(declared, sources, new AggregateSymbol(sources.Select(SymbolDeclaration.Of).ToList(), statics, methods));
    }

    // A static class declares no instance member. A static field is one variable for the whole program; a generic struct
    // has none, because its closed types would share the one variable, where C# gives each its own.
    private void CheckMembers(AggregateSyntax source)
    {
        if (source.IsStatic && (source.Fields.Count > 0 || source.InstanceMethods.Count > 0))
        {
            Report(
                source,
                DiagnosticCodes.StaticClassInstanceMember,
                $"Static class '{SpellType(source.Name)}' may only declare const members, static fields and static methods, not instance fields or instance methods.");
        }

        CheckMemberNames(
            $"{(source.IsStatic ? "Static class" : "Struct")} '{SpellType(source.Name)}'",
            source.Fields.Select(field => new Member(field, field.Name, "field", null))
                .Concat(source.Constants.Select(constant => new Member(constant, constant.Name, "constant", null)))
                .Concat(source.ConstArrays.Select(array => new Member(array, array.Name, "const array", null)))
                .Concat(source.StaticFields.Select(field => new Member(field, field.Name, "static field", null)))
                .Concat(source.InstanceMethods.Select(method => new Member(method, method.Name, "method", method)))
                .Concat(source.StaticMethods.Select(method => new Member(method, method.Name, "static method", method, IsStatic: true))),
            allowValueOverloads: source.IsTextSink);
        if (source.TypeParameters.Any(parameter => parameter.IsDeclared))
        {
            foreach (var field in source.StaticFields)
            {
                Report(
                    field,
                    DiagnosticCodes.GenericDeclaration,
                    $"Generic type '{SpellType(source.Name)}' cannot declare static field '{field.Name}': its closed types would share one variable. Declare the field in a non-generic type.");
            }
        }
    }

    // The members of a struct share one name space, as in C#: a member named like one written before it is an
    // error at the later one, whatever their kinds, except two target variants of one method, or overloaded Value
    // instance methods of a [text_sink] type.
    private void CheckMemberNames(string owner, IEnumerable<Member> members, bool allowValueOverloads = false)
    {
        var earlier = new List<Member>();
        foreach (var member in members.OrderBy(member => member.Node.Span.Start))
        {
            if (earlier.Any(before => before.Name == member.Name && !AreTargetVariants(before, member) && !(allowValueOverloads && AreTextSinkValueOverloads(before, member))))
            {
                Report(member.Node, DiagnosticCodes.DuplicateMember, $"{owner} already declares '{member.Name}'; give the {member.Kind} another name.");
            }

            earlier.Add(member);
        }
    }

    private static bool AreTextSinkValueOverloads(Member one, Member other) =>
        one.Name == "Value"
        && one.Method is { Parameters.Count: 1 }
        && other.Method is { Parameters.Count: 1 }
        && !one.IsStatic
        && !other.IsStatic;

    // Two instance methods, or two static methods, of which one is a [target] variant: whether the target keeps both is
    // decided after selection, which compares methods of one kind only.
    private static bool AreTargetVariants(Member one, Member other) =>
        one.Method is not null
        && other.Method is not null
        && one.IsStatic == other.IsStatic
        && (one.Method.VariantTarget() is not null || other.Method.VariantTarget() is not null);

    private sealed record Member(Syntax Node, string Name, string Kind, FunctionSyntax? Method, bool IsStatic = false);

    // Every parameter list the program writes, with the declaration that holds it: a function's, an extern's, a type's
    // method's and an interface member's, whose body shares it and is no call's candidate.
    private static IEnumerable<(Syntax Declaration, IList<ParameterSyntax> Parameters)> ParameterLists(ProgramSyntax program) =>
        program.Functions.Concat(program.Aggregates.SelectMany(source => source.InstanceMethods.Concat(source.StaticMethods)))
            .Select(function => ((Syntax)function, function.Parameters))
            .Concat(program.Interfaces.SelectMany(contract => contract.Methods).Select(member => ((Syntax)member, member.Parameters)));

    // A parameter named like an earlier one of its list is an error at it, as C#'s CS0100 (#3212).
    private void CheckParameterNames(Syntax declaration, IList<ParameterSyntax> parameters)
    {
        var earlier = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            if (!earlier.Add(parameter.Name))
            {
                Report(parameter, DiagnosticCodes.DuplicateParameter, $"Parameter '{parameter.Name}' is already declared in this list; give this one another name.");
                misdeclared.Add(declaration);
            }
        }
    }

    // The program starts at Main (LanguageFrontend.IsEntry), and nothing passes it arguments, so a Main the build keeps
    // that takes parameters is an error at it (#3186). A receiver function named Main is an instance method, never the
    // entry, and a type's static Main is the type's, so neither is a concern here.
    private void CheckEntry(ProgramSyntax program)
    {
        foreach (var main in program.Functions.Where(function =>
            function.Name == "Main" && function.Parameters.FirstOrDefault() is { IsReceiver: false } && function.IsKeptFor(buildTarget)))
        {
            Report(main, DiagnosticCodes.EntryTakesParameters, "'Main' is where the program starts, and nothing passes it arguments; declare it as 'void Main()'.");
        }
    }

    // A 'where' clause of a declaration that lists no type parameter of its own: the grammar's list holds one at least,
    // so a declaration that declares none has no list. With a list, a clause naming none of its parameters is an error
    // of the generic declaration, which GenericSpecializationLowerer checks with the other rules of its parameters.
    private void CheckConstraintClauses(IReadOnlyList<TypeParameterSyntax> parameters)
    {
        var own = parameters.Where(parameter => !parameter.IsInherited).ToList();
        if (!own.Any(parameter => parameter.IsDeclared) && own.FirstOrDefault(parameter => !parameter.IsDeclared) is { } clause)
        {
            Report(
                clause.Clause,
                DiagnosticCodes.ConstraintWithoutTypeParameter,
                $"Constraint clause for unknown type parameter '{clause.Name}' requires a generic declaration with a type parameter list.");
        }
    }

    // The initializers of a type, the lengths of its fields' arrays and its static methods see its constants, const
    // arrays and static fields; its instance methods also see its fields and its instance methods, through the receiver.
    private void BindAggregate(AggregateSyntax source, AggregateSymbol symbol, Scope aggregates)
    {
        var statics = new Scope(aggregates);
        foreach (var (name, member) in symbol.Statics)
        {
            statics.Names[name] = member;
        }

        In(statics, Caller.None with { Namespace = namespaces.GetValueOrDefault(source.Name) }, null, () =>
        {
            Own(source);
            foreach (var declaration in source.Constants.Concat<Syntax>(source.ConstArrays).Concat(source.StaticFields))
            {
                Visit(declaration);
            }

            WithTypeParameters(source, source.TypeParameters, () =>
            {
                VisitConstraints(source.TypeParameters);
                VisitAll(source.WrittenConformances);
                VisitAll(source.Fields);
            });
        });

        // A field or an instance method is one symbol, which every method reaches through its own receiver; so is a
        // receiver function written for the type, after an instance method of its name, as the lookup's tiers read them.
        var members = new Scope(statics) { HoldsMembers = true };
        foreach (var field in source.Fields.GroupBy(field => field.Name, StringComparer.Ordinal))
        {
            members.Names[field.Key] = Declare(declared, field, new InstanceMemberSymbol(field.Key, field.Select(SymbolDeclaration.Of).ToList()));
        }

        foreach (var instanceMethod in source.InstanceMethods.GroupBy(method => method.Name, StringComparer.Ordinal))
        {
            members.Methods[instanceMethod.Key] = [declared[instanceMethod.First()]];
        }

        foreach (var written in receiverFunctions[TypeIdentity.Of(symbol)].GroupBy(written => written.Name, StringComparer.Ordinal))
        {
            members.Methods.TryAdd(written.Key, written.Select(each => declared[each.Function]).Distinct().ToList());
        }

        // A member with a body that the type does not write is its method too, as the type's own copy of the body is.
        var taken = Conformance.Bodies(Conformance.Interfaces(source.WrittenConformances.SelectMany(InterfacesNamed), Composes), members.Methods.ContainsKey);
        foreach (var body in taken)
        {
            members.Methods[body.Name] = [MemberOf(body.Member)];
        }

        var typeParameters = source.TypeParameters.Where(parameter => parameter.IsDeclared).ToList();
        var classType = typeParameters.Count == 0
            ? source.Name
            : $"{source.Name}<{string.Join(",", typeParameters.Select(parameter => parameter.Name))}>";
        foreach (var method in source.InstanceMethods)
        {
            var self = new ReceiverSymbol(source, source.Name, classType);
            receivers[method] = self;
            BindDefaults(method, source, statics, CallerOf(source, method, instance: true));
            BindFunction(method, source, members, CallerOf(source, method, instance: true), self);
        }

        foreach (var method in source.StaticMethods)
        {
            BindDefaults(method, source, statics, CallerOf(source, method, instance: false));
            BindFunction(method, source, statics, CallerOf(source, method, instance: false), null);
        }
    }

    // A member's body sees, through its receiver, the members of its interface and of those it composes, transitively,
    // and nothing of a type that conforms, so it means the same for each type that takes it. A name one interface of
    // that closure declares is that member's symbol; a name several declare, which conformance merges into one member,
    // is one symbol over all of their declarations. Its parameters are the member's, which the interface's walk bound.
    private void BindInterface(InterfaceSyntax contract, Scope outer)
    {
        var bodies = contract.Methods.Select(member => member.Body).OfType<FunctionSyntax>().ToList();
        if (bodies.Count == 0)
        {
            return;
        }

        var members = new Scope(outer) { HoldsMembers = true };
        foreach (var member in Conformance.Members(Conformance.Interfaces([contract], Composes)))
        {
            members.Methods[member.Name] = [MemberOf(member)];
        }

        var at = new Caller(
            $"{types.GetValueOrDefault(contract.Name) ?? contract.Name}",
            namespaces.GetValueOrDefault(contract.Name),
            new CallerReceiver(contract.Name, null));
        foreach (var body in bodies)
        {
            var self = new ReceiverSymbol(contract, contract.Name, contract.Name);
            receivers[body] = self;
            BindFunction(body, null, members, at with { Spelling = $"{at.Spelling}.{body.Name}" }, self);
        }
    }

    // The one member that interface members of one name are: that member's symbol when one interface declares it, else
    // one symbol over all of their declarations, as conformance merges them. A call of it is a call on the receiver,
    // which lookup through the receiver's type names by the member's declaration (InterfaceMember).
    private NameSymbol MemberOf(InterfaceMember member)
    {
        var group = member.Declarations.Select(declaration => declared[declaration]).Distinct().ToList();
        return group is [var one] ? one : new InstanceMemberSymbol(member.Name, group.SelectMany(symbol => symbol.Declarations).ToList());
    }

    // The interfaces a written type names, as its bind found them, an alias followed to its target (AliasTarget).
    private IEnumerable<InterfaceSyntax> InterfacesNamed(TypeSyntax written) =>
        (symbols.GetValueOrDefault(written) is { } symbol ? AliasTarget.Of(symbol, node => symbols.GetValueOrDefault(node)) : null)?.Declarations
        .Select(declaration => declaration.Node).OfType<InterfaceSyntax>() ?? [];

    // The interfaces an interface's composition list names, as its bind found them.
    private IEnumerable<InterfaceSyntax> Composes(InterfaceSyntax contract) => contract.WrittenComposedInterfaces.SelectMany(InterfacesNamed);

    // A default value is read at the call: it sees the parameters before it, the type parameters of its method, which
    // include its type's, and what the type declares statically, but no receiver. An attribute's arguments see what
    // a default value written at the same place sees.
    // The return type and the constraints see the type parameters too; a method's copy of its type's parameter is the
    // type's, whose constraints the type binds.
    private void BindDefaults(FunctionSyntax method, AggregateSyntax? owner, Scope outer, Caller at) =>
        In(new Scope(outer), at with { Receiver = null }, null, () =>
        {
            within = method;
            foreach (var parameter in method.TypeParameters)
            {
                DeclareTypeParameter(method, parameter, owner);
            }

            VisitWritten(method.WrittenType);
            VisitConstraints(method.TypeParameters.Where(parameter => !parameter.IsInherited));

            foreach (var attribute in method.Attributes)
            {
                VisitAttribute(attribute);
            }

            foreach (var parameter in method.Parameters)
            {
                defaultOf = parameter.Name;
                Visit(parameter);
                defaultOf = null;
                Declare(parameter.Name, Local(parameter));
            }
        });

    // An attribute's arguments are no default value, even on a parameter.
    protected override void VisitAttribute(AttributeSyntax node)
    {
        var parameter = defaultOf;
        defaultOf = null;
        base.VisitAttribute(node);
        defaultOf = parameter;
    }

    // A body sees its type parameters, its type's included, as types, and a 'const' one as a value.
    private void BindFunction(FunctionSyntax method, AggregateSyntax? owner, Scope outer, Caller at, ReceiverSymbol? self) =>
        In(new Scope(outer), at, self, () =>
        {
            within = method;
            foreach (var parameter in method.TypeParameters)
            {
                DeclareTypeParameter(method, parameter, owner);
            }

            // A parameter is the outermost value of its body: what it hides is respelled, never written by its name.
            foreach (var parameter in method.Parameters)
            {
                var symbol = Local(parameter);
                Declare(parameter.Name, symbol);
                NameApart(symbol, parameter.Name, depth: 0);
            }

            ended.Clear();
            read.Clear();
            inBody = true;
            ReportRefReturnShape(method);
            Visit(method.Block);
            inBody = false;
        });

    // A method declared 'ref T' returns the storage its one 'return ref' names, and only such a method returns 'ref' (#3039).
    private void ReportRefReturnShape(FunctionSyntax method)
    {
        var returns = ReturnsIn(method.Block).ToList();
        if (method.ReturnsRef && (method.Type == "void" || method.Block.Statements is not [ReturnSyntax { Expression: { HasValue: true, Value: RefArgumentSyntax } }]))
        {
            Report(
                method,
                DiagnosticCodes.RefReturnTarget,
                $"'{caller.Spelling}' is declared 'ref {method.Type}', so its body names the storage it returns and nothing else: write '=> ref <variable, field or element>;'.");
        }

        foreach (var returned in returns.Where(returned => !method.ReturnsRef && returned.Expression is { HasValue: true, Value: RefArgumentSyntax }))
        {
            Report(
                returned,
                DiagnosticCodes.RefReturnTarget,
                $"'return ref' returns storage only from a method declared 'ref T': declare '{caller.Spelling}' as 'ref {method.Type} {method.Name}(...)', or drop 'ref' to return the value.");
        }
    }

    // The return statements of a body, nested ones included.
    internal static IEnumerable<ReturnSyntax> ReturnsIn(ISyntax body)
    {
        var finder = new ReturnFinder();
        finder.Visit(body);
        return finder.Returns;
    }

    private sealed class ReturnFinder : SyntaxWalker
    {
        public List<ReturnSyntax> Returns { get; } = [];

        protected override void VisitReturn(ReturnSyntax node)
        {
            Returns.Add(node);
            base.VisitReturn(node);
        }
    }

    // The arguments of a top-level declaration's factory call, such as a resource's, name what they use as a body does: a
    // name nothing declares is an error at the name. The factory itself, which may be a type of a library's plugin, is
    // the resource binder's to resolve.
    private void BindInitializer(DeclarationSyntax declaration)
    {
        initializerArguments = new HashSet<ExpressionSyntax>(
            declaration.Initialization.HasValue
                ? declaration.Initialization.Value switch
                {
                    FunctionCall call => call.Parameters,
                    QualifiedCallSyntax call => call.Parameters,
                    _ => [],
                }
                : [],
            ReferenceEqualityComparer.Instance);
        Visit(declaration);
    }

    protected override void Enter(ISyntax syntax)
    {
        if (syntax is ExpressionSyntax argument && initializerArguments.Contains(argument))
        {
            inInitializer = true;
        }
    }

    protected override void Leave(ISyntax syntax)
    {
        if (syntax is ExpressionSyntax argument && initializerArguments.Contains(argument))
        {
            inInitializer = false;
        }
    }

    private void In(Scope inner, Caller at, ReceiverSymbol? self, Action bind)
    {
        (scope, caller, receiver, within) = (inner, at, self, null);
        bind();
    }

    // The names of a scope that has ended are gone: a use after it is an error of its own.
    private void Nested(Syntax owner, Action bind)
    {
        var outer = scope;
        scope = new Scope(outer);
        Own(owner);
        bind();
        ended.UnionWith(scope.Names.Keys);
        scope = outer;
    }

    // The node whose names the current scope holds, which a lookup at a position inside it reads
    // (NameBinding.NamesAt). A scope a node opens inside another of its own, such as a range-for's body block inside
    // the scope of its variable, replaces it: it sees what the other one does.
    private void Own(Syntax node) => scopes[node] = scope;

    private void Declare(string name, NameSymbol symbol) => scope.Names[name] = symbol;

    // A declaration in a body is a local from there on; a top-level or static one is already in its scope.
    private void DeclareLocal(Syntax node, string name, int reads)
    {
        if (inBody)
        {
            DeclareLocal(node, name, Local(node), reads);
        }
    }

    // A local of a body, whose initializer or bounds were bound from read[reads] on. Its scope declares its name once, as
    // C#'s CS0128 has it (#3083). The passes after the bind read a local by its name, so where what declares it reads, by
    // that same name, a variable the lowered program also writes by it, the local hides that variable from those reads
    // too; it then takes a name of its own (#2995).
    private void DeclareLocal(Syntax node, string name, NameSymbol symbol, int reads)
    {
        if (scope.Names.ContainsKey(name))
        {
            Report(
                node,
                DiagnosticCodes.LocalAlreadyDeclared,
                $"'{name}' is already declared in this scope, which declares a name once: give this declaration another name (a nested block may declare its own '{name}').");
        }

        depths[symbol] = DepthOf(name);
        Declare(name, symbol);
        if (read.Skip(reads).Any(value => value.Name == name && WrittenByItsName(value.Symbol)))
        {
            renamed[symbol] = new DeclarationSymbol(DeclarationKind.Local, StaticMemberName.OfHidingLocal(name, depths[symbol]), "", name);
        }

        NameApart(symbol, name, depths[symbol]);
    }

    // The passes after the bind read 'E.M', where E is an enum's name, as that enum's member, so a value of a body the
    // lowered program would write by an enum's name takes a name of its own: a parameter, local or designation
    // (StaticMemberName.OfHidingLocal), whatever its type, so also one of the enum of its own name, whose 'E.M' the bind
    // binds to the enum (C#'s 'Color Color', JudgeValueMembers) and the lowered program keeps as written (#2251).
    private void NameApart(NameSymbol symbol, string name, int depth)
    {
        if (enumNames.Contains(name))
        {
            renamed.TryAdd(symbol, new DeclarationSymbol(DeclarationKind.Local, StaticMemberName.OfHidingLocal(name, depth), "", name));
        }
    }

    // How many declarations of its name a local declared now in the current scope hides along its scopes.
    private int DepthOf(string name) => scope.Names.ContainsKey(name) || scope.Find(name) is not { } hidden ? 0 : depths.GetValueOrDefault(hidden) + 1;

    // Whether the lowered program writes a value bound to the symbol by its name as written: a value, not a type or a
    // namespace, that the lowering of aggregates does not respell, and no renamed local.
    private bool WrittenByItsName(NameSymbol symbol) =>
        symbol is not (TypeSymbol or AggregateSymbol or NamespaceSymbol) && !NameSymbol.IsRespelled(symbol) && !renamed.ContainsKey(symbol);

    private LocalSymbol Local(Syntax node) => Declared(node, () => new LocalSymbol([SymbolDeclaration.Of(node)]));

    // A type parameter is in both namespaces: a type, or a value when it is 'const', and the innermost one wins in a type
    // position, as generic substitution reads it.
    private void DeclareTypeParameter(Syntax generic, TypeParameterSyntax parameter, AggregateSyntax? owner) =>
        scope.Names[parameter.Name] = scope.Types[parameter.Name] = TypeParameter(generic, parameter, owner);

    // A type parameter of a generic declaration, a value when it is 'const'. A method's copy of its type's parameter
    // is the type's one.
    private NameSymbol TypeParameter(Syntax generic, TypeParameterSyntax parameter, AggregateSyntax? owner) =>
        parameter.IsInherited && owner?.TypeParameters.FirstOrDefault(own => own.Name == parameter.Name) is { } own
            ? TypeParameter(owner, own, null)
            : Declared<NameSymbol>(parameter, () => parameter.IsConst
                ? new LocalSymbol([new SymbolDeclaration(generic, parameter.NameSpan)]) { Parameter = parameter }
                : new TypeSymbol([new SymbolDeclaration(generic, parameter.NameSpan)]) { Parameter = parameter });

    private T Declared<T>(object node, Func<T> symbol) where T : NameSymbol
    {
        if (!declared.TryGetValue(node, out var existing))
        {
            declared[node] = existing = symbol();
        }

        return (T)existing;
    }

    // The array lengths of a struct's fields see the type parameters of their declaration.
    private void WithTypeParameters(Syntax generic, IReadOnlyList<TypeParameterSyntax> typeParameters, Action bind)
    {
        var outer = scope;
        scope = new Scope(outer);
        Own(generic);
        foreach (var parameter in typeParameters)
        {
            DeclareTypeParameter(generic, parameter, null);
        }

        bind();
        scope = outer;
    }

    protected override void VisitStruct(StructSyntax node) =>
        WithTypeParameters(node, node.TypeParameters, () => base.VisitStruct(node));

    protected override void VisitUnion(UnionSyntax node) =>
        WithTypeParameters(node, node.TypeParameters, () => base.VisitUnion(node));

    // A member's body is bound with its interface's receiver (BindInterface), not where the interface is declared.
    protected override void VisitInterfaceMethod(InterfaceMethodSyntax node)
    {
        VisitWritten(node.WrittenType);
        VisitAll(node.Parameters);
    }

    protected override void VisitBlock(BlockSyntax node) => Nested(node, () => base.VisitBlock(node));

    // A for-initializer is visible in the condition, the increment and the body.
    protected override void VisitFor(ForSyntax node) => Nested(node, () => base.VisitFor(node));

    // A range-for variable is visible only in the body.
    protected override void VisitRangeFor(RangeForSyntax node)
    {
        VisitWritten(node.WrittenType);
        var reads = read.Count;
        Visit(node.Start);
        Visit(node.End);
        Nested(node.Body, () =>
        {
            DeclareLocal(node, node.Identifier, Local(node), reads);
            Visit(node.Body);
        });
    }

    // A local is visible from its declaration on, not in its own initializer. A ref local aliases storage: its value is
    // 'ref' and a variable, a field or an element.
    protected override void VisitDeclaration(DeclarationSyntax node)
    {
        if (node.IsRefDeclaration && !node.IsRefLocal)
        {
            Report(
                node,
                DiagnosticCodes.RefLocalNotAlias,
                $"The ref local '{node.Name}' must alias storage, so its value starts with 'ref': write 'ref {node.Type} {node.Name} = ref <variable, field or element>;'. "
                + $"To copy the value instead, drop the leading 'ref': '{node.Type} {node.Name} = ...;'.");
        }
        else if (node.IsRefLocal && ((RefArgumentSyntax)node.Initialization.Value).Target is not (IdentifierSyntax or MemberAccessSyntax or IndexExpressionSyntax or FunctionCall or QualifiedCallSyntax))
        {
            Report(
                node,
                DiagnosticCodes.RefLocalNotAlias,
                $"The ref local '{node.Name}' must alias a variable, a field, an array element or a ref method's call, not a computed value; "
                + $"write 'ref {node.Type} {node.Name} = ref <variable, field or element>;' or copy the value with '{node.Type} {node.Name} = ...;'.");
        }

        var reads = read.Count;
        base.VisitDeclaration(node);
        DeclareLocal(node, node.Name, reads);
    }

    protected override void VisitSwitchExpression(SwitchExpressionSyntax node)
    {
        foreach (var repeated in node.RepeatedDefaults)
        {
            Report(repeated.Span, DiagnosticCodes.DuplicateSwitchDefault, "Switch expression can only contain one default arm.");
        }

        base.VisitSwitchExpression(node);
    }

    // Where 'op=' is an expression, the parser has no place to store the parts of its target first, and reads it twice.
    protected override void VisitAssignment(AssignmentSyntax node)
    {
        if (node.Right is BinaryExpressionSyntax { Compound: { } compound } && CompoundAssignmentSyntax.StoresParts(node.Left))
        {
            Report(
                node.Left,
                DiagnosticCodes.CompoundTargetHasEffects,
                $"'{compound.Symbol}' evaluates its target once, and its target here calls or writes something: write it as a statement of its own.");
        }

        base.VisitAssignment(node);
    }

    protected override void VisitConstDeclaration(ConstDeclarationSyntax node)
    {
        var reads = read.Count;
        base.VisitConstDeclaration(node);
        DeclareLocal(node, node.Name, reads);
    }

    // A type pattern's designation is a local of its case or arm.
    protected override void VisitSwitchCase(SwitchCaseSyntax node)
    {
        foreach (var pattern in node.Patterns)
        {
            VisitSwitchCasePattern(pattern);
        }

        Nested(node, () =>
        {
            DeclareDesignations(node.Patterns);
            Visit(node.Block);
        });
    }

    protected override void VisitSwitchExpressionArm(SwitchExpressionArmSyntax node)
    {
        foreach (var pattern in node.Patterns)
        {
            VisitSwitchCasePattern(pattern);
        }

        Nested(node.Value, () =>
        {
            DeclareDesignations(node.Patterns);
            Visit(node.Value);
        });
    }

    // A type pattern names a type, not a value, and so may a pattern of one name without a designation, a case of a
    // union such as 'None => 0'.
    protected override void VisitSwitchCasePattern(SwitchCasePatternSyntax node)
    {
        if (node.TypePattern.HasValue)
        {
            VisitWritten(node.TypePattern.Value.WrittenType);
            return;
        }

        if (node.Start is IdentifierSyntax name && node.End.HasNoValue)
        {
            Resolve(name, name.Identifier, isRoot: true);
        }
        else
        {
            base.VisitSwitchCasePattern(node);
        }
    }

    // A type names a type where it is written, as in C#: a value named like it does not hide it. A type argument may also
    // be a value, a constant or a 'const' parameter, when no type has its name, as rustc reads a generic argument. A path
    // names a member of what its qualifier names, as a member access does: a type's constant, an enum's member.
    protected override void VisitType(TypeSyntax node) => BindType(node, isArgument: false);

    protected override void VisitTypeArgument(TypeSyntax node) => BindType(node, isArgument: true);

    // A qualifier may also name a namespace, where no type of its name is in scope, and the name after it a type of it.
    private NameSymbol? BindType(TypeSyntax node, bool isArgument, bool isQualifier = false, string? next = null)
    {
        var found = node.Qualifier is { } qualifier
            ? BindType(qualifier, isArgument, isQualifier: true, next: node.Name) switch
            {
                AggregateSymbol owner => owner.Statics.GetValueOrDefault(node.Name),
                NamespaceSymbol owner => namespaceScopes!.Member(node.Span.Document, owner, node.Name, isType: true),
                var owner => EnumMember(owner as TypeSymbol, node.Name),
            }
            : node.IsGlobal
                ? global.FindType(node.Name) ?? (isArgument ? global.Find(node.Name) : null) ?? (isQualifier ? namespaceScopes?.GlobalRoot(node.Name) : null)
                : isQualifier
                    ? scope.FindStart(node.Name, isType: true, Reaching(node, next)) ?? (isArgument ? scope.Find(node.Name) : null) ?? namespaceScopes?.Root(node.Span.Document, node.Name)
                    : scope.FindType(node.Name) ?? (isArgument ? scope.Find(node.Name) : null);
        foreach (var argument in node.Arguments)
        {
            if (argument.Type is { } type)
            {
                BindType(type, isArgument: true);
            }
        }

        if (node.Arguments.Count != 0)
        {
            writtenGenerics.Add((node, within));
        }

        if (!isQualifier && (found is null || !isArgument && found.Kind is not (NameSymbolKind.Type or NameSymbolKind.TypeParameter)))
        {
            UndeclaredType(node, isArgument, found);
        }

        var named = found is TypeSymbol written ? written.Named : found;
        if (node.IsGlobal && node.Qualifier is null)
        {
            HiddenBy(node, node.Name, scope.FindType(node.Name) ?? (isArgument ? scope.Find(node.Name) : null), named);
        }

        if (named is not null)
        {
            symbols[node] = named;
        }

        return named;
    }

    // Whether a written type names a type is a property of the source (#2882): in the whole program, a type that names
    // nothing in scope, nor a built-in or given type, or a path that names a value where a type is written, is an error
    // at it wherever it is written, also in code no target compiles, as an undeclared value or call is. A path is
    // reported once, whole, at the node of the type it writes. A type argument may also name a value.
    private void UndeclaredType(TypeSyntax node, bool isArgument, NameSymbol? found)
    {
        if (found is null && node.Qualifier is null && givenTypes.Contains(node.Name) || !ReportsUndeclaredName(node))
        {
            return;
        }

        // A path through a type names one of its statics, and one through an enum one of its members; the scopes'
        // type tables hold types alone.
        var what = found?.Kind switch
        {
            null => null,
            NameSymbolKind.EnumMember => "an enum member",
            NameSymbolKind.Constant => "a constant",
            NameSymbolKind.Field => "a static field",
            var kind => throw new InternalCompilerError($"The written type '{node.Text}' finds a {kind}, which no type lookup gives."),
        };
        Report(
            node,
            DiagnosticCodes.UndeclaredVariable,
            what is not null
                ? $"'{node.Text}' names {what}, not a type; write a type the program declares or a built-in type such as u8."
                : isArgument
                    ? $"Type argument '{node.Text}' names no type or constant in scope here; declare it, or import the namespace that declares it."
                    : $"Type '{node.Text}' is not declared: no type of that name is in scope here. Declare it as a struct, union or enum, import the namespace that declares it, or write a built-in type such as u8.");
    }

    // The first name of a path its parent bound, which may name a type, is not bound again as a value.
    protected override void VisitIdentifier(IdentifierSyntax node)
    {
        if (!roots.Remove(node))
        {
            Resolve(node, node.Identifier, isRoot: false);
        }
    }

    protected override void VisitIdentifierLValue(IdentifierLValue node) => Resolve(node, node.Identifier, isRoot: false);

    // Type.name names the constant, const array or static field, unless a parameter or local hides the type. A
    // member access, unlike a value, can start with a type, and then names a member of it.
    protected override void VisitMemberAccess(MemberAccessSyntax node)
    {
        var onValue = true;
        NameSymbol? hidden = null;
        var path = PathOwner(node.Target, node.Member);
        if (path is (NamespaceSymbol namespaceOwner, _))
        {
            if (namespaceScopes!.Member(node.Span.Document, namespaceOwner, node.Member, isType: false) is { } named)
            {
                symbols[node] = named;
            }

            onValue = false;
        }
        else if (path is var (owner, ownerName))
        {
            DeclaredMember(node, ownerName, owner, node.Member);
            if (((owner as AggregateSymbol)?.Statics.GetValueOrDefault(node.Member) ?? EnumMember(owner as TypeSymbol, node.Member)) is { } member)
            {
                symbols[node] = member;
            }

            onValue = owner is not (null or AggregateSymbol or TypeSymbol);
            hidden = onValue && node.Target is IdentifierSyntax ? scope.FindType(ownerName) : null;
        }

        // Also where no error is reported, as in composition, which writes a Color Color member's type.
        var judged = onValue && (inBody || defaultOf is not null) && node.Span.Document is not null;
        base.VisitMemberAccess(node);
        // After its target, so a path is judged from its root out, each part once the parts before it are bound.
        if (judged)
        {
            valueMembers.Add(new ValueMember(node, caller.Spelling, hidden, within));
        }
    }

    // A member written after a value is a field of the value's type: a struct declares its fields, generic or
    // not, and a scalar or an enum has none. A type's constant or static field, or an enum's member, is read through its
    // type, unless the value is named like its own type, as in C#'s 'Color Color': the name then names that member of
    // the type, which the bind binds as it binds a path from the type ('void Pick(Mode Mode) { let m = Mode.Fast; }',
    // 'Store Store; u8 k = Store.K;'). Where the type rule gives the value no type, or a type the bind cannot see the
    // fields of (a union, an interface, an SDK handle), a later stage judges it; a type parameter's value, each
    // instantiation (MemberErrorsOf).
    private void JudgeValueMembers(NameBinding binding)
    {
        foreach (var value in valueMembers)
        {
            if (binding.TypeLackingField(value.Access) is not { } type)
            {
                continue;
            }

            var access = value.Access;
            var owner = OwnerOf(type, access.Member);
            if (owner is not null && value.Hidden is { } hidden
                && hidden.Declarations.Select(declaration => declaration.Node).Intersect(type.Nodes, ReferenceEqualityComparer.Instance).Any())
            {
                var named = hidden is TypeSymbol shadowed ? shadowed.Named : hidden;
                if (((named as AggregateSymbol)?.Statics.GetValueOrDefault(access.Member) ?? EnumMember(hidden as TypeSymbol, access.Member)) is { } member)
                {
                    symbols[access] = member;
                }

                continue;
            }

            if (MemberError(value, type, owner) is { } error)
            {
                Report(error.Location, error.Code, error.Message);
            }
        }
    }

    // The errors of the members written after a value in a generic's declaration whose value's type is a type parameter's,
    // or a type over one, which the whole program left unjudged, under the binding of one instantiation, where the type
    // is its argument's (NameBinding.MemberErrorsIn); as clang judges a template's dependent members in each
    // instantiation. Such a value is never named like its own type, which is a type parameter, and a constant or static
    // field of its argument gets no advice to write it through a type the generic does not name.
    private IReadOnlyList<Diagnostic> MemberErrorsOf(NameBinding whole, NameBinding instance, FunctionSyntax declaration) =>
        valueMembers.Where(value => value.Within == declaration && whole.TypeLackingField(value.Access) is null)
            .Select(value => instance.TypeLackingField(value.Access) is { } type ? MemberError(value, type, owner: null) : null)
            .OfType<Diagnostic>()
            .ToList();

    // The type among the type's declarations that declares the member as a constant, a static field or an enum member.
    private string? OwnerOf(FieldlessType type, string member) =>
        type.Declarations.FirstOrDefault(name => typeMembers[name].Contains(member, StringComparer.Ordinal));

    // The error of a member a value's type does not declare as a field: one its type declares otherwise (owner) is read
    // through the type.
    private Diagnostic? MemberError(ValueMember value, FieldlessType type, string? owner)
    {
        var access = value.Access;
        if (!ReportsUndeclaredName(access))
        {
            return null;
        }

        var target = ExpressionSourceText.Write(access.Target);
        return Diagnostics.At(
            access.Span,
            DiagnosticCodes.UndeclaredVariable,
            owner is not null
                ? $"'{access.Member}' in '{value.Caller}' is declared by the type '{SpellType(owner)}', not by its values: write '{SpellType(owner)}.{access.Member}'."
                : $"Use of undeclared field '{access.Member}' in '{value.Caller}': '{target}' is a '{(type.Type is { } bound ? Spell(bound) : SpellType(type.Name))}', which "
                  + (type.HasFields ? $"declares no field '{access.Member}'." : "has no fields."));
    }

    // A member access on a value, with the name of the function it is written in, the type the value's name hides, if
    // any, and the declaration it is written in, if any.
    private sealed record ValueMember(MemberAccessSyntax Access, string Caller, NameSymbol? Hidden, FunctionSyntax? Within);

    // A type as its author writes it, though composition renamed it: by the alias it is written through, else by its name
    // and each argument so, by the names the program's declarations record.
    private string Spell(ResolvedType type) =>
        type.IsArray ? $"{Spell(type.Arguments[0])}[{Spell(type.Arguments[1])}]"
        : type.Alias is { } alias ? SpellType(alias)
        : SpellType(type.Head) + (type.Arguments.Count == 0 ? "" : $"<{string.Join(", ", type.Arguments.Select(Spell))}>");

    private string SpellType(string name) => types.GetValueOrDefault(name) ?? name;

    // The member of that name of the one enum among the type's declarations that declares it.
    private NameSymbol? EnumMember(TypeSymbol? type, string name) =>
        type?.Declarations.Select(declaration => declaration.Node).OfType<EnumSyntax>()
            .SelectMany(enumeration => enumeration.Members.Where(member => member.Name == name))
            .ToList() is [var member]
            ? declared[member]
            : null;

    // A receiver is a name path, bound as an element's base is; one name may also be a type, whose static method the
    // call then names, through an alias of it too, or a path a namespace, whose function it names. In every source
    // document of the whole program, wherever the call is written, a static call on a type that does not declare the
    // method is an error at the call, as Roslyn's binder judges every invocation: the nearest type of the name hides a
    // farther one that declares it, as in C#. A call on a value names a member of the value's type (JudgeCalls).
    protected override void VisitQualifiedCall(QualifiedCallSyntax node)
    {
        var owner = PathOwner(node.Receiver, node.Method)?.Owner is { } found ? Unaliased(found) : null;
        if (owner is NamespaceSymbol path && namespaceScopes!.Functions(node.Span.Document, path, node.Method) is { } group)
        {
            if (group is [var function])
            {
                symbols[node] = function;
                calls.Add(new JudgedCall(node, function, node.Parameters.ToList(), node.IsUnclosed, ReceiverApart: false, within));
            }
            else
            {
                candidates[node] = group;
            }
        }
        else if (owner is AggregateSymbol owningType
            && owningType.StaticMethods.GetValueOrDefault(node.Method) is { } method)
        {
            symbols[node] = method;
            calls.Add(new JudgedCall(node, method, node.Parameters.ToList(), node.IsUnclosed, ReceiverApart: false, within));
        }
        else if (LacksStaticMethods(owner) && ReportsUndeclaredName(node))
        {
            Report(
                node,
                DiagnosticCodes.UnresolvedStaticCall,
                node.Receiver is IdentifierSyntax receiverName
                    ? CallMessages.UnknownMember(SpellType(receiverName.Identifier), node.Method)
                      + FartherDeclaration(owner!, receiverName.Identifier, symbol => symbol is AggregateSymbol farther && farther.StaticMethods.ContainsKey(node.Method), node.Method)
                    : CallMessages.UnknownMember(ExpressionSourceText.Write(node.Receiver), node.Method));
        }
        else if (owner is not (NamespaceSymbol or AggregateSymbol or TypeSymbol))
        {
            calls.Add(new JudgedCall(node, null, node.Parameters.ToList(), node.IsUnclosed, ReceiverApart: true, within));
        }

        base.VisitQualifiedCall(node);
    }

    // What a name a static call is written through names: an alias's target, alias after alias (AliasTarget), a type as
    // the type whose static methods it holds; any other name itself.
    private NameSymbol? Unaliased(NameSymbol found) =>
        AliasTarget.Of(found, node => symbols.GetValueOrDefault(node)) is var target && target is TypeSymbol { Named: AggregateSymbol owner } ? owner : target;

    // A type a static call can name and that declares no static method of the call's name: a type without it, a
    // struct, an enum, a union, an interface or a type parameter, none of which declares static methods.
    private static bool LacksStaticMethods(NameSymbol? owner) =>
        owner is AggregateSymbol or TypeSymbol { Parameter: not null }
        || owner is TypeSymbol type && type.Named == type && type.Declarations.Count > 0
           && type.Declarations.All(declaration => declaration.Node is StructSyntax or EnumSyntax or UnionSyntax or InterfaceSyntax);

    // What the first names of a path name, and the name of the last of them: a root (variable, type or namespace), or
    // what a path through namespaces reaches, as 'Level.Shade'; null for a path through a value.
    private (NameSymbol? Owner, string Name)? PathOwner(ExpressionSyntax path, string next)
    {
        switch (path)
        {
            case IdentifierSyntax root:
                return (Root(root, next), root.Identifier);
            case MemberAccessSyntax access when namespaceScopes is not null && PathOwner(access.Target, access.Member) is (NamespaceSymbol owner, _):
                return (namespaceScopes.Member(access.Span.Document, owner, access.Member, isType: false), access.Member);
            default:
                return null;
        }
    }

    // The sentence that names, after an error at a type that lacks a member, the farther type of the same name that
    // declares it and how to write it, or else to rename the nearer type.
    private string FartherDeclaration(NameSymbol nearer, string lowered, Func<NameSymbol?, bool> declares, string member)
    {
        // The name the nearer type's author wrote, which a farther type of the same name shares.
        var authored = declarations.FirstOrDefault(type => type.Kind == DeclarationKind.Type && type.Lowered == lowered)?.Name ?? lowered;
        var keyword = nearer.Declarations.Select(declaration => declaration.Node).FirstOrDefault() switch
        {
            AggregateSyntax source => source.DeclarationKind.Keyword(),
            StructSyntax => "struct",
            EnumSyntax => "enum",
            UnionSyntax => "union",
            _ => "type",
        };
        var farther = declarations
            .Where(type => type.Kind == DeclarationKind.Type && type.Name == authored && type.Lowered != lowered)
            .Where(type => declares(scope.Find(type.Lowered)) || typeMembers[type.Lowered].Contains(member, StringComparer.Ordinal))
            .ToList();
        return farther is [{ Namespace.Length: > 0 } other]
            ? $" The type '{authored}' of namespace '{other.Namespace}' declares it: write '{other.Namespace}.{authored}.{member}', or rename the {keyword} '{authored}'."
            : "";
    }

    // An unqualified call names a member of the type, through the receiver, or a top-level function; a parameter or
    // local does not hide a method. A call on a receiver, 'items[i].M(a)', names a member of the receiver's type.
    protected override void VisitFunctionCall(FunctionCall node)
    {
        if (node.HasExplicitReceiver)
        {
            calls.Add(new JudgedCall(node, null, node.Parameters.Skip(1).ToList(), node.IsUnclosed, ReceiverApart: true, within));
        }
        else
        {
            Record(node, Call(node, node.Name), node.Parameters.ToList(), node.IsUnclosed);
        }

        base.VisitFunctionCall(node);
    }

    // A bare call: one the walk names a function for, or one written with its receiver first. One on the implicit receiver
    // that the walk names no function for, because several of the type's members share its name, has no value its member
    // is looked up through, so it is left to the lowering, which chooses among them.
    private void Record(FunctionCall call, NameSymbol? named, IReadOnlyList<ExpressionSyntax> arguments, bool unclosed)
    {
        var implicitReceiver = onReceiver.ContainsKey(call);
        if (named is not null || !implicitReceiver)
        {
            calls.Add(new JudgedCall(call, named, arguments, unclosed, ReceiverApart: implicitReceiver, within));
        }
    }

    // An unqualified call names a function or a method some scope declares; a name several functions share names none
    // of them alone, and its group is the call's candidates.
    private NameSymbol? Call(FunctionCall at, string name)
    {
        var holding = (at.IsGlobal ? global : scope).Holding(name);
        if (holding is { HoldsMembers: true } && receiver is not null)
        {
            onReceiver[at] = receiver;
        }

        if (holding?.Methods[name] is not { } group)
        {
            Undeclared(at, name);
        }
        else if (group is [var method])
        {
            symbols[at] = method;
            return method;
        }
        else
        {
            candidates[at] = group;
        }

        return null;
    }

    // The calls the walk met, judged once every name is bound: the function a call through a value names takes the value's
    // type (NameBinding.MemberOf), and a struct's instance methods each have their receiver only once their type is bound.
    // A call whose build for the target chooses none of its candidates is an error (Failure). A call the walk names no
    // function for is one written through a value, its receiver apart, or one whose name several functions share, as
    // 'Move(actor, 3)' (Record): it is judged by the member every target chooses
    // (NameBinding.MemberOf); a name nothing declares names none, which the walk reported, and a call through a value
    // whose type has no member of its name names none, an error at the call (NameBinding.NamesNoMember).
    // A generic struct or union written with its arguments takes a constant argument by the rule a call's type
    // arguments are judged by (BoundTypes.Breaks), reported where the type is written with the argument as written: one
    // filling a type parameter, or one outside 1..255 filling a constant parameter. A type argument is the specializer's
    // to judge, which closes it, and so is an argument list of the wrong length. A function the build does not keep, a
    // [target] variant of another target, is not judged, as its calls are not.
    private void JudgeTypeArguments(NameBinding binding)
    {
        foreach (var (written, within) in writtenGenerics.Where(each => each.Within?.IsKeptFor(binding.Target) != false))
        {
            var type = binding.TypeOf(written);
            var declaration = type.Symbol?.Declarations.Select(each => each.Node).FirstOrDefault(node => node is StructSyntax or AggregateSyntax or UnionSyntax);
            var parameters = declaration is null ? [] : binding.TypeParametersOf(declaration);
            if (parameters.Count == 0 || parameters.Count != type.Arguments.Count)
            {
                continue;
            }

            var kind = declaration is UnionSyntax ? "union" : "aggregate";
            foreach (var ((parameter, argument), at) in parameters.Zip(type.Arguments).Zip(written.Arguments))
            {
                if (binding.TypeParameterOf(parameter) is { } declared
                    && (argument.IsValue || binding.IsConstParameter(argument))
                    && binding.Breaks(declared, argument) is (true, var unmet))
                {
                    Report(at.Type ?? written, DiagnosticCodes.GenericTypeArgument, BrokenArgument(binding, declared, argument, unmet, $"generic {kind} '{SpellType(type.Head)}'"));
                    break;
                }
            }
        }
    }

    private void JudgeCalls(NameBinding binding)
    {
        foreach (var judged in calls.Where(Kept))
        {
            var (call, named, arguments, unclosed, receiverApart, _) = judged;
            if ((Failure(binding, judged) ?? Unknown(binding, judged)) is { } failure)
            {
                Report(failure.Location, failure.Code, failure.Message);
            }
            else if ((named ?? (receiverApart || binding.CandidatesOf(call) is { Count: > 0 } ? binding.MemberOf(call) : null)) is { } method)
            {
                Judge(binding, call, method, arguments, unclosed, receiverApart);
            }
        }
    }

    // In the whole program, a call through a value whose type has no member of its name (NameBinding.NamesNoMember): its
    // error as the bind gives it under any binding (ErrorOf), the constraint a receiver template of its name breaks where
    // one does, else the unknown member.
    private Diagnostic? Unknown(NameBinding binding, JudgedCall call) =>
        call is { Named: null, ReceiverApart: true } && ReportsUndeclaredName(call.Call) && binding.NamesNoMember(call.Call) ? ErrorOf(binding, call.Call) : null;

    // In the whole program, which says what a later stage binds, a call the bind names takes its arguments by the one
    // rule, in any function the build keeps, when the declarations the build's target keeps take one parameter list, as the one
    // [target] variant it keeps does: which of several lists a call names is overload resolution, by the arguments'
    // types, which generic specialization does. A call the source leaves unclosed is not judged, since its parse error says what is wrong,
    // nor one whose arguments a later stage binds, such as the SDK's resource calls. A call whose receiver is apart from
    // its arguments, the implicit one or one written before it ('h.Add(1)'), passes none to a receiver function's 'this'
    // and names its member after the type that declares it; one written with its receiver first passes the receiver as
    // the first argument, to a struct's instance method too, which takes it first once aggregates are lowered.
    private void Judge(NameBinding binding, Syntax call, NameSymbol method, IReadOnlyList<ExpressionSyntax> arguments, bool unclosed, bool receiverApart)
    {
        var declarations = method.Declarations.Select(declaration => declaration.Node).OfType<FunctionSyntax>().Where(declaration => declaration.IsKeptFor(buildTarget)).ToList();
        if (unclosed
            || boundLater is null
            || declarations.Count == 0
            || declarations.Any(misdeclared.Contains)
            || declarations.Any(other => boundLater.Contains(other) || !Shape(other).SequenceEqual(Shape(declarations[0]))))
        {
            return;
        }

        if (ShapeRejection(call, declarations[0], arguments, receiverApart) is { } rejection)
        {
            // Every candidate takes the same parameters. A refusal of just one overload can change with types.
            binding.HasInvalidCallShape = true;
            Report(rejection.Location, rejection.Code, rejection.Message);
        }
    }

    // Why a function does not take a call's arguments by the rule of a call's shape (ParameterSubstitution
    // .ArgumentShapeRejection), over its parameters as the call takes them; null when it takes them.
    private Diagnostic? ShapeRejection(Syntax call, FunctionSyntax declaration, IReadOnlyList<ExpressionSyntax> arguments, bool receiverApart)
    {
        var self = receivers.GetValueOrDefault(declaration);
        var function = declared.GetValueOrDefault(declaration) switch
        {
            StaticMethodSymbol staticMethod => MethodSpelling(staticMethod.Entry.Owner, declaration.Name),
            _ when self is not null => MethodSpelling(self.OwnerName, declaration.Name),
            _ when receiverApart && declaration.Parameters.FirstOrDefault() is { IsReceiver: true } receiver =>
                MethodSpelling(receiver.WrittenType?.Name ?? receiver.Type, writtenNames.GetValueOrDefault(declaration.Name) ?? declaration.Name),
            _ => CallerOf(declaration).Spelling,
        };
        IReadOnlyList<ParameterSyntax> parameters = receiverApart ? declaration.Parameters.Where(parameter => !parameter.IsReceiver).ToList()
            : self is not null ? [AggregateLowerer.Receiver(self), .. declaration.Parameters]
            : declaration.Parameters.ToList();
        return ParameterSubstitution.ArgumentShapeRejection(parameters, arguments, function, call.Span);
    }

    // What the rule reads of a parameter list: each parameter's name, whether it has a default and whether it is ref.
    private static IEnumerable<(string Name, bool HasDefault, bool IsRef)> Shape(FunctionSyntax function) =>
        function.Parameters.Select(parameter => (parameter.Name, parameter.DefaultValue.HasValue, parameter.IsRef));

    protected override void VisitIndexExpression(IndexExpressionSyntax node)
    {
        Array(node.Base);
        base.VisitIndexExpression(node);
    }

    protected override void VisitIndexLValue(IndexLValue node)
    {
        Array(node.Base);
        base.VisitIndexLValue(node);
    }

    protected override void VisitCountOf(CountOfSyntax node)
    {
        Array(node.Base);
        base.VisitCountOf(node);
    }

    // An array is a variable, or a member of the type its path starts with: a type alone is no array.
    private void Array(ExpressionSyntax array)
    {
        if (array is IdentifierSyntax name)
        {
            TypeAsValue(name, name.Identifier, Root(name));
        }
    }

    // A name path as a value, whose first name may also be a type or a namespace: binds a path of one name before the
    // walk reaches it, and gives what it names; null for a longer one, whose names the walk binds through its member
    // accesses.
    private NameSymbol? Root(ExpressionSyntax path, string? next = null)
    {
        if (path is not IdentifierSyntax name)
        {
            return null;
        }

        roots.Add(name);
        return Resolve(name, name.Identifier, isRoot: true, next);
    }

    // A path that starts with a type names a value the type declares. Types may share a name, a game's enum and a
    // library's type, and the path names a value of any of them.
    private void DeclaredMember(Syntax at, string type, NameSymbol? root, string member)
    {
        if (root is AggregateSymbol or TypeSymbol && !typeMembers[type].Contains(member, StringComparer.Ordinal) && Reports(at))
        {
            Report(
                at,
                DiagnosticCodes.UndeclaredVariable,
                $"Use of undeclared name '{SpellType(type)}.{member}' in {caller.Place}: '{SpellType(type)}' is a type, and it declares no constant, const array, static field or enum member '{member}'."
                + FartherDeclaration(root, type, _ => false, member));
        }
    }

    // Whether a namespace a path may start with goes on with the path's next name, which it declares or holds as a
    // namespace: a game's folder starts 'Hud.Rows', but not 'Game.Run' when the game's namespace 'Game' declares no
    // 'Run', which then reaches a farther 'Game', as the game's names did before the libraries'. A name alone is no path.
    private Func<NameSymbol, bool> Reaching(Syntax at, string? next) =>
        start => next is null || start is NamespaceSymbol path && namespaceScopes!.Reaches(at.Span.Document, path, next);

    // A name as a value, or as the first name of a path (isRoot), which may also be a type or a namespace.
    private NameSymbol? Resolve(Syntax at, string name, bool isRoot, string? next = null)
    {
        var isGlobal = at is IdentifierSyntax { IsGlobal: true } or IdentifierLValue { IsGlobal: true };
        var symbol = isGlobal
            ? global.Find(name) ?? (isRoot ? namespaceScopes?.GlobalRoot(name) : null)
            : isRoot ? scope.FindStart(name, isType: false, Reaching(at, next)) ?? namespaceScopes?.Root(at.Span.Document, name) : scope.Find(name);
        if (isGlobal)
        {
            HiddenBy(at, name, scope.Find(name), symbol);
        }

        if (symbol is null)
        {
            if (defaultOf is not null && ReportsUndeclaredName(at))
            {
                Report(
                    at,
                    DiagnosticCodes.UndeclaredVariable,
                    $"Use of undeclared variable '{name}' in the default value of parameter '{defaultOf}' of '{caller.Spelling}'; a default value sees the parameters before it, the constants, const arrays and static fields of its declaring type, the type parameters of its function and its declaring type, and the program's top-level names.");
            }
            else if (inBody && ended.Contains(name) && ReportsUndeclaredName(at))
            {
                Report(at, DiagnosticCodes.VariableOutOfScope, LanguageFrontend.OutOfScopeVariableMessage(name));
            }
            else if (inInitializer && ReportsUndeclaredName(at))
            {
                Report(
                    at,
                    DiagnosticCodes.UndeclaredVariable,
                    $"Use of undeclared name '{name}' in {caller.Place}; a top-level declaration sees the program's top-level names and the members of its types: declare it or import the namespace that declares it.");
            }
            else if (inBody && ReportsUndeclaredName(at))
            {
                Report(
                    at,
                    DiagnosticCodes.UndeclaredVariable,
                    isRoot
                        ? $"Use of undeclared name '{name}' in '{caller.Spelling}'; no variable, type or namespace of that name is in scope: a function sees its parameters, its locals, the members of its declaring type and the program's top-level names, not the variables of the functions that call it. Pass it as a parameter, declare it or import the namespace that declares it."
                        : $"Use of undeclared variable '{name}' in '{caller.Spelling}'; a function sees its parameters, its locals, the members of its declaring type and the program's top-level names, not the variables of the functions that call it: pass it as a parameter or declare it.");
            }

            return null;
        }

        if (inBody)
        {
            read.Add((name, symbol));
        }

        if (!isRoot)
        {
            TypeAsValue(at, name, symbol);
        }

        if ((symbol is TypeSymbol type ? type.Named : symbol) is { } named)
        {
            symbols[at] = named;
        }

        return symbol;
    }

    private void TypeAsValue(Syntax at, string name, NameSymbol? symbol)
    {
        if (symbol is TypeSymbol or AggregateSymbol && Reports(at))
        {
            Report(
                at,
                DiagnosticCodes.UndeclaredVariable,
                $"'{name}' in {caller.Place} names a type, not a variable: write a member of it, such as '{name}.Name', or a variable.");
        }
    }

    // A name after 'global::' that a local, a parameter or a type parameter of its name hides: the passes after the bind
    // read a name as written, so it would name that declaration instead of the one the bind found (#2973). A path through
    // a namespace reaches this bind written whole as its internal name, which nothing hides.
    private void HiddenBy(Syntax at, string name, NameSymbol? near, NameSymbol? found)
    {
        var nearest = near is TypeSymbol type ? type.Named : near;
        var kind = nearest?.Kind switch
        {
            NameSymbolKind.Local => "local",
            NameSymbolKind.Parameter => "parameter",
            NameSymbolKind.TypeParameter => "type parameter",
            _ => null,
        };
        if (kind is not null && found is not null && at.Span.Document is not null)
        {
            Report(
                at,
                DiagnosticCodes.GlobalNameHidden,
                $"'global::{name}' names the global '{name}', but the {kind} '{name}' is in scope here, and a name after 'global::' does not reach past a local, a parameter or a type parameter of its name yet; rename the {kind}.");
        }
    }

    // A body or a default value of the whole program, where every name a path or a value needs is declared.
    private bool Reports(Syntax at) => (inBody || inInitializer || defaultOf is not null) && ReportsUndeclaredName(at);

    private void Undeclared(Syntax at, string name)
    {
        if (ReportsUndeclaredName(at))
        {
            Report(at, DiagnosticCodes.UndeclaredCall, undeclared.Of(name, caller));
        }
    }

    // Only the whole program knows every name it declares, those the pipeline declares later included. A name or a call
    // is an error in every source document, a library's included. Code no document holds is built by a plugin or a
    // lowering.
    [MemberNotNullWhen(true, nameof(undeclared))]
    private bool ReportsUndeclaredName(Syntax at) => undeclared is not null && at.Span.Document is not null;

    // The prefix of every name the compiler and the SDK declare in the program: those the lowerings coin, such as a
    // receiver method's (ReceiverMethodCatalog) or a generic specialization's (GenericSpecializationLowerer), the fields
    // the union lowering spreads, and the SDK's own declarations in its library source.
    internal const string ReservedPrefix = "__rs_";

    // An author's declaration of any kind whose name, as written, begins with the reserved prefix is an error at its name,
    // so no name the compiler coins meets one (#3218). The name is read at its span, the identifier the author wrote, since a
    // declaration in a namespace already carries its internal name here; a library's declarations are the SDK's.
    private void JudgeReservedNames()
    {
        foreach (var name in declared.Values.SelectMany(symbol => symbol.Declarations).Select(declaration => declaration.Name)
                     .Where(name => name.IsAuthored && name.Length > 0))
        {
            var written = name.Document!.Text.Substring(name.Start, name.Length);
            if (written.StartsWith(ReservedPrefix, StringComparison.Ordinal))
            {
                Report(name, DiagnosticCodes.ReservedName, $"'{written}' begins with '{ReservedPrefix}', which only the compiler and the SDK may declare; give it a name that does not begin with '{ReservedPrefix}'.");
            }
        }
    }

    // Aliases that name each other name no type (AliasTarget.Cycle): one error for each cycle, at its first alias in source
    // order, naming its aliases as written, as rustc reports a cycle when it expands a type alias.
    private void JudgeAliasCycles(ProgramSyntax program, NameBinding binding)
    {
        var inCycle = new HashSet<TypeAliasSyntax>(ReferenceEqualityComparer.Instance);
        foreach (var alias in program.TypeAliases.OrderBy(alias => alias.Span.Start))
        {
            if (inCycle.Contains(alias) || AliasTarget.Cycle(alias, binding.SymbolOf) is not { } cycle)
            {
                continue;
            }

            inCycle.UnionWith(cycle);
            var names = cycle.Select(member => $"'{SpellType(member.Name)}'").ToList();
            Report(
                alias,
                DiagnosticCodes.TypeAliasViolation,
                names.Count == 1
                    ? $"Type alias {names[0]} names itself, so it names no type; write the type it stands for."
                    : $"Type aliases {string.Join(", ", names[..^1])} and {names[^1]} name each other, so none of them names a type; make one of them name a type that does not lead back to it.");
        }
    }

    // One error for each name as written, though the parser reads the target of a compound assignment twice.
    private void Report(Syntax at, string code, string message) => Report(at.Span, code, message);

    private void Report(SourceSpan at, string code, string message)
    {
        if (reported.Add((at, message)))
        {
            errors.Add(Diagnostics.At(at, code, message));
        }
    }

    // The designations of one name in one case or arm are one local, declared at each of its type patterns.
    private void DeclareDesignations(IEnumerable<SwitchCasePatternSyntax> patterns)
    {
        foreach (var designation in patterns.Where(pattern => pattern.TypePattern.HasValue).GroupBy(pattern => pattern.TypePattern.Value.Designation, StringComparer.Ordinal))
        {
            var types = designation.Select(pattern => pattern.TypePattern.Value.Type).Distinct(StringComparer.Ordinal).ToList();
            var symbol = new DesignationSymbol(
                designation.Select(pattern => new SymbolDeclaration(pattern.Start, pattern.TypePattern.Value.NameSpan)).ToList(),
                types.Count == 1 ? types[0] : null,
                types.Count == 1 ? designation.First().TypePattern.Value.WrittenType : null);
            depths[symbol] = DepthOf(designation.Key);
            Declare(designation.Key, symbol);
            NameApart(symbol, designation.Key, depths[symbol]);
            // Declared by its type pattern, which holds its name, so one never named is still a declaration.
            Declare(declared, designation.Select(pattern => pattern.TypePattern.Value), symbol);
        }
    }

    // Whether the build keeps the function a call is written in: a call in a [target] variant of another target is not
    // the build's to judge, as that function and its calls are not compiled for it.
    private bool Kept(JudgedCall call) => call.Within?.IsKeptFor(buildTarget) != false;

    // A call the bind judges: the function the walk named it, if any, the arguments it is judged by, and whether its
    // receiver is apart from them.
    private sealed record JudgedCall(Syntax Call, NameSymbol? Named, IReadOnlyList<ExpressionSyntax> Arguments, bool Unclosed, bool ReceiverApart, FunctionSyntax? Within);

    // A scope's names as values, which a path may start with, types included, and as types alone, which a type position
    // reads, as rustc keeps one namespace for each.
    internal sealed class Scope(Scope? parent)
    {
        public Dictionary<string, NameSymbol> Names { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, NameSymbol> Types { get; } = new(StringComparer.Ordinal);

        public NameSymbol? FindType(string name) => Types.TryGetValue(name, out var symbol) ? symbol : parent?.FindType(name);

        /// <summary>
        /// The namespaces a path may start with at this level, by its first name (<see cref="NamespaceScopes"/>), which only
        /// a path's first name reads, so a bare value or type name never binds a namespace.
        /// </summary>
        public Dictionary<string, NameSymbol> Starts { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// A path's first name: at the nearest level that has it, a value (a type, in a type position) or a namespace there
        /// that <paramref name="reaches"/> the path's next name.
        /// </summary>
        public NameSymbol? FindStart(string name, bool isType, Func<NameSymbol, bool> reaches) =>
            (isType ? Types.GetValueOrDefault(name) : Names.GetValueOrDefault(name))
            ?? (Starts.GetValueOrDefault(name) is { } start && reaches(start) ? start : null)
            ?? parent?.FindStart(name, isType, reaches);

        /// <summary>The methods and functions by name, each name a group: a call names a function when its group has one.</summary>
        public Dictionary<string, IReadOnlyList<NameSymbol>> Methods { get; } = new(StringComparer.Ordinal);

        public NameSymbol? Find(string name) => Names.TryGetValue(name, out var symbol) ? symbol : parent?.Find(name);

        public IReadOnlyList<NameSymbol>? FindMethods(string name) => Holding(name)?.Methods[name];

        /// <summary>The nearest scope whose methods have the name, which a call of it finds.</summary>
        public Scope? Holding(string name) => Methods.ContainsKey(name) ? this : parent?.Holding(name);

        /// <summary>Whether it holds the members of a type, which a method of the type calls through its receiver.</summary>
        public bool HoldsMembers { get; init; }

        /// <summary>
        /// The names this scope and those around it hold, innermost first, values then methods, a group of several a name
        /// per symbol: the first of a name is the one a name written in the scope finds.
        /// </summary>
        public IEnumerable<VisibleName> Visible() =>
            Names.Select(name => new VisibleName(name.Key, name.Value))
                .Concat(Methods.SelectMany(group => group.Value.Select(symbol => new VisibleName(group.Key, symbol))))
                .Concat(parent?.Visible() ?? []);
    }
}

/// <summary>
/// What the bind of a program found (<see cref="LanguageFrontend.Bind"/>): the symbol each name it bound refers to and
/// the symbol each declaration introduces, by node, its errors, and the type of each value expression. Two tables are not
/// the bind's, but the preparation's, which the finalization reads: the instance each closed generic body was closed under,
/// which the specializer records (<see cref="InstanceOf"/>), and the ref methods the preparation lowers
/// (<see cref="RefMethods"/>).
/// </summary>
public sealed class NameBinding
{
    private readonly ProgramSyntax program;
    private readonly IReadOnlyDictionary<Syntax, NameSymbol> references;
    private readonly IReadOnlyDictionary<object, NameSymbol> declared;
    private readonly IReadOnlyDictionary<FunctionSyntax, ReceiverSymbol> receivers;
    private readonly IReadOnlyDictionary<Syntax, ReceiverSymbol> onReceiver;
    private readonly IReadOnlyDictionary<Syntax, IReadOnlyList<NameSymbol>> candidates;
    private readonly IReadOnlyDictionary<Syntax, NameBinder.Scope> scopes;
    private readonly Func<SourceFile, NameBinder.Scope> topLevelOf;
    private readonly Lock types = new();
    private readonly NameBinding? root;
    private readonly IReadOnlyDictionary<NameSymbol, ResolvedType> substitution = new Dictionary<NameSymbol, ResolvedType>();
    private BoundTypes? boundTypes;

    /// <param name="topLevelOf">The scope the top-level names of a file are found from, as the bind finds them.</param>
    internal NameBinding(
        ProgramSyntax program,
        IReadOnlyDictionary<Syntax, NameSymbol> references,
        IReadOnlyDictionary<object, NameSymbol> declared,
        IReadOnlyDictionary<FunctionSyntax, ReceiverSymbol> receivers,
        IReadOnlyDictionary<Syntax, ReceiverSymbol> onReceiver,
        IReadOnlyDictionary<Syntax, IReadOnlyList<NameSymbol>> candidates,
        IReadOnlyDictionary<Syntax, NameBinder.Scope> scopes,
        Func<SourceFile, NameBinder.Scope> topLevelOf)
    {
        this.program = program;
        this.references = references;
        this.declared = declared;
        this.receivers = receivers;
        this.onReceiver = onReceiver;
        this.candidates = candidates;
        this.scopes = scopes;
        this.topLevelOf = topLevelOf;
        held = new Lazy<HashSet<Syntax>>(() => new HashSet<Syntax>(LinkedNodes.Of(program).Concat(LinkedNodes.NamesOf(program)), ReferenceEqualityComparer.Instance));
    }

    // The bind of the program under a substitution: its tables and its lock are the bind's own.
    private NameBinding(NameBinding root, IReadOnlyDictionary<NameSymbol, ResolvedType> substitution)
        : this(root.program, root.references, root.declared, root.receivers, root.onReceiver, root.candidates, root.scopes, root.topLevelOf)
    {
        this.root = root;
        this.substitution = substitution;
        types = root.types;
        RenamedLocals = root.RenamedLocals;
        Misdeclared = root.Misdeclared;
        ParametersBoundLater = root.ParametersBoundLater;
        Entries = root.Entries;
        TargetConstants = root.TargetConstants;
        TargetValues = root.TargetValues;
        Errors = root.Errors;
        HasInvalidCallShape = root.HasInvalidCallShape;
        Target = root.Target;
        ScalarFields = root.ScalarFields;
        CallErrors = root.CallErrors;
        MemberErrors = root.MemberErrors;
        TypeNames = root.TypeNames;
        Spell = root.Spell;
        Unaliased = root.Unaliased;
        ConstraintError = root.ConstraintError;
    }

    /// <summary>
    /// The same bind in which each symbol of the substitution stands for its type, as clang retypes an instantiated body
    /// with the same Sema: a type parameter (a function's, a <c>const</c> one, or a method's type's) stands for its
    /// argument wherever a type names it, and an interface-typed parameter, the implicit type parameter by which the
    /// language specializes its function (<c>StaticInterfaceLowerer</c>), holds a value of its argument. Its
    /// <see cref="TypeOf(ExpressionSyntax)"/>, <see cref="MemberOf"/>, <see cref="TypeArgumentsOf(Syntax, Syntax)"/>,
    /// <see cref="ImplementationsOf"/> and the rest are the bind's own read so; what does not depend on the substitution,
    /// the symbols, the scopes and the whole program's tables, is the bind's, found once. It is always the bind's own
    /// under this substitution alone, since the type arguments of a call made under another are already in its terms.
    /// </summary>
    public NameBinding Under(IReadOnlyDictionary<NameSymbol, ResolvedType> substitution) => new(root ?? this, substitution);

    /// <summary>
    /// The types this bind's substitution (<see cref="Under"/>) gives a generic declaration's type parameters, in their
    /// order (<see cref="TypeParametersOf"/>), as a call's type arguments are given (<see cref="TypeArgumentsOf(Syntax, Syntax)"/>):
    /// those the specializer closed the declaration with, under the instance it recorded for the closed declaration
    /// (<see cref="InstanceOf"/>). Null where it gives one of them none.
    /// </summary>
    public IReadOnlyList<ResolvedType>? TypeArgumentsUnder(Syntax generic) =>
        TypeParametersOf(generic).All(substitution.ContainsKey) ? TypeParametersOf(generic).Select(parameter => substitution[parameter]).ToList() : null;

    /// <summary>
    /// What the node names, or the symbol it declares; null for a node that does neither, or whose name the bind leaves
    /// to a later stage, such as a member reached through a value, which takes the value's type.
    /// </summary>
    public NameSymbol? SymbolOf(Syntax node) => references.GetValueOrDefault(node) ?? declared.GetValueOrDefault(node);

    /// <summary>
    /// The locals, parameters and designations the lowered program names apart from the names their authors gave them,
    /// each with its entry among the program's declarations, whose lowered name is <see cref="StaticMemberName.OfHidingLocal"/>:
    /// each local whose declaration reads, by its own name, a variable it hides (#2995), and each one named like an enum
    /// of the program (#2251).
    /// </summary>
    internal IReadOnlyDictionary<NameSymbol, DeclarationSymbol> RenamedLocals { get; init; } = new Dictionary<NameSymbol, DeclarationSymbol>();

    /// <summary>
    /// The functions and interface members whose parameter list declares a name twice, an error of the bind (RS1015):
    /// a call's arguments bind to a list by name, so nothing binds a call's arguments to one of them.
    /// </summary>
    internal IReadOnlySet<Syntax> Misdeclared { get; init; } = new HashSet<Syntax>();

    /// <summary>The parameters whose argument a later stage binds (<see cref="WholeProgram.ParametersBoundLater"/>).</summary>
    internal IReadOnlySet<ParameterSyntax> ParametersBoundLater { get; init; } = new HashSet<ParameterSyntax>();

    /// <summary>
    /// The member a node reaches through a value, which the walk leaves to the value's type: the field of <c>p.x</c> or
    /// <c>items[i].x</c>, and the method of a call on a value (<c>a.M()</c>, <c>items[i].M()</c>) or of a call the walk
    /// names no function for because several share its name, by its first argument (<c>Move(actor, 3)</c>) or the
    /// implicit receiver. A field is looked up after the walk, as
    /// Roslyn's member lookup is, in the declaration of the type the rule gives the value
    /// (<see cref="TypeOf(ExpressionSyntax)"/>); a method is the symbol of the declarations the call names on every target
    /// (<see cref="FunctionOf(Syntax)"/>), when each names one and they are one symbol. Null where it names no one member. Class
    /// lowering reads <see cref="SymbolOf"/>, never this.
    /// </summary>
    public NameSymbol? MemberOf(Syntax node) => Types(bound => bound.MemberOf(node));

    /// <summary>
    /// The functions a call names, as Roslyn's <c>IInvocationOperation.TargetMethod</c>: among the declarations it may
    /// name, those of the symbol the walk names, or else those of the group it found that take no receiver with the
    /// members of the first tier that holds one in the lookup through the value it passes first (<see cref="MemberOf"/>),
    /// or the whole group on the implicit receiver, the one its arguments apply to by the one rule, on each target: a
    /// build keeps the declarations naming no target and those of its own, in every tier, so a call to <c>[target]</c>
    /// variants names one per target.
    /// Its one candidate is a target's choice even when the arguments do not apply to it; of several, those that take
    /// every argument as it is beat those that convert one, and on a tie one that is not generic beats the templates of
    /// its kind (both taking a receiver, or neither). Any other tie, or none applying, leaves a target none. Each
    /// declaration (a function, or an interface's member) once; empty where no target names one.
    /// </summary>
    public IReadOnlyList<Syntax> FunctionOf(Syntax call) =>
        GeneratedCallOf(call) is { } generated ? [generated.Declaration] : Types(bound => bound.FunctionOf(call));

    /// <summary>
    /// The declaration a call names in a build for <paramref name="target"/>, among those <see cref="FunctionOf(Syntax)"/>
    /// gives: the choice among the candidates that build keeps (<see cref="FunctionSyntax.IsKeptFor"/>); null where it
    /// names none.
    /// </summary>
    public Syntax? FunctionOf(Syntax call, string? target) =>
        GeneratedCallOf(call) is { } generated ? generated.Declaration : Types(bound => bound.FunctionOf(call, target));

    /// <summary>
    /// The target the whole program is built for (<see cref="WholeProgram.Target"/>), whose choice of each call's function a
    /// build reads; null for a build for no target in particular.
    /// </summary>
    internal string? Target { get; init; }

    /// <summary>The types whose non-array fields a later stage stores as a scalar, with that scalar (<see cref="WholeProgram.ScalarFields"/>).</summary>
    internal IReadOnlyDictionary<string, string> ScalarFields { get; init; } = new Dictionary<string, string>();

    /// <summary>Why a declaration a call names does not take it, as Roslyn's <c>MemberAnalysisResult</c>; null where it takes it.</summary>
    internal Refusal? RefusalOf(Syntax call, Syntax declaration) =>
        GeneratedCallOf(call) is not null ? null : Types(bound => bound.RefusalOf(call, declaration));

    /// <summary>
    /// The error of a call whose build for <see cref="Target"/> cannot call what it names, as the bind reports it, read
    /// in this bind's terms, so under a substitution for each instantiation of a generic body: no candidate chosen, or the
    /// one chosen refusing it (type arguments that do not complete or break a constraint, arguments it does not take), or
    /// type arguments written where nothing generic is named. Null where it can call what it names, where the build
    /// reports the failure elsewhere, and for a call the bind does not judge, such as one passing an interface value.
    /// </summary>
    internal Diagnostic? ErrorOf(Syntax call) => CallErrors?.Invoke(this, call);

    // The bind's reporter of a call's error (NameBinder.ErrorOf).
    internal Func<NameBinding, Syntax, Diagnostic?>? CallErrors { get; init; }

    /// <summary>
    /// The errors of the members written after a value in a declaration of the bound program, such as a generic's, read in
    /// this bind's terms, so under the substitution of one instantiation: a member whose value's type is a type parameter's,
    /// or a type over one, that the argument does not declare as a field, at the member access, as the bind reports a
    /// member a type does not declare. Empty where the bind is no whole program's.
    /// </summary>
    internal IReadOnlyList<Diagnostic> MemberErrorsIn(FunctionSyntax declaration) => MemberErrors?.Invoke(root ?? this, this, declaration) ?? [];

    // The bind's judge of the members of a declaration under a binding (NameBinder.MemberErrorsOf).
    internal Func<NameBinding, NameBinding, FunctionSyntax, IReadOnlyList<Diagnostic>>? MemberErrors { get; init; }

    /// <summary>The failure <see cref="ErrorOf"/> reports, as data (<see cref="BoundTypes.ErrorOf"/>).</summary>
    internal OverloadFailure? FailureToCall(Syntax call) => Types(bound => bound.ErrorOf(call, Target));

    /// <summary>
    /// Whether a call written through a value names no member of the value's type in a build for <see cref="Target"/>
    /// (<see cref="BoundTypes.NamesNoMember"/>): the type is known and closed, and its lookup gives no candidate of the
    /// call's name.
    /// </summary>
    internal bool NamesNoMember(Syntax call) => Types(bound => bound.NamesNoMember(call, Target));

    // The program's types by lowered name, as the bind declares them (NameBinder.TopLevel), which LoweredTypes reads.
    internal IReadOnlyDictionary<string, NameSymbol> TypeNames { get; init; } = new Dictionary<string, NameSymbol>();

    /// <summary>A type as its author writes it, though composition renamed it: by the alias it is written through, else by its name and each argument so.</summary>
    internal Func<ResolvedType, string> Spell { get; init; } = type => type.Name;

    /// <summary>A type as the bind's call messages spell it: by its name and each argument so, through its aliases.</summary>
    internal Func<ResolvedType, string> Unaliased { get; init; } = type => type.Name;

    /// <summary>Formats a broken generic constraint refusal on a text sink's <c>Value</c> method through the binder's own constraint formatter.</summary>
    internal Func<NameBinding, AggregateSyntax, Refusal, string> ConstraintError { get; init; } = (_, _, _) => string.Empty;

    /// <summary>
    /// Why a build for <paramref name="target"/> (null for none in particular) chooses no function for a call
    /// (<see cref="FunctionOf(Syntax, string)"/>); null where it chooses one, and for a call that depends on a type
    /// parameter or passes a value of a type the bind does not know.
    /// </summary>
    internal OverloadFailure? FailureOf(Syntax call, string? target) => Types(bound => bound.FailureOf(call, target));

    /// <summary>Whether a call's candidate is called on a receiver: a struct's instance method, a receiver function or an interface's member.</summary>
    internal bool TakesReceiver(Syntax candidate) => Types(bound => bound.TakesReceiver(candidate));

    /// <summary>
    /// Whether a failure's candidates hold one declaration twice as the build counts declarations, which it reports where
    /// they are declared: a name declared twice, a receiver's type read through its aliases, or bodies a type takes for one
    /// member from two interfaces.
    /// </summary>
    internal bool HoldsDeclarationTwice(OverloadFailure failure) => Types(bound => bound.HoldsDeclarationTwice(failure));

    /// <summary>
    /// The type arguments of a declaration a call names (<see cref="FunctionOf(Syntax)"/>), as Roslyn's
    /// <c>IInvocationOperation.TargetMethod.TypeArguments</c>: one per type parameter of the declaration, in its order
    /// (<see cref="TypeParametersOf"/>), as written or inferred from the types of its arguments, in the terms of the code
    /// the call is written in, so a value of the caller's type parameter <c>T</c> gives <c>T</c>. Empty for a declaration
    /// that is not generic; null where the call does not name it or the bind cannot complete them (an argument whose type
    /// is known only once a generic is specialized, such as a member through a value of a type parameter).
    /// </summary>
    public IReadOnlyList<ResolvedType>? TypeArgumentsOf(Syntax call, Syntax declaration) =>
        GeneratedCallOf(call) is { } generated
            ? ReferenceEquals(generated.Declaration, declaration)
                ? substitution.Count == 0
                    ? generated.TypeArguments
                    : generated.TypeArguments.Select(argument => argument.Substitute(substitution)).ToList()
                : null
            : Types(bound => bound.TypeArgumentsOf(call, declaration));

    /// <summary>Resolves the <c>Value</c> instance method of <paramref name="sink"/> that accepts <paramref name="hole"/>.</summary>
    internal TextSinkValueMatch MatchTextSinkValue(AggregateSyntax sink, ExpressionSyntax hole) =>
        Types(bound => bound.MatchTextSinkValue(sink, Original(hole) as ExpressionSyntax ?? hole, Target));

    /// <summary>Whether <paramref name="declaration"/> is a <c>Value</c> instance method of a <c>[text_sink]</c> type.</summary>
    internal bool IsTextSinkValueOverload(Syntax declaration) => Types(bound => bound.IsTextSinkValueOverload(declaration));

    /// <summary>
    /// The parameter of a declaration the call names that one of its arguments, as the call writes it, goes to, as Roslyn's
    /// <c>IArgumentOperation.Parameter</c>: the one the bind bound it to when it chose the call's function, a receiver
    /// function's <c>this</c> taking the receiver it passes. Null where the call does not name the declaration, its
    /// arguments do not bind to it, or none of its parameters takes the argument.
    /// </summary>
    public ParameterSyntax? ParameterOf(Syntax call, Syntax declaration, ExpressionSyntax argument) => Types(bound => bound.ParameterOf(call, declaration, argument));

    /// <summary>
    /// The value a call passes as the receiver of a declaration it names that takes one with no <c>this</c> parameter (a
    /// type's instance method, an interface's member), as Roslyn's <c>IInvocationOperation.Instance</c>: a value it writes
    /// or its implicit receiver (<see cref="ImplicitReceiverOf"/>). Null where the call does not
    /// name the declaration, its values do not bind to it, or it takes no such receiver; a receiver function's
    /// <c>this</c> takes its receiver as a parameter (<see cref="ParameterOf"/>).
    /// </summary>
    public ExpressionSyntax? ReceiverValueOf(Syntax call, Syntax declaration) => Types(bound => bound.ReceiverValueOf(call, declaration));

    /// <summary>
    /// The receiver a call on the implicit receiver passes (<see cref="IsOnReceiver"/>), as Roslyn's implicit <c>this</c>
    /// operation: a value of the bind's own that the call does not write, one per call under every substitution, which
    /// <see cref="ParameterOf"/> and <see cref="ReceiverValueOf"/> answer for. Null for any other call.
    /// </summary>
    public ExpressionSyntax? ImplicitReceiverOf(Syntax call) => Types(bound => bound.ImplicitReceiverOf(call));

    /// <summary>
    /// The functions a call may name when it names none of several that share its name, as Roslyn's
    /// <c>CandidateSymbols</c>: the group its name finds, such as two receiver functions of one name for two types, or a
    /// function and a struct's instance method. Empty for any other node.
    /// </summary>
    public IReadOnlyList<NameSymbol> CandidatesOf(Syntax call) => candidates.GetValueOrDefault(call) ?? [];

    /// <summary>
    /// The names a name written at <paramref name="position"/> of the document may name, as Roslyn's
    /// <c>LookupSymbols(position)</c>: those of the innermost scope whose node holds the position and of the scopes around
    /// it, innermost first, so the first of a name is the one a name written there finds, and a group of functions a name
    /// per symbol. A local is visible from its declaration on. Where no node holds a scope of its own, such as a top-level
    /// function's signature, a global or the space between declarations, the scope is the one the file's top-level
    /// declarations are bound in: in a program with namespaces, the file's namespace and what it opens.
    /// </summary>
    public IReadOnlyList<VisibleName> NamesAt(SourceFile document, int position)
    {
        var scope = program.NodesAt(document, position).Select(scopes.GetValueOrDefault).LastOrDefault(found => found is not null) ?? topLevelOf(document);
        return scope.Visible().Where(name => name.Symbol is not (LocalSymbol or DesignationSymbol)
            || name.Symbol.Declarations.All(declaration => declaration.Name.Document != document || declaration.Name.Start < position)).ToList();
    }

    /// <summary>
    /// The members a member access on <paramref name="target"/> may name, as Roslyn's <c>LookupSymbols</c> in a
    /// container: the constants, const arrays, static fields and static methods of a type it names, the members of an
    /// enum it names, or else what a value of its type reaches (<see cref="MemberOf"/>), in the order that lookup reads
    /// them, each name once.
    /// </summary>
    public IReadOnlyList<VisibleName> MembersOf(ExpressionSyntax target) => Types(bound => bound.MembersOf(target));

    /// <summary>Every symbol the program declares or names, members reached through a value included.</summary>
    public IEnumerable<NameSymbol> Symbols => declared.Values.Concat(References.Select(reference => reference.Value)).Distinct();

    /// <summary>
    /// The symbol of the constant <paramref name="entry"/> the target declares with no owner, one of those the program was
    /// bound with, such as <c>__rs_screen_levels</c>; null where the program never names it.
    /// </summary>
    public NameSymbol? TargetConstant(DeclarationSymbol entry) =>
        References.Select(reference => reference.Value).FirstOrDefault(symbol => symbol is TopLevelSymbol { Entry: { } named } && named == entry);

    /// <summary>
    /// The lowered declaration name (<c>Type::field</c>, with namespace coinage applied) of a static field symbol,
    /// or null for any other symbol.
    /// </summary>
    public string? LoweredStaticFieldName(NameSymbol symbol) =>
        symbol is StaticValueSymbol { Entry.Kind: DeclarationKind.StaticField } field ? field.Entry.Lowered : null;

    /// <summary>
    /// Every node that names a symbol, with it: those the walk binds, in the order it met them, then the members reached
    /// through a value (<see cref="MemberOf"/>). The parser reads the target of <c>x += 1</c> twice, so that target is two
    /// nodes at one place.
    /// </summary>
    public IEnumerable<KeyValuePair<Syntax, NameSymbol>> References => references.Concat(Types(bound => bound.Members()));

    /// <summary>A call has missing, extra, misplaced or incorrectly passed arguments, independent of their types.</summary>
    public bool HasInvalidCallShape { get; internal set; }

    public IReadOnlyList<Diagnostic> Errors { get; internal set; } = [];

    /// <summary>
    /// The type of a value expression of the bound program, as the pipeline's one rule gives it, reading each name as the
    /// symbol the bind gave it, with the program's type aliases resolved: the receiver of <c>x.M()</c>, of
    /// <c>items[i].M()</c> or of an unfinished <c>x.</c>, and each part of a member path. Null for an expression the rule
    /// gives no type, such as a name of a type or of an array, a member of a value of a type parameter, a call the bind
    /// does not name or a generic call whose type arguments give its result no one type. An expression a lowering rebuilt
    /// has the type of the first along it and the nodes it was rebuilt from (Syntax.RebuiltFrom) that the rule gives one.
    /// </summary>
    public ResolvedType? TypeOf(ExpressionSyntax expression) => Types(bound => bound.TypeOf(expression) ?? (Original(expression) is ExpressionSyntax original ? bound.TypeOf(original) : null));

    // The node of the bound program a lowered node stands for (BoundNodeOf), when it is another node.
    private Syntax? Original(Syntax node) => BoundNodeOf(node) is { } original && !ReferenceEquals(original, node) ? original : null;

    /// <summary>
    /// The type a type as written denotes, its aliases followed: a receiver function's <c>this</c> type has the symbol of
    /// the type of a receiver it applies to.
    /// </summary>
    public ResolvedType TypeOf(TypeSyntax type) => Types(bound => bound.TypeOf(type));

    /// <summary>
    /// The type parameters of a generic declaration in source order. A method inherits the
    /// parameters of its enclosing struct before its own parameters.
    /// </summary>
    public IReadOnlyList<NameSymbol> TypeParametersOf(Syntax generic) => Types(bound => bound.TypeParametersOf(generic));

    /// <summary>
    /// Whether a type argument breaks its type parameter (<see cref="BoundTypes.Breaks"/>), with the constraints a type
    /// does not meet.
    /// </summary>
    internal (bool Breaks, IReadOnlyList<InterfaceSyntax>? Unmet) Breaks(TypeParameterSyntax parameter, ResolvedType argument) =>
        Types(bound => (bound.Breaks(parameter, argument, out var unmet), unmet));

    /// <summary>Whether a type argument is a constant type parameter (<see cref="BoundTypes.IsConstParameter"/>).</summary>
    internal bool IsConstParameter(ResolvedType argument) => Types(bound => bound.IsConstParameter(argument));

    /// <summary>The declaration of a type parameter's symbol in its generic's list; null for any other symbol.</summary>
    public TypeParameterSyntax? TypeParameterOf(NameSymbol symbol) => symbol switch
    {
        TypeSymbol type => type.Parameter,
        LocalSymbol local => local.Parameter,
        _ => null,
    };

    /// <summary>
    /// The methods a call through a value of the type names by that name, as the lookup <see cref="FunctionOf(Syntax)"/> reads
    /// them, among the declarations <paramref name="counts"/> keeps: those of the first tier that names it, the type's own
    /// method before the body it takes from an interface it conforms to (#3023), a receiver function over a type parameter
    /// whose constraints the type meets beside the type's own receiver functions, several where one tier gives several;
    /// empty where it names none.
    /// </summary>
    public IReadOnlyList<NameSymbol> MethodsNamed(NameSymbol type, string name, Func<Syntax, bool> counts) =>
        Types(bound => bound.MethodsNamed(type, name, counts));

    /// <summary>
    /// The functions a call through a value runs in a build for <paramref name="target"/>, as Roslyn's
    /// <c>FindImplementationForInterfaceMember</c> beside the lookup: on a value of a union whose lookup reaches its
    /// interfaces' method, the function the call names for that target (<see cref="FunctionOf(Syntax, string)"/>) with its
    /// receiver of each case's type, a case of a closed generic union being its argument's type; otherwise the symbol of
    /// the function it names there. Each comes with the type arguments the call takes it with (<see cref="TypeArgumentsOf(Syntax, Syntax)"/>
    /// for the function it names, a generic struct's for a case that is its instance), null where they do not complete, so
    /// one function two cases run with different type arguments is two. Each declaration is the selected overload of its
    /// symbol. Empty where it names none or, with <paramref name="closedOnly"/>, where specialization can change the
    /// choice because the call takes a type parameter, an interface value or a value of unknown type.
    /// </summary>
    public IReadOnlyList<(NameSymbol Function, Syntax Declaration, IReadOnlyList<ResolvedType>? TypeArguments)> ImplementationsOf(Syntax call, string target, bool closedOnly = false) =>
        Types(bound => bound.ImplementationsOf(call, target, closedOnly));

    /// <summary>
    /// The type a struct, union, enum or interface declaration declares, each of its own type parameters standing
    /// for itself, as the code inside it names its receiver.
    /// </summary>
    public ResolvedType TypeDeclaredBy(Syntax declaration) => Types(bound => bound.DeclaredBy(declaration));

    /// <summary>
    /// The type a field of that name has through a value of the target type, as a member access reads it; null when the
    /// type declares no such field.
    /// </summary>
    internal ResolvedType? TypeOfField(ResolvedType target, string field) => Types(bound => bound.TypeOfField(target, field));

    /// <summary>The type a name has as a value, as its symbol's declaration gives it, such as an assignment's target.</summary>
    internal ResolvedType? TypeOfName(Syntax name) => Types(bound => bound.TypeOfName(name));

    /// <summary>The type of a member access's target when that type declares no field of the member's name; null otherwise.</summary>
    internal FieldlessType? TypeLackingField(MemberAccessSyntax access) => Types(bound => bound.TypeLackingField(access));

    // The language server asks from several tasks, and the types are found on the first question and kept; a bind under a
    // substitution shares the bind's lock, since it shares the whole program's types the bind finds.
    private T Types<T>(Func<BoundTypes, T> question)
    {
        lock (types)
        {
            boundTypes ??= root is null ? new BoundTypes(program, this) : root.Types(bound => bound.Under(this, substitution));
            return question(boundTypes);
        }
    }

    /// <summary>
    /// The value of a constant expression, as the pipeline's one evaluator gives it over the bind's symbols: an
    /// <see cref="int"/> for an integer, a <see cref="bool"/> for a value of type <c>bool</c>, a <see cref="string"/> for a
    /// string; null for an expression with no constant value.
    /// </summary>
    public object? ValueOf(ExpressionSyntax expression) => ConstantOf(expression) switch
    {
        { Number: { } flag } value when value.Type == ConstantValue.BoolType || TypeOf(expression)?.Name == ConstantValue.BoolType => flag != 0,
        { Value: var value } => value,
        null => null,
    };

    /// <summary>
    /// The value of a constant expression, as the pipeline's one evaluator gives it over the bind's symbols, with its
    /// type (<see cref="LanguageFrontend.ConstantValue"/>); null for an expression with no constant value.
    /// </summary>
    internal ConstantValue? ConstantOf(ExpressionSyntax expression) => ConstantEvaluator.ValueOf(expression, Names);

    /// <summary>
    /// The bind's leaves of a constant expression, for the evaluator and for a fold of a program not yet folded, such as
    /// an expansion's (<see cref="ConstantFolder.FoldConstants"/>): a node of the bound program or of one lowered from it.
    /// </summary>
    internal ConstantNames Names => names ??= new BoundNames(this);

    private ConstantNames? names;

    // The bind's names, each read under the lock its types are found under (Types).
    private sealed class BoundNames(NameBinding binding) : ConstantNames
    {
        public override ConstantValue? ConstantOf(Syntax name) => Read(names => names.ConstantOf(name));

        public override bool IsConstant(Syntax name) => Read(names => names.IsConstant(name));

        public override ConstantValue? EnumMemberOf(MemberAccessSyntax member) => Read(names => names.EnumMemberOf(member));

        public override ConstantValue? ElementOf(IndexExpressionSyntax element, int index) => Read(names => names.ElementOf(element, index));

        public override int? SizeOf(SizeOfSyntax size) => Read(names => names.SizeOf(size));

        public override IReadOnlyDictionary<string, int>? FieldOffsetsOf(OffsetOfSyntax offset) => Read(names => names.FieldOffsetsOf(offset));

        public override int? CountOf(CountOfSyntax countOf) => Read(names => names.CountOf(countOf));

        public override StaticMethodSpellings? Spellings => Read(names => names.Spellings);

        private T Read<T>(Func<LoweredNames, T> question) => binding.Types(bound => question(new LoweredNames(binding, bound)));
    }

    // The bind's names, read for an expression of the bound program or of one lowered from it: a name or an element the
    // bind gives no answer for is read as the node of the bound program it stands for (BoundNodeOf), such as a type's
    // constant the lowering of aggregates writes by its lowered name. A sizeof and an offsetof are read as that node alone,
    // whose type is the one their author wrote: a lowering names the type anew, and the link is what it must keep
    // (LinkedNodes).
    private sealed class LoweredNames(NameBinding binding, BoundTypes bound) : ConstantNames
    {
        public override ConstantValue? ConstantOf(Syntax name) => First(name, bound.ConstantOf);

        public override bool IsConstant(Syntax name) => First<bool?>(name, node => bound.IsConstant(node) ? true : null) == true;

        public override ConstantValue? EnumMemberOf(MemberAccessSyntax member) =>
            First(member, node => node is MemberAccessSyntax access ? bound.EnumMemberOf(access) : null);

        public override ConstantValue? ElementOf(IndexExpressionSyntax element, int index) =>
            First(element, node => node is IndexExpressionSyntax read ? bound.ElementOf(read, index) : null);

        public override int? SizeOf(SizeOfSyntax size) => binding.BoundNodeOf(size) is SizeOfSyntax written ? bound.SizeOf(written) : null;

        public override IReadOnlyDictionary<string, int>? FieldOffsetsOf(OffsetOfSyntax offset) =>
            binding.BoundNodeOf(offset) is OffsetOfSyntax written ? bound.FieldOffsetsOf(written) : null;

        public override int? CountOf(CountOfSyntax countOf) =>
            binding.BoundNodeOf(countOf) is CountOfSyntax written ? bound.CountOf(written) : bound.CountOf(countOf);

        public override StaticMethodSpellings? Spellings => bound.Spellings;

        private T? First<T>(Syntax node, Func<Syntax, T?> read) =>
            read(node) is { } found ? found : binding.Original(node) is { } original ? read(original) : default;
    }

    /// <summary>
    /// The bytes a value of a type takes and the offset of each of its fields, as <c>sizeof</c> and <c>offsetof</c> give
    /// them: for a type no node writes, such as the one a generic body's <c>sizeof(T)</c> names once it is closed.
    /// </summary>
    internal int? BytesOf(ResolvedType type) => Types(bound => bound.BytesOf(type));

    /// <inheritdoc cref="BytesOf"/>
    internal IReadOnlyDictionary<string, int>? OffsetsOf(ResolvedType type) => Types(bound => bound.OffsetsOf(type));

    /// <summary>The length of the array a name or a member path names, as <c>countof</c> gives it; null when the bind cannot tell.</summary>
    public int? LengthOf(ExpressionSyntax array) => Types(bound => bound.LengthOf(array));

    /// <summary>The declared length of an array parameter; null for a non-array parameter or when the bind cannot tell.</summary>
    public int? LengthOf(ParameterSyntax parameter) => Types(bound => bound.DeclaredLengthOf(parameter));

    /// <summary>The declaration of the array a name or a member path names, which is no value; null for a name of no array.</summary>
    public Syntax? ArrayOf(Syntax name) => Types(bound => bound.ArrayOf(name));

    /// <summary>The type an expression has as a call argument or text-sink hole, including a fixed-size array (<c>T[N]</c>).</summary>
    internal ResolvedType? ArgumentTypeOf(ExpressionSyntax expression) => Types(bound => bound.ArgumentTypeOf(expression));

    /// <summary>The type a parameter declares, including a fixed-size array (<c>T[N]</c>).</summary>
    internal ResolvedType ParameterTypeOf(ParameterSyntax parameter) => Types(bound => bound.ParameterType(parameter));

    /// <summary>The value of a member of an enum, by the language's numbering of its enum's members; null when it has none.</summary>
    public int? ValueOf(EnumMemberSyntax member) =>
        SymbolOf(member) is EnumMemberSymbol symbol ? Types(bound => bound.ValueOf(symbol)) : null;

    /// <summary>Every wide enum mapped to its storage type (<c>u16</c> or <c>i16</c>), rejecting unstorable enums.</summary>
    internal IReadOnlyDictionary<string, string> WideEnums() => Types(bound => bound.WideEnums());

    /// <summary>The storage type of a wide enum (<c>u16</c> or <c>i16</c>) by name; null for a byte enum or non-enum.</summary>
    internal string? WideStorageOf(string name) => Types(bound => bound.WideStorageOf(name));

    /// <summary>The type of an enum's members (its storage type when wide, else the enum itself); null for a non-enum.</summary>
    internal string? EnumMemberTypeOf(string name) => Types(bound => bound.EnumMemberTypeOf(name));

    /// <summary>The integer type that stores an enum (<c>u8</c>, <c>u16</c>, or <c>i16</c>); null for a non-enum.</summary>
    public string? EnumStorageOf(string name) => Types(bound => bound.EnumStorageOf(name));

    /// <summary>The program it binds, which <see cref="AggregateLowerer.LowerAggregates"/> lowers.</summary>
    internal ProgramSyntax Program => program;

    /// <summary>
    /// The node of the bound program a call, qualified call, function, <c>countof</c>, <c>sizeof</c>, <c>offsetof</c>,
    /// element, name or member access of a lowered program stands for, as Roslyn's lowered <c>BoundCall</c> keeps the syntax of its invocation: the first along the node
    /// and the nodes it was rebuilt from (<see cref="Syntax.RebuiltFrom"/>) that the program holds, so the node itself for
    /// one of its own. It may be of another kind than the node asked about: the call that reads a const array's element
    /// stands for the element written. Null for a node no rebuild links to the bound program, such as one a pass generates.
    /// </summary>
    public Syntax? BoundNodeOf(Syntax node)
    {
        var owner = root ?? this;
        var held = owner.held.Value;
        var generated = owner.generatedCalls;
        return node.AndRebuiltFrom().FirstOrDefault(each => held.Contains(each) || (generated is not null && generated.ContainsKey(each)));
    }

    /// <summary>Records the bound target declaration and inferred type arguments of a compiler-generated call (<see cref="TextSinkLowerer"/>).</summary>
    internal void BindGeneratedCall(Syntax call, FunctionSyntax declaration, IReadOnlyList<ResolvedType> typeArguments) =>
        ((root ?? this).generatedCalls ??= new Dictionary<Syntax, (FunctionSyntax, IReadOnlyList<ResolvedType>)>(ReferenceEqualityComparer.Instance))[call] = (declaration, typeArguments);

    /// <summary>The bound target declaration and type arguments of a compiler-generated call, walking its rebuild chain; null for any other node.</summary>
    internal (FunctionSyntax Declaration, IReadOnlyList<ResolvedType> TypeArguments)? GeneratedCallOf(Syntax call)
    {
        var table = (root ?? this).generatedCalls;
        if (table is null)
        {
            return null;
        }

        foreach (var each in call.AndRebuiltFrom())
        {
            if (table.TryGetValue(each, out var found))
            {
                return found;
            }
        }

        return null;
    }

    private Dictionary<Syntax, (FunctionSyntax Declaration, IReadOnlyList<ResolvedType> TypeArguments)>? generatedCalls;

    // The calls, functions, countofs, sizeofs, offsetofs, elements, names and member accesses of the bound program,
    // which BoundNodeOf answers with.
    private readonly Lazy<HashSet<Syntax>> held;

    /// <summary>
    /// The bind under the substitution a generic body was closed with (<see cref="Under"/>), which the specializer judges
    /// that body with, for a node of the closed body or a copy of one, such as the copy inline expansion moves into a caller:
    /// the first along the node and the nodes it was rebuilt from that the specializer recorded. Null for any other node, and
    /// for every node before the program is prepared (<see cref="ILanguageFrontend.PrepareAuthoredProgram"/>).
    /// </summary>
    public NameBinding? InstanceOf(Syntax node)
    {
        var closed = (root ?? this).instances;
        return closed is null ? null : node.AndRebuiltFrom().Select(each => closed.GetValueOrDefault(each)).FirstOrDefault(instance => instance is not null);
    }

    /// <summary>Records that the specializer closed <paramref name="node"/> under <paramref name="instance"/> (<see cref="InstanceOf"/>).</summary>
    internal void Closed(Syntax node, NameBinding instance) =>
        ((root ?? this).instances ??= new Dictionary<Syntax, NameBinding>(ReferenceEqualityComparer.Instance)).TryAdd(node, instance);

    // A side table the specializer fills, on the root bind alone: the instance each node it built while closing a generic
    // body was closed under.
    private Dictionary<Syntax, NameBinding>? instances;

    /// <summary>
    /// The ref methods of the prepared program, each a <c>return ref</c> of the storage it names with the ref calls it names
    /// resolved, which the preparation writes at each call and drops (<see cref="RefReturnLowerer"/>): the finalization
    /// judges each body as a function of its own, where it is written, called or not (#3147). Empty before the program is
    /// prepared.
    /// </summary>
    internal IReadOnlyList<FunctionSyntax> RefMethods { get; private set; } = [];

    /// <summary>Records the ref <paramref name="methods"/> the preparation lowered (<see cref="RefMethods"/>).</summary>
    internal void Lowered(IReadOnlyList<FunctionSyntax> methods) => RefMethods = methods;

    /// <summary>The declaration entries it was bound with, and the members of the program's aggregates.</summary>
    internal (IReadOnlyList<DeclarationSymbol> Symbols, IReadOnlyList<AggregateMember> Members) Entries { get; init; }

    /// <summary>The constants the target declares later, which the lowering names as their owner's.</summary>
    internal IReadOnlyList<DeclarationSymbol> TargetConstants { get; init; } = [];

    /// <summary>The definition of each target constant whose value the pipeline gave the bind, by its symbol.</summary>
    internal IReadOnlyDictionary<NameSymbol, ConstDeclarationSyntax> TargetValues { get; init; } = new Dictionary<NameSymbol, ConstDeclarationSyntax>();

    /// <summary>The receiver of an instance method of a struct.</summary>
    internal ReceiverSymbol ReceiverOf(FunctionSyntax method) => receivers[method];

    /// <summary>
    /// The receiver a bare call names its member through, as Roslyn's bound call holds its implicit
    /// <c>this</c>: one written in a method of a type or a body of an interface, whose name the type's members have (an
    /// instance method, a receiver function written for the type, a body it takes); null for any other call.
    /// </summary>
    internal ReceiverSymbol? ReceiverOfCall(Syntax call) => onReceiver.GetValueOrDefault(call);

    /// <summary>Whether a bare call names a member of its method's type, through the method's receiver.</summary>
    public bool IsOnReceiver(Syntax call) => onReceiver.ContainsKey(call);

    /// <summary>The symbol a declaration that is no node introduces, such as a type parameter of a generic declaration.</summary>
    internal NameSymbol? DeclaredOf(object declaration) => declared.GetValueOrDefault(declaration);
}

/// <summary>A name a lookup finds (<see cref="NameBinding.NamesAt"/>, <see cref="NameBinding.MembersOf"/>) and the symbol it names.</summary>
public sealed record VisibleName(string Name, NameSymbol Symbol);

/// <summary>
/// A type as the bind resolves it, as clang's <c>QualType</c>: built once from what is written and substituted
/// structurally. Its symbol is that of the type it is declared as (a struct's, an enum's, a type's, a union's, an
/// interface's, a type parameter's, never an alias's), null for a built-in type, a constant argument or one that names
/// nothing; a generic struct's symbol is the type, whatever its arguments. Its name is the pipeline's type rule's: an
/// alias's target's, a wide enum's storage type, and a type with arguments spelled from its generic's name and theirs
/// (<c>Box&lt;Bat&gt;</c>), as a type's text is. Two are one type when their symbols are one or, without one, their names
/// are (<see cref="TypeIdentity"/>), and their arguments are one by one, so a type is a key.
/// </summary>
public sealed record ResolvedType(string Name, NameSymbol? Symbol)
{
    /// <summary>
    /// Its type arguments, from the type as written (an alias's from its target's): <c>ActorSlots&lt;Enemy, 4&gt;</c> has
    /// <c>Enemy</c> and <c>4</c>. A constant argument, a literal or a constant the program declares, is its value, with no
    /// symbol, so <c>MaxEnemies</c> declared as <c>4</c> is <c>4</c>; a constant of the target keeps its symbol, its value
    /// being the target's. Empty for a type without them.
    /// </summary>
    public IReadOnlyList<ResolvedType> Arguments { get; init; } = [];

    /// <summary>The name it is written with before its arguments: <c>Box</c>, <c>ptr</c>, <c>byte</c>, a constant argument's.</summary>
    internal string Head { get; init; } = Name;

    /// <summary>The alias it is written through, by the name the program gives it; null for a type written as itself.</summary>
    internal string? Alias { get; init; }

    /// <summary>Whether it is a constant argument, written as a value (<c>Pick&lt;3&gt;</c>) rather than as a type.</summary>
    internal bool IsValue { get; init; }

    /// <summary>Whether it is a fixed-size array type (<c>T[N]</c>), whose <see cref="Arguments"/> are <c>[element, length]</c>.</summary>
    internal bool IsArray { get; init; }

    /// <summary>
    /// The type with each symbol of the substitution standing for its type, as clang substitutes a template's arguments:
    /// <c>Box&lt;T&gt;</c> under <c>{T: Bat}</c> is <c>Box&lt;Bat&gt;</c>.
    /// </summary>
    public ResolvedType Substitute(IReadOnlyDictionary<NameSymbol, ResolvedType> substitution)
    {
        if (Symbol is not null && substitution.TryGetValue(Symbol, out var argument))
        {
            return argument;
        }

        var arguments = Arguments.Select(each => each.Substitute(substitution)).ToList();
        return arguments.SequenceEqual(Arguments, ReferenceEqualityComparer.Instance) ? this
            : IsArray ? Array(arguments[0], arguments[1])
            : Generic(Head, Symbol, arguments);
    }

    /// <summary>The type a generic of that name and symbol is with these arguments, named as the rule spells a type.</summary>
    internal static ResolvedType Generic(string head, NameSymbol? symbol, IReadOnlyList<ResolvedType> arguments) =>
        new($"{head}<{string.Join(",", arguments.Select(argument => argument.Name))}>", symbol) { Arguments = arguments, Head = head };

    /// <summary>The fixed-size array type <c>element[length]</c>, modeled structurally like clang's <c>ConstantArrayType</c>.</summary>
    internal static ResolvedType Array(ResolvedType element, ResolvedType length) =>
        new($"{element.Name}[{length.Name}]", null) { Arguments = [element, length], Head = "[]", IsArray = true };

    public bool Equals(ResolvedType? other) =>
        other is not null && TypeIdentity.Of(this) == TypeIdentity.Of(other) && Arguments.SequenceEqual(other.Arguments);

    public override int GetHashCode() => Arguments.Aggregate(TypeIdentity.Of(this).GetHashCode(), HashCode.Combine);
}

/// <summary>
/// What makes two types one type: the symbol of a type that has one, whatever its type arguments, so an enum is not the
/// integer type that stores it; or else, for one that has none, such as a built-in type, its name as the type rule gives
/// it, aliases followed and type arguments included, so <c>ptr&lt;u8&gt;</c> and <c>ptr&lt;u16&gt;</c> are two (#3089).
/// </summary>
internal readonly record struct TypeIdentity(NameSymbol? Symbol, string? Name)
{
    public static TypeIdentity Of(NameSymbol symbol) => new(symbol, null);

    public static TypeIdentity Of(ResolvedType type) =>
        type.Symbol is { } symbol ? Of(symbol)
        : type.IsArray ? new(null, "[]")
        : new(null, type.Name);
}
