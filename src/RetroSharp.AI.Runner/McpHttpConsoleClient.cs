namespace RetroSharp.AI.Runner;

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// An MCP client of one console's endpoint of the service (<c>retrosharp-ai-mcp serve</c>), over MCP's streamable HTTP:
/// it sends the bearer token with every request, opens a session with <c>initialize</c> the first time it needs one, names
/// it in each later request, and opens a new one when the service no longer has it (<c>404</c>). Each response is the one
/// <c>message</c> event of the request's event stream. The session's notification stream, which it opens on
/// <see cref="ToolsChangedAsync"/>, tells it when the tools change.
/// </summary>
public sealed class McpHttpConsoleClient(HttpClient http, Uri endpoint, string token) : McpConsoleClient
{
    private const string SessionHeader = "Mcp-Session-Id";

    private readonly SemaphoreSlim opening = new(1, 1);
    private readonly SemaphoreSlim streaming = new(1, 1);
    private readonly CancellationTokenSource stopping = new();
    private readonly Lock sync = new();
    private string? sessionId;
    private TaskCompletionSource? toolsChanged;
    private Task reading = Task.CompletedTask;

    public override string Server => endpoint.ToString();

    /// <summary>
    /// A task that completes the next time the tools may change: on <c>notifications/tools/list_changed</c> on the session's
    /// notification stream, or when that stream ends. It opens the stream first when none is open, and returns once the
    /// service holds it, so the task covers every change after the call.
    /// </summary>
    public override async Task<Task> ToolsChangedAsync(CancellationToken cancellationToken = default)
    {
        await streaming.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (sync)
            {
                if (toolsChanged is { } open)
                {
                    return open.Task;
                }
            }

            var response = await SendOnSessionAsync(HttpMethod.Get, body: null, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var status = $"{(int)response.StatusCode} {response.ReasonPhrase}";
                response.Dispose();
                throw new McpTransportException($"The service at {endpoint} opened no notification stream: {status}.");
            }

            var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (sync)
            {
                toolsChanged = changed;
            }

            reading = ReadNotificationsAsync(response);
            return changed.Task;
        }
        finally
        {
            streaming.Release();
        }
    }

    /// <summary>Closes the notification stream.</summary>
    public override async ValueTask DisposeAsync()
    {
        await stopping.CancelAsync().ConfigureAwait(false);
        await reading.ConfigureAwait(false);
        stopping.Dispose();
        streaming.Dispose();
        opening.Dispose();
    }

    protected override async Task<JsonObject> RequestAsync(string method, JsonObject? parameters, CancellationToken cancellationToken)
    {
        using var response = await SendOnSessionAsync(HttpMethod.Post, Message(method, parameters).ToJsonString(), cancellationToken).ConfigureAwait(false);
        return await ResultAsync(method, response, cancellationToken).ConfigureAwait(false);
    }

    // Sends on the session, opening one first when there is none, and once more when the service lost it (a service
    // that restarted knows none of the sessions it had).
    private async Task<HttpResponseMessage> SendOnSessionAsync(HttpMethod method, string? body, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var session = await SessionAsync(cancellationToken).ConfigureAwait(false);
            var response = await SendAsync(method, body, session, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.NotFound || attempt > 0)
            {
                return response;
            }

            response.Dispose();
            Interlocked.CompareExchange(ref sessionId, null, session);
        }
    }

    private async Task<string> SessionAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref sessionId) is { } open)
        {
            return open;
        }

        await opening.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (sessionId is { } opened)
            {
                return opened;
            }

            using (var response = await SendAsync(HttpMethod.Post, Message("initialize", InitializeParameters()).ToJsonString(), session: null, cancellationToken).ConfigureAwait(false))
            {
                await ResultAsync("initialize", response, cancellationToken).ConfigureAwait(false);
                opened = response.Headers.TryGetValues(SessionHeader, out var ids) ? ids.Single() : throw new McpTransportException(
                    $"The service at {endpoint} opened no session ({SessionHeader}).");
            }

            using (var initialized = await SendAsync(HttpMethod.Post, Message("notifications/initialized", null, notification: true).ToJsonString(), opened, cancellationToken).ConfigureAwait(false))
            {
                if (!initialized.IsSuccessStatusCode)
                {
                    throw new McpTransportException($"The service at {endpoint} refused notifications/initialized: {(int)initialized.StatusCode}.");
                }
            }

            sessionId = opened;
            return opened;
        }
        finally
        {
            opening.Release();
        }
    }

    // Reads the notification stream until it ends: each tools/list_changed completes the task of the changes so far and
    // starts the next one; its end, or the client's, completes the last, and the next ToolsChangedAsync opens another.
    private async Task ReadNotificationsAsync(HttpResponseMessage response)
    {
        using (response)
        {
            try
            {
                using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(stopping.Token).ConfigureAwait(false));
                while (await reader.ReadLineAsync(stopping.Token).ConfigureAwait(false) is { } line)
                {
                    if (line.Split(':', 2) is ["data", var data] && JsonNode.Parse(data)?["method"]?.GetValue<string>() == ToolsListChanged)
                    {
                        Changed(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (JsonException)
            {
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
            }
        }

        Changed(next: null);
    }

    private void Changed(TaskCompletionSource? next)
    {
        TaskCompletionSource? last;
        lock (sync)
        {
            last = toolsChanged;
            toolsChanged = next;
        }

        last?.TrySetResult();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string? body, string? session, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, endpoint);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        }
        else
        {
            request.Headers.Accept.ParseAdd("text/event-stream");
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (session is not null)
        {
            request.Headers.Add(SessionHeader, session);
        }

        try
        {
            return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new McpTransportException($"The service at {endpoint} cannot be reached: {ex.Message}", ex);
        }
    }

    // The result of a request's response: the one message of its event stream, or its JSON-RPC error.
    private async Task<JsonObject> ResultAsync(string method, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var content = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        // An event's data line is the field "data", a colon and the value, after an optional space.
        var message = string.Equals(response.Content.Headers.ContentType?.MediaType, "text/event-stream", StringComparison.Ordinal)
            ? content.Split('\n').Select(line => line.Split(':', 2)).Where(field => field is ["data", _]).Select(field => field[1].TrimStart(' ')).FirstOrDefault()
            : content;
        var answer = string.IsNullOrWhiteSpace(message) ? null : Parse(message);
        if (!response.IsSuccessStatusCode && answer?["error"] is null)
        {
            throw new McpTransportException(
                $"The service at {endpoint} answered '{method}' with {(int)response.StatusCode} {response.ReasonPhrase} and no result.");
        }

        return Result(method, answer);
    }
}
