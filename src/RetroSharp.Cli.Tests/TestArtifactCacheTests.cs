namespace RetroSharp.Cli.Tests;

using Xunit;

public sealed class TestArtifactCacheTests
{
    [Fact]
    public void Equal_inputs_in_distinct_worktrees_share_cache_keys_despite_different_timestamps()
    {
        using var first = new TemporaryDirectory();
        using var second = new TemporaryDirectory();
        var firstSource = WriteCompilerSource(first.Path, "internal static class Probe { internal const int Value = 1; }");
        var secondSource = WriteCompilerSource(second.Path, "internal static class Probe { internal const int Value = 1; }");
        File.SetLastWriteTimeUtc(firstSource, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(secondSource, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal(
            CompilerOnlyBuildFixture.ComputeCompilerInputHash(first.Path),
            CompilerOnlyBuildFixture.ComputeCompilerInputHash(second.Path));
        Assert.Equal(
            IsolatedCliWorkspace.ComputeBundledInputHash(first.Path),
            IsolatedCliWorkspace.ComputeBundledInputHash(second.Path));
    }

    [Fact]
    public void Cache_keys_change_with_file_content_when_length_and_timestamp_are_preserved()
    {
        using var workspace = new TemporaryDirectory();
        var source = WriteCompilerSource(workspace.Path, "internal static class Probe { internal const int Value = 1; }");
        var timestamp = new DateTime(2026, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(source, timestamp);
        var compilerBefore = CompilerOnlyBuildFixture.ComputeCompilerInputHash(workspace.Path);
        var bundledBefore = IsolatedCliWorkspace.ComputeBundledInputHash(workspace.Path);

        File.WriteAllText(source, "internal static class Probe { internal const int Value = 2; }");
        File.SetLastWriteTimeUtc(source, timestamp);

        Assert.NotEqual(compilerBefore, CompilerOnlyBuildFixture.ComputeCompilerInputHash(workspace.Path));
        Assert.NotEqual(bundledBefore, IsolatedCliWorkspace.ComputeBundledInputHash(workspace.Path));
    }

    [Fact]
    public void Publishing_replaces_an_existing_invalid_cache_entry()
    {
        using var workspace = new TemporaryDirectory();
        var source = Path.Combine(workspace.Path, "source");
        var cache = Path.Combine(workspace.Path, "cache", "publish");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(cache);
        File.WriteAllText(Path.Combine(source, "artifact.txt"), "current");
        File.WriteAllText(Path.Combine(cache, "artifact.txt"), "stale");
        File.WriteAllText(Path.Combine(cache, "unexpected.txt"), "corrupt");

        TestArtifactCache.PublishDirectory(source, cache, IsCurrentArtifact);

        Assert.True(IsCurrentArtifact(cache));
        Assert.False(File.Exists(Path.Combine(cache, "unexpected.txt")));
    }

    [Fact]
    public void A_compiler_build_is_keyed_by_the_sources_it_copied_even_when_the_checkout_changes_afterwards()
    {
        using var checkout = new TemporaryDirectory();
        foreach (var project in CompilerOnlyBuildFixture.ProjectNames)
        {
            Directory.CreateDirectory(Path.Combine(checkout.Path, "src", project));
        }

        File.WriteAllText(Path.Combine(checkout.Path, "src", "Directory.Packages.props"), "<Project />");
        var source = WriteCompilerSource(checkout.Path, "internal static class Probe { internal const int Value = 1; }");
        var copiedHash = CompilerOnlyBuildFixture.ComputeCompilerInputHash(checkout.Path);
        using var build = new CompilerOnlyBuildFixture(checkout.Path);

        File.WriteAllText(source, "internal static class Probe { internal const int Value = 2; }");

        Assert.Equal(copiedHash, build.StagedInputHash);
        Assert.NotEqual(copiedHash, CompilerOnlyBuildFixture.ComputeCompilerInputHash(checkout.Path));
    }

    [Fact]
    public void A_file_the_cli_project_embeds_is_staged_and_keys_the_compiler_build()
    {
        using var checkout = new TemporaryDirectory();
        foreach (var project in CompilerOnlyBuildFixture.ProjectNames)
        {
            Directory.CreateDirectory(Path.Combine(checkout.Path, "src", project));
        }

        File.WriteAllText(Path.Combine(checkout.Path, "src", "Directory.Packages.props"), "<Project />");
        File.WriteAllText(
            Path.Combine(checkout.Path, "src", "RetroSharp.Cli", "RetroSharp.Cli.csproj"),
            "<Project><ItemGroup><EmbeddedResource Include=\"..\\..\\docs\\Guide.md\" /></ItemGroup></Project>");
        Directory.CreateDirectory(Path.Combine(checkout.Path, "docs"));
        var doc = Path.Combine(checkout.Path, "docs", "Guide.md");
        File.WriteAllText(doc, "one");
        var before = CompilerOnlyBuildFixture.ComputeCompilerInputHash(checkout.Path);

        using var build = new CompilerOnlyBuildFixture(checkout.Path);
        File.WriteAllText(doc, "two");

        Assert.Equal("one", File.ReadAllText(Path.Combine(build.Root, "docs", "Guide.md")));
        Assert.NotEqual(before, CompilerOnlyBuildFixture.ComputeCompilerInputHash(checkout.Path));
    }

    [Fact]
    public void Frozen_plugin_compilation_uses_the_net10_reference_pack()
    {
        var paths = FrozenSdkConsumerFixture.FrameworkReferencePaths;

        Assert.NotEmpty(paths);
        Assert.All(paths, path =>
        {
            Assert.Contains(
                $"{Path.DirectorySeparatorChar}packs{Path.DirectorySeparatorChar}Microsoft.NETCore.App.Ref{Path.DirectorySeparatorChar}",
                path,
                StringComparison.Ordinal);
            Assert.Contains(
                $"{Path.DirectorySeparatorChar}ref{Path.DirectorySeparatorChar}net10.0{Path.DirectorySeparatorChar}",
                path,
                StringComparison.Ordinal);
        });
    }

    private static string WriteCompilerSource(string root, string content)
    {
        var projectDirectory = Path.Combine(root, "src", "RetroSharp.Cli");
        Directory.CreateDirectory(projectDirectory);
        var source = Path.Combine(projectDirectory, "Probe.cs");
        File.WriteAllText(source, content);
        return source;
    }

    private static bool IsCurrentArtifact(string directory)
    {
        var files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).ToArray();
        return files.Length == 1 &&
               string.Equals(Path.GetFileName(files[0]), "artifact.txt", StringComparison.Ordinal) &&
               string.Equals(File.ReadAllText(files[0]), "current", StringComparison.Ordinal);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "retrosharp-test-artifact-cache-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
