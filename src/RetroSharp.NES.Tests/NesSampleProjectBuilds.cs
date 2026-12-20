namespace RetroSharp.NES.Tests;

using System.Collections.Concurrent;
using System.Text.Json;
using RetroSharp.NES;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.AI;

/// <summary>
/// Builds a repository sample or validation fixture for NES the same way the CLI does, but keeps
/// the <see cref="NesRomBuildResult"/> so a test can inspect the build report. The CLI's own
/// project resolution is file-scoped, so the small amount of manifest handling a probe needs is
/// mirrored here rather than widened in production code.
/// <para>
/// A sample is either a bare source file or a <c>.retrosharp.json</c> project; callers do not need
/// to know which, because <see cref="Build"/> accepts either and hides the source composition,
/// library and plugin plumbing behind it.
/// </para>
/// </summary>
internal static class NesSampleProjectBuilds
{
    private static readonly JsonSerializerOptions ManifestOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Every NES-capable entry of <c>samples/manifest.json</c> and <c>benchmarks/manifest.json</c>, in manifest order.</summary>
    internal static IReadOnlyList<NesSample> NesSamples() => NesSampleCatalog.NesSamples();

    /// <summary>
    /// Every NES sample plus every versioned validation fixture that declares the target, which is
    /// the widest set a whole-repository survey can speak for.
    /// </summary>
    internal static IReadOnlyList<NesSample> NesSamplesAndFixtures()
    {
        var samples = new List<NesSample>(NesSamples());
        samples.AddRange(Directory
            .EnumerateDirectories(TestRepository.Directory("validation/fixtures"))
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.retrosharp.json"))
            .Where(DeclaresNes)
            .Select(path => new NesSample(
                "fixture:" + Path.GetFileName(Path.GetDirectoryName(path)!),
                "validation/fixtures/" + Path.GetFileName(Path.GetDirectoryName(path)!) + "/" +
                Path.GetFileName(path)))
            .OrderBy(sample => sample.RelativePath, StringComparer.Ordinal));
        return samples;
    }

    // Lazy values, so tests that ask for the same sample at once share one compilation.
    private static readonly Lazy<IReadOnlyDictionary<string, NesSample>> CatalogByPath =
        new(() => NesSampleCatalog.NesSamples().ToDictionary(sample => sample.RelativePath, StringComparer.Ordinal));

    private static readonly ConcurrentDictionary<string, Lazy<NesRomBuildResult>> BuildCache = new(StringComparer.Ordinal);

    internal static NesRomBuildResult Build(string relativePath)
    {
        var cached = BuildCache.GetOrAdd(relativePath, path => new(() =>
        {
            var (source, baseDirectory, libraryPaths, libraries, pluginRegistry, assetImports, projectImmutableData) = Compose(path);
            return ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                source,
                baseDirectory,
                sdkLibraryRegistry: libraryPaths.Count == 0 ? null : SdkLibraryRegistry.FromDirectories(libraryPaths),
                sdkLibraryImports: libraries,
                sdkPluginRegistry: pluginRegistry,
                assetImports: assetImports,
                projectImmutableData: projectImmutableData);
        })).Value;
        return cached with { Rom = (byte[])cached.Rom.Clone() };
    }

    private static (SdkProjectSources Source, string BaseDirectory, IReadOnlyList<string> LibraryPaths,
        IReadOnlyList<string> Libraries,
        SdkPluginRegistry? PluginRegistry,
        IReadOnlyList<SdkPluginAssetImportRequest> AssetImports,
        IReadOnlyList<ProjectImmutableDataTable> ProjectImmutableData) Compose(string relativePath)
    {
        var fullPath = TestRepository.File(relativePath);
        var directory = Path.GetDirectoryName(fullPath)!;
        if (!fullPath.EndsWith(".retrosharp.json", StringComparison.OrdinalIgnoreCase))
        {
            return (File.ReadAllText(fullPath), directory, [], [], null, [], []);
        }

        var manifest = Read(fullPath);
        CatalogByPath.Value.TryGetValue(relativePath, out var catalogEntry);
        var manifestLibraries = (catalogEntry?.LibraryPaths ?? []).Select(TestRepository.Directory);
        var pluginRegistry = ResolvePlugins(catalogEntry?.PluginProjects);
        var sourceFiles = (manifest.Sources ?? [])
            .Select(source => new PhysicalNamespaceSourceFile(
                Path.Combine(directory, source),
                File.ReadAllText(Path.Combine(directory, source))))
            .ToArray();
        // The project as the CLI reads it.
        var source = string.IsNullOrWhiteSpace(manifest.NamespaceMode)
            ? SdkProjectSources.Plain(sourceFiles)
            : SdkProjectSources.InNamespaces(
                sourceFiles,
                string.IsNullOrWhiteSpace(manifest.RootNamespace) ? "RetroSharpProject" : manifest.RootNamespace,
                Path.Combine(directory, manifest.SourceRoot ?? "src"));

        var assetImports = (manifest.Resources ?? [])
            .Select(resource =>
            {
                var declaredPath = resource.Path
                    ?? throw new InvalidOperationException($"Project resource '{resource.Name}' has no path.");
                var resolvedPath = Path.GetFullPath(Path.Combine(directory, declaredPath));
                return new SdkPluginAssetImportRequest(
                    resource.Importer ?? throw new InvalidOperationException($"Project resource '{resource.Name}' has no importer."),
                    resource.Name ?? throw new InvalidOperationException("Project resource has no name."),
                    declaredPath,
                    resolvedPath,
                    File.ReadAllBytes(resolvedPath));
            })
            .ToArray();
        var projectImmutableData = ReadProjectImmutableData(directory, manifest);

        return (
            source,
            directory,
            (manifest.LibraryPaths ?? []).Select(path => Path.Combine(directory, path))
                .Concat(manifestLibraries)
                .Prepend(TestRepository.Directory("sdk/RetroSharp.Portable2D"))
                .Distinct(StringComparer.Ordinal)
                .ToArray(),
            manifest.Libraries ?? [],
            pluginRegistry,
            assetImports,
            projectImmutableData);
    }

    private static SdkPluginRegistry? ResolvePlugins(string[]? pluginProjects)
    {
        if (pluginProjects is null || pluginProjects.Length == 0)
        {
            return null;
        }

        var plugins = pluginProjects.Select(project => project switch
        {
            "src/RetroSharp.Sdk.Plugins.AI/RetroSharp.Sdk.Plugins.AI.csproj" => AIPlugin.Create(),
            _ => throw new NotSupportedException($"In-process NES sample build cannot load plugin project '{project}'."),
        }).ToArray();
        return Portable2DTestLibrary.WithPortable2D(new SdkPluginRegistry(plugins));
    }

    private static IReadOnlyList<ProjectImmutableDataTable> ReadProjectImmutableData(string directory, Manifest manifest)
    {
        var tables = new List<ProjectImmutableDataTable>();
        foreach (var data in manifest.ImmutableData ?? [])
        {
            tables.AddRange(ProjectImmutableDataReader.Read(data.Name!, data.Path!,
                File.ReadAllText(Path.Combine(directory, data.Path!))));
        }

        return tables;
    }

    private static bool DeclaresNes(string projectPath) =>
        (Read(projectPath).Targets ?? []).Contains("nes", StringComparer.OrdinalIgnoreCase);

    private static Manifest Read(string projectPath) =>
        JsonSerializer.Deserialize<Manifest>(File.ReadAllText(projectPath), ManifestOptions)
        ?? throw new InvalidOperationException($"RetroSharp project '{projectPath}' is empty.");

    private sealed record Manifest
    {
        public string[]? Targets { get; init; }

        public string[]? Sources { get; init; }

        public string[]? Libraries { get; init; }

        public string[]? LibraryPaths { get; init; }

        public Resource[]? Resources { get; init; }

        public ImmutableData[]? ImmutableData { get; init; }

        public string? SourceRoot { get; init; }

        public string? RootNamespace { get; init; }

        public string? NamespaceMode { get; init; }
    }

    private sealed record Resource
    {
        public string? Name { get; init; }

        public string? Importer { get; init; }

        public string? Path { get; init; }
    }

    private sealed record ImmutableData
    {
        public string? Name { get; init; }

        public string? Path { get; init; }
    }
}
