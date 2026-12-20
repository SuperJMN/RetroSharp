namespace RetroSharp.Cli;

using RetroSharp.Sdk.Bundle;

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
        foreach (var pluginPath in pluginPaths)
        {
            var path = Path.GetFullPath(pluginPath);
            var manifest = SdkPluginPackage.FindManifest(path);
            if (manifest is null) continue; // The loader emits the metadata diagnostic.
            var package = SdkPluginPackage.Read(manifest,
                string.Equals(path, manifest, StringComparison.Ordinal) ? null : path);
            if (!requestedIds.TryAdd(package.PackageId, pluginPath))
                throw new InvalidOperationException($"SDK plugin '{package.PackageId}' is supplied by both '{requestedIds[package.PackageId]}' and '{pluginPath}'. Select one product.");
        }

        var resolved = pluginPaths.Select(SdkPluginAssemblyLoader.LoadDescriptor).ToArray();
        var origins = pluginPaths.ToList();
        if (includeHostPortable2D && !resolved.Any(descriptor =>
                string.Equals(descriptor.Id, BundledSdk.PluginId, StringComparison.Ordinal)))
        {
            var pluginPath = HostPortable2DPluginPath();
            if (!File.Exists(pluginPath))
            {
                throw new InvalidOperationException(
                    $"The CLI bundled Portable2D SDK plugin was not found at '{pluginPath}'. " +
                    "Reinstall the RetroSharp CLI, or use --no-default-libraries to opt out of Portable2D.");
            }

            resolved = [SdkPluginAssemblyLoader.LoadBundledDescriptor(), .. resolved];
            origins.Insert(0, pluginPath);
        }

        var pluginIds = new Dictionary<string, string>(StringComparer.Ordinal);
        var imports = new Dictionary<string, string>(StringComparer.Ordinal);
        var operations = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < resolved.Length; index++)
        {
            var plugin = resolved[index];
            var origin = origins[index];
            if (!pluginIds.TryAdd(plugin.Id, origin))
                throw new InvalidOperationException($"SDK plugin '{plugin.Id}' is supplied by both '{pluginIds[plugin.Id]}' and '{origin}'. Select one product.");
            if (!imports.TryAdd(plugin.SourcePackage.ImportPath, origin))
                throw new InvalidOperationException($"SDK plugin import '{plugin.SourcePackage.ImportPath}' is supplied by both '{imports[plugin.SourcePackage.ImportPath]}' and '{origin}'. Select one product.");
            foreach (var operation in plugin.Operations)
                if (!operations.TryAdd(operation.OperationId, origin))
                    throw new InvalidOperationException($"SDK operation '{operation.OperationId}' is supplied by both '{operations[operation.OperationId]}' and '{origin}'. Select one product.");
        }

        return new RetroSharp.Sdk.CompilerModel.SdkPluginRegistry(resolved);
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
                throw new InvalidOperationException(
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
