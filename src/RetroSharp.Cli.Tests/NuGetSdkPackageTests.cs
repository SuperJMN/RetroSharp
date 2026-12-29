namespace RetroSharp.Cli.Tests;

using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using RetroSharp.Sdk.Plugin;
using RetroSharp.TestFixtures;
using Xunit;

[LongRunning]
public sealed class NuGetSdkPackageTests
{
    [Fact]
    public void Scaffolded_plugin_packs_against_external_contract_and_builds_without_compiler_rebuild()
    {
        using var fixture = new ExternalSdkFixture();
        var compiler = CompilerOnlyBuildFixture.GetOrPublishShared(fixture.Checkout);
        var contract = Path.Combine(compiler, "RetroSharp.Sdk.Plugin.Abstractions.dll");
        var author = Path.Combine(fixture.Root, "independent-author");
        Directory.CreateDirectory(Path.Combine(author, "retrosharp", "src"));
        var template = Path.Combine(fixture.Checkout, "templates", "RetroSharp.Templates", "content", "retrosharp-sdk-plugin");
        foreach (var item in new[] { "AcmeSdk.csproj", "Entry.cs", "retrosharp-package.json", "retrosharp/retrosharp-library.json", "retrosharp/src/api.rcs" })
        {
            var source = Path.Combine(template, item);
            var target = Path.Combine(author, item);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target);
        }
        var package = RunProcess(author, "dotnet", "pack", "AcmeSdk.csproj", "-c", "Release",
            "-p:RetroSharpContractPath=" + contract, "-o", Path.Combine(fixture.Root, "feed"));
        Assert.Equal(0, package.ExitCode);
        fixture.WriteProject("sdkDependencies", "AcmeSdk", "import AcmeSdk; void Main() { AcmeSdkApi.Tick(); }");
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, ".retrosharp", "packages")));
        var compilerStamp = File.GetLastWriteTimeUtc(Path.Combine(compiler, "RetroSharp.Cli.dll"));
        var pluginStamp = File.GetLastWriteTimeUtc(Path.Combine(author, "bin", "Release", "net10.0", "AcmeSdk.dll"));
        var first = RunProcess(fixture.Root, "dotnet", Path.Combine(compiler, "RetroSharp.Cli.dll"),
            "--no-default-libraries", fixture.Project);
        Assert.Equal(0, first.ExitCode);
        Directory.Move(Path.Combine(fixture.Root, "feed"), Path.Combine(fixture.Root, "feed-offline"));
        var inspected = RunProcess(fixture.Root, "dotnet", Path.Combine(compiler, "RetroSharp.Cli.dll"),
            "deps", "inspect", fixture.Project, "--offline", "--locked-mode");
        Assert.Equal(0, inspected.ExitCode);
        Assert.Contains("AcmeSdk 1.0.0", inspected.Output, StringComparison.Ordinal);
        Assert.Contains("activated=True", inspected.Output, StringComparison.Ordinal);
        Assert.Contains("ABI=sdk-plugin-static-v2", inspected.Output, StringComparison.Ordinal);
        Assert.Contains("contract=0.5.0-preview.1", inspected.Output, StringComparison.Ordinal);
        Assert.Contains("targets=gb,nes", inspected.Output, StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(fixture.Root, "main.rcs"), "import AcmeSdk; void Main() { AcmeSdkApi.Tick(); AcmeSdkApi.Tick(); }");
        var second = RunProcess(fixture.Root, "dotnet", Path.Combine(compiler, "RetroSharp.Cli.dll"),
            "--no-default-libraries", "--offline", "--locked-mode", fixture.Project);
        Assert.Equal(0, second.ExitCode);
        Assert.Equal(compilerStamp, File.GetLastWriteTimeUtc(Path.Combine(compiler, "RetroSharp.Cli.dll")));
        Assert.Equal(pluginStamp, File.GetLastWriteTimeUtc(Path.Combine(author, "bin", "Release", "net10.0", "AcmeSdk.dll")));
        Assert.True(File.Exists(Path.Combine(fixture.Root, "game.gb")));
        Assert.True(File.Exists(Path.Combine(fixture.Root, "game.nes")));
    }

    [Fact]
    public void Project_local_sdk_override_replaces_source_and_plugin_then_restores_pinned_product()
    {
        using var fixture = new ExternalSdkFixture();
        fixture.WriteSdk("Acme.Probe", "Probe", "Ping", 0x00, privateHelper: true);
        fixture.WriteProject("sdkDependencies", "Acme.Probe", "import Acme.Probe; void Main() { Probe.Ping(); }");
        var pinned = fixture.Run("--no-default-libraries");
        Assert.Equal(0, pinned.ExitCode);
        var localRoot = Path.Combine(fixture.Root, "local");
        ZipFile.ExtractToDirectory(Path.Combine(fixture.Root, "feed", "Acme.Probe.1.0.0.nupkg"), localRoot);
        var localSource = Path.Combine(localRoot, "retrosharp", "src", "api.rcs");
        File.WriteAllText(localSource, File.ReadAllText(localSource).Replace("void Ping()", "void Changed()", StringComparison.Ordinal));
        File.WriteAllText(Path.Combine(fixture.Root, "main.rcs"), "import Acme.Probe; void Main() { Probe.Changed(); }");
        var project = File.ReadAllText(fixture.Project).Replace("\"sdkDependencies\"", "\"localOverrides\": { \"Acme.Probe\": \"local\" }, \"sdkDependencies\"", StringComparison.Ordinal);
        File.WriteAllText(fixture.Project, project);
        var rejected = fixture.Run("--no-default-libraries", "--offline", "--locked-mode");
        Assert.Equal(1, rejected.ExitCode);
        Assert.Contains("allowLocalOverridesInLockedMode", rejected.Output, StringComparison.Ordinal);
        var local = fixture.Run("--no-default-libraries", "--offline");
        Assert.Equal(0, local.ExitCode);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "game.gb")));
        Assert.True(File.Exists(Path.Combine(fixture.Root, "game.nes")));
        Assert.Equal(2, File.ReadAllLines(fixture.Sentinel).Length);
        File.WriteAllText(fixture.Project, project.Replace("\"localOverrides\": { \"Acme.Probe\": \"local\" }, ", "", StringComparison.Ordinal));
        var restoredSourceError = fixture.Run("--no-default-libraries", "--offline", "--locked-mode");
        Assert.Equal(1, restoredSourceError.ExitCode);
        File.WriteAllText(Path.Combine(fixture.Root, "main.rcs"), "import Acme.Probe; void Main() { Probe.Ping(); }");
        var recovered = fixture.Run("--no-default-libraries", "--offline", "--locked-mode");
        Assert.Equal(0, recovered.ExitCode);
        Assert.Equal(4, File.ReadAllLines(fixture.Sentinel).Length);
    }

    [Fact]
    public void External_sdk_restores_and_builds_both_targets_from_a_compiler_only_host()
    {
        using var fixture = new ExternalSdkFixture();
        fixture.WriteSdk("Acme.Probe", "Probe", "Ping", 0x00);
        fixture.WriteProject("sdkDependencies", "Acme.Probe", "import Acme.Probe; void Main() { Probe.Ping(); }");

        var compiler = CompilerOnlyBuildFixture.GetOrPublishShared(fixture.Checkout);
        var result = RunProcess(fixture.Root, "dotnet", Path.Combine(compiler, "RetroSharp.Cli.dll"),
            "--no-default-libraries", fixture.Project);

        Assert.Equal(0, result.ExitCode);
        // The plugin comes from a declared SDK dependency, so no --sdk-plugin-path warning.
        var lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Contains($"Wrote Game Boy ROM: {Path.Combine(fixture.Root, "game.gb")}", lines);
        Assert.Contains($"Wrote NES ROM: {Path.Combine(fixture.Root, "game.nes")}", lines);
        Assert.DoesNotContain(lines, line => line.Contains("warning:", StringComparison.Ordinal) || line.Contains("--sdk-plugin-path", StringComparison.Ordinal));
        Assert.Equal(1, File.ReadAllLines(fixture.Sentinel).Length);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "retrosharp.lock.json")));
    }

    [Fact]
    public void Restored_sdk_executes_declared_private_helper_and_reuses_locked_cache_offline()
    {
        using var fixture = new ExternalSdkFixture();
        fixture.WriteSdk("Acme.Probe", "Probe", "Ping", 0x00, privateHelper: true);
        fixture.WriteProject("sdkDependencies", "Acme.Probe", "import Acme.Probe; void Main() { Probe.Ping(); }");

        var first = fixture.Run("--no-default-libraries");
        var offline = fixture.Run("--no-default-libraries", "--offline", "--locked-mode");

        Assert.True(first.ExitCode == 0, first.Output);
        Assert.True(offline.ExitCode == 0, offline.Output);
        Assert.Equal(new[] { "private", "private" }, File.ReadAllLines(fixture.Sentinel));
        Assert.True(File.Exists(Path.Combine(fixture.Root, ".retrosharp", "packages", "acme.probe", "1.0.0", "plugin", "net10.0", "Acme.PrivateHelper.dll")));
    }

    [Fact]
    public void Self_contained_install_restores_external_sdk_and_private_helper_without_dotnet()
    {
        if (!OperatingSystem.IsLinux() || System.Runtime.InteropServices.RuntimeInformation.OSArchitecture != System.Runtime.InteropServices.Architecture.X64)
            return;
        using var fixture = new ExternalSdkFixture();
        fixture.WriteSdk("Acme.Probe", "Probe", "Ping", 0x00, privateHelper: true);
        fixture.WriteProject("sdkDependencies", "Acme.Probe", "import Acme.Probe; void Main() { Probe.Ping(); }");
        var install = Path.Combine(fixture.Root, "install");
        using var workspace = new IsolatedCliWorkspace(fixture.Checkout);
        var published = RunProcess(workspace.Root, "dotnet", "publish",
            workspace.CliProject,
            "-c", "Release", "-r", "linux-x64", "--self-contained", "true", "-o", install, "--nologo");
        Assert.True(published.ExitCode == 0, published.Output);
        var cli = Path.Combine(install, "RetroSharp.Cli");
        var first = RunWithoutDotnet(fixture.Root, cli, "--no-default-libraries", fixture.Project);
        Assert.True(first.ExitCode == 0, first.Output);
        Assert.Equal(new[] { "private" }, File.ReadAllLines(fixture.Sentinel));
        Assert.True(File.Exists(Path.Combine(fixture.Root, "game.gb")));
        Assert.True(File.Exists(Path.Combine(fixture.Root, "game.nes")));
        Directory.Move(Path.Combine(fixture.Root, "feed"), Path.Combine(fixture.Root, "feed-offline"));
        var locked = RunWithoutDotnet(fixture.Root, cli, "--no-default-libraries", "--offline", "--locked-mode", fixture.Project);
        Assert.True(locked.ExitCode == 0, locked.Output);
        Assert.Equal(new[] { "private", "private" }, File.ReadAllLines(fixture.Sentinel));
    }

    [Fact]
    public void Undeclared_DLL_in_sdk_archive_fails_before_plugin_execution()
    {
        using var fixture = new ExternalSdkFixture();
        fixture.WriteSdk("Acme.Probe", "Probe", "Ping", 0x00, privateHelper: true);
        fixture.AddUndeclaredDll("Acme.Probe");
        fixture.WriteProject("sdkDependencies", "Acme.Probe", "void Main() { }");

        var result = fixture.Run("--no-default-libraries");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("forbidden executable/build content", result.Output, StringComparison.Ordinal);
        Assert.Contains("Unlisted.dll", result.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(fixture.Sentinel));
    }

    [Fact]
    public void Declared_private_DLL_missing_from_sdk_archive_fails_before_plugin_execution()
    {
        using var fixture = new ExternalSdkFixture();
        fixture.WriteSdk("Acme.Probe", "Probe", "Ping", 0x00, privateHelper: true);
        fixture.RemovePrivateHelper("Acme.Probe");
        fixture.WriteProject("sdkDependencies", "Acme.Probe", "void Main() { }");

        var result = fixture.Run("--no-default-libraries");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("missing declared managed dependency", result.Output, StringComparison.Ordinal);
        Assert.Contains("Acme.PrivateHelper.dll", result.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(fixture.Sentinel));
    }

    [Fact]
    public void Declared_native_DLL_in_sdk_archive_fails_before_plugin_execution()
    {
        using var fixture = new ExternalSdkFixture();
        fixture.WriteSdk("Acme.Probe", "Probe", "Ping", 0x00, privateHelper: true);
        fixture.ReplacePrivateHelperWithNative("Acme.Probe");
        fixture.WriteProject("sdkDependencies", "Acme.Probe", "void Main() { }");

        var result = fixture.Run("--no-default-libraries");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("native or invalid DLL", result.Output, StringComparison.Ordinal);
        Assert.Contains("Acme.PrivateHelper.dll", result.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(fixture.Sentinel));
    }

    [Fact]
    public void Two_independent_external_sdks_compose_their_facades_with_project_sources_on_both_targets()
    {
        using var fixture = new ExternalSdkFixture();
        fixture.WriteSdk("Acme.Probe", "Probe", "Ping", 0x00);
        fixture.WriteSdk("Acme.Other", "OtherProbe", "Pong", 0x00);
        File.WriteAllText(Path.Combine(fixture.Root, "main.rcs"),
            "import Acme.Probe; import Acme.Other; void Main() { Probe.Ping(); Extra.Tick(); }");
        File.WriteAllText(Path.Combine(fixture.Root, "extra.rcs"),
            "static class Extra { static inline void Tick() { OtherProbe.Pong(); } }");
        File.WriteAllText(fixture.Project, """
            { "targets": ["gb", "nes"], "sources": ["main.rcs", "extra.rcs"],
              "outputs": { "gb": "game.gb", "nes": "game.nes" },
              "packageSources": ["feed"],
              "sdkDependencies": { "Acme.Probe": "1.0.0", "Acme.Other": "1.0.0" } }
            """);

        var compiler = CompilerOnlyBuildFixture.GetOrPublishShared(fixture.Checkout);
        var result = RunProcess(fixture.Root, "dotnet", Path.Combine(compiler, "RetroSharp.Cli.dll"),
            "--no-default-libraries", fixture.Project);

        Assert.True(result.ExitCode == 0, result.Output);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "game.gb")), result.Output);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "game.nes")), result.Output);
        Assert.Equal(2, File.ReadAllLines(fixture.Sentinel).Length);
    }

    [Fact]
    public void Distinct_sdk_packages_with_the_same_import_report_both_origins_without_running_plugins()
    {
        using var fixture = new ExternalSdkFixture();
        fixture.WriteSdk("Acme.Probe", "Probe", "Ping", 0x00);
        fixture.WriteSdk("Acme.Other", "OtherProbe", "Pong", 0x00, importPath: "Acme.Probe");
        File.WriteAllText(Path.Combine(fixture.Root, "main.rcs"), "void Main() { }");
        File.WriteAllText(fixture.Project, """
            { "target": "gb", "sources": ["main.rcs"], "output": "game.gb",
              "packageSources": ["feed"],
              "sdkDependencies": { "Acme.Probe": "1.0.0", "Acme.Other": "1.0.0" } }
            """);

        var result = fixture.Run("--no-default-libraries");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Library import 'Acme.Probe' is supplied by both", result.Output, StringComparison.Ordinal);
        Assert.Contains("acme.probe", result.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("acme.other", result.Output, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(fixture.Sentinel));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "game.gb")));
    }

    [Fact]
    public void Transitively_restored_sdk_stays_passive_until_explicitly_activated()
    {
        using var fixture = new ExternalSdkFixture();
        fixture.WriteSdk("Acme.Probe", "Probe", "Ping", 0x00);
        fixture.WriteSourcePackage("Acme.Parent", ("Acme.Probe", "[1.0.0]"));
        fixture.WriteProject("packageDependencies", "Acme.Parent", "void Main() { }");

        var passive = fixture.Run();

        Assert.Equal(0, passive.ExitCode);
        Assert.False(File.Exists(fixture.Sentinel));

        fixture.WriteProject("packageDependencies", "Acme.Parent", "/*\nimport Acme.Probe;\n*/\nvoid Main() { }");
        var commented = fixture.Run();

        Assert.Equal(0, commented.ExitCode);
        Assert.False(File.Exists(fixture.Sentinel));

        fixture.WriteProject("packageDependencies", "Acme.Parent", "void Main() { }");
        File.WriteAllText(Path.Combine(fixture.Root, "second.rcs"), "import Acme.Probe; void Other() { Probe.Ping(); }");
        File.WriteAllText(fixture.Project, File.ReadAllText(fixture.Project).Replace("\"main.rcs\"", "\"main.rcs\", \"second.rcs\"", StringComparison.Ordinal));
        var unauthorized = fixture.Run();

        Assert.Equal(1, unauthorized.ExitCode);
        Assert.Contains("second.rcs:1:1: error RS3004", unauthorized.Output, StringComparison.Ordinal);
        Assert.Contains("sdkDependencies", unauthorized.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(fixture.Sentinel));

        var local = Directory.CreateDirectory(Path.Combine(fixture.Root, "local")).FullName;
        File.WriteAllText(Path.Combine(local, "retrosharp-library.json"), """{"import":"Acme.Local","sources":["bridge.rcs"]}""");
        File.WriteAllText(Path.Combine(local, "bridge.rcs"), "\nimport Acme.Probe;");
        fixture.WriteProject("packageDependencies", "Acme.Parent", "import Acme.Local; void Main() { }");

        var indirect = fixture.Run("--lib-path", local);

        Assert.Equal(1, indirect.ExitCode);
        Assert.Contains("bridge.rcs:2:1: error RS3004:", indirect.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(fixture.Sentinel));
    }

    [Fact]
    public void Passive_transitive_portable2d_does_not_collide_with_the_host_bundle()
    {
        using var fixture = new ExternalSdkFixture();
        fixture.WriteSdk("RetroSharp.Portable2D", "Probe", "Ping", 0x00);
        fixture.WriteSourcePackage("Acme.Parent", ("RetroSharp.Portable2D", "[1.0.0]"));
        fixture.WriteProject("packageDependencies", "Acme.Parent", "void Main() { }");

        var result = fixture.Run();

        Assert.Equal(0, result.ExitCode);
        Assert.False(File.Exists(fixture.Sentinel));
        Assert.True(File.Exists(Path.Combine(fixture.Root, "game.gb")), result.Output);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "game.nes")), result.Output);
    }

    [Fact]
    public void Explicit_sdk_replaces_the_bundle_and_no_default_libraries_keeps_explicit_sdk()
    {
        using var fixture = new ExternalSdkFixture();
        fixture.WriteSdk("RetroSharp.Portable2D", "Probe", "Ping", 0x00);
        fixture.WriteProject("sdkDependencies", "RetroSharp.Portable2D", "import RetroSharp.Portable2D; void Main() { Probe.Ping(); }");

        var normal = fixture.Run();
        var noDefaults = fixture.Run("--no-default-libraries", "--offline", "--locked-mode");

        Assert.True(normal.ExitCode == 0, normal.Output);
        Assert.True(noDefaults.ExitCode == 0, noDefaults.Output);
        Assert.Equal(2, File.ReadAllLines(fixture.Sentinel).Length);
    }

    [Fact]
    public void Partial_local_override_names_the_restored_product_and_preserves_existing_roms()
    {
        using var fixture = new ExternalSdkFixture();
        fixture.WriteSdk("Acme.Probe", "Probe", "Ping", 0x00);
        fixture.WriteProject("sdkDependencies", "Acme.Probe", "import Acme.Probe; void Main() { Probe.Ping(); }");
        var local = Path.Combine(fixture.Root, "local-library");
        Directory.CreateDirectory(local);
        File.WriteAllText(Path.Combine(local, "retrosharp-library.json"), "{ \"import\": \"Acme.Probe\", \"sources\": [\"api.rcs\"] }");
        File.WriteAllText(Path.Combine(local, "api.rcs"), "static class Probe { static inline void Ping() { } }");
        File.WriteAllText(Path.Combine(fixture.Root, "game.gb"), "old-gb");

        var result = fixture.Run("--no-default-libraries", "--lib-path", local);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("partial local override", result.Output, StringComparison.Ordinal);
        Assert.Contains("Acme.Probe", result.Output, StringComparison.Ordinal);
        Assert.Equal("old-gb", File.ReadAllText(Path.Combine(fixture.Root, "game.gb")));
        Assert.False(File.Exists(fixture.Sentinel));
    }

    [Fact]
    public void Unsupported_target_is_rejected_before_any_new_rom_is_written()
    {
        using var fixture = new ExternalSdkFixture();
        fixture.WriteSdk("Acme.Probe", "Probe", "Ping", 0x00);
        fixture.RestrictSdkToGb("Acme.Probe");
        fixture.WriteProject("sdkDependencies", "Acme.Probe", "import Acme.Probe; void Main() { Probe.Ping(); }");

        var result = fixture.Run("--no-default-libraries");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("main.rcs:1:1: error RS3402", result.Output, StringComparison.Ordinal);
        Assert.Contains("does not support target 'nes'", result.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(fixture.Root, "game.gb")));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "game.nes")));
        Assert.False(File.Exists(fixture.Sentinel));
    }

    [Fact]
    public void Missing_nes_hook_does_not_publish_the_successful_gb_rom()
    {
        using var fixture = new ExternalSdkFixture();
        fixture.WriteSdk("Acme.Probe", "Probe", "Ping", 0x00, includeNesHook: false);
        fixture.WriteProject("sdkDependencies", "Acme.Probe", "import Acme.Probe; void Main() { Probe.Ping(); }");
        File.WriteAllText(Path.Combine(fixture.Root, "game.gb"), "old-gb");

        var result = fixture.Run("--no-default-libraries");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("old-gb", File.ReadAllText(Path.Combine(fixture.Root, "game.gb")));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "game.nes")));
        Assert.Empty(Directory.EnumerateFiles(fixture.Root, "*.retrosharp-stage-*"));
    }

    [Fact]
    public void Local_source_and_plugin_from_different_packages_cannot_replace_a_restored_sdk()
    {
        using var fixture = new ExternalSdkFixture();
        fixture.WriteSdk("Acme.Probe", "Probe", "Ping", 0x00);
        fixture.WriteProject("sdkDependencies", "Acme.Probe", "import Acme.Probe; void Main() { Probe.Ping(); }");
        Assert.Equal(0, fixture.Run("--no-default-libraries").ExitCode);
        var localRoot = Path.Combine(fixture.Root, "other-product");
        var localLibrary = Path.Combine(localRoot, "retrosharp", "retrosharp-library.json");
        Directory.CreateDirectory(Path.GetDirectoryName(localLibrary)!);
        File.WriteAllText(Path.Combine(localRoot, "retrosharp-package.json"), "{ \"packageId\": \"Acme.Probe\", \"version\": \"1.0.0\" }");
        File.WriteAllText(localLibrary, "{ \"import\": \"Acme.Probe\", \"sources\": [\"api.rcs\"] }");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(localLibrary)!, "api.rcs"), "static class Probe { static inline void Ping() { } }");
        var restoredManifest = Path.Combine(fixture.Root, ".retrosharp", "packages", "acme.probe", "1.0.0", "retrosharp-package.json");

        var result = fixture.Run("--no-default-libraries", "--lib-path", localLibrary,
            "--sdk-plugin-path", restoredManifest, "--no-restore");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("different package manifests", result.Output, StringComparison.Ordinal);
        Assert.Contains(localRoot, result.Output, StringComparison.Ordinal);
        Assert.Contains(restoredManifest, result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_plugin_paths_report_both_origins_before_entry_point_execution()
    {
        using var fixture = new ExternalSdkFixture();
        fixture.WriteSdk("Acme.Probe", "Probe", "Ping", 0x00);
        fixture.WriteProject("sdkDependencies", "Acme.Probe", "void Main() { }");
        Assert.Equal(0, fixture.Run("--no-default-libraries", "--restore").ExitCode);
        File.Delete(fixture.Sentinel);
        var restoredManifest = Path.Combine(fixture.Root, ".retrosharp", "packages", "acme.probe", "1.0.0", "retrosharp-package.json");
        File.WriteAllText(fixture.Project, "{ \"target\": \"gb\", \"sources\": [\"main.rcs\"], \"output\": \"game.gb\" }");

        var result = fixture.Run("--no-default-libraries", "--sdk-plugin-path", restoredManifest,
            "--sdk-plugin-path", restoredManifest);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("supplied by both", result.Output, StringComparison.Ordinal);
        Assert.Contains(restoredManifest, result.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(fixture.Sentinel));
    }

    private static (int ExitCode, string Output) RunProcess(string workingDirectory, string program, params string[] args)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(program)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in args) process.StartInfo.ArgumentList.Add(arg);
        process.Start();
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    private static (int ExitCode, string Output) RunWithoutDotnet(string workingDirectory, string program, params string[] args)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo(program)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        process.StartInfo.Environment.Clear();
        process.StartInfo.Environment["PATH"] = Path.Combine(workingDirectory, "empty-path");
        process.StartInfo.Environment["HOME"] = workingDirectory;
        process.StartInfo.Environment["DOTNET_ROOT"] = Path.Combine(workingDirectory, "absent-dotnet-runtime");
        foreach (var arg in args) process.StartInfo.ArgumentList.Add(arg);
        process.Start();
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    private sealed class ExternalSdkFixture : IDisposable
    {
        internal ExternalSdkFixture()
        {
            Root = Path.Combine(Path.GetTempPath(), "retrosharp-unified-sdk", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(Path.Combine(Root, "feed"));
            Project = Path.Combine(Root, "retrosharp.json");
            Sentinel = Path.Combine(Root, "plugin-executed.txt");
            Checkout = TestRepository.Root();
        }

        internal string Root { get; }
        internal string Project { get; }
        internal string Sentinel { get; }
        internal string Checkout { get; }

        internal void WriteSdk(string id, string facade, string operation, byte opcode, bool includeNesHook = true,
            string? importPath = null, bool privateHelper = false)
        {
            var author = Path.Combine(Root, "author", id);
            Directory.CreateDirectory(author);
            var contract = typeof(ISdkPluginEntryPoint).Assembly.Location;
            var assemblyName = "ExternalPlugin_" + new string(id.Select(character =>
                char.IsAsciiLetterOrDigit(character) ? character : '_').ToArray());
            var intrinsicName = "acme_" + assemblyName.ToLowerInvariant() + "_" + operation.ToLowerInvariant();
            var sourceImport = importPath ?? id;
            var helperProject = Path.Combine(Root, "author", id + "-helper", "PrivateHelper.csproj");
            if (privateHelper)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(helperProject)!);
                File.WriteAllText(helperProject, """
                    <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><AssemblyName>Acme.PrivateHelper</AssemblyName></PropertyGroup></Project>
                    """);
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(helperProject)!, "PrivateHelper.cs"),
                    "public static class PrivateHelper { public static string Value => \"private\"; }");
            }
            File.WriteAllText(Path.Combine(author, "ExternalPlugin.csproj"), $$"""
                <Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable><AssemblyName>{{assemblyName}}</AssemblyName></PropertyGroup>
                  <ItemGroup><Reference Include="RetroSharp.Sdk.Plugin.Abstractions"><HintPath>{{contract}}</HintPath></Reference>
                  {{(privateHelper ? $"<ProjectReference Include=\"{helperProject}\" />" : "")}}</ItemGroup></Project>
                """);
            var nesOpcode = opcode == 0x00 ? (byte)0xEA : opcode; // 6502 NOP (0x00 is BRK)
            var nesHook = includeNesHook
                ? $$"""new SdkPluginTargetLoweringDescriptor("nes", "{{id}}.{{operation}}", context => context.Emitter.Emit({{nesOpcode}}))"""
                : string.Empty;
            File.WriteAllText(Path.Combine(author, "Entry.cs"), $$"""
                using RetroSharp.Sdk.Plugin;
                using System;
                using System.IO;
                public sealed class Entry : ISdkPluginEntryPoint
                {
                    public Entry() { File.AppendAllText("{{Sentinel}}", {{(privateHelper ? "PrivateHelper.Value" : "\"executed\"")}} + Environment.NewLine); }
                    public SdkPluginDescriptor CreateDescriptor() => new(
                        Id: "{{id}}", Version: "1.0.0", RequiredCompilerAbi: SdkPluginDescriptor.StaticCompilerAbi,
                        SourcePackage: new SdkPluginSourcePackageDescriptor("{{sourceImport}}", "[intrinsic(\"{{id}}.{{operation}}\")] extern void {{intrinsicName}}();"),
                        ResourceDeclarations: [],
                        Operations: [new SdkPluginOperationDescriptor("{{id}}.{{operation}}", SdkPluginReturnKind.Void, 0, SdkPluginOperationCallKind.Statement, [], [])],
                        Capabilities: [], Validators: [],
                        TargetLoweringHooks: [
                            new SdkPluginTargetLoweringDescriptor("gb", "{{id}}.{{operation}}", context => context.Emitter.Emit({{opcode}})),
                            {{nesHook}}],
                        Compatibility: SdkPluginCompatibilityDescriptor.Unspecified);
                }
                """);
            var built = RunProcess(author, "dotnet", "build", "ExternalPlugin.csproj", "-c", "Release", "--nologo");
            Assert.Equal(0, built.ExitCode);
            var dll = Path.Combine(author, "bin", "Release", "net10.0", assemblyName + ".dll");
            var nupkg = Path.Combine(Root, "feed", id + ".1.0.0.nupkg");
            using var archive = ZipFile.Open(nupkg, ZipArchiveMode.Create);
            Write(archive, id + ".nuspec", $$"""
                <?xml version="1.0"?><package><metadata><id>{{id}}</id><version>1.0.0</version><authors>test</authors><description>test</description></metadata></package>
                """);
            Write(archive, "retrosharp-package.json", JsonSerializer.Serialize(new
            {
                schemaVersion = 1, packageId = id, version = "1.0.0", kind = "sdk-plugin",
                libraryManifest = "retrosharp/retrosharp-library.json",
                plugin = new
                {
                    assembly = "plugin/net10.0/" + assemblyName + ".dll",
                    requiredContractVersion = SdkPluginPackage.HostContractVersion,
                    requiredCompilerAbi = SdkPluginDescriptor.StaticCompilerAbi,
                    targetFramework = "net10.0", entryPoint = "Entry",
                    dependencies = privateHelper ? new[] { "plugin/net10.0/Acme.PrivateHelper.dll" } : Array.Empty<string>(),
                },
            }));
            Write(archive, "retrosharp/retrosharp-library.json", JsonSerializer.Serialize(new
            {
                import = sourceImport, sources = new[] { "src/api.rcs" }, targets = new[] { "gb", "nes" },
            }));
            Write(archive, "retrosharp/src/api.rcs", $"static class {facade} {{ static inline void {operation}() {{ {intrinsicName}(); }} }}");
            archive.CreateEntryFromFile(dll, "plugin/net10.0/" + assemblyName + ".dll");
            if (privateHelper)
                archive.CreateEntryFromFile(Path.Combine(author, "bin", "Release", "net10.0", "Acme.PrivateHelper.dll"),
                    "plugin/net10.0/Acme.PrivateHelper.dll");
        }

        internal void AddUndeclaredDll(string id)
        {
            var path = Path.Combine(Root, "feed", id + ".1.0.0.nupkg");
            using var archive = ZipFile.Open(path, ZipArchiveMode.Update);
            var declared = archive.GetEntry("plugin/net10.0/Acme.PrivateHelper.dll")!;
            using var source = declared.Open();
            using var target = archive.CreateEntry("plugin/net10.0/Unlisted.dll").Open();
            source.CopyTo(target);
        }

        internal void RemovePrivateHelper(string id)
        {
            using var archive = ZipFile.Open(Path.Combine(Root, "feed", id + ".1.0.0.nupkg"), ZipArchiveMode.Update);
            archive.GetEntry("plugin/net10.0/Acme.PrivateHelper.dll")!.Delete();
        }

        internal void ReplacePrivateHelperWithNative(string id)
        {
            using var archive = ZipFile.Open(Path.Combine(Root, "feed", id + ".1.0.0.nupkg"), ZipArchiveMode.Update);
            archive.GetEntry("plugin/net10.0/Acme.PrivateHelper.dll")!.Delete();
            Write(archive, "plugin/net10.0/Acme.PrivateHelper.dll", "not managed");
        }

        internal void WriteSourcePackage(string id, params (string Id, string Version)[] dependencies)
        {
            using var archive = ZipFile.Open(Path.Combine(Root, "feed", id + ".1.0.0.nupkg"), ZipArchiveMode.Create);
            var dependencyXml = string.Concat(dependencies.Select(item => $"<dependency id=\"{item.Id}\" version=\"{item.Version}\" />"));
            Write(archive, id + ".nuspec", $"<package><metadata><id>{id}</id><version>1.0.0</version><authors>test</authors><description>test</description><dependencies>{dependencyXml}</dependencies></metadata></package>");
            Write(archive, "retrosharp-package.json", JsonSerializer.Serialize(new
            {
                schemaVersion = 1, packageId = id, version = "1.0.0", kind = "source-library",
                libraryManifest = "retrosharp/retrosharp-library.json",
            }));
            Write(archive, "retrosharp/retrosharp-library.json", JsonSerializer.Serialize(new { import = id, sources = new[] { "src/api.rcs" } }));
            Write(archive, "retrosharp/src/api.rcs", "struct Parent { }");
        }

        internal void RestrictSdkToGb(string id)
        {
            using var archive = ZipFile.Open(Path.Combine(Root, "feed", id + ".1.0.0.nupkg"), ZipArchiveMode.Update);
            archive.GetEntry("retrosharp/retrosharp-library.json")!.Delete();
            Write(archive, "retrosharp/retrosharp-library.json", JsonSerializer.Serialize(new
            {
                import = id, sources = new[] { "src/api.rcs" }, targets = new[] { "gb" },
            }));
        }

        internal void WriteProject(string dependencyField, string id, string source)
        {
            File.WriteAllText(Path.Combine(Root, "main.rcs"), source);
            File.WriteAllText(Project, $$"""
                { "targets": ["gb", "nes"], "sources": ["main.rcs"],
                  "outputs": { "gb": "game.gb", "nes": "game.nes" },
                  "packageSources": ["feed"], "{{dependencyField}}": { "{{id}}": "1.0.0" } }
                """);
        }

        internal (int ExitCode, string Output) Run(params string[] flags)
        {
            var cli = Path.Combine(Checkout, "src", "RetroSharp.Cli", "bin", TestConfiguration(), "net10.0", "RetroSharp.Cli.dll");
            return RunProcess(Root, "dotnet", [cli, .. flags, Project]);
        }

        // The CLI is built with the configuration that built these tests: bin/<configuration>/<framework>/.
        private static string TestConfiguration() =>
            new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Parent!.Name;

        private static void Write(ZipArchive archive, string path, string text)
        {
            using var writer = new StreamWriter(archive.CreateEntry(path).Open());
            writer.Write(text);
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
