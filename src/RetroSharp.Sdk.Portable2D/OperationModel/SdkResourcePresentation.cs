using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.Sdk.Portable2D;

public static class SdkResourcePresentation
{
    public static IReadOnlyList<SpriteDraw> WithDisplayNames(
        IEnumerable<SpriteDraw> operations,
        SdkResourceDeclarationRegistry resourceDeclarations)
    {
        // Each operation spells the resources it names itself (SpriteDraw.WithResourceNames).
        return operations.Select(operation => operation.WithResourceNames(symbol => DisplayName(resourceDeclarations, symbol))).ToArray();
    }

    public static IReadOnlyList<SdkCollisionOperation> WithDisplayNames(
        IEnumerable<SdkCollisionOperation> operations,
        SdkResourceDeclarationRegistry resourceDeclarations)
    {
        return operations.Select(operation => operation.WithResourceNames(symbol => DisplayName(resourceDeclarations, symbol))).ToArray();
    }

    public static void AddCanonicalResourceWithDisplayProjection<T>(
        string symbol,
        string displayName,
        T resource,
        IDictionary<string, T> resourcesBySymbol,
        IDictionary<string, T> displayProjection,
        ISet<string> ambiguousDisplayNames)
    {
        resourcesBySymbol.Add(symbol, resource);
        if (ambiguousDisplayNames.Contains(displayName))
        {
            return;
        }

        if (displayProjection.TryAdd(displayName, resource))
        {
            return;
        }

        displayProjection.Remove(displayName);
        ambiguousDisplayNames.Add(displayName);
    }

    private static string DisplayName(
        SdkResourceDeclarationRegistry resourceDeclarations,
        string symbol)
    {
        return resourceDeclarations.TryResolveHandle(symbol, out var handle)
            ? handle.Name
            : symbol;
    }
}
