namespace RetroSharp.AI.Host;

/// <summary>
/// The RAM of a ROM running on an emulator in the same process, read and written byte by byte through its CPU bus
/// addresses: the headless stand-in for <see cref="RetroArchUdpConnection"/>, through which the host drives a ROM on a
/// target's test machine (the tests, <c>RetroSharp.Timeline</c>). <paramref name="onHostWrite"/> runs after each
/// write of the host. <paramref name="readBus"/>, when given, reads any byte of the CPU bus, as RetroArch's
/// <c>READ_CORE_MEMORY</c> does on a core that maps it (Gambatte); without it the console refuses to read the bus, as
/// PicoDrive does. <paramref name="readFrame"/>, when given, is the frame the emulator shows, as RetroArch posts it on
/// <c>AI_SERVICE</c>; without it the console gives no frame. As a console's connection, it gives every game this memory,
/// by bus addresses.
/// </summary>
public sealed class HeadlessEmulatorTransport(
    Func<int, int> readByte,
    Action<int, int> writeByte,
    Action? onHostWrite = null,
    Func<int, int>? readBus = null,
    Func<AIFrame>? readFrame = null)
    : IEmulatorMemoryTransport, IEmulatorConnection
{
    /// <summary>The answer of a headless console given no frame reader.</summary>
    public const string NoFrame = "the headless console gives no frame";

    public Task<AIFrameRead> ReadFrameAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(readFrame is null ? AIFrameRead.Refused(NoFrame) : AIFrameRead.Given(readFrame()));
    }

    /// <summary>The answer of a headless console given no bus reader.</summary>
    public const string NoBus = "the headless console gives no memory outside its RAM";

    public Task<string> PingAsync(CancellationToken cancellationToken = default) => Task.FromResult("headless-emulator");

    public IReadOnlyList<AIGameMemory> Memories(AIManifest manifest) => [new("bus", this)];

    public Task<byte[]> ReadRamAsync(ushort cpuAddress, int length, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Read(readByte, cpuAddress, length));
    }

    /// <summary>The ranges, read in one call, so as one snapshot, through the bus reader; refused without one.</summary>
    public Task<AIBusRead> ReadBusAsync(IReadOnlyList<AIBusRange> ranges, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(readBus is not null || ranges.Count == 0
            ? AIBusRead.Given([.. ranges.Select(range => Read(readBus!, range.Start, range.Length))])
            : AIBusRead.Refused(ranges[0], NoBus));
    }

    public Task WriteRamAsync(ushort cpuAddress, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var span = data.Span;
        for (var i = 0; i < span.Length; i++)
        {
            writeByte(cpuAddress + i, span[i]);
        }

        onHostWrite?.Invoke();
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static byte[] Read(Func<int, int> read, int address, int length)
    {
        var bytes = new byte[length];
        for (var i = 0; i < length; i++)
        {
            bytes[i] = (byte)read(address + i);
        }

        return bytes;
    }
}
