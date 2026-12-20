namespace RetroSharp.Cli.Tests;

using System.Text.Json;

/// <summary>
/// An entry of <c>benchmarks/manifest.json</c> or <c>samples/manifest.json</c>, or a validation fixture's project,
/// with what the CLI needs besides the project to build it.
/// </summary>
internal sealed record ManifestEntry(
    string Kind,
    string Id,
    string Path,
    string[] Targets,
    string[] LibraryPaths,
    string[] PluginProjects)
{
    /// <summary>
    /// What decides how the CLI reads the build: the form of its input (a project or a single source file, which the
    /// CLI resolves each its own way), the top-level keys of a project file, and the manifest options that become CLI
    /// options.
    /// </summary>
    public IEnumerable<string> BuildInputs(string root)
    {
        if (!Path.EndsWith(".retrosharp.json", StringComparison.Ordinal))
        {
            yield return "single source file";
        }
        else
        {
            yield return "project file";
            using var project = JsonDocument.Parse(File.ReadAllText(System.IO.Path.Combine(root, Path)));
            foreach (var property in project.RootElement.EnumerateObject())
            {
                yield return property.Name;
            }
        }

        if (LibraryPaths.Length > 0)
        {
            yield return "--lib-path";
        }

        if (PluginProjects.Length > 0)
        {
            yield return "--sdk-plugin-path";
        }
    }
}

/// <summary>
/// Reads the repository's build manifests and builds their entries through the CLI, as
/// <c>tools/roms/build_all.py</c> does, with every sidecar the target writes.
/// </summary>
internal static class ManifestBuilds
{
    /// <summary>The frozen game copies of <c>benchmarks/manifest.json</c>, in manifest order.</summary>
    public static IReadOnlyList<ManifestEntry> Benchmarks() => Read("benchmarks");

    /// <summary>The samples of <c>samples/manifest.json</c>, in manifest order.</summary>
    public static IReadOnlyList<ManifestEntry> Samples() => Read("samples");

    /// <summary>The project of each validation fixture, which has no manifest, in path order.</summary>
    public static IReadOnlyList<ManifestEntry> Fixtures() =>
        Directory.GetDirectories(Path.Combine(TestRepository.Root(), "validation", "fixtures"))
            .Order(StringComparer.Ordinal)
            .SelectMany(directory => Directory.GetFiles(directory, "*.retrosharp.json").Order(StringComparer.Ordinal))
            .Select(project =>
            {
                using var json = JsonDocument.Parse(File.ReadAllText(project));
                return new ManifestEntry(
                    "validation",
                    Path.GetFileName(Path.GetDirectoryName(project))!,
                    Path.GetRelativePath(TestRepository.Root(), project),
                    json.RootElement.TryGetProperty("targets", out var targets)
                        ? targets.EnumerateArray().Select(target => target.GetString()!).ToArray()
                        : [],
                    [],
                    []);
            })
            .ToArray();

    /// <summary>
    /// The CLI arguments that build <paramref name="entry"/> for <paramref name="target"/> into
    /// <paramref name="directory"/>, reading its inputs under <paramref name="root"/>, with the plugins already staged
    /// at <paramref name="pluginPaths"/>.
    /// </summary>
    public static string[] Arguments(string root, ManifestEntry entry, string target, string directory, IEnumerable<string> pluginPaths)
    {
        var supported = SupportedTargets.Find(target)!;
        var rom = Path.Combine(directory, entry.Id + supported.RomExtension);
        var arguments = new List<string> { "--target", target, "--out", rom, "--build-report-out", rom + ".build-report.json" };
        if (supported.WritesRuntimeAbi)
        {
            arguments.AddRange(["--runtime-abi-out", rom + ".runtime-abi.json"]);
        }

        if (supported.WritesSymbols)
        {
            arguments.AddRange(["--symbols-out", rom + ".sym"]);
        }

        foreach (var libraryPath in entry.LibraryPaths)
        {
            arguments.AddRange(["--lib-path", Path.Combine(root, libraryPath)]);
        }

        foreach (var pluginPath in pluginPaths)
        {
            arguments.AddRange(["--sdk-plugin-path", pluginPath]);
        }

        arguments.Add(Path.Combine(root, entry.Path));
        return arguments.ToArray();
    }

    /// <summary>Stages each plugin project of <paramref name="entry"/> under <paramref name="directory"/>.</summary>
    public static string[] StagePlugins(ManifestEntry entry, string directory) =>
        entry.PluginProjects.Select(project => SdkPluginPackageFixture.StageFromProject(directory, project)).ToArray();

    private static IReadOnlyList<ManifestEntry> Read(string kind)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(TestRepository.Root(), kind, "manifest.json")));
        return manifest.RootElement.GetProperty(kind).EnumerateArray()
            .Select(entry => new ManifestEntry(
                kind,
                entry.GetProperty("id").GetString()!,
                entry.GetProperty("path").GetString()!,
                entry.GetProperty("targets").EnumerateArray().Select(target => target.GetString()!).ToArray(),
                entry.TryGetProperty("libraryPaths", out var libraryPaths)
                    ? libraryPaths.EnumerateArray().Select(path => path.GetString()!).ToArray()
                    : [],
                entry.TryGetProperty("pluginProjects", out var pluginProjects)
                    ? pluginProjects.EnumerateArray().Select(path => path.GetString()!).ToArray()
                    : []))
            .ToArray();
    }
}
