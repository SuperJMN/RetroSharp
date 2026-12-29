namespace RetroSharp.Cli;

using RetroSharp.Core;

/// <summary>Resolves project-owned development products without changing the locked package graph.</summary>
internal static class LocalSdkOverrides
{
    private const string LibraryManifest = "retrosharp/retrosharp-library.json";

    internal sealed record Selection(IReadOnlyList<string> LibraryPaths, IReadOnlyList<string> PluginPaths);

    internal static void CheckLockedMode(RetroSharpProjectManifest project, bool locked)
    {
        if (locked && project.LocalOverrides is { Count: > 0 } && !project.AllowLocalOverridesInLockedMode)
            throw ProjectManifestReader.Error(project.File, DiagnosticCodes.ProjectDependencyRejected,
                "The project has localOverrides. --locked-mode rejects them unless this project explicitly sets allowLocalOverridesInLockedMode to true.", "localOverrides");
    }

    internal static Selection Resolve(string projectDirectory, RetroSharpProjectManifest project)
    {
        var libraries = new List<string>();
        var plugins = new List<string>();
        foreach (var (id, declaredPath) in project.LocalOverrides ?? [])
        {
            var key = new JsonLocations.Key(id);
            CompilerDiagnosticException Rejected(string message) =>
                ProjectManifestReader.Error(project.File, DiagnosticCodes.ProjectDependencyRejected, message, "localOverrides", key);
            if (!(project.PackageDependencies?.ContainsKey(id) == true || project.SdkDependencies?.ContainsKey(id) == true))
                throw Rejected($"Local override '{id}' must name a direct packageDependencies or sdkDependencies product.");
            var directory = ProjectManifestReader.ResolveItemPath(projectDirectory, project.File, declaredPath, $"local override '{id}'", "localOverrides", key);
            var metadataPath = Path.Combine(directory, SdkPluginPackage.ManifestName);
            if (!File.Exists(metadataPath))
                throw ProjectManifestReader.Error(project.File, DiagnosticCodes.ProjectFileNotFound,
                    $"Local override '{id}' at '{directory}' needs retrosharp-package.json. Build or pack the product first.", "localOverrides", key);
            var metadata = SdkPackageMetadata.Open(metadataPath, reason => $"Local override '{id}' has invalid metadata: {reason}");
            if (metadata.Integer("schemaVersion") != 1)
                throw metadata.Error("Required schemaVersion is 1.", "schemaVersion");
            if (metadata.Text("libraryManifest") != LibraryManifest)
                throw metadata.Error($"Required libraryManifest is the standard '{LibraryManifest}' source layout.", "libraryManifest");
            var actualId = metadata.Text("packageId");
            if (!string.Equals(id, actualId, StringComparison.OrdinalIgnoreCase))
                throw Rejected($"Local override '{id}' at '{directory}' declares packageId '{actualId}'. Select one coherent product.");
            var selectedVersion = metadata.Text("version");
            var expectedVersion = project.SdkDependencies?.GetValueOrDefault(id) ?? project.PackageDependencies?.GetValueOrDefault(id);
            if (!string.Equals(selectedVersion, expectedVersion, StringComparison.Ordinal))
                throw Rejected($"Local override '{id}' declares version '{selectedVersion}' while the project pins '{expectedVersion}'. Keep one product version.");
            var manifestPath = Path.Combine(directory, LibraryManifest);
            if (!File.Exists(manifestPath))
                throw Diagnostics.Error(metadata.At("libraryManifest"), DiagnosticCodes.SdkFileNotFound,
                    $"Local override '{id}' has no library manifest '{manifestPath}'. Build or pack the product first.");
            libraries.Add(manifestPath);
            var kind = metadata.Text("kind");
            if (project.SdkDependencies?.ContainsKey(id) == true)
            {
                if (kind != "sdk-plugin")
                    throw Rejected($"Local override '{id}' is source-only; sdkDependencies requires a source+plugin product.");
                var package = SdkPluginPackage.Read(metadata);
                if (!File.Exists(package.AssemblyPath))
                    throw Diagnostics.Error(metadata.At("plugin", "assembly"), DiagnosticCodes.SdkFileNotFound,
                        $"Local override '{id}' is missing plugin '{package.AssemblyPath}'. Run the author pack command and start a new retrosharp process.");
                plugins.Add(package.AssemblyPath);
            }
            else if (kind != "source-library")
                throw Rejected($"Local override '{id}' is an SDK plugin; declare it in sdkDependencies.");
        }
        return new Selection(libraries, plugins);
    }
}
