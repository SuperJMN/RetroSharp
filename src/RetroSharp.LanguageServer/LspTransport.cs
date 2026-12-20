using System.Text;
using System.Text.Json.Nodes;

namespace RetroSharp.LanguageServer;

/// <summary>
/// Language Server Protocol base framing: <c>Content-Length</c> headers followed by a UTF-8 JSON body.
/// Writes are serialized so background diagnostics never interleave with responses.
/// </summary>
internal sealed class LspTransport(Stream input, Stream output)
{
    private readonly SemaphoreSlim writeLock = new(1, 1);

    /// <summary>The next message, or null when the client closed the stream.</summary>
    public async Task<JsonObject?> ReadAsync(CancellationToken cancellationToken)
    {
        int? contentLength = null;
        while (true)
        {
            var header = await ReadHeaderLineAsync(cancellationToken);
            if (header is null)
            {
                return null;
            }

            if (header.Length == 0)
            {
                break;
            }

            var separator = header.IndexOf(':');
            if (separator > 0 && header[..separator].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                contentLength = int.Parse(header[(separator + 1)..].Trim(), System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        if (contentLength is not { } length)
        {
            throw new InvalidDataException("LSP message without Content-Length header.");
        }

        var body = new byte[length];
        await input.ReadExactlyAsync(body, cancellationToken);
        return JsonNode.Parse(body) as JsonObject
            ?? throw new InvalidDataException("LSP message body is not a JSON object.");
    }

    public async Task WriteAsync(JsonObject message, CancellationToken cancellationToken = default)
    {
        message["jsonrpc"] = "2.0";
        var body = Encoding.UTF8.GetBytes(message.ToJsonString());
        var header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
        await writeLock.WaitAsync(cancellationToken);
        try
        {
            await output.WriteAsync(header, cancellationToken);
            await output.WriteAsync(body, cancellationToken);
            await output.FlushAsync(cancellationToken);
        }
        finally
        {
            writeLock.Release();
        }
    }

    private async Task<string?> ReadHeaderLineAsync(CancellationToken cancellationToken)
    {
        var bytes = new List<byte>();
        var buffer = new byte[1];
        while (true)
        {
            if (await input.ReadAsync(buffer, cancellationToken) == 0)
            {
                return bytes.Count == 0 ? null : throw new EndOfStreamException("LSP stream ended inside a header.");
            }

            if (buffer[0] == '\n')
            {
                return Encoding.ASCII.GetString(bytes.ToArray()).TrimEnd('\r');
            }

            bytes.Add(buffer[0]);
        }
    }
}
