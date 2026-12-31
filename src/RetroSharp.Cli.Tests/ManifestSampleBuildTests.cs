namespace RetroSharp.Cli.Tests;

using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// The CLI builds every sample of <c>samples/manifest.json</c> for each target it declares, with its library paths
/// and SDK plugins, as <c>tools/roms/build_all.py</c> does, but for the NES:
/// <see cref="NesSampleVideoSafeBudgetTests"/> builds every NES sample through the CLI.
/// </summary>
[LongRunning]
public sealed class ManifestSampleBuildTests
{
    private static readonly Lazy<IReadOnlyList<ManifestEntry>> Manifest = new(ManifestBuilds.Samples);

    public static TheoryData<string, string> Samples()
    {
        var data = new TheoryData<string, string>();
        foreach (var target in SupportedTargets.Ids.Where(target => target != SupportedTargets.Nes.Id))
        {
            foreach (var sample in Manifest.Value.Where(sample => sample.Targets.Contains(target, StringComparer.Ordinal)))
            {
                data.Add(sample.Id, target);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void Builds_the_sample(string id, string target) =>
        Assert.True(File.Exists(ManifestBuilds.Build(Manifest.Value.Single(sample => sample.Id == id), target).Rom));

    [Fact]
    public void Every_target_a_sample_declares_is_supported()
    {
        var unsupported = ManifestBuilds.Samples()
            .SelectMany(sample => sample.Targets.Where(target => SupportedTargets.Find(target) is null).Select(target => $"{sample.Id}: {target}"))
            .ToArray();

        Assert.True(unsupported.Length == 0, $"Samples declare targets the CLI does not support: {string.Join(", ", unsupported)}.");
    }
}
