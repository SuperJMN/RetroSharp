namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

internal sealed record SdkRequirementConsumerBinding(
    string PackageImportPath,
    string ParameterName,
    string ResourceId);

public static class SdkRequirementEffectContractValidator
{
    /// <summary>
    /// The effects against the program's externs, and each binding against the factories of the program's plugins and
    /// libraries: a binding names a resource a factory of its own package produces, which the package's manifest or a
    /// loaded plugin of the package declares. A library's binding that names another is an error at the binding in its
    /// manifest; a plugin's, a defect of the plugin.
    /// </summary>
    public static void Validate(
        ProgramSyntax program,
        IReadOnlyList<SdkRequirementEffectMetadata> effects,
        IReadOnlyList<SdkResourceFactoryContract> resourceFactoryContracts)
    {
        ValidateSource(program, effects);
        foreach (var effect in effects)
        {
            foreach (var binding in effect.ValidatedBindings.Where(binding => !resourceFactoryContracts.Any(contract =>
                         string.Equals(contract.PackageImportPath, effect.PackageImportPath, StringComparison.Ordinal)
                         && string.Equals(contract.ResourceId, binding.ResourceId, StringComparison.Ordinal))))
            {
                var message = $"Package '{effect.PackageImportPath}' requirement effect operation '{effect.IntrinsicId}' parameter '{binding.ParameterName}' binds resourceId '{binding.ResourceId}', "
                    + "for which neither the package's manifest nor a loaded plugin of the package declares a factory. "
                    + "Bind the resourceId of one of the package's factories.";
                throw binding.Span.Document is null
                    ? new InternalCompilerError(message)
                    : Diagnostics.Error(binding.Span, DiagnosticCodes.SdkLibraryManifestInvalid, message);
            }
        }
    }

    /// <summary>The effects against the program's externs: each operation's one extern, and the parameters it binds.</summary>
    public static void ValidateSource(
        ProgramSyntax program,
        IReadOnlyList<SdkRequirementEffectMetadata> effects)
    {
        var externsByIntrinsic = program.Functions
            .Where(function => function.IsExtern)
            .Select(function => (Function: function, IntrinsicId: TargetAttributeReader.StringArgument(function, "intrinsic")))
            .Where(item => item.IntrinsicId is not null)
            .GroupBy(item => item.IntrinsicId!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(item => item.Function).ToArray(), StringComparer.Ordinal);

        foreach (var effect in effects
                     .OrderBy(candidate => candidate.PackageImportPath, StringComparer.Ordinal)
                     .ThenBy(candidate => candidate.IntrinsicId, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(effect.PackageImportPath))
            {
                throw new InvalidOperationException(
                    $"Requirement effect operation '{effect.IntrinsicId}' must preserve a non-empty package importPath.");
            }

            if (effect.Bindings is null)
            {
                throw new InvalidOperationException(
                    $"Package '{effect.PackageImportPath}' requirement effect operation '{effect.IntrinsicId}' must declare bindings (use [] when it consumes no resource).");
            }

            if (!externsByIntrinsic.TryGetValue(effect.IntrinsicId, out var declarations))
            {
                throw new InvalidOperationException(
                    $"Package '{effect.PackageImportPath}' requirement effect operation '{effect.IntrinsicId}' is unknown in source extern declarations.");
            }

            if (declarations.Length != 1)
            {
                throw new InvalidOperationException(
                    $"Package '{effect.PackageImportPath}' requirement effect operation '{effect.IntrinsicId}' must have exactly one source extern declaration; found {declarations.Length}.");
            }

            var parameterNames = declarations[0].Parameters
                .Select(parameter => parameter.Name)
                .ToHashSet(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var binding in effect.Bindings)
            {
                if (string.IsNullOrWhiteSpace(binding.ParameterName)
                    || string.IsNullOrWhiteSpace(binding.ResourceId))
                {
                    throw new InvalidOperationException(
                        $"Package '{effect.PackageImportPath}' requirement effect operation '{effect.IntrinsicId}' has a binding with an empty or invalid parameter or resourceId.");
                }

                if (!seen.Add(binding.ParameterName))
                {
                    throw new InvalidOperationException(
                        $"Package '{effect.PackageImportPath}' requirement effect operation '{effect.IntrinsicId}' declares parameter binding '{binding.ParameterName}' more than once.");
                }

                if (!parameterNames.Contains(binding.ParameterName))
                {
                    throw new InvalidOperationException(
                        $"Package '{effect.PackageImportPath}' requirement effect operation '{effect.IntrinsicId}' binds unknown source parameter '{binding.ParameterName}'.");
                }
            }
        }
    }
}

internal static class SdkRequirementBindingResolver
{
    // The parameters of each function that consume a resource: an operation's requirement bindings, the resources a
    // resource call consumes (registry), and each helper's parameters passed on to either.
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, SdkRequirementConsumerBinding>> Resolve(
        ProgramSyntax program,
        IReadOnlyList<SdkRequirementEffectMetadata> effects,
        SdkResourceDeclarationRegistry? registry = null)
    {
        var functions = new Dictionary<string, FunctionSyntax>(StringComparer.Ordinal);
        foreach (var function in program.Functions)
        {
            functions.TryAdd(function.Name, function);
        }
        var effectsByIntrinsic = effects.ToDictionary(effect => effect.IntrinsicId, StringComparer.Ordinal);
        var result = functions.Keys.ToDictionary(
            name => name,
            _ => new Dictionary<string, SdkRequirementConsumerBinding>(StringComparer.Ordinal),
            StringComparer.Ordinal);

        foreach (var function in functions.Values.Where(function => function.IsExtern))
        {
            var intrinsicId = TargetAttributeReader.StringArgument(function, "intrinsic");
            if (intrinsicId is null || !effectsByIntrinsic.TryGetValue(intrinsicId, out var effect))
            {
                continue;
            }

            foreach (var binding in effect.ValidatedBindings)
            {
                result[function.Name].Add(
                    binding.ParameterName,
                    new SdkRequirementConsumerBinding(effect.PackageImportPath, binding.ParameterName, binding.ResourceId));
            }
        }

        foreach (var function in registry is null ? [] : functions.Values.Where(function => !function.IsExtern))
        {
            if (!SdkResourceDeclarationResolver.TryResolve(function, out var descriptor, registry))
            {
                continue;
            }

            foreach (var binding in descriptor.Declaration.ConsumedResources)
            {
                if (!function.Parameters.Any(parameter => string.Equals(parameter.Name, binding.ParameterName, StringComparison.Ordinal)))
                {
                    throw new InternalCompilerError(
                        $"Resource function '{function.Name}' consumes a '{binding.ResourceId}' resource through unknown parameter '{binding.ParameterName}'.");
                }

                // The factory of the consumer's own package, when another package also declares one for the resource.
                if (!registry!.TryResolveFactoryByResourceId(binding.ResourceId, function.Span, function.Span, out var consumed))
                {
                    throw new InternalCompilerError(
                        $"Resource function '{function.Name}' consumes a '{binding.ResourceId}' resource that no factory declares.");
                }

                result[function.Name].Add(
                    binding.ParameterName,
                    new SdkRequirementConsumerBinding(consumed.PackageImportPath, binding.ParameterName, binding.ResourceId));
            }
        }

        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var function in functions.Values.Where(function => !function.IsExtern).OrderBy(function => function.Name, StringComparer.Ordinal))
            {
                var calls = new FunctionCallCollector();
                calls.Visit(function.Block);
                foreach (var collectedCall in calls.Calls)
                {
                    var call = collectedCall.Call;
                    if (!functions.TryGetValue(call.Name, out var callee))
                    {
                        continue;
                    }

                    var arguments = MapArguments(call, callee);
                    foreach (var calleeBinding in result[callee.Name].Values)
                    {
                        if (!arguments.TryGetValue(calleeBinding.ParameterName, out var argument)
                            || !TryGetTransparentIdentifier(argument, out var identifier)
                            || collectedCall.ShadowedIdentifiers.Contains(identifier.Identifier)
                            || !function.Parameters.Any(parameter => string.Equals(parameter.Name, identifier.Identifier, StringComparison.Ordinal)))
                        {
                            continue;
                        }

                        var binding = calleeBinding with { ParameterName = identifier.Identifier };
                        if (result[function.Name].TryGetValue(identifier.Identifier, out var existing))
                        {
                            if (!string.Equals(existing.PackageImportPath, binding.PackageImportPath, StringComparison.Ordinal)
                                || !string.Equals(existing.ResourceId, binding.ResourceId, StringComparison.Ordinal))
                            {
                                throw new InvalidOperationException(
                                    $"Function '{function.Name}' parameter '{identifier.Identifier}' is bound to incompatible requirement resources '{existing.ResourceId}' and '{binding.ResourceId}'.");
                            }

                            continue;
                        }

                        result[function.Name].Add(identifier.Identifier, binding);
                        changed = true;
                    }
                }
            }
        }

        return result.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyDictionary<string, SdkRequirementConsumerBinding>)pair.Value,
            StringComparer.Ordinal);
    }

    // The consumer binding of the parameter each argument of the call is passed to, in argument order; null for an
    // argument whose parameter consumes no resource, or for every argument of a call to no function of the program.
    public static IReadOnlyList<SdkRequirementConsumerBinding?> ConsumersOf(
        FunctionCall call,
        FunctionSyntax? function,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, SdkRequirementConsumerBinding>> bindings)
    {
        var mapped = function is null
            ? new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal)
            : MapArguments(call, function);
        var functionBindings = function is not null && bindings.TryGetValue(function.Name, out var found)
            ? found
            : new Dictionary<string, SdkRequirementConsumerBinding>(StringComparer.Ordinal);
        return call.Parameters
            .Select(argument => argument is NamedArgumentSyntax named
                ? named.Name
                : mapped.FirstOrDefault(pair => ReferenceEquals(pair.Value, argument)).Key)
            .Select(parameter => parameter is not null ? functionBindings.GetValueOrDefault(parameter) : null)
            .ToList();
    }

    public static IReadOnlyDictionary<string, ExpressionSyntax> MapArguments(FunctionCall call, FunctionSyntax function)
    {
        var result = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        var positionalIndex = 0;
        foreach (var argument in call.Parameters)
        {
            if (argument is NamedArgumentSyntax named)
            {
                result[named.Name] = named.Expression;
                continue;
            }

            while (positionalIndex < function.Parameters.Count
                   && result.ContainsKey(function.Parameters[positionalIndex].Name))
            {
                positionalIndex++;
            }

            if (positionalIndex >= function.Parameters.Count)
            {
                break;
            }

            result[function.Parameters[positionalIndex++].Name] = argument;
        }

        return result;
    }

    public static bool TryGetTransparentIdentifier(ExpressionSyntax expression, out IdentifierSyntax identifier)
    {
        while (true)
        {
            switch (expression)
            {
                case IdentifierSyntax candidate:
                    identifier = candidate;
                    return true;
                case NamedArgumentSyntax named:
                    expression = named.Expression;
                    continue;
                case CastSyntax cast:
                    expression = cast.Expression;
                    continue;
                default:
                    identifier = null!;
                    return false;
            }
        }
    }

    private sealed class FunctionCallCollector : SyntaxWalker
    {
        private readonly Stack<HashSet<string>> lexicalScopes = [];

        public List<CollectedFunctionCall> Calls { get; } = [];

        protected override void VisitBlock(BlockSyntax node)
        {
            lexicalScopes.Push([]);
            try
            {
                base.VisitBlock(node);
            }
            finally
            {
                lexicalScopes.Pop();
            }
        }

        protected override void VisitRangeFor(RangeForSyntax node)
        {
            Visit(node.Start);
            Visit(node.End);
            lexicalScopes.Push([node.Identifier]);
            try
            {
                Visit(node.Body);
            }
            finally
            {
                lexicalScopes.Pop();
            }
        }

        protected override void VisitFor(ForSyntax node)
        {
            lexicalScopes.Push([]);
            try
            {
                base.VisitFor(node);
            }
            finally
            {
                lexicalScopes.Pop();
            }
        }

        protected override void VisitDeclaration(DeclarationSyntax node)
        {
            base.VisitDeclaration(node);
            lexicalScopes.Peek().Add(node.Name);
        }

        protected override void VisitConstDeclaration(ConstDeclarationSyntax node)
        {
            base.VisitConstDeclaration(node);
            lexicalScopes.Peek().Add(node.Name);
        }

        protected override void VisitFunctionCall(FunctionCall node)
        {
            Calls.Add(new CollectedFunctionCall(
                node,
                lexicalScopes.SelectMany(scope => scope).ToHashSet(StringComparer.Ordinal)));
            base.VisitFunctionCall(node);
        }

        public sealed record CollectedFunctionCall(
            FunctionCall Call,
            IReadOnlySet<string> ShadowedIdentifiers);
    }
}
