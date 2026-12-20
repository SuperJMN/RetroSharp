namespace RetroSharp.AI.Runner;

using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>The server could not be reached, or answered in a way that is not MCP.</summary>
public sealed class McpTransportException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>The server answered a request with a JSON-RPC error, such as a console that serves no game now.</summary>
public sealed class McpRpcException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>
/// A tool call's result: its structured payload, whether the tool reported an error, and the pictures its content holds
/// (its <c>image</c> items, in order), such as <c>look</c>'s.
/// </summary>
public sealed record McpToolResult(JsonObject Payload, bool IsError)
{
    public IReadOnlyList<LlmPicture> Pictures { get; init; } = [];
}

/// <summary>
/// An MCP client of one console's game, whatever carries its messages: the service's endpoint over streamable HTTP
/// (<see cref="McpHttpConsoleClient"/>) or a local server over stdio (<see cref="McpStdioConsoleClient"/>). It lists the
/// tools, calls them and reads the resources, and tells when the tools may change (<see cref="ToolsChangedAsync"/>).
/// </summary>
public abstract class McpConsoleClient : IAsyncDisposable
{
    protected const string ToolsListChanged = "notifications/tools/list_changed";
    private const string ProtocolVersion = "2025-06-18";

    private int nextId;

    /// <summary>The server, as the runner names it: the endpoint's URL, or the local server's command line.</summary>
    public abstract string Server { get; }

    /// <summary>
    /// A task that completes the next time the tools may change: when the server says they did
    /// (<c>notifications/tools/list_changed</c>, which it sends when the console serves another game, or none), or when the
    /// way to it that tells those changes ends. It covers every change after the call.
    /// </summary>
    public abstract Task<Task> ToolsChangedAsync(CancellationToken cancellationToken = default);

    public abstract ValueTask DisposeAsync();

    /// <summary>
    /// The tools the endpoint lists: none while the console serves no game. A tool's <c>readOnlyHint</c> annotation is
    /// <see cref="McpTool.ReadOnly"/>.
    /// </summary>
    public async Task<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken cancellationToken = default)
    {
        var result = await RequestAsync("tools/list", null, cancellationToken).ConfigureAwait(false);
        return [.. (result["tools"] as JsonArray ?? []).OfType<JsonObject>().Select(tool => new McpTool(
            tool["name"]!.GetValue<string>(),
            tool["description"]?.GetValue<string>() ?? string.Empty,
            tool["inputSchema"] as JsonObject is { } schema ? schema.DeepClone().AsObject() : new JsonObject { ["type"] = "object" },
            tool["annotations"]?["readOnlyHint"] is JsonValue readOnly && readOnly.TryGetValue<bool>(out var hint) && hint))];
    }

    /// <summary>
    /// Calls a tool; a tool that fails reports it in its result (<see cref="McpToolResult.IsError"/>). The result's
    /// <c>image</c> content items are its <see cref="McpToolResult.Pictures"/>.
    /// </summary>
    public async Task<McpToolResult> CallToolAsync(string name, JsonObject arguments, CancellationToken cancellationToken = default)
    {
        var result = await RequestAsync(
            "tools/call",
            new JsonObject { ["name"] = name, ["arguments"] = arguments.DeepClone() },
            cancellationToken).ConfigureAwait(false);
        var content = (result["content"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var payload = result["structuredContent"] as JsonObject
            ?? (result["content"]?[0]?["text"]?.GetValue<string>() is { } text ? Parse(text) : new JsonObject());
        return new McpToolResult(payload.DeepClone().AsObject(), result["isError"]?.GetValue<bool>() == true)
        {
            Pictures = [.. content.Where(item => Text(item["type"]) == "image").Select(Picture)],
        };
    }

    /// <summary>The JSON document a resource (<c>game://state</c>, <c>game://memory</c>...) reads as.</summary>
    public async Task<JsonObject> ReadResourceAsync(string uri, CancellationToken cancellationToken = default)
    {
        var result = await RequestAsync("resources/read", new JsonObject { ["uri"] = uri }, cancellationToken).ConfigureAwait(false);
        return result["contents"]?[0]?["text"]?.GetValue<string>() is { } text
            ? Parse(text)
            : throw new McpTransportException($"The server {Server} read '{uri}' as no text.");
    }

    /// <summary>The <c>result</c> of a request: its JSON-RPC error throws <see cref="McpRpcException"/>.</summary>
    protected abstract Task<JsonObject> RequestAsync(string method, JsonObject? parameters, CancellationToken cancellationToken);

    /// <summary>The parameters of the <c>initialize</c> request that opens a session.</summary>
    protected static JsonObject InitializeParameters() => new()
    {
        ["protocolVersion"] = ProtocolVersion,
        ["capabilities"] = new JsonObject(),
        ["clientInfo"] = new JsonObject { ["name"] = "retrosharp-ai-runner", ["version"] = "1.0" },
    };

    /// <summary>A JSON-RPC request with the next id or, as a <paramref name="notification"/>, with none.</summary>
    protected JsonObject Message(string method, JsonObject? parameters, bool notification = false)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
        if (!notification)
        {
            message["id"] = Interlocked.Increment(ref nextId);
        }

        if (parameters is not null)
        {
            message["params"] = parameters;
        }

        return message;
    }

    /// <summary>The result of <paramref name="answer"/>, the response to <paramref name="method"/>, or its JSON-RPC error.</summary>
    protected JsonObject Result(string method, JsonObject? answer)
    {
        if (answer?["error"] is JsonObject error)
        {
            throw new McpRpcException(error["code"]?.GetValue<int>() ?? 0, error["message"]?.GetValue<string>() ?? $"'{method}' failed.");
        }

        return answer?["result"] as JsonObject ?? throw new McpTransportException($"The server {Server} answered '{method}' with no result.");
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    // An image content item: its MIME type and its base64 data.
    private LlmPicture Picture(JsonObject image)
    {
        try
        {
            return new LlmPicture(
                Text(image["mimeType"]) ?? throw new McpTransportException($"The server {Server} sent an image with no mimeType."),
                Convert.FromBase64String(Text(image["data"]) ?? throw new McpTransportException($"The server {Server} sent an image with no data.")));
        }
        catch (FormatException ex)
        {
            throw new McpTransportException($"The server {Server} sent an image whose data is not base64: {ex.Message}", ex);
        }
    }

    protected JsonObject Parse(string json)
    {
        try
        {
            return JsonNode.Parse(json) as JsonObject ?? throw new McpTransportException($"The server {Server} sent JSON that is not an object.");
        }
        catch (JsonException ex)
        {
            throw new McpTransportException($"The server {Server} sent invalid JSON: {ex.Message}", ex);
        }
    }
}
