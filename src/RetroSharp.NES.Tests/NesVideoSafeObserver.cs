namespace RetroSharp.NES.Tests;

/// <summary>
/// Shared measurement of what a NES ROM does inside the hardware VBlank window.
/// <para>
/// The MMC3 packed-camera profile performs two independent pieces of work in the same VBlank:
/// the packed background column commit and the retained-OAM publication. Neither is visible to
/// the other, so the only honest observer of the joint cost is the emitted ROM itself. This type
/// runs it and reports how far into VBlank the work reaches and whether any store landed on a
/// rendered scanline.
/// </para>
/// </summary>
internal static class NesVideoSafeObserver
{
    internal const int WarmupFrames = 40;
    // Versioned video-budget fixtures reach streamed columns inside this window, after the warmup
    // their test passes.
    // Their acceptance test requires both background commits and OAM publication;
    // editable sample gameplay does not determine this observation window.
    internal const int ObservedFrames = 36;

    /// <summary>
    /// Idle exercises only the sprite publication. Holding a direction makes the camera stream,
    /// which adds the packed background commit to the same VBlank; adding the jump button is the
    /// running-jump scene of issue #477, where sprite count peaks while the camera is still
    /// streaming.
    /// </summary>
    internal static readonly IReadOnlyList<string[]> HeldInputs =
    [
        [],
        ["right"],
        ["right", "a"],
        ["right", "b"],
    ];

    /// <summary>
    /// Plays the ROM holding <paramref name="held"/> and observes <see cref="ObservedFrames"/> frames after
    /// <paramref name="warmupFrames"/>: a program whose camera only streams once it has scrolled past the 64
    /// columns the nametables hold from boot is observed later.
    /// </summary>
    internal static VideoSafeObservation Observe(byte[] rom, IReadOnlyCollection<string> held, int warmupFrames = WarmupFrames)
    {
        var cpu = new NesTestCpu(rom);
        cpu.Held.UnionWith(held);
        cpu.RunFrames(warmupFrames);
        var startFrame = cpu.PhysicalFrames;
        var startPpu = cpu.PpuWrites.Count;
        var startOam = cpu.OamWrites.Count;
        var resetsBefore = cpu.ResetCount;
        cpu.RunFrames(startFrame + ObservedFrames);

        var ppuWrites = cpu.PpuWrites.Skip(startPpu).ToArray();
        var oamWrites = cpu.OamWrites.Skip(startOam).ToArray();
        var bursts = Bursts(ppuWrites, oamWrites);
        return new VideoSafeObservation(
            ppuWrites.Count(cpu.IsUnsafe),
            oamWrites.Count(cpu.IsUnsafe),
            bursts.Count,
            bursts.Count(burst => burst.DataWrites > 0 && burst.OamWrites > 0),
            bursts.Count == 0 ? 0 : bursts.Max(burst => burst.DataWrites),
            bursts.Count == 0 ? 0 : bursts.Max(burst => burst.OamWrites),
            bursts.Count == 0 ? 0 : bursts.Max(burst => burst.End - burst.Start),
            bursts.Count == 0 ? 0 : bursts.Min(burst => VBlankCyclesRemaining(cpu, burst.End)),
            bursts.Count == 0 ? 0 : Median(bursts.Select(burst => VBlankCyclesElapsed(cpu, burst.Start)).ToArray()),
            cpu.ResetCount - resetsBefore);
    }

    // CPU cycles elapsed since hardware VBlank started (scanline 241, dot 0).
    internal static long VBlankCyclesElapsed(NesTestCpu cpu, long cycle) =>
        AbsoluteDot(cpu, cycle) / 3 - 241 * 341 / 3;

    // CPU cycles left in hardware VBlank after the given cycle; negative means the work overran.
    internal static long VBlankCyclesRemaining(NesTestCpu cpu, long cycle) =>
        (261 * 341 - AbsoluteDot(cpu, cycle)) / 3;

    private static long AbsoluteDot(NesTestCpu cpu, long cycle)
    {
        var timing = cpu.PpuTiming(cycle, true);
        // VBlank work that spills past the frame end wraps to a low scanline; keep it monotone.
        var scanline = timing.Scanline < 200 ? timing.Scanline + 262 : timing.Scanline;
        return scanline * 341 + timing.Dot;
    }

    // One burst is one frame's video-safe work: PPU register writes and OAM publication bytes
    // separated by less than a few scanlines of idle time.
    private static List<Burst> Bursts(IReadOnlyList<NesPpuWrite> ppuWrites, IReadOnlyList<NesOamWrite> oamWrites)
    {
        var bursts = new List<Burst>();
        Burst? current = null;
        foreach (var write in ppuWrites
            .Select(write => VideoSafeWrite.Ppu(write.Cycle, write.Register))
            .Concat(oamWrites.Select(write => VideoSafeWrite.Oam(write.Cycle)))
            .OrderBy(write => write.Cycle))
        {
            if (current is null || write.Cycle - current.End > 400)
            {
                current = new Burst(write.Cycle) { End = write.Cycle };
                bursts.Add(current);
            }

            current.End = write.Cycle;
            if (write.IsPpuData)
            {
                current.DataWrites++;
            }
            else if (write.IsOam)
            {
                current.OamWrites++;
            }
        }

        return bursts;
    }

    private static long Median(IReadOnlyList<long> values)
    {
        if (values.Count == 0)
        {
            return -1;
        }

        var ordered = values.OrderBy(value => value).ToArray();
        return ordered[ordered.Length / 2];
    }

    private sealed record Burst(long Start)
    {
        public long End { get; set; }

        public int DataWrites { get; set; }

        public int OamWrites { get; set; }
    }

    private sealed record VideoSafeWrite(long Cycle, bool IsPpuData, bool IsOam)
    {
        public static VideoSafeWrite Ppu(long cycle, ushort register) => new(cycle, register == 0x2007, false);

        public static VideoSafeWrite Oam(long cycle) => new(cycle, false, true);
    }
}

internal sealed record VideoSafeObservation(
    int UnsafePpuWrites,
    int UnsafeOamWrites,
    int Bursts,
    int CombinedBursts,
    int MaximumDataWrites,
    int MaximumOamWrites,
    long LongestBurstCycles,
    long MinimumVBlankSlack,
    long MedianEntryLatency,
    int NewResets)
{
    public override string ToString() =>
        $"unsafePpu={UnsafePpuWrites,4} unsafeOam={UnsafeOamWrites,4} " +
        $"bursts={Bursts,3} combined={CombinedBursts,3} " +
        $"maxPpuData={MaximumDataWrites,3} maxOamBytes={MaximumOamWrites,3} " +
        $"longestBurst={LongestBurstCycles,5} entryLatency={MedianEntryLatency,4} " +
        $"minVblankSlack={MinimumVBlankSlack,6}";
}
