using System.Text.Json.Nodes;

namespace RetroSharp.LanguageServer.Tests;

internal static class SourceCursor
{
    /// <summary>
    /// Asks the server a question about the position the <c>$</c> of <paramref name="main"/> marks, in a program of that
    /// file, the marker taken out, and of <paramref name="libraries"/>, each a library file beside it.
    /// </summary>
    public static async Task<JsonNode?> AskAsync(string method, string main, params string[] libraries)
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-lsp-");
        try
        {
            var marker = main.IndexOf('$');
            var text = main.Remove(marker, 1);
            var path = Write(directory, "main.rcs", text);
            var host = new FakeHost(new CheckReport([], null))
            {
                Libraries = libraries.Select((library, index) => Write(directory, $"library{index}.rcs", library)).ToArray(),
            };
            await using var session = await Session.StartAsync(host);
            await session.OpenAsync(path);
            var line = text[..marker].Count(character => character == '\n');
            var column = marker - (text.LastIndexOf('\n', Math.Max(0, marker - 1)) + 1);
            return await session.RequestAsync(method, path, new JsonObject { ["line"] = line, ["character"] = column });
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string Write(DirectoryInfo directory, string name, string text)
    {
        var path = Path.Combine(directory.FullName, name);
        File.WriteAllText(path, text);
        return path;
    }
}
