namespace RetroSharp.Cli;

using System.Text.Json;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Core;

/// <summary>Declarative local package metadata. Reading it never loads plugin code.</summary>
internal sealed record SdkPluginPackage(
    SdkPackageMetadata Metadata,
    string PackageId,
    string Version,
    string AssemblyPath,
    string RequiredContractVersion,
    string RequiredCompilerAbi,
    string TargetFramework,
    string EntryPoint,
    IReadOnlyList<string> Dependencies,
    string? MinimumCompilerVersion,
    string? MaximumCompilerVersion)
{
    internal string ManifestPath => Metadata.File.Path;
    internal const string ManifestName = "retrosharp-package.json";
    internal static string HostContractVersion => ProductVersion.Of(typeof(ISdkPluginEntryPoint).Assembly);
    internal static string HostCompilerVersion => ProductVersion.Current;

    /// <summary>A supplied package manifest or DLL, resolved the same way for composition and loading.</summary>
    internal static SdkPluginPackage Open(string suppliedPath)
    {
        string path;
        try
        {
            path = Path.GetFullPath(suppliedPath);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException or System.Security.SecurityException)
        {
            throw Diagnostics.Error(SourceSpan.Program, DiagnosticCodes.SdkFileNotFound,
                $"SDK plugin path '{suppliedPath}' is invalid. Supply a package manifest or DLL path.");
        }

        if (Directory.Exists(path))
            throw ResourceFiles.Error(path, DiagnosticCodes.SdkFileNotFound,
                $"SDK plugin path '{suppliedPath}' is a directory; expected a managed assembly file.");
        try
        {
            using var stream = InputFiles.OpenRead(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            var reason = exception is FileNotFoundException or DirectoryNotFoundException ? "does not exist" : "could not be read";
            throw ResourceFiles.Error(path, DiagnosticCodes.SdkFileNotFound,
                $"SDK plugin path '{suppliedPath}' {reason}. Supply a readable package manifest or DLL.");
        }
        var manifest = FindManifest(path) ?? throw ResourceFiles.Error(path, DiagnosticCodes.SdkFileNotFound,
            $"SDK plugin path '{suppliedPath}' requires declarative metadata. Supply retrosharp-package.json beside the DLL or select the package manifest explicitly. " +
            $"Declare the required contract version (host provides '{HostContractVersion}') and rebuild a compatible package.");
        return Read(manifest, path == manifest ? null : path);
    }

    // Only explicit metadata or the fixed package layout is recognized, never ancestor discovery.
    private static string? FindManifest(string assemblyPath)
    {
        if (string.Equals(Path.GetFileName(assemblyPath), ManifestName, StringComparison.Ordinal))
            return assemblyPath;
        var directory = Path.GetDirectoryName(assemblyPath)!;
        var adjacent = Path.Combine(directory, ManifestName);
        if (File.Exists(adjacent)) return adjacent;
        var parent = Directory.GetParent(directory);
        if (Path.GetFileName(directory).StartsWith("net", StringComparison.Ordinal) &&
            parent?.Name == "plugin")
        {
            // The fixed layout requires its root manifest even when it is missing.
            return Path.Combine(parent.Parent!.FullName, ManifestName);
        }

        return null;
    }

    internal static SdkPluginPackage Read(string manifestPath, string? requestedAssembly = null)
    {
        var metadata = SdkPackageMetadata.Open(manifestPath, reason =>
            $"SDK plugin package metadata '{manifestPath}' is invalid or unavailable: {reason} " +
            $"Host contract is '{HostContractVersion}'. Repair the schemaVersion 1 manifest and select or rebuild a compatible package.");
        return Read(metadata, requestedAssembly);
    }

    internal static SdkPluginPackage Read(SdkPackageMetadata metadata, string? requestedAssembly = null)
    {
        if (metadata.Integer("schemaVersion") != 1)
            throw metadata.Error("Required schemaVersion is 1; the declared format is unsupported.", "schemaVersion");
        if (metadata.Text("kind") != "sdk-plugin")
            throw metadata.Error("Required kind is 'sdk-plugin'; use --lib-path for source-only libraries.", "kind");
        var packageId = metadata.Text("packageId");
        var version = metadata.Text("version");
        try
        {
            _ = SdkPluginVersion.Parse(version);
        }
        catch (FormatException exception)
        {
            throw metadata.Error(exception.Message, "version");
        }

        _ = ResolvePayload(metadata, metadata.Text("libraryManifest"), "libraryManifest");
        var assemblyPath = ResolvePayload(metadata, metadata.Text("plugin", "assembly"), "plugin", "assembly");
        if (requestedAssembly is not null && !string.Equals(assemblyPath, requestedAssembly, PathComparison))
            throw metadata.Error($"Declared assembly '{assemblyPath}' differs from requested '{requestedAssembly}'.", "plugin", "assembly");
        var dependencies = metadata.Element("plugin", "dependencies");
        if (dependencies.ValueKind != JsonValueKind.Array)
            throw metadata.Error("Required plugin.dependencies is an array; use [] when there are no private dependencies.", "plugin", "dependencies");
        var dependencyPaths = dependencies.EnumerateArray().Select((item, index) =>
            item.ValueKind == JsonValueKind.String
                ? ResolvePayload(metadata, item.GetString()!, "plugin", "dependencies", index)
                : throw metadata.Error("Each plugin.dependencies entry must be a package-relative DLL path.", "plugin", "dependencies", index)).ToArray();
        var declared = new HashSet<string>(PathComparer) { assemblyPath };
        for (var index = 0; index < dependencyPaths.Length; index++)
            if (!declared.Add(dependencyPaths[index]))
                throw metadata.Error("Plugin dependencies must list each private DLL exactly once and exclude the entry assembly.", "plugin", "dependencies", index);

        return new SdkPluginPackage(metadata, packageId, version, assemblyPath,
            metadata.Text("plugin", "requiredContractVersion"), metadata.Text("plugin", "requiredCompilerAbi"),
            metadata.Text("plugin", "targetFramework"), metadata.Text("plugin", "entryPoint"), dependencyPaths,
            metadata.OptionalText("plugin", "minimumCompilerVersion"), metadata.OptionalText("plugin", "maximumCompilerVersion"));
    }

    internal CompilerDiagnosticException Error(string reason, SourceSpan location, string code = DiagnosticCodes.SdkPackageContentRejected,
        Exception? inner = null) => Diagnostics.Error(location, code,
        $"SDK plugin '{PackageId}' from '{ManifestPath}' (assembly '{AssemblyPath}'): {reason} " +
        $"Required contract '{RequiredContractVersion}'; host contract '{HostContractVersion}'. " +
        $"Recompile against RetroSharp.Sdk.Plugin.Abstractions {HostContractVersion} and correct the metadata, or select a compatible package/compiler.", inner);

    internal CompilerDiagnosticException PluginError(string field, string reason) =>
        Error(reason, Metadata.At("plugin", field), DiagnosticCodes.SdkPackageMetadataInvalid);

    internal void ValidateCompilerRange()
    {
        SdkPluginVersion? Bound(string field, string? value)
        {
            try
            {
                return value is null ? null : SdkPluginVersion.Parse(value);
            }
            catch (FormatException exception)
            {
                throw PluginError(field, $"Invalid compiler version range: {exception.Message}");
            }
        }

        var host = SdkPluginVersion.Parse(HostCompilerVersion);
        var minimum = Bound("minimumCompilerVersion", MinimumCompilerVersion);
        var maximum = Bound("maximumCompilerVersion", MaximumCompilerVersion);
        var below = minimum is not null && host.CompareTo(minimum) < 0;
        if (below || (maximum is not null && host.CompareTo(maximum) > 0))
            throw PluginError(below ? "minimumCompilerVersion" : "maximumCompilerVersion",
                $"Requires compiler in inclusive range [{MinimumCompilerVersion ?? "unbounded"}, {MaximumCompilerVersion ?? "unbounded"}]; available '{HostCompilerVersion}'.");
    }

    internal void ValidateDescriptor(SdkPluginDescriptor descriptor)
    {
        void Match(string? expected, string? actual, params object[] path)
        {
            if (expected != actual)
                throw Error($"Descriptor/metadata mismatch for '{string.Join(".", path)}': declared '{expected ?? "unbounded"}', descriptor '{actual ?? "unbounded"}'. " +
                    "Descriptor code has executed; registration was refused.", Metadata.At(path), DiagnosticCodes.SdkPackageMetadataInvalid);
        }

        Match(PackageId, descriptor.Id, "packageId");
        Match(Version, descriptor.Version, "version");
        Match(RequiredCompilerAbi, descriptor.RequiredCompilerAbi, "plugin", "requiredCompilerAbi");
        Match(MinimumCompilerVersion, descriptor.Compatibility.MinimumCompilerVersion, "plugin", "minimumCompilerVersion");
        Match(MaximumCompilerVersion, descriptor.Compatibility.MaximumCompilerVersion, "plugin", "maximumCompilerVersion");
    }

    private static StringComparison PathComparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static StringComparer PathComparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static string ResolvePayload(SdkPackageMetadata metadata, string relativePath, params object[] at)
    {
        // A NUL is the one character no path can hold; Path.GetFullPath rejects it with an ArgumentException.
        if (relativePath.Contains('\0'))
            throw metadata.Error("A payload path holds a NUL character, which no path can hold.", at);
        if (Path.IsPathRooted(relativePath) || relativePath.Contains('\\') || relativePath.Contains(':') ||
            relativePath.Split('/').Any(part => part is ".." or "." or ""))
            throw metadata.Error($"Payload path '{relativePath}' must be a package-relative path without traversal.", at);
        var root = Path.GetDirectoryName(metadata.File.Path)!;
        var path = Path.GetFullPath(Path.Combine(root, relativePath));
        // Windows trims a segment's trailing dots and spaces, so ".. " passes the check above and steps out; the walk to
        // the root below also needs the path under it to end.
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, PathComparison))
            throw metadata.Error($"Payload path '{relativePath}' escapes the package.", at);
        for (var current = path; !string.Equals(current, root, PathComparison);
             current = Path.GetDirectoryName(current)!)
            if ((File.Exists(current) || Directory.Exists(current)) &&
                File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw metadata.Error($"Payload path '{relativePath}' uses a symbolic link outside the declared package closure.", at);
        return path;
    }
}
