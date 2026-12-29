namespace RetroSharp.Cli;

using RetroSharp.Core;
using RetroSharp.Sdk;

/// <summary>Host-only selection of restored, local, and bundled SDK products.</summary>
internal static class SdkPackageComposition
{
    internal sealed record Result(string[] LibraryPaths, string[] Imports, string[] PluginManifestPaths, bool SuppressBundle);

    internal static Result Compose(RestoredSourceLibraries restored,
        IReadOnlyList<string> localLibraryPaths, IReadOnlyList<string> localPluginPaths, bool noDefaultLibraries)
    {
        var localLibraries = localLibraryPaths.SelectMany(SdkLibraryRegistry.DiscoverManifests)
            .Select(SdkLibraryRegistry.ReadImport).ToArray();
        var localPlugins = localPluginPaths.Select(path => (Path: path, Package: SdkPluginPackage.Open(path))).ToArray();

        var restoredPlugins = restored.SdkPackages.Where(package => package.Activated).ToArray();
        var excludedRestored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in restoredPlugins)
        {
            var sourceOverride = localLibraries.FirstOrDefault(library => library.Name == package.Import.Name);
            var pluginOverride = localPlugins.FirstOrDefault(plugin => plugin.Package.PackageId == package.Id);
            if (sourceOverride is null && pluginOverride.Path is null) continue;
            if (sourceOverride is null || pluginOverride.Path is null)
                throw Conflict(sourceOverride?.Location ?? pluginOverride.Package.Metadata.At("packageId"),
                    $"SDK '{package.Id} {package.Version}' from '{package.ManifestPath}' has a partial local override. Supply both --lib-path and --sdk-plugin-path for the same product, or remove the override.");
            if (pluginOverride.Package.Version != package.Version)
                throw Conflict(pluginOverride.Package.Metadata.At("version"),
                    $"SDK '{package.Id}' local plugin '{pluginOverride.Path}' has version '{pluginOverride.Package.Version}', but restored source '{package.Import.ManifestPath}' has version '{package.Version}'. Use one product version.");
            var sourcePackageManifest = FindOwningPackageManifest(sourceOverride.ManifestPath);
            if (sourcePackageManifest is not null &&
                !string.Equals(sourcePackageManifest, pluginOverride.Package.ManifestPath, StringComparison.Ordinal))
                throw Conflict(pluginOverride.Package.Metadata.At("packageId"),
                    $"SDK '{package.Id}' local source '{sourceOverride.ManifestPath}' and plugin '{pluginOverride.Path}' belong to different package manifests '{sourcePackageManifest}' and '{pluginOverride.Package.ManifestPath}'. Select one coherent product.");
            excludedRestored.Add(package.Id);
        }

        const string bundledId = RetroSharp.Sdk.Bundle.BundledSdk.PluginId;
        var bundleSourceOverride = localLibraries.FirstOrDefault(library => library.Name == bundledId);
        var bundlePluginOverride = localPlugins.FirstOrDefault(plugin => plugin.Package.PackageId == bundledId);
        var packagedBundleOverride = restoredPlugins.Any(package => package.Id == bundledId && !excludedRestored.Contains(package.Id));
        if (!noDefaultLibraries && !packagedBundleOverride && (bundleSourceOverride is not null || bundlePluginOverride.Path is not null))
        {
            if (bundleSourceOverride is null || bundlePluginOverride.Path is null)
                throw Conflict(bundleSourceOverride?.Location ?? bundlePluginOverride.Package.Metadata.At("packageId"),
                    $"Bundled SDK '{bundledId}' has a partial local override. Supply both --lib-path and --sdk-plugin-path, or use --no-default-libraries.");
        }
        var suppressBundle = noDefaultLibraries || packagedBundleOverride ||
            (bundleSourceOverride is not null && bundlePluginOverride.Path is not null);

        var libraries = new List<SdkLibraryImportDeclaration>();
        foreach (var library in restored.Libraries)
        {
            var sdk = restored.SdkPackages.SingleOrDefault(package => package.Import == library);
            if (sdk is null ? localLibraries.Any(local => local.Name == library.Name)
                            : !sdk.Activated || excludedRestored.Contains(sdk.Id)) continue;
            libraries.Add(library);
        }
        libraries.AddRange(localLibraries);
        var selected = libraries.DistinctBy(library => library.ManifestPath, StringComparer.Ordinal).ToArray();
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var library in selected)
        {
            if (!owners.TryAdd(library.Name, library.ManifestPath))
                throw Conflict(library.Location,
                    $"Library import '{library.Name}' is supplied by both '{owners[library.Name]}' and '{library.ManifestPath}'. Select one SDK product.");
        }

        var pluginManifests = restoredPlugins.Where(package => !excludedRestored.Contains(package.Id))
            .Select(package => package.ManifestPath).ToArray();
        // A local library path can point into the cache of a passive SDK. It cannot activate that SDK.
        var autoImports = selected.Where(library => restored.SdkPackages.All(package =>
                package.Activated || package.Import.ManifestPath != library.ManifestPath))
            .Select(library => library.Name).ToArray();
        return new Result(selected.Select(library => library.ManifestPath).ToArray(), autoImports, pluginManifests, suppressBundle);
    }

    internal static string? FindOwningPackageManifest(string libraryManifestPath)
    {
        var directory = Path.GetDirectoryName(libraryManifestPath)!;
        if (!string.Equals(Path.GetFileName(directory), "retrosharp", StringComparison.Ordinal)) return null;
        var packageRoot = Directory.GetParent(directory)?.FullName;
        if (packageRoot is null) return null;
        var manifest = Path.Combine(packageRoot, SdkPluginPackage.ManifestName);
        return File.Exists(manifest) ? manifest : null;
    }

    private static CompilerDiagnosticException Conflict(SourceSpan location, string message) =>
        Diagnostics.Error(location, DiagnosticCodes.SdkCompositionConflict, message);
}
