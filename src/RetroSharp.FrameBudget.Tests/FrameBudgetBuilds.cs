namespace RetroSharp.FrameBudget.Tests;

using System.Security.Cryptography;
using RetroSharp.Cli;
using RetroSharp.Cli.Tests;
using RetroSharp.Sdk.CompilerModel;
using Xunit;

/// <summary>
/// Compiles programs and games through the CLI, as tools/perf/frame_budget.py does, with the build
/// report and runtime ABI the frame budget tool reads. Equal requests share one compilation (<see cref="ManifestBuilds.Build"/>).
/// </summary>
internal static class FrameBudgetBuilds
{
    /// <summary>Targets of the 8-bit games and samples that require a full tilemap.</summary>
    internal static IEnumerable<string> TilemapTargets => SupportedTargets.Ids.Except([SupportedTargets.MegaDrive.Id]);

    internal static IEnumerable<string> Targets => SupportedTargets.Ids;

    /// <summary>
    /// Compiles <paramref name="source"/>, a one-file program named <paramref name="name"/>, for
    /// <paramref name="target"/>, beside copies of the repository files <paramref name="assets"/> names.
    /// </summary>
    internal static Build Program(string name, string source, string target, params string[] assets) =>
        Program(name, source, target, assets, null);

    internal static Build Program(string name, string source, string target, string[] assets, Action<string>? prepareAssets)
    {
        var directory = TestTemp.NewDirectory("frame-budget-program").FullName;
        foreach (var asset in assets)
        {
            var assetsIndex = asset.IndexOf("/assets/", StringComparison.Ordinal);
            var destination = Path.Combine(directory, assetsIndex >= 0 ? asset[(assetsIndex + 1)..] : Path.GetFileName(asset));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(Path.Combine(TestRepository.Root(), asset), destination);
        }

        prepareAssets?.Invoke(directory);
        var path = Path.Combine(directory, $"{name}.rcs");
        File.WriteAllText(path, source);
        var content = Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(file => $"{Path.GetRelativePath(directory, file)} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))}");
        return Compile(new("program", name, path, [], [], []), target, string.Join('\n', content));
    }

    /// <summary>
    /// Compiles the project at <paramref name="project"/>, relative to the repository root unless a test wrote it outside,
    /// for <paramref name="target"/>.
    /// </summary>
    internal static Build Project(string project, string target) =>
        Compile(new("project", Path.GetFileNameWithoutExtension(project), project, [], [], []), target);

    /// <summary>
    /// Compiles the sample <paramref name="id"/> of samples/manifest.json for <paramref name="target"/> as
    /// tools/roms/build_all.py and tools/perf/frame_budget.py do, with the libraries and SDK plugins its entry names.
    /// </summary>
    internal static Build Sample(string id, string target) =>
        Compile(ManifestBuilds.Samples().Single(sample => sample.Id == id), target);

    /// <summary>A build report with one owner and the wait marks of a hand-assembled test ROM.</summary>
    internal static string WithMarks(IEnumerable<BuildReportMark> points, int size = 32768)
    {
        var path = Path.Combine(TestTemp.NewDirectory("build-report").FullName, "report.json");
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new
        {
            version = BuildReportProjection.Version,
            codeOwners = new[] { new { owner = "Loop", address = 0, length = size } },
            marks = points,
        }, System.Text.Json.JsonSerializerOptions.Web));
        return path;
    }

    private static Build Compile(ManifestEntry entry, string target, string? content = null)
    {
        var build = ManifestBuilds.Build(entry, target, content);
        var (abi, symbols) = (build.Rom + ".runtime-abi.json", build.Rom + ".sym");
        return new Build(target, build.Rom, File.ReadAllBytes(build.Rom), build.BuildReport, File.Exists(abi) ? abi : null, File.Exists(symbols) ? symbols : null);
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
