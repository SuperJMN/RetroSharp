namespace RetroSharp.NES.Tests;

using System.Text.Json;

/// <summary>
/// A NES-capable repository sample or versioned validation fixture, paired with a stable id so a
/// survey can label a row without restating the path.
/// </summary>
internal sealed record NesSample(
    string Id,
    string RelativePath,
    string[]? LibraryPaths = null,
    string[]? PluginProjects = null);

/// <summary>
/// The NES-capable entries of the repository's sample manifest and of the frozen game copies in
/// <c>benchmarks/manifest.json</c>. It only reads the manifests, so suites that build the samples
/// another way can share it.
/// </summary>
internal static class NesSampleCatalog
{
    /// <summary>Every NES-capable entry of <c>samples/manifest.json</c> and <c>benchmarks/manifest.json</c>, in manifest order.</summary>
    internal static IReadOnlyList<NesSample> NesSamples() =>
    [
        .. NesEntries("samples/manifest.json", "samples"),
        .. NesEntries("benchmarks/manifest.json", "benchmarks"),
    ];

    private static IReadOnlyList<NesSample> NesEntries(string manifestPath, string listName)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(TestRepository.File(manifestPath)));
        return manifest.RootElement.GetProperty(listName).EnumerateArray()
            .Where(entry => entry.GetProperty("targets").EnumerateArray()
                .Any(target => string.Equals(target.GetString(), "nes", StringComparison.Ordinal)))
            .Select(entry => new NesSample(
                entry.GetProperty("id").GetString()!,
                entry.GetProperty("path").GetString()!,
                entry.TryGetProperty("libraryPaths", out var libraryPaths)
                    ? libraryPaths.EnumerateArray().Select(path => path.GetString()!).ToArray()
                    : [],
                entry.TryGetProperty("pluginProjects", out var pluginProjects)
                    ? pluginProjects.EnumerateArray().Select(path => path.GetString()!).ToArray()
                    : []))
            .ToArray();
    }
}
