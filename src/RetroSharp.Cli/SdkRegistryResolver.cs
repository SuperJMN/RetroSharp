namespace RetroSharp.Cli;

using RetroSharp.Sdk.Bundle;
using RetroSharp.Core;

/// <summary>
/// Resolves the SDK plugin and library registries the compiler needs from the CLI/project
/// options: the SDK plugin packages, by path, become
/// <see cref="RetroSharp.Sdk.Plugin.SdkPluginDescriptor"/> entries, and library search directories
/// become an <see cref="RetroSharp.Sdk.SdkLibraryRegistry"/>.
/// </summary>
internal static class SdkRegistryResolver
{
    internal static RetroSharp.Sdk.CompilerModel.SdkPluginRegistry ResolvePlugins(
        IReadOnlyList<string> pluginPaths,
        bool includeHostPortable2D = false)
    {
        var requestedIds = new Dictionary<string, string>(StringComparer.Ordinal);
        var packages = pluginPaths.Select(path =>
        {
            var package = SdkPluginPackage.Open(path);
            if (!requestedIds.TryAdd(package.PackageId, path))
                throw Diagnostics.Error(package.Metadata.At("packageId"), DiagnosticCodes.SdkCompositionConflict,
                    $"SDK plugin '{package.PackageId}' is supplied by both '{requestedIds[package.PackageId]}' and '{path}'. Select one product.");
            return (Path: path, Package: package);
        }).ToArray();

        var resolved = new List<RetroSharp.Sdk.Plugin.SdkPluginDescriptor>();
        var imports = new Dictionary<string, string>(StringComparer.Ordinal);
        var operations = new Dictionary<string, string>(StringComparer.Ordinal);
        if (includeHostPortable2D && !requestedIds.ContainsKey(BundledSdk.PluginId))
            Register(SdkPluginAssemblyLoader.LoadBundledDescriptor(), HostPortable2DPluginPath(), null);
        foreach (var (path, package) in packages)
            Register(SdkPluginAssemblyLoader.LoadDescriptor(path, package), path, package);
        return new RetroSharp.Sdk.CompilerModel.SdkPluginRegistry(resolved);

        void Register(RetroSharp.Sdk.Plugin.SdkPluginDescriptor plugin, string origin, SdkPluginPackage? package)
        {
            void Claim(Dictionary<string, string> owners, string kind, string key)
            {
                if (!owners.TryAdd(key, origin))
                    throw Diagnostics.Error(package?.Metadata.At("plugin", "assembly") ?? ResourceFiles.Whole(origin),
                        DiagnosticCodes.SdkCompositionConflict,
                        $"{kind} '{key}' is supplied by both '{owners[key]}' and '{origin}'. Select one product.");
            }

            Claim(imports, "SDK plugin import", plugin.SourcePackage.ImportPath);
            foreach (var operation in plugin.Operations)
                Claim(operations, "SDK operation", operation.OperationId);
            resolved.Add(plugin);
        }
    }

    internal static RetroSharp.Sdk.SdkLibraryRegistry ResolveLibraries(
        IReadOnlyList<string> libraryPaths,
        bool includeHostDefault = true,
        string? hostDefaultManifestPath = null)
    {
        var manifestPaths = libraryPaths.ToList();
        if (includeHostDefault)
        {
            var bundleManifest = hostDefaultManifestPath ?? HostPortable2DManifestPath();
            if (!File.Exists(bundleManifest))
            {
                throw ResourceFiles.Error(bundleManifest, DiagnosticCodes.SdkFileNotFound,
                    $"The CLI bundled SDK library was not found at '{bundleManifest}'. " +
                    "Reinstall the RetroSharp CLI, or use --no-default-libraries together with " +
                    "--lib-path <directory-or-retrosharp-library.json> to opt out or replace Portable2D.");
            }

            manifestPaths.Insert(0, bundleManifest);
        }

        var canonicalManifestPaths = manifestPaths
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return RetroSharp.Sdk.SdkLibraryRegistry.FromDirectories(canonicalManifestPaths);
    }

    internal static string HostPortable2DManifestPath() => Path.Combine(
        AppContext.BaseDirectory,
        "sdk",
        "RetroSharp.Portable2D",
        "retrosharp-library.json");

    internal static string HostPortable2DPluginPath() => Path.Combine(
        AppContext.BaseDirectory,
        "sdk",
        "plugins",
        "RetroSharp.Sdk.Plugins.Portable2D.dll");
}
