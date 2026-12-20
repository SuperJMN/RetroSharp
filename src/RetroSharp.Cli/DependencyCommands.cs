namespace RetroSharp.Cli;

using System.Text.Json;
using System.Text.Json.Nodes;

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
            if (!File.Exists(projectPath)) throw new FileNotFoundException($"Project '{projectPath}' was not found.");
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
                if (locked && manifest.LocalOverrides is { Count: > 0 } && !manifest.AllowLocalOverridesInLockedMode)
                    throw new InvalidOperationException($"Project '{projectPath}' has localOverrides. --locked-mode rejects them unless this project explicitly sets allowLocalOverridesInLockedMode to true.");
                var options = new CliOptions(projectPath, null, null, null, null, [], [],
                    LockedMode: locked, NoRestore: offline, Offline: offline, Restore: action == "restore");
                var targets = Targets(manifest);
                var restored = NuGetSourceLibraryRestore.Resolve(Path.GetDirectoryName(projectPath)!, projectPath, manifest, options, targets);
                if (action == "restore") stdout.WriteLine($"Restored dependencies for '{projectPath}'.");
                else
                {
                    var local = LocalSdkOverrides.Resolve(Path.GetDirectoryName(projectPath)!, projectPath, manifest);
                    _ = SdkPackageComposition.Compose(projectPath, restored, local.LibraryPaths,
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
        var projectDirectory = Path.GetDirectoryName(projectPath)!;
        using var mutex = new Mutex(false, NuGetSourceLibraryRestore.ProjectMutexName(projectDirectory));
        var acquired = false;
        try
        {
            try { acquired = mutex.WaitOne(TimeSpan.FromMinutes(2)); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new InvalidOperationException($"Timed out waiting to edit dependencies in '{projectPath}'.");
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
        var root = JsonNode.Parse(originalProject) as JsonObject
            ?? throw new InvalidOperationException($"Project '{projectPath}' must be a JSON object.");
        var field = sdk ? "sdkDependencies" : "packageDependencies";
        var opposite = sdk ? "packageDependencies" : "sdkDependencies";
        if (root[opposite] is JsonObject other && other.ContainsKey(id))
            throw new InvalidOperationException($"'{id}' is already declared in {opposite}; remove it before changing product kind.");
        var dependencies = root[field] as JsonObject;
        if (dependencies is null)
        {
            dependencies = new JsonObject();
            root[field] = dependencies;
        }
        var exists = dependencies.ContainsKey(id);
        if (action == "add" && exists) throw new InvalidOperationException($"'{id}' already exists in {field}; use deps update.");
        if (action != "add" && !exists) throw new InvalidOperationException($"'{id}' is not declared in {field}.");
        if (action == "remove") dependencies.Remove(id);
        else dependencies[id] = version;
        var updated = JsonSerializer.SerializeToUtf8Bytes(root, new JsonSerializerOptions { WriteIndented = true });
        var updatedManifest = JsonSerializer.Deserialize<RetroSharpProjectManifest>(updated,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })! with
        {
            File = new RetroSharp.Core.SourceFile(projectPath, System.Text.Encoding.UTF8.GetString(updated)),
        };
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
            if (!acquired) throw new InvalidOperationException($"Timed out waiting to recover dependency edit in '{projectPath}'.");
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
        var journal = JsonSerializer.Deserialize<EditJournal>(RetroSharp.Core.InputFiles.ReadAllBytes(journalPath))
            ?? throw new InvalidOperationException($"Dependency edit journal '{journalPath}' is invalid. Preserve it and restore the project/lock backup manually.");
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
        manifest.Targets is { Length: > 0 } ? manifest.Targets :
        !string.IsNullOrWhiteSpace(manifest.Target) ? [manifest.Target] : ["gb", "nes"];
}
