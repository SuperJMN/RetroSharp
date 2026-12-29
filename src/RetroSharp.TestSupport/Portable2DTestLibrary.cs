namespace RetroSharp.TestSupport;

using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;

// Test-only resolution of the checked-out source package. Each test assembly
// links this file and explicitly supplies the registry to its compiler hosts.
internal static class Portable2DTestLibrary
{
    private static readonly Lazy<SdkLibraryRegistry> RegistryValue = new(CreateRegistry);

    internal static SdkLibraryRegistry Registry => RegistryValue.Value;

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

    private static SdkLibraryRegistry CreateRegistry() => SdkLibraryRegistry.FromDirectories([PackageDirectory()]);

    private static string PackageDirectory() => TestRepository.Directory("sdk/RetroSharp.Portable2D");
}
