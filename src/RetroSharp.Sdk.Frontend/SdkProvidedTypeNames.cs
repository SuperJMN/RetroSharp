namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The type names the pipeline gives a meaning of its own, which a type of the program may not take: the owners of the
/// target's constants (<c>Viewport</c> of <c>Viewport.Width</c>) and the resource declaration types of the registry
/// (<c>SceneAsset</c>), which the passes after this read by name. A type or type parameter of the program of such a name
/// is an error at its declaration, also when composition gave the type another name, so each name names one thing.
/// </summary>
public static class SdkProvidedTypeNames
{
    public static void Reject(ProgramSyntax program, SdkResourceDeclarationRegistry registry, TargetConstants constants)
    {
        var providers = constants.Owners.Select(owner => (Name: owner, Provider: "the target"))
            .Concat(registry.ResourceFactoryContracts.Select(contract => (Name: contract.DeclarationType, Provider: "the SDK")))
            .DistinctBy(provided => provided.Name, StringComparer.Ordinal)
            .ToDictionary(provided => provided.Name, provided => provided.Provider, StringComparer.Ordinal);
        var authored = program.Declarations
            .Where(symbol => symbol.Kind == DeclarationKind.Type && providers.ContainsKey(symbol.Name))
            .DistinctBy(symbol => symbol.Lowered, StringComparer.Ordinal)
            .ToDictionary(symbol => symbol.Lowered, symbol => symbol.Name, StringComparer.Ordinal);
        var typeParameters = program.TypeParameterLists.SelectMany(parameters => parameters)
            .Where(parameter => parameter.IsDeclared)
            .Select(parameter => (parameter.Name, parameter.NameSpan));
        foreach (var (name, span) in program.TypeDeclarations.Select(type => (type.Name, type.Node.Span)).Concat(typeParameters))
        {
            var written = authored.GetValueOrDefault(name, name);
            if (providers.TryGetValue(written, out var provider))
            {
                throw Diagnostics.Error(span, DiagnosticCodes.ProvidedTypeName, $"'{written}' is provided by {provider}; rename the type.");
            }
        }
    }
}
