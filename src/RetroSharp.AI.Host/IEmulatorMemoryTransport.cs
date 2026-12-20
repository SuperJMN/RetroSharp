namespace RetroSharp.AI.Host;

/// <summary>Pluggable async emulator RAM transport, such as a game's memory on a <see cref="RetroArchUdpConnection"/>.</summary>
public interface IEmulatorMemoryTransport : IAsyncDisposable
{
    Task<string> PingAsync(CancellationToken cancellationToken = default);

    Task<byte[]> ReadRamAsync(ushort cpuAddress, int length, CancellationToken cancellationToken = default);

    Task WriteRamAsync(ushort cpuAddress, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default);

    /// <summary>
    /// The bytes of <paramref name="ranges"/> of the console's CPU bus, ranges that do not overlap, wherever the
    /// manifest's regions lie, as one snapshot; or, as data, the console's refusal of one of them. A console that does
    /// not answer throws <see cref="AITransportException"/>.
    /// </summary>
    Task<AIBusRead> ReadBusAsync(IReadOnlyList<AIBusRange> ranges, CancellationToken cancellationToken = default);

    /// <summary>
    /// The frame the console shows now, as its emulator gives it (#4465), or, as data, why it gives none. A console with
    /// no way to give one refuses, which is what a transport that does not say otherwise does.
    /// </summary>
    Task<AIFrameRead> ReadFrameAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(AIFrameRead.Refused("this console has no way to give its frame"));
}

/// <summary>
/// A frame a console shows: <see cref="Width"/> by <see cref="Height"/> pixels, row by row, each <c>0xRRGGBB</c>, one for
/// each pixel of the emulated screen it holds.
/// </summary>
public sealed record AIFrame
{
    public AIFrame(int width, int height, IReadOnlyList<uint> pixels)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        if (pixels.Count != width * height)
        {
            throw new ArgumentException($"A frame of {width} by {height} has {width * height} pixels, not {pixels.Count}.", nameof(pixels));
        }

        (Width, Height, Pixels) = (width, height, pixels);
    }

    public int Width { get; }

    public int Height { get; }

    public IReadOnlyList<uint> Pixels { get; }
}

/// <summary>
/// What a read of the console's frame got (<see cref="IEmulatorMemoryTransport.ReadFrameAsync"/>): the
/// <see cref="Frame"/>, or, when it is null, the <see cref="Refusal"/>, why the console gave none.
/// </summary>
public sealed record AIFrameRead
{
    private AIFrameRead(AIFrame? frame, string? refusal) => (Frame, Refusal) = (frame, refusal);

    public AIFrame? Frame { get; }

    public string? Refusal { get; }

    public static AIFrameRead Given(AIFrame frame) => new(frame ?? throw new ArgumentNullException(nameof(frame)), null);

    public static AIFrameRead Refused(string why) => new(null, why ?? throw new ArgumentNullException(nameof(why)));
}

/// <summary>
/// The connection to one console, such as <see cref="RetroArchUdpConnection"/>: the memory of a game laid out as its
/// manifest says, in each way the console may address it, in the order <see cref="AIGameCatalog.RecognizeAsync"/> tries
/// them.
/// </summary>
public interface IEmulatorConnection
{
    IReadOnlyList<AIGameMemory> Memories(AIManifest manifest);
}

/// <summary>A game's memory on a console, read and written through <paramref name="Transport"/>, and the way it addresses it.</summary>
public sealed record AIGameMemory(string Addressing, IEmulatorMemoryTransport Transport);

/// <summary><paramref name="Length"/> bytes of a console's CPU bus from <paramref name="Start"/>.</summary>
public readonly record struct AIBusRange(ushort Start, int Length);

/// <summary>
/// What a read of ranges of the CPU bus got (<see cref="IEmulatorMemoryTransport.ReadBusAsync"/>): the bytes of each
/// range, in the order asked, or the console's <see cref="Refusal"/> of one of them.
/// </summary>
public sealed record AIBusRead
{
    private AIBusRead(IReadOnlyList<byte[]> ranges, AIBusRefusal? refusal)
    {
        Ranges = ranges;
        Refusal = refusal;
    }

    /// <summary>The bytes of each range asked, in its order; empty when the console refused one.</summary>
    public IReadOnlyList<byte[]> Ranges { get; }

    /// <summary>The console's refusal of a range, or null when it gave them all.</summary>
    public AIBusRefusal? Refusal { get; }

    public static AIBusRead Given(IReadOnlyList<byte[]> ranges) => new(ranges, refusal: null);

    public static AIBusRead Refused(AIBusRange range, string answer) => new([], new AIBusRefusal(range, answer));
}

/// <summary>
/// A console's refusal to give <paramref name="Range"/> of its CPU bus, and its <paramref name="Answer"/>, as it gave it:
/// on RetroArch, the <c>READ_CORE_MEMORY &lt;address&gt; -1 &lt;reason&gt;</c> line.
/// </summary>
public sealed record AIBusRefusal(AIBusRange Range, string Answer);
