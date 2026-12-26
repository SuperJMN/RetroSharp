namespace RetroSharp.Cli.Tests;

using System.Text.Json;
using RetroSharp.TestFixtures;
using Xunit;

[LongRunning]
public sealed class CompilerOnlyCliBuildAcceptanceTests
{
    [Fact]
    public void Evaluated_build_graph_in_compiler_only_mode_has_no_concrete_sdk_project_reference_or_content_dependency()
    {
        var checkoutRoot = TestRepository.Root();
        using var workspace = new IsolatedCliWorkspace(checkoutRoot);
        var cliProject = workspace.CliProject;

        // 1. Evaluate with RetroSharpCompilerOnly=true
        var compilerOnlyResult = FrozenSdkConsumerFixture.RunProcess(
            workspace.Root,
            "dotnet",
            "msbuild",
            cliProject,
            "-p:RetroSharpCompilerOnly=true",
            "-nologo",
            "-getItem:ProjectReference",
            "-getItem:Content");

        Assert.Equal(0, compilerOnlyResult.ExitCode);
        using var compilerOnlyDoc = JsonDocument.Parse(compilerOnlyResult.StandardOutput);
        var compilerOnlyItems = compilerOnlyDoc.RootElement.GetProperty("Items");

        var compilerOnlyProjectRefs = compilerOnlyItems.GetProperty("ProjectReference").EnumerateArray()
            .Select(item => item.GetProperty("Identity").GetString()!)
            .ToArray();

        var compilerOnlyContent = compilerOnlyItems.GetProperty("Content").EnumerateArray()
            .Select(item => item.GetProperty("Identity").GetString()!)
            .ToArray();

        Assert.DoesNotContain(compilerOnlyProjectRefs, refPath => refPath.Contains("RetroSharp.Sdk.Plugins.", StringComparison.Ordinal));
        Assert.Contains(compilerOnlyProjectRefs, refPath => refPath.Contains("RetroSharp.Sdk.Plugin.Abstractions", StringComparison.Ordinal));
        Assert.Contains(compilerOnlyProjectRefs, refPath => refPath.Contains("RetroSharp.Sdk.CompilerModel", StringComparison.Ordinal));

        Assert.DoesNotContain(compilerOnlyContent, content => content.Contains("sdk", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(compilerOnlyContent, content => content.Contains("Portable2D", StringComparison.OrdinalIgnoreCase));

        // 2. Evaluate default bundled mode (RetroSharpCompilerOnly not set)
        var bundledResult = FrozenSdkConsumerFixture.RunProcess(
            workspace.Root,
            "dotnet",
            "msbuild",
            cliProject,
            "-nologo",
            "-getItem:ProjectReference",
            "-getItem:Content");

        Assert.Equal(0, bundledResult.ExitCode);
        using var bundledDoc = JsonDocument.Parse(bundledResult.StandardOutput);
        var bundledItems = bundledDoc.RootElement.GetProperty("Items");

        var bundledProjectRefs = bundledItems.GetProperty("ProjectReference").EnumerateArray().ToArray();
        var bundledPortable2DRef = Assert.Single(
            bundledProjectRefs,
            item => item.GetProperty("Identity").GetString()!.Contains("RetroSharp.Sdk.Plugins.Portable2D", StringComparison.Ordinal));
        Assert.Equal("false", bundledPortable2DRef.GetProperty("ReferenceOutputAssembly").GetString());

        var bundledContent = bundledItems.GetProperty("Content").EnumerateArray()
            .Select(item => item.GetProperty("Identity").GetString()!)
            .ToArray();

        Assert.Contains(bundledContent, content => content.Contains("RetroSharp.Portable2D", StringComparison.Ordinal));
        Assert.Contains(bundledContent, content => content.Contains("RetroSharp.Sdk.Plugins.Portable2D.dll", StringComparison.Ordinal));
    }

    [Fact]
    public void Staged_input_without_concrete_sdk_projects_or_sources_fails_normal_build_as_negative_control()
    {
        var checkoutRoot = TestRepository.Root();
        using var build = new CompilerOnlyBuildFixture(checkoutRoot);
        var result = FrozenSdkConsumerFixture.RunProcess(
            build.Root,
            "dotnet",
            "build",
            build.CliProject,
            "--no-dependencies",
            "--nologo");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("RetroSharp.Sdk.Plugins.Portable2D", result.CombinedOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void Staged_input_without_concrete_sdk_projects_or_sources_builds_and_publishes_in_compiler_only_mode()
    {
        var checkoutRoot = TestRepository.Root();
        using var build = new CompilerOnlyBuildFixture(checkoutRoot);
        Assert.False(Directory.Exists(Path.Combine(build.Root, "sdk")));
        Assert.DoesNotContain(Directory.EnumerateDirectories(Path.Combine(build.Root, "src")),
            path => Path.GetFileName(path).StartsWith("RetroSharp.Sdk.Plugins.", StringComparison.Ordinal));
        Assert.Empty(Directory.EnumerateDirectories(build.Root, "bin", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateDirectories(build.Root, "obj", SearchOption.AllDirectories));

        var buildOutput = build.Build();
        AssertInventoryRejectsCorruption(buildOutput);
        build.Publish();
    }

    [Fact]
    public void Bundled_publish_preserves_default_and_opt_out_on_every_target()
    {
        var checkoutRoot = TestRepository.Root();
        var sharedBundled = IsolatedCliWorkspace.GetOrPublishBundledShared(checkoutRoot);
        using var temp = new TemporaryDirectory();
        var publishOutput = Path.Combine(temp.Path, "published");
        CompilerOnlyBuildFixture.CopyDirectory(sharedBundled, publishOutput);

        FrozenSdkConsumerFixture.RequireBundledArtifactInventory(
            publishOutput, Path.Combine(checkoutRoot, "sdk", "RetroSharp.Portable2D"));

        var cli = Path.Combine(publishOutput, "RetroSharp.Cli.dll");
        var source = Path.Combine(temp.Path, "sdk.rcs");
        var languageSource = Path.Combine(temp.Path, "language.rcs");
        File.WriteAllText(source, "import RetroSharp.Portable2D; void Main() { Video.Init(); Input.Poll(); }");
        File.WriteAllText(languageSource, "void Main() { }");
        foreach (var target in SupportedTargets.Ids)
        {
            var output = Path.Combine(temp.Path, "bundled." + target);
            var bundled = FrozenSdkConsumerFixture.RunProcess(
                temp.Path, "dotnet", cli, "--target", target, "--out", output, source);
            if (target == SupportedTargets.MegaDrive.Id)
            {
                Assert.Equal(1, bundled.ExitCode);
                Assert.Contains("RS3402", bundled.CombinedOutput);
                Assert.False(File.Exists(output));
            }
            else
            {
                Assert.True(bundled.ExitCode == 0, bundled.CombinedOutput);
                Assert.True(File.Exists(output));
            }

            var optedOutOutput = Path.Combine(temp.Path, "opted-out." + target);
            var optedOut = FrozenSdkConsumerFixture.RunProcess(
                temp.Path, "dotnet", cli, "--target", target, "--no-default-libraries",
                "--out", optedOutOutput, source);
            Assert.Equal(1, optedOut.ExitCode);
            Assert.Contains("Unknown import 'RetroSharp.Portable2D'", optedOut.CombinedOutput, StringComparison.Ordinal);
            Assert.False(File.Exists(optedOutOutput));

            var language = FrozenSdkConsumerFixture.RunProcess(
                temp.Path, "dotnet", cli, "--target", target, "--no-default-libraries",
                "--out", optedOutOutput, languageSource);
            Assert.True(language.ExitCode == 0, language.CombinedOutput);
            Assert.True(File.Exists(optedOutOutput));
        }
    }

    [Fact]
    public void Separate_output_directories_prevent_stale_artifact_reuse_between_modes()
    {
        var checkoutRoot = TestRepository.Root();
        using var workspace = new IsolatedCliWorkspace(checkoutRoot);
        var cliProject = workspace.CliProject;

        // Ensure bundled build is present
        var bundledBuild = FrozenSdkConsumerFixture.RunProcess(
            workspace.Root,
            "dotnet",
            "build",
            cliProject,
            "-c", "Debug",
            "--nologo");
        Assert.True(bundledBuild.ExitCode == 0, bundledBuild.CombinedOutput);

        // Ensure compiler-only build is present
        var compilerOnlyBuild = FrozenSdkConsumerFixture.RunProcess(
            workspace.Root,
            "dotnet",
            "build",
            cliProject,
            "-c", "Debug",
            "-p:RetroSharpCompilerOnly=true",
            "--no-restore",
            "--nologo");
        Assert.True(compilerOnlyBuild.ExitCode == 0, compilerOnlyBuild.CombinedOutput);

        var bundledAgain = FrozenSdkConsumerFixture.RunProcess(
            workspace.Root, "dotnet", "build", cliProject, "-c", "Debug", "--no-restore", "--nologo");
        Assert.True(bundledAgain.ExitCode == 0, bundledAgain.CombinedOutput);

        var bundledOutput = Path.Combine(workspace.Root, "src", "RetroSharp.Cli", "bin", "Debug", "net10.0");
        var compilerOnlyOutput = Path.Combine(workspace.Root, "src", "RetroSharp.Cli", "bin", "compiler-only", "Debug", "net10.0");

        Assert.True(Directory.Exists(Path.Combine(bundledOutput, "sdk")), "Bundled output must have sdk directory.");
        Assert.True(File.Exists(Path.Combine(bundledOutput, "sdk", "plugins", "RetroSharp.Sdk.Plugins.Portable2D.dll")),
            "Bundled output must have bundled Portable2D plugin DLL.");

        FrozenSdkConsumerFixture.RequireCompilerOnlyArtifactInventory(compilerOnlyOutput);
        FrozenSdkConsumerFixture.RequireBundledArtifactInventory(
            bundledOutput, Path.Combine(workspace.Root, "sdk", "RetroSharp.Portable2D"));

        using var executionWorkspace = new TemporaryDirectory();
        var sourceFile = Path.Combine(executionWorkspace.Path, "main.rcs");
        File.WriteAllText(
            sourceFile,
            """
            import RetroSharp.Portable2D;
            void Main()
            {
                Video.Init();
            }
            """);

        // Invoking compiler-only output without --no-default-libraries fails because bundled SDK is absent
        var compilerOnlyCliDll = Path.Combine(compilerOnlyOutput, "RetroSharp.Cli.dll");
        var compilerOnlyRun = FrozenSdkConsumerFixture.RunProcess(
            executionWorkspace.Path,
            "dotnet",
            compilerOnlyCliDll,
            "--target", "gb",
            "--out", Path.Combine(executionWorkspace.Path, "out.gb"),
            sourceFile);

        Assert.Equal(1, compilerOnlyRun.ExitCode);
        Assert.Contains("The CLI bundled Portable2D SDK plugin was not found", compilerOnlyRun.CombinedOutput, StringComparison.Ordinal);

        // Invoking bundled output without --no-default-libraries succeeds with its bundled SDK
        var bundledCliDll = Path.Combine(bundledOutput, "RetroSharp.Cli.dll");
        var bundledRun = FrozenSdkConsumerFixture.RunProcess(
            executionWorkspace.Path,
            "dotnet",
            bundledCliDll,
            "--target", "gb",
            "--out", Path.Combine(executionWorkspace.Path, "bundled.gb"),
            sourceFile);

        Assert.True(bundledRun.ExitCode == 0, bundledRun.CombinedOutput);
        Assert.True(File.Exists(Path.Combine(executionWorkspace.Path, "bundled.gb")));
    }

    private static void AssertInventoryRejectsCorruption(string validOutput)
    {
        string[] requiredFiles =
        [
            "RetroSharp.Core.dll",
            "RetroSharp.Cli.runtimeconfig.json",
            "RetroSharp.Cli.deps.json",
            "RetroSharp.Cli.pdb",
            OperatingSystem.IsWindows() ? "RetroSharp.Cli.exe" : "RetroSharp.Cli",
        ];
        foreach (var missing in requiredFiles)
        {
            using var corrupt = new TemporaryDirectory();
            CopyArtifact(validOutput, corrupt.Path);
            File.Delete(Path.Combine(corrupt.Path, missing));
            var exception = Assert.Throws<InvalidOperationException>(() =>
                FrozenSdkConsumerFixture.RequireCompilerOnlyArtifactInventory(corrupt.Path));
            Assert.Contains($"Missing: [{missing}]", exception.Message, StringComparison.Ordinal);
        }

        foreach (var extra in new[] { "unexpected.json", "nested/RetroSharp.Core.dll", "sdk/data.json" })
        {
            using var corrupt = new TemporaryDirectory();
            CopyArtifact(validOutput, corrupt.Path);
            var path = Path.Combine(corrupt.Path, extra);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(Path.Combine(validOutput, "RetroSharp.Core.dll"), path);
            var exception = Assert.Throws<InvalidOperationException>(() =>
                FrozenSdkConsumerFixture.RequireCompilerOnlyArtifactInventory(corrupt.Path));
            Assert.Contains($"Unexpected: [{extra}]", exception.Message, StringComparison.Ordinal);
        }

        using var emptySdk = new TemporaryDirectory();
        CopyArtifact(validOutput, emptySdk.Path);
        Directory.CreateDirectory(Path.Combine(emptySdk.Path, "sdk"));
        Assert.Throws<InvalidOperationException>(() =>
            FrozenSdkConsumerFixture.RequireCompilerOnlyArtifactInventory(emptySdk.Path));

        using var incomplete = new TemporaryDirectory();
        foreach (var name in new[] { "RetroSharp.Cli.dll", "RetroSharp.Sdk.Plugin.Abstractions.dll" })
        {
            File.Copy(Path.Combine(validOutput, name), Path.Combine(incomplete.Path, name));
        }
        Assert.Throws<InvalidOperationException>(() =>
            FrozenSdkConsumerFixture.RequireCompilerOnlyArtifactInventory(incomplete.Path));
    }

    private static void CopyArtifact(string source, string destination)
    {
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "retrosharp-compiler-only-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                try
                {
                    Directory.Delete(Path, recursive: true);
                }
                catch
                {
                    // Best effort cleanup
                }
            }
        }
    }
}
