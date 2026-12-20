namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

public static class SdkCanonicalResourceGuard
{
    public static void Validate(
        ProgramSyntax program,
        SdkResourceDeclarationRegistry resourceDeclarations,
        TargetIntrinsicCatalog targetIntrinsics,
        bool validateTargetIntrinsicCalls,
        IReadOnlyList<SdkRequirementEffectMetadata>? requirementEffects = null)
    {
        new Guard(
            program,
            resourceDeclarations,
            targetIntrinsics,
            validateTargetIntrinsicCalls,
            requirementEffects ?? []).Validate();
    }

    private sealed class Guard : SyntaxWalker
    {
        private readonly ProgramSyntax program;
        private readonly SdkResourceDeclarationRegistry resourceDeclarations;
        private readonly TargetIntrinsicCatalog targetIntrinsics;
        private readonly bool validateTargetIntrinsicCalls;
        private readonly Dictionary<string, FunctionSyntax> functions;
        private readonly SdkResourceHandleResolver handleResolver;
        private readonly HashSet<string> visibleResourceNames;
        private readonly HashSet<string> resourceTypes;
        private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, SdkRequirementConsumerBinding>> consumerBindings;
        private readonly Stack<HashSet<string>> lexicalScopes = [];
        private FunctionSyntax? currentFunction;
        private int canonicalConsumerDepth;

        public Guard(
            ProgramSyntax program,
            SdkResourceDeclarationRegistry resourceDeclarations,
            TargetIntrinsicCatalog targetIntrinsics,
            bool validateTargetIntrinsicCalls,
            IReadOnlyList<SdkRequirementEffectMetadata> requirementEffects)
        {
            this.program = program;
            this.resourceDeclarations = resourceDeclarations;
            this.targetIntrinsics = targetIntrinsics;
            this.validateTargetIntrinsicCalls = validateTargetIntrinsicCalls;
            functions = program.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
            handleResolver = new SdkResourceHandleResolver(resourceDeclarations.ResourceHandles);
            visibleResourceNames = handleResolver.Handles.Select(handle => handle.Name).ToHashSet(StringComparer.Ordinal);
            resourceTypes = resourceDeclarations.ResourceFactoryContracts
                .Select(contract => contract.DeclarationType)
                .ToHashSet(StringComparer.Ordinal);
            consumerBindings = SdkRequirementBindingResolver.Resolve(program, requirementEffects, resourceDeclarations);
        }

        public void Validate()
        {
            foreach (var function in program.Functions)
            {
                Visit(function);
            }
        }

        protected override void VisitFunction(FunctionSyntax node)
        {
            var previousFunction = currentFunction;
            currentFunction = node;
            lexicalScopes.Push(node.Parameters.Select(parameter => parameter.Name).ToHashSet(StringComparer.Ordinal));
            try
            {
                foreach (var parameter in node.Parameters)
                {
                    Visit(parameter);
                }

                foreach (var attribute in node.Attributes)
                {
                    VisitAttribute(attribute);
                }

                Visit(node.Block);
            }
            finally
            {
                lexicalScopes.Pop();
                currentFunction = previousFunction;
            }
        }

        protected override void VisitBlock(BlockSyntax node)
        {
            lexicalScopes.Push([]);
            try
            {
                foreach (var statement in node.Statements)
                {
                    Visit(statement);
                }
            }
            finally
            {
                lexicalScopes.Pop();
            }
        }

        protected override void VisitDeclaration(DeclarationSyntax node)
        {
            var contract = SdkResourceBinder.ResolveFactory(node, program, resourceDeclarations);
            if (resourceTypes.Contains(node.Type) || contract is not null)
            {
                var factory = contract?.Factory ?? node.Type;
                throw new InternalCompilerError(
                    $"Post-bind resource guard found non-erased compile-time declaration '{node.Name}' from '{factory}'.");
            }

            base.VisitDeclaration(node);
            lexicalScopes.Peek().Add(node.Name);
        }

        protected override void VisitConstDeclaration(ConstDeclarationSyntax node)
        {
            base.VisitConstDeclaration(node);
            lexicalScopes.Peek().Add(node.Name);
        }

        protected override void VisitTransientCaptureExpression(TransientCaptureExpressionSyntax node)
        {
            lexicalScopes.Push([]);
            try
            {
                foreach (var capture in node.Captures)
                {
                    if (capture.ArrayLength.HasValue)
                    {
                        ValidateCaptureExpression(capture.Name, capture.ArrayLength.Value);
                        Visit(capture.ArrayLength.Value);
                    }

                    if (capture.Initialization.HasValue)
                    {
                        ValidateCaptureExpression(capture.Name, capture.Initialization.Value);
                        Visit(capture.Initialization.Value);
                    }

                    lexicalScopes.Peek().Add(capture.Name);
                }

                Visit(node.Expression);
            }
            finally
            {
                lexicalScopes.Pop();
            }
        }

        protected override void VisitBoundArgumentsExpression(BoundArgumentsExpressionSyntax node)
        {
            lexicalScopes.Push([]);
            try
            {
                foreach (var binding in node.Bindings)
                {
                    if (binding is DeclarationSyntax declaration)
                    {
                        if (declaration.ArrayLength.HasValue)
                        {
                            ValidateCaptureExpression(declaration.Name, declaration.ArrayLength.Value);
                            Visit(declaration.ArrayLength.Value);
                        }

                        if (declaration.Initialization.HasValue)
                        {
                            ValidateCaptureExpression(declaration.Name, declaration.Initialization.Value);
                            Visit(declaration.Initialization.Value);
                        }

                        lexicalScopes.Peek().Add(declaration.Name);
                    }
                    else
                    {
                        Visit(binding);
                    }
                }

                Visit(node.Expression);
            }
            finally
            {
                lexicalScopes.Pop();
            }
        }

        private void ValidateCaptureExpression(string captureName, ExpressionSyntax expression)
        {
            var detector = new CanonicalResourceDetector(handleResolver);
            detector.Visit(expression);
            if (detector.Handle is { } handle)
            {
                throw new InternalCompilerError(
                    $"Post-bind resource guard found compile-time resource '{handle.Name}' in transient capture '{captureName}'.");
            }
        }

        protected override void VisitFunctionCall(FunctionCall node)
        {
            SdkResourceDeclarationDescriptor? declaredResource = null;
            if (functions.TryGetValue(node.Name, out var function)
                && SdkResourceDeclarationResolver.TryResolve(function, out var resource, resourceDeclarations)
                && resource.DeclaresNamedResource)
            {
                declaredResource = resource;
                var first = node.Parameters.FirstOrDefault();
                if (first is null
                    || !SdkRequirementBindingResolver.TryGetTransparentIdentifier(first, out var identifier))
                {
                    throw ResourceSymbolError(
                        node.Span,
                        $"Post-bind resource guard requires '{node.Name}' to declare its resource with a canonical symbol.");
                }

                resourceDeclarations.ResolveHandle(identifier.Identifier, resource.ResourceId, identifier.Span);
            }

            TargetIntrinsicDescriptor? targetDescriptor = null;
            if (validateTargetIntrinsicCalls
                && functions.TryGetValue(node.Name, out function)
                && function.IsExtern
                && TargetAttributeReader.StringArgument(function, "intrinsic") is { } intrinsic
                && targetIntrinsics.TryResolve(intrinsic, out var descriptor))
            {
                targetDescriptor = descriptor;
                ValidateTargetResourceOperands(descriptor, node);
            }

            var arguments = node.Parameters.ToList();
            var consumers = SdkRequirementBindingResolver.ConsumersOf(node, function, consumerBindings);
            for (var index = 0; index < arguments.Count; index++)
            {
                var argument = arguments[index];
                var consumerBinding = consumers[index];
                var targetOperand = targetDescriptor?.CompileTimeOperands.FirstOrDefault(candidate =>
                    candidate.Slot == index && candidate.Role == TargetIntrinsicOperandRole.AssetRef);
                var expectedResourceId = targetOperand?.ExpectedResourceId ?? consumerBinding?.ResourceId;
                var expectedPackageImportPath = targetOperand is null ? consumerBinding?.PackageImportPath : null;

                VisitArgument(
                    argument,
                    declaredResource is not null && index == 0 || targetOperand is not null,
                    expectedResourceId,
                    expectedPackageImportPath);
            }
        }

        protected override void VisitQualifiedCall(QualifiedCallSyntax node)
        {
            if (resourceDeclarations.TryResolveFactory($"{node.Qualifier}.{node.Method}", node.Span, out var contract))
            {
                throw new InternalCompilerError(
                    $"Post-bind resource guard found reintroduced resource factory call '{contract.Factory}'.");
            }

            foreach (var parameter in node.Parameters)
            {
                VisitArgument(parameter, allowAnyResource: false, expectedResourceId: null, expectedPackageImportPath: null);
            }
        }

        protected override void VisitIdentifier(IdentifierSyntax node) => ValidateIdentifier(node.Identifier, node.Span);

        protected override void VisitIdentifierLValue(IdentifierLValue node) => ValidateIdentifier(node.Identifier, node.Span);

        private void ValidateIdentifier(string identifier, SourceSpan span)
        {
            if (handleResolver.TryResolve(identifier, out var handle))
            {
                if (canonicalConsumerDepth == 0)
                {
                    throw new InternalCompilerError(
                        $"Post-bind resource guard found compile-time resource '{handle.Name}' outside a canonical AssetRef consumer.");
                }

                return;
            }

            if (visibleResourceNames.Contains(identifier)
                && lexicalScopes.All(scope => !scope.Contains(identifier)))
            {
                throw ResourceSymbolError(
                    span,
                    $"Post-bind resource guard found non-canonical reference to resource '{identifier}'.");
            }
        }

        private static CompilerDiagnosticException ResourceSymbolError(SourceSpan span, string message) =>
            Diagnostics.Error(span, DiagnosticCodes.ResourceSymbolUse, message);

        private IReadOnlySet<string> RuntimeIdentifiers() =>
            lexicalScopes.SelectMany(scope => scope).ToHashSet(StringComparer.Ordinal);

        private void VisitArgument(
            ExpressionSyntax argument,
            bool allowAnyResource,
            string? expectedResourceId,
            string? expectedPackageImportPath)
        {
            var detector = new CanonicalResourceDetector(handleResolver);
            detector.Visit(argument);
            if (detector.Handle is null)
            {
                Visit(argument);
                return;
            }

            if (!allowAnyResource && expectedResourceId is null)
            {
                Visit(argument);
                return;
            }

            if (!SdkRequirementBindingResolver.TryGetTransparentIdentifier(argument, out var identifier)
                || !string.Equals(identifier.Identifier, detector.Handle.Symbol, StringComparison.Ordinal))
            {
                throw new InternalCompilerError(
                    $"Post-bind resource guard requires compile-time resource '{detector.Handle.Name}' to remain a direct canonical AssetRef operand.");
            }

            var handle = expectedResourceId is null
                ? detector.Handle
                : resourceDeclarations.ResolveHandle(identifier.Identifier, expectedResourceId, identifier.Span);
            if (expectedPackageImportPath is not null
                && !string.Equals(handle.PackageImportPath, expectedPackageImportPath, StringComparison.Ordinal))
            {
                throw new InternalCompilerError(
                    $"Post-bind resource guard found resource '{handle.Name}' from package '{handle.PackageImportPath}' where package '{expectedPackageImportPath}' is required.");
            }

            canonicalConsumerDepth++;
            try
            {
                Visit(argument);
            }
            finally
            {
                canonicalConsumerDepth--;
            }
        }

        private void ValidateTargetResourceOperands(TargetIntrinsicDescriptor descriptor, FunctionCall call)
        {
            var arguments = call.Parameters.ToList();
            foreach (var operand in descriptor.CompileTimeOperands.Where(candidate =>
                         candidate.Role == TargetIntrinsicOperandRole.AssetRef))
            {
                if (operand.Slot >= arguments.Count
                    || !SdkRequirementBindingResolver.TryGetTransparentIdentifier(arguments[operand.Slot], out var identifier))
                {
                    throw ResourceSymbolError(
                        operand.Slot < arguments.Count ? arguments[operand.Slot].Span : call.Span,
                        $"Post-bind resource guard requires intrinsic '{descriptor.IntrinsicId}' AssetRef operands to use a canonical resource symbol.");
                }

                if (RuntimeIdentifiers().Contains(identifier.Identifier))
                {
                    if (IsPackageFacadeParameter(identifier.Identifier))
                    {
                        continue;
                    }

                    throw ResourceSymbolError(
                        identifier.Span,
                        $"Post-bind resource guard requires intrinsic '{descriptor.IntrinsicId}' AssetRef operands to use a canonical resource symbol; found runtime identifier '{identifier.Identifier}'.");
                }

                if (operand.ExpectedResourceId is null)
                {
                    if (!handleResolver.TryResolve(identifier.Identifier, out _))
                    {
                        throw ResourceSymbolError(
                            identifier.Span,
                            $"Post-bind resource guard found unknown resource reference '{identifier.Identifier}'.");
                    }
                }
                else
                {
                    resourceDeclarations.ResolveHandle(identifier.Identifier, operand.ExpectedResourceId, identifier.Span);
                }
            }
        }

        private bool IsPackageFacadeParameter(string identifier) =>
            currentFunction is not null
            && resourceDeclarations.IsInFactoryPackage(currentFunction.Span)
            && currentFunction.Parameters.Any(parameter => string.Equals(parameter.Name, identifier, StringComparison.Ordinal));

        private sealed class CanonicalResourceDetector(SdkResourceHandleResolver handleResolver) : SyntaxWalker
        {
            public SdkResourceHandle? Handle { get; private set; }

            protected override void VisitIdentifier(IdentifierSyntax node) => Observe(node.Identifier);

            protected override void VisitIdentifierLValue(IdentifierLValue node) => Observe(node.Identifier);

            private void Observe(string identifier)
            {
                if (Handle is null && handleResolver.TryResolve(identifier, out var handle))
                {
                    Handle = handle;
                }
            }
        }
    }
}
