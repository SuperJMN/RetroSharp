namespace RetroSharp.TestSupport;

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

/// <summary>
/// An MCP client of one console's endpoint of an <see cref="RetroSharp.AI.Mcp.McpHttpServer"/>, over HTTP as an MCP client
/// speaks it: it sends the bearer token it was given and, once <see cref="InitializeAsync"/> opened a session, that
/// session's id.
/// </summary>
internal sealed class McpHttpClient(Uri server, string console, string? token) : IDisposable
{
    private readonly HttpClient http = new();
    private int requestId;

    /// <summary>The session <see cref="InitializeAsync"/> opened, which every later message names.</summary>
    public string? SessionId { get; set; }

    /// <summary>A client with the session it opened on the console's endpoint, scoped to <paramref name="role"/>.</summary>
    public static async Task<McpHttpClient> OpenAsync(Uri server, string console, string token, string? role = null)
    {
        var client = new McpHttpClient(server, console, token);
        using var response = await client.InitializeAsync(role);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    /// <summary>Sends <c>initialize</c>, for <paramref name="role"/> when given, and keeps the session the server opens.</summary>
    public async Task<HttpResponseMessage> InitializeAsync(string? role = null)
    {
        SessionId = null;
        var response = await SendAsync(
            HttpMethod.Post,
            Message("initialize", new JsonObject { ["protocolVersion"] = "2025-06-18" }, ++requestId),
            query: role is null ? string.Empty : $"?role={Uri.EscapeDataString(role)}");
        SessionId = response.Headers.TryGetValues("Mcp-Session-Id", out var ids) ? ids.Single() : null;
        return response;
    }

    /// <summary>Sends one HTTP request to the endpoint and returns once the server sent its headers.</summary>
    public async Task<HttpResponseMessage> SendAsync(HttpMethod method, string? body = null, string query = "")
    {
        var request = new HttpRequestMessage(method, new Uri(server, $"consoles/{console}/mcp{query}"));
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (SessionId is not null)
        {
            request.Headers.Add("Mcp-Session-Id", SessionId);
        }

        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    }

    /// <summary>Sends an MCP request and returns the response on its event stream.</summary>
    public async Task<JsonObject> RequestAsync(string method, JsonObject? parameters = null)
    {
        using var response = await SendAsync(HttpMethod.Post, Message(method, parameters, ++requestId));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        using var events = new StreamReader(await response.Content.ReadAsStreamAsync());
        var message = await ReadEventAsync(events);
        Assert.True(message is not null, $"The server ended the stream of '{method}' with no response.");
        Assert.Equal(requestId, message["id"]!.GetValue<int>());
        return message;
    }

    /// <summary>Calls a tool that succeeds and returns its structured result.</summary>
    public async Task<JsonObject> CallToolAsync(string name, JsonObject? arguments = null)
    {
        var response = await RequestAsync("tools/call", new JsonObject { ["name"] = name, ["arguments"] = arguments ?? [] });
        var result = response["result"]?.AsObject();
        Assert.True(result is not null && !result["isError"]!.GetValue<bool>(), response.ToJsonString());
        return result["structuredContent"]!.AsObject();
    }

    /// <summary>The names of the tools the endpoint lists.</summary>
    public async Task<string[]> ToolNamesAsync() =>
        [.. (await RequestAsync("tools/list"))["result"]!["tools"]!.AsArray().Select(tool => tool!["name"]!.GetValue<string>())];

    /// <summary>The JSON a resource reads as.</summary>
    public async Task<JsonObject> ReadResourceAsync(string uri)
    {
        var response = await RequestAsync("resources/read", new JsonObject { ["uri"] = uri });
        Assert.True(response["result"] is not null, response.ToJsonString());
        return JsonNode.Parse(response["result"]!["contents"]![0]!["text"]!.GetValue<string>())!.AsObject();
    }

    /// <summary>The next message of an event stream, or null when the server ended it.</summary>
    public static async Task<JsonObject?> ReadEventAsync(StreamReader events)
    {
        JsonObject? message = null;
        while (await events.ReadLineAsync() is { } line)
        {
            if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                message = JsonNode.Parse(line["data: ".Length..])!.AsObject();
            }
            else if (line.Length == 0 && message is not null)
            {
                return message;
            }
        }

        return null;
    }

    /// <summary>A JSON-RPC message: a request with <paramref name="id"/>, a notification without.</summary>
    public static string Message(string method, JsonObject? parameters = null, int? id = null)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
        if (id is not null)
        {
            message["id"] = id;
        }

        if (parameters is not null)
        {
            message["params"] = parameters;
        }

        return message.ToJsonString();
    }

    public void Dispose() => http.Dispose();
}
