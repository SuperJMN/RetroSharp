namespace RetroSharp.Sdk;

using CSharpFunctionalExtensions;
using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// Asset selectors (#1445): a field, static field, local or parameter of a resource declaration type, such as
/// <c>SceneAsset</c> or <c>MusicAsset</c>, holds one of the program's top-level declared handles of
/// that type. Its storage is a <c>u8</c>, the handle's index among those declarations in source
/// order, so a selector that was never assigned holds the first one. An assignment, an initializer,
/// a default or an argument for a selector parameter stores a handle's index, or copies another
/// selector of the same type; <c>==</c> and <c>!=</c> compare indices. A selector passed where the
/// callee expects a handle, as a call of a world or music operation does, or held in a hole of the interpolated text a
/// call passes, as an icon in a print (#3376), becomes a chain of compares over the
/// declared handles of its type, each branch making the call with its handle as a constant, which
/// compiles exactly as source that names the handle. A conditional whose branches are assets of one type, each a
/// declared handle, a selector or another such conditional (#3957), is taken wherever an asset of that type is: where a
/// call takes a handle it becomes an if over its condition whose branches make the call with each branch, and where a
/// selector stores it, the conditional of what each branch stores. A chain a constant decides, as a helper's parameter is once a call
/// expands the helper, stands for the call with the handle it takes, in setup position too, as any if a constant decides
/// does (#3243, #2391). A local that nothing after its declaration
/// writes (<see cref="Access.MayWrite(string)"/>) holds the value it was declared with wherever it is read, so passing it
/// passes that handle, with no chain. Any other use is reported.
/// </summary>
/// <remarks>
/// The pass is target-neutral and knows no resource type by name: the resource declaration types
/// come from the registry's factory contracts. It runs before the language frontend prepares the
/// authored program, so every later pass, the resource binder included, sees only <c>u8</c> storage
/// and constant handles. A program without selector storage or a conditional of handles is returned as it is.
/// </remarks>
public static class SdkResourceSelectorLowering
{
    /// <summary>The handles of one type a <c>u8</c> selector can tell apart.</summary>
    public const int MaxHandles = 256;

    /// <summary>
    /// The resource declaration types of <paramref name="registry"/>, each with the <c>u8</c> this pass stores a non-array
    /// field of it in: what the bind measures such a field by (<see cref="RetroSharp.Language.Frontend.WholeProgram.ScalarFields"/>),
    /// before this pass runs.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ScalarFields(SdkResourceDeclarationRegistry registry) => registry.ResourceFactoryContracts
        .Select(contract => contract.DeclarationType)
        .Where(type => type.Length != 0)
        .Distinct(StringComparer.Ordinal)
        .ToDictionary(type => type, _ => "u8", StringComparer.Ordinal);

    /// <summary>
    /// The value a selector holds when it names each top-level declared handle of <paramref name="program"/>, by the
    /// handle's name: its index among the program's handles of its type, in source order. The one rule the lowering
    /// stores selectors by, which the plugins' view gives as each handle's value. A handle is a declaration that a factory
    /// call of its own type initializes, the factory <paramref name="factoryOf"/> finds in the program's form: the bind's
    /// symbol for the call in the program as written (<see cref="SdkResourceBinder.BoundFactory"/>), its call once
    /// aggregates are lowered (<see cref="SdkResourceBinder.ResolveFactory"/>).
    /// </summary>
    public static IReadOnlyDictionary<string, (string Type, int Index)> Handles(
        ProgramSyntax program,
        Func<DeclarationSyntax, SdkResourceFactoryContract?> factoryOf)
    {
        var handles = new Dictionary<string, (string Type, int Index)>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var declaration in program.TopLevelDeclarations)
        {
            if (factoryOf(declaration) is not { } contract
                || !string.Equals(declaration.Type, contract.DeclarationType, StringComparison.Ordinal)
                || handles.ContainsKey(declaration.Name))
            {
                continue;
            }

            var index = counts.GetValueOrDefault(declaration.Type);
            handles[declaration.Name] = (declaration.Type, index);
            counts[declaration.Type] = index + 1;
        }

        return handles;
    }

    /// <summary>
    /// Lowers the selectors of <paramref name="program"/>, whose classes are lowered, each type it names read with its
    /// aliases resolved as <paramref name="nameBinding"/>, the program's bind, follows them.
    /// </summary>
    public static ProgramSyntax Lower(ProgramSyntax program, SdkResourceDeclarationRegistry registry, NameBinding nameBinding)
    {
        var assetTypes = ScalarFields(registry).Keys.ToHashSet(StringComparer.Ordinal);
        var rewriter = new SelectorRewriter(program, registry, assetTypes, nameBinding);
        return rewriter.HasSelections() ? rewriter.Lower() : program;
    }

    // IsParameter: a parameter, which holds only what its calls pass. Known: the index of the handle a local holds
    // wherever it is read, when nothing after its declaration writes it.
    private sealed record Binding(string Type, bool IsArray, bool IsLocalHandle, bool IsParameter = false, int? Known = null);

    private sealed class SelectorRewriter : SyntaxRewriter
    {
        private readonly ProgramSyntax program;
        private readonly SdkResourceDeclarationRegistry registry;
        private readonly IReadOnlySet<string> assetTypes;
        private readonly NameBinding nameBinding;

        // What the program's code writes, each call running the functions the bind chose for it (TargetsOf): a call writes
        // a local it takes by ref or as its receiver, however it is spelled.
        private readonly FunctionEffects effects;
        private readonly Func<string, string> resolve;
        private readonly IReadOnlyDictionary<string, StructSyntax> structs;
        private readonly Dictionary<InterfaceMethodSyntax, (InterfaceSyntax Contract, InterfaceMethodSyntax Method)> boundInterfaceMethods = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<string, List<string>> handlesByType = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (string Type, int Index)> handles = new(StringComparer.Ordinal);
        private readonly Stack<Dictionary<string, Binding>> scopes = [];

        // The function being rewritten, whose author named its own fields without the receiver.
        private FunctionSyntax? function;

        // What follows the statement being rewritten in its block, or a for's initializer in its loop: the code a local it
        // declares is the name in.
        private IReadOnlyList<ISyntax> following = [];

        // Writes a value as its author wrote it, built once: sites quote values on valid programs too.
        private Func<ExpressionSyntax, FunctionSyntax?, string>? writer;

        // Spells a function as its author writes it, built once: sites name functions on valid programs too.
        private Func<string, string>? spell;

        // Spells a declared type as its author writes it, built once: sites name interfaces and receiver types on valid programs too.
        private Func<string, string>? spellType;

        public SelectorRewriter(
            ProgramSyntax program,
            SdkResourceDeclarationRegistry registry,
            IReadOnlySet<string> assetTypes,
            NameBinding nameBinding)
        {
            this.program = program;
            this.registry = registry;
            this.assetTypes = assetTypes;
            this.nameBinding = nameBinding;
            effects = LanguageFrontend.BoundEffects(program, nameBinding);
            resolve = LanguageFrontend.TypeResolution(program, nameBinding);
            structs = program.Structs
                .GroupBy(structure => structure.Name, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            foreach (var contract in program.Interfaces)
            {
                foreach (var method in contract.Methods)
                {
                    if (nameBinding.BoundNodeOf(method) is InterfaceMethodSyntax bound)
                    {
                        boundInterfaceMethods[bound] = (contract, method);
                    }
                }
            }
            var lowered = SdkResourceSelectorLowering.Handles(program, declaration => SdkResourceBinder.ResolveFactory(declaration, program, registry));
            foreach (var (name, handle) in lowered.OrderBy(entry => entry.Value.Index))
            {
                if (!handlesByType.TryGetValue(handle.Type, out var ofType))
                {
                    handlesByType[handle.Type] = ofType = [];
                }

                handles[name] = handle;
                ofType.Add(name);
            }
        }

        // Whether the program holds selector storage, or a conditional one of whose branches names a handle.
        public bool HasSelections() =>
            program.Structs.Any(structure => structure.Fields.Any(field => SelectorType(field.Type, field.ArrayLength.HasValue) is not null))
            || program.TopLevelDeclarations.Any(field => program.IsStaticField(field.Name) && SelectorType(field.Type, field.ArrayLength.HasValue) is not null)
            || program.Interfaces.Any(contract => contract.Methods.Any(method =>
                method.Parameters.Any(parameter => SelectorType(parameter.Type, false) is not null)
                || (method.Body is { } body && new SelectionFinder(this).Finds(body.Block))))
            || program.Functions.Where(function => !function.IsExtern).Any(function =>
                function.Parameters.Any(parameter => !parameter.IsReceiver && SelectorType(parameter.Type, false) is not null)
                || new SelectionFinder(this).Finds(function.Block));

        public ProgramSyntax Lower() => program.With(
            interfaces: program.Interfaces.Select(LowerInterface).ToList(),
            structs: program.Structs.Select(LowerStruct).ToList(),
            topLevelDeclarations: program.TopLevelDeclarations.Select(LowerStaticField).ToList(),
            functions: program.Functions.Select(function => (FunctionSyntax)Rewrite(function)).ToList());

        private InterfaceSyntax LowerInterface(InterfaceSyntax contract)
        {
            var changed = false;
            var methods = new List<InterfaceMethodSyntax>(contract.Methods.Count);
            foreach (var method in contract.Methods)
            {
                var parameters = new List<ParameterSyntax>(method.Parameters.Count);
                var parametersChanged = false;
                var ownerName = $"{TypeName(contract.Name)}.{method.Name}";
                foreach (var parameter in method.Parameters)
                {
                    if (SelectorType(parameter.Type, parameter.ArrayLength.HasValue) is { } type)
                    {
                        parameters.Add(LowerSelectorParameter(parameter, type, ownerName));
                        parametersChanged = true;
                    }
                    else
                    {
                        parameters.Add(parameter);
                    }
                }

                var body = method.Body is null ? null : (FunctionSyntax)Rewrite(method.Body);
                if (parametersChanged || !ReferenceEquals(body, method.Body))
                {
                    methods.Add(new InterfaceMethodSyntax(
                        method.Type,
                        method.Name,
                        parameters,
                        method.IsPure,
                        body,
                        method.IsInline,
                        method.ReturnsRef).From(method).Rebuilt(method));
                    changed = true;
                }
                else
                {
                    methods.Add(method);
                }
            }

            return changed
                ? new InterfaceSyntax(contract.Name, contract.ComposedInterfaces, methods).From(contract)
                : contract;
        }

        private ParameterSyntax LowerSelectorParameter(ParameterSyntax parameter, string type, string ownerName)
        {
            var site = $"{type} parameter '{ownerName}.{LanguageFrontend.SpellLocal(program, parameter.Name)}'";
            if (parameter.IsRef && !parameter.ArrayLength.HasValue)
            {
                throw Diagnostics.Error(parameter.Span, DiagnosticCodes.ResourceSymbolUse,
                    $"{site} is passed by ref, which only structs are; hold the {type} in a field of one and pass that by ref.");
            }

            RequireHandles(type, site, parameter.Span, given: true);
            return new ParameterSyntax(
                "u8",
                parameter.Name,
                parameter.DefaultValue.Map(value => ConvertTo(type, value, site)),
                parameter.IsReceiver,
                parameter.IsRef,
                parameter.IsImplicitReceiver)
            {
                ArrayLength = parameter.ArrayLength,
                Attributes = parameter.Attributes,
            }.From(parameter);
        }

        // A static field is stored as a struct field is, and needs declared handles only where a value is selected into it
        // or out of it, as the constant it starts at is.
        private DeclarationSyntax LowerStaticField(DeclarationSyntax field)
        {
            // As for a local, leave a factory initializer to the resource binder, which reports its placement.
            if (!program.IsStaticField(field.Name) || SdkResourceBinder.ResolveFactory(field, program, registry) is not null)
            {
                return field;
            }

            return SelectorType(field.Type, field.ArrayLength.HasValue) is { } type
                ? field.With("u8", initialization: field.Initialization.Map(value => ConvertTo(type, value, $"The {type} static field '{Quote(new IdentifierSyntax(field.Name))}'")))
                : Initialized(field);
        }

        private StructSyntax LowerStruct(StructSyntax structure)
        {
            if (!structure.Fields.Any(field => SelectorType(field.Type, field.ArrayLength.HasValue) is not null))
            {
                return structure;
            }

            // A field needs declared handles only where a value is selected into it or out of it, so a
            // library type with a selector field costs a program that never selects one nothing.
            var fields = structure.Fields.Select(field => SelectorType(field.Type, field.ArrayLength.HasValue) is null
                ? field
                : field.With("u8", field.ArrayLength)).ToList();
            return new StructSyntax(
                structure.Name,
                fields,
                structure.Conformances,
                structure.DeclarationKind,
                structure.TypeParameters,
                structure.ExplicitSize);
        }

        protected override FunctionSyntax RewriteFunction(FunctionSyntax node)
        {
            if (node.IsExtern)
            {
                return node;
            }

            var scope = new Dictionary<string, Binding>(StringComparer.Ordinal);
            var parameters = new List<ParameterSyntax>();
            var changed = false;
            foreach (var parameter in node.Parameters)
            {
                var type = parameter.IsReceiver ? null : SelectorType(parameter.Type, parameter.ArrayLength.HasValue);
                scope[parameter.Name] = new Binding(resolve(parameter.Type), false, false, IsParameter: true);
                if (type is null)
                {
                    parameters.Add(parameter);
                    continue;
                }

                parameters.Add(LowerSelectorParameter(parameter, type, FunctionName(node)));
                changed = true;
            }

            scopes.Push(scope);
            function = node;
            BlockSyntax block;
            try
            {
                block = (BlockSyntax)Rewrite(node.Block);
            }
            finally
            {
                scopes.Pop();
                function = null;
            }

            if (!changed && ReferenceEquals(block, node.Block))
            {
                return node;
            }

            return new FunctionSyntax(
                node.Type,
                node.Name,
                parameters,
                block,
                node.IsExpressionBodied,
                node.IsInline,
                node.IsPure,
                node.IsExtern,
                node.Attributes,
                node.IsCompilerGenerated,
                node.TypeParameters,
                node.ReturnsRef).Rebuilt(node);
        }

        protected override BlockSyntax RewriteBlock(BlockSyntax node) => InScope(() =>
        {
            var statements = node.Statements.Select((statement, index) =>
            {
                following = node.Statements.Skip(index + 1).ToList();
                return RewriteStatement(statement);
            }).ToList();
            return statements.Where((statement, index) => !ReferenceEquals(statement, node.Statements[index])).Any()
                ? node.WithStatements(statements)
                : node;
        });

        protected override ForSyntax RewriteFor(ForSyntax node) => InScope(() =>
        {
            following = [.. node.Condition.ToList(), .. node.Increment.ToList(), node.Body];
            return base.RewriteFor(node);
        });

        protected override RangeForSyntax RewriteRangeFor(RangeForSyntax node) => InScope(() =>
        {
            scopes.Peek()[node.Identifier] = new Binding(resolve(node.Type), false, false);
            return base.RewriteRangeFor(node);
        });

        protected override SwitchCaseSyntax RewriteSwitchCase(SwitchCaseSyntax node) => InScope(() =>
        {
            foreach (var pattern in node.Patterns.Where(pattern => pattern.TypePattern.HasValue))
            {
                scopes.Peek()[pattern.TypePattern.Value.Designation] = new Binding(resolve(pattern.TypePattern.Value.Type), false, false);
            }

            return base.RewriteSwitchCase(node);
        });

        // A call made as a statement that passes a selector where its callee takes no selector becomes
        // the compare chain over the selector's declared handles.
        private StatementSyntax RewriteStatement(StatementSyntax statement)
        {
            if (statement is ExpressionStatementSyntax { Expression: var call and (FunctionCall or QualifiedCallSyntax) }
                && HandleArgument(call) is { } selected)
            {
                return Chain(
                    selected.Value,
                    statement,
                    handle => new BlockSyntax([RewriteStatement(new ExpressionStatementSyntax(WithArgument(call, selected, handle)).From(statement))]).From(statement));
            }

            return (StatementSyntax)Rewrite(statement);
        }

        protected override ExpressionSyntax RewriteFunctionCallExpression(FunctionCall node)
        {
            if (HandleArgument(node) is { } selected)
            {
                return ChainExpression(selected.Value, handle => RewriteFunctionCallExpression((FunctionCall)WithArgument(node, selected, handle)));
            }

            var parameters = RewriteArguments(node, node.Parameters.ToList(), out var changed);
            return changed
                ? new FunctionCall(node.Name, parameters, node.HasExplicitReceiver).Rebuilt(node)
                : node;
        }

        protected override ExpressionSyntax RewriteQualifiedCallExpression(QualifiedCallSyntax node)
        {
            if (HandleArgument(node) is { } selected)
            {
                return ChainExpression(selected.Value, handle => RewriteQualifiedCallExpression((QualifiedCallSyntax)WithArgument(node, selected, handle)));
            }

            var parameters = RewriteArguments(node, node.Parameters.ToList(), out var changed);
            return changed
                ? node.WithParameters(parameters)
                : node;
        }

        private List<ExpressionSyntax> RewriteArguments(ExpressionSyntax call, IReadOnlyList<ExpressionSyntax> arguments, out bool changed)
        {
            changed = false;
            var callee = Callee(call);
            var result = new List<ExpressionSyntax>();
            for (var index = 0; index < arguments.Count; index++)
            {
                var argument = arguments[index];
                var parameter = Parameter(callee, index, argument);
                ExpressionSyntax rewritten;
                if (parameter is not null && SelectorType(parameter.Type, false) is { } type)
                {
                    var site = $"{type} parameter '{callee!.Value.Name}.{LanguageFrontend.SpellLocal(program, parameter.Name)}'";
                    rewritten = argument is NamedArgumentSyntax named
                        ? new NamedArgumentSyntax(named.Name, ConvertTo(type, named.Expression, site))
                        : ConvertTo(type, argument, site);
                }
                else if (Unreachable(argument is NamedArgumentSyntax passed ? passed.Expression : argument))
                {
                    rewritten = argument;
                }
                else
                {
                    rewritten = (ExpressionSyntax)Rewrite(argument);
                }

                changed |= !ReferenceEquals(rewritten, argument);
                result.Add(rewritten);
            }

            return result;
        }

        protected override BinaryExpressionSyntax RewriteBinaryExpression(BinaryExpressionSyntax node)
        {
            if ((node.Operator == Operator.Equal || node.Operator == Operator.NotEqual)
                && (SelectorOf(node.Left) ?? SelectorOf(node.Right)) is { } type)
            {
                var selector = SelectorOf(node.Left) is not null ? node.Left : node.Right;
                var site = $"The comparison with '{Quote(selector)}'";
                return node.With(ConvertTo(type, node.Left, site), ConvertTo(type, node.Right, site));
            }

            return base.RewriteBinaryExpression(node);
        }

        protected override AssignmentSyntax RewriteAssignment(AssignmentSyntax node)
        {
            if (SelectorOf(node.Left) is { } type)
            {
                var target = Quote(node.Left);
                if (node.OperatorSymbol != "=")
                {
                    throw Diagnostics.Error(node.Span, DiagnosticCodes.ResourceSymbolUse,
                        $"'{target}' holds a {type}, so it takes only '=' with a declared {type} or another {type}, not '{node.OperatorSymbol}'.");
                }

                return new AssignmentSyntax(node.Left, "=", ConvertTo(type, node.Right, $"The assignment to '{target}'"));
            }

            if (node.OperatorSymbol == "=" && node.Right is StructInitializerSyntax initializer && TypeOf(node.Left) is { } aggregate)
            {
                return new AssignmentSyntax((LValue)Rewrite(node.Left), "=", ConvertInitializer(aggregate, initializer));
            }

            return base.RewriteAssignment(node);
        }

        protected override PostfixMutationSyntax RewritePostfixMutation(PostfixMutationSyntax node)
        {
            if (SelectorOf(node.Target) is { } type)
            {
                throw Diagnostics.Error(node.Span, DiagnosticCodes.ResourceSymbolUse,
                    $"'{Quote(node.Target)}' holds a {type}, so it takes only '=' with a declared {type} or another {type}.");
            }

            return base.RewritePostfixMutation(node);
        }

        protected override DeclarationSyntax RewriteDeclaration(DeclarationSyntax node)
        {
            var scope = following;
            if (SdkResourceBinder.ResolveFactory(node, program, registry) is not null)
            {
                // A block-local resource declaration names a handle of its block; the binder owns it.
                Declare(node.Name, new Binding(resolve(node.Type), false, true));
                return node;
            }

            if (SelectorType(node.Type, node.ArrayLength.HasValue) is { } type)
            {
                var site = $"The {type} local '{LanguageFrontend.SpellLocal(program, node.Name)}'";
                RequireHandles(type, site, node.Span);
                var initialization = node.Initialization.Map(value => ConvertTo(type, value, site));
                var known = effects.AccessOf(scope).MayWrite(node.Name) ? null : node.Initialization.HasValue ? KnownIndex(node.Initialization.Value) : 0;
                Declare(node.Name, new Binding(type, false, false, Known: known));
                return node.With("u8", initialization: initialization);
            }

            if (node.Type == DeclarationSyntax.InferredTypeName
                && node.Initialization.HasValue
                && ChosenOf(node.Initialization.Value) is { } inferred)
            {
                throw Diagnostics.Error(node.Span, DiagnosticCodes.ResourceSymbolUse,
                    $"'{LanguageFrontend.SpellLocal(program, node.Name)}' takes '{Quote(node.Initialization.Value)}', which holds a {inferred}: declare it as {inferred} {LanguageFrontend.SpellLocal(program, node.Name)}, since let infers no {inferred}.");
            }

            var rewritten = Initialized(node);
            Declare(node.Name, new Binding(resolve(node.Type), node.ArrayLength.HasValue, false));
            return rewritten;
        }

        // A declaration of storage that holds no selector itself, with the value it starts at lowered: an aggregate's
        // initializer stores each selector field it sets as a handle's index.
        private DeclarationSyntax Initialized(DeclarationSyntax node) =>
            node.Initialization.HasValue && node.Initialization.Value is StructInitializerSyntax initializer && !node.ArrayLength.HasValue
                ? node.With(initialization: Maybe.From<ExpressionSyntax>(ConvertInitializer(resolve(node.Type), initializer)))
                : base.RewriteDeclaration(node);

        protected override IdentifierSyntax RewriteIdentifier(IdentifierSyntax node) =>
            SelectorOf(node) is { } type ? throw Misuse(node, type) : node;

        protected override MemberAccessSyntax RewriteMemberAccess(MemberAccessSyntax node) =>
            SelectorOf(node) is { } type ? throw Misuse(node, type) : base.RewriteMemberAccess(node);

        protected override IdentifierLValue RewriteIdentifierLValue(IdentifierLValue node) =>
            SelectorOf(node) is { } type ? throw Misuse(node, type) : node;

        private CompilerDiagnosticException Misuse(Syntax node, string type) => Diagnostics.Error(
            node.Span, DiagnosticCodes.ResourceSymbolUse,
            $"'{Quote(node)}' holds a {type}: pass it where a call takes a {type}, "
            + $"assign it to another {type}, or compare it with == or !=; it has no other value.");

        private StructInitializerSyntax ConvertInitializer(string aggregate, StructInitializerSyntax initializer)
        {
            if (!structs.TryGetValue(aggregate, out var structure))
            {
                return (StructInitializerSyntax)Rewrite(initializer);
            }

            return new StructInitializerSyntax(initializer.Fields.Select(field =>
            {
                var declared = structure.Fields.FirstOrDefault(candidate => candidate.Name == field.Name);
                if (declared is not null && SelectorType(declared.Type, declared.ArrayLength.HasValue) is { } type)
                {
                    return field.With(ConvertTo(type, field.Expression, $"{type} field '{aggregate}.{field.Name}'"));
                }

                return field.With(declared is not null && !declared.ArrayLength.HasValue && field.Expression is StructInitializerSyntax nested
                    ? ConvertInitializer(resolve(declared.Type), nested)
                    : (ExpressionSyntax)Rewrite(field.Expression));
            }), initializer.Type);
        }

        // The value a selector of type stores for value: a handle's index, another selector of the type, or a conditional of
        // them, which evaluates its condition once.
        private ExpressionSyntax ConvertTo(string type, ExpressionSyntax value, string site)
        {
            if (value is ConditionalExpressionSyntax conditional && AssetOf(conditional) is not null)
            {
                return new ConditionalExpressionSyntax(
                    (ExpressionSyntax)Rewrite(conditional.Condition),
                    ConvertTo(type, conditional.WhenTrue, site),
                    ConvertTo(type, conditional.WhenFalse, site)).From(conditional);
            }

            RequireHandles(type, site, value.Span, "takes",
                given: Given(value, type));
            if (value is IdentifierSyntax identifier && Lookup(identifier.Identifier) is null
                && handles.TryGetValue(identifier.Identifier, out var handle))
            {
                if (handle.Type != type)
                {
                    throw Diagnostics.Error(value.Span, DiagnosticCodes.ResourceSymbolUse, $"{site} takes a {type}, but '{identifier.Identifier}' is a {handle.Type}.");
                }

                return Index(handle.Index);
            }

            if (SelectorOf(value) is { } other)
            {
                return other == type
                    ? KnownIndex(value) is { } known ? Index(known) : value
                    : throw Diagnostics.Error(value.Span, DiagnosticCodes.ResourceSymbolUse, $"{site} takes a {type}, but '{Quote(value)}' holds a {other}.");
            }

            if (value is IdentifierSyntax local && Lookup(local.Identifier) is { IsLocalHandle: true })
            {
                throw Diagnostics.Error(value.Span, DiagnosticCodes.ResourceSymbolUse,
                    $"{site} takes one of the program's top-level {type} declarations; '{LanguageFrontend.SpellLocal(program, local.Identifier)}' is declared in a block, so declare it at the top level to select it.");
            }

            throw Diagnostics.Error(value.Span, DiagnosticCodes.ResourceSymbolUse,
                $"{site} takes a {type}: a declared {type}, such as {handlesByType[type][0]}, or another {type} field, local or parameter.");
        }

        // The index of the handle a value names when the lowering knows it: a declared handle, or a local that holds one
        // wherever it is read.
        private int? KnownIndex(ExpressionSyntax value) => value is IdentifierSyntax identifier
            ? Lookup(identifier.Identifier) is { } binding
                ? binding.Known
                : handles.TryGetValue(identifier.Identifier, out var handle) ? handle.Index : null
            : null;

        private static ConstantSyntax Index(int index) => new(index.ToString(System.Globalization.CultureInfo.InvariantCulture));

        // The site, which holds or takes a selector of type, needs between one and MaxHandles declared handles; a site that
        // holds only what others give it, as a parameter its calls pass, needs none, since what gives it one is checked.
        private void RequireHandles(string type, string site, SourceSpan location, string verb = "holds", bool given = false)
        {
            if (!handlesByType.TryGetValue(type, out var ofType) || ofType.Count == 0)
            {
                if (given)
                {
                    return;
                }

                throw Diagnostics.Error(location, DiagnosticCodes.ResourceSymbolUse,
                    $"{site} {verb} one of the program's top-level {type} declarations, but the program declares none.");
            }

            if (ofType.Count > MaxHandles)
            {
                throw Diagnostics.Error(location, DiagnosticCodes.ResourceSymbolUse,
                    $"{site} {verb} one of the program's {ofType.Count} top-level {type} declarations; a {type} field, local or parameter tells apart at most {MaxHandles}.");
            }
        }

        // The first argument that passes a value chosen at run time (ChosenOf) where the callee takes no selector, which
        // the call then receives as a handle; or the first hole of interpolated text an argument passes that holds one,
        // which the text's sink receives as a handle (#3376), as an icon in a print.
        private Selected? HandleArgument(ExpressionSyntax call)
        {
            var arguments = Arguments(call);
            var callee = Callee(call);
            for (var index = 0; index < arguments.Count; index++)
            {
                var argument = arguments[index];
                var value = argument is NamedArgumentSyntax named ? named.Expression : argument;
                if (value is InterpolatedStringSyntax text
                    && text.Parts.Select((part, place) => (part.Hole, Place: place)).FirstOrDefault(each => each.Hole is not null && ChosenOf(each.Hole) is not null) is { Hole: { } held } hole)
                {
                    return new Selected(index, held) { Hole = hole.Place };
                }

                if (value is RefArgumentSyntax || ChosenOf(value) is null || Unreachable(value))
                {
                    continue;
                }

                var parameter = Parameter(callee, index, argument);
                if (parameter is not null && SelectorType(parameter.Type, false) is not null)
                {
                    continue;
                }

                return new Selected(index, value);
            }

            return null;
        }

        // A parameter of its own selector type, which only its function's calls give a value.
        private bool Given(ExpressionSyntax value, string type) =>
            value is IdentifierSyntax passed && Lookup(passed.Identifier) is { IsParameter: true } && SelectorOf(value) == type;

        // A given parameter (Given) of a type the program declares no handle of: no call can pass it a value (RewriteArguments
        // reports one), so its function is never entered and its body takes it where a handle goes as it is, with no chain.
        // Scene.Activate's is one in a program that loads no scene.
        private bool Unreachable(ExpressionSyntax value) =>
            SelectorOf(value) is { } type && Given(value, type) && !(handlesByType.TryGetValue(type, out var ofType) && ofType.Count > 0);

        // Value: the argument, or the hole of its text, that a call receives as a handle.
        private sealed record Selected(int Index, ExpressionSyntax Value)
        {
            // The part of the argument's interpolated text whose hole the value is; null for a value the argument is.
            public int? Hole { get; init; }
        }

        // The statement written where the call's statement is, which makes the call with the handle value stands for:
        // for a conditional, if (condition) { its first branch } else { its second }, each branch chosen again; for a
        // selector, if (selector == 0) { case 0 } else if (selector == 1) { case 1 } ... else { last case }, where the last
        // handle needs no compare, since a selector holds one of them, and a known selector makes the call with its
        // handle; and for a handle, the call with it.
        private StatementSyntax Chain(ExpressionSyntax value, StatementSyntax written, Func<IdentifierSyntax, BlockSyntax> branch)
        {
            BlockSyntax Block(StatementSyntax statement) => statement as BlockSyntax ?? new BlockSyntax([statement]).From(written);
            if (value is ConditionalExpressionSyntax conditional)
            {
                return new IfElseSyntax(
                    (ExpressionSyntax)Rewrite(conditional.Condition),
                    Block(Chain(conditional.WhenTrue, written, branch)),
                    Maybe.From(Block(Chain(conditional.WhenFalse, written, branch)))).From(written);
            }

            if (Handles(value) is not { } handles)
            {
                return branch((IdentifierSyntax)value);
            }

            StatementSyntax chain = branch(handles[^1]);
            for (var index = handles.Count - 2; index >= 0; index--)
            {
                chain = new IfElseSyntax(Is(value, index), branch(handles[index]), Maybe.From(Block(chain))).From(written);
            }

            return chain;
        }

        // The value that makes the call with the handle value stands for, as Chain says.
        private ExpressionSyntax ChainExpression(ExpressionSyntax value, Func<IdentifierSyntax, ExpressionSyntax> branch)
        {
            if (value is ConditionalExpressionSyntax conditional)
            {
                return new ConditionalExpressionSyntax(
                    (ExpressionSyntax)Rewrite(conditional.Condition),
                    ChainExpression(conditional.WhenTrue, branch),
                    ChainExpression(conditional.WhenFalse, branch)).From(conditional);
            }

            if (Handles(value) is not { } handles)
            {
                return branch((IdentifierSyntax)value);
            }

            var chain = branch(handles[^1]);
            for (var index = handles.Count - 2; index >= 0; index--)
            {
                chain = new ConditionalExpressionSyntax(Is(value, index), branch(handles[index]), chain);
            }

            return chain;
        }

        // The handles a selector's chain compares it with, in order: its declared handles, or the one it is known to hold.
        // Null for a value that is a handle itself.
        private IReadOnlyList<IdentifierSyntax>? Handles(ExpressionSyntax value)
        {
            if (SelectorOf(value) is not { } type)
            {
                return null;
            }

            RequireHandles(type, $"'{Quote(value)}'", value.Span);
            var ofType = handlesByType[type];
            return KnownIndex(value) is { } known
                ? [new IdentifierSyntax(ofType[known])]
                : ofType.Select(handle => new IdentifierSyntax(handle)).ToList();
        }

        private static BinaryExpressionSyntax Is(ExpressionSyntax selector, int index) =>
            new(selector, Index(index), Operator.Equal);

        // The asset type of a value chosen at run time, which the call it is passed to receives through a chain: a
        // selector, or a conditional of assets (#3957). Null for any other value, a handle included.
        private string? ChosenOf(ExpressionSyntax value) => value is ConditionalExpressionSyntax ? AssetOf(value) : SelectorOf(value);

        // The asset type of a value where an asset is taken: a declared handle, a block-local handle, a selector, or a
        // conditional whose branches are of these forms and of one type; null for any other value. A conditional whose
        // branches are of different asset types, or of which one branch is no asset, is reported.
        private string? AssetOf(ExpressionSyntax value)
        {
            switch (value)
            {
                case ConditionalExpressionSyntax conditional:
                    var whenTrue = AssetOf(conditional.WhenTrue);
                    var whenFalse = AssetOf(conditional.WhenFalse);
                    if (whenTrue == whenFalse)
                    {
                        return whenTrue;
                    }

                    static string Kind(string? type) => type is null ? "no asset" : $"a {type}";
                    throw Diagnostics.Error(
                        (whenTrue is null ? conditional.WhenTrue : conditional.WhenFalse).Span,
                        DiagnosticCodes.ResourceSymbolUse,
                        $"Both branches of '?:' must be assets of one type: '{Quote(conditional.WhenTrue)}' is {Kind(whenTrue)}, but '{Quote(conditional.WhenFalse)}' is {Kind(whenFalse)}.");
                case IdentifierSyntax identifier when Lookup(identifier.Identifier) is { } binding:
                    return binding.IsLocalHandle ? binding.Type : SelectorOf(binding);
                case IdentifierSyntax identifier:
                    return handles.TryGetValue(identifier.Identifier, out var handle) ? handle.Type : null;
                default:
                    return SelectorOf(value);
            }
        }

        private static IReadOnlyList<ExpressionSyntax> Arguments(ExpressionSyntax call) => call switch
        {
            FunctionCall function => function.Parameters.ToList(),
            QualifiedCallSyntax qualified => qualified.Parameters.ToList(),
            _ => [],
        };

        private static ExpressionSyntax WithArgument(ExpressionSyntax call, Selected selected, IdentifierSyntax handle)
        {
            // The argument, or the hole of its text, the value is, as the handle.
            ExpressionSyntax Handle(ExpressionSyntax value) => value is InterpolatedStringSyntax text && selected.Hole is { } place
                ? new InterpolatedStringSyntax([.. text.Parts.Select((part, at) => at == place ? part with { Hole = new IdentifierSyntax(handle.Identifier).From(part.Hole!) } : part)]).From(text)
                : handle;
            var arguments = Arguments(call).Select((argument, position) => position != selected.Index
                ? argument
                : argument is NamedArgumentSyntax named
                    ? new NamedArgumentSyntax(named.Name, Handle(named.Expression))
                    : Handle(argument)).ToList();
            return call switch
            {
                FunctionCall function => new FunctionCall(function.Name, arguments, function.HasExplicitReceiver).Rebuilt(function).From(function),
                QualifiedCallSyntax qualified => qualified.WithParameters(arguments).From(qualified),
                _ => call,
            };
        }

        private readonly record struct CalleeTarget(string Name, IList<ParameterSyntax> Parameters, int Offset);

        // The function or interface member a call names from the bind, and the offset of its first argument among the
        // target's parameters, or null when the call names no single non-extern function or interface member of the program.
        private CalleeTarget? Callee(ExpressionSyntax call)
        {
            if (nameBinding.BoundNodeOf(call) is not { } boundCall
                || nameBinding.FunctionOf(boundCall) is not { Count: > 0 } chosen)
            {
                return null;
            }

            var matchedFunctions = effects.TargetsOf(call).Select(target => target.Function).Where(function => !function.IsExtern).ToList();
            if (matchedFunctions is [var matched])
            {
                return new CalleeTarget(FunctionName(matched), matched.Parameters, LanguageFrontend.FirstArgumentSlot(call, matched));
            }

            if (matchedFunctions.Count == 0
                && chosen.OfType<InterfaceMethodSyntax>()
                    .Select(member => boundInterfaceMethods.GetValueOrDefault(member))
                    .Where(found => found.Method is not null)
                    .Distinct()
                    .ToList() is [var contractMethod])
            {
                var offset = call is FunctionCall { HasExplicitReceiver: true } ? -1 : 0;
                return new CalleeTarget($"{TypeName(contractMethod.Contract.Name)}.{contractMethod.Method.Name}", contractMethod.Method.Parameters, offset);
            }

            return null;
        }

        private static ParameterSyntax? Parameter(CalleeTarget? callee, int index, ExpressionSyntax argument)
        {
            if (callee is not { } resolved)
            {
                return null;
            }

            if (argument is NamedArgumentSyntax named)
            {
                return resolved.Parameters.FirstOrDefault(parameter => !parameter.IsReceiver && parameter.Name == named.Name);
            }

            var position = index + resolved.Offset;
            return position >= 0 && position < resolved.Parameters.Count && !resolved.Parameters[position].IsReceiver
                ? resolved.Parameters[position]
                : null;
        }

        // The resource declaration type of a non-array selector of a resource type, else null.
        private string? SelectorType(string type, bool isArray)
        {
            var resolved = resolve(type);
            return !isArray && assetTypes.Contains(resolved) ? resolved : null;
        }

        private string? SelectorOf(ISyntax node) => node switch
        {
            IdentifierSyntax or MemberAccessSyntax => SelectorOf(BindingOf((ExpressionSyntax)node)),
            IdentifierLValue identifier => SelectorOf(Lookup(identifier.Identifier)),
            MemberAccessLValue member => SelectorOf(member.MemberAccess),
            NamedArgumentSyntax named => SelectorOf(named.Expression),
            _ => null,
        };

        private string? SelectorOf(Binding? binding) =>
            binding is { IsLocalHandle: false } ? SelectorType(binding.Type, binding.IsArray) : null;

        // The type of a value, through aliases, when its variable or field path tells it.
        private string? TypeOf(ISyntax node) => node switch
        {
            ExpressionSyntax expression => BindingOf(expression)?.Type,
            IdentifierLValue identifier => Lookup(identifier.Identifier)?.Type,
            MemberAccessLValue member => TypeOf(member.MemberAccess),
            IndexLValue index => BindingOf(index.Base)?.Type,
            _ => null,
        };

        // What a value's variable, field path, element or cast tells of it, such as the receiver of a qualified call.
        private Binding? BindingOf(ExpressionSyntax value) => value switch
        {
            IdentifierSyntax identifier => Lookup(identifier.Identifier),
            MemberAccessSyntax member => FieldBinding(BindingOf(member.Target), member.Member),
            IndexExpressionSyntax index => BindingOf(index.Base) is { } array ? array with { IsArray = false } : null,
            CastSyntax cast => new Binding(resolve(cast.Type), false, false),
            RefArgumentSyntax reference => BindingOf(reference.Target),
            NamedArgumentSyntax named => BindingOf(named.Expression),
            _ => null,
        };

        private Binding? FieldBinding(Binding? owner, string member) =>
            owner is not null && Field(owner.Type, member) is { } field
                ? new Binding(resolve(field.Type), field.ArrayLength.HasValue, false)
                : null;

        private StructFieldSyntax? Field(string? type, string member) =>
            type is not null && structs.TryGetValue(type, out var structure)
                ? structure.Fields.FirstOrDefault(field => field.Name == member)
                : null;

        private Binding? Lookup(string name)
        {
            foreach (var scope in scopes)
            {
                if (scope.TryGetValue(name, out var binding))
                {
                    return binding;
                }
            }

            // A static field, which the program declares at its top level under the name its uses write.
            return program.IsStaticField(name) && program.TopLevelDeclarations.FirstOrDefault(declaration => declaration.Name == name) is { } field
                ? new Binding(resolve(field.Type), field.ArrayLength.HasValue, false)
                : null;
        }

        private void Declare(string name, Binding binding)
        {
            if (scopes.Count != 0)
            {
                scopes.Peek()[name] = binding;
            }
        }

        private T InScope<T>(Func<T> rewrite)
        {
            scopes.Push(new Dictionary<string, Binding>(StringComparer.Ordinal));
            try
            {
                return rewrite();
            }
            finally
            {
                scopes.Pop();
            }
        }

        // A function as its author writes it: a method under its receiver's type, a static method of a library type
        // as Scene.Activate.
        private string FunctionName(FunctionSyntax function) =>
            function.Parameters.FirstOrDefault() is { IsReceiver: true } receiver
                ? $"{TypeName(receiver.Type)}.{function.Name}"
                : (spell ??= LanguageFrontend.FunctionSpelling(program.Functions, program.Structs, program.Declarations))(function.Name);

        private string TypeName(string type) =>
            (spellType ??= LanguageFrontend.TypeSpelling(program.Functions, program.Structs, program.Declarations))(type);

        // A value or an assigned place as its author wrote it.
        private string Quote(ISyntax node)
        {
            writer ??= LanguageFrontend.SourceTextWriter(program.Functions, program.Structs, program.Declarations);
            return writer(node is LValue place ? place.Reading() : (ExpressionSyntax)node, function);
        }

        // Whether a function body declares a selector local, or holds a conditional one of whose branches names a
        // top-level handle or a handle the body declares before it.
        private sealed class SelectionFinder(SelectorRewriter owner) : SyntaxWalker
        {
            private readonly HashSet<string> localHandles = new(StringComparer.Ordinal);
            private bool found;

            public bool Finds(BlockSyntax block)
            {
                Visit(block);
                return found;
            }

            protected override void VisitDeclaration(DeclarationSyntax node)
            {
                if (SdkResourceBinder.ResolveFactory(node, owner.program, owner.registry) is null)
                {
                    found |= owner.SelectorType(node.Type, node.ArrayLength.HasValue) is not null;
                }
                else
                {
                    localHandles.Add(node.Name);
                }

                base.VisitDeclaration(node);
            }

            protected override void VisitConditionalExpression(ConditionalExpressionSyntax node)
            {
                found |= new[] { node.WhenTrue, node.WhenFalse }.Any(branch =>
                    branch is IdentifierSyntax identifier
                    && (owner.handles.ContainsKey(identifier.Identifier) || localHandles.Contains(identifier.Identifier)));
                base.VisitConditionalExpression(node);
            }
        }
    }
}
