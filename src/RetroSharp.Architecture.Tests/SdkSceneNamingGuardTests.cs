namespace RetroSharp.Architecture.Tests;

using System.Text.RegularExpressions;
using Xunit;

public sealed class SdkSceneNamingGuardTests
{
    // The developer-facing type is Scene (#2352): the old names must not come back in SDK source or comments.
    private static readonly Regex OldNames = new(
        @"\bWorld\.[A-Z]|\bWorldAsset\b|\bWorldTiles\b|\bclass World\b",
        RegexOptions.CultureInvariant);

    [Fact]
    public void Sdk_sources_and_the_source_the_plugin_injects_do_not_use_the_old_World_names()
    {
        var root = TestRepository.Root();
        var offenders = Directory.EnumerateFiles(Path.Combine(root, "sdk"), "*", SearchOption.AllDirectories)
            .Where(path => !path.Contains("/bin/", StringComparison.Ordinal) && !path.Contains("/obj/", StringComparison.Ordinal))
            .Where(path => !path.EndsWith(".png", StringComparison.Ordinal))
            .SelectMany(path => OldNameLines(Path.GetRelativePath(root, path), File.ReadAllText(path)))
            .Concat(OldNameLines("Portable2DPlugin.cs injected source", InjectedSource(root)))
            .ToArray();

        Assert.Empty(offenders);
    }

    private static string InjectedSource(string root)
    {
        var plugin = File.ReadAllText(Path.Combine(root, "src/RetroSharp.Sdk.Plugins.Portable2D/Portable2DPlugin.cs"));
        var start = plugin.IndexOf("SourcePackage:", StringComparison.Ordinal);
        var end = plugin.IndexOf("ProgramAnalyzers:", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "Portable2DPlugin.cs no longer has the SourcePackage block this guard reads.");
        return plugin[start..end];
    }

    private static IEnumerable<string> OldNameLines(string name, string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (OldNames.IsMatch(lines[i]))
            {
                yield return $"{name}:{i + 1}: {lines[i].Trim()}";
            }
        }
    }
}
