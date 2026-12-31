namespace RetroSharp.TestSupport;

using System.Collections.Concurrent;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;

// Test-only resolution of the checked-out source package. Each test assembly
// links this file and explicitly supplies the registry to its compiler hosts.
internal static class Portable2DTestLibrary
{
    private static readonly ConcurrentDictionary<string, Lazy<SdkLibraryRegistry>> Registries = new(StringComparer.Ordinal);

    internal static SdkLibraryRegistry Registry => Libraries([PackageDirectory()]);

    // The libraries in these directories of the checkout, read once: a build is shared between those that hold the same
    // registry (SharedFrontend.Key).
    internal static SdkLibraryRegistry Libraries(IReadOnlyList<string> directories) =>
        Registries.GetOrAdd(string.Join('|', directories), _ => new(() => SdkLibraryRegistry.FromDirectories(directories))).Value;

    // The import code names the package by, as its manifest declares it.
    internal static string Import { get; } =
        SdkLibraryRegistry.ReadImport(Path.Combine(PackageDirectory(), "retrosharp-library.json")).Name;

    // A compiler host's inputs with Portable2D composed explicitly: this package unless the test
    // names a registry, its import unless the test names imports or a registry of its own, and the
    // plugin added to the plugins the test supplies.
    internal static SdkLibraryRegistry RegistryOrDefault(SdkLibraryRegistry? registry) => registry ?? Registry;

    internal static IReadOnlyList<string> ImportsFor(SdkLibraryRegistry? registry, IReadOnlyList<string>? imports) =>
        imports ?? (registry is null ? [Import] : []);

    internal static SdkPluginRegistry WithPortable2D(SdkPluginRegistry? registry)
    {
        var composed = registry ?? SdkPluginRegistry.Empty;
        return composed.TryResolve(Portable2DPlugin.PluginId, out _)
            ? composed
            : composed.Register(Portable2DPlugin.Create());
    }

    private static string PackageDirectory() => TestRepository.Directory("sdk/RetroSharp.Portable2D");
}
