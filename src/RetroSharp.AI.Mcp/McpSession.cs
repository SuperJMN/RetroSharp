namespace RetroSharp.AI.Mcp;

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

internal enum McpEnvelopeKind
{
    Request,
    Notification,
    Error,
}

/// <summary>
/// Single-pass parsed JSON-RPC 2.0 envelope shared by the transports, <see cref="McpSession"/> and
/// <see cref="McpSessionHandler"/> so every incoming message is parsed once and notification/request
/// classification and request <c>id</c> are decided in one place.
/// </summary>
internal sealed record McpJsonRpcEnvelope(
    McpEnvelopeKind Kind,
    JsonNode? Id,
    string? IdKey,
    string? Method,
    JsonObject? Params,
    JsonObject? ErrorResponse)
{
    public static McpJsonRpcEnvelope Parse(string rawJson)
    {
        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(rawJson);
        }
        catch (JsonException ex)
        {
            return Error(id: null, code: -32700, message: $"Parse error: {ex.Message}");
        }

        if (parsed is not JsonObject message)
        {
            return Error(id: null, code: -32600, message: "Invalid Request: JSON-RPC message must be an object.");
        }

        var hasId = message.ContainsKey("id");
        var id = hasId ? message["id"]?.DeepClone() : null;

        if (!message.TryGetPropertyValue("jsonrpc", out var rpcNode)
            || rpcNode is not JsonValue rpcVal
            || !rpcVal.TryGetValue<string>(out var rpcVersion)
            || !string.Equals(rpcVersion, "2.0", StringComparison.Ordinal))
        {
            return Error(id, -32600, "Invalid Request: 'jsonrpc' must be '2.0'.");
        }

        if (!message.TryGetPropertyValue("method", out var methodNode)
            || methodNode is not JsonValue methodVal
            || !methodVal.TryGetValue<string>(out var method)
            || string.IsNullOrWhiteSpace(method))
        {
            return Error(id, -32600, "Invalid Request: missing string 'method'.");
        }

        var parameters = message.TryGetPropertyValue("params", out var paramsNode) ? paramsNode as JsonObject : null;
        if (!hasId)
        {
            return new McpJsonRpcEnvelope(McpEnvelopeKind.Notification, Id: null, IdKey: null, method, parameters, ErrorResponse: null);
        }

        return new McpJsonRpcEnvelope(McpEnvelopeKind.Request, id, id?.ToJsonString(), method, parameters, ErrorResponse: null);
    }

    private static McpJsonRpcEnvelope Error(JsonNode? id, int code, string message) =>
        new(
            McpEnvelopeKind.Error,
            id,
            IdKey: null,
            Method: null,
            Params: null,
            ErrorResponse: McpSessionHandler.CreateErrorResponse(id, code, message));
}

/// <summary>
/// One client's MCP session on <paramref name="handler"/>, whatever transport carries its messages
/// (<see cref="McpStdioServer"/>, <see cref="McpHttpServer"/>): it answers each message, cancels the request a
/// <c>notifications/cancelled</c> names, and gives the notifications the server sends on its own.
/// </summary>
internal sealed class McpSession(McpSessionHandler handler)
{
    private readonly ConcurrentDictionary<string, CancellationTokenSource> inFlight = new(StringComparer.Ordinal);

    /// <summary>
    /// The response to <paramref name="message"/>, or none: a notification has none, and neither has a request cancelled
    /// through <paramref name="cancellationToken"/> or by a <c>notifications/cancelled</c>, as MCP 2025-06-18 asks. The
    /// request starts before this returns its task, so requests start in the order their transport reads them.
    /// </summary>
    public async Task<JsonObject?> HandleAsync(McpJsonRpcEnvelope message, CancellationToken cancellationToken)
    {
        if (message.Kind == McpEnvelopeKind.Error)
        {
            return message.ErrorResponse;
        }

        if (message.Kind == McpEnvelopeKind.Notification)
        {
            if (string.Equals(message.Method, "notifications/cancelled", StringComparison.Ordinal)
                && message.Params is { } cancelParams
                && cancelParams.TryGetPropertyValue("requestId", out var cancelIdNode)
                && cancelIdNode is not null
                && inFlight.TryGetValue(cancelIdNode.ToJsonString(), out var target))
            {
                try
                {
                    target.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            return null;
        }

        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (message.IdKey is not null)
        {
            inFlight[message.IdKey] = request;
        }

        try
        {
            return await handler.HandleRequestAsync(message, request.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            if (message.IdKey is not null)
            {
                inFlight.TryRemove(new KeyValuePair<string, CancellationTokenSource>(message.IdKey, request));
            }
        }
    }

    /// <summary>
    /// The notifications that tell the client, as <c>initialize</c>'s <c>listChanged</c> capabilities say, that the tools
    /// and resources changed, each time the game the handler serves changes from this call on.
    /// </summary>
    public IAsyncEnumerable<JsonObject> ListChangesAsync(CancellationToken cancellationToken)
    {
        return From(handler.GameChanged, cancellationToken);

        async IAsyncEnumerable<JsonObject> From(Task change, [EnumeratorCancellation] CancellationToken cancellation)
        {
            while (true)
            {
                await change.WaitAsync(cancellation).ConfigureAwait(false);
                change = handler.GameChanged;
                yield return new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/tools/list_changed" };
                yield return new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/resources/list_changed" };
            }
        }
    }
}
