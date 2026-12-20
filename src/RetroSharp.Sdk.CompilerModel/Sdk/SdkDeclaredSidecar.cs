namespace RetroSharp.Sdk.CompilerModel;

using RetroSharp.Sdk.Plugin;

/// <summary>
/// A post-link sidecar registered by a plugin program analyzer (<see cref="SdkPluginProgramAnalysis.DeclareSidecar"/>)
/// and rendered once the target has assigned final RAM addresses.
/// </summary>
public sealed record SdkDeclaredSidecar(
    string Suffix,
    Func<SdkPluginLinkedOutput, SdkPluginSidecar> Render,
    string Owner);

/// <summary>
/// Storage a plugin program analyzer publishes from its own documents (<see cref="SdkPluginProgramAnalysis.PublishStorage"/>):
/// the name it publishes it under, its place, the function that describes it once linked, and the analyzer.
/// </summary>
public sealed record SdkDeclaredPublication(
    string Name,
    string Place,
    Func<SdkPluginLinkedOutput, SdkPluginLinkedStorage, SdkPluginLinkedStorage> Describe,
    string Owner);

/// <summary>
/// Post-link resolver binding tracked static storage handles (<see cref="SdkPluginTrackedStorage"/>) to their
/// target RAM regions and linked CPU bus addresses (<see cref="SdkPluginLinkedStorage"/>), and the storage the analyzers
/// publish (<see cref="Publications"/>).
/// </summary>
public sealed class SdkTrackedStorageBindings(
    Func<IReadOnlyList<SdkPluginMemoryRegion>, IReadOnlyDictionary<string, ushort>, Func<SdkPluginTrackedStorage, SdkPluginLinkedStorage?>> bind)
{
    public static SdkTrackedStorageBindings Empty { get; } = new((_, _) => _ => null);

    public Func<SdkPluginTrackedStorage, SdkPluginLinkedStorage?> Bind(
        IReadOnlyList<SdkPluginMemoryRegion> regions,
        IReadOnlyDictionary<string, ushort> symbols) =>
        bind(regions, symbols);

    /// <summary>The storage the analyzers publish, each with the handle of its place, which <see cref="Bind"/> resolves.</summary>
    public IReadOnlyList<(SdkDeclaredPublication Publication, SdkPluginTrackedStorage Place)> Publications { get; init; } = [];
}
