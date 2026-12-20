namespace RetroSharp.AI.Mcp;

using System.Text;
using System.Text.Json.Nodes;

/// <summary>
/// Newline-delimited UTF-8 JSON-RPC 2.0 MCP transport over stdio (or any duplex stream pair) of one
/// <see cref="McpSession"/>: it dispatches pending async requests concurrently while serializing stdout writes, and writes
/// no response for a request the session cancelled.
/// </summary>
public static class McpStdioServer
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static async Task RunAsync(
        Stream input,
        Stream output,
        McpSessionHandler handler,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(handler);

        using var reader = new StreamReader(input, Utf8NoBom, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
        using var writeLock = new SemaphoreSlim(1, 1);
        var session = new McpSession(handler);
        var pendingTasks = new List<Task>();
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var notifying = NotifyListChangesAsync(session.ListChangesAsync(reading.Token), output, writeLock, reading.Token);

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                string? line;
                try
                {
                    line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (IOException)
                {
                    break;
                }

                if (line is null)
                {
                    break;
                }

                var trimmed = line.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }

                var handleTask = session.HandleAsync(McpJsonRpcEnvelope.Parse(trimmed), cancellationToken);
                if (handleTask.IsCompleted)
                {
                    await CompleteAsync(handleTask, output, writeLock, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    pendingTasks.RemoveAll(t => t.IsCompleted);
                    pendingTasks.Add(CompleteAsync(handleTask, output, writeLock, cancellationToken));
                }
            }
        }
        finally
        {
            await reading.CancelAsync().ConfigureAwait(false);
            await notifying.ConfigureAwait(false);
            if (pendingTasks.Count > 0)
            {
                await Task.WhenAll(pendingTasks).ConfigureAwait(false);
            }
        }
    }

    // Writes the session's list-change notifications until the client is gone.
    private static async Task NotifyListChangesAsync(
        IAsyncEnumerable<JsonObject> changes,
        Stream output,
        SemaphoreSlim writeLock,
        CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var notification in changes.ConfigureAwait(false))
            {
                await WriteAsync(notification, output, writeLock, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private static async Task CompleteAsync(
        Task<JsonObject?> handleTask,
        Stream output,
        SemaphoreSlim writeLock,
        CancellationToken serverToken)
    {
        if (await handleTask.ConfigureAwait(false) is { } response)
        {
            await WriteAsync(response, output, writeLock, serverToken).ConfigureAwait(false);
        }
    }

    private static async Task WriteAsync(
        JsonObject message,
        Stream output,
        SemaphoreSlim writeLock,
        CancellationToken serverToken)
    {
        var bytes = Utf8NoBom.GetBytes(message.ToJsonString() + "\n");
        await writeLock.WaitAsync(serverToken).ConfigureAwait(false);
        try
        {
            await output.WriteAsync(bytes, serverToken).ConfigureAwait(false);
            await output.FlushAsync(serverToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
        }
        catch (OperationCanceledException) when (serverToken.IsCancellationRequested)
        {
        }
        finally
        {
            writeLock.Release();
        }
    }
}
