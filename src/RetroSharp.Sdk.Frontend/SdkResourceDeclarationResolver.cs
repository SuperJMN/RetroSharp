namespace RetroSharp.Sdk;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

public static class SdkResourceDeclarationResolver
{
    public static IReadOnlyList<int>? RuntimeOperands(FunctionSyntax function, SdkResourceDeclarationRegistry registry) =>
        TryResolve(function, out var resource, registry) ? resource.Declaration.RuntimeOperands : null;

    public static bool TryResolve(
        FunctionSyntax function,
        out SdkResourceDeclarationDescriptor descriptor,
        SdkResourceDeclarationRegistry? registry = null)
    {
        var resourceId = TargetAttributeReader.StringArgument(function, "resource", out var argument);
        if (resourceId is null)
        {
            descriptor = null!;
            return false;
        }

        if (!(registry ?? SdkResourceDeclarationRegistry.Default).TryResolve(resourceId, out descriptor))
        {
            throw Diagnostics.Error(
                argument,
                DiagnosticCodes.ResourceDeclaration,
                $"Unknown SDK resource declaration '{resourceId}'. Use the id of a resource declaration the SDK or a loaded plugin provides.");
        }

        return true;
    }
}
