namespace RetroSharp.Cli.Tests;

using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

/// <summary>
/// Stages current compiler sources without SDK projects, SDK content, or cached build outputs.
/// Linked into target tests so they can observe cartridges from this same isolated publish.
/// </summary>
internal sealed class CompilerOnlyBuildFixture : IDisposable
{
    private static readonly object CacheLock = new();
    private static readonly ConcurrentDictionary<string, string> InputHashes = new(StringComparer.Ordinal);
    private readonly Lazy<string> stagedInputHash;

    internal static IReadOnlyList<string> ProjectNames => CompilerProjectGraph.CompilerOnly;

    public CompilerOnlyBuildFixture(string checkoutRoot)
    {
        CheckoutRoot = checkoutRoot;
        Root = Path.Combine(Path.GetTempPath(), "retrosharp-compiler-only-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        try
        {
            StageCompilerSources(checkoutRoot, Root);
        }
        catch
        {
            Dispose();
            throw;
        }

        stagedInputHash = new Lazy<string>(() => ComputeCompilerInputHash(Root));
    }

    /// <summary>
    /// Copies, with the checkout's layout, every source a compiler-only build reads: the compiler's projects without
    /// build outputs and the repository files they import.
    /// </summary>
    internal static void StageCompilerSources(string checkoutRoot, string destinationRoot)
    {
        foreach (var project in ProjectNames)
        {
            CopySources(
                Path.Combine(checkoutRoot, "src", project),
                Path.Combine(destinationRoot, "src", project));
        }

        File.Copy(Path.Combine(checkoutRoot, "src", "Directory.Packages.props"),
            Path.Combine(destinationRoot, "src", "Directory.Packages.props"));

        CopyOptionalFile(checkoutRoot, destinationRoot, "Directory.Build.targets");
        CopyOptionalFile(checkoutRoot, destinationRoot, "NuGet.Config");
        CopyCliEmbeddedFiles(checkoutRoot, destinationRoot);
    }

    /// <summary>
    /// The repository files, outside <c>src/</c>, that the CLI project embeds (the guide's docs and samples), as paths
    /// relative to the checkout. Read from the project itself so the staged copy and the cache keys follow it.
    /// </summary>
    internal static IReadOnlyList<string> CliEmbeddedFiles(string checkoutRoot)
    {
        var project = Path.Combine(checkoutRoot, "src", "RetroSharp.Cli", "RetroSharp.Cli.csproj");
        if (!File.Exists(project))
        {
            return [];
        }

        var projectDir = Path.GetDirectoryName(project)!;
        return System.Xml.Linq.XDocument.Load(project)
            .Descendants("EmbeddedResource")
            .Select(item => (string?)item.Attribute("Include"))
            .OfType<string>()
            .Select(include => Path.GetRelativePath(
                checkoutRoot,
                Path.GetFullPath(Path.Combine(projectDir, include.Replace('\\', '/')))))
            .Where(relative => !relative.StartsWith("src" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .ToList();
    }

    internal static void CopyCliEmbeddedFiles(string checkoutRoot, string destinationRoot)
    {
        foreach (var relative in CliEmbeddedFiles(checkoutRoot))
        {
            var target = Path.Combine(destinationRoot, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(checkoutRoot, relative), target, overwrite: true);
        }
    }

    /// <summary>The cache key of the staged copy: the sources this fixture builds, whatever the checkout holds now.</summary>
    internal string StagedInputHash => stagedInputHash.Value;

    public string CheckoutRoot { get; }
    public string Root { get; }
    public string CliProject => Path.Combine(Root, "src", "RetroSharp.Cli", "RetroSharp.Cli.csproj");

    public string Build()
    {
        var output = Path.Combine(Root, "src", "RetroSharp.Cli", "bin", "compiler-only", "Debug", "net10.0");
        var cacheDir = BuildCacheDirectory(StagedInputHash);
        if (IsValidPublishedDirectory(cacheDir))
        {
            Directory.CreateDirectory(output);
            CopyDirectory(cacheDir, output);
            FrozenSdkConsumerFixture.RequireCompilerOnlyArtifactInventory(output);
            FrozenSdkConsumerFixture.RequireNoConcretePluginReferences(output);
            return output;
        }

        var built = CompileDirect("build", "Debug");
        try
        {
            PopulateCache(built, cacheDir);
        }
        catch
        {
            // Ignore cache write errors
        }

        return built;
    }

    public string Publish()
    {
        var output = Path.Combine(Root, "src", "RetroSharp.Cli", "bin", "compiler-only", "Release", "net10.0", "publish");
        var cacheDir = PublishCacheDirectory(StagedInputHash);
        if (IsValidPublishedDirectory(cacheDir))
        {
            Directory.CreateDirectory(output);
            CopyDirectory(cacheDir, output);
            FrozenSdkConsumerFixture.RequireCompilerOnlyArtifactInventory(output);
            FrozenSdkConsumerFixture.RequireNoConcretePluginReferences(output);
            return output;
        }

        var published = CompileDirect("publish", "Release");
        try
        {
            PopulateCache(published, cacheDir);
        }
        catch
        {
            // Ignore cache write errors
        }

        return published;
    }

    public static string GetOrPublishShared(string checkoutRoot)
    {
        lock (CacheLock)
        {
            var cacheDir = PublishCacheDirectory(InputHashes.GetOrAdd(checkoutRoot, ComputeCompilerInputHash));
            if (IsValidPublishedDirectory(cacheDir))
            {
                return cacheDir;
            }

            using var producer = TestArtifactCache.AcquireProducerLock(cacheDir);
            if (IsValidPublishedDirectory(cacheDir))
            {
                return cacheDir;
            }

            // The checkout may change while it is copied, so the artifacts are filed under the hash of the copy they
            // are built from, never under the hash read from the checkout before copying.
            using var build = new CompilerOnlyBuildFixture(checkoutRoot);
            var stagedCacheDir = PublishCacheDirectory(build.StagedInputHash);
            InputHashes[checkoutRoot] = build.StagedInputHash;
            if (IsValidPublishedDirectory(stagedCacheDir))
            {
                return stagedCacheDir;
            }

            var published = build.CompileDirect("publish", "Release");
            PopulateCache(published, stagedCacheDir);
            return stagedCacheDir;
        }
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);

    private string CompileDirect(string command, string configuration)
    {
        var result = FrozenSdkConsumerFixture.RunProcess(
            Root, "dotnet", command, CliProject, "-c", configuration,
            "-p:RetroSharpCompilerOnly=true", "--nologo");
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"Isolated compiler {command} failed:{Environment.NewLine}{result.CombinedOutput}");
        }

        var output = Path.Combine(Root, "src", "RetroSharp.Cli", "bin", "compiler-only", configuration, "net10.0");
        if (command == "publish")
        {
            output = Path.Combine(output, "publish");
        }

        FrozenSdkConsumerFixture.RequireCompilerOnlyArtifactInventory(output);
        FrozenSdkConsumerFixture.RequireNoConcretePluginReferences(output);
        return output;
    }

    private static bool IsValidPublishedDirectory(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return false;
        }

        try
        {
            FrozenSdkConsumerFixture.RequireCompilerOnlyArtifactInventory(directory);
            FrozenSdkConsumerFixture.RequireNoConcretePluginReferences(directory);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string PublishCacheDirectory(string inputHash) =>
        Path.Combine(Path.GetTempPath(), "retrosharp-compiler-cache", inputHash, "publish");

    private static string BuildCacheDirectory(string inputHash) =>
        Path.Combine(Path.GetTempPath(), "retrosharp-compiler-cache", inputHash, "build-debug");

    private static void PopulateCache(string sourceDir, string cacheDir)
    {
        TestArtifactCache.PublishDirectory(sourceDir, cacheDir, IsValidPublishedDirectory);
    }

    internal static string ComputeCompilerInputHash(string checkoutRoot)
    {
        var filesToHash = new List<string>();
        foreach (var project in ProjectNames)
        {
            var projectDir = Path.Combine(checkoutRoot, "src", project);
            filesToHash.AddRange(TestArtifactCache.EnumerateSourceFiles(projectDir));
        }

        foreach (var extra in new[]
                 {
                     "src/Directory.Packages.props",
                     "Directory.Build.targets",
                     "NuGet.Config",
                 })
        {
            var full = Path.Combine(checkoutRoot, extra);
            if (File.Exists(full)) filesToHash.Add(full);
        }

        filesToHash.AddRange(CliEmbeddedFiles(checkoutRoot).Select(relative => Path.Combine(checkoutRoot, relative)));
        return TestArtifactCache.ComputeInputHash(checkoutRoot, filesToHash, "compiler-input-v3");
    }

    private static void CopyOptionalFile(string sourceRoot, string destinationRoot, string relativePath)
    {
        var source = Path.Combine(sourceRoot, relativePath);
        if (File.Exists(source))
        {
            File.Copy(source, Path.Combine(destinationRoot, relativePath));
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

    internal static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            var name = Path.GetFileName(directory);
            CopyDirectory(directory, Path.Combine(destination, name));
        }
    }
}

/// <summary>
/// The projects of the compiler: RetroSharp.Cli and every project it references, transitively, read from the
/// project files of this checkout. A compiler-only build leaves out the references conditioned on
/// <c>RetroSharpCompilerOnly</c>, which only the bundled build adds. Staging, cache keys and the artifact
/// inventory take the compiler's projects and assemblies from here, so a new compiler project needs no test edit.
/// </summary>
internal static class CompilerProjectGraph
{
    private const string BundledOnlyCondition = "'$(RetroSharpCompilerOnly)' != 'true'";
    private static readonly Lazy<string> Checkout = new(() =>
        TestRepository.Root(new DirectoryInfo(AppContext.BaseDirectory)));
    private static readonly Lazy<IReadOnlyList<string>> CompilerOnlyProjects = new(() => Read(Checkout.Value, bundled: false));
    private static readonly Lazy<IReadOnlyList<string>> BundledProjects = new(() => Read(Checkout.Value, bundled: true));
    private static readonly Lazy<IReadOnlyList<string>> CliDirectReferences = new(() =>
        References(CliProjectFile(Checkout.Value), bundled: false).Select(Path.GetFileNameWithoutExtension).ToArray()!);

    /// <summary>The projects a compiler-only build compiles; each is an assembly of the same name.</summary>
    public static IReadOnlyList<string> CompilerOnly => CompilerOnlyProjects.Value;

    /// <summary>The projects a bundled build compiles: the compiler-only ones and the bundled SDK plugins.</summary>
    public static IReadOnlyList<string> Bundled => BundledProjects.Value;

    /// <summary>The projects RetroSharp.Cli references itself in a compiler-only build, without the transitive ones.</summary>
    public static IReadOnlyList<string> CliReferences => CliDirectReferences.Value;

    internal static IReadOnlyList<string> Read(string checkoutRoot, bool bundled)
    {
        var projects = new List<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>([CliProjectFile(checkoutRoot)]);
        while (pending.TryDequeue(out var projectFile))
        {
            if (!visited.Add(projectFile))
            {
                continue;
            }

            projects.Add(Path.GetFileNameWithoutExtension(projectFile));
            foreach (var reference in References(projectFile, bundled))
            {
                pending.Enqueue(reference);
            }
        }

        return projects;
    }

    private static string CliProjectFile(string checkoutRoot) =>
        Path.GetFullPath(Path.Combine(checkoutRoot, "src", "RetroSharp.Cli", "RetroSharp.Cli.csproj"));

    // The project files that projectFile adds with ProjectReference Include, under the conditions a compiler-only or a
    // bundled build meets. Update and Remove items change no reference set here.
    private static IEnumerable<string> References(string projectFile, bool bundled)
    {
        foreach (var reference in System.Xml.Linq.XDocument.Load(projectFile).Descendants("ProjectReference"))
        {
            var include = reference.Attribute("Include")?.Value;
            if (include is null)
            {
                continue;
            }

            var conditions = new[] { reference.Attribute("Condition")?.Value, reference.Parent?.Attribute("Condition")?.Value }
                .OfType<string>()
                .ToArray();
            var unknown = conditions.FirstOrDefault(condition => condition.Trim() != BundledOnlyCondition);
            if (unknown is not null)
            {
                throw new InvalidOperationException(
                    $"{Path.GetFileName(projectFile)} has a ProjectReference under the condition {unknown}, " +
                    "which CompilerProjectGraph cannot evaluate. Teach it that condition.");
            }

            if (conditions.Length == 0 || bundled)
            {
                yield return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(projectFile)!, include.Replace('\\', Path.DirectorySeparatorChar)));
            }
        }
    }
}

internal static class TestArtifactCache
{
    private const int MaximumPublicationAttempts = 8;
    private static readonly Lazy<string> DotnetSdkIdentity = new(ResolveDotnetSdkIdentity);

    /// <summary>
    /// Holds the right to produce <paramref name="cacheDirectory"/> across processes: the test hosts
    /// of several projects run at once, and on a cold cache each would otherwise publish the same
    /// artifact. The lock file stays behind so every waiter locks the same file.
    /// <para>
    /// A waiter waits as long as the producer takes, with no limit of its own: the test runner's hang limit names a
    /// test that waits too long (#3667). On Linux a held lock raises a plain <see cref="IOException"/>, which only
    /// its errno tells apart from another, so every one is retried.
    /// </para>
    /// </summary>
    internal static IDisposable AcquireProducerLock(string cacheDirectory)
    {
        var parent = Path.GetDirectoryName(cacheDirectory)
            ?? throw new InvalidOperationException($"Cache directory '{cacheDirectory}' has no parent.");
        Directory.CreateDirectory(parent);
        var lockPath = Path.Combine(parent, Path.GetFileName(cacheDirectory) + ".lock");
        FileStream? held = null;
        Poll.Until(() => (held = TryLock(lockPath)) is not null);
        return held!;
    }

    private static FileStream? TryLock(string lockPath)
    {
        try
        {
            return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }

    internal static IEnumerable<string> EnumerateSourceFiles(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }

        return Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Where(file =>
            {
                var relativePath = Path.GetRelativePath(directory, file);
                return !relativePath.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                       !relativePath.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal);
            });
    }

    internal static string ComputeInputHash(string root, IEnumerable<string> files, string formatVersion)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendString(hash, formatVersion);
        AppendString(hash, DotnetSdkIdentity.Value);
        AppendString(hash, Environment.Version.ToString());

        var inputs = files
            .Distinct(StringComparer.Ordinal)
            .Select(file => new
            {
                FullPath = file,
                RelativePath = NormalizePath(Path.GetRelativePath(root, file)),
            })
            .OrderBy(input => input.RelativePath, StringComparer.Ordinal)
            .ToArray();

        Span<byte> fileLength = stackalloc byte[sizeof(long)];
        var buffer = new byte[64 * 1024];
        foreach (var input in inputs)
        {
            AppendString(hash, input.RelativePath);
            using var stream = File.OpenRead(input.FullPath);
            BinaryPrimitives.WriteInt64LittleEndian(fileLength, stream.Length);
            hash.AppendData(fileLength);

            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                hash.AppendData(buffer, 0, read);
            }
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    internal static void PublishDirectory(string sourceDirectory, string cacheDirectory, Func<string, bool> isValid)
    {
        if (IsValid(cacheDirectory, isValid))
        {
            return;
        }

        var parent = Path.GetDirectoryName(cacheDirectory)
            ?? throw new InvalidOperationException($"Cache directory '{cacheDirectory}' has no parent.");
        Directory.CreateDirectory(parent);
        var stagingDirectory = Path.Combine(parent, "staging-" + Guid.NewGuid().ToString("N"));
        var discardedDirectories = new List<string>();
        try
        {
            CompilerOnlyBuildFixture.CopyDirectory(sourceDirectory, stagingDirectory);
            if (!IsValid(stagingDirectory, isValid))
            {
                throw new InvalidOperationException($"Refusing to publish invalid test artifacts from '{sourceDirectory}'.");
            }

            for (var attempt = 0; attempt < MaximumPublicationAttempts; attempt++)
            {
                if (IsValid(cacheDirectory, isValid))
                {
                    return;
                }

                if (Directory.Exists(cacheDirectory))
                {
                    var discarded = Path.Combine(parent, "invalid-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        Directory.Move(cacheDirectory, discarded);
                        discardedDirectories.Add(discarded);
                    }
                    catch (DirectoryNotFoundException)
                    {
                        continue;
                    }
                    catch (IOException)
                    {
                        continue;
                    }
                }

                try
                {
                    Directory.Move(stagingDirectory, cacheDirectory);
                }
                catch (IOException)
                {
                    continue;
                }

                if (IsValid(cacheDirectory, isValid))
                {
                    return;
                }

                throw new InvalidOperationException($"Published test artifact cache '{cacheDirectory}' failed validation.");
            }

            throw new InvalidOperationException(
                $"Could not publish a valid test artifact cache at '{cacheDirectory}' after {MaximumPublicationAttempts} attempts.");
        }
        finally
        {
            TryDeleteDirectory(stagingDirectory);
            foreach (var discarded in discardedDirectories)
            {
                TryDeleteDirectory(discarded);
            }
        }
    }

    private static bool IsValid(string directory, Func<string, bool> isValid)
    {
        if (!Directory.Exists(directory))
        {
            return false;
        }

        try
        {
            return isValid(directory);
        }
        catch
        {
            return false;
        }
    }

    private static void AppendString(IncrementalHash hash, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        Span<byte> length = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
        hash.AppendData(length);
        hash.AppendData(bytes);
    }

    private static string NormalizePath(string path) =>
        path.Replace(Path.DirectorySeparatorChar, '/').Replace(Path.AltDirectorySeparatorChar, '/');

    private static string ResolveDotnetSdkIdentity()
    {
        var dotnetHost = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (string.IsNullOrWhiteSpace(dotnetHost))
        {
            var dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
            var candidate = string.IsNullOrWhiteSpace(dotnetRoot) ? null : Path.Combine(dotnetRoot, "dotnet");
            dotnetHost = candidate is not null && File.Exists(candidate) ? candidate : "dotnet";
        }

        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = dotnetHost,
            Arguments = "--version",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        }) ?? throw new InvalidOperationException("Could not start dotnet to identify the SDK used by the test cache.");
        var standardOutput = process.StandardOutput.ReadToEnd();
        var standardError = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Could not identify the active .NET SDK: {standardError}");
        }

        return standardOutput.Trim();
    }

    private static void TryDeleteDirectory(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch
        {
            // Best-effort cleanup after an atomic publish or a losing concurrent publisher.
        }
    }
}
