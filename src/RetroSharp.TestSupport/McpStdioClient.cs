namespace RetroSharp.TestSupport;

using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using RetroSharp.AI.Host;
using RetroSharp.AI.Mcp;

/// <summary>
/// Talks to an <see cref="McpSessionHandler"/> through <see cref="McpStdioServer.RunAsync"/>, the entry point the
/// MCP server runs, over a pipe pair: one newline-delimited JSON-RPC message per line each way. The server's
/// notifications, which it sends when it chooses, are read apart from the responses (<see cref="NextNotificationAsync"/>).
/// </summary>
internal sealed class McpStdioClient : IAsyncDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly AnonymousPipeServerStream requestOut = new(PipeDirection.Out);
    private readonly AnonymousPipeClientStream requestIn;
    private readonly AnonymousPipeServerStream responseIn = new(PipeDirection.In);
    private readonly AnonymousPipeClientStream responseOut;
    private readonly StreamWriter writer;
    private readonly StreamReader reader;
    private readonly CancellationTokenSource stop = new();
    private readonly Task server;
    private readonly Channel<JsonObject> responses = Channel.CreateUnbounded<JsonObject>();
    private readonly Channel<string> notifications = Channel.CreateUnbounded<string>();
    private readonly Task reading;

    public McpStdioClient(McpSessionHandler handler)
    {
        requestIn = new AnonymousPipeClientStream(PipeDirection.In, requestOut.ClientSafePipeHandle);
        responseOut = new AnonymousPipeClientStream(PipeDirection.Out, responseIn.ClientSafePipeHandle);
        writer = new StreamWriter(requestOut, Utf8NoBom) { AutoFlush = true };
        reader = new StreamReader(responseIn, Utf8NoBom);
        server = McpStdioServer.RunAsync(requestIn, responseOut, handler, stop.Token);
        reading = ReadLinesAsync();
    }

    /// <summary>
    /// A client of a host serving <paramref name="runtime"/>'s game on <paramref name="connection"/>, scoped to
    /// <paramref name="role"/>: the console of a catalog holding that game's bundle, which serves the runtime once it reads
    /// the game's mailbox header there (<see cref="ConsoleAsync"/>).
    /// </summary>
    public static async Task<McpStdioClient> ServeAsync(AIHostRuntime runtime, IEmulatorConnection connection, string? role = null) =>
        new(new McpSessionHandler(await ConsoleAsync(runtime, connection), role));

    /// <summary>
    /// The console of a catalog holding <paramref name="runtime"/>'s game alone, on <paramref name="connection"/>, which
    /// serves the runtime once it reads the game's mailbox header there: here, when the header is there already, and
    /// otherwise at the first request that needs the game.
    /// </summary>
    public static async Task<AIConsole> ConsoleAsync(AIHostRuntime runtime, IEmulatorConnection connection)
    {
        var console = new AIConsole(
            new AIGameCatalog([new AIGameBundle(runtime.AssetsRoot, runtime.Manifest)]),
            connection,
            (_, _) => runtime);
        await console.GameAsync();
        return console;
    }

    /// <summary>Sends one message (a request or a notification) without waiting for a response.</summary>
    public Task SendAsync(string message) => writer.WriteLineAsync(message);

    /// <summary>Reads the next response the server writes.</summary>
    public async Task<JsonObject> ReadResponseAsync()
    {
        if (!await responses.Reader.WaitToReadAsync())
        {
            throw new InvalidOperationException("The MCP server closed its output before responding.");
        }

        return await responses.Reader.ReadAsync();
    }

    /// <summary>The method of the next notification the server sends.</summary>
    public async Task<string> NextNotificationAsync() => await notifications.Reader.ReadAsync();

    /// <summary>Sends a request and reads its response.</summary>
    public async Task<JsonObject> RequestAsync(string request)
    {
        await SendAsync(request);
        return await ReadResponseAsync();
    }

    /// <summary>
    /// Closes the server's input, cancels the requests still pending (which then send no response, as a cancelled
    /// request does), waits for the server to end, and releases the pipes.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await writer.DisposeAsync();
        await stop.CancelAsync();
        await server;
        await responseOut.DisposeAsync();
        await reading;
        stop.Dispose();
        reader.Dispose();
        await requestIn.DisposeAsync();
    }

    // Sorts each line the server writes: a message with a method and no id is a notification, any other a response.
    private async Task ReadLinesAsync()
    {
        while (await reader.ReadLineAsync() is { } line)
        {
            var message = JsonNode.Parse(line)!.AsObject();
            if (!message.ContainsKey("id") && message["method"]?.GetValue<string>() is { } method)
            {
                notifications.Writer.TryWrite(method);
            }
            else
            {
                responses.Writer.TryWrite(message);
            }
        }

        responses.Writer.Complete();
        notifications.Writer.Complete();
    }
}
