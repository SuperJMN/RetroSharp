namespace RetroSharp.Cli.Tests;

/// <summary>
/// Stages a complete copy of compiler sources and bundled SDK assets in an isolated temporary directory,
/// preventing dotnet build or publish commands from writing bin/obj artifacts to the active repository checkout.
/// </summary>
internal sealed class IsolatedCliWorkspace : IDisposable
{
    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, string> InputHashes = new(StringComparer.Ordinal);
    private static IReadOnlyList<string> ProjectNames => CompilerProjectGraph.Bundled;

    public static string GetOrPublishBundledShared(string checkoutRoot)
    {
        lock (CacheLock)
        {
            if (!InputHashes.TryGetValue(checkoutRoot, out var hash))
            {
                hash = ComputeBundledInputHash(checkoutRoot);
                InputHashes.Add(checkoutRoot, hash);
            }
            var cacheDir = Path.Combine(Path.GetTempPath(), "retrosharp-bundled-cache", hash, "publish");
            var expectedSdkSource = Path.Combine(checkoutRoot, "sdk", "RetroSharp.Portable2D");
            if (IsValidBundledPublishedDirectory(cacheDir, expectedSdkSource))
            {
                return cacheDir;
            }

            using var producer = TestArtifactCache.AcquireProducerLock(cacheDir);
            if (IsValidBundledPublishedDirectory(cacheDir, expectedSdkSource))
            {
                return cacheDir;
            }

            // The checkout may change while it is copied, so the artifacts are filed under the hash of the copy they
            // are built from, never under the hash read from the checkout before copying.
            using var workspace = new IsolatedCliWorkspace(checkoutRoot);
            hash = ComputeBundledInputHash(workspace.Root);
            InputHashes[checkoutRoot] = hash;
            cacheDir = Path.Combine(Path.GetTempPath(), "retrosharp-bundled-cache", hash, "publish");
            expectedSdkSource = Path.Combine(workspace.Root, "sdk", "RetroSharp.Portable2D");
            if (IsValidBundledPublishedDirectory(cacheDir, expectedSdkSource))
            {
                return cacheDir;
            }

            var parent = Path.GetDirectoryName(cacheDir)!;
            Directory.CreateDirectory(parent);
            var stagingDir = Path.Combine(parent, "staging-" + Guid.NewGuid().ToString("N"));
            try
            {
                var publishResult = FrozenSdkConsumerFixture.RunProcess(
                    workspace.Root,
                    "dotnet",
                    "publish",
                    workspace.CliProject,
                    "-c", "Release",
                    "--output", stagingDir,
                    "--nologo");

                if (publishResult.ExitCode != 0)
                {
                    throw new InvalidOperationException($"Bundled publish failed:{Environment.NewLine}{publishResult.CombinedOutput}");
                }

                FrozenSdkConsumerFixture.RequireBundledArtifactInventory(
                    stagingDir, Path.Combine(workspace.Root, "sdk", "RetroSharp.Portable2D"));

                TestArtifactCache.PublishDirectory(
                    stagingDir,
                    cacheDir,
                    directory => IsValidBundledPublishedDirectory(directory, expectedSdkSource));

                return cacheDir;
            }
            finally
            {
                if (Directory.Exists(stagingDir))
                {
                    try { Directory.Delete(stagingDir, recursive: true); } catch { }
                }
            }
        }
    }

    private static bool IsValidBundledPublishedDirectory(string directory, string expectedSdkSource)
    {
        if (!Directory.Exists(directory))
        {
            return false;
        }

        try
        {
            FrozenSdkConsumerFixture.RequireBundledArtifactInventory(directory, expectedSdkSource);
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static string ComputeBundledInputHash(string checkoutRoot)
    {
        var filesToHash = new List<string>();
        foreach (var project in ProjectNames)
        {
            var projectDir = Path.Combine(checkoutRoot, "src", project);
            filesToHash.AddRange(TestArtifactCache.EnumerateSourceFiles(projectDir));
        }

        var sdkDir = Path.Combine(checkoutRoot, "sdk", "RetroSharp.Portable2D");
        filesToHash.AddRange(TestArtifactCache.EnumerateSourceFiles(sdkDir));
        var templatesDir = Path.Combine(checkoutRoot, "templates", "RetroSharp.Templates", "content");
        foreach (var name in new[] { "platformer", "basic", "minimal" })
            filesToHash.AddRange(TestArtifactCache.EnumerateSourceFiles(Path.Combine(templatesDir, name)));

        foreach (var extra in new[] { "src/Directory.Packages.props", "Directory.Build.targets", "NuGet.Config" })
        {
            var full = Path.Combine(checkoutRoot, extra);
            if (File.Exists(full)) filesToHash.Add(full);
        }

        filesToHash.AddRange(CompilerOnlyBuildFixture.CliEmbeddedFiles(checkoutRoot).Select(relative => Path.Combine(checkoutRoot, relative)));
        return TestArtifactCache.ComputeInputHash(checkoutRoot, filesToHash, "bundled-input-v3");
    }

    public IsolatedCliWorkspace(string checkoutRoot)
    {
        CheckoutRoot = checkoutRoot;
        Root = Path.Combine(Path.GetTempPath(), "retrosharp-isolated-workspace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        try
        {
            foreach (var project in ProjectNames)
            {
                CopySources(
                    Path.Combine(checkoutRoot, "src", project),
                    Path.Combine(Root, "src", project));
            }

            File.Copy(Path.Combine(checkoutRoot, "src", "Directory.Packages.props"),
                Path.Combine(Root, "src", "Directory.Packages.props"));

            var targets = Path.Combine(checkoutRoot, "Directory.Build.targets");
            if (File.Exists(targets))
            {
                File.Copy(targets, Path.Combine(Root, "Directory.Build.targets"));
            }

            CompilerOnlyBuildFixture.CopyCliEmbeddedFiles(checkoutRoot, Root);

            var nugetConfig = Path.Combine(checkoutRoot, "NuGet.Config");
            if (File.Exists(nugetConfig))
            {
                File.Copy(nugetConfig, Path.Combine(Root, "NuGet.Config"));
            }

            CopySources(
                Path.Combine(checkoutRoot, "sdk", "RetroSharp.Portable2D"),
                Path.Combine(Root, "sdk", "RetroSharp.Portable2D"));
            foreach (var name in new[] { "platformer", "basic", "minimal" })
                CopySources(
                    Path.Combine(checkoutRoot, "templates", "RetroSharp.Templates", "content", name),
                    Path.Combine(Root, "templates", "RetroSharp.Templates", "content", name));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public string CheckoutRoot { get; }
    public string Root { get; }
    public string CliProject => Path.Combine(Root, "src", "RetroSharp.Cli", "RetroSharp.Cli.csproj");

    public void Dispose()
    {
        if (Directory.Exists(Root))
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch
            {
                // Best-effort cleanup
            }
        }
    }

    private static void CopySources(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            var name = Path.GetFileName(directory);
            if (name is not ("bin" or "obj"))
            {
                CopySources(directory, Path.Combine(destination, name));
            }
        }
    }
}
