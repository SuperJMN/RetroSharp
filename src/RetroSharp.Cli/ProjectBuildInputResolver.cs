namespace RetroSharp.Cli;

using RetroSharp.Core;

/// <summary>
/// Resolves parsed <see cref="CliOptions"/> into one or more <see cref="RetroSharpBuildInput"/>
/// values: a single input for a plain source file, or one per declared target when the input is
/// a `*.retrosharp.json` project manifest.
/// </summary>
internal static class ProjectBuildInputResolver
{
    internal static readonly string MissingTargetMessage =
        $"No target has been specified. Use {string.Join(", ", SupportedTargets.Ids.SkipLast(1).Select(id => $"--target {id}"))} or --target {SupportedTargets.Ids[^1]}.";

    internal static IReadOnlyList<RetroSharpBuildInput> Resolve(CliOptions options)
    {
        if (options.InputPath is null)
        {
            throw new ArgumentException("No source file has been specified");
        }

        return IsProjectFile(options.InputPath)
            ? ResolveProjectBuildInputs(options)
            : [ResolveSourceBuildInput(options)];
    }

    private static RetroSharpBuildInput ResolveSourceBuildInput(CliOptions options)
    {
        var inputPath = options.InputPath ?? throw new ArgumentException("No source file has been specified");
        var fullPath = Path.GetFullPath(inputPath);
        var target = options.Target
            ?? throw new ArgumentException(MissingTargetMessage);
        var composition = SdkPackageComposition.Compose(fullPath,
            new RestoredSourceLibraries([], [], []), options.LibraryPaths,
            options.PluginPaths, options.NoDefaultLibraries);
        var sources = RetroSharp.Sdk.SdkProjectSources.Plain([new RetroSharp.Sdk.PhysicalNamespaceSourceFile(inputPath, InputFiles.ReadAllText(inputPath))]).Read();
        return new RetroSharpBuildInput(
            sources,
            Path.GetDirectoryName(fullPath),
            target,
            options.OutputPath,
            options.RuntimeAbiOutputPath,
            options.SymbolsOutputPath,
            composition.LibraryPaths,
            [],
            fullPath,
            options.PluginPaths,
            [],
            options.CapacityReport,
            NoDefaultLibraries: composition.SuppressBundle,
            BuildReportOutputPath: options.BuildReportOutputPath);
    }

    private static IReadOnlyList<RetroSharpBuildInput> ResolveProjectBuildInputs(CliOptions options)
    {
        var projectPath = Path.GetFullPath(options.InputPath ?? throw new ArgumentException("No project file has been specified"));
        var projectDirectory = Path.GetDirectoryName(projectPath)
            ?? throw new InvalidOperationException($"Could not resolve directory for RetroSharp project '{projectPath}'.");
        using var mutex = new Mutex(false, NuGetSourceLibraryRestore.ProjectMutexName(projectDirectory));
        var acquired = false;
        try
        {
            try { acquired = mutex.WaitOne(TimeSpan.FromMinutes(2)); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new InvalidOperationException($"Timed out waiting to resolve project '{projectPath}'.");
            return ResolveProjectBuildInputsLocked(options, projectPath, projectDirectory);
        }
        finally
        {
            if (acquired) mutex.ReleaseMutex();
        }
    }

    private static IReadOnlyList<RetroSharpBuildInput> ResolveProjectBuildInputsLocked(
        CliOptions options, string projectPath, string projectDirectory)
    {
        DependencyCommands.RecoverPending(projectPath);
        var manifest = ProjectManifestReader.ReadManifest(projectPath);
        if (options.LockedMode && manifest.LocalOverrides is { Count: > 0 } &&
            !manifest.AllowLocalOverridesInLockedMode)
            throw ProjectManifestReader.Error(manifest.File, DiagnosticCodes.ProjectDependencyRejected,
                "The project has localOverrides. --locked-mode rejects them unless this project explicitly sets allowLocalOverridesInLockedMode to true.", "localOverrides");
        var sourceItems = manifest.Sources ?? [];
        if (sourceItems.Length == 0)
        {
            throw ProjectManifestReader.Error(manifest.File, DiagnosticCodes.ProjectFieldInvalid, "The project must list at least one source file.", "sources");
        }

        var sources = ProjectManifestReader.ReadSources(projectDirectory, manifest);
        var authoredImports = sources.Imports;
        var projectLibraryPaths = (manifest.LibraryPaths ?? [])
            .Select((libraryPath, index) => ProjectManifestReader.ResolveItemPath(projectDirectory, manifest.File, libraryPath, "library path", "libraryPaths", index))
            .ToArray();
        var libraryPaths = projectLibraryPaths.Concat(options.LibraryPaths).ToArray();
        var localOverrides = LocalSdkOverrides.Resolve(projectDirectory, projectPath, manifest);
        libraryPaths = libraryPaths.Concat(localOverrides.LibraryPaths).ToArray();
        var restoredLibraries = NuGetSourceLibraryRestore.Resolve(
            projectDirectory,
            projectPath,
            manifest,
            options,
            ResolveProjectTargets(options, manifest));
        foreach (var passive in restoredLibraries.SdkPackages.Where(package => !package.Activated))
        {
            if (ResolveProjectLibraries(manifest).Contains(passive.ImportPath, StringComparer.Ordinal) ||
                authoredImports.Contains(passive.ImportPath, StringComparer.Ordinal))
                throw ProjectManifestReader.Error(manifest.File, DiagnosticCodes.ProjectDependencyRejected,
                    $"SDK '{passive.Id} {passive.Version}' is restored transitively but its plugin is not activated. Declare \"sdkDependencies\": {{ \"{passive.Id}\": \"{passive.Version}\" }} directly in the project.", "sdkDependencies");
        }
        var localPluginPaths = options.PluginPaths.Concat(localOverrides.PluginPaths).ToArray();
        var composition = SdkPackageComposition.Compose(projectPath, restoredLibraries, libraryPaths,
            localPluginPaths, options.NoDefaultLibraries);
        libraryPaths = composition.LibraryPaths;
        var libraries = composition.Imports.Concat(ResolveProjectLibraries(manifest)).Distinct(StringComparer.Ordinal).ToArray();
        var pluginPaths = localPluginPaths.Concat(composition.PluginManifestPaths).ToArray();
        var assetImports = ResolveProjectAssetImports(projectDirectory, manifest);
        var projectImmutableData = ResolveProjectImmutableData(projectDirectory, manifest);
        var targets = ResolveProjectTargets(options, manifest);
        if (targets.Length > 1 && options.RomOutputs.FirstOrDefault() is { } output)
        {
            throw new InvalidOperationException(output == "--out"
                ? "--out can only be used with a single target. Use project outputs for multi-target builds."
                : $"{output} can only be used with a single target. Name one with --target.");
        }

        return targets
            .Select(target => new RetroSharpBuildInput(
                sources,
                projectDirectory,
                target,
                options.OutputPath ?? BuildOutputWriter.ResolveProjectOutputPath(projectDirectory, ResolveProjectOutput(manifest, target)),
                options.RuntimeAbiOutputPath,
                options.SymbolsOutputPath,
                libraryPaths,
                libraries,
                projectPath,
                pluginPaths,
                assetImports,
                options.CapacityReport,
                projectImmutableData,
                composition.SuppressBundle,
                restoredLibraries.SdkPackages.Where(package => package.Activated &&
                    composition.PluginManifestPaths.Contains(package.ManifestPath, StringComparer.Ordinal)).ToArray(),
                options.BuildReportOutputPath))
            .ToArray();
    }

    private static IReadOnlyList<RetroSharp.Sdk.CompilerModel.SdkPluginAssetImportRequest> ResolveProjectAssetImports(
        string projectDirectory,
        RetroSharpProjectManifest manifest)
    {
        var resources = manifest.Resources ?? [];
        var seen = new HashSet<(string ResourceId, string AssetId)>();
        for (var index = 0; index < resources.Length; index++)
        {
            var identity = ProjectManifestReader.ResolveAssetIdentity(manifest.File, resources[index], index);
            if (!seen.Add(identity))
            {
                throw ProjectManifestReader.Error(manifest.File, DiagnosticCodes.ProjectDeclaredTwice,
                    $"Resource identity '{identity.ResourceId}:{identity.AssetId}' is declared more than once.", "resources", index);
            }
        }

        return resources
            .Select((resource, index) => ProjectManifestReader.ReadAssetImport(projectDirectory, manifest.File, resource, index))
            .ToArray();
    }

    private static IReadOnlyList<RetroSharp.Sdk.CompilerModel.ProjectImmutableDataTable> ResolveProjectImmutableData(
        string projectDirectory,
        RetroSharpProjectManifest manifest)
    {
        var declarations = manifest.ImmutableData ?? [];
        var names = new HashSet<string>(StringComparer.Ordinal);
        var tables = new List<RetroSharp.Sdk.CompilerModel.ProjectImmutableDataTable>();
        for (var index = 0; index < declarations.Length; index++)
        {
            if (declarations[index] is null)
            {
                throw ProjectManifestReader.Error(manifest.File, DiagnosticCodes.ProjectFieldInvalid, "Immutable data declaration must be an object.", "immutableData", index);
            }

            var name = declarations[index].Name?.Trim() ?? string.Empty;
            if (!names.Add(name))
            {
                throw ProjectManifestReader.Error(manifest.File, DiagnosticCodes.ProjectDeclaredTwice,
                    $"Immutable data '{name}' is declared more than once.", "immutableData", index, "name");
            }
        }

        var functions = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < declarations.Length; index++)
        {
            foreach (var table in ProjectManifestReader.ReadImmutableData(projectDirectory, manifest.File, declarations[index], index))
            {
                if (!functions.Add(table.FunctionName))
                {
                    throw ProjectManifestReader.Error(manifest.File, DiagnosticCodes.ProjectDeclaredTwice,
                        $"Immutable data table '{table.FunctionName}' is declared more than once.", "immutableData", index, "name");
                }

                tables.Add(table);
            }
        }

        return tables;
    }

    private static string[] ResolveProjectLibraries(RetroSharpProjectManifest manifest)
    {
        var libraries = manifest.Libraries ?? [];
        for (var i = 0; i < libraries.Length; i++)
        {
            libraries[i] = libraries[i].Trim();
            if (libraries[i].Length == 0)
            {
                throw ProjectManifestReader.Error(manifest.File, DiagnosticCodes.ProjectFieldInvalid, "The project declares an empty library import.", "libraries", i);
            }
        }

        return libraries;
    }

    private static string[] ResolveProjectTargets(CliOptions options, RetroSharpProjectManifest manifest)
    {
        if (!string.IsNullOrWhiteSpace(options.Target))
        {
            return [options.Target];
        }

        if (manifest.Targets is { Length: > 0 })
        {
            return manifest.Targets.Select((target, index) => NormalizeTarget(manifest, target, "targets", index)).ToArray();
        }

        if (string.IsNullOrWhiteSpace(manifest.Target))
        {
            throw ProjectManifestReader.Error(manifest.File, DiagnosticCodes.ProjectFieldInvalid,
                $"{MissingTargetMessage} Or declare \"target\" or \"targets\" in the project.", "target");
        }

        return [NormalizeTarget(manifest, manifest.Target, "target")];
    }

    private static string NormalizeTarget(RetroSharpProjectManifest manifest, string target, params object[] at)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            throw ProjectManifestReader.Error(manifest.File, DiagnosticCodes.ProjectFieldInvalid, "The project declares an empty target.", at);
        }

        return target.Trim().ToLowerInvariant();
    }

    private static string? ResolveProjectOutput(RetroSharpProjectManifest manifest, string target)
    {
        if (manifest.Outputs is not null)
        {
            foreach (var output in manifest.Outputs)
            {
                if (string.Equals(output.Key, target, StringComparison.OrdinalIgnoreCase))
                {
                    return output.Value;
                }
            }
        }

        return manifest.Output ?? manifest.OutputPath;
    }

    private static bool IsProjectFile(string path)
    {
        var fileName = Path.GetFileName(path);
        return string.Equals(fileName, "retrosharp.json", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".retrosharp.json", StringComparison.OrdinalIgnoreCase);
    }
}
