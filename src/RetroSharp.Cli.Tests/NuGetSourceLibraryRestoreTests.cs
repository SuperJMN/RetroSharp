namespace RetroSharp.Cli.Tests;

using System.IO.Compression;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using RetroSharp.Core;
using Xunit;

public sealed class NuGetSourceLibraryRestoreTests
{
    [Fact]
    public void Scaffolded_source_package_supports_external_feed_edit_override_and_pinned_return()
    {
        using var workspace = new TemporaryDirectory();
        var author = Path.Combine(workspace.Path, "author");
        var template = Path.Combine(TestRepository.Root(), "templates", "RetroSharp.Templates", "content", "retrosharp-source-library");
        Directory.CreateDirectory(Path.Combine(author, "retrosharp", "src"));
        foreach (var item in new[] { "AcmeSource.csproj", "retrosharp-package.json", "retrosharp/retrosharp-library.json", "retrosharp/src/api.rcs" })
        {
            var target = Path.Combine(author, item);
            File.Copy(Path.Combine(template, item), target);
        }
        var feed = Path.Combine(workspace.Path, "feed");
        var pack = RunProcess(author, "dotnet", "pack", "AcmeSource.csproj", "-c", "Release", "-o", feed);
        Assert.True(pack.ExitCode == 0, pack.Output);
        var game = Path.Combine(workspace.Path, "main.rcs");
        File.WriteAllText(game, "import AcmeSource; void Main() { u8 smaller = AcmeSourceApi.Min(5, 3); }");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        File.WriteAllText(project, """
            { "targets": ["gb", "nes"], "sources": ["main.rcs"], "packageSources": ["feed"],
              "outputs": { "gb": "game.gb", "nes": "game.nes" } }
            """);
        Assert.False(Directory.Exists(Path.Combine(workspace.Path, ".retrosharp", "packages")));
        Assert.Equal(0, RunDeps("add", project, "AcmeSource", "1.0.0").ExitCode);
        Assert.Equal(0, Run(project, "--no-default-libraries", "--offline", "--locked-mode").ExitCode);
        Directory.Move(feed, Path.Combine(workspace.Path, "feed-offline"));
        Assert.True(File.Exists(Path.Combine(workspace.Path, "game.gb")));
        Assert.True(File.Exists(Path.Combine(workspace.Path, "game.nes")));

        var localSource = Path.Combine(author, "retrosharp", "src", "api.rcs");
        File.WriteAllText(localSource, File.ReadAllText(localSource).Replace("u8 Min(", "u8 Changed(", StringComparison.Ordinal));
        File.WriteAllText(game, "import AcmeSource; void Main() { u8 smaller = AcmeSourceApi.Changed(5, 3); }");
        var originalProject = File.ReadAllText(project);
        File.WriteAllText(project, originalProject.Replace("\"packageDependencies\"", "\"localOverrides\": { \"AcmeSource\": \"author\" }, \"packageDependencies\"", StringComparison.Ordinal));
        Assert.Equal(0, Run(project, "--no-default-libraries", "--offline").ExitCode);
        File.WriteAllText(project, originalProject);
        Assert.Equal(1, Run(project, "--no-default-libraries", "--offline", "--locked-mode").ExitCode);
        File.WriteAllText(game, "import AcmeSource; void Main() { u8 smaller = AcmeSourceApi.Min(5, 3); }");
        Assert.Equal(0, Run(project, "--no-default-libraries", "--offline", "--locked-mode").ExitCode);
    }

    private static (int ExitCode, string Output) RunProcess(string directory, string program, params string[] args)
    {
        using var process = new Process { StartInfo = new ProcessStartInfo(program)
        {
            WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        } };
        foreach (var arg in args) process.StartInfo.ArgumentList.Add(arg);
        process.Start();
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    [Fact]
    public void Invalid_package_source_names_its_file_and_line()
    {
        using var workspace = new TemporaryDirectory();
        var feed = Path.Combine(workspace.Path, "feed");
        Directory.CreateDirectory(feed);
        WritePackage(feed, "Acme.Broken", "1.0.0", "Acme.Broken", "broken.rcs",
            "static class Broken {\n static inline void Tick( {\n }\n}");
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "import Acme.Broken; void Main() { }");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        File.WriteAllText(project, """
            { "target": "gb", "sources": ["main.rcs"], "packageSources": ["feed"],
              "packageDependencies": { "Acme.Broken": "1.0.0" } }
            """);

        var result = Run(project, "--no-default-libraries");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("broken.rcs", result.Error, StringComparison.Ordinal);
        Assert.Contains("broken.rcs:2:", result.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("add", "Acme.P", 32, "RS3003")]
    [InlineData("add", "acme.p", 32, "RS3003")]
    [InlineData("update", "Other", 20, "RS3004")]
    [InlineData("remove", "Other", 20, "RS3004")]
    public void Dependency_edit_conflicts_point_into_the_original_project(string action, string id, int column, string code)
    {
        using var workspace = new TemporaryDirectory();
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        const string original = """
            {
            "sdkDependencies": { "Acme.P": "1.0.0" }
            }
            """;
        File.WriteAllText(project, original);

        var rejected = RunDeps(action, project, id, "2.0.0", "--sdk");

        Assert.Equal(1, rejected.ExitCode);
        Assert.Contains($"{project}:2:{column}: error {code}:", rejected.Output);
        Assert.Equal(original, File.ReadAllText(project));
    }

    [Theory]
    [InlineData("packageDependencies")]
    [InlineData("sdkDependencies")]
    public void Dependency_edits_report_duplicate_ids_before_changing_either_list(string field)
    {
        using var workspace = new TemporaryDirectory();
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        var original = $$"""
            { "{{field}}": { "A": "1.0.0",
            "a": "2.0.0" } }
            """;
        File.WriteAllText(project, original);

        var rejected = RunDeps("add", project, "B", "1.0.0");

        Assert.Equal(1, rejected.ExitCode);
        Assert.Contains($"{project}:2:6: error RS3003:", rejected.Output);
        Assert.Equal(original, File.ReadAllText(project));
    }

    [Fact]
    public void Dependency_edits_can_remove_a_bad_version_by_package_id()
    {
        using var workspace = new TemporaryDirectory();
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        File.WriteAllText(project, """{ "PackageDependencies": { "Acme.A": "broken" } }""");

        var removed = RunDeps("remove", project, "acme.a");

        Assert.True(removed.ExitCode == 0, removed.Output);
        Assert.Empty(ProjectManifestReader.ReadManifest(project).PackageDependencies!);
    }

    [Fact]
    public void Dependency_edits_refuse_to_erase_project_comments()
    {
        using var workspace = new TemporaryDirectory();
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        const string original = """
            {
              // This game needs mapper support.
              "target": "nes",
              "packageDependencies": { "A": "1.0.0" }
            }
            """;
        File.WriteAllText(project, original);

        var rejected = RunDeps("remove", project, "a");

        Assert.Equal(1, rejected.ExitCode);
        Assert.Contains($"{project}:2:3: error RS3004:", rejected.Output);
        Assert.Contains("comments", rejected.Output);
        Assert.Equal(original, File.ReadAllText(project));
    }

    [Fact]
    public void Dependency_edits_restore_from_distinct_feeds_with_case_sensitive_names()
    {
        using var workspace = new TemporaryDirectory();
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        var feedA = Directory.CreateDirectory(Path.Combine(workspace.Path, "feed")).FullName;
        var feedB = Directory.CreateDirectory(Path.Combine(workspace.Path, "Feed")).FullName;
        WritePackage(feedA, "Acme.A", "1.0.0", "Acme.A", "a.rcs", "struct A { }");
        WritePackage(feedB, "Acme.B", "1.0.0", "Acme.B", "b.rcs", "struct B { }");
        File.WriteAllText(project, """
            { "packageSources": ["feed", "Feed"],
              "packageSourceMappings": { "feed": ["Acme.A"], "Feed": ["Acme.B"] },
              "PackageDependencies": { "Acme.A": "1.0.0" } }
            """);

        var added = RunDeps("add", project, "Acme.B", "1.0.0");

        Assert.True(added.ExitCode == 0, added.Output);
        Assert.Equal(2, ReadRestored(project, "gb")!.Libraries.Count);
    }

    [Fact]
    public void A_target_alias_selects_the_canonical_package_target_and_the_written_output()
    {
        using var workspace = new TemporaryDirectory();
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        var feed = Directory.CreateDirectory(Path.Combine(workspace.Path, "feed")).FullName;
        WritePackage(feed, "Acme.A", "1.0.0", "Acme.A", "a.rcs", "struct A { }");
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
        File.WriteAllText(project, """
            { "target": "gameboy", "sources": ["main.rcs"], "outputs": { "gameboy": "alias.gb" },
              "packageSources": ["feed"], "packageDependencies": { "Acme.A": "1.0.0" } }
            """);

        var restored = RunDeps("restore", project);
        Assert.True(restored.ExitCode == 0, restored.Output);
        var built = Run(project, "--no-default-libraries", "--offline");
        Assert.True(built.ExitCode == 0, built.Error);
        Assert.True(File.Exists(Path.Combine(workspace.Path, "alias.gb")));
    }

    [Fact]
    public void Authoring_commands_restore_inspect_and_roll_back_failed_edits()
    {
        using var workspace = new TemporaryDirectory();
        var feed = Path.Combine(workspace.Path, "feed");
        Directory.CreateDirectory(feed);
        WritePackage(feed, "Acme.Clock", "1.0.0", "Acme.Clock", "clock.rcs", "static class Clock { static inline void Tick() { } }");
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "import Acme.Clock; void Main() { Clock.Tick(); }");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        File.WriteAllText(project, """
            { "targets": ["gb", "nes"], "sources": ["main.rcs"], "packageSources": ["feed"],
              "outputs": { "gb": "game.gb", "nes": "game.nes" } }
            """);

        var added = RunDeps("add", project, "Acme.Clock", "1.0.0");
        Assert.Equal(0, added.ExitCode);
        var locked = Path.Combine(workspace.Path, "retrosharp.lock.json");
        var projectBefore = File.ReadAllBytes(project);
        var lockBefore = File.ReadAllBytes(locked);
        var forbiddenOfflineEdit = RunDeps("update", project, "Acme.Clock", "1.0.0", "--offline");
        Assert.Equal(1, forbiddenOfflineEdit.ExitCode);
        Assert.Contains("cannot use --offline", forbiddenOfflineEdit.Output, StringComparison.Ordinal);
        Assert.Equal(projectBefore, File.ReadAllBytes(project));
        Assert.Equal(lockBefore, File.ReadAllBytes(locked));
        var inspected = RunDeps("inspect", project, "--offline", "--locked-mode");
        Assert.Equal(0, inspected.ExitCode);
        Assert.Contains("Acme.Clock 1.0.0", inspected.Output, StringComparison.Ordinal);
        Assert.Contains("via=Acme.Clock", inspected.Output, StringComparison.Ordinal);
        Assert.Equal(0, Run(project, "--no-default-libraries", "--offline", "--locked-mode").ExitCode);

        var failed = RunDeps("update", project, "Acme.Clock", "9.0.0");
        Assert.Equal(1, failed.ExitCode);
        Assert.Equal(projectBefore, File.ReadAllBytes(project));
        Assert.Equal(lockBefore, File.ReadAllBytes(locked));

        var journal = project + ".retrosharp-edit-journal";
        File.WriteAllText(journal, JsonSerializer.Serialize(new { Project = projectBefore, Lock = lockBefore }));
        File.WriteAllText(project, "{ \"sources\": [] }");
        File.WriteAllText(locked, "not a lock");
        Assert.Equal(0, Run(project, "--no-default-libraries", "--offline", "--locked-mode").ExitCode);
        Assert.Equal(projectBefore, File.ReadAllBytes(project));
        Assert.Equal(lockBefore, File.ReadAllBytes(locked));
        Assert.False(File.Exists(journal));

        WritePackage(feed, "Acme.Clock", "1.1.0", "Acme.Clock", "clock.rcs", "static class Clock { static inline void Tick() { } }");
        var updated = RunDeps("update", project, "Acme.Clock", "1.1.0");
        Assert.Equal(0, updated.ExitCode);
        Assert.Equal("1.1.0", LockVersions(locked)["Acme.Clock"]);
        Assert.Equal(0, Run(project, "--no-default-libraries", "--offline", "--locked-mode").ExitCode);
        var removed = RunDeps("remove", project, "Acme.Clock");
        Assert.Equal(0, removed.ExitCode);
        Assert.False(File.Exists(locked));
    }

    [Fact]
    public void Project_relative_source_override_is_visible_and_locked_requires_project_authorization()
    {
        using var workspace = new TemporaryDirectory();
        var feed = Path.Combine(workspace.Path, "feed");
        Directory.CreateDirectory(feed);
        WritePackage(feed, "Acme.Clock", "1.0.0", "Acme.Clock", "clock.rcs", "static class Clock { static inline void Tick() { } }");
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "import Acme.Clock; void Main() { Clock.Tick(); }");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        File.WriteAllText(project, """
            { "target": "gb", "sources": ["main.rcs"], "packageSources": ["feed"],
              "packageDependencies": { "Acme.Clock": "1.0.0" } }
            """);
        Assert.Equal(0, Run(project, "--no-default-libraries").ExitCode);
        var local = Path.Combine(workspace.Path, "local");
        Directory.CreateDirectory(Path.Combine(local, "retrosharp", "src"));
        File.WriteAllText(Path.Combine(local, "retrosharp-package.json"), """
            { "schemaVersion": 1, "packageId": "Acme.Clock", "version": "1.0.0", "kind": "source-library", "libraryManifest": "retrosharp/retrosharp-library.json" }
            """);
        File.WriteAllText(Path.Combine(local, "retrosharp", "retrosharp-library.json"), """
            { "import": "Acme.Clock", "sources": ["src/clock.rcs"], "targets": ["gb", "nes"] }
            """);
        File.WriteAllText(Path.Combine(local, "retrosharp", "src", "clock.rcs"), "static class Clock { static inline void Tick() { } }");
        File.WriteAllText(project, """
            { "target": "gb", "sources": ["main.rcs"], "packageSources": ["feed"],
              "packageDependencies": { "Acme.Clock": "1.0.0" }, "localOverrides": { "Acme.Clock": "local" } }
            """);
        var rejected = Run(project, "--no-default-libraries", "--offline", "--locked-mode");
        Assert.Equal(1, rejected.ExitCode);
        Assert.Contains("allowLocalOverridesInLockedMode", rejected.Error, StringComparison.Ordinal);
        Assert.Contains($"{project}:2:71: error RS3004:", rejected.Error);
        Assert.Equal(rejected.Error, RunDeps("inspect", project, "--offline", "--locked-mode").Output);
        var allowedProject = File.ReadAllText(project).Replace("\"localOverrides\"", "\"allowLocalOverridesInLockedMode\": true, \"localOverrides\"", StringComparison.Ordinal);
        File.WriteAllText(project, allowedProject);
        var allowed = Run(project, "--no-default-libraries", "--offline", "--locked-mode");
        Assert.Equal(0, allowed.ExitCode);
        var inventory = RunDeps("inspect", project, "--offline", "--locked-mode");
        Assert.Equal(0, inventory.ExitCode);
        Assert.Contains("local override", inventory.Output, StringComparison.Ordinal);
        Assert.Contains(local, inventory.Output, StringComparison.Ordinal);
    }

    private static (int ExitCode, string Output) RunDeps(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var result = RetroSharp.Cli.CliRunner.Run(["deps", .. args], output, error);
        return (result, output.ToString() + error.ToString());
    }

    [Theory]
    [InlineData(""" "libraryPaths": ["End", "Start"] """)]
    [InlineData(""" "libraryPaths": ["Start", "End"], "libraries": ["Acme.Start"] """)]
    [InlineData(""" "libraryPaths": ["Start"], "packageDependencies": { "Acme.End": "1.0.0" } """)]
    [InlineData(""" "packageDependencies": { "Acme.Start": "1.0.0" } """)]
    public void A_library_target_error_points_to_the_import_even_when_the_dependency_is_loaded_first(string dependencies)
    {
        using var workspace = new TemporaryDirectory();
        var feed = Directory.CreateDirectory(Path.Combine(workspace.Path, "feed")).FullName;
        const string importer = "\n  import Acme.End;";
        WritePackage(feed, "Acme.End", "1.0.0", "Acme.End", "end.rcs", "");
        ReplaceLibraryManifest(feed, "Acme.End", "1.0.0", "Acme.End", "end.rcs", "[\"nes\"]");
        WritePackage(feed, "Acme.Start", "1.0.0", "Acme.Start", "start.rcs", importer, ("Acme.End", "[1.0.0]"));
        var start = Directory.CreateDirectory(Path.Combine(workspace.Path, "Start")).FullName;
        var end = Directory.CreateDirectory(Path.Combine(workspace.Path, "End")).FullName;
        File.WriteAllText(Path.Combine(start, "retrosharp-library.json"), """{"import":"Acme.Start","sources":["start.rcs"]}""");
        File.WriteAllText(Path.Combine(end, "retrosharp-library.json"), """{"import":"Acme.End","sources":["end.rcs"],"targets":["nes"]}""");
        File.WriteAllText(Path.Combine(start, "start.rcs"), importer);
        File.WriteAllText(Path.Combine(end, "end.rcs"), "");
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        File.WriteAllText(project, $$"""
            { "target": "gb", "sources": ["main.rcs"], "packageSources": ["feed"], {{dependencies}} }
            """);

        var result = Run(project, "--no-default-libraries");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("start.rcs:2:3: error RS3402:", result.Error);
    }

    [Fact]
    public void Package_internal_imports_are_composed_before_the_importer_without_a_consumer_import()
    {
        using var workspace = new TemporaryDirectory();
        var feed = Path.Combine(workspace.Path, "feed");
        Directory.CreateDirectory(feed);
        WritePackage(feed, "A.Core", "1.0.0", "A.Core", "core.rcs", CoreSource);
        WritePackage(feed, "Z.App", "1.0.0", "Z.App", "app.rcs", "import A.Core; static class App { static inline void Tick() { Core.Tick(); } }", ("A.Core", "[1.0.0]"));
        // Z.App is a package root, not a consumer import. Its own import must be resolved
        // before its declarations even though A.Core sorts before it only incidentally.
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { App.Tick(); }");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        File.WriteAllText(project, """
            {
              "targets": ["gb", "nes"],
              "sources": ["main.rcs"],
              "packageSources": ["feed"],
              "packageDependencies": { "Z.App": "1.0.0" },
              "outputs": { "gb": "out.gb", "nes": "out.nes" }
            }
            """);

        var first = Run(project, "--no-default-libraries");

        Assert.True(first.ExitCode == 0, first.Error);
        Assert.True(File.Exists(Path.Combine(workspace.Path, "out.gb")), first.Error);
        Assert.True(File.Exists(Path.Combine(workspace.Path, "out.nes")), first.Error);
        Assert.True(File.Exists(Path.Combine(workspace.Path, "retrosharp.lock.json")));
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(workspace.Path, ".retrosharp", "restore")));
        Directory.Move(feed, Path.Combine(workspace.Path, "feed-offline"));
        File.Delete(Path.Combine(workspace.Path, "out.gb"));
        File.Delete(Path.Combine(workspace.Path, "out.nes"));

        var second = Run(project, "--no-default-libraries", "--offline", "--locked-mode");

        Assert.True(second.ExitCode == 0, second.Error);
        Assert.True(File.Exists(Path.Combine(workspace.Path, "out.gb")), second.Error);
        Assert.True(File.Exists(Path.Combine(workspace.Path, "out.nes")), second.Error);
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(workspace.Path, ".retrosharp", "restore")));
    }

    [Fact]
    public void A_missing_direct_sdk_names_its_declared_feed_and_project()
    {
        using var workspace = new TemporaryDirectory();
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        Directory.CreateDirectory(Path.Combine(workspace.Path, "feed"));
        File.WriteAllText(project, """
            { "packageSources": ["feed"],
            "sdkDependencies": { "Acme.P": "1.0.0" } }
            """);

        var result = RunDeps("restore", project);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains($"{project}: error RS3408:", result.Output);
        Assert.Contains("Acme.P", result.Output);
        Assert.Contains("feed", result.Output);
        Assert.DoesNotContain("retrosharp-source-", result.Output);
    }

    [Fact]
    public void Missing_material_with_no_restore_fails_before_an_existing_rom_is_reported_as_success()
    {
        using var workspace = new TemporaryDirectory();
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        var oldRom = Path.Combine(workspace.Path, "old.gb");
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
        File.WriteAllText(oldRom, "old rom remains untouched");
        File.WriteAllText(project, """
            { "target": "gb", "sources": ["main.rcs"], "output": "old.gb",
              "packageSources": ["missing-feed"], "packageDependencies": { "Acme.Missing": "1.0.0" } }
            """);

        var result = Run(project, "--no-default-libraries", "--no-restore");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("old rom remains untouched", File.ReadAllText(oldRom));
        Assert.DoesNotContain("Wrote Game Boy ROM", result.Error, StringComparison.Ordinal);
        Assert.Contains("--no-restore forbids restore", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_content_in_a_source_package_is_rejected_before_output()
    {
        using var workspace = new TemporaryDirectory();
        var feed = Path.Combine(workspace.Path, "feed");
        Directory.CreateDirectory(feed);
        WritePackage(feed, "Acme.Bad", "1.0.0", "Acme.Bad", "bad.rcs", "struct Bad { }", forbiddenBuildContent: true);
        var sentinel = Path.Combine(workspace.Path, "script-ran.txt");
        AddEntry(feed, "Acme.Bad", "1.0.0", "tools/sentinel.ps1", $"Set-Content '{sentinel}' 'ran'");
        AddEntry(feed, "Acme.Bad", "1.0.0", "plugin/never-load.dll", "not a managed assembly");
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
        var output = Path.Combine(workspace.Path, "bad.gb");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        File.WriteAllText(project, """
            { "target": "gb", "sources": ["main.rcs"], "output": "bad.gb", "packageSources": ["feed"], "packageDependencies": { "Acme.Bad": "1.0.0" } }
            """);

        var result = Run(project, "--no-default-libraries");

        Assert.Equal(1, result.ExitCode);
        Assert.False(File.Exists(output));
        Assert.False(File.Exists(sentinel));
        Assert.Contains("forbidden executable/build content", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Moved_project_builds_from_its_moved_locked_cache_while_offline()
    {
        using var workspace = new TemporaryDirectory();
        var original = Path.Combine(workspace.Path, "original");
        Directory.CreateDirectory(original);
        var feed = Path.Combine(original, "feed");
        Directory.CreateDirectory(feed);
        WritePackage(feed, "Acme.Move", "1.0.0", "Acme.Move", "move.rcs", "struct Move { }");
        File.WriteAllText(Path.Combine(original, "main.rcs"), "void Main() { }");
        File.WriteAllText(Path.Combine(original, "retrosharp.json"), """
            { "target": "gb", "sources": ["main.rcs"], "output": "game.gb", "packageSources": ["feed"], "packageDependencies": { "Acme.Move": "1.0.0" } }
            """);
        Assert.Equal(0, Run(Path.Combine(original, "retrosharp.json"), "--no-default-libraries").ExitCode);
        var lockText = File.ReadAllText(Path.Combine(original, "retrosharp.lock.json"));
        Assert.Contains("originSha256", lockText, StringComparison.Ordinal);
        Assert.DoesNotContain(original, lockText, StringComparison.Ordinal);
        var moved = Path.Combine(workspace.Path, "moved");
        Directory.Move(original, moved);
        File.Delete(Path.Combine(moved, "game.gb"));

        var result = Run(Path.Combine(moved, "retrosharp.json"), "--no-default-libraries", "--offline", "--locked-mode");

        Assert.Equal(0, result.ExitCode);
        Assert.True(File.Exists(Path.Combine(moved, "game.gb")), result.Error);
    }

    [Fact]
    public void Incompatible_transitives_name_both_dependency_chains_before_output()
    {
        using var workspace = new TemporaryDirectory();
        var feed = Path.Combine(workspace.Path, "feed");
        Directory.CreateDirectory(feed);
        WritePackage(feed, "Acme.Shared", "1.0.0", "Acme.Shared", "shared.rcs", "struct SharedOne { }");
        WritePackage(feed, "Acme.Shared", "2.0.0", "Acme.Shared", "shared.rcs", "struct SharedTwo { }");
        WritePackage(feed, "Acme.Left", "1.0.0", "Acme.Left", "left.rcs", "struct Left { }", ("Acme.Shared", "[1.0.0]"));
        WritePackage(feed, "Acme.Right", "1.0.0", "Acme.Right", "right.rcs", "struct Right { }", ("Acme.Shared", "[2.0.0]"));
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        File.WriteAllText(project, """
            { "target": "gb", "sources": ["main.rcs"], "output": "game.gb", "packageSources": ["feed"],
              "packageDependencies": { "Acme.Left": "1.0.0", "Acme.Right": "1.0.0" } }
            """);

        var result = Run(project, "--no-default-libraries");

        Assert.Equal(1, result.ExitCode);
        Assert.False(File.Exists(Path.Combine(workspace.Path, "game.gb")));
        Assert.Contains("Package version conflict.", result.Error, StringComparison.Ordinal);
        Assert.Contains("Acme.Left", result.Error, StringComparison.Ordinal);
        Assert.Contains("Acme.Right", result.Error, StringComparison.Ordinal);
        Assert.Contains("Acme.Shared", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Direct_ranges_and_stale_locks_fail_without_replacing_an_existing_rom()
    {
        using var workspace = new TemporaryDirectory();
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
        File.WriteAllText(Path.Combine(workspace.Path, "game.gb"), "previous");
        File.WriteAllText(project, """
            { "target": "gb", "sources": ["main.rcs"], "output": "game.gb", "packageSources": ["feed"], "packageDependencies": { "Acme.Range": "[1.0.0,2.0.0)" } }
            """);

        var range = Run(project, "--no-default-libraries");

        Assert.Equal(1, range.ExitCode);
        Assert.Contains("exact version", range.Error, StringComparison.Ordinal);
        Assert.Equal("previous", File.ReadAllText(Path.Combine(workspace.Path, "game.gb")));
    }

    [Fact]
    public void Stale_lock_and_unsupported_target_fail_before_replacing_outputs()
    {
        using var workspace = new TemporaryDirectory();
        var feed = Path.Combine(workspace.Path, "feed");
        Directory.CreateDirectory(feed);
        WritePackage(feed, "Acme.Limited", "1.0.0", "Acme.Limited", "limited.rcs", "struct Limited { }");
        ReplaceLibraryManifest(feed, "Acme.Limited", "1.0.0", "Acme.Limited", "limited.rcs", "[\"gb\"]");
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        var gb = Path.Combine(workspace.Path, "game.gb");
        var nes = Path.Combine(workspace.Path, "game.nes");
        File.WriteAllText(gb, "old-gb");
        File.WriteAllText(nes, "old-nes");
        File.WriteAllText(project, """
            { "targets": ["gb", "nes"], "sources": ["main.rcs"], "outputs": { "gb": "game.gb", "nes": "game.nes" }, "packageSources": ["feed"], "packageDependencies": { "Acme.Limited": "1.0.0" } }
            """);

        var unsupported = Run(project, "--no-default-libraries");

        Assert.Equal(1, unsupported.ExitCode);
        Assert.Contains("retrosharp-library.json:1:", unsupported.Error);
        Assert.Contains("error RS3402:", unsupported.Error);
        Assert.Contains("does not support target 'nes'", unsupported.Error, StringComparison.Ordinal);
        Assert.Equal("old-gb", File.ReadAllText(gb));
        Assert.Equal("old-nes", File.ReadAllText(nes));

        // A valid locked graph is created independently, then the direct declaration drifts.
        ReplaceLibraryManifest(feed, "Acme.Limited", "1.0.0", "Acme.Limited", "limited.rcs", "[\"gb\", \"nes\"]");
        File.WriteAllText(project, """
            { "target": "gb", "sources": ["main.rcs"], "output": "game.gb", "packageSources": ["feed"], "packageDependencies": { "Acme.Limited": "1.0.0" } }
            """);
        Assert.Equal(0, Run(project, "--no-default-libraries").ExitCode);
        File.WriteAllText(gb, "old-locked");
        File.WriteAllText(project, """
            { "target": "gb", "sources": ["main.rcs"], "output": "game.gb", "packageSources": ["feed"], "packageDependencies": { "Acme.Limited": "2.0.0" } }
            """);

        var stale = Run(project, "--no-default-libraries", "--no-restore");

        Assert.Equal(1, stale.ExitCode);
        Assert.Contains("does not match packageDependencies", stale.Error, StringComparison.Ordinal);
        Assert.Equal("old-locked", File.ReadAllText(gb));
        Assert.DoesNotContain("Wrote Game Boy ROM", stale.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Feed_and_target_order_do_not_change_the_locked_graph()
    {
        using var workspace = new TemporaryDirectory();
        var feedA = Path.Combine(workspace.Path, "feed-a");
        var feedB = Path.Combine(workspace.Path, "feed-b");
        Directory.CreateDirectory(feedA);
        Directory.CreateDirectory(feedB);
        WritePackage(feedA, "Acme.A", "1.0.0", "Acme.A", "a.rcs", "struct A { }");
        WritePackage(feedB, "Acme.B", "2.0.0", "Acme.B", "b.rcs", "struct B { }");
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        WriteOrderedProject(project, "[\"feed-a\", \"feed-b\"]", "[\"gb\", \"nes\"]");
        Assert.Equal(0, Run(project, "--no-default-libraries").ExitCode);
        var first = LockVersions(Path.Combine(workspace.Path, "retrosharp.lock.json"));
        Directory.Delete(Path.Combine(workspace.Path, ".retrosharp"), recursive: true);
        WriteOrderedProject(project, "[\"feed-b\", \"feed-a\"]", "[\"nes\", \"gb\"]");

        var secondResult = Run(project, "--no-default-libraries");
        var second = LockVersions(Path.Combine(workspace.Path, "retrosharp.lock.json"));

        Assert.Equal(0, secondResult.ExitCode);
        Assert.Equal(first, second);
        Assert.Equal("1.0.0", second["Acme.A"]);
        Assert.Equal("2.0.0", second["Acme.B"]);
    }

    [Fact]
    public void Traversal_archive_and_invalid_library_paths_fail_before_output()
    {
        using var workspace = new TemporaryDirectory();
        var feed = Path.Combine(workspace.Path, "feed");
        Directory.CreateDirectory(feed);
        WritePackage(feed, "Acme.Traversal", "1.0.0", "Acme.Traversal", "entry.rcs", "struct Entry { }");
        AddEntry(feed, "Acme.Traversal", "1.0.0", "../outside.txt", "must not escape");
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        var output = Path.Combine(workspace.Path, "game.gb");
        File.WriteAllText(project, """
            { "target": "gb", "sources": ["main.rcs"], "output": "game.gb", "packageSources": ["feed"], "packageDependencies": { "Acme.Traversal": "1.0.0" } }
            """);

        var result = Run(project, "--no-default-libraries");

        Assert.Equal(1, result.ExitCode);
        Assert.False(File.Exists(output));
        Assert.DoesNotContain("Wrote Game Boy ROM", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Explicit_restore_repairs_a_malformed_lock_but_locked_mode_rejects_it()
    {
        using var workspace = NewRestorableProject("Acme.Repair");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        Assert.Equal(0, Run(project, "--no-default-libraries").ExitCode);
        var lockPath = Path.Combine(workspace.Path, "retrosharp.lock.json");
        var valid = File.ReadAllText(lockPath);
        var invalid = new[]
        {
            valid.Replace("\"resolved\": \"1.0.0\"", "\"resolved\": 1", StringComparison.Ordinal),
            // A package listed twice: the copy that is read last must not hide the other.
            valid.Replace("\"Acme.Repair\": {", "\"Acme.Repair\": { \"type\": \"Direct\", \"resolved\": \"9.9.9\" }, \"Acme.Repair\": {", StringComparison.Ordinal),
        };
        Assert.DoesNotContain(valid, invalid);
        var rejected = invalid.Select(text =>
        {
            File.WriteAllText(lockPath, text);
            return Run(project, "--no-default-libraries", "--locked-mode");
        }).ToArray();
        File.WriteAllText(lockPath, "{");

        var locked = Run(project, "--no-default-libraries", "--locked-mode");
        var repaired = Run(project, "--no-default-libraries", "--restore");

        Assert.All(rejected, result => Assert.Equal(1, result.ExitCode));
        Assert.All(rejected, result => Assert.Contains($"NuGet lockfile '{lockPath}' is invalid", result.Error, StringComparison.Ordinal));
        Assert.Equal(1, locked.ExitCode);
        Assert.Contains("lockfile", locked.Error, StringComparison.Ordinal);
        Assert.Equal(0, repaired.ExitCode);
        using var parsed = JsonDocument.Parse(File.ReadAllText(lockPath));
        Assert.True(parsed.RootElement.TryGetProperty("dependencies", out _));
    }

    [Fact]
    public void Cache_metadata_that_records_no_source_string_is_rejected()
    {
        using var workspace = NewRestorableProject("Acme.Origin");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        Assert.Equal(0, Run(project, "--no-default-libraries").ExitCode);
        var metadataPath = Path.Combine(workspace.Path, ".retrosharp", "packages", "acme.origin", "1.0.0", ".nupkg.metadata");
        using (var metadata = JsonDocument.Parse(File.ReadAllText(metadataPath)))
            Assert.Equal(JsonValueKind.String, metadata.RootElement.GetProperty("source").ValueKind);

        var rejected = new[] { """{ "source": 5 }""", "[]", "{" }.Select(text =>
        {
            File.WriteAllText(metadataPath, text);
            return Run(project, "--no-default-libraries", "--offline", "--locked-mode");
        }).ToArray();

        Assert.All(rejected, result => Assert.Equal(1, result.ExitCode));
        Assert.All(rejected, result => Assert.Contains("NuGet cache metadata for 'Acme.Origin' has no valid package source", result.Error, StringComparison.Ordinal));
        Assert.All(rejected, result => Assert.Contains("Clear the package from the project cache and run retrosharp --restore", result.Error, StringComparison.Ordinal));
    }

    [Fact]
    public void Locked_offline_rejects_a_tampered_archive_or_extracted_source()
    {
        using var workspace = NewRestorableProject("Acme.Integrity");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        Assert.Equal(0, Run(project, "--no-default-libraries").ExitCode);
        var packageRoot = Path.Combine(workspace.Path, ".retrosharp", "packages", "acme.integrity", "1.0.0");
        File.AppendAllText(Path.Combine(packageRoot, "retrosharp", "entry.rcs"), "// tampered");

        var extracted = Run(project, "--no-default-libraries", "--offline", "--locked-mode");

        Assert.Equal(1, extracted.ExitCode);
        Assert.Contains("does not match its verified archive", extracted.Error, StringComparison.Ordinal);
        Directory.Delete(packageRoot, recursive: true);
        Assert.Equal(0, Run(project, "--no-default-libraries", "--restore").ExitCode);
        File.AppendAllText(Path.Combine(packageRoot, "acme.integrity.1.0.0.nupkg"), "tampered");

        var archive = Run(project, "--no-default-libraries", "--offline", "--locked-mode");

        Assert.Equal(1, archive.ExitCode);
        Assert.Contains("missing", archive.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Locked_offline_rejects_forged_NuGet_content_hash_in_lock_and_metadata()
    {
        using var workspace = NewRestorableProject("Acme.Signed");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        Assert.Equal(0, Run(project, "--no-default-libraries").ExitCode);

        var lockPath = Path.Combine(workspace.Path, "retrosharp.lock.json");
        var packageRoot = Path.Combine(workspace.Path, ".retrosharp", "packages", "acme.signed", "1.0.0");
        var archivePath = Path.Combine(packageRoot, "acme.signed.1.0.0.nupkg");
        var archiveHash = Convert.ToBase64String(SHA512.HashData(File.ReadAllBytes(archivePath)));
        var nugetContentHash = Convert.ToBase64String(Enumerable.Repeat((byte)0x5a, 64).ToArray());
        Assert.NotEqual(archiveHash, nugetContentHash);

        // Cache metadata must not make an arbitrary lock identity valid for these archive bytes.
        File.WriteAllText(lockPath, File.ReadAllText(lockPath).Replace(archiveHash, nugetContentHash, StringComparison.Ordinal));
        var metadataPath = Path.Combine(packageRoot, ".nupkg.metadata");
        File.WriteAllText(metadataPath, File.ReadAllText(metadataPath).Replace(archiveHash, nugetContentHash, StringComparison.Ordinal));

        var result = Run(project, "--no-default-libraries", "--offline", "--locked-mode");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("missing", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Locked_offline_rejects_replaced_archive_even_when_sidecar_matches_it()
    {
        using var workspace = NewRestorableProject("Acme.Replaced");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        Assert.Equal(0, Run(project, "--no-default-libraries").ExitCode);
        var packageRoot = Path.Combine(workspace.Path, ".retrosharp", "packages", "acme.replaced", "1.0.0");
        var archivePath = Path.Combine(packageRoot, "acme.replaced.1.0.0.nupkg");
        File.AppendAllText(archivePath, "tampered");
        var alteredArchiveHash = Convert.ToBase64String(SHA512.HashData(File.ReadAllBytes(archivePath)));
        File.WriteAllText(archivePath + ".sha512", alteredArchiveHash);

        var result = Run(project, "--no-default-libraries", "--offline", "--locked-mode");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("missing", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Overlapping_feed_mappings_are_rejected()
    {
        using var workspace = new TemporaryDirectory();
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        File.WriteAllText(project, """
            { "target": "gb", "sources": ["main.rcs"], "packageSources": ["a", "b"],
              "packageSourceMappings": { "a": ["Acme.*"], "b": ["Acme.Core*"] }, "packageDependencies": { "Acme.Core": "1.0.0" } }
            """);
        var overlap = Run(project, "--no-default-libraries");
        Assert.Equal(1, overlap.ExitCode);
        Assert.Contains("overlapping package pattern", overlap.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Locked_offline_rejects_a_transitive_package_excluded_by_a_changed_source_mapping()
    {
        using var workspace = new TemporaryDirectory();
        var feed = Path.Combine(workspace.Path, "feed");
        Directory.CreateDirectory(feed);
        WritePackage(feed, "Acme.Child", "1.0.0", "Acme.Child", "child.rcs", "struct Child { }");
        WritePackage(feed, "Acme.Parent", "1.0.0", "Acme.Parent", "parent.rcs", "struct Parent { }", ("Acme.Child", "[1.0.0]"));
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        File.WriteAllText(project, """
            { "target": "gb", "sources": ["main.rcs"], "output": "game.gb", "packageSources": ["feed"],
              "packageSourceMappings": { "feed": ["Acme.*"] }, "packageDependencies": { "Acme.Parent": "1.0.0" } }
            """);
        Assert.Equal(0, Run(project, "--no-default-libraries").ExitCode);
        File.WriteAllText(project, File.ReadAllText(project).Replace("Acme.*", "Acme.Parent", StringComparison.Ordinal));
        File.Delete(Path.Combine(workspace.Path, "game.gb"));

        var rejected = Run(project, "--no-default-libraries", "--offline", "--locked-mode");

        Assert.Equal(1, rejected.ExitCode);
        Assert.Contains("does not map locked package 'Acme.Child'", rejected.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(workspace.Path, "game.gb")));
    }

    [Fact]
    public void Locked_offline_rejects_a_cached_package_reassigned_to_a_different_feed()
    {
        using var workspace = new TemporaryDirectory();
        var feedA = Path.Combine(workspace.Path, "feed-a");
        var feedB = Path.Combine(workspace.Path, "feed-b");
        Directory.CreateDirectory(feedA);
        Directory.CreateDirectory(feedB);
        WritePackage(feedA, "Acme.Source", "1.0.0", "Acme.Source", "source.rcs", "struct Source { }");
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        File.WriteAllText(project, """
            { "target": "gb", "sources": ["main.rcs"], "output": "game.gb", "packageSources": ["feed-a", "feed-b"],
              "packageSourceMappings": { "feed-a": ["Acme.*"], "feed-b": ["Other.*"] },
              "packageDependencies": { "Acme.Source": "1.0.0" } }
            """);
        Assert.Equal(0, Run(project, "--no-default-libraries").ExitCode);
        File.WriteAllText(project, File.ReadAllText(project)
            .Replace("\"feed-a\": [\"Acme.*\"]", "\"feed-a\": [\"Other.*\"]", StringComparison.Ordinal)
            .Replace("\"feed-b\": [\"Other.*\"]", "\"feed-b\": [\"Acme.*\"]", StringComparison.Ordinal));
        File.Delete(Path.Combine(workspace.Path, "game.gb"));

        var rejected = Run(project, "--no-default-libraries", "--offline", "--locked-mode");

        Assert.Equal(1, rejected.ExitCode);
        Assert.Contains("was cached from", rejected.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(workspace.Path, "game.gb")));
    }

    [Fact]
    public void Locked_offline_rejects_a_matching_archive_cached_by_another_project_with_the_same_feed_name()
    {
        using var workspace = new TemporaryDirectory();
        var first = Path.Combine(workspace.Path, "first");
        var second = Path.Combine(workspace.Path, "second");
        foreach (var projectRoot in new[] { first, second })
        {
            Directory.CreateDirectory(Path.Combine(projectRoot, "feed"));
            File.WriteAllText(Path.Combine(projectRoot, "main.rcs"), "void Main() { }");
            File.WriteAllText(Path.Combine(projectRoot, "retrosharp.json"), """
                { "target": "gb", "sources": ["main.rcs"], "output": "game.gb", "packageSources": ["feed"],
                  "packageDependencies": { "Acme.Origin": "1.0.0" } }
                """);
        }
        WritePackage(Path.Combine(first, "feed"), "Acme.Origin", "1.0.0", "Acme.Origin", "origin.rcs", "struct Origin { }");
        File.Copy(Path.Combine(first, "feed", "Acme.Origin.1.0.0.nupkg"), Path.Combine(second, "feed", "Acme.Origin.1.0.0.nupkg"));
        Assert.Equal(0, Run(Path.Combine(first, "retrosharp.json"), "--no-default-libraries").ExitCode);
        Assert.Equal(0, Run(Path.Combine(second, "retrosharp.json"), "--no-default-libraries").ExitCode);
        var relativeCache = Path.Combine(".retrosharp", "packages", "acme.origin", "1.0.0");
        var firstCache = Path.Combine(first, relativeCache);
        var secondCache = Path.Combine(second, relativeCache);
        Directory.Move(secondCache, secondCache + "-backup");
        foreach (var path in Directory.EnumerateFiles(firstCache, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(secondCache, Path.GetRelativePath(firstCache, path));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(path, destination);
        }
        File.Delete(Path.Combine(second, "game.gb"));

        var rejected = Run(Path.Combine(second, "retrosharp.json"), "--no-default-libraries", "--offline", "--locked-mode");

        Assert.Equal(1, rejected.ExitCode);
        Assert.Contains("was cached from", rejected.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(second, "game.gb")));
    }

    [Fact]
    public void Locked_offline_rejects_a_changed_transitive_dependency_range_or_edge()
    {
        using var workspace = new TemporaryDirectory();
        var feed = Path.Combine(workspace.Path, "feed");
        Directory.CreateDirectory(feed);
        WritePackage(feed, "Acme.Child", "1.0.0", "Acme.Child", "child.rcs", "struct Child { }");
        WritePackage(feed, "Acme.Parent", "1.0.0", "Acme.Parent", "parent.rcs", "struct Parent { }", ("Acme.Child", "[1.0.0]"));
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        File.WriteAllText(project, """
            { "target": "gb", "sources": ["main.rcs"], "output": "game.gb", "packageSources": ["feed"],
              "packageDependencies": { "Acme.Parent": "1.0.0" } }
            """);
        Assert.Equal(0, Run(project, "--no-default-libraries").ExitCode);
        var lockPath = Path.Combine(workspace.Path, "retrosharp.lock.json");
        var original = File.ReadAllText(lockPath);
        Assert.Contains("\"Acme.Child\": \"[1.0.0]\"", original, StringComparison.Ordinal);
        File.Delete(Path.Combine(workspace.Path, "game.gb"));

        File.WriteAllText(lockPath, original.Replace("\"Acme.Child\": \"[1.0.0]\"", "\"Acme.Child\": \"[2.0.0]\"", StringComparison.Ordinal));
        var changedRange = Run(project, "--no-default-libraries", "--offline", "--locked-mode");
        Assert.Equal(1, changedRange.ExitCode);
        Assert.Contains("invalid dependency graph", changedRange.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(workspace.Path, "game.gb")));

        File.WriteAllText(lockPath, original.Replace("\"Acme.Child\": \"[1.0.0]\"", "\"Acme.Other\": \"[1.0.0]\"", StringComparison.Ordinal));
        var changedEdge = Run(project, "--no-default-libraries", "--offline", "--locked-mode");
        Assert.Equal(1, changedEdge.ExitCode);
        Assert.Contains("invalid dependency graph", changedEdge.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(workspace.Path, "game.gb")));
    }

    [Fact]
    public void Package_descriptor_schema_id_and_version_mismatches_fail_before_output()
    {
        foreach (var descriptor in new[]
                 {
                     "{ \"schemaVersion\": 2, \"packageId\": \"Acme.Descriptor\", \"version\": \"1.0.0\", \"kind\": \"source-library\", \"libraryManifest\": \"retrosharp/retrosharp-library.json\" }",
                     "{ \"schemaVersion\": 1, \"packageId\": \"Acme.Other\", \"version\": \"1.0.0\", \"kind\": \"source-library\", \"libraryManifest\": \"retrosharp/retrosharp-library.json\" }",
                     "{ \"schemaVersion\": 1, \"packageId\": \"Acme.Descriptor\", \"version\": \"2.0.0\", \"kind\": \"source-library\", \"libraryManifest\": \"retrosharp/retrosharp-library.json\" }",
                 })
        {
            using var workspace = new TemporaryDirectory();
            var feed = Path.Combine(workspace.Path, "feed");
            Directory.CreateDirectory(feed);
            WritePackage(feed, "Acme.Descriptor", "1.0.0", "Acme.Descriptor", "entry.rcs", "struct Entry { }");
            ReplaceDescriptor(feed, "Acme.Descriptor", "1.0.0", descriptor);
            File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
            var project = Path.Combine(workspace.Path, "retrosharp.json");
            var output = Path.Combine(workspace.Path, "game.gb");
            File.WriteAllText(project, """
                { "target": "gb", "sources": ["main.rcs"], "output": "game.gb", "packageSources": ["feed"], "packageDependencies": { "Acme.Descriptor": "1.0.0" } }
                """);

            var result = Run(project, "--no-default-libraries");

            Assert.Equal(1, result.ExitCode);
            Assert.Contains("invalid 'retrosharp-package.json'", result.Error, StringComparison.Ordinal);
            Assert.False(File.Exists(output));
            Assert.DoesNotContain("Wrote Game Boy ROM", result.Error, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void An_sdk_plugin_descriptor_error_is_placed_at_its_value()
    {
        using var workspace = new TemporaryDirectory();
        var feed = Path.Combine(workspace.Path, "feed");
        Directory.CreateDirectory(feed);
        WritePackage(feed, "Acme.Descriptor", "1.0.0", "Acme.Descriptor", "entry.rcs", "struct Entry { }");
        ReplaceDescriptor(feed, "Acme.Descriptor", "1.0.0", """
            { "schemaVersion": 1, "packageId": "Acme.Descriptor", "version": "1.0.0", "kind": "sdk-plugin", "libraryManifest": "retrosharp/retrosharp-library.json",
              "plugin": { "assembly": "plugin/net10.0/Acme.dll", "dependencies": [] } }
            """);
        using (var archive = ZipFile.Open(Path.Combine(feed, "Acme.Descriptor.1.0.0.nupkg"), ZipArchiveMode.Update))
            archive.CreateEntryFromFile(typeof(NuGetSourceLibraryRestoreTests).Assembly.Location, "plugin/net10.0/Acme.dll");
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        File.WriteAllText(project, """
            { "target": "gb", "sources": ["main.rcs"], "output": "game.gb", "packageSources": ["feed"], "packageDependencies": { "Acme.Descriptor": "1.0.0" } }
            """);

        var result = Run(project, "--no-default-libraries");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("retrosharp-package.json:2:", result.Error, StringComparison.Ordinal);
        Assert.Contains("plugin.requiredContractVersion", result.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(workspace.Path, "game.gb")));
    }

    // What the language server reads of a restored project: a project, lock or package that disagrees is an error of the
    // author's, placed at the value that causes it, never another exception.
    [Theory]
    [InlineData("retrosharp.json", "[\"feed\"]", "[\"feed\", \"Feed\"], \"PackageSourceMappings\": {\"feed\":[],\"Feed\":[\"Other.*\"]}", "gb", DiagnosticCodes.ProjectFieldInvalid, "[]")]
    [InlineData("retrosharp.json", "[\"feed\"]", "[\"feed\", \"Feed\"], \"PackageSourceMappings\": {\"feed\":[\" \"],\"Feed\":[\"Other.*\"]}", "gb", DiagnosticCodes.ProjectFieldInvalid, "\" \"")]
    [InlineData("retrosharp.lock.json", "\"Acme.Placed\": {", "\"Acme.Placed\": {\"resolved\":\"bad\"}, \"acme.placed\": {", "gb", DiagnosticCodes.SdkLockInvalid, "\"bad\"")]
    [InlineData("retrosharp.lock.json", "\"resolved\": \"1.0.0\"", "\"resolved\": \"1.0.1\"", "gb", DiagnosticCodes.SdkLockInvalid, "\"1.0.1\"")]
    [InlineData("retrosharp.json", "\"Acme.Placed\": \"1.0.0\"", "\"Acme.Placed\": \"1...\"", "gb", DiagnosticCodes.ProjectFieldInvalid, "\"1...\"")]
    [InlineData("retrosharp.json", "[\"feed\"]", "[\"feed\", \"./feed\"], \"packageSourceMappings\": {\"feed\":[\"Acme.*\"],\"./feed\":[\"Other.*\"]}", "gb", DiagnosticCodes.ProjectDeclaredTwice, "\"./feed\"")]
    [InlineData("retrosharp.json", "[\"feed\"]", "[\"feed\"], \"packageSourceMappings\": {\"feed\":[\"Acme.*\", \" \"]}", "gb", DiagnosticCodes.ProjectFieldInvalid, "\" \"")]
    [InlineData("retrosharp.json", "[\"feed\"]", "[\"feed\", \"\"]", "gb", DiagnosticCodes.ProjectFieldInvalid, "\"\"")]
    [InlineData("retrosharp.lock.json", "\"resolved\": \"1.0.0\"", "\"resolved\": 1", "gb", DiagnosticCodes.SdkLockInvalid, "1")]
    [InlineData("retrosharp.json", "\"Acme.Placed\": \"1.0.0\"", "\"Acme.Placed\": \"^1\"", "gb", DiagnosticCodes.ProjectFieldInvalid, "\"^1\"")]
    [InlineData("retrosharp.json", "[\"feed\"]", "[\"fe\\u0000ed\"]", "gb", DiagnosticCodes.ProjectFieldInvalid, "\"fe\\u0000ed\"")]
    [InlineData(".retrosharp/packages/acme.placed/1.0.0/retrosharp-package.json", "\"packageId\": \"Acme.Placed\"", "\"packageId\": \"Acme.Other\"", "gb",
        DiagnosticCodes.SdkPackageMetadataInvalid, "\"Acme.Other\"")]
    [InlineData("retrosharp.json", "\"gb\"", "\"gb\"", "sms", DiagnosticCodes.SdkTargetUnsupported, "[\"gb\", \"nes\"]")]
    [InlineData("retrosharp.lock.json", "\"resolved\": \"1.0.0\"", "\"resolved\": \"1.0.0\", \"dependencies\": { \"Acme.Gone\": \"1.0.0\" }", "gb",
        DiagnosticCodes.SdkLockInvalid, "{ \"Acme.Gone\": \"1.0.0\" }")]
    [InlineData("retrosharp.lock.json", "\"resolved\": \"1.0.0\"", "\"resolved\": \"1.0.0\", \"dependencies\": { \"Acme.B\": \"1.0.0\", \"acme.b\": \"1.0.0\" }", "gb",
        DiagnosticCodes.SdkLockInvalid, "{ \"Acme.B\": \"1.0.0\", \"acme.b\": \"1.0.0\" }")]
    public void ReadRestored_places_a_disagreeing_project_lock_or_package_at_the_value_that_causes_it(
        string file, string from, string to, string target, string code, string located)
    {
        using var workspace = NewRestorableProject("Acme.Placed");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        Assert.Equal(0, Run(project, "--no-default-libraries").ExitCode);
        var changed = Path.Combine(workspace.Path, file);
        File.WriteAllText(changed, File.ReadAllText(changed).Replace(from, to, StringComparison.Ordinal));

        DiagnosticAssert.ThrowsAt(() => ReadRestored(project, target), code, located);
    }

    [Fact]
    public void ReadRestored_reads_a_truncated_package_archive_as_missing_from_the_cache()
    {
        using var workspace = NewRestorableProject("Acme.Truncated");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        Assert.Equal(0, Run(project, "--no-default-libraries").ExitCode);
        var archive = Path.Combine(workspace.Path, ".retrosharp", "packages", "acme.truncated", "1.0.0", "acme.truncated.1.0.0.nupkg");
        File.WriteAllBytes(archive, File.ReadAllBytes(archive)[..100]);

        DiagnosticAssert.ThrowsAt(() => ReadRestored(project, "gb"), DiagnosticCodes.SdkPackageCacheInvalid, "{ \"Acme.Truncated\": \"1.0.0\" }");
    }

    // The descriptor that chooses what a package may hold is read from the cache, so it must be the archive's own.
    [Fact]
    public void ReadRestored_rejects_a_cached_descriptor_its_verified_archive_does_not_hold()
    {
        using var workspace = NewRestorableProject("Acme.Bare");
        var feedArchive = Path.Combine(workspace.Path, "feed", "Acme.Bare.1.0.0.nupkg");
        using (var archive = ZipFile.Open(feedArchive, ZipArchiveMode.Update))
            archive.GetEntry("retrosharp-package.json")!.Delete();
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        Assert.Equal(1, Run(project, "--no-default-libraries").ExitCode);
        var cached = Path.Combine(workspace.Path, ".retrosharp", "packages", "acme.bare", "1.0.0");
        File.WriteAllText(Path.Combine(cached, "retrosharp-package.json"), """
            { "schemaVersion": 1, "packageId": "Acme.Bare", "version": "1.0.0", "kind": "source-library", "libraryManifest": "retrosharp/retrosharp-library.json" }
            """);

        DiagnosticAssert.ThrowsInFile(() => ReadRestored(project, "gb"), DiagnosticCodes.SdkPackageCacheInvalid,
            Path.Combine(cached, "acme.bare.1.0.0.nupkg"));
    }

    [Fact]
    public void Restoring_check_over_a_broken_cached_archive_reports_RS3406()
    {
        using var workspace = new TemporaryDirectory();
        var feed = Path.Combine(workspace.Path, "feed");
        Directory.CreateDirectory(feed);
        WritePackage(feed, "Acme.Child", "2.0.0", "Acme.Child", "child.rcs", "struct Child { }");
        WritePackage(feed, "Acme.Parent", "1.0.0", "Acme.Parent", "parent.rcs", "struct Parent { }", ("Acme.Child", "[2.0.0]"));
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        File.WriteAllText(project, """
            { "target": "gb", "sources": ["main.rcs"], "output": "game.gb", "packageSources": ["feed"],
              "packageDependencies": { "Acme.Parent": "1.0.0" } }
            """);
        Assert.Equal(0, Run(project, "--no-default-libraries").ExitCode);
        var packageRoot = Path.Combine(workspace.Path, ".retrosharp", "packages", "acme.parent", "1.0.0");
        var archivePath = Path.Combine(packageRoot, "acme.parent.1.0.0.nupkg");

        File.Delete(archivePath);
        using (ZipFile.Open(archivePath, ZipArchiveMode.Create)) { }
        var emptyZip = Run(project, "check", "--no-default-libraries");

        Assert.Equal(1, emptyZip.ExitCode);
        Assert.Contains(DiagnosticCodes.SdkPackageCacheInvalid, emptyZip.Error, StringComparison.Ordinal);
        Assert.Contains("does not match the content hash", emptyZip.Error, StringComparison.Ordinal);
        Assert.Contains("Clear the package from the project cache and run retrosharp --restore", emptyZip.Error, StringComparison.Ordinal);

        // Replacing a parent package with a nuspec-only archive that omits its dependency must still report RS3406
        // on the content hash rather than RS3405 on the lock graph, because the archive is what broke.
        File.Delete(archivePath);
        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
            WriteEntry(archive, "Acme.Parent.nuspec",
                "<?xml version=\"1.0\"?><package><metadata><id>Acme.Parent</id><version>1.0.0</version><authors>test</authors><description>test</description></metadata></package>");
        var nuspecOnly = Run(project, "check", "--no-default-libraries");

        Assert.Equal(1, nuspecOnly.ExitCode);
        Assert.Contains(DiagnosticCodes.SdkPackageCacheInvalid, nuspecOnly.Error, StringComparison.Ordinal);
        Assert.Contains("does not match the content hash", nuspecOnly.Error, StringComparison.Ordinal);
        Assert.Contains("Clear the package from the project cache and run retrosharp --restore", nuspecOnly.Error, StringComparison.Ordinal);

        File.WriteAllBytes(archivePath, [0x50, 0x4b, 0x03, 0x04]);
        var truncated = Run(project, "check", "--no-default-libraries");

        Assert.Equal(1, truncated.ExitCode);
        Assert.Contains(DiagnosticCodes.SdkPackageCacheInvalid, truncated.Error, StringComparison.Ordinal);
        Assert.Contains("does not match the content hash", truncated.Error, StringComparison.Ordinal);
        Assert.Contains("Clear the package from the project cache and run retrosharp --restore", truncated.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Restoring_check_over_an_empty_zip_without_extracted_nuspec_or_metadata_hash_reports_RS3408()
    {
        using var workspace = NewRestorableProject("Acme.EmptyOnly");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        Assert.Equal(0, Run(project, "--no-default-libraries").ExitCode);
        var packageRoot = Path.Combine(workspace.Path, ".retrosharp", "packages", "acme.emptyonly", "1.0.0");
        var archivePath = Path.Combine(packageRoot, "acme.emptyonly.1.0.0.nupkg");
        var shaPath = archivePath + ".sha512";
        var metadataPath = Path.Combine(packageRoot, ".nupkg.metadata");
        foreach (var entry in Directory.EnumerateFileSystemEntries(packageRoot))
        {
            if (entry == archivePath || entry == shaPath || entry == metadataPath) continue;
            if (Directory.Exists(entry)) Directory.Delete(entry, recursive: true);
            else File.Delete(entry);
        }
        File.Delete(archivePath);
        using (ZipFile.Open(archivePath, ZipArchiveMode.Create)) { }

        // Missing extracted nuspec: NuGet's PackageFolderReader throws PackagingException inside RestoreRunner.
        var missingNuspec = Run(project, "check", "--no-default-libraries");

        Assert.Equal(1, missingNuspec.ExitCode);
        Assert.Contains(DiagnosticCodes.SdkRestoreFailed, missingNuspec.Error, StringComparison.Ordinal);
        Assert.Contains("Clear the project cache", missingNuspec.Error, StringComparison.Ordinal);
        Assert.Contains("retrosharp --restore", missingNuspec.Error, StringComparison.Ordinal);

        // Corrupt extracted nuspec: NuGet's NuspecReader throws XmlException inside RestoreRunner.
        var extractedNuspecPath = Path.Combine(packageRoot, "acme.emptyonly.nuspec");
        File.WriteAllText(extractedNuspecPath, "not xml");
        var corruptNuspec = Run(project, "check", "--no-default-libraries");

        Assert.Equal(1, corruptNuspec.ExitCode);
        Assert.Contains(DiagnosticCodes.SdkRestoreFailed, corruptNuspec.Error, StringComparison.Ordinal);
        Assert.Contains("Clear the project cache", corruptNuspec.Error, StringComparison.Ordinal);
        File.Delete(extractedNuspecPath);

        // Metadata lacking contentHash: NuGet's NupkgMetadataFileFormat.Read throws InvalidDataException inside RestoreRunner.
        var feedPath = Path.Combine(workspace.Path, "feed");
        File.WriteAllText(metadataPath, JsonSerializer.Serialize(new { source = feedPath }));
        var badMetadata = Run(project, "check", "--no-default-libraries");

        Assert.Equal(1, badMetadata.ExitCode);
        Assert.Contains(DiagnosticCodes.SdkRestoreFailed, badMetadata.Error, StringComparison.Ordinal);
        Assert.Contains("Clear the project cache", badMetadata.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_zip_archive_matching_the_lock_hash_reports_RS3406_at_the_archive()
    {
        using var workspace = NewRestorableProject("Acme.HashMatched");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        Assert.Equal(0, Run(project, "--no-default-libraries").ExitCode);
        var packageRoot = Path.Combine(workspace.Path, ".retrosharp", "packages", "acme.hashmatched", "1.0.0");
        var archivePath = Path.Combine(packageRoot, "acme.hashmatched.1.0.0.nupkg");
        var oldHash = File.ReadAllText(archivePath + ".sha512").Trim();

        File.Delete(archivePath);
        using (ZipFile.Open(archivePath, ZipArchiveMode.Create)) { }
        var emptyHash = Convert.ToBase64String(SHA512.HashData(File.ReadAllBytes(archivePath)));
        Assert.NotEqual(oldHash, emptyHash);

        File.WriteAllText(archivePath + ".sha512", emptyHash);
        var metadataPath = Path.Combine(packageRoot, ".nupkg.metadata");
        var metadata = JsonNode.Parse(File.ReadAllText(metadataPath))!.AsObject();
        Assert.Equal(oldHash, metadata["contentHash"]!.GetValue<string>());
        metadata["contentHash"] = emptyHash;
        File.WriteAllText(metadataPath, metadata.ToJsonString());
        var lockPath = Path.Combine(workspace.Path, "retrosharp.lock.json");
        var lockNode = JsonNode.Parse(File.ReadAllText(lockPath))!.AsObject();
        var lockEntry = lockNode["dependencies"]!["net10.0"]!["Acme.HashMatched"]!.AsObject();
        Assert.Equal(oldHash, lockEntry["contentHash"]!.GetValue<string>());
        lockEntry["contentHash"] = emptyHash;
        File.WriteAllText(lockPath, lockNode.ToJsonString());

        var offline = DiagnosticAssert.ThrowsInFile(() => ReadRestored(project, "gb"), DiagnosticCodes.SdkPackageCacheInvalid, archivePath);
        Assert.Contains("is not a valid package archive", offline.Message, StringComparison.Ordinal);
        var restoring = Run(project, "check", "--no-default-libraries");
        Assert.Equal(1, restoring.ExitCode);
        Assert.Contains(DiagnosticCodes.SdkPackageCacheInvalid, restoring.Error, StringComparison.Ordinal);
        Assert.Contains("is not a valid package archive", restoring.Error, StringComparison.Ordinal);
        Assert.Contains("Clear the package from the project cache and run retrosharp --restore", restoring.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"requested\": \"[1.0.0, 1.0.0]\",", "", "has no valid requested version range")]
    [InlineData("\"requested\": \"[1.0.0, 1.0.0]\"", "\"requested\": \"not-a-range\"", "has no valid requested version range")]
    [InlineData("\"type\": \"Transitive\",", "", "has no valid dependency type")]
    [InlineData("\"resolved\": \"2.0.0\"", "\"resolved\": \"not-a-version\"", "has no valid resolved version")]
    public void Check_rejects_lock_entries_missing_required_fields_with_RS3405(
        string from, string to, string expectedReason)
    {
        using var workspace = new TemporaryDirectory();
        var feed = Path.Combine(workspace.Path, "feed");
        Directory.CreateDirectory(feed);
        WritePackage(feed, "Acme.Child", "2.0.0", "Acme.Child", "child.rcs", "struct Child { }");
        WritePackage(feed, "Acme.Parent", "1.0.0", "Acme.Parent", "parent.rcs", "struct Parent { }", ("Acme.Child", "[2.0.0]"));
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        File.WriteAllText(project, """
            { "target": "gb", "sources": ["main.rcs"], "output": "game.gb", "packageSources": ["feed"],
              "packageDependencies": { "Acme.Parent": "1.0.0" } }
            """);
        Assert.Equal(0, Run(project, "--no-default-libraries").ExitCode);
        var lockPath = Path.Combine(workspace.Path, "retrosharp.lock.json");
        var original = File.ReadAllText(lockPath);
        var mutated = original.Replace(from, to, StringComparison.Ordinal);
        Assert.NotEqual(original, mutated);
        File.WriteAllText(lockPath, mutated);

        var result = Run(project, "check", "--no-default-libraries");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(DiagnosticCodes.SdkLockInvalid, result.Error, StringComparison.Ordinal);
        Assert.Contains(expectedReason, result.Error, StringComparison.Ordinal);
        Assert.Contains("retrosharp --restore", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Explicit_restore_over_cached_metadata_without_a_source_string_reports_RS3406()
    {
        using var workspace = NewRestorableProject("Acme.NoSource");
        var project = Path.Combine(workspace.Path, "retrosharp.json");
        Assert.Equal(0, Run(project, "--no-default-libraries").ExitCode);
        var packageRoot = Path.Combine(workspace.Path, ".retrosharp", "packages", "acme.nosource", "1.0.0");
        var archivePath = Path.Combine(packageRoot, "acme.nosource.1.0.0.nupkg");
        var hash = File.ReadAllText(archivePath + ".sha512").Trim();
        var metadataPath = Path.Combine(packageRoot, ".nupkg.metadata");
        File.WriteAllText(metadataPath, JsonSerializer.Serialize(new { version = 2, contentHash = hash }));

        var result = Run(project, "check", "--no-default-libraries", "--restore");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(DiagnosticCodes.SdkPackageCacheInvalid, result.Error, StringComparison.Ordinal);
        Assert.Contains("Clear the package from the project cache and run retrosharp --restore", result.Error, StringComparison.Ordinal);
    }

    private static RestoredSourceLibraries? ReadRestored(string project, string target) =>
        NuGetSourceLibraryRestore.ReadRestored(Path.GetDirectoryName(project)!, project, ProjectManifestReader.ReadManifest(project), [target]);

    private static Result Run(string project, params string[] flags)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var args = flags.Concat([project]).ToArray();
        return new Result(RetroSharp.Cli.CliRunner.Run(args, stdout, stderr), stderr.ToString());
    }

    private static TemporaryDirectory NewRestorableProject(string id)
    {
        var workspace = new TemporaryDirectory();
        var feed = Path.Combine(workspace.Path, "feed");
        Directory.CreateDirectory(feed);
        WritePackage(feed, id, "1.0.0", id, "entry.rcs", "struct Entry { }");
        File.WriteAllText(Path.Combine(workspace.Path, "main.rcs"), "void Main() { }");
        File.WriteAllText(Path.Combine(workspace.Path, "retrosharp.json"), $$"""
            { "target": "gb", "sources": ["main.rcs"], "output": "game.gb", "packageSources": ["feed"], "packageDependencies": { "{{id}}": "1.0.0" } }
            """);
        return workspace;
    }

    private static void WritePackage(
        string feed,
        string id,
        string version,
        string import,
        string sourceName,
        string source,
        params (string Id, string Version)[] dependencies) =>
        WritePackage(feed, id, version, import, sourceName, source, false, dependencies);

    private static void WritePackage(
        string feed,
        string id,
        string version,
        string import,
        string sourceName,
        string source,
        bool forbiddenBuildContent,
        params (string Id, string Version)[] dependencies)
    {
        var path = Path.Combine(feed, $"{id}.{version}.nupkg");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        WriteEntry(archive, $"{id}.nuspec", $$"""
            <?xml version="1.0"?>
            <package><metadata><id>{{id}}</id><version>{{version}}</version><authors>test</authors><description>test</description>{{Dependencies(dependencies)}}</metadata></package>
            """);
        WriteEntry(archive, "retrosharp-package.json", $$"""
            { "schemaVersion": 1, "packageId": "{{id}}", "version": "{{version}}", "kind": "source-library", "libraryManifest": "retrosharp/retrosharp-library.json" }
            """);
        WriteEntry(archive, "retrosharp/retrosharp-library.json", $$"""
            { "import": "{{import}}", "sources": ["{{sourceName}}"], "targets": ["gb", "nes"] }
            """);
        WriteEntry(archive, "retrosharp/" + sourceName, source);
        if (forbiddenBuildContent) WriteEntry(archive, "build/evil.targets", "<Project />");
    }

    private static string Dependencies(IEnumerable<(string Id, string Version)> dependencies)
    {
        var values = dependencies.ToArray();
        return values.Length == 0 ? string.Empty : "<dependencies>" + string.Concat(values.Select(dependency =>
            $"<dependency id=\"{dependency.Id}\" version=\"{dependency.Version}\" />")) + "</dependencies>";
    }

    private static void WriteEntry(ZipArchive archive, string name, string contents)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open());
        writer.Write(contents);
    }

    private static void ReplaceLibraryManifest(string feed, string id, string version, string import, string sourceName, string targets)
    {
        using var archive = ZipFile.Open(Path.Combine(feed, $"{id}.{version}.nupkg"), ZipArchiveMode.Update);
        archive.GetEntry("retrosharp/retrosharp-library.json")!.Delete();
        WriteEntry(archive, "retrosharp/retrosharp-library.json", $$"""
            { "import": "{{import}}", "sources": ["{{sourceName}}"], "targets": {{targets}} }
            """);
    }

    private static void ReplaceDescriptor(string feed, string id, string version, string descriptor)
    {
        using var archive = ZipFile.Open(Path.Combine(feed, $"{id}.{version}.nupkg"), ZipArchiveMode.Update);
        archive.GetEntry("retrosharp-package.json")!.Delete();
        WriteEntry(archive, "retrosharp-package.json", descriptor);
    }

    private static void AddEntry(string feed, string id, string version, string name, string contents)
    {
        using var archive = ZipFile.Open(Path.Combine(feed, $"{id}.{version}.nupkg"), ZipArchiveMode.Update);
        WriteEntry(archive, name, contents);
    }

    private static void WriteOrderedProject(string project, string feeds, string targets) => File.WriteAllText(project, $$"""
        { "targets": {{targets}}, "sources": ["main.rcs"], "outputs": { "gb": "game.gb", "nes": "game.nes" },
          "packageSources": {{feeds}},
          "packageSourceMappings": { "feed-a": ["Acme.A*"], "feed-b": ["Acme.B*"] },
          "packageDependencies": { "Acme.A": "1.0.0", "Acme.B": "2.0.0" } }
        """);

    private static IReadOnlyDictionary<string, string> LockVersions(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.GetProperty("dependencies").EnumerateObject().Single().Value.EnumerateObject()
            .ToDictionary(entry => entry.Name, entry => entry.Value.GetProperty("resolved").GetString()!);
    }

    private const string CoreSource = """
        [target("gb")]
        [intrinsic("vblank_wait")]
        extern void acme_vblank_wait();
        [target("nes")]
        [intrinsic("vblank_wait")]
        extern void acme_vblank_wait();
        static class Core { static inline void Tick() { acme_vblank_wait(); } }
        """;

    private const string AppSource = """
        import Acme.Core;
        static class App { static inline void Tick() { Core.Tick(); } }
        """;

    private sealed record Result(int ExitCode, string Error);

    private sealed class TemporaryDirectory : IDisposable
    {
        internal TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "retrosharp-nuget-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        internal string Path { get; }
        public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true); }
    }
}
