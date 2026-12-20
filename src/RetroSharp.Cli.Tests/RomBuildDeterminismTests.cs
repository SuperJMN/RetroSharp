namespace RetroSharp.Cli.Tests;

using System.Diagnostics;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// A frozen game copy, a sample or a validation fixture builds to the same bytes twice: once in
/// this process, and once by a separate CLI process that runs under another culture and time zone
/// and reads its inputs from a copy at another absolute path. A separate process also has its own
/// string-hash seed, so the comparison catches a ROM or sidecar that depends on hash or dictionary
/// ordering, culture, absolute paths or the time of the build.
/// <para>
/// Such a leak lives in the compiler, not in one program, so the test builds the frozen copies of
/// <c>benchmarks/</c>, whole games that together reach the build paths of games, and, for each
/// build input none of them has (<see cref="ManifestEntry.BuildInputs"/>), the first sample or
/// validation fixture that has it. A leak in a path only another entry reaches still shows as a
/// change to that ROM in <c>tools/roms/diff_roms.py</c>.
/// </para>
/// <para>
/// It builds for one target of each backend: the Game Gear builds through the Master System backend
/// with another profile's constants, so the Master System covers it.
/// </para>
/// </summary>
[LongRunning]
public sealed class RomBuildDeterminismTests
{
    private static readonly string[] CopiedDirectories = ["benchmarks", "samples", "sdk", "validation"];
    private static readonly Lazy<string> CopiedCheckout = new(CopyInputs);
    private static readonly Lazy<IReadOnlyList<ManifestEntry>> Covered = new(CoveredEntries);

    private static readonly string[] Targets = [.. SupportedTargets.Ids.Where(target => target != SupportedTargets.GameGear.Id)];

    public static TheoryData<string, string> Entries()
    {
        var data = new TheoryData<string, string>();
        foreach (var target in Targets)
        {
            foreach (var entry in Covered.Value.Where(entry => entry.Targets.Contains(target, StringComparer.Ordinal)))
            {
                data.Add(entry.Path, target);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Entries))]
    public void Builds_the_same_bytes_twice(string path, string target) => AssertDeterministic(path, target);

    // The frozen copies, then the first sample or fixture with each build input none of them has.
    private static IReadOnlyList<ManifestEntry> CoveredEntries()
    {
        var root = TestRepository.Root();
        var frozen = ManifestBuilds.Benchmarks();
        var inputs = frozen.SelectMany(entry => entry.BuildInputs(root)).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. frozen,
            .. ManifestBuilds.Samples().Concat(ManifestBuilds.Fixtures()).Where(entry => entry.BuildInputs(root).Count(inputs.Add) > 0),
        ];
    }

    private static void AssertDeterministic(string path, string target)
    {
        var entry = Covered.Value.Single(candidate => candidate.Path == path);
        var output = Directory.CreateTempSubdirectory("retrosharp-determinism-");
        try
        {
            var first = Path.Combine(output.FullName, "first");
            var second = Path.Combine(output.FullName, "second");
            var pluginPaths = ManifestBuilds.StagePlugins(entry, Path.Combine(output.FullName, "plugins"));
            var inProcess = new StringWriter();
            var exitCode = CliRunner.Run(ManifestBuilds.Arguments(TestRepository.Root(), entry, target, first, pluginPaths), inProcess, inProcess);
            Assert.True(exitCode == 0, inProcess.ToString());

            var separate = RunSeparateCli(CopiedCheckout.Value, ManifestBuilds.Arguments(CopiedCheckout.Value, entry, target, second, pluginPaths));
            Assert.True(separate.ExitCode == 0, separate.Output);

            var firstFiles = Directory.GetFiles(first).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray();
            var secondFiles = Directory.GetFiles(second).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(firstFiles, secondFiles);
            foreach (var file in firstFiles)
            {
                Assert.True(
                    File.ReadAllBytes(Path.Combine(first, file!)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(second, file!))),
                    $"{path} for {target}: {file} differs between two builds of the same inputs.");
            }
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }

    private static (int ExitCode, string Output) RunSeparateCli(string workingDirectory, string[] arguments)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        process.StartInfo.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "RetroSharp.Cli.dll"));
        foreach (var argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        process.StartInfo.Environment["LANG"] = "tr_TR.UTF-8";
        process.StartInfo.Environment["LC_ALL"] = "tr_TR.UTF-8";
        process.StartInfo.Environment["TZ"] = "Pacific/Kiritimati";
        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    private static string CopyInputs()
    {
        var root = Directory.CreateTempSubdirectory("retrosharp-determinism-checkout-").FullName;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Directory.Delete(root, recursive: true);
        foreach (var directory in CopiedDirectories)
        {
            CopyDirectory(Path.Combine(TestRepository.Root(), directory), Path.Combine(root, directory));
        }

        return root;
    }

    // Build outputs a developer left beside the sources are not inputs.
    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source).Where(file => !SupportedTargets.All.Any(target => target.RomExtension == Path.GetExtension(file))))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.GetDirectories(source).Where(directory => Path.GetFileName(directory) is not ("bin" or "obj")))
        {
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }
}
