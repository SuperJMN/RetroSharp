using System.Text.Json;
using System.Text.Json.Nodes;

namespace RetroSharp.Cli;

/// <summary>
/// The file <c>--inputs-out</c> writes: every file one ROM's build read (<see cref="RetroSharp.Core.InputFiles"/>), as
/// gcc's <c>-MD</c> lists a compile's dependencies. Each path is written once, in ordinal order, with <c>/</c>
/// separators, relative to the working directory when the file lies under it and absolute otherwise, so a build run
/// from a checkout's root names the checkout's files by their repository paths.
/// </summary>
internal static class BuildInputsRecord
{
    /// <summary>The format's version, which a reader checks before it trusts the list.</summary>
    internal const int Version = 1;

    internal static void Write(string path, IEnumerable<string> fullPaths, string workingDirectory)
    {
        var inputs = fullPaths.Select(input => Named(input, workingDirectory)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var record = new JsonObject
        {
            ["version"] = Version,
            ["inputs"] = new JsonArray([.. inputs.Select(input => (JsonNode)input)]),
        };
        BuildOutputWriter.WriteText(path, record.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
    }

    private static string Named(string fullPath, string workingDirectory)
    {
        var relative = Path.GetRelativePath(workingDirectory, fullPath);
        var outside = Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        return (outside ? fullPath : relative).Replace(Path.DirectorySeparatorChar, '/');
    }
}
