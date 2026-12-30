namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// The plugins' view of the program as its author wrote it (<see cref="SdkPluginProgramView"/>), projected from the
/// language's bind of the merged program, the one the lowering of aggregates reads: each view symbol is a symbol of the
/// bind, named as its author wrote it, with the facts of its declaration for the build's target. It keeps where each
/// span it hands out is written, so a policy reports at a node of the program (<see cref="Locate"/>).
/// </summary>
public sealed class SdkPluginProgramViewBuilder
{
    private readonly ProgramSyntax program;
    private readonly NameBinding binding;
    private readonly string targetId;
    private readonly SdkPluginAuthoredNames names;
    private readonly SdkResourceDeclarationRegistry resources;
    private readonly IReadOnlyDictionary<SourceFile, string> packages;

    // The selector value of each top-level resource handle, by name (SdkResourceSelectorLowering.Handles).
    private readonly IReadOnlyDictionary<string, (string Type, int Index)> handles;
    private readonly Dictionary<object, SdkPluginSymbol?> symbols = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SdkPluginSourceSpan, SourceSpan> spans = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Syntax, SdkPluginSymbol> receivers = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Syntax, Syntax> owners = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Syntax> instanceMethods = new(ReferenceEqualityComparer.Instance);

    // The interface member each body an interface gives belongs to, by the body.
    private readonly Dictionary<FunctionSyntax, InterfaceMethodSyntax> bodies = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Syntax> staticFields = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SdkPluginSymbol, NameSymbol> bound = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SdkPluginSymbol, Syntax> localDeclarations = new(ReferenceEqualityComparer.Instance);

    // The declaration the compiler writes for each resource a statement loads, by its view symbol (StatementResources).
    private readonly Dictionary<SdkPluginSymbol, DeclarationSyntax> statements = new(ReferenceEqualityComparer.Instance);

    // The implicit type parameter of each interface-typed parameter and of each interface body's receiver, by the
    // parameter.
    private readonly Dictionary<SdkPluginSymbol, SdkPluginSymbol> implicitOf = new(ReferenceEqualityComparer.Instance);

    // The bind's type in both directions. Each implicit parameter has its own identity even when several
    // parameters stand for the same interface in the bind.
    private readonly Dictionary<(ResolvedType Type, SdkPluginSymbol? Symbol), SdkPluginTypeReference> references = [];
    private readonly Dictionary<SdkPluginTypeReference, ResolvedType> handed = new(ReferenceEqualityComparer.Instance);

    // Where each node of the program is written, one span however many bodies project it.
    private readonly Dictionary<Syntax, SdkPluginSourceSpan> nodeSpans = new(ReferenceEqualityComparer.Instance);

    // The functions each call node of a projected body enters, each with its type arguments.
    private readonly Dictionary<SdkPluginFlow, IReadOnlyList<Entered>> enters = new(ReferenceEqualityComparer.Instance);

    // The call each call node of a projected body projects.
    private readonly Dictionary<SdkPluginFlow, Syntax> calls = new(ReferenceEqualityComparer.Instance);

    // The runs given, by their function.
    private readonly Dictionary<SdkPluginSymbol, List<RunEntry>> runs = new(ReferenceEqualityComparer.Instance);

    // The parameters whose default values are being projected: a call inside one that leaves out one of them, a default
    // that needs itself, which the language reports after the analyzers run, projects no flow for it, so each one ends.
    private readonly HashSet<ParameterSyntax> defaulting = new(ReferenceEqualityComparer.Instance);

    private static readonly IReadOnlyDictionary<NameSymbol, SdkPluginTypeReference> Itself = new Dictionary<NameSymbol, SdkPluginTypeReference>();

    // What the program's code writes, each call running what the bind chose for it, built when an argument first asks it.
    private FunctionEffects? effects;

    private FunctionEffects Effects => effects ??= LanguageFrontend.BoundEffects(program, binding);

    public SdkPluginProgramViewBuilder(
        ProgramSyntax program,
        NameBinding binding,
        string targetId,
        SdkPluginAuthoredNames names,
        IReadOnlyDictionary<string, IReadOnlyCollection<SourceFile>> libraryDocuments,
        SdkResourceDeclarationRegistry resources)
    {
        this.program = program;
        this.binding = binding;
        this.targetId = targetId;
        this.names = names;
        this.resources = resources;
        handles = SdkResourceSelectorLowering.Handles(program, declaration => SdkResourceBinder.BoundFactory(declaration, binding, resources)?.Contract);
        packages = libraryDocuments.SelectMany(library => library.Value.Select(document => (Document: document, Package: library.Key)))
            .DistinctBy(entry => entry.Document)
            .ToDictionary(entry => entry.Document, entry => entry.Package);
        foreach (var source in program.Aggregates)
        {
            Own(source, source.Fields.Concat<Syntax>(source.StaticFields).Concat(source.Constants).Concat(source.ConstArrays)
                .Concat(source.InstanceMethods).Concat(source.StaticMethods));
            instanceMethods.UnionWith(source.InstanceMethods);
            staticFields.UnionWith(source.StaticFields);
        }

        foreach (var structure in program.Structs)
        {
            Own(structure, structure.Fields);
        }

        foreach (var enumeration in program.Enums)
        {
            Own(enumeration, enumeration.Members);
        }

        foreach (var contract in program.Interfaces)
        {
            Own(contract, contract.Methods);
            foreach (var member in contract.Methods.Where(member => member.Body is not null))
            {
                bodies[member.Body!] = member;
            }
        }

        void Own(Syntax owner, IEnumerable<Syntax> members)
        {
            foreach (var member in members)
            {
                owners[member] = owner;
            }
        }
    }

    public SdkPluginProgramView Build() => new(
        program.Aggregates.Concat<Syntax>(program.Structs).Concat(program.Enums).Concat(program.Unions).Concat(program.Interfaces)
            .Concat(program.Functions).Concat(program.Constants).Concat(program.TopLevelDeclarations)
            .Select(node => binding.SymbolOf(node) is { } symbol ? View(symbol) : null)
            .OfType<SdkPluginSymbol>()
            .Distinct()
            .Concat(StatementResources())
            .ToList(),
        RunsNamed,
        Main,
        (function, typeArguments) => Enter(function, [.. typeArguments], null)!);

    // The run of the program's entry, by the language's rule, of its declarations the one the build's target keeps.
    private SdkPluginRun? Main() =>
        program.Functions.Where(function => function.IsKeptFor(targetId) && LanguageFrontend.IsEntry(function))
            .Select(function => binding.SymbolOf(function) is { } symbol ? View(symbol) : null)
            .OfType<SdkPluginSymbol>().FirstOrDefault() is { } main
            ? Enter(main, [], null)
            : null;

    // The run of a function with these type arguments, the one object for that specialization: none for one whose type
    // arguments grow out of those of a run of the same function on the chain of runs that led to it, which the
    // specializer refuses (RS1304), so every walk of the runs ends. A run found again is the one found first.
    private SdkPluginRun? Enter(SdkPluginSymbol function, IReadOnlyList<SdkPluginTypeReference> given, RunEntry? from)
    {
        if (!runs.TryGetValue(function, out var known))
        {
            runs[function] = known = [];
        }

        if (known.FirstOrDefault(entry => entry.Run.TypeArguments.SequenceEqual(given, ReferenceEqualityComparer.Instance)) is { } found)
        {
            return found.Run;
        }

        var arguments = given.Select(Resolved).ToArray();
        for (var chain = from; chain is not null; chain = chain.From)
        {
            if (chain.Run.Function == function && LanguageFrontend.GrowsFrom(arguments, chain.Arguments))
            {
                return null;
            }
        }

        var entry = new RunEntry(arguments, from);
        entry.Run = new SdkPluginRun(function, given, () => BodyOf(function, given), () => CallsOf(entry));
        known.Add(entry);
        return entry.Run;
    }

    // A function's body under type arguments: its own with none, else the flow the bind gives under the substitution of
    // its type parameters, its interface-typed parameters' included, or of an interface body's receiver.
    private SdkPluginFlow? BodyOf(SdkPluginSymbol function, IReadOnlyList<SdkPluginTypeReference> arguments)
    {
        var (declaration, parameters) = arguments.Count == 0 || !bound.TryGetValue(function, out var symbol) ? (null, [])
            : DeclarationOf(symbol) switch
            {
                FunctionSyntax { IsExtern: false } written => (written, TypeParameterSymbols(written)),
                InterfaceMethodSyntax { Body: { } body } member => (body, binding.TypeParametersOf(member)),
                _ => ((FunctionSyntax?)null, (IReadOnlyList<NameSymbol>)[]),
            };
        if (declaration is null)
        {
            return function.Body;
        }

        var substitution = parameters.Zip(arguments).ToDictionary(pair => pair.First, pair => pair.Second);
        return new FlowWalker(this, declaration, Under(substitution), substitution).Body();
    }

    private NameBinding Under(IReadOnlyDictionary<NameSymbol, SdkPluginTypeReference> substitution) =>
        substitution.Count == 0 ? binding : binding.Under(substitution.ToDictionary(pair => pair.Key, pair => Resolved(pair.Value)));

    // A run's calls, each with the runs it enters, which lead from it.
    private IReadOnlyList<SdkPluginRunCall> CallsOf(RunEntry run) =>
        run.Run.Body is not { } body
            ? []
            : Flows(body).Where(flow => flow.Call is not null)
                .Select(node => new SdkPluginRunCall(node, enters[node]
                    .Select(entered => Enter(entered.Function, entered.TypeArguments, run))
                    .OfType<SdkPluginRun>().ToList()))
                .ToList();

    private static IEnumerable<SdkPluginFlow> Flows(SdkPluginFlow flow) => flow.Children.SelectMany(Flows).Prepend(flow);

    // The type a type reference the view handed out was projected from; any other breaks the contract.
    private ResolvedType Resolved(SdkPluginTypeReference reference) =>
        handed.TryGetValue(reference, out var type)
            ? type
            : throw new SdkPluginContractException("An SDK plugin gave a run type arguments its program view did not give.");

    // The bind's symbols a function's type arguments stand for, in the order of its view's type parameters: its type
    // parameters, then its interface-typed parameters, for each of which the language specializes it (StaticInterfaceLowerer).
    private IReadOnlyList<NameSymbol> TypeParameterSymbols(FunctionSyntax function) =>
    [
        .. binding.TypeParametersOf(function),
        .. function.Parameters.Where(IsInterfaceTyped).Select(parameter => binding.SymbolOf(parameter)
            ?? throw new InternalCompilerError($"The bind declared no symbol for parameter '{parameter.Name}' of '{function.Name}'.")),
    ];

    // A run as the builder keeps it: its type arguments as the bind's types, and the run whose call created it.
    private sealed class RunEntry(IReadOnlyList<ResolvedType> arguments, RunEntry? from)
    {
        public IReadOnlyList<ResolvedType> Arguments { get; } = arguments;

        public RunEntry? From { get; } = from;

        public SdkPluginRun Run { get; set; } = null!;
    }

    // A function a call node enters, with its type arguments as the view hands them out.
    private sealed record Entered(SdkPluginSymbol Function, IReadOnlyList<SdkPluginTypeReference> TypeArguments);

    // The language's lookup through a value of the type, over the members the build's target has: a member a type writes
    // for another target only does not hide the interface body it takes on this one (InterfaceBodies). Each function is
    // entered as a call through a value of the type enters it: the type is what an interface body's receiver, or the type
    // parameter a receiver function over one takes its receiver as, stands for; a function with type parameters no such
    // call fills is entered with none.
    private IReadOnlyList<SdkPluginRun> RunsNamed(SdkPluginSymbol type, string name)
    {
        if (!bound.TryGetValue(type, out var symbol))
        {
            return [];
        }

        var self = Reference(binding.TypeDeclaredBy(DeclarationOf(symbol)));
        return binding.MethodsNamed(symbol, name, member => member is not FunctionSyntax function || function.IsKeptFor(targetId))
            .Select(method => View(method) is { } function ? Enter(function, Through(DeclarationOf(method), self), null) : null)
            .OfType<SdkPluginRun>()
            .ToList();
    }

    // The type arguments a call through a value of the type gives a function its lookup finds.
    private IReadOnlyList<SdkPluginTypeReference> Through(Syntax method, SdkPluginTypeReference self) => method switch
    {
        InterfaceMethodSyntax { Body: not null } member when binding.TypeParametersOf(member) is [_] => [self],
        FunctionSyntax { Parameters: [{ IsReceiver: true, WrittenType: { } written }, ..] } function
            when TypeParameterSymbols(function) is [var parameter] && binding.TypeOf(written).Symbol == parameter => [self],
        _ => [],
    };

    /// <summary>
    /// Where a plugin reports an error at an element of the view, for analyzers and policies alike: an RS1900 diagnostic
    /// added to <paramref name="reported"/>, where the element is written.
    /// </summary>
    public Action<SdkPluginSourceSpan, string> Reporter(List<Diagnostic> reported) =>
        (at, message) => reported.Add(Diagnostics.At(Locate(at), DiagnosticCodes.PluginSourceError, message));

    /// <summary>Where a span the view handed out is written; a span it did not hand out breaks the plugin contract.</summary>
    public SourceSpan Locate(SdkPluginSourceSpan span) =>
        spans.TryGetValue(span, out var location)
            ? location
            : throw new SdkPluginContractException("An SDK plugin policy reported at a span its program view did not give.");

    // The view symbol of a bind symbol: one for each thing declared, a type parameter by its declaration; none for what a
    // plugin reads no facts of (a namespace, an implicit receiver, which a method's parameters give), nor for a function that has no
    // declaration for the build's target, which the build leaves out (TargetProgramSelector.Select).
    /// <summary>The name a symbol of the bind is written with, as the view gives it: null for one it does not give.</summary>
    public string? WrittenName(NameSymbol symbol) => View(symbol)?.Name;

    /// <summary>Calls from outside a library to its functions, before expansion or target selection.</summary>
    public IEnumerable<(SourceSpan Span, SdkPluginSymbol Function)> CallsTo(string library)
    {
        foreach (var (node, symbol) in binding.References)
        {
            if (symbol.Kind is NameSymbolKind.Function or NameSymbolKind.Method &&
                node.Span.Document is { } caller && packages.GetValueOrDefault(caller) != library &&
                symbol.Declarations.Any(d => d.Name.Document is { } file && packages.GetValueOrDefault(file) == library) &&
                View(symbol) is { } target)
                yield return (node.Span, target);
        }
    }

    /// <summary>
    /// The calls of resource functions the program's entry reaches, each with the function the target calls, its resource
    /// and how many arguments it passes, a value it is called through among them.
    /// </summary>
    public IEnumerable<(SourceSpan Span, SdkPluginSymbol Function, string Resource, int Arguments)> ResourceCalls()
    {
        foreach (var flow in LiveCalls())
        {
            if (flow.Call is { Target: { } function } call
                && binding.FunctionOf(calls[flow], targetId) is FunctionSyntax chosen
                && TargetAttributeReader.StringArgument(chosen, "resource") is { } resource)
            {
                yield return (calls[flow].Span, function, resource, call.Arguments.Count);
            }
        }
    }

    // The calls the run from the program's entry reaches, where the constant conditions let it run.
    private IEnumerable<SdkPluginFlow> LiveCalls() =>
        Main() is not { } main ? [] : SdkPluginCallWalk.Walk([main], live: true).Entered
            .SelectMany(run => run.Body is { } body ? Flows(body) : [])
            .Where(flow => flow.IsReachable && calls.ContainsKey(flow));

    private SdkPluginSymbol? View(NameSymbol symbol)
    {
        // A parameter or a local of the language (a type pattern's designation is a copy of its case: no place a store
        // reaches beyond it).
        if (symbol.Kind is NameSymbolKind.Parameter or NameSymbolKind.Local)
        {
            return symbol.Declarations is [{ Node: var node }, ..] && node is ParameterSyntax or DeclarationSyntax or RangeForSyntax ? Of(node) : null;
        }

        if (symbols.TryGetValue(symbol, out var known))
        {
            return known;
        }

        if (symbol.Kind == NameSymbolKind.TypeParameter)
        {
            return Bound(symbol, binding.TypeParameterOf(symbol) is { } parameter
                ? new SdkPluginSymbol(SdkPluginSymbolKind.TypeParameter, parameter.Name, "", () => Facts(parameter.NameSpan))
                : null);
        }

        var kind = symbol.Kind switch
        {
            NameSymbolKind.Type => SdkPluginSymbolKind.Type,
            NameSymbolKind.Function or NameSymbolKind.Method => SdkPluginSymbolKind.Function,
            NameSymbolKind.Field => SdkPluginSymbolKind.Field,
            NameSymbolKind.Constant => SdkPluginSymbolKind.Constant,
            NameSymbolKind.Global => SdkPluginSymbolKind.Global,
            NameSymbolKind.EnumMember => SdkPluginSymbolKind.EnumMember,
            _ => (SdkPluginSymbolKind?)null,
        };
        if (kind is null || symbol.Declarations is not [{ Node: var declaration }, ..]
            || symbol.Declarations.All(each => each.Node is FunctionSyntax function && !function.IsKeptFor(targetId)))
        {
            return symbols[symbol] = null;
        }

        var owner = owners.GetValueOrDefault(declaration) is { } ownerNode && binding.SymbolOf(ownerNode) is { } ownerSymbol ? View(ownerSymbol) : null;
        if (owner is not null)
        {
            return Bound(symbol, new SdkPluginSymbol(kind.Value, NameOf(declaration), owner.Namespace, () => Facts(symbol, owner)));
        }

        var (name, space) = names.Of(kind.Value, NameOf(declaration));
        return Bound(symbol, new SdkPluginSymbol(kind.Value, name, space, () => Facts(symbol, owner)));
    }

    // The view symbol of a bind symbol, kept both ways: the lookup and a run's body read a view symbol's bind symbol.
    private SdkPluginSymbol? Bound(NameSymbol symbol, SdkPluginSymbol? created)
    {
        symbols[symbol] = created;
        if (created is not null)
        {
            bound[created] = symbol;
        }

        return created;
    }

    // A parameter or a local, by its declaration.
    private SdkPluginSymbol Of(Syntax declaration)
    {
        if (symbols.TryGetValue(declaration, out var known))
        {
            return known!;
        }

        var parameter = declaration as ParameterSyntax;
        var created = new SdkPluginSymbol(
            parameter is null ? SdkPluginSymbolKind.Local : SdkPluginSymbolKind.Parameter,
            NameOf(declaration),
            "",
            () => Facts(declaration, Type((declaration as IWrittenType)?.WrittenType), parameter?.IsRef ?? false, parameter?.IsReceiver ?? false) with
            {
                IsArray = IsArray(declaration),
                // A parameter's default value, when it is a constant: what a call that leaves the parameter out passes.
                Value = parameter is { DefaultValue.HasValue: true } ? binding.ValueOf(parameter.DefaultValue.Value) : null,
            });
        symbols[declaration] = created;
        localDeclarations[created] = declaration;
        return created;
    }

    /// <summary>
    /// The declaration of a top-level variable the view gave, which a resource is: null for any other symbol, or one the
    /// view did not give. A block-local resource reaches no plugin: the bind leaves the arguments of the calls that take
    /// one to the resource binder (<c>ArgumentsBoundLater</c>), so the view gives them no symbol.
    /// </summary>
    public DeclarationSyntax? VariableOf(SdkPluginSymbol symbol) =>
        statements.TryGetValue(symbol, out var statement) ? statement
        : bound.TryGetValue(symbol, out var named) && named.Kind == NameSymbolKind.Global ? DeclarationOf(named) as DeclarationSyntax : null;

    // The resources the program's statements load, Scene.Load("level.tmj"), each a top-level variable of the view as a
    // declared resource is, of the declaration the compiler writes for it (SdkResourceBinder.StatementDeclaration, #4946):
    // a statement the run from the program's entry reaches, where the constant conditions let it run, as the static setup
    // reads them. A statement names no resource of its own, so the view gives one resource of each kind no top-level
    // declaration has: the first such statement loads, as the functions are written. The static setup refuses a program
    // with more where they cannot stand together, at the second.
    private IEnumerable<SdkPluginSymbol> StatementResources()
    {
        var walker = new StatementWalker(binding, resources);
        foreach (var function in program.Functions.Concat(program.Aggregates.SelectMany(source => source.StaticMethods.Concat(source.InstanceMethods)))
                     .Where(function => function.IsKeptFor(targetId)))
        {
            walker.Visit(function.Block);
        }

        if (walker.Found.Count == 0)
        {
            return [];
        }

        var reached = LiveCalls().Select(flow => calls[flow]).ToHashSet(ReferenceEqualityComparer.Instance);
        var declared = program.TopLevelDeclarations
            .Select(declaration => SdkResourceBinder.BoundFactory(declaration, binding, resources)?.Contract.DeclarationType)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        return walker.Found.Where(found => reached.Contains(found.Call)).Select(found => found.Declaration)
            .GroupBy(declaration => declaration.Type, StringComparer.Ordinal)
            .Where(kind => !declared.Contains(kind.Key))
            .Select(kind => Statement(kind.First()))
            .ToList();
    }

    // The view's variable of the declaration the compiler writes for a resource a statement loads.
    private SdkPluginSymbol Statement(DeclarationSyntax declaration)
    {
        var symbol = new SdkPluginSymbol(SdkPluginSymbolKind.Global, declaration.Name, "", () =>
            new SdkPluginSymbolFacts(null, null, null, Span(declaration.Span), SdkPluginTypeKind.None, [], [],
                Reference(new ResolvedType(declaration.Type, null)), [], IsRef: false, IsReceiver: false, null, null));
        statements[symbol] = declaration;
        return symbol;
    }

    // The declaration the compiler writes for each statement of a factory with a file, with the call it writes it for, as
    // the functions are written.
    private sealed class StatementWalker(NameBinding binding, SdkResourceDeclarationRegistry resources) : SyntaxWalker
    {
        public List<(Syntax Call, DeclarationSyntax Declaration)> Found { get; } = [];

        protected override void VisitExpressionStatement(ExpressionStatementSyntax node)
        {
            if (node.Expression is (FunctionCall or QualifiedCallSyntax) and var call
                && SdkResourceBinder.StatementDeclaration(call, binding, resources) is { } declaration)
            {
                Found.Add((call, declaration));
            }

            base.VisitExpressionStatement(node);
        }
    }

    /// <summary>
    /// Validates a <see cref="SdkPluginFieldPath"/> passed to <see cref="SdkPluginProgramAnalysis.TrackStorage"/> and
    /// maps it to its lowered static storage root name (<c>Type::field</c>) and any non-indexed field sub-path.
    /// </summary>
    public (string RootName, IReadOnlyList<string> FieldNames) ResolveTrackedStorage(SdkPluginFieldPath place)
    {
        if (place.Indexed)
        {
            throw new SdkPluginContractException("Indexed sub-paths cannot be tracked; track the enclosing array or whole static/global storage root instead.");
        }

        if (place.Root.Kind == SdkPluginSymbolKind.Local)
        {
            throw new SdkPluginContractException($"Local variable '{place.Root.Name}' cannot be tracked; track a static/global storage root instead.");
        }

        if (place.Root.Kind == SdkPluginSymbolKind.Parameter)
        {
            throw new SdkPluginContractException($"Parameter '{place.Root.Name}' cannot be tracked; track a static/global storage root instead.");
        }

        if (!bound.TryGetValue(place.Root, out var named))
        {
            throw new SdkPluginContractException("An SDK plugin asked to track storage using a symbol its program view did not give.");
        }

        if (binding.LoweredStaticFieldName(named) is not { } rootName)
        {
            if (named.Kind == NameSymbolKind.Global)
            {
                throw new SdkPluginContractException($"Top-level resource '{place.Root.QualifiedName}' is compile-time only and has no RAM storage to track.");
            }

            throw new SdkPluginContractException($"'{place.Root.QualifiedName}' is not a static/global storage root.");
        }

        var rootDeclaration = DeclarationOf(named);
        var currentType = (rootDeclaration as IWrittenType)?.WrittenType is { } rootWritten ? binding.TypeOf(rootWritten) : null;
        var currentIsArray = IsArray(rootDeclaration);
        var fieldNames = new List<string>(place.Fields.Count);
        foreach (var field in place.Fields)
        {
            if (field is null || !bound.TryGetValue(field, out var boundField) || boundField.Kind != NameSymbolKind.Field || field.IsStatic)
            {
                throw new SdkPluginContractException("An SDK plugin asked to track storage using a field symbol its program view did not give as an instance field.");
            }

            var fieldDeclaration = DeclarationOf(boundField);
            var ownerDeclaration = currentType?.Symbol is { } ownerSymbol ? DeclarationOf(ownerSymbol) : null;
            if (currentIsArray || ownerDeclaration is null || !ReferenceEquals(owners.GetValueOrDefault(fieldDeclaration), ownerDeclaration))
            {
                throw new SdkPluginContractException($"Field '{field.QualifiedName}' is not a member of '{currentType?.Name ?? place.Root.QualifiedName}'.");
            }

            var nextType = (fieldDeclaration as IWrittenType)?.WrittenType is { } fieldWritten ? binding.TypeOf(fieldWritten) : null;
            if (nextType is not null && currentType!.Arguments.Count != 0)
            {
                var typeParameters = binding.TypeParametersOf(ownerDeclaration);
                if (typeParameters.Count == currentType.Arguments.Count)
                {
                    nextType = nextType.Substitute(typeParameters.Zip(currentType.Arguments).ToDictionary(pair => pair.First, pair => pair.Second));
                }
            }

            currentType = nextType;
            currentIsArray = IsArray(fieldDeclaration);
            fieldNames.Add(field.Name);
        }

        return (rootName, fieldNames);
    }

    /// <summary>
    /// Resolves a view <paramref name="symbol"/> to its lowered declaration name in the composed program
    /// (with namespace prefix and static-field <c>Type::field</c> naming applied).
    /// </summary>
    public string ResolveSymbolName(SdkPluginSymbol symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        if (localDeclarations.TryGetValue(symbol, out var localDeclaration))
        {
            return NameOf(localDeclaration);
        }

        if (statements.TryGetValue(symbol, out var statement))
        {
            return SdkResourceBinder.TopLevelHandleOf(statement, SdkResourceBinder.BoundFactory(statement, binding, resources)!.Value.Contract).Symbol;
        }

        if (!bound.TryGetValue(symbol, out var named))
        {
            throw new SdkPluginContractException("An SDK plugin referenced a symbol its program view did not give.");
        }

        if (binding.LoweredStaticFieldName(named) is { } staticField)
        {
            return staticField;
        }

        if (DeclarationOf(named) is DeclarationSyntax resourceDecl
            && symbol.Kind == SdkPluginSymbolKind.Global
            && SdkResourceBinder.BoundFactory(resourceDecl, binding, resources) is { Contract: var resourceContract })
        {
            return SdkResourceBinder.TopLevelHandleOf(resourceDecl, resourceContract).Symbol;
        }

        return DeclarationOf(named) switch
        {
            AggregateSyntax source => source.Name,
            StructSyntax structure => structure.Name,
            UnionSyntax union => union.Name,
            InterfaceSyntax contract => contract.Name,
            EnumSyntax enumeration => enumeration.Name,
            DeclarationSyntax declaration => declaration.Name,
            FunctionSyntax function => function.Name,
            _ => symbol.Name,
        };
    }

    // The receiver of the method a walk projects: a struct's instance method's or an interface body's; none for any other.
    private SdkPluginSymbol? ReceiverIn(FunctionSyntax function) =>
        instanceMethods.Contains(function) ? Receiver(function) : bodies.TryGetValue(function, out var member) ? Receiver(member) : null;

    // The implicit receiver of an instance method of a struct or an interface: its first parameter, of its type.
    private SdkPluginSymbol Receiver(Syntax method)
    {
        if (receivers.TryGetValue(method, out var known))
        {
            return known;
        }

        // Of its type over the type's own type parameters, as the method's code names them.
        var created = new SdkPluginSymbol(SdkPluginSymbolKind.Parameter, "this", "", () =>
            Facts(null, owners.GetValueOrDefault(method) is { } owner ? Reference(binding.TypeDeclaredBy(owner)) : null, isRef: false, isReceiver: true));
        receivers[method] = created;
        return created;
    }

    private SdkPluginSymbolFacts Facts(Syntax? declaration, SdkPluginTypeReference? type, bool isRef, bool isReceiver) =>
        new(null, null, null, declaration is null ? null : Span(declaration.NameSpan), SdkPluginTypeKind.None, [], [], type, [], isRef, isReceiver, null, null);

    // A type parameter's: where its name is written.
    private SdkPluginSymbolFacts Facts(SourceSpan name) =>
        new(null, null, null, Span(name), SdkPluginTypeKind.None, [], [], null, [], IsRef: false, IsReceiver: false, null, null);

    // A symbol's declaration: of a function declared for several targets, the one for the build's target.
    private Syntax DeclarationOf(NameSymbol symbol) =>
        symbol.Declarations[0].Node is FunctionSyntax
            ? symbol.Declarations.Select(declaration => (FunctionSyntax)declaration.Node).Single(function => function.IsKeptFor(targetId))
            : symbol.Declarations[0].Node;

    private SdkPluginSymbolFacts Facts(NameSymbol symbol, SdkPluginSymbol? owner)
    {
        var declarations = symbol.Declarations.Select(declaration => declaration.Node).ToList();
        var declaration = DeclarationOf(symbol);
        var function = declaration as FunctionSyntax;
        var taken = declaration is InterfaceMethodSyntax { Body: not null } withBody ? withBody : null;
        return new SdkPluginSymbolFacts(
            owner,
            declaration.Span.Document is { } document ? packages.GetValueOrDefault(document) : null,
            function is { IsExtern: true } ? TargetAttributeReader.StringArgument(function, "intrinsic") : null,
            Span(symbol.Declarations[declarations.IndexOf(declaration)].Name),
            declaration switch
            {
                AggregateSyntax { IsStatic: true } => SdkPluginTypeKind.StaticClass,
                StructSyntax or AggregateSyntax => SdkPluginTypeKind.Struct,
                EnumSyntax => SdkPluginTypeKind.Enum,
                UnionSyntax => SdkPluginTypeKind.Union,
                InterfaceSyntax => SdkPluginTypeKind.Interface,
                _ => SdkPluginTypeKind.None,
            },
            Members(declarations),
            declarations.SelectMany(Conformances).Select(written => binding.TypeOf(written).Symbol is { } named ? View(named) : null)
                .OfType<SdkPluginSymbol>().Distinct().ToList(),
            declaration is EnumSyntax enumeration && binding.EnumStorageOf(enumeration.Name) is { } enumStorage
                ? Reference(new ResolvedType(enumStorage, null))
                : Type((declaration as IWrittenType)?.WrittenType),
            Parameters(declaration),
            IsRef: false,
            IsReceiver: false,
            declaration switch
            {
                ConstDeclarationSyntax constant => binding.ValueOf(constant.Value),
                EnumMemberSyntax member => binding.ValueOf(member),
                DeclarationSyntax global when symbol.Kind == NameSymbolKind.Global
                    && handles.TryGetValue(global.Name, out var handle) && string.Equals(handle.Type, global.Type, StringComparison.Ordinal) => handle.Index,
                _ => null,
            },
            (function is { IsExtern: false } ? function : taken?.Body) is { } body ? new FlowWalker(this, body, binding, Itself).Body() : null)
        {
            TypeParameters = function is not null ? [.. binding.TypeParametersOf(function).Select(View).OfType<SdkPluginSymbol>(), .. ImplicitTypeParameters(function)]
                : taken is not null ? [ImplicitOf(Receiver(taken))]
                : declaration is AggregateSyntax or StructSyntax or UnionSyntax ? [.. binding.TypeParametersOf(declaration).Select(View).OfType<SdkPluginSymbol>()]
                : [],
            IsStatic = staticFields.Contains(declaration) || function is not null && owner is not null && !instanceMethods.Contains(function),
            IsArray = IsArray(declaration),
            ArrayLength = ArrayLength(declaration),
            CaseTypes = CaseTypes(declarations),
            IsExtensionPoint = function is not null && SdkExtensionPoints.IsPoint(function),
            Arguments = declaration is DeclarationSyntax { Initialization.HasValue: true } variable && symbol.Kind == NameSymbolKind.Global
                ? [.. SdkResourceBinder.FactoryArguments(variable).Select(FactoryArgument)] : [],
        };
    }

    // An argument of a resource's declaration: its constant value, or the constant, enum member or resource it names.
    private SdkPluginArgument FactoryArgument(ExpressionSyntax argument)
    {
        var value = argument is NamedArgumentSyntax named ? named.Expression : argument;
        var constant = binding.ValueOf(value);
        var symbol = binding.SymbolOf(value) is { Kind: NameSymbolKind.Constant or NameSymbolKind.EnumMember or NameSymbolKind.Global } known ? View(known) : null;
        return new SdkPluginArgument(constant, symbol, null, SpanOf(argument)) { Values = constant is null ? null : [constant] };
    }

    private static bool IsArray(Syntax declaration) => declaration switch
    {
        DeclarationSyntax variable => variable.ArrayLength.HasValue,
        StructFieldSyntax field => field.ArrayLength.HasValue,
        ParameterSyntax parameter => parameter.ArrayLength.HasValue,
        _ => false,
    };

    private int? ArrayLength(Syntax declaration) => declaration switch
    {
        DeclarationSyntax { ArrayLength.HasValue: true } variable when binding.ValueOf(variable.ArrayLength.Value) is int count => count,
        StructFieldSyntax { ArrayLength.HasValue: true } field when binding.ValueOf(field.ArrayLength.Value) is int count => count,
        ParameterSyntax { ArrayLength.HasValue: true } parameter when binding.ValueOf(parameter.ArrayLength.Value) is int count => count,
        _ => null,
    };

    private IReadOnlyList<SdkPluginTypeReference> CaseTypes(IReadOnlyList<Syntax> declarations) =>
        declarations.OfType<UnionSyntax>()
            .SelectMany(union => union.WrittenCaseTypes)
            .Select(Type)
            .OfType<SdkPluginTypeReference>()
            .ToList();

    private IReadOnlyList<SdkPluginSymbol> Members(IReadOnlyList<Syntax> declarations) =>
        declarations.SelectMany(declaration => declaration switch
            {
                AggregateSyntax source => source.Fields.Concat<Syntax>(source.StaticFields).Concat(source.Constants).Concat(source.ConstArrays)
                    .Concat(source.InstanceMethods).Concat(source.StaticMethods)
                    .Select(member => binding.SymbolOf(member) is { } symbol ? View(symbol) : null),
                StructSyntax structure => structure.Fields.Select(member => binding.SymbolOf(member) is { } symbol ? View(symbol) : null),
                EnumSyntax enumeration => enumeration.Members.Select(member => binding.SymbolOf(member) is { } symbol ? View(symbol) : null),
                InterfaceSyntax contract => contract.Methods.Select(member => binding.SymbolOf(member) is { } symbol ? View(symbol) : null),
                UnionSyntax union => union.WrittenCaseTypes.Select(written => binding.TypeOf(written).Symbol is { } symbol ? View(symbol) : null),
                _ => [],
            })
            .OfType<SdkPluginSymbol>()
            .Distinct()
            .ToList();

    private static IEnumerable<TypeSyntax> Conformances(Syntax declaration) => declaration switch
    {
        AggregateSyntax source => source.WrittenConformances,
        StructSyntax structure => structure.WrittenConformances,
        UnionSyntax union => union.WrittenConformances,
        InterfaceSyntax contract => contract.WrittenComposedInterfaces,
        _ => [],
    };

    private IReadOnlyList<SdkPluginSymbol> Parameters(Syntax declaration) => declaration switch
    {
        FunctionSyntax method when instanceMethods.Contains(method) => [Receiver(method), .. method.Parameters.Select(Of)],
        FunctionSyntax function => function.Parameters.Select(Of).ToList(),
        InterfaceMethodSyntax method => [Receiver(method), .. method.Parameters.Select(Of)],
        _ => [],
    };

    // A type as the bind resolves it, the one projection of every type the view gives: a declared type by its declaration's
    // name, which composition may have coined anew in the program, a built-in one by the language's, with its type
    // arguments, a literal one with no symbol.
    private SdkPluginTypeReference? Type(TypeSyntax? written) => written is null ? null : Reference(binding.TypeOf(written));

    private SdkPluginTypeReference Reference(ResolvedType type) => Reference(type, type.Symbol is { } named ? View(named) : null);

    private SdkPluginTypeReference Reference(ResolvedType type, SdkPluginSymbol? symbol)
    {
        if (!references.TryGetValue((type, symbol), out var reference))
        {
            reference = new SdkPluginTypeReference(symbol?.Name ?? type.Name, symbol, [.. type.Arguments.Select(Reference)]);
            references.Add((type, symbol), reference);
            handed.Add(reference, type);
        }

        return reference;
    }

    // The implicit type parameters of a function: one for each parameter of an interface type, in order, as the language
    // specializes the function for the type of each argument such a parameter takes (StaticInterfaceLowerer).
    private IReadOnlyList<SdkPluginSymbol> ImplicitTypeParameters(FunctionSyntax function) =>
        function.Parameters.Where(IsInterfaceTyped).Select(parameter => ImplicitOf(Of(parameter))).ToList();

    // The implicit type parameter of an interface-typed parameter or of an interface body's receiver, by the parameter's
    // symbol: one however often it is asked for.
    private SdkPluginSymbol ImplicitOf(SdkPluginSymbol value)
    {
        if (!implicitOf.TryGetValue(value, out var created))
        {
            created = new SdkPluginSymbol(SdkPluginSymbolKind.TypeParameter, value.Name, "", () => Facts(null, null, isRef: false, isReceiver: false));
            implicitOf[value] = created;
        }

        return created;
    }

    private bool IsInterfaceTyped(ParameterSyntax parameter) =>
        parameter.WrittenType is { } written && binding.TypeOf(written).Symbol is { } type
        && type.Declarations.Any(declaration => declaration.Node is InterfaceSyntax);

    // The type a value gives an implicit type parameter of a call's target, an interface-typed parameter's or an
    // interface body's receiver's, as a bind gives it: in a walk of a function, a forwarded interface-typed parameter or
    // the receiver of an interface body that the substitution does not give a type gives its own implicit type parameter,
    // which stands for a value of its interface; any other value its type, and a value of no known type the one given.
    private SdkPluginTypeReference ImplicitArgument(
        ExpressionSyntax? value, bool onReceiver, ResolvedType otherwise, FunctionSyntax walked, NameBinding bind, IReadOnlyDictionary<NameSymbol, SdkPluginTypeReference> substitution)
    {
        value = value switch
        {
            NamedArgumentSyntax named => named.Expression,
            RefArgumentSyntax reference => reference.Target,
            _ => value,
        };
        var symbol = value is IdentifierSyntax ? binding.SymbolOf(value) : null;
        if (onReceiver && bodies.TryGetValue(walked, out var member)
            && binding.TypeParametersOf(member) is [var self] && owners.GetValueOrDefault(member) is { } contract)
        {
            return substitution.GetValueOrDefault(self) ?? Reference(binding.TypeDeclaredBy(contract), ImplicitOf(Receiver(member)));
        }

        if (symbol is { Kind: NameSymbolKind.Parameter, Declarations: [{ Node: ParameterSyntax forwarded }, ..] } && IsInterfaceTyped(forwarded))
        {
            return substitution.GetValueOrDefault(symbol) ?? Reference(binding.TypeOf(forwarded.WrittenType!), ImplicitOf(Of(forwarded)));
        }

        return Reference(value is not null && bind.TypeOf(value) is { } type ? type : otherwise);
    }

    private static string NameOf(Syntax declaration) => declaration switch
    {
        AggregateSyntax source => source.Name,
        StructSyntax structure => structure.Name,
        EnumSyntax enumeration => enumeration.Name,
        UnionSyntax union => union.Name,
        InterfaceSyntax contract => contract.Name,
        FunctionSyntax function => function.Name,
        InterfaceMethodSyntax method => method.Name,
        StructFieldSyntax field => field.Name,
        DeclarationSyntax variable => variable.Name,
        ConstDeclarationSyntax constant => constant.Name,
        EnumMemberSyntax member => member.Name,
        ParameterSyntax parameter => parameter.Name,
        RangeForSyntax loop => loop.Identifier,
        _ => throw new InternalCompilerError($"The program view names no declaration of kind {declaration.GetType().Name}."),
    };

    // Where a node is written: one span for the node, which every body that projects it gives.
    private SdkPluginSourceSpan SpanOf(Syntax node)
    {
        if (!nodeSpans.TryGetValue(node, out var span))
        {
            nodeSpans[node] = span = Span(node.Span);
        }

        return span;
    }

    private SdkPluginSourceSpan Span(SourceSpan location)
    {
        var position = location.Document is { } document && location.Start >= 0 ? document.PositionOf(location.Start) : new TextPosition(-1, -1);
        var span = new SdkPluginSourceSpan(location.Document?.Path ?? "", position.Line + 1, position.Column + 1, location.Start, location.Length);
        spans[span] = location;
        return span;
    }

    /// <summary>
    /// A function's flow over its body as written: its calls and stores in evaluation order, its branches, loops and
    /// exits, the conditions whose value is known, and the nodes those conditions leave out (IsReachable).
    /// </summary>
    // The walk of a default value (Defaults) also reads each parameter before it as the argument the call binds to it.
    private sealed class FlowWalker(
        SdkPluginProgramViewBuilder view,
        FunctionSyntax function,
        NameBinding bind,
        IReadOnlyDictionary<NameSymbol, SdkPluginTypeReference> substitution,
        IReadOnlyDictionary<NameSymbol, SdkPluginArgument>? arguments = null,
        bool reachable = true)
        : SyntaxWalker
    {
        private List<SdkPluginFlow> nodes = [];

        // The arguments a call binds to the parameters a default value it leaves out reads, by their symbols: none in a body.
        private readonly IReadOnlyDictionary<NameSymbol, SdkPluginArgument> arguments = arguments ?? new Dictionary<NameSymbol, SdkPluginArgument>();

        // Whether the node being projected runs as far as the constant conditions around it tell.
        private bool reachable = reachable;

        public SdkPluginFlow Body() => Project(function.Block);

        // The flow of a part, reachable only if runs holds too: false for the arm a constant condition does not take.
        private SdkPluginFlow Project(ISyntax? syntax, bool runs = true)
        {
            var outer = (nodes, reachable);
            nodes = [];
            reachable &= runs;
            if (syntax is not null)
            {
                Visit(syntax);
            }

            var sequence = Flow(SdkPluginFlowKind.Sequence, nodes, null);
            (nodes, reachable) = outer;
            return sequence;
        }

        private SdkPluginFlow Flow(SdkPluginFlowKind kind, IReadOnlyList<SdkPluginFlow> children, SdkPluginSourceSpan? span) =>
            new(kind, children, span) { IsReachable = reachable };

        // A condition: its value when it is known, otherwise its flow with its !, && and || kept; either way a sequence with
        // the condition's span.
        private SdkPluginFlow Condition(ExpressionSyntax condition)
        {
            if (Decided(condition) is { } value)
            {
                return Constant(condition, value);
            }

            return Project(condition) with { Span = view.SpanOf(condition) };
        }

        private void Add(SdkPluginFlowKind kind, ISyntax at, params SdkPluginFlow[] children) =>
            nodes.Add(Flow(kind, children, at is Syntax node ? view.SpanOf(node) : null));

        // The value of a condition the bind knows, which decides the arm that runs.
        private bool? Decided(ExpressionSyntax condition) => bind.ValueOf(condition) as bool?;

        // A call's arguments are the values it passes: the receiver a call on the implicit receiver passes, then those it
        // writes, a value it is called through among them (x[i].M(), as written in a call to M).

        protected override void VisitFunctionCall(FunctionCall node) => Call(node, view.binding.SymbolOf(node), node.Parameters.ToList());

        // A call through a value passes that value; a type or a namespace that qualifies the call is no value.
        protected override void VisitQualifiedCall(QualifiedCallSyntax node)
        {
            var receiver = view.binding.SymbolOf(node.Receiver)?.Kind is NameSymbolKind.Type or NameSymbolKind.Namespace ? null : node.Receiver;
            var named = view.binding.SymbolOf(node);
            Call(node, named, [.. receiver is null ? [] : new[] { receiver }, .. node.Parameters]);
        }

        // The flow of the arguments written, then of each default value the call leaves out (Defaults), then the call, as
        // the walk's bind gives it, with the functions it enters.
        private void Call(Syntax node, NameSymbol? named, IReadOnlyList<ExpressionSyntax> written)
        {
            var span = view.SpanOf(node);
            var receiver = bind.ImplicitReceiverOf(node) is { } self
                ? new Passed(new SdkPluginArgument(null, null, Root(view.ReceiverIn(function)), span), null, self)
                : null;
            var arguments = new[] { receiver }.OfType<Passed>().Concat(written.Select(argument => new Passed(Argument(argument), argument, argument))).ToList();
            var children = written.Select(argument => Project(argument)).ToList();
            var site = new CallSite(node, named, arguments, span);
            var (call, entered) = Projected(site);
            children.AddRange(Defaults(site, call));
            var flow = Flow(SdkPluginFlowKind.Call, children, span) with { Call = call };
            view.enters[flow] = entered;
            view.calls[flow] = node;
            nodes.Add(flow);
        }

        // A call as the walk's bind gives it: its target, the symbol of the function the bind chooses for it in a build for
        // the view's target (FunctionOf), else the one the walk names; its arguments, each with its place and the parameter
        // of the chosen function that takes it (ParameterOf); its type arguments, the bind's for that declaration,
        // then the type each interface-typed parameter of its target takes, or
        // for an interface body the type its receiver takes; and the functions it runs, those the bind finds through the
        // value for the view's target (ImplementationsOf), else the one the walk names, which it enters with its type
        // arguments, a union case's function with those the bind takes it with for that case.
        private (SdkPluginCall Call, IReadOnlyList<Entered> Entered) Projected(CallSite call)
        {
            var chosen = bind.FunctionOf(call.Node, view.targetId);
            var target = (chosen is null ? null : bind.SymbolOf(chosen)) ?? call.Named;
            var viewed = target is null ? null : view.View(target);
            var arguments = call.Arguments.Select(argument => (Placed: Placed(argument) with { Parameter = ParameterOf(call.Node, chosen, argument.Node) }, argument.Value)).ToList();
            var values = arguments.Where(argument => argument.Placed.Parameter is not null).ToDictionary(argument => argument.Placed.Parameter!, argument => argument.Value);
            var implicitArguments = viewed is not null && view.DeclarationOf(target!) is FunctionSyntax declaration
                ? declaration.Parameters.Where(view.IsInterfaceTyped)
                    .Select(parameter => view.ImplicitArgument(values.GetValueOrDefault(view.Of(parameter)), onReceiver: false, view.binding.TypeOf(parameter.WrittenType!), function, bind, substitution))
                    .ToList()
                : [];
            // A function the pipeline declares later has no declaration yet, nor type parameters.
            IReadOnlyList<ResolvedType>? typeArguments = target switch
            {
                null => null,
                { Declarations.Count: 0 } => [],
                _ => chosen is not null ? bind.TypeArgumentsOf(call.Node, chosen) : null,
            };
            // An interface body's receiver is the value the call passes as its receiver.
            IReadOnlyList<SdkPluginTypeReference>? given = typeArguments is null ? null
                : chosen is InterfaceMethodSyntax { Body: not null } && typeArguments is [var self]
                    ? [view.ImplicitArgument(values.GetValueOrDefault(view.Receiver(chosen)), bind.ImplicitReceiverOf(call.Node) is not null, self, function, bind, substitution)]
                    : [.. typeArguments.Select(view.Reference), .. implicitArguments];
            IEnumerable<(NameSymbol Function, IReadOnlyList<ResolvedType>? TypeArguments)> implementations =
                chosen is not null ? bind.ImplementationsOf(call.Node, view.targetId).Select(item => (item.Function, item.TypeArguments))
                : call.Named is not null ? [(call.Named, null)] : [];
            var own = chosen is null ? null : bind.TypeArgumentsOf(call.Node, chosen);
            var entered = implementations
                .Select(implementation => view.View(implementation.Function) is { } function
                    ? new Entered(function, implementation.Function == target && Same(implementation.TypeArguments, own)
                        ? given ?? []
                        : [.. (implementation.TypeArguments ?? []).Select(view.Reference)])
                    : null)
                .OfType<Entered>().ToList();
            return (new SdkPluginCall(
                viewed,
                arguments.Select(argument => argument.Placed).ToList(),
                call.Span,
                given,
                entered.Select(each => each.Function).ToList()), entered);
        }

        // The parameter of a call's chosen function that takes a value the call passes, as the bind took it when it chose the
        // function: one it declares (ParameterOf), a receiver function's 'this' among them, or the receiver of a method or
        // an interface's member (ReceiverValueOf), the view's first parameter of it; none for a call the bind chooses no
        // function for, whose arguments bind to none.
        private SdkPluginSymbol? ParameterOf(Syntax call, Syntax? chosen, ExpressionSyntax? value) =>
            chosen is null || value is null ? null
            : bind.ParameterOf(call, chosen, value) is { } parameter ? view.Of(parameter)
            : ReferenceEquals(bind.ReceiverValueOf(call, chosen), value) ? view.Receiver(chosen)
            : null;

        // The flow of each default value a call leaves out, in parameter order: a default value runs where a call leaves its
        // argument out. They are the defaults of the function the bind chooses for the call, which the call's arguments
        // take as the bind took them (ParameterOf); a call the bind chooses no function for, which the language reports,
        // and one through an interface or a union value, whose member's parameters have none, leave none. Each is walked in
        // its function, as written there, under the type arguments the call enters it with (under the bind when they are
        // unknown), reading each parameter before it as the argument the call passes it, or as its own default.
        private IEnumerable<SdkPluginFlow> Defaults(CallSite site, SdkPluginCall call)
        {
            if (bind.FunctionOf(site.Node, view.targetId) is not FunctionSyntax callee || callee.Parameters.All(parameter => parameter.DefaultValue.HasNoValue))
            {
                return [];
            }

            var typeArguments = call.TypeArguments;
            var symbols = view.TypeParameterSymbols(callee);
            var substitution = typeArguments is not null && typeArguments.Count == symbols.Count && typeArguments.Count > 0
                ? symbols.Zip(typeArguments).ToDictionary(pair => pair.First, pair => pair.Second)
                : Itself;
            var under = view.Under(substitution);
            var read = new Dictionary<NameSymbol, SdkPluginArgument>();
            var flows = new List<SdkPluginFlow>();
            for (var index = 0; index < callee.Parameters.Count; index++)
            {
                var parameter = callee.Parameters[index];
                var symbol = view.binding.SymbolOf(parameter);
                if (call.Arguments.FirstOrDefault(argument => ReferenceEquals(argument.Parameter, view.Of(parameter))) is { } argument)
                {
                    if (symbol is not null) read[symbol] = argument;
                    continue;
                }

                if (parameter.DefaultValue.HasNoValue || !view.defaulting.Add(parameter))
                {
                    continue;
                }

                var value = parameter.DefaultValue.Value;
                var walker = new FlowWalker(view, callee, under, substitution, new Dictionary<NameSymbol, SdkPluginArgument>(read), reachable);
                flows.Add(walker.Project(value));
                if (symbol is not null) read[symbol] = walker.Placed(new Passed(walker.Argument(value), value, value));
                view.defaulting.Remove(parameter);
            }

            return flows;
        }

        private static bool Same(IReadOnlyList<ResolvedType>? left, IReadOnlyList<ResolvedType>? right) =>
            left is null ? right is null : right is not null && left.SequenceEqual(right);

        // An argument with the place its value names, as the bind reads it.
        private SdkPluginArgument Placed(Passed argument) =>
            argument.Value is { } value ? argument.Facts with { Path = Path(value, bind) } : argument.Facts;

        // What a call's argument gives as the walk's bind reads it: its values and the declaration it names; its place is
        // added with its parameter (Placed). In a default value, a parameter before it is the argument the call binds to it.
        private SdkPluginArgument Argument(ExpressionSyntax argument)
        {
            var value = argument switch
            {
                NamedArgumentSyntax named => named.Expression,
                RefArgumentSyntax reference => reference.Target,
                _ => argument,
            };
            if (value is IdentifierSyntax && view.binding.SymbolOf(value) is { } read && arguments.TryGetValue(read, out var bound))
            {
                return bound with { Path = null, Parameter = null, Span = view.SpanOf(argument) };
            }

            return new SdkPluginArgument(bind.ValueOf(value), ArgumentSymbol(value), null, view.SpanOf(argument))
            {
                Values = Values(value),
                Type = bind.TypeOf(value) is { } type ? view.Reference(type) : null,
            };
        }

        // The declaration an argument names directly (constant, enum member, global or static field), or the constant,
        // enum member or global held by an unmodified local alias (`SceneAsset s = Field;`), without altering Constant or Path.
        private SdkPluginSymbol? ArgumentSymbol(ExpressionSyntax value)
        {
            if (value is IdentifierSyntax or MemberAccessSyntax
                && view.binding.SymbolOf(value) is { Kind: NameSymbolKind.Constant or NameSymbolKind.EnumMember or NameSymbolKind.Global or NameSymbolKind.Field } direct)
            {
                return view.View(direct);
            }

            if (UnwrapLocalAlias(value) is { } aliased
                && view.binding.SymbolOf(aliased) is { Kind: NameSymbolKind.Constant or NameSymbolKind.EnumMember or NameSymbolKind.Global } target)
            {
                return view.View(target);
            }

            return null;
        }

        // Follows unmodified local aliases in the current function, deciding writes by the local's declaration so sibling
        // locals of the same name do not interfere.
        private ExpressionSyntax? UnwrapLocalAlias(ExpressionSyntax value)
        {
            HashSet<NameSymbol>? seen = null;
            var current = value;
            while (current is IdentifierSyntax
                   && view.binding.SymbolOf(current) is { Kind: NameSymbolKind.Local } local
                   && local.Declarations.FirstOrDefault()?.Node is DeclarationSyntax { IsRefLocal: false } declaration
                   && declaration.Initialization.HasValue
                   && !(writtenLocals ??= view.Effects.AccessOf(function.Block).LocalWrites).Contains(declaration)
                   && (seen ??= []).Add(local))
            {
                current = declaration.Initialization.Value;
            }

            return ReferenceEquals(current, value) ? null : current;
        }

        // The declarations of the function's locals that its body writes, by the program's fact: a call writes what it
        // takes by ref or as its receiver, however it is spelled.
        private HashSet<Syntax>? writtenLocals;

        // The constant values an expression can take: its own, else those of each branch of a conditional and each arm of
        // a switch expression when every one has them; null when a part has none.
        private IReadOnlyList<object>? Values(ExpressionSyntax value)
        {
            if (bind.ValueOf(value) is { } constant)
            {
                return [constant];
            }

            IReadOnlyList<ExpressionSyntax> parts = value switch
            {
                ConditionalExpressionSyntax conditional => [conditional.WhenTrue, conditional.WhenFalse],
                SwitchExpressionSyntax choice => [.. choice.Arms.Select(arm => arm.Value), .. choice.DefaultValue.HasValue ? [choice.DefaultValue.Value] : Array.Empty<ExpressionSyntax>()],
                _ => [],
            };
            var values = parts.Select(Values).ToList();
            return values.Count > 0 && values.All(part => part is not null) ? [.. values.SelectMany(part => part!)] : null;
        }

        protected override void VisitAssignment(AssignmentSyntax node)
        {
            var children = new List<SdkPluginFlow> { Project(node.Right) };
            Store(node, node.Left, children);
        }

        protected override void VisitPostfixMutation(PostfixMutationSyntax node) => Store(node, node.Target, []);

        // A store: the flow of what an element index of its place reads, then of the value, then the write of its place.
        private void Store(Syntax node, LValue place, List<SdkPluginFlow> children)
        {
            children.Insert(0, Project(place));
            if (Path(place, bind) is { } path)
            {
                nodes.Add(Flow(SdkPluginFlowKind.Write, children, view.SpanOf(node)) with { Write = path });
            }
            else
            {
                nodes.AddRange(children);
            }
        }

        protected override void VisitIfElse(IfElseSyntax node)
        {
            var decided = Decided(node.Condition);
            Add(SdkPluginFlowKind.Branch, node, Condition(node.Condition),
                Project(node.ThenBlock, decided != false), Project(node.ElseBlock.HasValue ? node.ElseBlock.Value : null, decided != true));
        }

        protected override void VisitConditionalExpression(ConditionalExpressionSyntax node)
        {
            var decided = Decided(node.Condition);
            Add(SdkPluginFlowKind.Branch, node, Condition(node.Condition), Project(node.WhenTrue, decided != false), Project(node.WhenFalse, decided != true));
        }

        protected override void VisitWhile(WhileSyntax node) =>
            Add(SdkPluginFlowKind.Loop, node, Condition(node.Condition), Project(node.Body, Decided(node.Condition) != false), Project(null));

        protected override void VisitDoWhile(DoWhileSyntax node) =>
            Add(SdkPluginFlowKind.DoLoop, node, Condition(node.Condition), Project(node.Body), Project(null));

        protected override void VisitFor(ForSyntax node)
        {
            if (node.Initializer.HasValue)
            {
                Visit(node.Initializer.Value);
            }

            var runs = !node.Condition.HasValue || Decided(node.Condition.Value) != false;
            Add(SdkPluginFlowKind.Loop, node,
                node.Condition.HasValue ? Condition(node.Condition.Value) : Constant(node, true),
                Project(node.Body, runs),
                Project(node.Increment.HasValue ? node.Increment.Value : null, runs));
        }

        protected override void VisitRangeFor(RangeForSyntax node)
        {
            Visit(node.Start);
            Visit(node.End);
            Add(SdkPluginFlowKind.Loop, node, Project(null), Project(node.Body), Project(null));
        }

        protected override void VisitSwitch(SwitchSyntax node)
        {
            Visit(node.Subject);
            Add(SdkPluginFlowKind.Choice, node,
                [.. node.Cases.Select(@case => Project(@case.Block)), Project(node.DefaultBlock.HasValue ? node.DefaultBlock.Value : null)]);
        }

        protected override void VisitSwitchExpression(SwitchExpressionSyntax node)
        {
            Visit(node.Subject);
            Add(SdkPluginFlowKind.Choice, node, [.. node.Arms.Select(arm => Project(arm.Value)), Project(node.DefaultValue.HasValue ? node.DefaultValue.Value : null)]);
        }

        protected override void VisitReturn(ReturnSyntax node)
        {
            base.VisitReturn(node);
            nodes.Add(Flow(SdkPluginFlowKind.Return, [], view.SpanOf(node)) with { Read = node.Expression.HasValue ? Path(node.Expression.Value, bind) : null });
        }

        protected override void VisitBreak(BreakSyntax node) => Add(SdkPluginFlowKind.Break, node);

        protected override void VisitContinue(ContinueSyntax node) => Add(SdkPluginFlowKind.Continue, node);

        protected override void VisitUnaryExpression(UnaryExpressionSyntax node)
        {
            if (node.OperatorSymbol == "!")
            {
                Add(SdkPluginFlowKind.Not, node, Condition(node.Operand));
            }
            else
            {
                base.VisitUnaryExpression(node);
            }
        }

        protected override void VisitBinaryExpression(BinaryExpressionSyntax node)
        {
            if (node.Operator.Symbol is "&&" or "||")
            {
                Add(node.Operator.Symbol == "&&" ? SdkPluginFlowKind.And : SdkPluginFlowKind.Or, node, Condition(node.Left), Condition(node.Right));
            }
            else
            {
                base.VisitBinaryExpression(node);
            }
        }

        private SdkPluginFlow Constant(Syntax at, bool value) => Flow(SdkPluginFlowKind.Sequence,
            [Flow(SdkPluginFlowKind.Constant, [], view.SpanOf(at)) with { Constant = value }], view.SpanOf(at));

        // The place an expression names, as a bind reads a member through a value: a root (a parameter, the receiver, a
        // local, a static field or a global) and the fields after it, up to the first element index. A ref local is the
        // place its declaration binds.
        private SdkPluginFieldPath? Path(Syntax place, NameBinding bind) => place switch
        {
            RefArgumentSyntax reference => Path(reference.Target, bind),
            NamedArgumentSyntax named => Path(named.Expression, bind),
            MemberAccessLValue member => Path(member.MemberAccess, bind),
            IdentifierSyntax or IdentifierLValue => bind.SymbolOf(place) is { } symbol ? Rooted(symbol, bind) : null,
            MemberAccessSyntax member when bind.SymbolOf(member) is { } symbol => Rooted(symbol, bind),
            MemberAccessSyntax member => bind.MemberOf(member) is { Kind: NameSymbolKind.Field } field && Path(member.Target, bind) is { } owner
                ? Field(owner, field)
                : null,
            IndexExpressionSyntax element => Path(element.Base, bind) is { } array ? array with { Indexed = true } : null,
            IndexLValue element => Path(element.Base, bind) is { } array ? array with { Indexed = true } : null,
            _ => null,
        };

        private SdkPluginFieldPath? Rooted(NameSymbol symbol, NameBinding bind)
        {
            if (arguments.TryGetValue(symbol, out var bound))
            {
                return bound.Path;
            }

            var declaration = symbol.Declarations.FirstOrDefault()?.Node;
            return symbol.Kind switch
            {
                NameSymbolKind.Local when declaration is DeclarationSyntax { IsRefLocal: true } alias => Path(alias.Initialization.Value, bind),
                NameSymbolKind.Local or NameSymbolKind.Parameter or NameSymbolKind.Global => Root(view.View(symbol)),
                NameSymbolKind.Field when declaration is not null && view.staticFields.Contains(declaration) => Root(view.View(symbol)),
                NameSymbolKind.Field when Root(view.ReceiverIn(function)) is { } receiver => Field(receiver, symbol),
                _ => null,
            };
        }

        private static SdkPluginFieldPath? Root(SdkPluginSymbol? root) => root is null ? null : new SdkPluginFieldPath(root, [], false);

        private SdkPluginFieldPath? Field(SdkPluginFieldPath owner, NameSymbol field) =>
            owner.Indexed ? owner : view.View(field) is { } symbol ? owner with { Fields = [.. owner.Fields, symbol] } : null;

        // An argument a call passes: its values and the declaration it names, the value whose place the walk's bind reads
        // (none for one passed with no value written, such as the receiver of a bare call), and the bind's node of the value,
        // by which the bind gives the parameter that takes it.
        private sealed record Passed(SdkPluginArgument Facts, ExpressionSyntax? Value, ExpressionSyntax? Node);

        // A call as the walk meets it: what the bind names it, the arguments it passes, and its span.
        private sealed record CallSite(Syntax Node, NameSymbol? Named, IReadOnlyList<Passed> Arguments, SdkPluginSourceSpan Span);
    }
}

/// <summary>
/// The names authors wrote for the top-level declarations the merge's coinage named (<see cref="SdkLibraryMergeResult.Definitions"/>),
/// the physical libraries' and the author's, by the names the program gives them: types, free functions and constants,
/// which a generated document names by their authors' paths. A global keeps its name, in no namespace.
/// </summary>
public sealed class SdkPluginAuthoredNames(IReadOnlyList<NamespacedDeclaration> definitions)
{
    private readonly IReadOnlyDictionary<(NamespacedKind, string), NamespacedDeclaration> named = definitions
        .DistinctBy(definition => (definition.Kind, definition.InternalName))
        .ToDictionary(definition => (definition.Kind, definition.InternalName));

    /// <summary>The author's name and namespace of a top-level declaration.</summary>
    public (string Name, string Namespace) Of(SdkPluginSymbolKind kind, string name) =>
        (kind switch
        {
            SdkPluginSymbolKind.Type => NamespacedKind.Type,
            SdkPluginSymbolKind.Function => NamespacedKind.Function,
            SdkPluginSymbolKind.Constant => NamespacedKind.Constant,
            _ => (NamespacedKind?)null,
        }) is { } namespaced && named.GetValueOrDefault((namespaced, name)) is { } definition
            ? (definition.Name, definition.Namespace)
            : (name, "");
}
