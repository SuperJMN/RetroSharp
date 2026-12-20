namespace RetroSharp.AI.Host.Tests;

using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using RetroSharp.TestSupport;

/// <summary>
/// A RetroArch's network commands on a loopback UDP port, answered as <see cref="RetroArchCommandPort.Answer"/> answers
/// them on <see cref="Memory"/> by core offset, and on it as the CPU bus, unless <paramref name="forcedReadReply"/>
/// answers every read or <paramref name="customHandler"/> answers a command itself. They are answered as they arrive or,
/// with <paramref name="betweenFrames"/>, as RetroArch answers them: all those waiting, once a frame, which
/// <see cref="Frame"/> runs.
/// </summary>
internal sealed class LoopbackRetroArchServer : IAsyncDisposable
{
    private readonly UdpClient udp;
    private readonly CancellationTokenSource cts = new();
    private readonly Task loopTask;
    private readonly string? forcedReadReply;
    private readonly Func<string, IPEndPoint, UdpClient, CancellationToken, Task<bool>>? customHandler;
    private readonly HeadlessEmulatorTransport ram;
    private readonly bool betweenFrames;
    private readonly int? coreRamSize;
    private readonly IReadOnlyList<(int Start, int EndExclusive)>? coreMemoryRanges;
    private readonly string coreMemoryRefusal;
    private readonly bool echoWrites;
    private readonly ConcurrentQueue<(string Reply, IPEndPoint To)> unanswered = new();

    public LoopbackRetroArchServer(
        string? forcedReadReply = null,
        Func<string, IPEndPoint, UdpClient, CancellationToken, Task<bool>>? customHandler = null,
        bool betweenFrames = false,
        int? coreRamSize = null,
        IReadOnlyList<(int Start, int EndExclusive)>? coreMemoryRanges = null,
        string coreMemoryRefusal = "no descriptor for address",
        bool echoWrites = false)
    {
        this.forcedReadReply = forcedReadReply;
        this.customHandler = customHandler;
        this.betweenFrames = betweenFrames;
        this.coreRamSize = coreRamSize;
        this.coreMemoryRanges = coreMemoryRanges;
        this.coreMemoryRefusal = coreMemoryRefusal;
        this.echoWrites = echoWrites;
        ram = new HeadlessEmulatorTransport(
            offset => Memory[offset & 0xFFFF],
            (offset, value) => Memory[offset & 0xFFFF] = (byte)value,
            readBus: offset => Memory[offset & 0xFFFF]);
        udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        Port = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
        loopTask = RunAsync();
    }

    public int Port { get; }

    public byte[] Memory { get; } = new byte[65536];

    public ConcurrentQueue<string> ReceivedCommands { get; } = new();

    /// <summary>The replies sent, in order.</summary>
    public ConcurrentQueue<string> SentReplies { get; } = new();

    /// <summary>
    /// A frame of a server that answers between frames: answers every command waiting, in the order they came or, when
    /// <paramref name="reordered"/>, last first, as a network that reorders datagrams delivers them.
    /// </summary>
    public async Task FrameAsync(bool reordered = false)
    {
        var waiting = new List<(string Reply, IPEndPoint To)>();
        while (unanswered.TryDequeue(out var next))
        {
            waiting.Add(next);
        }

        foreach (var (reply, to) in reordered ? Enumerable.Reverse(waiting) : waiting)
        {
            await SendAsync(reply, to);
        }
    }

    /// <summary>Writes the mailbox header of <see cref="TestFixtures"/>'s game at <paramref name="offset"/>.</summary>
    public void WriteHeader(int offset, ushort buildId = TestFixtures.BuildId)
    {
        Memory[offset] = 0xA1;
        Memory[offset + 1] = 1;
        Memory[offset + 2] = (byte)(buildId & 0xFF);
        Memory[offset + 3] = (byte)(buildId >> 8);
    }

    private async Task RunAsync()
    {
        while (!cts.IsCancellationRequested)
        {
            UdpReceiveResult received;
            try
            {
                received = await udp.ReceiveAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            var cmd = Encoding.ASCII.GetString(received.Buffer).Trim();
            if (customHandler is not null && await customHandler(cmd, received.RemoteEndPoint, udp, cts.Token))
            {
                ReceivedCommands.Enqueue(cmd);
                continue;
            }

            var reply = forcedReadReply is not null
                && (cmd.StartsWith("READ_CORE_RAM ", StringComparison.Ordinal) || cmd.StartsWith("READ_CORE_MEMORY ", StringComparison.Ordinal))
                ? forcedReadReply + "\n"
                : Answer(cmd);
            if (reply is not null && betweenFrames)
            {
                unanswered.Enqueue((reply, received.RemoteEndPoint));
            }

            ReceivedCommands.Enqueue(cmd);
            if (reply is not null && !betweenFrames)
            {
                await SendAsync(reply, received.RemoteEndPoint);
            }
        }
    }

    private string? Answer(string cmd)
    {
        var parts = cmd.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        switch (parts)
        {
            case ["READ_CORE_RAM", var at, var count] when coreRamSize is { } limit:
            {
                var offset = int.Parse(at, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                if (offset + int.Parse(count, CultureInfo.InvariantCulture) > limit)
                {
                    return $"READ_CORE_RAM {offset:X} -1\n";
                }

                break;
            }

            case ["READ_CORE_MEMORY", var at, var count] when coreMemoryRanges is not null:
            {
                var addr = int.Parse(at, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                var len = int.Parse(count, CultureInfo.InvariantCulture);
                if (!InCoreMemory(addr, len))
                {
                    return $"READ_CORE_MEMORY {addr:x} -1 {coreMemoryRefusal}\n";
                }

                break;
            }

            case ["WRITE_CORE_RAM" or "WRITE_CORE_MEMORY", var at, .. var values]:
            {
                var addr = int.Parse(at, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                if (parts[0] == "WRITE_CORE_MEMORY" && coreMemoryRanges is not null && !InCoreMemory(addr, values.Length))
                {
                    return null;
                }

                _ = RetroArchCommandPort.Answer(cmd, ram);
                return echoWrites ? $"{parts[0]} {addr:x} {values.Length}\n" : null;
            }
        }

        return RetroArchCommandPort.Answer(cmd, ram);
    }

    private bool InCoreMemory(int start, int length) =>
        coreMemoryRanges!.Any(range => start >= range.Start && start + length <= range.EndExclusive);

    private async Task SendAsync(string reply, IPEndPoint to)
    {
        SentReplies.Enqueue(reply);
        await udp.SendAsync(Encoding.ASCII.GetBytes(reply), to, cts.Token);
    }

    public async ValueTask DisposeAsync()
    {
        await cts.CancelAsync();
        udp.Dispose();
        try
        {
            await loopTask;
        }
        catch (OperationCanceledException)
        {
        }

        cts.Dispose();
    }
}
