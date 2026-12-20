namespace RetroSharp.AI.Runner;

using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// The local server ended, or never started: the runner cannot go on without it. Its own error, such as a catalog that
/// does not exist, is what it wrote to stderr, which the runner's is.
/// </summary>
public sealed class McpServerEndedException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>
/// An MCP client of a local server that it starts as its own child at its first use, such as
/// <c>retrosharp-ai-mcp --catalog &lt;dir&gt;</c> for one console, and talks to over stdio, as any MCP client starts a
/// local server: one JSON-RPC message per line on the server's stdin and stdout, while the server's stderr is the
/// runner's. A response completes its request by id; <c>notifications/tools/list_changed</c> completes the task of
/// <see cref="ToolsChangedAsync"/>. When the server ends, every request, pending or later, fails with
/// <see cref="McpServerEndedException"/>; disposing closes its stdin, which ends it.
/// </summary>
public sealed class McpStdioConsoleClient(string command, IReadOnlyList<string> arguments) : McpConsoleClient
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly TimeSpan EndingTimeout = TimeSpan.FromSeconds(5);

    private readonly Lock sync = new();
    private readonly SemaphoreSlim writing = new(1, 1);
    private readonly Dictionary<int, TaskCompletionSource<JsonObject>> pending = [];
    private Task? opened;
    private Process? process;
    private Task reading = Task.CompletedTask;
    private TaskCompletionSource toolsChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? ended;

    public override string Server { get; } = $"'{string.Join(' ', [command, .. arguments])}'";

    /// <summary>
    /// A task that completes on the server's next <c>notifications/tools/list_changed</c>, which stdio carries from the
    /// server's start on, or when the server ends.
    /// </summary>
    public override async Task<Task> ToolsChangedAsync(CancellationToken cancellationToken = default)
    {
        await OpenedAsync(cancellationToken).ConfigureAwait(false);
        lock (sync)
        {
            ThrowIfEnded();
            return toolsChanged.Task;
        }
    }

    /// <summary>Closes the server's stdin, which ends it, and stops it if it has not ended within seconds.</summary>
    public override async ValueTask DisposeAsync()
    {
        Process? server;
        lock (sync)
        {
            server = process;
        }

        if (server is not null)
        {
            try
            {
                server.StandardInput.Close();
            }
            catch (IOException)
            {
            }

            using (var ending = new CancellationTokenSource(EndingTimeout))
            {
                try
                {
                    await server.WaitForExitAsync(ending.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    server.Kill(entireProcessTree: true);
                }
            }

            await reading.ConfigureAwait(false);
            server.Dispose();
        }

        writing.Dispose();
    }

    protected override async Task<JsonObject> RequestAsync(string method, JsonObject? parameters, CancellationToken cancellationToken)
    {
        await OpenedAsync(cancellationToken).ConfigureAwait(false);
        return await SendRequestAsync(method, parameters, cancellationToken).ConfigureAwait(false);
    }

    // Starts the server and opens its session once, whoever asks first; a request's cancellation stops its own wait, not
    // the opening, which the next request waits for again.
    private Task OpenedAsync(CancellationToken cancellationToken)
    {
        lock (sync)
        {
            opened ??= OpenAsync();
            return opened.WaitAsync(cancellationToken);
        }
    }

    private async Task OpenAsync()
    {
        var start = new ProcessStartInfo(command, arguments)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Utf8NoBom,
        };
        Process server;
        try
        {
            server = Process.Start(start) ?? throw new McpServerEndedException($"The local server {Server} did not start.");
        }
        catch (Win32Exception ex)
        {
            End($"The local server {Server} could not start: {ex.Message}");
            throw new McpServerEndedException(ended!, ex);
        }

        server.StandardInput.NewLine = "\n";
        lock (sync)
        {
            process = server;
        }

        reading = ReadAsync(server);
        await SendRequestAsync("initialize", InitializeParameters(), CancellationToken.None).ConfigureAwait(false);
        await WriteAsync(Message("notifications/initialized", null, notification: true), CancellationToken.None).ConfigureAwait(false);
    }

    private async Task<JsonObject> SendRequestAsync(string method, JsonObject? parameters, CancellationToken cancellationToken)
    {
        var message = Message(method, parameters);
        var id = message["id"]!.GetValue<int>();
        var answer = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (sync)
        {
            ThrowIfEnded();
            pending[id] = answer;
        }

        // A request cancelled here is cancelled on the server too (notifications/cancelled), which then answers nothing:
        // a wait the runner gives up takes no event and no request of the player with it.
        try
        {
            await WriteAsync(message, cancellationToken).ConfigureAwait(false);
            return Result(method, await answer.Task.WaitAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            try
            {
                await WriteAsync(Message("notifications/cancelled", new JsonObject { ["requestId"] = id }, notification: true), CancellationToken.None).ConfigureAwait(false);
            }
            catch (McpServerEndedException)
            {
            }

            throw;
        }
        finally
        {
            lock (sync)
            {
                pending.Remove(id);
            }
        }
    }

    private async Task WriteAsync(JsonObject message, CancellationToken cancellationToken)
    {
        await writing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StreamWriter input;
            lock (sync)
            {
                ThrowIfEnded();
                input = process!.StandardInput;
            }

            await input.WriteLineAsync(message.ToJsonString().AsMemory(), cancellationToken).ConfigureAwait(false);
            await input.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            throw new McpServerEndedException($"The local server {Server} no longer reads its input: {ex.Message}", ex);
        }
        finally
        {
            writing.Release();
        }
    }

    // Reads the server's stdout until it ends: a response completes its request, tools/list_changed the task of the changes
    // so far. A line that is no JSON-RPC message breaks the protocol: the server is stopped, since a response it garbled
    // would leave its request waiting forever.
    private async Task ReadAsync(Process server)
    {
        string? broken = null;
        try
        {
            while (await server.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                if (ParseLine(line) is not { } message)
                {
                    broken = line;
                    server.Kill(entireProcessTree: true);
                    break;
                }

                if (message["method"] is null && message["id"] is JsonValue id && id.TryGetValue<int>(out var number))
                {
                    TaskCompletionSource<JsonObject>? answer;
                    lock (sync)
                    {
                        pending.Remove(number, out answer);
                    }

                    answer?.TrySetResult(message);
                }
                else if (message["method"]?.GetValue<string>() == ToolsListChanged)
                {
                    TaskCompletionSource last;
                    lock (sync)
                    {
                        last = toolsChanged;
                        toolsChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    }

                    last.TrySetResult();
                }
            }
        }
        catch (IOException)
        {
        }

        await server.WaitForExitAsync().ConfigureAwait(false);
        End(broken is null
            ? $"The local server {Server} ended with exit code {server.ExitCode}."
            : $"The local server {Server} wrote a line that is no MCP message, and was stopped: {broken}");
    }

    private static JsonObject? ParseLine(string line)
    {
        try
        {
            return JsonNode.Parse(line) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Fails each pending request and the wait for the tools to change, once.
    private void End(string reason)
    {
        TaskCompletionSource<JsonObject>[] waiting;
        TaskCompletionSource changed;
        lock (sync)
        {
            if (ended is not null)
            {
                return;
            }

            ended = reason;
            waiting = [.. pending.Values];
            pending.Clear();
            changed = toolsChanged;
        }

        foreach (var answer in waiting)
        {
            answer.TrySetException(new McpServerEndedException(reason));
        }

        changed.TrySetResult();
    }

    private void ThrowIfEnded()
    {
        if (ended is not null)
        {
            throw new McpServerEndedException(ended);
        }
    }
}
