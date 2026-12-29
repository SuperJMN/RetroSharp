namespace RetroSharp.Cli;

using System.Text.Json;
using RetroSharp.Core;

/// <summary>Small, project-scoped authoring surface around the existing host-owned restore.</summary>
internal static class DependencyCommands
{
    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var projectPath = "";
        try
        {
            if (args.FirstOrDefault(IsUnknownOption) is { } unknown)
                throw new ArgumentException(CommandLineParser.WithHelp($"Unknown deps option '{unknown}'."));
            var words = args.Where(argument => !argument.StartsWith('-')).ToArray();
            if (words.Length < 2)
                throw new ArgumentException("Use retrosharp deps add|update|remove|restore|inspect <retrosharp.json> [package id] [exact version] [--sdk] [--offline] [--locked-mode].");
            var action = words[0];
            projectPath = Path.GetFullPath(words[1]);
            if (!File.Exists(projectPath)) throw ResourceFiles.Error(projectPath, DiagnosticCodes.ProjectFileNotFound,
                $"Project '{projectPath}' was not found. Supply the path to retrosharp.json.");
            RecoverPending(projectPath);
            var offline = args.Contains("--offline", StringComparer.Ordinal);
            var locked = args.Contains("--locked-mode", StringComparer.Ordinal);
            var sdk = args.Contains("--sdk", StringComparer.Ordinal);
            if (action is "add" or "update" or "remove")
            {
                if (offline || locked)
                    throw new ArgumentException($"deps {action} changes the lock and cannot use --offline or --locked-mode. Use an online edit, then inspect/build with --offline --locked-mode.");
                if (words.Length < (action == "remove" ? 3 : 4))
                    throw new ArgumentException($"deps {action} needs a package id{(action == "remove" ? "." : " and exact version.")}");
                EditAndRestore(projectPath, action, words[2], action == "remove" ? null : words[3], sdk, stdout);
            }
            else if (action is "restore" or "inspect")
            {
                var manifest = ProjectManifestReader.ReadManifest(projectPath);
                LocalSdkOverrides.CheckLockedMode(manifest, locked);
                var options = new CliOptions(projectPath, null, null, null, null, [], [],
                    LockedMode: locked, NoRestore: offline, Offline: offline, Restore: action == "restore");
                var targets = Targets(manifest);
                var restored = NuGetSourceLibraryRestore.Resolve(Path.GetDirectoryName(projectPath)!, projectPath, manifest, options, targets);
                if (action == "restore") stdout.WriteLine($"Restored dependencies for '{projectPath}'.");
                else
                {
                    var local = LocalSdkOverrides.Resolve(Path.GetDirectoryName(projectPath)!, manifest);
                    _ = SdkPackageComposition.Compose(restored, local.LibraryPaths,
                        local.PluginPaths, noDefaultLibraries: true);
                    NuGetSourceLibraryRestore.WriteInventory(projectPath, manifest, restored, stdout);
                }
            }
            else throw new ArgumentException($"Unknown deps action '{action}'.");
            return 0;
        }
        catch (Exception ex)
        {
            BuildDiagnostics.WriteCommandFailure(ex, projectPath, stderr);
            return 1;
        }
    }

    private static bool IsUnknownOption(string argument) =>
        argument.StartsWith('-') && argument is not ("--sdk" or "--offline" or "--locked-mode");

    private static void EditAndRestore(string projectPath, string action, string id, string? version, bool sdk, TextWriter stdout)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Package id must be nonempty.");
        if (version is not null && !NuGet.Versioning.NuGetVersion.TryParse(version, out _))
            throw new ArgumentException($"deps {action} requires an exact version such as '1.2.3'.");
        var projectDirectory = Path.GetDirectoryName(projectPath)!;
        using var mutex = new Mutex(false, NuGetSourceLibraryRestore.ProjectMutexName(projectDirectory));
        var acquired = false;
        try
        {
            try { acquired = mutex.WaitOne(TimeSpan.FromMinutes(2)); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new TimeoutException($"Timed out waiting to edit dependencies in '{projectPath}'.");
            RecoverPendingLocked(projectPath);
            EditAndRestoreLocked(projectPath, action, id, version, sdk, stdout);
        }
        finally
        {
            if (acquired) mutex.ReleaseMutex();
        }
    }

    private static void EditAndRestoreLocked(string projectPath, string action, string id, string? version, bool sdk, TextWriter stdout)
    {
        var originalProject = RetroSharp.Core.InputFiles.ReadAllBytes(projectPath);
        var lockPath = Path.Combine(Path.GetDirectoryName(projectPath)!, "retrosharp.lock.json");
        var originalLock = File.Exists(lockPath) ? RetroSharp.Core.InputFiles.ReadAllBytes(lockPath) : null;
        var manifest = ProjectManifestReader.ReadManifest(projectPath);
        var (all, sdks) = NuGetSourceLibraryRestore.DeclaredDependencies(manifest);
        var field = sdk ? "sdkDependencies" : "packageDependencies";
        var opposite = sdk ? "packageDependencies" : "sdkDependencies";
        id = id.Trim();
        if (all.TryGetValue(id, out var existing))
        {
            if (sdks.ContainsKey(id) != sdk)
                throw Diagnostics.Error(existing.Location, DiagnosticCodes.ProjectDependencyRejected,
                    $"'{id}' is already declared in {opposite}. Remove it before changing product kind.");
            if (action == "add")
                throw Diagnostics.Error(existing.Location, DiagnosticCodes.ProjectDeclaredTwice,
                    $"'{id}' already exists in {field}. Use deps update.");
        }
        else if (action != "add")
            throw ProjectManifestReader.Error(manifest.File, DiagnosticCodes.ProjectDependencyRejected,
                $"'{id}' is not declared in {field}. Check the package id or use deps add.", field);

        var edited = (sdk ? manifest.SdkDependencies : manifest.PackageDependencies) ?? [];
        var key = existing?.Key ?? id;
        if (action == "remove") edited.Remove(key);
        else edited[key] = version!;
        var updated = EditProject(manifest.File, field, edited);
        // Only the dependencies change. Restore errors about the project belong in the original file on disk.
        var updatedManifest = sdk ? manifest with { SdkDependencies = edited } : manifest with { PackageDependencies = edited };
        var journalPath = JournalPath(projectPath);
        var stagedLock = lockPath + ".retrosharp-edit-" + Guid.NewGuid().ToString("N");
        try
        {
            AtomicWrite(journalPath, JsonSerializer.SerializeToUtf8Bytes(new EditJournal(originalProject, originalLock)));
            if ((updatedManifest.PackageDependencies?.Count ?? 0) + (updatedManifest.SdkDependencies?.Count ?? 0) != 0)
            {
                var options = new CliOptions(projectPath, null, null, null, null, [], [], Restore: true);
                NuGetSourceLibraryRestore.Resolve(Path.GetDirectoryName(projectPath)!, projectPath,
                    updatedManifest, options, Targets(updatedManifest), stagedLock);
            }
            AtomicWrite(projectPath, updated);
            if (File.Exists(stagedLock)) File.Move(stagedLock, lockPath, overwrite: true);
            else if (File.Exists(lockPath)) File.Delete(lockPath);
            File.Delete(journalPath);
            stdout.WriteLine($"{action} '{id}' completed; project and lock now describe the same dependency graph.");
        }
        catch
        {
            RecoverPendingLocked(projectPath);
            throw;
        }
        finally
        {
            if (File.Exists(stagedLock)) File.Delete(stagedLock);
        }
    }

    private static byte[] EditProject(SourceFile file, string field, Dictionary<string, string> edited)
    {
        // The manifest is valid. Disallow comments here because serializing the edited project would erase them.
        Dictionary<string, JsonElement> root;
        try
        {
            root = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(file.Text,
                new JsonSerializerOptions { AllowTrailingCommas = true })!;
        }
        catch (JsonException exception)
        {
            throw Diagnostics.Error(JsonLocations.Of(file, exception), DiagnosticCodes.ProjectDependencyRejected,
                "Editing dependencies would remove project comments. Edit the manifest directly, then run retrosharp deps restore.");
        }
        var name = root.Keys.LastOrDefault(key => string.Equals(key, field, StringComparison.OrdinalIgnoreCase)) ?? field;
        root[name] = JsonSerializer.SerializeToElement(edited);
        return JsonSerializer.SerializeToUtf8Bytes(root, new JsonSerializerOptions { WriteIndented = true });
    }

    internal static void RecoverPending(string projectPath)
    {
        if (!File.Exists(JournalPath(projectPath))) return;
        var directory = Path.GetDirectoryName(projectPath)!;
        using var mutex = new Mutex(false, NuGetSourceLibraryRestore.ProjectMutexName(directory));
        var acquired = false;
        try
        {
            try { acquired = mutex.WaitOne(TimeSpan.FromMinutes(2)); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new TimeoutException($"Timed out waiting to recover dependency edit in '{projectPath}'.");
            RecoverPendingLocked(projectPath);
        }
        finally
        {
            if (acquired) mutex.ReleaseMutex();
        }
    }

    private static void RecoverPendingLocked(string projectPath)
    {
        var journalPath = JournalPath(projectPath);
        if (!File.Exists(journalPath)) return;
        var file = new SourceFile(journalPath, InputFiles.ReadAllText(journalPath));
        const string repair = "Preserve it and restore the project/lock backup manually.";
        EditJournal? journal;
        try
        {
            journal = JsonSerializer.Deserialize<EditJournal>(file.Text);
        }
        catch (JsonException exception)
        {
            throw Diagnostics.Error(JsonLocations.Of(file, exception), DiagnosticCodes.ProjectManifestInvalid,
                $"Dependency edit journal '{journalPath}' is invalid. {repair}");
        }
        if (journal?.Project is null)
            throw Diagnostics.Error(JsonLocations.Of(file, "Project"), DiagnosticCodes.ProjectManifestInvalid,
                $"Dependency edit journal '{journalPath}' lacks the original project. {repair}");
        AtomicWrite(projectPath, journal.Project);
        var lockPath = Path.Combine(Path.GetDirectoryName(projectPath)!, "retrosharp.lock.json");
        if (journal.Lock is null)
        {
            if (File.Exists(lockPath)) File.Delete(lockPath);
        }
        else AtomicWrite(lockPath, journal.Lock);
        File.Delete(journalPath);
    }

    private static void AtomicWrite(string path, byte[] bytes)
    {
        var stage = path + ".stage-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(stage, bytes);
            File.Move(stage, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(stage)) File.Delete(stage);
        }
    }

    private static string JournalPath(string projectPath) => projectPath + ".retrosharp-edit-journal";

    private sealed record EditJournal(byte[] Project, byte[]? Lock);

    private static string[] Targets(RetroSharpProjectManifest manifest) =>
        ProjectBuildInputResolver.ProjectTargets(manifest, defaults: ["gb", "nes"]);
}
