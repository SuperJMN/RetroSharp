namespace RetroSharp.AI.Host;

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

/// <summary>
/// How CPU bus addresses from a game's manifest map to RetroArch network commands:
/// <c>READ_CORE_RAM</c>/<c>WRITE_CORE_RAM</c> by region-relative offset or bus address, or
/// <c>READ_CORE_MEMORY</c>/<c>WRITE_CORE_MEMORY</c> by CPU bus address.
/// </summary>
public enum RetroArchAddressingMode
{
    /// <summary>
    /// Each way below, region-relative then bus-addressed <c>READ_CORE_RAM</c> then <c>READ_CORE_MEMORY</c>, as
    /// <see cref="AIGameCatalog.RecognizeAsync"/> tries them: the game is served in the way its mailbox header was read in.
    /// </summary>
    Auto,
    /// <summary>Pass 16-bit CPU bus addresses directly to <c>READ_CORE_RAM</c>/<c>WRITE_CORE_RAM</c> without subtracting <c>region.busStart</c>.</summary>
    BusAddress,
    /// <summary>Subtract the containing manifest <c>region.busStart</c> for 0-based <c>READ_CORE_RAM</c>/<c>WRITE_CORE_RAM</c> cores (e.g. Gambatte WRAM, PicoDrive RAM).</summary>
    RegionZeroBased,
    /// <summary>Pass 16-bit CPU bus addresses directly to <c>READ_CORE_MEMORY</c>/<c>WRITE_CORE_MEMORY</c> (e.g. FCEUmm across internal RAM and cartridge PRG-RAM).</summary>
    CoreMemory,
}

internal static class RetroArchAddressingModes
{
    private static readonly (string Name, RetroArchAddressingMode Mode)[] All =
    [
        ("auto", RetroArchAddressingMode.Auto),
        ("bus", RetroArchAddressingMode.BusAddress),
        ("region", RetroArchAddressingMode.RegionZeroBased),
        ("core-memory", RetroArchAddressingMode.CoreMemory),
    ];

    internal static string NameOf(RetroArchAddressingMode mode) =>
        All.First(entry => entry.Mode == mode).Name;

    internal static bool TryParse(string value, out RetroArchAddressingMode mode)
    {
        var normalized = value.Trim();
        foreach (var entry in All)
        {
            if (string.Equals(entry.Name, normalized, StringComparison.OrdinalIgnoreCase))
            {
                mode = entry.Mode;
                return true;
            }
        }

        mode = RetroArchAddressingMode.Auto;
        return false;
    }

    internal static string ExpectedList =>
        string.Join(", ", All[..^1].Select(entry => $"'{entry.Name}'")) + $", or '{All[^1].Name}'";
}

public sealed record RetroArchUdpOptions
{
    public string Host { get; init; } = "127.0.0.1";

    public int Port { get; init; } = 55355;

    public RetroArchAddressingMode AddressingMode { get; init; } = RetroArchAddressingMode.Auto;

    public int WriteChunkSize { get; init; } = 36;

    public TimeSpan WriteChunkDelay { get; init; } = TimeSpan.FromMilliseconds(4);

    /// <summary>How long the connection waits for each answer; zero, or less, waits with no deadline.</summary>
    public TimeSpan ReceiveTimeout { get; init; } = TimeSpan.FromMilliseconds(800);

    /// <summary>
    /// The TCP port the connection listens on for the frames this RetroArch posts (its AI Service, whose
    /// <c>ai_service_url</c> names this host and port); null to listen for none, and read no frame.
    /// </summary>
    public int? FramePort { get; init; }
}

/// <summary>
/// A RetroArch's Network Command Interface over UDP, one console's connection: <c>VERSION</c>, <c>READ_CORE_RAM</c> and
/// chunked <c>WRITE_CORE_RAM</c> by core offset, and <c>READ_CORE_MEMORY</c> and chunked <c>WRITE_CORE_MEMORY</c> by CPU
/// bus address, one exchange at a time.
/// With a <see cref="RetroArchUdpOptions.FramePort"/> it also reads the frame (#4465): <c>AI_SERVICE</c> makes a RetroArch
/// whose AI Service is on post its core's frame, a PNG, to the URL its settings name, which is this connection's listener.
/// A game's memory on it (<see cref="Memories"/>) translates the manifest's CPU bus addresses in one
/// <see cref="RetroArchAddressingMode"/>.
/// </summary>
public sealed class RetroArchUdpConnection : IEmulatorConnection, IAsyncDisposable
{
    private const string ReadCoreRam = "READ_CORE_RAM";
    private const string ReadCoreMemory = "READ_CORE_MEMORY";
    private const string WriteCoreRam = "WRITE_CORE_RAM";
    private const string WriteCoreMemory = "WRITE_CORE_MEMORY";
    private const string AIService = "AI_SERVICE";
    private static readonly string[] EchoingVerbs = [ReadCoreRam, ReadCoreMemory, WriteCoreRam, WriteCoreMemory];

    // The most bytes of a post the listener reads: a frame of these consoles is a few kilobytes.
    private const int MaxPostBytes = 4 * 1024 * 1024;

    // The answer to every post: no image, sound or text to show, and no button to press, which RetroArch takes in silence.
    private static readonly byte[] NothingToShow = Encoding.ASCII.GetBytes("{\"press\":\"\"}");

    /// <summary>
    /// The most bytes one <c>READ_CORE_MEMORY</c> asks for: its answer, <c>READ_CORE_MEMORY ffff</c>, three characters a
    /// byte and a newline, is at most 1,222 bytes, so one datagram that no Ethernet link fragments.
    /// </summary>
    private const int BusReadChunk = 400;

    private readonly RetroArchUdpOptions options;
    private readonly IAIHostClock clock;
    private readonly UdpClient udp;
    private readonly IPEndPoint remoteEndPoint;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly HttpListener? frames;
    private readonly SemaphoreSlim frameGate = new(1, 1);
    private TaskCompletionSource<AIFrameRead>? awaitedFrame;
    private bool disposed;

    public RetroArchUdpConnection(RetroArchUdpOptions? options = null, IAIHostClock? clock = null)
    {
        this.options = options ?? new RetroArchUdpOptions();
        this.clock = clock ?? SystemAIHostClock.Instance;

        if (this.options.WriteChunkSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "WriteChunkSize must be positive.");
        }

        if (this.options.Port is <= 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Port must be between 1 and 65535.");
        }

        var address = ResolveHostAddress(this.options.Host);
        remoteEndPoint = new IPEndPoint(address, this.options.Port);
        udp = new UdpClient(address.AddressFamily);
        if (this.options.FramePort is { } framePort)
        {
            if (framePort is <= 0 or > 65535)
            {
                throw new ArgumentOutOfRangeException(nameof(options), "FramePort must be between 1 and 65535.");
            }

            frames = new HttpListener();
            frames.Prefixes.Add(string.Create(CultureInfo.InvariantCulture, $"http://*:{framePort}/"));
            try
            {
                frames.Start();
            }
            catch (HttpListenerException ex)
            {
                udp.Dispose();
                throw new AITransportException($"Cannot listen on port {framePort} for the frames of the RetroArch at {remoteEndPoint}: {ex.Message}", ex);
            }

            _ = ServeFramesAsync(frames);
        }
    }

    /// <summary>
    /// The game's memory in the addressing mode the options give or, for <see cref="RetroArchAddressingMode.Auto"/>,
    /// region-relative then bus-addressed <c>READ_CORE_RAM</c> then <c>READ_CORE_MEMORY</c>; region-relative is skipped
    /// when the mailbox's region starts at 0, where both <c>READ_CORE_RAM</c> offsets coincide.
    /// </summary>
    public IReadOnlyList<AIGameMemory> Memories(AIManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        RetroArchAddressingMode[] modes = options.AddressingMode switch
        {
            RetroArchAddressingMode.Auto when manifest.GetRegion(manifest.Protocol.Region).BusStart == 0
                => [RetroArchAddressingMode.BusAddress, RetroArchAddressingMode.CoreMemory],
            RetroArchAddressingMode.Auto
                => [RetroArchAddressingMode.RegionZeroBased, RetroArchAddressingMode.BusAddress, RetroArchAddressingMode.CoreMemory],
            var mode => [mode],
        };

        return [.. modes.Select(mode => new AIGameMemory(
            RetroArchAddressingModes.NameOf(mode),
            new GameMemory(this, manifest, mode)))];
    }

    public async Task<string> PingAsync(CancellationToken cancellationToken = default) =>
        (await ExchangeAsync([new Question("VERSION", Echo: null)], cancellationToken).ConfigureAwait(false))[0];

    public ValueTask DisposeAsync()
    {
        if (!disposed)
        {
            disposed = true;
            frames?.Close();
            frameGate.Dispose();
            udp.Dispose();
            gate.Dispose();
        }

        return ValueTask.CompletedTask;
    }

    // The frame RetroArch posts when asked: AI_SERVICE, which it answers with no datagram, then the post, within the
    // receive timeout. One look at a time. A post that comes after its look gave up is the next look's, a frame older.
    private async Task<AIFrameRead> ReadFrameAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (frames is null)
        {
            return AIFrameRead.Refused($"the host listens for no frame of the RetroArch at {remoteEndPoint} (it was given no frame port)");
        }

        await frameGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var posted = new TaskCompletionSource<AIFrameRead>(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref awaitedFrame, posted);
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await SendAsync(AIService, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                gate.Release();
            }

            try
            {
                return options.ReceiveTimeout > TimeSpan.Zero && options.ReceiveTimeout != Timeout.InfiniteTimeSpan
                    ? await posted.Task.WaitAsync(options.ReceiveTimeout, cancellationToken).ConfigureAwait(false)
                    : await posted.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return AIFrameRead.Refused(string.Create(
                    CultureInfo.InvariantCulture,
                    $"the RetroArch at {remoteEndPoint} posted no frame within {options.ReceiveTimeout.TotalMilliseconds:0} ms of {AIService}; its AI Service needs ai_service_enable = \"true\", ai_service_pause = \"false\" and ai_service_url = \"http://<this host>:{options.FramePort}/\""));
            }
        }
        finally
        {
            Volatile.Write(ref awaitedFrame, null);
            frameGate.Release();
        }
    }

    // Answers each post, one at a time, until the listener closes.
    private async Task ServeFramesAsync(HttpListener listener)
    {
        while (true)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
            {
                return;
            }

            try
            {
                await AnswerPostAsync(context).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException)
            {
                // The poster hung up: nothing to answer.
            }
        }
    }

    // A post of the console's RetroArch is its frame, for the look that waits for one, if any (the player's own hotkey
    // posts too), and is answered with nothing to show. Anything else is refused.
    private async Task AnswerPostAsync(HttpListenerContext context)
    {
        var (request, response) = (context.Request, context.Response);
        var from = request.RemoteEndPoint.Address;
        from = from.IsIPv4MappedToIPv6 ? from.MapToIPv4() : from;
        var status = !from.Equals(remoteEndPoint.Address) ? HttpStatusCode.Forbidden
            : request.HttpMethod != "POST" ? HttpStatusCode.MethodNotAllowed
            : request.ContentLength64 is < 0 or > MaxPostBytes ? HttpStatusCode.RequestEntityTooLarge
            : HttpStatusCode.OK;
        response.StatusCode = (int)status;
        try
        {
            if (status == HttpStatusCode.OK)
            {
                var body = new byte[request.ContentLength64];
                await request.InputStream.ReadExactlyAsync(body).ConfigureAwait(false);
                Volatile.Read(ref awaitedFrame)?.TrySetResult(PostedFrame(body));
                response.ContentType = "application/json";
                response.ContentLength64 = NothingToShow.Length;
                await response.OutputStream.WriteAsync(NothingToShow).ConfigureAwait(false);
            }
        }
        finally
        {
            response.Close();
        }
    }

    // The frame of a post's body: JSON whose "image" is the frame as a base64 PNG.
    private static AIFrameRead PostedFrame(ReadOnlySpan<byte> body)
    {
        byte[] png;
        try
        {
            var reader = new Utf8JsonReader(body);
            using var posted = JsonDocument.ParseValue(ref reader);
            png = posted.RootElement.ValueKind == JsonValueKind.Object
                && posted.RootElement.TryGetProperty("image", out var image)
                && image.ValueKind == JsonValueKind.String
                    ? image.GetBytesFromBase64()
                    : throw new FormatException("it holds no \"image\"");
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return AIFrameRead.Refused($"RetroArch's post is not a frame: {ex.Message}");
        }

        try
        {
            var read = AIPng.Read(png, why => new FormatException($"its image {why}"));
            return AIFrameRead.Given(new AIFrame(read.Width, read.Height, [.. read.Pixels.Select(pixel => pixel & 0xFFFFFF)]));
        }
        catch (FormatException ex)
        {
            return AIFrameRead.Refused($"RetroArch's post is not a frame: {ex.Message}");
        }
    }

    // The bytes of range, read with READ_CORE_RAM at offset, or, as data, the console's refusal of it, by the same rule as
    // ReadBusAsync: an answer of -1, or of fewer bytes than asked.
    private async Task<AIBusRead> ReadCoreRamAsync(AIBusRange range, int offset, CancellationToken cancellationToken)
    {
        var command = string.Create(CultureInfo.InvariantCulture, $"{ReadCoreRam} {offset:X} {range.Length}");
        var answer = (await ExchangeAsync([new Question(command, new CommandEcho(ReadCoreRam, offset))], cancellationToken)
            .ConfigureAwait(false))[0];
        return ParseReadReply(ReadCoreRam, answer, offset, range.Length) is { } bytes && bytes.Length == range.Length
            ? AIBusRead.Given([bytes])
            : AIBusRead.Refused(range, answer);
    }

    // The ranges as one burst of READ_CORE_MEMORY, BusReadChunk bytes or fewer each. An answer of -1, or of fewer bytes
    // than asked (RetroArch ends a read at the end of the core's memory descriptor), is the console's refusal of the range.
    private async Task<AIBusRead> ReadBusAsync(IReadOnlyList<AIBusRange> ranges, CancellationToken cancellationToken)
    {
        foreach (var range in ranges)
        {
            if (range.Length < 0 || range.Start + range.Length > 65536)
            {
                throw new ArgumentOutOfRangeException(nameof(ranges), $"Bus range [0x{range.Start:X4}, +{range.Length}) exceeds 16-bit address space.");
            }
        }

        // An answer is matched to its read by the address it echoes, so no two reads of a burst may start at one address.
        var ordered = ranges.Where(range => range.Length > 0).OrderBy(range => range.Start).ToArray();
        for (var i = 1; i < ordered.Length; i++)
        {
            if (ordered[i].Start < ordered[i - 1].Start + ordered[i - 1].Length)
            {
                throw new ArgumentException(
                    $"Bus ranges [0x{ordered[i - 1].Start:X4}, +{ordered[i - 1].Length}) and [0x{ordered[i].Start:X4}, +{ordered[i].Length}) overlap: read their union once.",
                    nameof(ranges));
            }
        }

        var chunks = ranges
            .SelectMany((range, index) => Enumerable.Range(0, (range.Length + BusReadChunk - 1) / BusReadChunk)
                .Select(chunk => (Range: index, Start: range.Start + (chunk * BusReadChunk), Length: Math.Min(BusReadChunk, range.Length - (chunk * BusReadChunk)))))
            .ToArray();
        var answers = chunks.Length == 0
            ? []
            : await ExchangeAsync(
                [.. chunks.Select(chunk => new Question(
                    string.Create(CultureInfo.InvariantCulture, $"{ReadCoreMemory} {chunk.Start:X} {chunk.Length}"),
                    new CommandEcho(ReadCoreMemory, chunk.Start)))],
                cancellationToken).ConfigureAwait(false);
        var bytes = ranges.Select(range => new byte[range.Length]).ToArray();
        for (var i = 0; i < chunks.Length; i++)
        {
            var (index, start, length) = chunks[i];
            if (ParseReadReply(ReadCoreMemory, answers[i], start, length) is not { } read || read.Length < length)
            {
                return AIBusRead.Refused(ranges[index], answers[i]);
            }

            read.CopyTo(bytes[index], start - ranges[index].Start);
        }

        return AIBusRead.Given(bytes);
    }

    private async Task WriteAsync(string verb, int offset, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var chunkSize = options.WriteChunkSize;
            for (var i = 0; i < data.Length; i += chunkSize)
            {
                var slice = data.Slice(i, Math.Min(chunkSize, data.Length - i)).Span;
                await SendAsync(BuildWriteCommand(verb, offset + i, slice), cancellationToken).ConfigureAwait(false);
                await clock.DelayAsync(options.WriteChunkDelay, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// The bytes of a <paramref name="verb"/> answer (<c>READ_CORE_RAM</c> or <c>READ_CORE_MEMORY</c>) for
    /// <paramref name="expectedOffset"/>, up to <paramref name="expectedLength"/> of them and fewer when the answer holds
    /// fewer; null when it is the refusal <c>-1</c>. Throws on a reply that is no such answer.
    /// </summary>
    internal static byte[]? ParseReadReply(string verb, string reply, int expectedOffset, int expectedLength)
    {
        var tokens = reply.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 3 || !string.Equals(tokens[0], verb, StringComparison.Ordinal))
        {
            throw new AITransportException($"Unexpected RetroArch {verb} reply: '{reply}'.");
        }

        if (!int.TryParse(tokens[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var returnedOffset)
            || returnedOffset != expectedOffset)
        {
            throw new AITransportException(
                $"RetroArch {verb} address mismatch: expected 0x{expectedOffset:X}, got '{tokens[1]}'.");
        }

        if (string.Equals(tokens[2], "-1", StringComparison.Ordinal))
        {
            return null;
        }

        var result = new byte[Math.Min(tokens.Length - 2, expectedLength)];
        for (var i = 0; i < result.Length; i++)
        {
            if (!byte.TryParse(tokens[2 + i], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsed))
            {
                throw new AITransportException($"Invalid hex byte '{tokens[2 + i]}' in RetroArch {verb} reply.");
            }

            result[i] = parsed;
        }

        return result;
    }

    internal static string BuildWriteCommand(string verb, int offset, ReadOnlySpan<byte> data)
    {
        var builder = new StringBuilder(verb.Length + 6 + (data.Length * 3));
        builder.Append(CultureInfo.InvariantCulture, $"{verb} {offset:X}");
        for (var i = 0; i < data.Length; i++)
        {
            builder.Append(' ');
            builder.Append(CultureInfo.InvariantCulture, $"{data[i]:X2}");
        }

        return builder.ToString();
    }

    // One exchange, alone on the connection: drains the datagrams waiting, sends every question, all before any answer
    // is awaited, as RetroArch answers every datagram waiting once a frame, and receives until each has its answer, within
    // the receive timeout.
    private async Task<string[]> ExchangeAsync(IReadOnlyList<Question> questions, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var answers = new string?[questions.Count];
        try
        {
            DrainPendingDatagrams();
            foreach (var question in questions)
            {
                await SendAsync(question.Command, cancellationToken).ConfigureAwait(false);
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (options.ReceiveTimeout > TimeSpan.Zero && options.ReceiveTimeout != Timeout.InfiniteTimeSpan)
            {
                timeoutCts.CancelAfter(options.ReceiveTimeout);
            }

            for (var waiting = questions.Count; waiting > 0;)
            {
                var received = await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
                var text = Encoding.ASCII.GetString(received.Buffer).Trim();
                if (Answered(text, questions, answers) is { } answered)
                {
                    answers[answered] = text;
                    waiting--;
                }
            }

            return answers!;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            var unanswered = questions.Where((_, i) => answers[i] is null).ToArray();
            var others = unanswered.Length > 1 ? $" and {unanswered.Length - 1} other command(s)" : "";
            throw new AITransportException(
                $"Timed out waiting for RetroArch UDP reply to '{unanswered[0].Command}'{others} from {remoteEndPoint}.", ex);
        }
        catch (SocketException ex)
        {
            throw new AITransportException($"RetroArch UDP socket error on '{questions[0].Command}': {ex.Message}", ex);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task SendAsync(string command, CancellationToken cancellationToken)
    {
        try
        {
            await udp.SendAsync(Encoding.ASCII.GetBytes(command + "\n"), remoteEndPoint, cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException ex)
        {
            throw new AITransportException($"RetroArch UDP socket error on '{command}': {ex.Message}", ex);
        }
    }

    private void DrainPendingDatagrams()
    {
        var anyAddress = remoteEndPoint.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any;
        while (udp.Available > 0)
        {
            var sender = new IPEndPoint(anyAddress, 0);
            udp.Receive(ref sender);
        }
    }

    // The question still waiting that a reply answers, or null when it answers none. RetroArch answers READ_CORE_RAM and
    // READ_CORE_MEMORY, and newer builds also WRITE_CORE_RAM and WRITE_CORE_MEMORY, by echoing the command's verb and
    // offset: an echo answers the first question waiting with that echo, or, when its offset does not parse, with that verb,
    // which reports it; an echo of no question waiting is a late answer to another command that the drain missed, and is
    // skipped. Any other reply, such as VERSION's, answers the first question waiting, which reports it unless it awaits no
    // echo.
    private static int? Answered(string reply, IReadOnlyList<Question> questions, string?[] answers)
    {
        var waiting = Enumerable.Range(0, questions.Count).Where(i => answers[i] is null);
        var tokens = reply.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 2 || !EchoingVerbs.Contains(tokens[0]))
        {
            return waiting.First();
        }

        var echoes = waiting.Where(i => questions[i].Echo?.Verb == tokens[0]);
        return int.TryParse(tokens[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var offset)
            ? echoes.Where(i => questions[i].Echo!.Value.Offset == offset).Cast<int?>().FirstOrDefault()
            : echoes.Cast<int?>().FirstOrDefault();
    }

    // A command and, when RetroArch's answer to it starts with one, the echo it starts with.
    private readonly record struct Question(string Command, CommandEcho? Echo);

    // The verb and offset with which RetroArch's answer to a command starts.
    private readonly record struct CommandEcho(string Verb, int Offset);

    private static IPAddress ResolveHostAddress(string host)
    {
        if (IPAddress.TryParse(host, out var parsed))
        {
            return parsed;
        }

        var addresses = Dns.GetHostAddresses(host);
        var ipv4 = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
        return ipv4 ?? addresses.FirstOrDefault()
            ?? throw new AITransportException($"Could not resolve host '{host}'.");
    }

    // A game's memory on the connection: the manifest's CPU bus addresses, as offsets in one addressing mode. The
    // connection owns the socket.
    private sealed class GameMemory(RetroArchUdpConnection connection, AIManifest manifest, RetroArchAddressingMode mode)
        : IEmulatorMemoryTransport
    {
        public Task<string> PingAsync(CancellationToken cancellationToken = default) => connection.PingAsync(cancellationToken);

        public async Task<byte[]> ReadRamAsync(ushort cpuAddress, int length, CancellationToken cancellationToken = default)
        {
            if (length < 0 || cpuAddress + length > 65536)
            {
                throw new ArgumentOutOfRangeException(nameof(length), $"RAM range [0x{cpuAddress:X4}, +{length}) exceeds 16-bit address space.");
            }

            if (length == 0)
            {
                return [];
            }

            // A refusal throws with it: the console's core holds no such memory, as one of another target does.
            var range = new AIBusRange(cpuAddress, length);
            var read = mode == RetroArchAddressingMode.CoreMemory
                ? await connection.ReadBusAsync([range], cancellationToken).ConfigureAwait(false)
                : await connection.ReadCoreRamAsync(range, Offset(cpuAddress, length), cancellationToken).ConfigureAwait(false);
            return read.Refusal is { } refusal
                ? throw new AITransportException(
                    $"RetroArch refused {(mode == RetroArchAddressingMode.CoreMemory ? ReadCoreMemory : ReadCoreRam)} request: '{refusal.Answer}'.",
                    refusal)
                : read.Ranges[0];
        }

        public async Task WriteRamAsync(ushort cpuAddress, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
        {
            if (cpuAddress + data.Length > 65536)
            {
                throw new ArgumentOutOfRangeException(nameof(data), $"RAM range [0x{cpuAddress:X4}, +{data.Length}) exceeds 16-bit address space.");
            }

            if (data.Length > 0)
            {
                var verb = mode == RetroArchAddressingMode.CoreMemory ? WriteCoreMemory : WriteCoreRam;
                await connection.WriteAsync(verb, Offset(cpuAddress, data.Length), data, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>The ranges by bus address, whatever the addressing mode of the RAM: <c>READ_CORE_MEMORY</c> takes them so.</summary>
        public Task<AIBusRead> ReadBusAsync(IReadOnlyList<AIBusRange> ranges, CancellationToken cancellationToken = default) =>
            connection.ReadBusAsync(ranges, cancellationToken);

        public Task<AIFrameRead> ReadFrameAsync(CancellationToken cancellationToken = default) => connection.ReadFrameAsync(cancellationToken);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private int Offset(ushort cpuAddress, int length)
        {
            if (mode is RetroArchAddressingMode.BusAddress or RetroArchAddressingMode.CoreMemory)
            {
                return cpuAddress;
            }

            var region = manifest.FindRegionContaining(cpuAddress, length)
                ?? throw new AITransportException(
                    $"CPU address range [0x{cpuAddress:X4}, +{length}) does not fall inside any declared manifest memory region.");
            return cpuAddress - region.BusStart;
        }
    }
}
