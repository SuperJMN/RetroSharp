namespace RetroSharp.Sdk;

using System.Globalization;
using CSharpFunctionalExtensions;
using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

public sealed record ResourceBoundProgram(
    ProgramSyntax RuntimeProgram,
    IReadOnlyList<SdkResourceHandle> Handles,
    IReadOnlyList<SdkTypedResourceDeclaration> Resources,
    IReadOnlyDictionary<string, SourceSpan> DeclarationSpans)
{
    public SdkResourceHandleResolver HandleResolver { get; } = new(Handles);

}

public static class SdkResourceBinder
{
    /// <summary>
    /// Before selectors and let inference read the values of calls, check calls whose factory the bind chose.
    /// The handle check applies the same rule once specialization has chosen concrete interface implementations.
    /// </summary>
    public static void ValidateFactoryUses(ProgramSyntax program, SdkResourceDeclarationRegistry registry, NameBinding binding, string targetId) =>
        new WrittenFactoryUseCheck(program, registry, binding, targetId).Visit(program);

    private sealed class WrittenFactoryUseCheck(ProgramSyntax program, SdkResourceDeclarationRegistry registry, NameBinding binding, string targetId)
        : FactoryUseCheck(registry, binding)
    {
        private DeclarationSyntax? declaration;

        protected override void VisitDeclaration(DeclarationSyntax node)
        {
            var previous = declaration;
            declaration = node;
            base.VisitDeclaration(node);
            declaration = previous;
        }

        // Bind checks the declaration's scope, type and arguments and erases the factory.
        private bool InitializesDeclaration(ExpressionSyntax call) =>
            declaration is not null && FactoryInitializer(declaration) == call
            && !program.IsStaticField(declaration.Name);

        protected override void Enter(ISyntax node)
        {
            if (node is not ExpressionSyntax call || call is not (FunctionCall or QualifiedCallSyntax)
                || Binding.BoundNodeOf(call) is not { } written || InitializesDeclaration(call))
            {
                return;
            }

            // On a union, check the selected overload for each case here, while we still have the written call.
            // An open call may choose a different overload under substitution. HandleUseCheck sees that choice.
            foreach (var implementation in Binding.ImplementationsOf(written, targetId, closedOnly: true))
            {
                if (implementation.Declaration is FunctionSyntax function)
                {
                    CheckFactoryUse(call, function);
                }
            }
        }
    }

    private abstract class FactoryUseCheck(SdkResourceDeclarationRegistry registry, NameBinding binding) : SyntaxWalker
    {
        protected SdkResourceDeclarationRegistry Registry { get; } = registry;
        protected NameBinding Binding { get; } = binding;
        private ExpressionSyntax? statement;

        protected override void VisitExpressionStatement(ExpressionStatementSyntax node)
        {
            var previous = statement;
            statement = node.Expression;
            base.VisitExpressionStatement(node);
            statement = previous;
        }

        protected void CheckFactoryUse(ExpressionSyntax call, FunctionSyntax? function)
        {
            if (function is null || !SdkResourceDeclarationResolver.TryResolve(function, out var resource, Registry)
                || !resource.DeclaresNamedResource && (!resource.Declaration.Statement || statement == call)
                || !Registry.TryResolveFactoryByResourceId(resource.ResourceId, function.Span, call.Span, out var factory))
            {
                return;
            }

            // Namespace lowering renames even the receiver of the bound call. Quote the invocation through its
            // method name. A generated call, such as a union projection's call on each case, has no invocation
            // in the source. Point to the name of the implementation that declares the resource.
            var written = Binding.BoundNodeOf(call) ?? Binding.BoundNodeOf(function);
            var location = written is FunctionSyntax ? written.NameSpan : written?.Span ?? function.Span;
            var name = written?.NameSpan.Document is { } source
                ? source.Text[location.Start..(written.NameSpan.Start + written.NameSpan.Length)]
                : factory.Factory;
            // The receiver of an instance method is not in scope at top level.
            var instance = Binding.SymbolOf(function)?.Kind == NameSymbolKind.Method || function.Parameters.FirstOrDefault() is { IsReceiver: true };
            var initializer = instance ? factory.Factory : name;
            throw Diagnostics.Error(location, DiagnosticCodes.ResourceSymbolUse,
                $"'{name}' must initialize a resource declaration. Write '{factory.DeclarationType} Name = {initializer}(...);' at top level and use 'Name' to refer to it.");
        }
    }

    public static ResourceBoundProgram Bind(
        ProgramSyntax program,
        SdkResourceDeclarationRegistry registry,
        IReadOnlyDictionary<string, SdkResourceDeclarationBinder> binders,
        NameBinding binding,
        string? baseDirectory,
        string targetId,
        IReadOnlyList<SdkRequirementEffectMetadata>? requirementEffects = null)
    {
        var handles = new List<SdkResourceHandle>();
        var resources = new List<SdkTypedResourceDeclaration>();
        var spans = new Dictionary<string, SourceSpan>(StringComparer.Ordinal);
        var symbols = new HashSet<string>(program.Constants.Select(constant => constant.Name), StringComparer.Ordinal);
        // Besides resources, the top level declares only const arrays, which the language places in ROM, and static
        // fields, whose storage the compiler owns.
        foreach (var declaration in program.TopLevelDeclarations.Where(declaration => !declaration.IsConstArray && !program.IsStaticField(declaration.Name)))
        {
            var contract = ResolveFactory(declaration, program, registry) ?? throw Uninitialized(declaration);

            ValidateResourceName(declaration);
            if (!symbols.Add(declaration.Name))
            {
                throw Diagnostics.Error(declaration.Span, DiagnosticCodes.ResourceDeclaration, $"Resource symbol '{declaration.Name}' is declared more than once.");
            }

            if (!string.Equals(declaration.Type, contract.DeclarationType, StringComparison.Ordinal))
            {
                throw Diagnostics.Error(declaration.Span, DiagnosticCodes.ResourceDeclaration,
                    $"Resource declaration '{declaration.Name}' must use type '{contract.DeclarationType}' for factory '{contract.Factory}'.");
            }

            var resource = BindResource(declaration, contract, SdkResourceSymbol.TopLevelOwnerPath, registry, binders, program.Declarations, binding, baseDirectory, targetId);
            handles.Add(resource.Handle);
            resources.Add(resource);
            spans[declaration.Name] = declaration.Span;
        }

        var runtimeProgram = new LexicalResourceRewriter(program, registry, binders, handles, resources, spans, binding, baseDirectory, targetId).RewriteAndErase();
        var consumerBindings = SdkRequirementBindingResolver.Resolve(runtimeProgram, requirementEffects ?? [], registry);
        ValidateHandleUses(runtimeProgram, registry, handles, consumerBindings, binding);

        return new ResourceBoundProgram(runtimeProgram, handles, resources, spans);
    }

    private sealed class LexicalResourceRewriter
    {
        private readonly ProgramSyntax program;
        private readonly SdkResourceDeclarationRegistry registry;
        private readonly IReadOnlyDictionary<string, SdkResourceDeclarationBinder> binders;
        private readonly List<SdkResourceHandle> handles;
        private readonly List<SdkTypedResourceDeclaration> resources;
        private readonly Dictionary<string, SourceSpan> spans;
        private readonly Dictionary<string, FunctionSyntax> functions;
        private readonly HashSet<string> resourceTypes;
        private readonly NameBinding binding;
        private readonly string? baseDirectory;
        private readonly string targetId;
        private readonly Stack<Dictionary<string, SdkResourceHandle?>> lexicalScopes = [];

        public LexicalResourceRewriter(
            ProgramSyntax program,
            SdkResourceDeclarationRegistry registry,
            IReadOnlyDictionary<string, SdkResourceDeclarationBinder> binders,
            List<SdkResourceHandle> handles,
            List<SdkTypedResourceDeclaration> resources,
            Dictionary<string, SourceSpan> spans,
            NameBinding binding,
            string? baseDirectory,
            string targetId)
        {
            this.program = program;
            this.registry = registry;
            this.binders = binders;
            this.handles = handles;
            this.resources = resources;
            this.spans = spans;
            this.binding = binding;
            this.baseDirectory = baseDirectory;
            this.targetId = targetId;
            functions = program.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
            resourceTypes = registry.ResourceFactoryContracts
                .Select(contract => contract.DeclarationType)
                .ToHashSet(StringComparer.Ordinal);
        }

        public ProgramSyntax RewriteAndErase()
        {
            ValidateStorageContracts();
            var globals = handles.ToDictionary(handle => handle.Name, StringComparer.Ordinal);
            var rewrittenFunctions = new List<FunctionSyntax>(program.Functions.Count);
            foreach (var function in program.Functions)
            {
                var functionScope = globals.ToDictionary(
                    pair => pair.Key,
                    pair => (SdkResourceHandle?)pair.Value,
                    StringComparer.Ordinal);
                foreach (var parameter in function.Parameters)
                {
                    ValidateSourceIdentifier(parameter, parameter.Name);
                    functionScope[parameter.Name] = null;
                }

                lexicalScopes.Push(functionScope);
                var block = RewriteBlock(
                    function.Block,
                    $"function:{function.Name}/block",
                    allowResourceDeclarations: LanguageFrontend.IsEntry(function));
                lexicalScopes.Pop();
                rewrittenFunctions.Add(function.WithBlock(block));
            }

            return program.With(
                topLevelDeclarations: program.TopLevelDeclarations.Where(declaration => declaration.IsConstArray || program.IsStaticField(declaration.Name)).ToList(),
                functions: rewrittenFunctions);
        }

        private BlockSyntax RewriteBlock(BlockSyntax block, string lexicalOwnerPath, bool allowResourceDeclarations) =>
            RewriteBlockCore(block, lexicalOwnerPath, allowResourceDeclarations).From(block);

        private BlockSyntax RewriteBlockCore(
            BlockSyntax block,
            string lexicalOwnerPath,
            bool allowResourceDeclarations)
        {
            var localScope = new Dictionary<string, SdkResourceHandle?>(StringComparer.Ordinal);
            lexicalScopes.Push(localScope);
            try
            {
                var statements = new List<StatementSyntax>(block.Statements.Count);
                for (var index = 0; index < block.Statements.Count; index++)
                {
                    var statement = block.Statements[index];
                    if (statement is DeclarationSyntax declaration
                        && ResolveFactory(declaration, program, registry) is { } contract)
                    {
                        if (!allowResourceDeclarations
                                || !registry.TryResolve(contract.ResourceId, out var resourceDescriptor)
                                || !resourceDescriptor.Declaration.BlockLocal)
                        {
                            throw UnsupportedScopedFactory(declaration, contract, registry);
                        }

                        BindLocalResource(declaration, contract, lexicalOwnerPath, localScope);
                        continue;
                    }

                    var rewritten = RewriteStatement(
                        statement,
                        $"{lexicalOwnerPath}/statement:{index}",
                        allowResourceDeclarations);
                    statements.Add(rewritten);
                    switch (statement)
                    {
                        case DeclarationSyntax runtimeDeclaration:
                            ValidateSourceIdentifier(runtimeDeclaration, runtimeDeclaration.Name);
                            if (resourceTypes.Contains(runtimeDeclaration.Type))
                            {
                                throw Diagnostics.Error(runtimeDeclaration.Span, DiagnosticCodes.ResourceSymbolUse,
                                    $"Resource type '{runtimeDeclaration.Type}' is compile-time only and cannot be stored in local '{LanguageFrontend.SpellLocal(program, runtimeDeclaration.Name)}'.");
                            }

                            localScope[runtimeDeclaration.Name] = null;
                            break;
                        case ConstDeclarationSyntax constant:
                            ValidateSourceIdentifier(constant, constant.Name);
                            localScope[constant.Name] = null;
                            break;
                    }
                }

                return block.WithStatements(statements);
            }
            finally
            {
                lexicalScopes.Pop();
            }
        }

        private StatementSyntax RewriteStatement(StatementSyntax statement, string structuralPath, bool allowResourceDeclarations) =>
            RewriteStatementCore(statement, structuralPath, allowResourceDeclarations).From(statement);

        private StatementSyntax RewriteStatementCore(
            StatementSyntax statement,
            string structuralPath,
            bool allowResourceDeclarations)
        {
            switch (statement)
            {
                case BlockSyntax nestedBlock:
                    return RewriteBlock(nestedBlock, $"{structuralPath}/block", allowResourceDeclarations);
                case IfElseSyntax branch:
                    return new IfElseSyntax(
                        RewriteExpression(branch.Condition),
                        RewriteBlock(branch.ThenBlock, $"{structuralPath}/then", allowResourceDeclarations: false),
                        branch.ElseBlock.HasValue
                            ? Maybe.From(RewriteBlock(branch.ElseBlock.Value, $"{structuralPath}/else", allowResourceDeclarations: false))
                            : Maybe<BlockSyntax>.None);
                case WhileSyntax loop:
                    return new WhileSyntax(
                        RewriteExpression(loop.Condition),
                        RewriteBlock(loop.Body, $"{structuralPath}/while", allowResourceDeclarations: false));
                case DoWhileSyntax loop:
                    return new DoWhileSyntax(
                        RewriteBlock(loop.Body, $"{structuralPath}/do", allowResourceDeclarations: false),
                        RewriteExpression(loop.Condition));
                case RangeForSyntax loop:
                    return RewriteRangeFor(loop, structuralPath);
                case ForSyntax loop:
                    return RewriteFor(loop, structuralPath);
                case SwitchSyntax switchSyntax:
                    return RewriteSwitch(switchSyntax, structuralPath);
                case DeclarationSyntax declaration when ResolveFactory(declaration, program, registry) is { } contract:
                    throw UnsupportedScopedFactory(declaration, contract, registry);
                default:
                    return (StatementSyntax)new ResourceReferenceRewriter(this).Rewrite(statement);
            }
        }

        private RangeForSyntax RewriteRangeFor(RangeForSyntax loop, string structuralPath)
        {
            var start = RewriteExpression(loop.Start);
            var end = RewriteExpression(loop.End);
            lexicalScopes.Push(new Dictionary<string, SdkResourceHandle?>(StringComparer.Ordinal)
            {
                [loop.Identifier] = null,
            });
            try
            {
                return loop.With(start: start, end: end, body: RewriteBlock(loop.Body, $"{structuralPath}/range-for", allowResourceDeclarations: false));
            }
            finally
            {
                lexicalScopes.Pop();
            }
        }

        private ForSyntax RewriteFor(ForSyntax loop, string structuralPath)
        {
            lexicalScopes.Push(new Dictionary<string, SdkResourceHandle?>(StringComparer.Ordinal));
            try
            {
                Maybe<StatementSyntax> initializer = Maybe<StatementSyntax>.None;
                if (loop.Initializer.HasValue)
                {
                    var sourceInitializer = loop.Initializer.Value;
                    initializer = Maybe.From(RewriteStatement(
                        sourceInitializer,
                        $"{structuralPath}/initializer",
                        allowResourceDeclarations: false));
                    if (sourceInitializer is DeclarationSyntax declaration)
                    {
                        lexicalScopes.Peek()[declaration.Name] = null;
                    }
                    else if (sourceInitializer is ConstDeclarationSyntax constant)
                    {
                        lexicalScopes.Peek()[constant.Name] = null;
                    }
                }

                return new ForSyntax(
                    initializer,
                    loop.Condition.HasValue ? Maybe.From(RewriteExpression(loop.Condition.Value)) : Maybe<ExpressionSyntax>.None,
                    loop.Increment.HasValue ? Maybe.From(RewriteExpression(loop.Increment.Value)) : Maybe<ExpressionSyntax>.None,
                    RewriteBlock(loop.Body, $"{structuralPath}/for", allowResourceDeclarations: false));
            }
            finally
            {
                lexicalScopes.Pop();
            }
        }

        private SwitchSyntax RewriteSwitch(SwitchSyntax switchSyntax, string structuralPath)
        {
            var subject = RewriteExpression(switchSyntax.Subject);
            var cases = switchSyntax.Cases
                .Select((switchCase, index) => new SwitchCaseSyntax(
                    switchCase.Patterns
                        .Select(RewriteSwitchPattern)
                        .ToList(),
                    RewriteBlock(switchCase.Block, $"{structuralPath}/case:{index}", allowResourceDeclarations: false)).From(switchCase))
                .ToList();
            var defaultBlock = switchSyntax.DefaultBlock.HasValue
                ? Maybe.From(RewriteBlock(switchSyntax.DefaultBlock.Value, $"{structuralPath}/default", allowResourceDeclarations: false))
                : Maybe<BlockSyntax>.None;
            return new SwitchSyntax(subject, cases, defaultBlock);
        }

        private SwitchCasePatternSyntax RewriteSwitchPattern(SwitchCasePatternSyntax pattern)
        {
            if (pattern.TypePattern.HasValue)
            {
                return pattern;
            }

            var start = RewriteExpression(pattern.Start);
            return pattern.End.HasValue
                ? new SwitchCasePatternSyntax(start, RewriteExpression(pattern.End.Value))
                : new SwitchCasePatternSyntax(start);
        }

        private void BindLocalResource(
            DeclarationSyntax declaration,
            SdkResourceFactoryContract contract,
            string lexicalOwnerPath,
            IDictionary<string, SdkResourceHandle?> localScope)
        {
            ValidateLocalResourceName(declaration);
            if (!string.Equals(declaration.Type, contract.DeclarationType, StringComparison.Ordinal))
            {
                throw Diagnostics.Error(declaration.Span, DiagnosticCodes.ResourceDeclaration,
                    $"Resource declaration '{declaration.Name}' must use type '{contract.DeclarationType}' for factory '{contract.Factory}'.");
            }

            var resource = BindResource(declaration, contract, lexicalOwnerPath, registry, binders, program.Declarations, binding, baseDirectory, targetId);
            handles.Add(resource.Handle);
            resources.Add(resource);
            spans.TryAdd(declaration.Name, declaration.Span);
            localScope.Add(declaration.Name, resource.Handle);
        }

        private ExpressionSyntax RewriteExpression(ExpressionSyntax expression) =>
            (ExpressionSyntax)new ResourceReferenceRewriter(this).Rewrite(expression);

        private bool TryResolveVisible(string identifier, out SdkResourceHandle handle)
        {
            foreach (var scope in lexicalScopes)
            {
                if (!scope.TryGetValue(identifier, out var candidate))
                {
                    continue;
                }

                handle = candidate!;
                return candidate is not null;
            }

            handle = null!;
            return false;
        }

        private void ValidateStorageContracts()
        {
            foreach (var constant in program.Constants)
            {
                ValidateSourceIdentifier(constant, constant.Name);
            }

            foreach (var structure in program.Structs)
            {
                foreach (var field in structure.Fields.Where(field => resourceTypes.Contains(field.Type)))
                {
                    throw Diagnostics.Error(field.Span, DiagnosticCodes.ResourceSymbolUse,
                        $"Resource type '{field.Type}' is compile-time only and cannot be stored in field '{structure.Name}.{field.Name}'.");
                }
            }

            foreach (var field in program.TopLevelDeclarations.Where(field => program.IsStaticField(field.Name) && resourceTypes.Contains(field.Type)))
            {
                var name = LanguageFrontend.VariableSpelling(program.Functions, program.Structs, program.Declarations)(field.Name);
                throw Diagnostics.Error(field.Span, DiagnosticCodes.ResourceSymbolUse,
                    $"Resource type '{field.Type}' is compile-time only and cannot be stored in static field '{name}'.");
            }

            foreach (var function in program.Functions)
            {
                if (resourceTypes.Contains(function.Type))
                {
                    throw Diagnostics.Error(function.Span, DiagnosticCodes.ResourceSymbolUse,
                        $"Resource type '{function.Type}' is compile-time only and cannot be returned by function '{function.Name}'.");
                }

                foreach (var parameter in function.Parameters.Where(parameter => resourceTypes.Contains(parameter.Type)))
                {
                    throw Diagnostics.Error(parameter.Span, DiagnosticCodes.ResourceSymbolUse,
                        $"Resource type '{parameter.Type}' is compile-time only and cannot be stored in parameter '{function.Name}.{parameter.Name}'.");
                }
            }
        }

        private static void ValidateSourceIdentifier(Syntax at, string identifier)
        {
            if (identifier.StartsWith(SdkResourceSymbol.Prefix, StringComparison.Ordinal))
            {
                throw Diagnostics.Error(at.Span, DiagnosticCodes.ResourceSymbolUse,
                    $"Identifier '{identifier}' uses the compiler-reserved resource-symbol prefix '{SdkResourceSymbol.Prefix}'.");
            }
        }

        // The block-local types are those of the resources a block of Main may declare (BlockLocal).
        private static CompilerDiagnosticException UnsupportedScopedFactory(DeclarationSyntax declaration, SdkResourceFactoryContract contract, SdkResourceDeclarationRegistry registry)
        {
            var local = registry.Descriptors.Where(descriptor => descriptor.Declaration.BlockLocal)
                .Select(descriptor => descriptor.Declaration.DeclarationType).Order(StringComparer.Ordinal).ToArray();
            return Diagnostics.Error(declaration.Span, DiagnosticCodes.ResourceDeclaration,
                $"{contract.Factory} may only initialize a top-level {contract.DeclarationType} resource declaration"
                + (local.Length == 0 ? "." : $" or a straight-line block-local {string.Join(" or ", local)} in Main."));
        }

        private sealed class ResourceReferenceRewriter(LexicalResourceRewriter owner) : SyntaxRewriter
        {
            protected override DeclarationSyntax RewriteDeclaration(DeclarationSyntax node)
            {
                ValidateSourceIdentifier(node, node.Name);
                if (owner.resourceTypes.Contains(node.Type))
                {
                    throw Diagnostics.Error(node.Span, DiagnosticCodes.ResourceSymbolUse,
                        $"Resource type '{node.Type}' is compile-time only and cannot be stored in local '{LanguageFrontend.SpellLocal(owner.program, node.Name)}'.");
                }

                return base.RewriteDeclaration(node);
            }

            protected override ConstDeclarationSyntax RewriteConstDeclaration(ConstDeclarationSyntax node)
            {
                ValidateSourceIdentifier(node, node.Name);
                return base.RewriteConstDeclaration(node);
            }

            protected override TransientCaptureExpressionSyntax RewriteTransientCaptureExpression(
                TransientCaptureExpressionSyntax node)
            {
                var captureScope = new Dictionary<string, SdkResourceHandle?>(StringComparer.Ordinal);
                owner.lexicalScopes.Push(captureScope);
                try
                {
                    var captures = new List<DeclarationSyntax>(node.Captures.Count);
                    foreach (var capture in node.Captures)
                    {
                        captures.Add(RewriteDeclaration(capture));
                        captureScope[capture.Name] = null;
                    }

                    return new TransientCaptureExpressionSyntax(
                        captures,
                        (ExpressionSyntax)Rewrite(node.Expression));
                }
                finally
                {
                    owner.lexicalScopes.Pop();
                }
            }

            protected override BoundArgumentsExpressionSyntax RewriteBoundArgumentsExpression(
                BoundArgumentsExpressionSyntax node)
            {
                var boundScope = new Dictionary<string, SdkResourceHandle?>(StringComparer.Ordinal);
                owner.lexicalScopes.Push(boundScope);
                try
                {
                    var bindings = new List<StatementSyntax>(node.Bindings.Count);
                    foreach (var binding in node.Bindings)
                    {
                        bindings.Add((StatementSyntax)Rewrite(binding));
                        if (binding is DeclarationSyntax declaration)
                        {
                            boundScope[declaration.Name] = null;
                        }
                    }

                    return new BoundArgumentsExpressionSyntax(
                        bindings,
                        (ExpressionSyntax)Rewrite(node.Expression)).From(node);
                }
                finally
                {
                    owner.lexicalScopes.Pop();
                }
            }

            protected override IdentifierSyntax RewriteIdentifier(IdentifierSyntax node)
            {
                ValidateSourceIdentifier(node, node.Identifier);
                return owner.TryResolveVisible(node.Identifier, out var handle)
                    ? new IdentifierSyntax(handle.Symbol)
                    : node;
            }

            protected override IdentifierLValue RewriteIdentifierLValue(IdentifierLValue node)
            {
                ValidateSourceIdentifier(node, node.Identifier);
                return owner.TryResolveVisible(node.Identifier, out var handle)
                    ? new IdentifierLValue(handle.Symbol)
                    : node;
            }

            protected override FunctionCall RewriteFunctionCall(FunctionCall node)
            {
                if (owner.functions.TryGetValue(node.Name, out var function)
                    && !function.IsExtern
                    && !owner.registry.IsInFactoryPackage(function.Span)
                    && !SdkResourceDeclarationResolver.TryResolve(function, out _, owner.registry))
                {
                    foreach (var argument in node.Parameters)
                    {
                        if (SdkRequirementBindingResolver.TryGetTransparentIdentifier(argument, out var identifier)
                            && owner.TryResolveVisible(identifier.Identifier, out var handle)
                            && IsBlockLocal(handle))
                        {
                            throw Diagnostics.Error(argument.Span, DiagnosticCodes.ResourceSymbolUse,
                                $"Resource symbol '{handle.Name}' is compile-time only and cannot be passed through function parameter '{function.Name}'.");
                        }
                    }
                }

                return base.RewriteFunctionCall(node);
            }

            private static bool IsBlockLocal(SdkResourceHandle handle) =>
                handle.LexicalOwnerPath is not SdkResourceSymbol.TopLevelOwnerPath;
        }
    }

    private static void ValidateHandleUses(
        ProgramSyntax program,
        SdkResourceDeclarationRegistry registry,
        IReadOnlyList<SdkResourceHandle> handles,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, SdkRequirementConsumerBinding>> consumerBindings,
        NameBinding binding)
    {
        var handleIndex = handles
            .Where(handle => registry.TryResolveFactoryByResourceId(
                handle.PackageImportPath,
                handle.ResourceId,
                out _))
            .ToDictionary(handle => handle.Symbol, StringComparer.Ordinal);
        var check = new HandleUseCheck(
            program.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal),
            registry,
            handleIndex,
            consumerBindings,
            binding);
        // The lexical rewriter renames handle uses in function bodies only, to symbols no source can declare, so every
        // identifier there that names a handle's symbol is a use of that handle.
        foreach (var function in program.Functions)
        {
            check.Visit(function.Block);
        }
    }

    // A handle may only be written as an argument whose parameter consumes its resource.
    private sealed class HandleUseCheck(
        IReadOnlyDictionary<string, FunctionSyntax> functions,
        SdkResourceDeclarationRegistry registry,
        IReadOnlyDictionary<string, SdkResourceHandle> handles,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, SdkRequirementConsumerBinding>> consumerBindings,
        NameBinding binding) : FactoryUseCheck(registry, binding)
    {
        protected override void VisitIdentifier(IdentifierSyntax node)
        {
            if (handles.TryGetValue(node.Identifier, out var handle))
            {
                ValidateHandleReference(Registry, node, handle, expectedResourceId: null, expectedPackageImportPath: null);
            }
        }

        protected override void VisitIdentifierLValue(IdentifierLValue node)
        {
            if (handles.TryGetValue(node.Identifier, out var handle))
            {
                throw Diagnostics.Error(node.Span, DiagnosticCodes.ResourceSymbolUse,
                    $"Resource symbol '{handle.Name}' is a {handle.DeclarationType}: pass it where a call takes a {handle.DeclarationType}, store it in a {handle.DeclarationType} field, local or parameter, or compare it with one.");
            }
        }

        protected override void VisitFunctionCall(FunctionCall node)
        {
            var function = functions.GetValueOrDefault(node.Name);
            CheckFactoryUse(node, function);
            var consumers = SdkRequirementBindingResolver.ConsumersOf(node, function, consumerBindings);
            foreach (var (argument, consumer) in node.Parameters.Zip(consumers))
            {
                var value = argument is NamedArgumentSyntax named ? named.Expression : argument;
                if (value is IdentifierSyntax identifier && handles.TryGetValue(identifier.Identifier, out var handle))
                {
                    ValidateHandleReference(Registry, identifier, handle, consumer?.ResourceId, consumer?.PackageImportPath);
                }
                else
                {
                    Visit(argument);
                }
            }
        }
    }

    private static void ValidateHandleReference(
        SdkResourceDeclarationRegistry registry,
        IdentifierSyntax use,
        SdkResourceHandle handle,
        string? expectedResourceId,
        string? expectedPackageImportPath)
    {
        if (expectedResourceId is null)
        {
            throw Diagnostics.Error(use.Span, DiagnosticCodes.ResourceSymbolUse,
                $"Resource symbol '{handle.Name}' is a {handle.DeclarationType}: pass it where a call takes a {handle.DeclarationType}, store it in a {handle.DeclarationType} field, local or parameter, or compare it with one.");
        }

        if (!string.Equals(handle.ResourceId, expectedResourceId, StringComparison.Ordinal)
            || expectedPackageImportPath is not null
            && !string.Equals(handle.PackageImportPath, expectedPackageImportPath, StringComparison.Ordinal))
        {
            throw registry.UnknownResource(use.Span, expectedResourceId, handle.Name);
        }
    }

    // The library's binder of the declaration's resource makes its typed declaration from the host's view of it.
    private static SdkTypedResourceDeclaration BindResource(
        DeclarationSyntax declaration,
        SdkResourceFactoryContract contract,
        string lexicalOwnerPath,
        SdkResourceDeclarationRegistry registry,
        IReadOnlyDictionary<string, SdkResourceDeclarationBinder> binders,
        IReadOnlyList<DeclarationSymbol> declarations,
        NameBinding binding,
        string? baseDirectory,
        string targetId)
    {
        if (!binders.TryGetValue(contract.ResourceId, out var bind))
        {
            throw Diagnostics.Error(FactorySpan(declaration), DiagnosticCodes.ResourceDeclaration,
                $"{contract.Factory} declares resource '{contract.ResourceId}', which no compile-time library binds: a plugin may declare a named resource only for a library that binds it.");
        }

        var handle = HandleOf(declaration, contract, lexicalOwnerPath);
        return bind(new SdkResourceDeclaration(declaration, contract, handle, registry, declarations, binding, baseDirectory, targetId));
    }

    internal static SdkResourceHandle TopLevelHandleOf(DeclarationSyntax declaration, SdkResourceFactoryContract contract) =>
        HandleOf(declaration, contract, SdkResourceSymbol.TopLevelOwnerPath);

    private static SdkResourceHandle HandleOf(DeclarationSyntax declaration, SdkResourceFactoryContract contract, string lexicalOwnerPath) =>
        new(declaration.Name, contract.ResourceId, contract.DeclarationType, contract.PackageImportPath, lexicalOwnerPath);

    /// <summary>
    /// The declaration the compiler writes for the resource a statement loads, <c>Scene.Load("level.tmj");</c>, as C#
    /// writes the declaration its top-level statements run in: of the resource's declaration type, named by the call with
    /// its file (<see cref="StatementHandle"/>), and initialized by the author's call, so each reader of a declared
    /// resource reads it (#4946). Null for a call of no factory with a file, or one that names its file by no constant
    /// string, which the static setup reports.
    /// </summary>
    public static DeclarationSyntax? StatementDeclaration(ExpressionSyntax call, NameBinding binding, SdkResourceDeclarationRegistry registry)
    {
        if (binding.SymbolOf(call) is not { Declarations: [{ Node: FunctionSyntax function }, ..] }
            || !SdkResourceDeclarationResolver.TryResolve(function, out var descriptor, registry)
            || !descriptor.Declaration.Statement
            || !registry.TryResolveFactoryByResourceId(descriptor.ResourceId, function.Span, call.Span, out var contract)
            || AssetPathArgument(call, contract) is not { } argument
            || LanguageFrontend.ConstantValue(argument, binding) is not string path)
        {
            return null;
        }

        return new DeclarationSyntax(contract.DeclarationType, StatementHandle(contract, path).Name, Maybe<ExpressionSyntax>.From(call)).From(call).Generated();
    }

    /// <summary>
    /// The handle of the resource a statement loads from <paramref name="declaredPath"/>: a top-level one, named by its
    /// call as written, <c>Scene.Load("level.tmj")</c>, a name no source declaration can take.
    /// </summary>
    public static SdkResourceHandle StatementHandle(SdkResourceFactoryContract contract, string declaredPath) =>
        new($"{contract.Factory}(\"{declaredPath}\")", contract.ResourceId, contract.DeclarationType, contract.PackageImportPath);

    // The argument a call gives its factory's asset path operand, as a declaration's factory call gives it
    // (MapFactoryOperands): none for a factory with no file, or a call whose arguments fit none of its forms.
    private static ExpressionSyntax? AssetPathArgument(ExpressionSyntax call, SdkResourceFactoryContract contract)
    {
        var arguments = CallArguments(call);
        return contract.Forms.FirstOrDefault(candidate => AcceptsArity(candidate, arguments.Count)) is { } form
            && form.Operands.FirstOrDefault(operand => operand.Role == SdkResourceFactoryOperandRole.AssetPath) is { } path
                ? MapFactoryOperands(arguments, form, contract.Factory, contract).GetValueOrDefault(path.Name)
                : null;
    }

    /// <summary>
    /// The author's error of a top-level variable that no resource factory call initializes, at its declaration: the
    /// language makes every top-level variable a resource.
    /// </summary>
    internal static CompilerDiagnosticException Uninitialized(DeclarationSyntax declaration) =>
        Diagnostics.Error(declaration.Span, DiagnosticCodes.ResourceDeclaration,
            $"Top-level declaration '{declaration.Name}' must initialize a registered compile-time resource factory.");

    internal static SourceSpan FactorySpan(DeclarationSyntax declaration) =>
        declaration.Initialization.HasValue ? declaration.Initialization.Value.Span : declaration.Span;

    /// <summary>
    /// The file a resource declaration names: the value of its factory's asset path operand, read over the bind's names.
    /// One that is missing, not a compile-time constant string or blank is an error at that operand, which names the
    /// declaration as <paramref name="kind"/>.
    /// </summary>
    internal static string AssetPath(DeclarationSyntax declaration, SdkResourceFactoryContract contract, string kind, NameBinding binding) =>
        StringOperand(declaration, contract, SdkResourceFactoryOperandRole.AssetPath, kind, binding);

    /// <summary>
    /// The value of a declaration's string operand of <paramref name="role"/>, its asset path or a text such as a font's
    /// characters, which must be a compile-time constant string (<see cref="SdkCallReader.StringValue"/>), read over the
    /// bind's names. One that is not, or a blank path, is an error at that operand, and a missing one at the factory call,
    /// naming the declaration as <paramref name="kind"/>.
    /// </summary>
    internal static string StringOperand(
        DeclarationSyntax declaration,
        SdkResourceFactoryContract contract,
        SdkResourceFactoryOperandRole role,
        string kind,
        NameBinding binding)
    {
        var arguments = FactoryArguments(declaration);
        var form = ResolveForm(arguments.Count, declaration, contract);
        var operands = MapFactoryOperands(arguments, form, declaration.Name, contract);
        var operand = form.Operands.SingleOrDefault(candidate => candidate.Role == role);
        var name = operand?.Name ?? "path";
        if (operand is null || !operands.TryGetValue(operand.Name, out var expression))
        {
            throw Diagnostics.Error(FactorySpan(declaration), DiagnosticCodes.ResourceFactoryArguments, $"{kind} '{declaration.Name}' takes its {name} as a compile-time constant string.");
        }

        var text = SdkCallReader.StringValue(expression, $"{kind} '{declaration.Name}' {name}", binding);
        return role == SdkResourceFactoryOperandRole.AssetPath && string.IsNullOrWhiteSpace(text)
            ? throw Diagnostics.Error(expression.Span, DiagnosticCodes.ResourceFactoryArguments, $"{kind} '{declaration.Name}' {name} must not be empty.")
            : text;
    }

    internal static IReadOnlyList<ExpressionSyntax> FactoryArguments(DeclarationSyntax declaration) =>
        CallArguments(declaration.Initialization.Value);

    private static IReadOnlyList<ExpressionSyntax> CallArguments(ExpressionSyntax call)
    {
        return call switch
        {
            FunctionCall functionCall => functionCall.Parameters.ToList(),
            QualifiedCallSyntax qualifiedCall => qualifiedCall.Parameters.ToList(),
            _ => [],
        };
    }

    internal static SdkResourceFactoryForm ResolveForm(
        int argumentCount,
        DeclarationSyntax declaration,
        SdkResourceFactoryContract contract)
    {
        var form = contract.Forms.FirstOrDefault(candidate => AcceptsArity(candidate, argumentCount));
        if (form is null)
        {
            throw Diagnostics.Error(FactorySpan(declaration), DiagnosticCodes.ResourceFactoryArguments,
                $"{contract.Factory} for '{declaration.Name}' expects {FormatArities(contract.Forms)} arguments; got {argumentCount}.");
        }

        return form;
    }

    private static bool AcceptsArity(SdkResourceFactoryForm form, int argumentCount)
    {
        return form.Operands.LastOrDefault()?.IsVariadic == true
            ? argumentCount >= form.Operands.Count
            : argumentCount == form.Operands.Count;
    }

    internal static Dictionary<string, ExpressionSyntax> MapFactoryOperands(
        IReadOnlyList<ExpressionSyntax> arguments,
        SdkResourceFactoryForm form,
        string resourceName,
        SdkResourceFactoryContract contract)
    {
        var operands = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        var positionalIndex = 0;
        foreach (var argument in arguments)
        {
            if (argument is NamedArgumentSyntax named)
            {
                if (!form.Operands.Any(operand => string.Equals(operand.Name, named.Name, StringComparison.Ordinal))
                    || !operands.TryAdd(named.Name, named.Expression))
                {
                    throw Diagnostics.Error(named.Span, DiagnosticCodes.ResourceFactoryArguments,
                        $"{contract.Factory} for '{resourceName}' has an invalid or repeated named argument '{named.Name}'.");
                }

                continue;
            }

            while (positionalIndex < form.Operands.Count && operands.ContainsKey(form.Operands[positionalIndex].Name))
            {
                positionalIndex++;
            }

            if (positionalIndex >= form.Operands.Count)
            {
                throw Diagnostics.Error(argument.Span, DiagnosticCodes.ResourceFactoryArguments,
                    $"{contract.Factory} for '{resourceName}' expects {FormatArities(contract.Forms)} arguments; got {arguments.Count}.");
            }

            operands.Add(form.Operands[positionalIndex++].Name, argument);
        }

        return operands;
    }

    private static string FormatArities(IReadOnlyList<SdkResourceFactoryForm> forms)
    {
        var fixedArities = forms
            .Where(form => form.Operands.LastOrDefault()?.IsVariadic != true
                && !forms.Any(other => other.Operands.LastOrDefault()?.IsVariadic == true && AcceptsArity(other, form.Operands.Count)))
            .Select(form => form.Operands.Count)
            .Distinct()
            .Order()
            .Select(arity => arity.ToString(CultureInfo.InvariantCulture));
        var variadicArities = forms
            .Where(form => form.Operands.LastOrDefault()?.IsVariadic == true)
            .Select(form => $"{form.Operands.Count}+")
            .Distinct();
        var arities = fixedArities.Concat(variadicArities).ToArray();
        return arities.Length switch
        {
            0 => "no",
            1 => arities[0],
            2 => $"{arities[0]} or {arities[1]}",
            _ => $"{string.Join(", ", arities[..^1])}, or {arities[^1]}",
        };
    }

    /// <summary>
    /// The factory a declaration of the program as its author wrote it calls, found through the bind's symbol for its
    /// initializer's call, as <see cref="ResolveFactory"/> finds it once aggregates are lowered; null for a declaration that no
    /// factory call initializes.
    /// </summary>
    internal static (SdkResourceFactoryContract Contract, string ResourceId)? BoundFactory(
        DeclarationSyntax declaration,
        NameBinding binding,
        SdkResourceDeclarationRegistry registry)
    {
        var symbol = declaration.Initialization.HasValue ? binding.SymbolOf(declaration.Initialization.Value) : null;
        return symbol is { Declarations: [{ Node: FunctionSyntax function }, ..] }
            && SdkResourceDeclarationResolver.TryResolve(function, out var descriptor, registry)
            && registry.TryResolveFactoryByResourceId(descriptor.ResourceId, function.Span, declaration.Span, out var contract)
                ? (contract, descriptor.ResourceId)
                : null;
    }

    // A let stays immutable when inference gives it a type. It still cannot declare a resource.
    private static ExpressionSyntax? FactoryInitializer(DeclarationSyntax declaration) =>
        !declaration.IsImmutable && !declaration.ArrayLength.HasValue && declaration.Initialization.HasValue
            ? declaration.Initialization.Value : null;

    internal static SdkResourceFactoryContract? ResolveFactory(
        DeclarationSyntax declaration,
        ProgramSyntax program,
        SdkResourceDeclarationRegistry registry)
        => FactoryInitializer(declaration) switch
        {
            QualifiedCallSyntax qualifiedCall when registry.TryResolveFactory(
                $"{qualifiedCall.Qualifier}.{qualifiedCall.Method}", qualifiedCall.Span, out var contract) => contract,
            FunctionCall functionCall when program.Functions.FirstOrDefault(
                    function => string.Equals(function.Name, functionCall.Name, StringComparison.Ordinal)) is { } function
                && SdkResourceDeclarationResolver.TryResolve(function, out var descriptor, registry)
                && registry.TryResolveFactoryByResourceId(descriptor.ResourceId, function.Span, functionCall.Span, out var contract) => contract,
            _ => null,
        };

    private static void ValidateResourceName(DeclarationSyntax declaration)
    {
        var name = declaration.Name;
        if (name.Length == 0
            || !char.IsUpper(name[0])
            || name.Contains('_')
            || name.Skip(1).Any(character => !char.IsLetterOrDigit(character)))
        {
            throw Diagnostics.Error(declaration.Span, DiagnosticCodes.ResourceDeclaration,
                $"Resource symbol '{name}' must use PascalCase and contain no underscores.");
        }
    }

    private static void ValidateLocalResourceName(DeclarationSyntax declaration)
    {
        var name = declaration.Name;
        if (name.Length == 0
            || !char.IsLower(name[0])
            || name.Contains('_')
            || name.Skip(1).Any(character => !char.IsLetterOrDigit(character)))
        {
            throw Diagnostics.Error(declaration.Span, DiagnosticCodes.ResourceDeclaration,
                $"Block-local resource symbol '{name}' must use camelCase and contain no underscores.");
        }
    }
}
