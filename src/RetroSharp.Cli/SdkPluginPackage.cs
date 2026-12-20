namespace RetroSharp.Cli;

using System.Reflection;
using System.Text.Json;
using RetroSharp.Sdk.Plugin;

/// <summary>Declarative local package metadata. Reading it never loads plugin code.</summary>
internal sealed record SdkPluginPackage(
    string ManifestPath,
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
    internal const string ManifestName = "retrosharp-package.json";
    internal static string HostContractVersion => ProductVersion(typeof(ISdkPluginEntryPoint).Assembly);
    internal static string HostCompilerVersion => ProductVersion(typeof(CliRunner).Assembly);

    // Only explicit metadata or the fixed package layout is recognized, never ancestor discovery.
    internal static string? FindManifest(string assemblyPath)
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
        if (dependencyPaths.Distinct(PathComparer).Count() != dependencyPaths.Length ||
            dependencyPaths.Contains(assemblyPath, PathComparer))
            throw metadata.Error("Plugin dependencies must list each private DLL exactly once and exclude the entry assembly.", "plugin", "dependencies");

        return new SdkPluginPackage(manifestPath, packageId, version, assemblyPath,
            metadata.Text("plugin", "requiredContractVersion"), metadata.Text("plugin", "requiredCompilerAbi"),
            metadata.Text("plugin", "targetFramework"), metadata.Text("plugin", "entryPoint"), dependencyPaths,
            metadata.OptionalText("plugin", "minimumCompilerVersion"), metadata.OptionalText("plugin", "maximumCompilerVersion"));
    }

    internal InvalidOperationException Error(string reason, Exception? inner = null) => new(
        $"SDK plugin '{PackageId}' from '{ManifestPath}' (assembly '{AssemblyPath}'): {reason} " +
        $"Required contract '{RequiredContractVersion}'; host contract '{HostContractVersion}'. " +
        $"Recompile against RetroSharp.Sdk.Plugin.Abstractions {HostContractVersion} and correct the metadata, or select a compatible package/compiler.", inner);

    internal void ValidateCompilerRange()
    {
        try
        {
            var host = SdkPluginVersion.Parse(HostCompilerVersion);
            var minimum = MinimumCompilerVersion is null ? null : SdkPluginVersion.Parse(MinimumCompilerVersion);
            var maximum = MaximumCompilerVersion is null ? null : SdkPluginVersion.Parse(MaximumCompilerVersion);
            if ((minimum is not null && maximum is not null && minimum.CompareTo(maximum) > 0) ||
                (minimum is not null && host.CompareTo(minimum) < 0) ||
                (maximum is not null && host.CompareTo(maximum) > 0))
                throw Error($"Requires compiler in inclusive range [{MinimumCompilerVersion ?? "unbounded"}, {MaximumCompilerVersion ?? "unbounded"}]; available '{HostCompilerVersion}'.");
        }
        catch (FormatException exception)
        {
            throw Error($"Invalid compiler version range: {exception.Message}", exception);
        }
    }

    internal void ValidateDescriptor(SdkPluginDescriptor descriptor)
    {
        var compatibility = descriptor.Compatibility;
        if (descriptor.Id != PackageId || descriptor.Version != Version ||
            descriptor.RequiredCompilerAbi != RequiredCompilerAbi ||
            compatibility.MinimumCompilerVersion != MinimumCompilerVersion ||
            compatibility.MaximumCompilerVersion != MaximumCompilerVersion)
            throw Error($"Descriptor/metadata mismatch: declared id/version/ABI '{PackageId}'/'{Version}'/'{RequiredCompilerAbi}', " +
                $"descriptor '{descriptor.Id}'/'{descriptor.Version}'/'{descriptor.RequiredCompilerAbi}'; compiler bounds must also agree. Descriptor code has executed; registration was refused.");
    }

    private static string ProductVersion(Assembly assembly) =>
        assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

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
