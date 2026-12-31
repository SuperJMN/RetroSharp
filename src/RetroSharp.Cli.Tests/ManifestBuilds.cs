namespace RetroSharp.Cli.Tests;

using System.Text.Json;
using RetroSharp.TestSupport;
using Xunit;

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
/// A build <see cref="ManifestBuilds.Build"/> shares: its ROM, beside the sidecars <see cref="ManifestBuilds.Arguments"/>
/// asks for, what the CLI printed, its capacity report being the output on the targets that have one, and the managed
/// memory the compile allocated.
/// </summary>
internal sealed record ManifestBuild(string Rom, string Output, string Errors, long Allocated)
{
    public string BuildReport => Rom + ".build-report.json";

    /// <summary>The record of the files the build read.</summary>
    public string Inputs => Rom + ".inputs.json";
}

/// <summary>
/// Reads the repository's build manifests and builds their entries through the CLI, as
/// <c>tools/roms/build_all.py</c> does, with every sidecar the target writes.
/// </summary>
internal static class ManifestBuilds
{
    private static readonly SharedBuilds<ManifestBuild> Builds = new();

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

    /// <summary>
    /// The build of <paramref name="entry"/> for <paramref name="target"/> in this checkout, which the tests of a process
    /// share (<see cref="SharedBuilds{T}"/>), so none of them changes its files. <paramref name="content"/> stands for the
    /// entry's path when a test writes the program anew each time: what it wrote.
    /// </summary>
    public static ManifestBuild Build(ManifestEntry entry, string target, string? content = null)
    {
        var input = Path.Combine(TestRepository.Root(), entry.Path);
        return Builds.Get(JsonSerializer.Serialize(new { Entry = entry with { Path = content ?? input }, target }), Path.GetDirectoryName(input), () =>
        {
            var directory = TestTemp.NewDirectory("manifest-build").FullName;
            var build = new ManifestBuild(Path.Combine(directory, entry.Id + SupportedTargets.Find(target)!.RomExtension), "", "", 0);
            string[] capacity = SupportedTargets.Find(target)!.SupportsCapacityReport ? ["--capacity-report"] : [];
            using var output = new StringWriter();
            using var errors = new StringWriter();
            string[] arguments = [.. capacity, "--inputs-out", build.Inputs, .. Arguments(TestRepository.Root(), entry, target, directory, StagePlugins(entry, directory))];
            var before = GC.GetAllocatedBytesForCurrentThread();
            var exitCode = CliRunner.Run(arguments, output, errors);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(exitCode == 0, $"{entry.Id} does not build for {target}:\n{output}{errors}");
            return build with { Output = output.ToString(), Errors = errors.ToString(), Allocated = allocated };
        });
    }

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
