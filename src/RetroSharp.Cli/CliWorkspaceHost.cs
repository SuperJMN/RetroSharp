using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using RetroSharp.Core;
using RetroSharp.LanguageServer;
using RetroSharp.Sdk;

namespace RetroSharp.Cli;

/// <summary>
/// The language server's view of RetroSharp projects. A source file belongs to the nearest
/// <c>retrosharp.json</c> project or <c>retrosharp-library.json</c> package that lists it, otherwise it
/// stands alone. A project sees the libraries its build reads, including the NuGet packages an earlier restore left;
/// the host never restores them itself. Programs are compiled by running <c>retrosharp check --json --no-restore</c>
/// in a child process, so SDK plugin assemblies never accumulate in the long-lived server and a compiler crash cannot
/// take it down.
/// </summary>
internal sealed class CliWorkspaceHost(string fileName, IReadOnlyList<string> prefixArguments) : IWorkspaceHost
{
    private const string LibraryManifestName = "retrosharp-library.json";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly RestoredSourceLibraries NothingRestored = new([], [], []);
    private readonly object gate = new();
    private readonly Dictionary<string, (RestoreStamp Stamp, RestoredSourceLibraries? Packages)> restoredPackages = new(PathComparer);
    private readonly Dictionary<string, IReadOnlyList<PluginSource>> pluginSources = new(StringComparer.Ordinal);

    /// <summary>A source of the library each plugin source package file was written for, which the file is a file of.</summary>
    private readonly Dictionary<string, string?> pluginSourceLibraries = new(PathComparer);

    /// <summary>
    /// Where the plugins' source packages are written, each in a folder of the hash of its text and of the library it is a
    /// file of, for navigation to reach them.
    /// </summary>
    internal static string PluginSourcesDirectory { get; } = Path.Combine(Path.GetTempPath(), "retrosharp-plugin-sources");

    /// <summary>A host that checks programs with the executable this process runs.</summary>
    internal static CliWorkspaceHost ForCurrentProcess()
    {
        var processPath = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot resolve the RetroSharp executable.");
        return Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? new CliWorkspaceHost(processPath, [typeof(CliWorkspaceHost).Assembly.Location])
            : new CliWorkspaceHost(processPath, []);
    }

    public WorkspaceLayout ResolveLayout(string sourcePath)
    {
        var fullPath = Path.GetFullPath(sourcePath);
        if (Path.GetDirectoryName(Path.GetDirectoryName(fullPath)) is { } root && PathComparer.Equals(root, PluginSourcesDirectory))
        {
            return PluginSourceLayout(fullPath);
        }

        for (var directory = Path.GetDirectoryName(fullPath); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            foreach (var projectPath in ProjectFiles(directory))
            {
                if (TryReadProject(projectPath, directory) is { } project && project.Sources.Contains(fullPath, PathComparer))
                {
                    var (libraries, plugins, bundled) = ProjectLibraryPaths(projectPath, directory, project.Manifest, project.LibraryPaths);
                    return Layout(projectPath, WorkspaceLayoutKind.Project, project.Sources, project.Physical, Libraries(libraries), PluginSources(plugins, bundled));
                }
            }

            var libraryManifest = Path.Combine(directory, LibraryManifestName);
            if (File.Exists(libraryManifest) && ReadLibrary(libraryManifest) is { } library &&
                library.Sources.Contains(fullPath, PathComparer))
            {
                // The library edited is not read a second time from the bundled copy of it, such as Portable2D's own
                // sources in a RetroSharp checkout. A library of an SDK product loads the product's plugin, which takes
                // the place of the bundled one when the product is Portable2D, as in a build that pins it.
                var bundled = SdkRegistryResolver.HostPortable2DManifestPath();
                return Layout(libraryManifest, WorkspaceLayoutKind.Library, library.Sources.ToArray(), library.Physical,
                    Libraries(library.ImportPath == ReadLibrary(bundled)?.ImportPath ? [] : [bundled]),
                    PluginSources(ProductPlugin(libraryManifest), bundled: true), library);
            }
        }

        return Layout(fullPath, WorkspaceLayoutKind.StandaloneSource, [fullPath], null, Libraries([SdkRegistryResolver.HostPortable2DManifestPath()]),
            PluginSources([], bundled: true));
    }

    /// <summary>
    /// The layout of sources and the libraries they see, each source of a physical group (<c>namespaceMode</c>
    /// <c>"physical"</c>) in the namespace of its folder, as the compiler composes them, and the libraries' roots, which
    /// every file opens as an import opens its library. A plugin's source package is a file of the library of its import
    /// path, the sources' own when <paramref name="library"/> is that library, after that library's files and, in a
    /// physical one, in its root namespace, as the compiler gives a virtual file (<c>WithSdkPlugins</c>); a package whose
    /// library is not read stays out with it.
    /// </summary>
    private WorkspaceLayout Layout(
        string key,
        WorkspaceLayoutKind kind,
        IReadOnlyList<string> sources,
        (string RootNamespace, string SourceRoot)? physical,
        IReadOnlyList<SdkLibraryLayout> libraries,
        IReadOnlyList<PluginSource> plugins,
        SdkLibraryLayout? library = null)
    {
        string[] PackagesOf(SdkLibraryLayout? of) => of is null
            ? []
            : plugins.Where(plugin => plugin.ImportPath == of.ImportPath).Select(plugin => Written(plugin, of)).ToArray();
        var own = PackagesOf(library);
        var packages = libraries.Select(PackagesOf).ToArray();
        var project = physical is { } projectLayout ? Namespaces(sources, own, projectLayout) : null;
        var libraryGroups = libraries
            .Select((seen, index) => seen.Physical is { } layout ? Namespaces(seen.Sources.ToArray(), packages[index], layout) : null)
            .OfType<(IReadOnlyList<(string Path, IReadOnlyList<string> Namespace)> Files, string Root)>()
            .ToArray();
        var namespaces = new Dictionary<string, IReadOnlyList<string>>(PathComparer);
        foreach (var (path, name) in (project is { } group ? libraryGroups.Prepend(group) : libraryGroups).SelectMany(group => group.Files))
        {
            namespaces.TryAdd(path, name);
        }

        var libraryPaths = libraries.SelectMany((seen, index) => seen.Sources.Concat(packages[index])).Concat(own).Distinct(PathComparer).ToArray();
        return new WorkspaceLayout(key, kind, sources, libraryPaths)
        {
            Namespaces = namespaces,
            NamespaceRoots = libraryGroups.Select(group => group.Root).Distinct(StringComparer.Ordinal).ToArray(),
        };
    }

    /// <summary>The package's file as a file of the library, recorded as the library's.</summary>
    private string Written(PluginSource package, SdkLibraryLayout library)
    {
        var path = Write(package, library.Sources.ToArray());
        lock (gate)
        {
            pluginSourceLibraries[path] = library.Sources.FirstOrDefault();
        }

        return path;
    }

    /// <summary>
    /// The layout of a plugin's source package file: a file of the library it was written for, only parsed, so the layout
    /// of that library's files, which lists the package among them, with the package as its source. A file no layout of
    /// this host wrote stands alone.
    /// </summary>
    private WorkspaceLayout PluginSourceLayout(string path)
    {
        string? librarySource;
        lock (gate)
        {
            pluginSourceLibraries.TryGetValue(path, out librarySource);
        }

        if (librarySource is null)
        {
            return new WorkspaceLayout(path, WorkspaceLayoutKind.Library, [path], []);
        }

        var library = ResolveLayout(librarySource);
        return library with
        {
            Key = path,
            Kind = WorkspaceLayoutKind.Library,
            SourcePaths = [path],
            LibrarySourcePaths = [.. library.LibrarySourcePaths.Where(file => !PathComparer.Equals(file, path)), .. library.SourcePaths],
        };
    }

    /// <summary>
    /// The plugin of the SDK product a library manifest belongs to, as its package manifest declares it; none for a
    /// library of no product or of a source-only one.
    /// </summary>
    private static IReadOnlyList<string> ProductPlugin(string libraryManifest)
    {
        try
        {
            return SdkPackageComposition.FindOwningPackageManifest(libraryManifest) is { } product ? [SdkPluginPackage.Read(product).ManifestPath] : [];
        }
        catch (Exception exception) when (exception is CompilerDiagnosticException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// The source packages of the plugins a build loads. A child <c>retrosharp lsp plugin-sources</c> loads the plugins,
    /// so their assemblies never load in the server, once for each set of plugins and their last write times; when it
    /// fails, the layout has no plugin sources, as it has no library whose manifest cannot be read.
    /// </summary>
    private IReadOnlyList<PluginSource> PluginSources(IReadOnlyList<string> plugins, bool bundled)
    {
        if (!bundled && plugins.Count == 0)
        {
            return [];
        }

        var paths = bundled ? [SdkRegistryResolver.HostPortable2DPluginPath(), .. plugins] : plugins;
        var stamp = string.Join('\n', paths.Select(path => $"{path}|{File.GetLastWriteTimeUtc(path):O}").Prepend(bundled.ToString()));
        lock (gate)
        {
            if (pluginSources.TryGetValue(stamp, out var known))
            {
                return known;
            }
        }

        IReadOnlyList<PluginSource> read;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            var run = RunAsync(["lsp", "plugin-sources", .. bundled ? ["--bundled"] : Array.Empty<string>(), .. plugins], Environment.CurrentDirectory, timeout.Token)
                .GetAwaiter().GetResult();
            read = run is (var output, _, 0) ? JsonSerializer.Deserialize<PluginSource[]>(output) ?? [] : [];
        }
        catch (Exception exception) when (exception is Win32Exception or OperationCanceledException)
        {
            // The executable did not start, or the child ran out of time. A child that exits 0 printed the list, so output it
            // cannot read is an internal error and propagates.
            read = [];
        }

        lock (gate)
        {
            pluginSources[stamp] = read;
        }

        return read;
    }

    /// <summary>
    /// The package's read-only file as a file of the library of these sources, named by its import path in a folder of the
    /// hash of its text and the library's sources, so another text or library never replaces it.
    /// </summary>
    private static string Write(PluginSource package, IReadOnlyList<string> librarySources)
    {
        var identity = string.Join('\n', librarySources.Prepend(package.Source));
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity)))[..16];
        var path = Path.Combine(PluginSourcesDirectory, hash, package.ImportPath + ".rcs");

        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var staged = path + "." + Guid.NewGuid().ToString("N");
            File.WriteAllText(staged, package.Source);
            File.SetAttributes(staged, FileAttributes.ReadOnly);
            try
            {
                File.Move(staged, path);
            }
            catch (IOException) when (File.Exists(path))
            {
                File.Delete(staged);
            }
        }

        return path;
    }

    /// <summary>
    /// Runs this executable with the arguments in a child process and gives what it printed and its exit code, or null
    /// when it does not start. Cancelling kills it.
    /// </summary>
    private async Task<(string Output, string Errors, int ExitCode)?> RunAsync(
        IReadOnlyList<string> arguments, string workingDirectory, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = workingDirectory,
        };
        foreach (var argument in prefixArguments.Concat(arguments))
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo);
        if (process is null)
        {
            return null;
        }

        try
        {
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errors = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return (await output, await errors, process.ExitCode);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            throw;
        }
    }

    /// <summary>The namespace of each file of a physical group, its plugins' source packages in its root, and the group's root; null when its root namespace names none.</summary>
    private static (IReadOnlyList<(string Path, IReadOnlyList<string> Namespace)> Files, string Root)? Namespaces(
        IReadOnlyList<string> files, IReadOnlyList<string> packages, (string RootNamespace, string SourceRoot) physical)
    {
        if (PhysicalNamespaceSourceComposer.TryNormalizeRootNamespace(physical.RootNamespace) is not { } root)
        {
            return null;
        }

        return ([.. files.Select(path => (path, PhysicalNamespaceSourceComposer.NamespaceOf(path, physical.RootNamespace, physical.SourceRoot))),
                .. packages.Select(path => (path, root))],
            PhysicalNamespaceSourceComposer.RootNamespaceOf(physical.RootNamespace));
    }

    /// <summary>Checks each target in its own process, all at once: startup dominates a check, so targets overlap well.</summary>
    public async Task<CheckReport> CheckAsync(WorkspaceLayout layout, IReadOnlyList<string> defaultTargets, CancellationToken cancellationToken)
    {
        IReadOnlyList<string?> targets = layout.Kind switch
        {
            WorkspaceLayoutKind.Project => ProjectTargets(layout.Key),
            WorkspaceLayoutKind.StandaloneSource => defaultTargets,
            _ => [],
        };
        var reports = await Task.WhenAll(targets.Select(target =>
            RunCheckAsync(target is null ? [layout.Key] : ["--target", target, layout.Key], cancellationToken)));
        return new CheckReport(reports.SelectMany(report => report.Targets).ToArray(),
            reports.Select(report => report.Error).FirstOrDefault(error => error is not null))
        {
            Diagnostics = reports.SelectMany(report => report.Diagnostics).Distinct().ToArray(),
        };
    }

    /// <summary>The targets a project declares; a single null lets <c>check</c> itself report a project without one.</summary>
    private static IReadOnlyList<string?> ProjectTargets(string projectPath)
    {
        try
        {
            var manifest = ProjectManifestReader.ReadManifest(projectPath);
            var declared = manifest.Targets is { Length: > 0 } targetList ? targetList.AsEnumerable<string?>() : [manifest.Target];
            string?[] targets = declared
                .Where(target => !string.IsNullOrWhiteSpace(target))
                .Select(target => target!.Trim().ToLowerInvariant())
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            return targets.Length > 0 ? targets : [null];
        }
        catch (Exception exception) when (exception is CompilerDiagnosticException or IOException or UnauthorizedAccessException)
        {
            return [null];
        }
    }

    private async Task<CheckReport> RunCheckAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        // Never restore: a background check must not reach the network or write the project's lock and cache.
        var run = await RunAsync(["check", "--json", "--no-restore", .. arguments], Path.GetDirectoryName(arguments[^1]) ?? Environment.CurrentDirectory, cancellationToken);
        if (run is not var (output, errors, _))
        {
            return new CheckReport([], $"Could not start '{fileName}'.");
        }

        var report = output.Split('\n').Select(line => line.Trim()).LastOrDefault(line => line.StartsWith('{'));
        return report is null
            ? new CheckReport([], $"retrosharp check produced no report. {errors.Trim()}".Trim())
            : JsonSerializer.Deserialize<CheckReport>(report, JsonOptions) ?? new CheckReport([], "retrosharp check produced an empty report.");
    }

    private static IEnumerable<string> ProjectFiles(string directory)
    {
        try
        {
            return Directory.EnumerateFiles(directory, "*.json")
                .Where(path => Path.GetFileName(path).Equals("retrosharp.json", StringComparison.OrdinalIgnoreCase) ||
                    Path.GetFileName(path).EndsWith(".retrosharp.json", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal)
                .ToArray();
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static (string[] Sources, string[] LibraryPaths, RetroSharpProjectManifest Manifest, (string RootNamespace, string SourceRoot)? Physical)? TryReadProject(string projectPath, string projectDirectory)
    {
        try
        {
            var manifest = ProjectManifestReader.ReadManifest(projectPath);
            return (
                (manifest.Sources ?? []).Select((source, index) => ProjectManifestReader.ResolveItemPath(projectDirectory, manifest.File, source, "source", "sources", index)).ToArray(),
                (manifest.LibraryPaths ?? []).Select((library, index) => ProjectManifestReader.ResolveItemPath(projectDirectory, manifest.File, library, "library path", "libraryPaths", index)).ToArray(),
                manifest,
                CompositionMode(projectDirectory, manifest));
        }
        catch (Exception exception) when (exception is CompilerDiagnosticException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The project's physical namespaces, as the build reads them; none when its <c>namespaceMode</c> is invalid, which its check reports.</summary>
    private static (string RootNamespace, string SourceRoot)? CompositionMode(string projectDirectory, RetroSharpProjectManifest manifest)
    {
        try
        {
            return ProjectManifestReader.ReadCompositionMode(projectDirectory, manifest);
        }
        catch (CompilerDiagnosticException)
        {
            return null;
        }
    }

    /// <summary>
    /// The libraries and plugins a project build reads, composed the way the build composes them: the packages an earlier
    /// restore left, local overrides and <c>libraryPaths</c>, plus the bundled Portable2D and its plugin unless the
    /// project takes its own. When they do not compose, the project's <c>libraryPaths</c> and the bundled SDK.
    /// </summary>
    private (IReadOnlyList<string> Libraries, IReadOnlyList<string> Plugins, bool Bundled) ProjectLibraryPaths(
        string projectPath, string projectDirectory, RetroSharpProjectManifest manifest, string[] libraryPaths)
    {
        try
        {
            var overrides = LocalSdkOverrides.Resolve(projectDirectory, projectPath, manifest);
            var composition = SdkPackageComposition.Compose(projectPath, RestoredPackages(projectPath, projectDirectory, manifest) ?? NothingRestored,
                [.. libraryPaths, .. overrides.LibraryPaths], overrides.PluginPaths, noDefaultLibraries: false);
            string[] plugins = [.. overrides.PluginPaths, .. composition.PluginManifestPaths];
            return composition.SuppressBundle
                ? (composition.LibraryPaths, plugins, false)
                : ([SdkRegistryResolver.HostPortable2DManifestPath(), .. composition.LibraryPaths], plugins, true);
        }
        catch (Exception exception) when (exception is CompilerDiagnosticException or IOException or UnauthorizedAccessException)
        {
            return ([SdkRegistryResolver.HostPortable2DManifestPath(), .. libraryPaths], [], true);
        }
    }

    /// <summary>
    /// The NuGet packages an earlier restore left for a project, or null when it has none to offer: it is not restored,
    /// its lock and cache disagree, or a restore is running. Reading them validates the package archives, so the
    /// answer is kept until the manifest, the lock or the package cache changes; a running restore is not waited for.
    /// </summary>
    private RestoredSourceLibraries? RestoredPackages(string projectPath, string projectDirectory, RetroSharpProjectManifest manifest)
    {
        var stamp = RestoreStamp.Of(projectPath, projectDirectory);
        lock (gate)
        {
            if (restoredPackages.TryGetValue(projectPath, out var known) && known.Stamp == stamp)
            {
                return known.Packages;
            }
        }

        RestoredSourceLibraries? packages;
        try
        {
            var targets = ProjectTargets(projectPath).OfType<string>().ToArray();
            packages = NuGetSourceLibraryRestore.ReadRestored(projectDirectory, projectPath, manifest, targets);
            if (packages is null)
            {
                return null;
            }
        }
        catch (Exception exception) when (exception is CompilerDiagnosticException or IOException or UnauthorizedAccessException)
        {
            packages = null;
        }

        lock (gate)
        {
            restoredPackages[projectPath] = (stamp, packages);
        }

        return packages;
    }

    /// <summary>When a project's manifest, lock and package cache last changed: a restore changes the lock or the cache.</summary>
    private readonly record struct RestoreStamp(DateTime Manifest, DateTime Lock, DateTime Packages)
    {
        public static RestoreStamp Of(string projectPath, string projectDirectory) => new(
            File.GetLastWriteTimeUtc(projectPath),
            File.GetLastWriteTimeUtc(Path.Combine(projectDirectory, "retrosharp.lock.json")),
            Directory.GetLastWriteTimeUtc(Path.Combine(projectDirectory, ".retrosharp", "packages")));
    }

    /// <summary>Every library a library path names, found the way the compiler finds them; one whose manifest cannot be read is left out.</summary>
    private static IReadOnlyList<SdkLibraryLayout> Libraries(IEnumerable<string> libraryPaths) => libraryPaths
        .SelectMany(LibraryManifests)
        .Distinct(PathComparer)
        .Select(ReadLibrary)
        .OfType<SdkLibraryLayout>()
        .ToArray();

    private static IEnumerable<string> LibraryManifests(string libraryPath)
    {
        try
        {
            return SdkLibraryRegistry.DiscoverManifests(libraryPath).ToArray();
        }
        catch (Exception exception) when (exception is CompilerDiagnosticException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>What a library manifest says of its sources, as the build reads it; null when it cannot be read.</summary>
    private static SdkLibraryLayout? ReadLibrary(string manifestPath)
    {
        try
        {
            return SdkLibraryRegistry.ReadLayout(manifestPath);
        }
        catch (Exception exception) when (exception is CompilerDiagnosticException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
