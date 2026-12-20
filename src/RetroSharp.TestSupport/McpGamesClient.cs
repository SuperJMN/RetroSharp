namespace RetroSharp.TestSupport;

using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Xunit;

/// <summary>
/// A client of a user's games at an <see cref="RetroSharp.AI.Mcp.McpHttpServer"/>, as a developer's tool calls them: it
/// sends the bearer token it was given, when given one, and registers a bundle as the zip archive of its directory.
/// </summary>
internal sealed class McpGamesClient(Uri server, string? token) : IDisposable
{
    private readonly HttpClient http = new();

    /// <summary>The zip archive of the files of <paramref name="bundleDirectory"/>, at the archive's root.</summary>
    public static byte[] Archive(string bundleDirectory)
    {
        using var archive = new MemoryStream();
        ZipFile.CreateFromDirectory(bundleDirectory, archive);
        return archive.ToArray();
    }

    /// <summary>Registers the bundle at <paramref name="bundleDirectory"/> as <paramref name="name"/>.</summary>
    public Task<HttpResponseMessage> RegisterAsync(string name, string bundleDirectory) => RegisterAsync(name, Archive(bundleDirectory));

    /// <summary>Sends <paramref name="body"/> as the archive of the game <paramref name="name"/>.</summary>
    public Task<HttpResponseMessage> RegisterAsync(string name, byte[] body) =>
        SendAsync(HttpMethod.Put, $"games/{name}", new ByteArrayContent(body) { Headers = { ContentType = new MediaTypeHeaderValue("application/zip") } });

    public Task<HttpResponseMessage> RemoveAsync(string name) => SendAsync(HttpMethod.Delete, $"games/{name}");

    public Task<HttpResponseMessage> ListAsync() => SendAsync(HttpMethod.Get, "games");

    /// <summary>The names of the games the user registered.</summary>
    public async Task<string[]> NamesAsync()
    {
        using var listed = await ListAsync();
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        return [.. JsonNode.Parse(await listed.Content.ReadAsStringAsync())!["games"]!.AsArray().Select(game => game!["name"]!.GetValue<string>())];
    }

    /// <summary>The games the user stored that the service cannot serve, each with the reason, as <c>name: reason</c>.</summary>
    public async Task<string[]> UnreadableAsync()
    {
        using var listed = await ListAsync();
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        return [.. JsonNode.Parse(await listed.Content.ReadAsStringAsync())!["unreadable"]!.AsArray()
            .Select(game => $"{game!["name"]!.GetValue<string>()}: {game["error"]!.GetValue<string>()}")];
    }

    /// <summary>The reason the service gave for refusing a call.</summary>
    public static async Task<string> ErrorAsync(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["error"]!.GetValue<string>();

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(server, path)) { Content = content };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await http.SendAsync(request);
    }

    public void Dispose() => http.Dispose();
}
