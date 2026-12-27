namespace RetroSharp.FrameBudget.Tests;

using System.Collections.Concurrent;
using RetroSharp.Cli;
using RetroSharp.Cli.Tests;
using RetroSharp.Sdk.CompilerModel;
using Xunit;

/// <summary>
/// Compiles programs and games through the CLI, as tools/perf/frame_budget.py does, with the build
/// report and runtime ABI the frame budget tool reads. Each program and target compiles once per run;
/// distinct builds compile in parallel while duplicate requests for the same build share one compilation.
/// </summary>
internal static class FrameBudgetBuilds
{
    // Keyed by the program's name or the project's repository path: two projects in different
    // directories may share one file name.
    private static readonly ConcurrentDictionary<(string Key, string Target), Lazy<Build>> Cache = new();
    private static readonly string Directory = CreateDirectory();

    /// <summary>Targets of the 8-bit games and samples that require a full tilemap.</summary>
    internal static IEnumerable<string> TilemapTargets => SupportedTargets.Ids.Except([SupportedTargets.MegaDrive.Id]);

    internal static IEnumerable<string> Targets => SupportedTargets.Ids;

    /// <summary>
    /// Compiles <paramref name="source"/>, a one-file program named <paramref name="name"/>, for
    /// <paramref name="target"/>, beside copies of the repository files <paramref name="assets"/> names.
    /// </summary>
    internal static Build Program(string name, string source, string target, params string[] assets) =>
        Program(name, source, target, assets, null);

    internal static Build Program(string name, string source, string target, string[] assets, Action<string>? prepareAssets) => Compile($"program:{name}", name, target, directory =>
    {
        foreach (var asset in assets)
        {
            var sourcePath = Path.Combine(TestRepository.Root(), asset);
            var assetsIndex = asset.IndexOf("/assets/", StringComparison.Ordinal);
            var relative = assetsIndex >= 0 ? asset[(assetsIndex + 1)..] : Path.GetFileName(asset);
            var destination = Path.Combine(directory, relative);
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(sourcePath, destination, overwrite: true);
        }

        prepareAssets?.Invoke(directory);
        var path = Path.Combine(directory, $"{name}.rcs");
        File.WriteAllText(path, source);
        return path;
    });

    /// <summary>
    /// Compiles the project at <paramref name="project"/>, relative to the repository root, for <paramref name="target"/>.
    /// </summary>
    internal static Build Project(string project, string target) =>
        Compile(project, Path.GetFileNameWithoutExtension(project), target, _ => Path.Combine(TestRepository.Root(), project));

    /// <summary>
    /// Compiles the sample <paramref name="id"/> of samples/manifest.json for <paramref name="target"/> as
    /// tools/roms/build_all.py and tools/perf/frame_budget.py do, with the libraries and SDK plugins its entry names.
    /// </summary>
    internal static Build Sample(string id, string target) => Compile($"sample:{id}", target, directory =>
    {
        var entry = ManifestBuilds.Samples().Single(sample => sample.Id == id);
        var rom = Path.Combine(directory, id + SupportedTargets.Find(target)!.RomExtension);
        return (rom, ManifestBuilds.Arguments(TestRepository.Root(), entry, target, directory, ManifestBuilds.StagePlugins(entry, directory)));
    });

    /// <summary>
    /// Compiles the project a test wrote at <paramref name="projectPath"/>, outside the repository, named
    /// <paramref name="name"/>, for <paramref name="target"/>.
    /// </summary>
    internal static Build Written(string name, string projectPath, string target) =>
        Compile($"written:{name}", name, target, _ => projectPath);

    /// <summary>A build report with one owner and the wait marks of a hand-assembled test ROM.</summary>
    internal static string WithMarks(IEnumerable<BuildReportMark> points, int size = 32768)
    {
        var path = Path.GetTempFileName();
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new
        {
            version = BuildReportProjection.Version,
            codeOwners = new[] { new { owner = "Loop", address = 0, length = size } },
            marks = points,
        }, System.Text.Json.JsonSerializerOptions.Web));
        return path;
    }

    private static Build Compile(string key, string name, string target, Func<string, string> input) => Compile(key, target, directory =>
    {
        var source = input(directory);
        var rom = Path.Combine(directory, $"{name}.{target}");
        List<string> args = ["--target", target, "--out", rom, "--build-report-out", rom + ".build-report.json", "--symbols-out", rom + ".sym"];
        if (SupportedTargets.Find(target)!.WritesRuntimeAbi)
        {
            args.AddRange(["--runtime-abi-out", rom + ".runtime-abi.json"]);
        }

        args.Add(source);
        return (rom, [.. args]);
    });

    // Builds, in its own directory, with the CLI arguments that "arguments" gives, the ROM they name, with its build report
    // and runtime ABI beside it.
    private static Build Compile(string key, string target, Func<string, (string Rom, string[] Arguments)> arguments) =>
        Cache.GetOrAdd((key, target), _ => new Lazy<Build>(() =>
        {
            var directory = Path.Combine(Directory, target, key.Replace(':', '-').Replace('/', '-').Replace('\\', '-'));
            System.IO.Directory.CreateDirectory(directory);
            var (rom, args) = arguments(directory);
            var report = rom + ".build-report.json";
            var abi = rom + ".runtime-abi.json";
            var symbols = rom + ".sym";
            var output = new StringWriter();
            var name = Path.GetFileNameWithoutExtension(rom);
            var exitCode = RetroSharp.Cli.CliRunner.Run(args, output, output);
            Assert.True(exitCode == 0, $"{name} does not compile for {target}:\n{output}");
            return new Build(target, rom, File.ReadAllBytes(rom), report, File.Exists(abi) ? abi : null, File.Exists(symbols) ? symbols : null);
        }, LazyThreadSafetyMode.ExecutionAndPublication)).Value;

    // One directory per test run, removed when the test host exits.
    private static string CreateDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-frame-budget-tests", Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                System.IO.Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
        };
        return directory;
    }

    internal sealed record Build(string Target, string RomPath, byte[] Rom, string BuildReport, string? RuntimeAbi, string? Symbols)
    {
        internal FrameTarget Machine => FrameTarget.Create(Target, RuntimeAbi);

        internal FrameBudgetReport Measure(InputScript script, int profiledSteps = 0, bool checkInput = false) =>
            FrameBudgetMeasurement.Measure(
                Machine,
                Rom,
                BuildReport,
                script,
                profiledSteps,
                checkInput,
                script.Host is null ? null : RetroSharp.AI.Host.AIGameBundle.BesideRom(RomPath));
    }
}
