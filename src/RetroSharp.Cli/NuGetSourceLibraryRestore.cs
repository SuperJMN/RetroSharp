namespace RetroSharp.Cli;

using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Collections.Immutable;
using System.Xml;
using NuGet.Commands;
using NuGet.Common;
using NuGet.Configuration;
using NuGet.Frameworks;
using NuGet.LibraryModel;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.ProjectModel;
using NuGet.Protocol;
using NuGet.Protocol.Core.Types;
using NuGet.Versioning;
using RetroSharp.Core;
using RetroSharp.Sdk;

/// <summary>
/// Host-only NuGet restore for declarative RetroSharp source libraries and SDK packages. It deliberately
/// uses NuGet's restore engine in the host: no package assembly, MSBuild props/targets,
/// tool, or script is loaded during restore or passed to a compiler layer.
/// </summary>
internal static class NuGetSourceLibraryRestore
{
    private const string LockFileName = "retrosharp.lock.json";
    private const string PackageManifestName = "retrosharp-package.json";
    private const string LibraryManifestPath = "retrosharp/retrosharp-library.json";

    internal static RestoredSourceLibraries Resolve(
        string projectDirectory,
        string projectPath,
        RetroSharpProjectManifest manifest,
        CliOptions options,
        IReadOnlyList<string>? targets = null,
        string? stagedLockPath = null)
    {
        var lockName = ProjectMutexName(projectDirectory);
        using var restoreMutex = new Mutex(false, lockName);
        var mutexAcquired = false;
        try
        {
            try
            {
                mutexAcquired = restoreMutex.WaitOne(TimeSpan.FromMinutes(2));
            }
            catch (AbandonedMutexException)
            {
                // The previous process died while restoring.  Windows and Unix both grant this
                // waiter ownership with AbandonedMutexException, so it is safe to recover using
                // the staged/atomic restore flow below rather than turning a repairable crash
                // into a permanent timeout.
                mutexAcquired = true;
            }

            if (!mutexAcquired)
                throw new TimeoutException(
                    $"Timed out waiting to restore source libraries for '{projectPath}'. Another RetroSharp build is still restoring this project.");
            return ResolveLocked(projectDirectory, projectPath, manifest, options, targets, stagedLockPath);
        }
        finally
        {
            if (mutexAcquired) restoreMutex.ReleaseMutex();
        }
    }

    /// <summary>
    /// What an earlier restore left for a project, read without restoring and without waiting: null while another
    /// process holds the project's restore lock. Throws, like <c>--no-restore</c>, when the project is not restored or
    /// its lock and cache disagree.
    /// </summary>
    internal static RestoredSourceLibraries? ReadRestored(
        string projectDirectory,
        string projectPath,
        RetroSharpProjectManifest manifest,
        IReadOnlyList<string> targets)
    {
        using var restoreMutex = new Mutex(false, ProjectMutexName(projectDirectory));
        bool mutexAcquired;
        try
        {
            mutexAcquired = restoreMutex.WaitOne(TimeSpan.Zero);
        }
        catch (AbandonedMutexException)
        {
            mutexAcquired = true;
        }

        if (!mutexAcquired)
        {
            return null;
        }

        try
        {
            var options = new CliOptions(projectPath, null, null, null, null, [], [], NoRestore: true);
            return ResolveLocked(projectDirectory, projectPath, manifest, options, targets, null);
        }
        finally
        {
            restoreMutex.ReleaseMutex();
        }
    }

    internal static string ProjectMutexName(string projectDirectory) =>
        "RetroSharp.SourceRestore." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(projectDirectory))));

    private static RestoredSourceLibraries ResolveLocked(
        string projectDirectory,
        string projectPath,
        RetroSharpProjectManifest manifest,
        CliOptions options,
        IReadOnlyList<string>? targets,
        string? stagedLockPath)
    {
        var project = manifest.File;
        var (dependencies, sdkDependencies) = DeclaredDependencies(manifest);
        if (dependencies.Count == 0)
        {
            return new RestoredSourceLibraries([], []);
        }

        // Edits can repair a bad pin. Only the graph we intend to restore needs exact versions.
        foreach (var (id, dependency) in dependencies)
            if (!NuGetVersion.TryParse(dependency.Version, out _))
                throw Diagnostics.Error(dependency.Location, DiagnosticCodes.ProjectFieldInvalid,
                    $"NuGet package '{id}' needs an exact version such as '1.2.3'.");

        if (options.Offline && !options.NoRestore)
        {
            // Offline is intentionally stronger than a best-effort NuGet switch: no feed is
            // consulted at all, so an unavailable package has an unambiguous repair.
            options = options with { NoRestore = true };
        }

        var sources = NormalizeSources(projectDirectory, project, manifest.PackageSources, manifest.PackageSourceMappings);
        var cachePath = Path.Combine(projectDirectory, ".retrosharp", "packages");
        var lockPath = stagedLockPath ?? Path.Combine(projectDirectory, LockFileName);
        // --restore is the explicit repair/update command: a stale or malformed old lock is
        // input to be replaced, not a precondition for restoration.
        var lockGraph = options.Restore ? null : File.Exists(lockPath) ? ReadLock(lockPath) : null;

        if (options.LockedMode && lockGraph is null)
        {
            throw Diagnostics.Error(SourceSpan.WholeFile(project), DiagnosticCodes.SdkLockInvalid,
                $"Locked restore requires '{lockPath}'. Run retrosharp --restore once to create it.");
        }

        if (lockGraph is not null)
        {
            ValidateDirectDependencies(lockPath, dependencies, lockGraph);
            ValidateSourceMappings(projectPath, cachePath, sources, lockGraph);
        }

        if (options.Restore || lockGraph is null || !HasAllMaterial(cachePath, lockGraph))
        {
            if (options.NoRestore)
            {
                var mode = options.Offline ? "--offline" : "--no-restore";
                throw ProjectManifestReader.Error(project, DiagnosticCodes.SdkPackageCacheInvalid,
                    $"NuGet source libraries are missing from '{cachePath}' ({mode} forbids restore). " +
                    "Reconnect the declared feed and run retrosharp --restore, or remove the flag.",
                    manifest.PackageDependencies is { Count: > 0 } ? "packageDependencies" : "sdkDependencies");
            }

            Restore(project, projectDirectory, lockPath, cachePath, dependencies, sources,
                options.LockedMode || (lockGraph is not null && !options.Restore));
            lockGraph = ReadLock(lockPath);
            ValidateDirectDependencies(lockPath, dependencies, lockGraph);
            ValidateSourceMappings(projectPath, cachePath, sources, lockGraph);
        }
        var packages = ValidatePackages(cachePath, lockGraph!, sdkDependencies);
        var restored = new RestoredSourceLibraries(
            packages.Select(package => package.Import).ToArray(),
            packages.Where(package => package.ManifestPath is not null)
                .Select(package => new RestoredSdkPackage(package.Id, package.Version, package.ManifestPath!, package.Import, package.Activated))
                .ToArray());
        // Standalone restore has no program. A build checks the same contracts after reading the selected sources.
        if (targets is not null) restored.RequireTargets(targets);
        return restored;
    }

    internal static (Dictionary<string, Dependency> All, Dictionary<string, Dependency> Sdk) DeclaredDependencies(
        RetroSharpProjectManifest manifest)
    {
        var project = manifest.File;
        var dependencies = NormalizeDependencies(project, "packageDependencies", manifest.PackageDependencies);
        var sdkDependencies = NormalizeDependencies(project, "sdkDependencies", manifest.SdkDependencies);
        foreach (var dependency in sdkDependencies)
            if (!dependencies.TryAdd(dependency.Key, dependency.Value))
                throw Diagnostics.Error(dependency.Value.Location, DiagnosticCodes.ProjectDeclaredTwice,
                    $"RetroSharp project '{project.Path}' declares '{dependency.Key}' in both packageDependencies and sdkDependencies. Declare a product once.");
        return (dependencies, sdkDependencies);
    }

    /// <summary>The products the project declares in <paramref name="field"/>, by id.</summary>
    private static Dictionary<string, Dependency> NormalizeDependencies(
        SourceFile project,
        string field,
        Dictionary<string, string>? declared)
    {
        var dependencies = new Dictionary<string, Dependency>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in declared ?? [])
        {
            var key = new JsonLocations.Key(pair.Key);
            var id = pair.Key.Trim();
            var version = pair.Value?.Trim() ?? string.Empty;
            if (id.Length == 0)
            {
                throw ProjectManifestReader.Error(project, DiagnosticCodes.ProjectFieldInvalid,
                    $"Use a nonempty NuGet package id in {field}.", field, key);
            }

            if (!dependencies.TryAdd(id, new Dependency(pair.Key, version, JsonLocations.Of(project, field, key))))
            {
                throw ProjectManifestReader.Error(project, DiagnosticCodes.ProjectDeclaredTwice,
                    $"RetroSharp project '{project.Path}' declares NuGet package '{id}' more than once. Keep one version for each package id.", field, key);
            }
        }

        return dependencies;
    }

    private static IReadOnlyList<PackageFeed> NormalizeSources(
        string projectDirectory,
        SourceFile project,
        string[]? declared,
        Dictionary<string, string[]>? mappings)
    {
        var sources = (declared ?? [])
            .Select((source, index) => !string.IsNullOrWhiteSpace(source)
                ? source.Trim()
                : throw ProjectManifestReader.Error(project, DiagnosticCodes.ProjectFieldInvalid,
                    "The package source is empty. Supply a feed URL or directory.", "packageSources", index))
            .ToArray();
        if (sources.Length == 0)
        {
            throw ProjectManifestReader.Error(project, DiagnosticCodes.ProjectFieldInvalid,
                $"RetroSharp project '{project.Path}' with packageDependencies must declare packageSources.", "packageSources");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var feeds = sources.Select((source, index) =>
        {
            var feed = NormalizeFeed(projectDirectory, project, source, index, mappings, sources.Length == 1);
            if (!seen.Add(feed.Value))
                throw ProjectManifestReader.Error(project, DiagnosticCodes.ProjectDeclaredTwice,
                    $"The package source '{source}' is declared more than once. Keep one entry for each feed.", "packageSources", index);
            return feed;
        }).OrderBy(feed => feed.Value, StringComparer.Ordinal).ToArray();
        var overlaps = feeds.SelectMany((feed, index) => feeds.Skip(index + 1)
            .SelectMany(other => feed.Patterns.Where(pattern => other.Patterns.Any(otherPattern => PatternsOverlap(pattern, otherPattern)))
                .Select(pattern => (feed, other, pattern))))
            .FirstOrDefault();
        if (overlaps.feed is not null)
            throw ProjectManifestReader.Error(project, DiagnosticCodes.ProjectFieldInvalid,
                $"RetroSharp project '{project.Path}' maps overlapping package pattern '{overlaps.pattern}' to both '{overlaps.feed.Value}' and '{overlaps.other.Value}'.",
                "packageSourceMappings");
        return feeds;
    }

    private static bool PatternsOverlap(string left, string right)
    {
        var leftPrefix = left.TrimEnd('*');
        var rightPrefix = right.TrimEnd('*');
        var leftWildcard = left.EndsWith('*');
        var rightWildcard = right.EndsWith('*');
        return leftWildcard && rightWildcard ? leftPrefix.StartsWith(rightPrefix, StringComparison.OrdinalIgnoreCase) || rightPrefix.StartsWith(leftPrefix, StringComparison.OrdinalIgnoreCase)
            : leftWildcard ? right.StartsWith(leftPrefix, StringComparison.OrdinalIgnoreCase)
            : rightWildcard ? left.StartsWith(rightPrefix, StringComparison.OrdinalIgnoreCase)
            : string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    private static PackageFeed RequireMappedFeed(string projectPath, IReadOnlyList<PackageFeed> sources, LockGraph graph, LockedPackage package) =>
        sources.FirstOrDefault(source => source.Patterns.Any(pattern =>
            pattern == "*" || (pattern.EndsWith('*')
                ? package.Id.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase)
                : string.Equals(package.Id, pattern, StringComparison.OrdinalIgnoreCase))))
        ?? throw graph.Error(package, $"RetroSharp project '{projectPath}' does not map locked package '{package.Id}' to a declared package source. Update packageSourceMappings or run retrosharp --restore.");

    private static string RequireCachedSource(string metadataPath, LockedPackage package) =>
        CachedSource(metadataPath)
        ?? throw ResourceFiles.Error(metadataPath, DiagnosticCodes.SdkPackageCacheInvalid,
            $"NuGet cache metadata for '{package.Id}' has no valid package source. Clear the package from the project cache and run retrosharp --restore.");

    private static void ValidateSourceMappings(string projectPath, string cachePath, IReadOnlyList<PackageFeed> sources, LockGraph graph)
    {
        foreach (var package in graph.Packages)
        {
            var mapped = RequireMappedFeed(projectPath, sources, graph, package);
            var metadataPath = Path.Combine(PackageDirectory(cachePath, package), ".nupkg.metadata");
            if (!File.Exists(metadataPath)) continue;
            var origin = RequireCachedSource(metadataPath, package);
            if (graph.HasSourceProvenance
                    ? !graph.SourceProvenance.TryGetValue(package.Id, out var provenance)
                        || !string.Equals(provenance.Declared, mapped.Declared, StringComparison.Ordinal)
                        || !string.Equals(provenance.OriginSha256, SourceFingerprint(origin), StringComparison.Ordinal)
                    : !string.Equals(origin.TrimEnd('/'), mapped.Value.TrimEnd('/'), StringComparison.Ordinal))
                throw ResourceFiles.Error(metadataPath, DiagnosticCodes.SdkPackageCacheInvalid,
                    $"NuGet package '{package.Id}' was cached from '{origin}', but packageSourceMappings now authorizes '{mapped.Declared}'. Run retrosharp --restore after clearing this package from the project cache.");
        }
    }

    /// <summary>
    /// The source NuGet's cache metadata at <paramref name="metadataPath"/> records the package was cached from, or none
    /// when it cannot be read, is not JSON or records no source string.
    /// </summary>
    private static string? CachedSource(string metadataPath)
    {
        try
        {
            using var metadata = JsonDocument.Parse(InputFiles.ReadAllText(metadataPath));
            return metadata.RootElement.ValueKind == JsonValueKind.Object
                && metadata.RootElement.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.String
                    ? source.GetString()
                    : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static PackageFeed NormalizeFeed(string projectDirectory, SourceFile project, string declared, int index,
        Dictionary<string, string[]>? mappings, bool isOnlyFeed)
    {
        var source = declared;
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && !uri.IsFile && uri.UserInfo.Length != 0)
            throw ProjectManifestReader.Error(project, DiagnosticCodes.ProjectFieldInvalid,
                $"RetroSharp project '{project.Path}' packageSources must not embed credentials.", "packageSources", index);
        if (!Uri.TryCreate(source, UriKind.Absolute, out uri) || uri.IsFile)
            source = ProjectManifestReader.ResolveItemPath(projectDirectory, project, source, "package source", "packageSources", index);
        var patterns = mappings is not null && mappings.TryGetValue(declared, out var configured) ? configured : null;
        if (patterns is null && !isOnlyFeed)
            throw ProjectManifestReader.Error(project, DiagnosticCodes.ProjectFieldInvalid,
                $"RetroSharp project '{project.Path}' must map source '{declared}' in packageSourceMappings; multiple feeds never fall back.", "packageSourceMappings");
        patterns ??= ["*"];
        if (patterns.Length == 0)
            throw ProjectManifestReader.Error(project, DiagnosticCodes.ProjectFieldInvalid,
                $"RetroSharp project '{project.Path}' source '{declared}' has an empty package source mapping.", "packageSourceMappings", new JsonLocations.Key(declared));
        for (var pattern = 0; pattern < patterns.Length; pattern++)
            if (string.IsNullOrWhiteSpace(patterns[pattern]))
                throw ProjectManifestReader.Error(project, DiagnosticCodes.ProjectFieldInvalid,
                    $"Source '{declared}' has an empty package source mapping. Supply a package id or prefix pattern.",
                    "packageSourceMappings", new JsonLocations.Key(declared), pattern);
        return new PackageFeed(declared, source, patterns.Select(pattern => pattern.Trim()).OrderBy(pattern => pattern, StringComparer.Ordinal).ToArray());
    }

    private static void Restore(
        SourceFile project,
        string projectDirectory,
        string lockPath,
        string cachePath,
        IReadOnlyDictionary<string, Dependency> dependencies,
        IReadOnlyList<PackageFeed> sources,
        bool locked)
    {
        var restoreDirectory = Path.Combine(projectDirectory, ".retrosharp", "restore", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(restoreDirectory);
        try
        {
            Directory.CreateDirectory(cachePath);
            var projectFile = Path.Combine(restoreDirectory, "RetroSharp.SourceLibraries.csproj");
            var configFile = Path.Combine(restoreDirectory, "NuGet.Config");
            var stagedLockPath = Path.Combine(restoreDirectory, LockFileName);
            if (locked) File.Copy(lockPath, stagedLockPath, overwrite: true);
            WriteConfig(configFile, sources);

            var framework = NuGetFramework.Parse("net10.0");
            var packageSources = sources.Select(source => new PackageSource(source.Value)).ToList();
            var frameworkInfo = new TargetFrameworkInformation
            {
                FrameworkName = framework,
                TargetAlias = "net10.0",
                Dependencies = dependencies.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(pair => new LibraryDependency(new LibraryRange(pair.Key,
                        VersionRange.Parse($"[{pair.Value.Version}]"), LibraryDependencyTarget.Package)))
                    .ToImmutableArray(),
            };
            var spec = new PackageSpec([frameworkInfo])
            {
                Name = "RetroSharp.SourceLibraries",
                FilePath = projectFile,
                RestoreMetadata = new ProjectRestoreMetadata
                {
                    ProjectName = "RetroSharp.SourceLibraries",
                    ProjectPath = projectFile,
                    ProjectUniqueName = projectFile,
                    ProjectStyle = ProjectStyle.PackageReference,
                    OutputPath = restoreDirectory,
                    PackagesPath = cachePath,
                    Sources = packageSources,
                    ConfigFilePaths = [configFile],
                    RestoreLockProperties = new RestoreLockProperties("true", stagedLockPath, locked),
                },
            };
            spec.RestoreMetadata.OriginalTargetFrameworks.Add("net10.0");
            spec.RestoreMetadata.TargetFrameworks.Add(new ProjectRestoreMetadataFrameworkInfo(framework)
            {
                TargetAlias = "net10.0",
            });
            var graph = new DependencyGraphSpec();
            graph.AddProject(spec);
            graph.AddRestore(spec.RestoreMetadata.ProjectUniqueName);
            using var cacheContext = new SourceCacheContext();
            var restoreArgs = new RestoreArgs
            {
                CacheContext = cacheContext,
                ConfigFile = configFile,
                GlobalPackagesFolder = cachePath,
                DisableParallel = true,
                Log = NullLogger.Instance,
                Sources = packageSources.Select(source => source.Source).ToList(),
                PreLoadedRequestProviders = [new DependencyGraphSpecRequestProvider(new RestoreCommandProvidersCache(), graph)],
            };
            IReadOnlyList<RestoreSummary> summaries;
            try
            {
                summaries = RestoreRunner.RunAsync(restoreArgs).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is PackagingException or InvalidDataException or XmlException or IOException or UnauthorizedAccessException)
            {
                throw Diagnostics.Error(SourceSpan.WholeFile(project), DiagnosticCodes.SdkRestoreFailed,
                    $"NuGet restore failed before compilation. Clear the project cache '{cachePath}' and run retrosharp --restore, or check packageSources and exact package versions. {ex.Message.Trim()}");
            }
            if (summaries.Count != 1 || !summaries[0].Success)
            {
                var errors = summaries.SelectMany(summary => summary.Errors).ToArray();
                var detail = string.Join(Environment.NewLine, errors.Select(error => error.Message).TakeLast(12));
                if (errors.Any(error => error.Code is NuGetLogCode.NU1301 or NuGetLogCode.NU1302))
                    throw new IOException($"The declared feed is unreachable. Check packageSources and connectivity, then run retrosharp deps restore. For an existing cache use --offline --locked-mode. {detail}");
                var repair = errors.Any(error => error.Code is NuGetLogCode.NU1107 or NuGetLogCode.NU1605 or NuGetLogCode.NU1109)
                    ? "Package version conflict. Inspect the dependency chains and align the conflicting exact versions in the author packages or project, then run retrosharp deps restore."
                    : "Check packageSources and exact package versions, then run retrosharp deps restore.";
                // NuGet can leave LibraryId empty, including for NU1101. Its prose cannot stand in for the missing id.
                var ids = errors.Where(error => error.Level == LogLevel.Error).Select(error => error.LibraryId).Distinct().ToArray();
                var location = ids is [string id] && dependencies.TryGetValue(id, out var pin)
                    ? pin.Location : SourceSpan.WholeFile(project);
                throw Diagnostics.Error(location, DiagnosticCodes.SdkRestoreFailed, $"NuGet restore failed before compilation. {repair} {detail}");
            }
            WriteSourceProvenance(project.Path, stagedLockPath, cachePath, sources);
            if (!locked)
            {
                if (!File.Exists(stagedLockPath)) throw new InternalCompilerError("NuGet restore completed without producing a lockfile.");
                File.Move(stagedLockPath, lockPath, overwrite: true);
            }
        }
        finally
        {
            if (Directory.Exists(restoreDirectory)) Directory.Delete(restoreDirectory, recursive: true);
        }
    }

    private static void WriteSourceProvenance(string projectPath, string lockPath, string cachePath, IReadOnlyList<PackageFeed> sources)
    {
        var graph = ReadLock(lockPath);
        var provenance = new JsonObject();
        foreach (var package in graph.Packages)
        {
            var mapped = RequireMappedFeed(projectPath, sources, graph, package);
            var metadataPath = Path.Combine(PackageDirectory(cachePath, package), ".nupkg.metadata");
            var origin = RequireCachedSource(metadataPath, package);
            if (!string.Equals(origin.TrimEnd('/'), mapped.Value.TrimEnd('/'), StringComparison.Ordinal))
                throw ResourceFiles.Error(metadataPath, DiagnosticCodes.SdkPackageCacheInvalid,
                    $"NuGet package '{package.Id}' was restored from '{origin}' instead of its mapped source '{mapped.Value}'. Clear the package from the project cache and run retrosharp --restore.");
            provenance[package.Id] = new JsonObject { ["declared"] = mapped.Declared, ["originSha256"] = SourceFingerprint(origin) };
        }
        var document = JsonNode.Parse(InputFiles.ReadAllText(lockPath))!.AsObject();
        document["retrosharpSources"] = provenance;
        File.WriteAllText(lockPath, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
    }

    private static void WriteConfig(string path, IReadOnlyList<PackageFeed> sources)
    {
        // NuGet compares source keys ignoring case, even when the declared paths are case-sensitive.
        string Key(int index) => $"{index + 1}. {sources[index].Declared}";

        using var writer = System.Xml.XmlWriter.Create(path, new System.Xml.XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) });
        writer.WriteStartDocument();
        writer.WriteStartElement("configuration");
        writer.WriteStartElement("packageSources");
        writer.WriteElementString("clear", string.Empty);
        for (var index = 0; index < sources.Count; index++)
        {
            writer.WriteStartElement("add");
            writer.WriteAttributeString("key", Key(index));
            writer.WriteAttributeString("value", sources[index].Value);
            writer.WriteEndElement();
        }
        writer.WriteEndElement();
        writer.WriteStartElement("packageSourceMapping");
        writer.WriteElementString("clear", string.Empty);
        for (var index = 0; index < sources.Count; index++)
        {
            writer.WriteStartElement("packageSource");
            writer.WriteAttributeString("key", Key(index));
            foreach (var pattern in sources[index].Patterns)
            {
                writer.WriteStartElement("package");
                writer.WriteAttributeString("pattern", pattern);
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
        }
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndDocument();
    }

    private static bool HasAllMaterial(string cachePath, LockGraph graph) => graph.Packages.All(package =>
        File.Exists(PackagePath(cachePath, package))
        && File.Exists(Path.Combine(PackageDirectory(cachePath, package), ".nupkg.metadata"))
        && ContentHashMatches(cachePath, package));

    private static IReadOnlyList<ValidatedPackage> ValidatePackages(string cachePath, LockGraph graph,
        IReadOnlyDictionary<string, Dependency> sdkDependencies)
    {
        var manifests = new List<ValidatedPackage>();
        var ordered = OrderPackages(graph);
        foreach (var package in ordered)
        {
            var nupkg = PackagePath(cachePath, package);
            if (!File.Exists(nupkg))
            {
                throw Diagnostics.Error(graph.At(package), DiagnosticCodes.SdkPackageCacheInvalid, $"NuGet package '{package.Id} {package.Version}' is missing. Run retrosharp --restore.");
            }
            if (!ContentHashMatches(cachePath, package))
            {
                throw ResourceFiles.Error(nupkg, DiagnosticCodes.SdkPackageCacheInvalid,
                    $"NuGet package '{package.Id} {package.Version}' does not match the content hash in '{LockFileName}'. Clear the package from the project cache and run retrosharp --restore.");
            }
        }
        ValidateLockGraph(cachePath, graph);
        foreach (var package in ordered)
        {
            var directory = PackageDirectory(cachePath, package);
            var nupkg = PackagePath(cachePath, package);

            var descriptorPath = Path.Combine(directory, PackageManifestName);
            if (!File.Exists(descriptorPath))
            {
                throw ResourceFiles.Error(nupkg, DiagnosticCodes.SdkFileNotFound,
                    $"NuGet package '{package.Id} {package.Version}' is not a RetroSharp source-library package: '{PackageManifestName}' is missing. Select a RetroSharp package or rebuild it with a manifest.");
            }

            var descriptor = ReadDescriptor(descriptorPath, package);
            ValidateArchiveAndExtraction(directory, nupkg, package, descriptor);
            var libraryPath = Path.Combine(directory, LibraryManifestPath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(libraryPath))
            {
                throw Diagnostics.Error(descriptor.Metadata.At("libraryManifest"), DiagnosticCodes.SdkFileNotFound,
                    $"NuGet package '{package.Id} {package.Version}' declares missing library manifest '{LibraryManifestPath}'. Repack the library with its manifest.");
            }

            var importPath = SdkLibraryRegistry.ReadImportWithTargets(libraryPath);
            var activated = sdkDependencies.TryGetValue(package.Id, out var sdk);
            if (sdk is not null && descriptor.Plugin is null)
                throw Diagnostics.Error(sdk.Location, DiagnosticCodes.ProjectDependencyRejected,
                    $"NuGet package '{package.Id} {package.Version}' is source-only; declare it in packageDependencies, not sdkDependencies.");
            manifests.Add(new ValidatedPackage(package.Id, package.Version,
                descriptor.Plugin is null ? null : descriptorPath, importPath, activated));
        }

        // Each direct dependency, sdkDependencies among them, is in the lock (ValidateDirectDependencies), so it was validated above.
        foreach (var sdk in sdkDependencies.Keys)
            if (!manifests.Any(package => package.Activated && string.Equals(package.Id, sdk, StringComparison.OrdinalIgnoreCase)))
                throw new InternalCompilerError($"SDK '{sdk}' was declared in sdkDependencies but is missing from the restored inventory.");

        return manifests;
    }

    private static bool IsForbiddenPackageEntry(string path)
    {
        var lower = path.ToLowerInvariant();
        return lower.EndsWith(".dll", StringComparison.Ordinal) || lower.EndsWith(".exe", StringComparison.Ordinal)
            || lower.EndsWith(".props", StringComparison.Ordinal) || lower.EndsWith(".targets", StringComparison.Ordinal)
            || lower.EndsWith(".ps1", StringComparison.Ordinal) || lower.StartsWith("tools/", StringComparison.Ordinal)
            || lower.StartsWith("build/", StringComparison.Ordinal) || lower.StartsWith("buildtransitive/", StringComparison.Ordinal)
            || lower.StartsWith("plugin/", StringComparison.Ordinal) || lower.StartsWith("lib/", StringComparison.Ordinal);
    }

    /// <summary>
    /// Checks the package's archive against its descriptor and its extracted files: it holds only safe paths, no executable
    /// or build content but the managed DLLs an <c>sdk-plugin</c> declares, each exactly once, and its RetroSharp payload
    /// (the descriptor included) is extracted byte for byte.
    /// </summary>
    private static void ValidateArchiveAndExtraction(string directory, string nupkg, LockedPackage package, PackageDescriptor descriptor)
    {
        using var archive = new ZipArchive(InputFiles.OpenRead(nupkg));
        // The descriptor read is the extracted one, which the loop below compares with the archive's only when there is one.
        if (archive.GetEntry(PackageManifestName) is null)
            throw ResourceFiles.Error(nupkg, DiagnosticCodes.SdkPackageCacheInvalid,
                $"NuGet source package '{package.Id} {package.Version}' extracted content '{PackageManifestName}' does not match its verified archive, which holds none. Run retrosharp --restore.");
        var root = Path.GetDirectoryName(descriptor.Metadata.File.Path)!;
        var declared = descriptor.Plugin is { } plugin
            ? plugin.Dependencies.Select((path, index) => (Path: path, At: new object[] { "plugin", "dependencies", index }))
                .Prepend((Path: plugin.AssemblyPath, At: new object[] { "plugin", "assembly" }))
                .Select(dll => (Entry: Path.GetRelativePath(root, dll.Path).Replace(Path.DirectorySeparatorChar, '/'), dll.Path, dll.At))
                .ToArray()
            : [];
        foreach (var dll in declared)
        {
            if (!dll.Entry.StartsWith("plugin/net10.0/", StringComparison.Ordinal) || !dll.Entry.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                throw descriptor.Metadata.Error($"Managed plugin DLL path '{dll.Entry}' is not a DLL under plugin/net10.0/. List each runtime DLL once under plugin/net10.0/.", dll.At);
            if (archive.Entries.Count(entry => string.Equals(entry.FullName.Replace('\\', '/'), dll.Entry, StringComparison.Ordinal)) != 1)
                throw Diagnostics.Error(descriptor.Metadata.At(dll.At), DiagnosticCodes.SdkPackageContentRejected,
                    $"NuGet SDK package '{package.Id} {package.Version}' is missing declared managed dependency '{dll.Entry}' or contains it more than once. Rebuild the complete package.");
        }

        var allowedPluginFiles = declared.SelectMany(dll => new[] { dll.Entry, Path.ChangeExtension(dll.Entry, ".pdb") }).ToHashSet(StringComparer.Ordinal);
        var inside = Path.GetFullPath(directory) + Path.DirectorySeparatorChar;
        foreach (var entry in archive.Entries)
        {
            var entryPath = entry.FullName.Replace('\\', '/');
            // On Windows a segment such as ".. " is not "..", but the full path trims it to one.
            var extractedPath = IsSafeArchivePath(entryPath) ? Path.GetFullPath(Path.Combine(directory, entryPath.Replace('/', Path.DirectorySeparatorChar))) : null;
            if (extractedPath is null || !extractedPath.StartsWith(inside, StringComparison.Ordinal))
            {
                throw ResourceFiles.Error(nupkg, DiagnosticCodes.SdkPackageContentRejected,
                    $"NuGet source package '{package.Id} {package.Version}' has unsafe archive path '{entryPath}'. Repack with relative paths inside the package.");
            }
            if (entryPath.EndsWith('/')) continue;
            var allowedPluginFile = allowedPluginFiles.Contains(entryPath);
            if (IsForbiddenPackageEntry(entryPath) && !allowedPluginFile)
            {
                throw ResourceFiles.Error(nupkg, DiagnosticCodes.SdkPackageContentRejected,
                    $"NuGet source package '{package.Id} {package.Version}' contains forbidden executable/build content '{entryPath}'. Remove it and pack the product again.");
            }
            // NuGet may normalize nuspec metadata during extraction; only the RetroSharp
            // payload participates in source compilation and therefore needs byte-for-byte
            // provenance against the signed/locked archive.
            if (!string.Equals(entryPath, PackageManifestName, StringComparison.Ordinal)
                && !entryPath.StartsWith("retrosharp/", StringComparison.Ordinal)
                && !allowedPluginFile) continue;

            if (!File.Exists(extractedPath) || !EntryMatchesFile(entry, extractedPath))
            {
                throw ResourceFiles.Error(nupkg, DiagnosticCodes.SdkPackageCacheInvalid,
                    $"NuGet source package '{package.Id} {package.Version}' extracted content '{entryPath}' does not match its verified archive. Run retrosharp --restore.");
            }
        }
        foreach (var dll in declared)
        {
            try
            {
                using var stream = InputFiles.OpenRead(dll.Path);
                using var pe = new PEReader(stream);
                if (pe.HasMetadata && pe.PEHeaders.CorHeader is { } cor &&
                    cor.Flags.HasFlag(CorFlags.ILOnly) && pe.GetMetadataReader().IsAssembly)
                    continue;
            }
            catch (BadImageFormatException) { }
            throw Diagnostics.Error(descriptor.Metadata.At(dll.At), DiagnosticCodes.SdkPackageContentRejected,
                $"NuGet SDK package '{package.Id} {package.Version}' declares native or invalid DLL '{dll.Entry}'. Only IL-only managed runtime dependencies are supported.");
        }
    }

    private static bool IsSafeArchivePath(string path) => !Path.IsPathRooted(path)
        && !path.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(segment => segment == "..")
        && !path.Contains(':');

    private static bool EntryMatchesFile(ZipArchiveEntry entry, string path)
    {
        using var stream = entry.Open();
        using var expected = SHA512.Create();
        using var actual = SHA512.Create();
        var expectedHash = expected.ComputeHash(stream);
        using var file = InputFiles.OpenRead(path);
        return CryptographicOperations.FixedTimeEquals(expectedHash, actual.ComputeHash(file));
    }

    /// <summary>
    /// The package's descriptor, checked against its lock entry, each error placed at its value; an <c>sdk-plugin</c>
    /// descriptor is also read as plugin metadata.
    /// </summary>
    private static PackageDescriptor ReadDescriptor(string path, LockedPackage package)
    {
        var metadata = SdkPackageMetadata.Open(path, reason => $"NuGet package '{package.Id} {package.Version}' has an invalid '{PackageManifestName}': {reason}");
        if (metadata.Integer("schemaVersion") != 1)
            throw metadata.Error("Required schemaVersion is 1.", "schemaVersion");
        var id = metadata.Text("packageId");
        if (!string.Equals(id, package.Id, StringComparison.OrdinalIgnoreCase))
            throw metadata.Error($"It declares packageId '{id}', but the lock pins '{package.Id}'.", "packageId");
        var version = metadata.Text("version");
        if (!string.Equals(version, package.Version, StringComparison.Ordinal))
            throw metadata.Error($"It declares version '{version}', but the lock pins '{package.Version}'.", "version");
        if (metadata.Text("libraryManifest") != LibraryManifestPath)
            throw metadata.Error($"Required libraryManifest is the standard '{LibraryManifestPath}' source layout.", "libraryManifest");
        return metadata.Text("kind") switch
        {
            "source-library" when metadata.Declares("plugin") => throw metadata.Error("A source-library package declares no plugin.", "plugin"),
            "source-library" => new PackageDescriptor(metadata, null),
            "sdk-plugin" => new PackageDescriptor(metadata, SdkPluginPackage.Read(metadata)),
            _ => throw metadata.Error("Required kind is 'source-library' or 'sdk-plugin'.", "kind"),
        };
    }

    private static SourceSpan LockEntryAt(SourceFile file, string framework, string id, params object[] within) =>
        JsonLocations.Of(file, ["dependencies", new JsonLocations.Key(framework), new JsonLocations.Key(id), .. within]);

    /// <summary>The lockfile, read through <see cref="LockFile"/> so that a value of the wrong kind is a <see cref="JsonException"/>.</summary>
    private static LockGraph ReadLock(string lockPath)
    {
        string text;
        try
        {
            text = InputFiles.ReadAllText(lockPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw ResourceFiles.Error(lockPath, DiagnosticCodes.SdkLockInvalid, InvalidLock(lockPath, ex.Message));
        }

        var lockFile = new SourceFile(Path.GetFullPath(lockPath), text);
        LockFile? file;
        try
        {
            file = JsonSerializer.Deserialize<LockFile>(text, LockOptions);
        }
        catch (JsonException ex)
        {
            throw Diagnostics.Error(JsonLocations.Of(lockFile, ex), DiagnosticCodes.SdkLockInvalid, InvalidLock(lockPath, ex.Message));
        }

        var packages = (file?.Dependencies ?? [])
            .SelectMany(framework => (framework.Value ?? []).Select(pair => new LockedPackage(framework.Key, pair.Key,
                pair.Value?.Requested ?? string.Empty, pair.Value?.Resolved ?? string.Empty, pair.Value?.Type ?? string.Empty,
                pair.Value?.ContentHash ?? string.Empty, DependenciesOf(framework.Key, pair.Key, pair.Value?.Dependencies))))
            .ToArray();

        // Package ids match ignoring case, so two keys that differ only in case name one dependency twice.
        IReadOnlyDictionary<string, string> DependenciesOf(string framework, string id, Dictionary<string, string?>? declared)
        {
            var dependencies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, range) in declared ?? [])
                if (!dependencies.TryAdd(key, range ?? string.Empty))
                    throw Diagnostics.Error(LockEntryAt(lockFile, framework, id, "dependencies"), DiagnosticCodes.SdkLockInvalid,
                        InvalidLock(lockPath, $"'{id}' lists dependency '{key}' more than once"));
            return dependencies;
        }

        if (packages.Length == 0)
            throw Diagnostics.Error(JsonLocations.Of(lockFile, "dependencies"), DiagnosticCodes.SdkLockInvalid,
                InvalidLock(lockPath, "contains no resolved packages"));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in packages)
        {
            if (!seen.Add(package.Id))
                throw Diagnostics.Error(LockEntryAt(lockFile, package.Framework, package.Id), DiagnosticCodes.SdkLockInvalid,
                    InvalidLock(lockPath, $"contains duplicate package IDs for '{package.Id}'"));
            if (!NuGetVersion.TryParse(package.Version, out _))
                throw Diagnostics.Error(LockEntryAt(lockFile, package.Framework, package.Id, "resolved"), DiagnosticCodes.SdkLockInvalid,
                    InvalidLock(lockPath, $"'{package.Id}' has no valid resolved version"));
            if (!package.IsDirect && !string.Equals(package.Type, "Transitive", StringComparison.OrdinalIgnoreCase))
                throw Diagnostics.Error(LockEntryAt(lockFile, package.Framework, package.Id, "type"), DiagnosticCodes.SdkLockInvalid,
                    InvalidLock(lockPath, $"'{package.Id}' has no valid dependency type"));
            if (package.IsDirect && !VersionRange.TryParse(package.Requested, out _))
                throw Diagnostics.Error(LockEntryAt(lockFile, package.Framework, package.Id, "requested"), DiagnosticCodes.SdkLockInvalid,
                    InvalidLock(lockPath, $"'{package.Id}' has no valid requested version range"));
        }
        var sources = file!.RetrosharpSources;
        if (sources is not null && (sources.Count != packages.Length
            || packages.Any(package => !sources.ContainsKey(package.Id))
            || sources.Values.Any(source => source?.Declared is null || source.OriginSha256 is null)))
            throw Diagnostics.Error(JsonLocations.Of(lockFile, "retrosharpSources"), DiagnosticCodes.SdkLockInvalid,
                InvalidLock(lockPath, "has incomplete RetroSharp source provenance"));
        var provenance = (sources ?? []).ToDictionary(entry => entry.Key,
            entry => new SourceProvenance(entry.Value!.Declared!, entry.Value.OriginSha256!), StringComparer.OrdinalIgnoreCase);
        return new LockGraph(lockFile, packages, sources is not null, provenance);
    }

    private static string InvalidLock(string lockPath, string reason) =>
        $"NuGet lockfile '{lockPath}' is invalid: {reason}. Run retrosharp --restore to repair it.";

    private static void ValidateDirectDependencies(string lockPath, IReadOnlyDictionary<string, Dependency> dependencies, LockGraph graph)
    {
        var direct = graph.Packages.Where(package => package.IsDirect).ToArray();
        var repair = $"NuGet lockfile '{lockPath}' does not match packageDependencies or sdkDependencies. Run retrosharp --restore to intentionally update the lock; compilation never changes an existing lockfile.";
        foreach (var package in direct)
        {
            if (!dependencies.TryGetValue(package.Id, out var pin))
                throw graph.Error(package, repair, "type");
            if (pin.Version != package.Version)
                throw graph.Error(package, repair, "resolved");
        }
        if (direct.Length != dependencies.Count)
            throw graph.Error(repair, "dependencies");
    }

    private static void ValidateLockGraph(string cachePath, LockGraph graph)
    {
        var lockPath = graph.File.Path;
        var packages = graph.Packages.ToDictionary(package => package.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var package in graph.Packages)
        {
            var nupkg = PackagePath(cachePath, package);
            NuspecReader nuspec;
            try
            {
                using var archive = new PackageArchiveReader(RetroSharp.Core.InputFiles.OpenRead(nupkg));
                using var nuspecStream = archive.GetNuspec();
                nuspec = new NuspecReader(nuspecStream);
            }
            catch (Exception ex) when (ex is InvalidDataException or PackagingException or XmlException or IOException or UnauthorizedAccessException)
            {
                throw ResourceFiles.Error(nupkg, DiagnosticCodes.SdkPackageCacheInvalid,
                    $"NuGet package '{package.Id} {package.Version}' is not a valid package archive: {ex.Message.Trim()} Clear the package from the project cache and run retrosharp --restore.");
            }
            var groups = nuspec.GetDependencyGroups().ToArray();
            var nearest = new FrameworkReducer().GetNearest(NuGetFramework.Parse("net10.0"),
                groups.Select(group => group.TargetFramework));
            var expected = groups.FirstOrDefault(group => group.TargetFramework.Equals(nearest))?.Packages
                .ToDictionary(dependency => dependency.Id, dependency => dependency.VersionRange, StringComparer.OrdinalIgnoreCase)
                ?? new Dictionary<string, VersionRange>(StringComparer.OrdinalIgnoreCase);
            if (package.Dependencies.Count != expected.Count)
                throw graph.Error(package, $"NuGet lockfile '{lockPath}' does not match the dependency graph in '{package.Id} {package.Version}'. Run retrosharp --restore.", "dependencies");
            foreach (var dependency in package.Dependencies)
            {
                expected.TryGetValue(dependency.Key, out var declaredRange);
                VersionRange.TryParse(dependency.Value, out var lockedRange);
                packages.TryGetValue(dependency.Key, out var child);
                NuGetVersion.TryParse(child?.Version, out var childVersion);
                if (declaredRange is null || lockedRange is null || child is null || childVersion is null
                    || !string.Equals(lockedRange.ToNormalizedString(), declaredRange.ToNormalizedString(), StringComparison.Ordinal)
                    || !declaredRange.Satisfies(childVersion))
                    throw graph.Error(package, $"NuGet lockfile '{lockPath}' has an invalid dependency graph for '{package.Id}' -> '{dependency.Key}'. Run retrosharp --restore.",
                        "dependencies", new JsonLocations.Key(dependency.Key));
            }
        }
        var reachable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Visit(string id)
        {
            if (!reachable.Add(id)) return;
            foreach (var child in packages[id].Dependencies.Keys) Visit(child);
        }
        foreach (var package in graph.Packages.Where(package => package.IsDirect)) Visit(package.Id);
        if (reachable.Count != packages.Count)
            throw graph.Error($"NuGet lockfile '{lockPath}' contains packages outside the declared dependency graph. Run retrosharp --restore.", "dependencies");
    }

    private static IReadOnlyList<LockedPackage> OrderPackages(LockGraph graph)
    {
        var packages = graph.Packages.ToDictionary(package => package.Id, StringComparer.OrdinalIgnoreCase);
        var ordered = new List<LockedPackage>();
        var state = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        void Visit(LockedPackage package)
        {
            if (state.TryGetValue(package.Id, out var visiting))
            {
                if (visiting) throw graph.Error(package, $"NuGet lockfile contains a dependency cycle through '{package.Id}'. Run retrosharp --restore to repair it.");
                return;
            }
            state[package.Id] = true;
            foreach (var dependency in package.Dependencies.Keys.OrderBy(id => id, StringComparer.OrdinalIgnoreCase))
                if (packages.TryGetValue(dependency, out var child)) Visit(child);
            state[package.Id] = false;
            ordered.Add(package);
        }
        foreach (var package in graph.Packages.OrderBy(package => package.Id, StringComparer.OrdinalIgnoreCase)) Visit(package);
        return ordered;
    }

    private static string PackageDirectory(string cachePath, LockedPackage package) =>
        Path.Combine(cachePath, package.Id.ToLowerInvariant(), package.Version.ToLowerInvariant());

    private static string PackagePath(string cachePath, LockedPackage package) =>
        Path.Combine(PackageDirectory(cachePath, package), $"{package.Id.ToLowerInvariant()}.{package.Version.ToLowerInvariant()}.nupkg");

    private static bool ContentHashMatches(string cachePath, LockedPackage package)
    {
        var archivePath = PackagePath(cachePath, package);
        var hashPath = archivePath + ".sha512";
        var metadataPath = Path.Combine(PackageDirectory(cachePath, package), ".nupkg.metadata");
        if (package.ContentHash.Length == 0 || !File.Exists(hashPath) || !File.Exists(archivePath) || !File.Exists(metadataPath)) return false;
        string? nugetContentHash;
        try
        {
            using var metadata = JsonDocument.Parse(InputFiles.ReadAllText(metadataPath));
            if (metadata.RootElement.ValueKind != JsonValueKind.Object ||
                !metadata.RootElement.TryGetProperty("contentHash", out var contentHash) ||
                contentHash.ValueKind != JsonValueKind.String) return false;
            nugetContentHash = contentHash.GetString();
        }
        catch (JsonException)
        {
            return false;
        }
        var declared = InputFiles.ReadAllText(hashPath).Trim();
        using var stream = InputFiles.OpenRead(archivePath);
        var actual = Convert.ToBase64String(SHA512.HashData(stream));
        string archiveContentHash;
        try
        {
            using var archive = new PackageArchiveReader(RetroSharp.Core.InputFiles.OpenRead(archivePath));
            archiveContentHash = archive.GetContentHash(CancellationToken.None);
        }
        catch (InvalidDataException)
        {
            // An archive NuGet cannot open, such as a truncated one, matches no hash.
            return false;
        }
        // NuGet computes a signed package's content hash from the archive excluding signature metadata.
        return string.Equals(nugetContentHash, package.ContentHash, StringComparison.Ordinal)
            && string.Equals(archiveContentHash, package.ContentHash, StringComparison.Ordinal)
            && string.Equals(actual, declared, StringComparison.Ordinal);
    }

    // A key the lockfile repeats would hide a package, so it is an error, as a value of the wrong kind is.
    private static readonly JsonSerializerOptions LockOptions = new() { PropertyNameCaseInsensitive = true, AllowDuplicateProperties = false };

    internal static void WriteInventory(string projectPath, RetroSharpProjectManifest project,
        RestoredSourceLibraries restored, TextWriter output)
    {
        if ((project.PackageDependencies?.Count ?? 0) + (project.SdkDependencies?.Count ?? 0) == 0)
        {
            output.WriteLine("No package dependencies are declared.");
            return;
        }
        var directory = Path.GetDirectoryName(projectPath)!;
        var graph = ReadLock(Path.Combine(directory, LockFileName));
        var byId = graph.Packages.ToDictionary(package => package.Id, StringComparer.OrdinalIgnoreCase);
        var roots = (project.PackageDependencies ?? []).Keys.Concat((project.SdkDependencies ?? []).Keys).ToArray();
        foreach (var package in OrderPackages(graph))
        {
            var manifestPath = Path.Combine(PackageDirectory(Path.Combine(directory, ".retrosharp", "packages"), package), PackageManifestName);
            var sdk = restored.SdkPackages.FirstOrDefault(item => string.Equals(item.Id, package.Id, StringComparison.OrdinalIgnoreCase));
            var overridePath = project.LocalOverrides is not null && project.LocalOverrides.TryGetValue(package.Id, out var local)
                ? ProjectManifestReader.ResolveItemPath(directory, project.File, local, "local override", "localOverrides", new JsonLocations.Key(package.Id)) : null;
            var origin = overridePath is null ? "locked package" : "local override";
            var actualManifest = overridePath is null ? manifestPath : Path.Combine(overridePath, PackageManifestName);
            var selectedLibrary = Path.Combine(Path.GetDirectoryName(actualManifest)!, LibraryManifestPath);
            var declaredTargets = SdkLibraryRegistry.ReadTargets(selectedLibrary);
            var targets = declaredTargets.Count > 0 ? string.Join(",", declaredTargets) : "any";
            var chain = FindChain(package.Id, roots, byId);
            output.WriteLine($"{package.Id} {package.Version} | {origin} | {actualManifest} | activated={(sdk?.Activated == true)} | targets={targets} | via={chain}");
            if (sdk?.Activated == true)
            {
                var pluginPackage = SdkPluginPackage.Read(actualManifest);
                var descriptor = SdkPluginAssemblyLoader.LoadDescriptor(actualManifest, pluginPackage);
                var capabilities = string.Join(",", descriptor.Capabilities.Select(item => item.CapabilityId));
                output.WriteLine($"  plugin={pluginPackage.AssemblyPath} | ABI={pluginPackage.RequiredCompilerAbi} | contract={pluginPackage.RequiredContractVersion} | capabilities={capabilities} | execution=activated on build");
            }
        }
    }

    private static string FindChain(string id, IReadOnlyList<string> roots, IReadOnlyDictionary<string, LockedPackage> packages)
    {
        var queue = new Queue<(string Id, string Chain)>();
        foreach (var root in roots.OrderBy(value => value, StringComparer.OrdinalIgnoreCase))
            queue.Enqueue((root, root));
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (queue.TryDequeue(out var entry))
        {
            if (!visited.Add(entry.Id)) continue;
            if (string.Equals(entry.Id, id, StringComparison.OrdinalIgnoreCase)) return entry.Chain;
            if (packages.TryGetValue(entry.Id, out var package))
                foreach (var child in package.Dependencies.Keys)
                    queue.Enqueue((child, entry.Chain + " -> " + child));
        }
        return "unreachable";
    }

    /// <summary>The lockfile as read, with its text, so that each error is placed at the value that causes it.</summary>
    private sealed record LockGraph(SourceFile File, IReadOnlyList<LockedPackage> Packages, bool HasSourceProvenance,
        IReadOnlyDictionary<string, SourceProvenance> SourceProvenance)
    {
        /// <summary>An error of the lock at <paramref name="path"/>.</summary>
        public CompilerDiagnosticException Error(string message, params object[] path) =>
            Diagnostics.Error(JsonLocations.Of(File, path), DiagnosticCodes.SdkLockInvalid, message);

        /// <summary>An error of the lock at <paramref name="within"/> in the entry of <paramref name="package"/>.</summary>
        public CompilerDiagnosticException Error(LockedPackage package, string message, params object[] within) =>
            Diagnostics.Error(At(package, within), DiagnosticCodes.SdkLockInvalid, message);

        /// <summary>The place of <paramref name="within"/> in the lock's entry of <paramref name="package"/>.</summary>
        public SourceSpan At(LockedPackage package, params object[] within) =>
            LockEntryAt(File, package.Framework, package.Id, within);
    }
    private static string SourceFingerprint(string source) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));

    private sealed record SourceProvenance(string Declared, string OriginSha256);
    /// <summary>A package the lock pins, under the key of its <paramref name="Framework"/>.</summary>
    private sealed record LockedPackage(string Framework, string Id, string Requested, string Version, string Type, string ContentHash, IReadOnlyDictionary<string, string> Dependencies)
    {
        public bool IsDirect => string.Equals(Type, "Direct", StringComparison.OrdinalIgnoreCase);
    }
    private sealed record LockFile(Dictionary<string, Dictionary<string, LockEntry?>?>? Dependencies,
        Dictionary<string, LockSource?>? RetrosharpSources);
    private sealed record LockEntry(string? Type, string? Requested, string? Resolved, string? ContentHash, Dictionary<string, string?>? Dependencies);
    private sealed record LockSource(string? Declared, string? OriginSha256);
    /// <summary>A package's <c>retrosharp-package.json</c>, with the plugin it declares when it is an <c>sdk-plugin</c>.</summary>
    private sealed record PackageDescriptor(SdkPackageMetadata Metadata, SdkPluginPackage? Plugin);
    internal sealed record Dependency(string Key, string Version, SourceSpan Location);
    private sealed record PackageFeed(string Declared, string Value, IReadOnlyList<string> Patterns);
    private sealed record ValidatedPackage(string Id, string Version, string? ManifestPath, SdkLibraryImportDeclaration Import, bool Activated);
}

internal sealed record RestoredSourceLibraries(IReadOnlyList<SdkLibraryImportDeclaration> Libraries, IReadOnlyList<RestoredSdkPackage> SdkPackages)
{
    public void RequireTargets(IReadOnlyList<string> targets, IReadOnlyDictionary<string, SourceSpan>? requests = null)
    {
        var targetIds = targets.Select(target => SupportedTargets.Find(target)?.Id ?? target).ToArray();
        foreach (var library in Libraries)
            foreach (var target in targetIds)
                library.RequireTarget(target, requests?.GetValueOrDefault(library.Name) ?? default);
    }
}
internal sealed record RestoredSdkPackage(string Id, string Version, string ManifestPath, SdkLibraryImportDeclaration Import, bool Activated);
