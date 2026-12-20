namespace RetroSharp.Cli;

using RetroSharp.Core;
using RetroSharp.Sdk;

/// <summary>Host-only selection of restored, local, and bundled SDK products.</summary>
internal static class SdkPackageComposition
{
    internal sealed record Result(string[] LibraryPaths, string[] Imports, string[] PluginManifestPaths, bool SuppressBundle);

    internal static Result Compose(string projectPath, RestoredSourceLibraries restored,
        IReadOnlyList<string> localLibraryPaths, IReadOnlyList<string> localPluginPaths, bool noDefaultLibraries)
    {
        var localLibraries = localLibraryPaths.SelectMany(SdkLibraryRegistry.DiscoverManifests)
            .Select(path => (Path: Path.GetFullPath(path), Import: SdkLibraryRegistry.ReadImport(path))).ToArray();
        var localPlugins = localPluginPaths.Select(path =>
        {
            var fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath))
            {
                if (Directory.Exists(fullPath))
                    throw Error(DiagnosticCodes.SdkFileNotFound, $"SDK plugin path '{path}' is a directory; expected a managed assembly file.");
                throw Error(DiagnosticCodes.SdkFileNotFound, $"SDK plugin path '{path}' does not exist.");
            }
            var manifest = SdkPluginPackage.FindManifest(fullPath)
                ?? throw Error(DiagnosticCodes.SdkFileNotFound, $"SDK plugin path '{path}' requires retrosharp-package.json metadata.");
            return (Path: fullPath, Package: SdkPluginPackage.Read(manifest,
                string.Equals(fullPath, manifest, StringComparison.Ordinal) ? null : fullPath));
        }).ToArray();

        var restoredPlugins = restored.SdkPackages.Where(package => package.Activated).ToArray();
        var excludedRestored = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var excludedSourceManifests = new HashSet<string>(StringComparer.Ordinal);
        foreach (var package in restoredPlugins)
        {
            var sourceOverride = localLibraries.FirstOrDefault(library => library.Import == package.ImportPath);
            var pluginOverride = localPlugins.FirstOrDefault(plugin => plugin.Package.PackageId == package.Id);
            if (sourceOverride.Path is null && pluginOverride.Path is null) continue;
            if (sourceOverride.Path is null || pluginOverride.Path is null)
                throw Error(DiagnosticCodes.SdkCompositionConflict, $"SDK '{package.Id} {package.Version}' from '{package.ManifestPath}' has a partial local override. Supply both --lib-path and --sdk-plugin-path for the same product, or remove the override.");
            if (pluginOverride.Package.Version != package.Version)
                throw Error(DiagnosticCodes.SdkCompositionConflict, $"SDK '{package.Id}' local plugin '{pluginOverride.Path}' has version '{pluginOverride.Package.Version}', but restored source '{package.LibraryManifestPath}' has version '{package.Version}'. Use one product version.");
            var sourcePackageManifest = FindOwningPackageManifest(sourceOverride.Path);
            if (sourcePackageManifest is not null &&
                !string.Equals(sourcePackageManifest, pluginOverride.Package.ManifestPath, StringComparison.Ordinal))
                throw Error(DiagnosticCodes.SdkCompositionConflict, $"SDK '{package.Id}' local source '{sourceOverride.Path}' and plugin '{pluginOverride.Path}' belong to different package manifests '{sourcePackageManifest}' and '{pluginOverride.Package.ManifestPath}'. Select one coherent product.");
            excludedRestored.Add(package.Id);
        }

        for (var index = 0; index < restored.ManifestPaths.Count; index++)
        {
            var path = restored.ManifestPaths[index];
            if (restored.SdkPackages.Any(package => package.LibraryManifestPath == path)) continue;
            if (localLibraries.Any(library => library.Import == restored.ImportPaths[index]))
                excludedSourceManifests.Add(path);
        }

        const string bundledId = RetroSharp.Sdk.Bundle.BundledSdk.PluginId;
        var bundleSourceOverride = localLibraries.FirstOrDefault(library => library.Import == bundledId);
        var bundlePluginOverride = localPlugins.FirstOrDefault(plugin => plugin.Package.PackageId == bundledId);
        var packagedBundleOverride = restoredPlugins.Any(package => package.Id == bundledId && !excludedRestored.Contains(package.Id));
        if (!noDefaultLibraries && !packagedBundleOverride && (bundleSourceOverride.Path is not null || bundlePluginOverride.Path is not null))
        {
            if (bundleSourceOverride.Path is null || bundlePluginOverride.Path is null)
                throw Error(DiagnosticCodes.SdkCompositionConflict, $"Bundled SDK '{bundledId}' has a partial local override. Supply both --lib-path and --sdk-plugin-path, or use --no-default-libraries.");
        }
        var suppressBundle = noDefaultLibraries || packagedBundleOverride ||
            (bundleSourceOverride.Path is not null && bundlePluginOverride.Path is not null);

        var libraries = new List<(string Path, string Import, string Origin)>();
        for (var index = 0; index < restored.ManifestPaths.Count; index++)
        {
            var path = restored.ManifestPaths[index];
            var sdk = restored.SdkPackages.FirstOrDefault(package => package.LibraryManifestPath == path);
            if ((sdk is not null && (!sdk.Activated || excludedRestored.Contains(sdk.Id))) || excludedSourceManifests.Contains(path)) continue;
            libraries.Add((path, restored.ImportPaths[index], sdk?.ManifestPath ?? path));
        }
        libraries.AddRange(localLibraries.Select(library => (library.Path, library.Import, library.Path)));
        var duplicate = libraries.GroupBy(library => library.Import, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Select(library => library.Path).Distinct(StringComparer.Ordinal).Count() > 1);
        if (duplicate is not null)
            throw Error(DiagnosticCodes.SdkCompositionConflict, $"Library import '{duplicate.Key}' is supplied by both '{duplicate.First().Origin}' and '{duplicate.Skip(1).First().Origin}'. Select one SDK product.");

        var pluginManifests = restoredPlugins.Where(package => !excludedRestored.Contains(package.Id))
            .Select(package => package.ManifestPath).ToArray();
        var autoImports = libraries.Where(library =>
            restored.SdkPackages.All(package => package.LibraryManifestPath != library.Path || package.Activated))
            .Select(library => library.Import).Distinct(StringComparer.Ordinal).ToArray();
        return new Result(libraries.Select(library => library.Path).Distinct(StringComparer.Ordinal).ToArray(),
            autoImports, pluginManifests, suppressBundle);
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

    /// <summary>
    /// An error of the products a build composes, which come from the command line and several manifests at once, so it
    /// is placed on the program: the build shows it at the project or source it composes for.
    /// </summary>
    private static CompilerDiagnosticException Error(string code, string message) => Diagnostics.Error(SourceSpan.Program, code, message);
}
