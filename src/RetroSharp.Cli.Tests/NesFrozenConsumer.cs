namespace RetroSharp.Cli.Tests;

using RetroSharp.NES;
using RetroSharp.NES.Tests;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// What the NES shows of a frozen consumer's ROMs (<see cref="IFrozenConsumerTarget"/>): each ROM runs
/// on <see cref="NesTestCpu"/>, whose power-on counts as its first reset, and a video write is safe
/// only in vertical blank or with rendering off.
/// </summary>
internal sealed class NesFrozenConsumer : IFrozenConsumerTarget
{
    private const int MaxInstructionsPerFrame = 500_000;

    public static NesFrozenConsumer Instance { get; } = new();

    public string Target => "nes";

    public string Extension => ".nes";

    public void AssertRawPalette(byte[] rom)
    {
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(3, maxInstructionsPerFrame: MaxInstructionsPerFrame);
        Assert.Equal([0x21, 0x32, 0x03], Enumerable.Range(1, 3).Select(offset => (int)cpu.PpuVram((ushort)(0x3F00 + offset))));
        AssertPpuWritesSafe(cpu);
        Assert.Equal(1, cpu.ResetCount);
    }

    public void AssertPaletteDeclaration(byte[] rom)
    {
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(3, maxInstructionsPerFrame: MaxInstructionsPerFrame);
        Assert.Equal([0x30, 0x0F, 0x10, 0x00], Enumerable.Range(0, 4).Select(offset => (int)cpu.PpuVram((ushort)(0x3F00 + offset))));
        Assert.Equal([0x30, 0x0F, 0x00, 0x10], Enumerable.Range(0, 4).Select(offset => (int)cpu.PpuVram((ushort)(0x3F14 + offset))));
        AssertPpuWritesSafe(cpu);
        Assert.Equal(1, cpu.ResetCount);
    }

    public void AssertTilemap(byte[] rom, int tile)
    {
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(3, maxInstructionsPerFrame: MaxInstructionsPerFrame);
        Assert.Equal(tile, cpu.PpuVram(0x2043));
        Assert.Equal(tile, cpu.PpuVram(0x2044));
        Assert.Equal(tile, cpu.PpuVram(0x2045));
        AssertPpuWritesSafe(cpu);
        Assert.Equal(1, cpu.ResetCount);
        var observation = NesVideoSafeObserver.Observe(rom, []);
        Assert.Equal(0, observation.UnsafePpuWrites);
        Assert.Equal(0, observation.NewResets);
    }

    public void AssertLanguageBoot(byte[] rom, ushort marker)
    {
        var cpu = new NesTestCpu(rom);
        Assert.Equal(0, cpu.Ram(marker));
        cpu.RunFrames(4, maxInstructionsPerFrame: MaxInstructionsPerFrame);
        Assert.Equal(FrozenSdkConsumerFixture.LanguageBootMarker, cpu.Ram(marker));
    }


    public IFrozenInputRun StartInputQueries(byte[] rom, ushort result)
    {
        var cpu = new NesTestCpu(rom);
        // Main stores 9 before its first poll, so every later result is a query's.
        cpu.RunUntilRamEquals(result, 9, maxInstructions: MaxInstructionsPerFrame);
        return new InputRun(cpu, result);
    }

    public void AssertSfxPlays(byte[] rom)
    {
        var cpu = new NesTestCpu(rom);
        for (var attempt = 0; cpu.ApuWrites.Count == 0 && attempt < 5; attempt++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
        }

        Assert.NotEmpty(cpu.ApuWrites);
        Assert.Equal(1, cpu.ResetCount);
    }

    public void AssertSpriteAsset(byte[] rom)
    {
        var cpu = new NesTestCpu(rom);
        RunUntilAtLeast(cpu, (ushort)(NesRuntimeMemoryLayout.UserLocals.Start + 1), 3);
        Assert.Equal(8, cpu.Ram(NesRuntimeMemoryLayout.UserLocals.Start));
        Assert.True(cpu.OamDmaTransfers.Count >= 3);
        var lastTransfer = cpu.OamDmaTransfers[^1];
        Assert.Equal(0x02, lastTransfer.SourcePage);
        Assert.Equal(23, lastTransfer.SourceSnapshot[0]);
        Assert.Equal(0, lastTransfer.SourceSnapshot[2]);
        Assert.Equal(16, lastTransfer.SourceSnapshot[3]);
        for (var slot = 1; slot < 64; slot++)
        {
            Assert.Equal(0xFF, lastTransfer.SourceSnapshot[slot * 4]);
        }

        AssertVideoWritesSafe(cpu);
        var observation = NesVideoSafeObserver.Observe(rom, []);
        Assert.Equal(0, observation.UnsafeOamWrites);
        Assert.Equal(0, observation.UnsafePpuWrites);
        Assert.True(observation.MinimumVBlankSlack > 1000,
            $"VBlank slack was {observation.MinimumVBlankSlack}, expected > 1000 cycles.");
        Assert.Equal(0, observation.NewResets);
        Assert.Equal(1, cpu.ResetCount);
        Assert.True(cpu.Cycles <= 300_000, $"Execution exceeded 300,000 cycles: {cpu.Cycles}.");
    }

    public void AssertWorldAsset(byte[] rom)
    {
        var cpu = new NesTestCpu(rom);
        RunUntilAtLeast(cpu, NesRuntimeMemoryLayout.UserLocals.Start, 3);
        Assert.Equal(255, cpu.PpuVram(0x1010));
        AssertVideoWritesSafe(cpu);
        var observation = NesVideoSafeObserver.Observe(rom, []);
        Assert.Equal(0, observation.UnsafeOamWrites);
        Assert.Equal(0, observation.UnsafePpuWrites);
        Assert.Equal(0, observation.NewResets);
        Assert.Equal(1, cpu.ResetCount);
        Assert.True(cpu.Cycles <= 300_000, $"Execution exceeded 300,000 cycles: {cpu.Cycles}.");
    }

    public void AssertAnimationFrame(byte[] rom)
    {
        var cpu = new NesTestCpu(rom);
        var done = (ushort)(NesRuntimeMemoryLayout.UserLocals.Start + 3);
        for (var attempt = 0; cpu.Ram(done) != 1 && attempt < 4; attempt++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
        }

        Assert.Equal(2, cpu.Ram((ushort)(NesRuntimeMemoryLayout.UserLocals.Start + 2)));
    }

    private static void RunUntilAtLeast(NesTestCpu cpu, ushort address, byte value)
    {
        for (var attempts = 0; cpu.Ram(address) < value && attempts < 10; attempts++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
        }

        Assert.True(cpu.Ram(address) >= value);
    }

    private static void AssertPpuWritesSafe(NesTestCpu cpu) =>
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);

    private static void AssertVideoWritesSafe(NesTestCpu cpu)
    {
        AssertPpuWritesSafe(cpu);
        Assert.DoesNotContain(cpu.OamWrites, cpu.IsUnsafe);
    }

    private sealed class InputRun(NesTestCpu cpu, ushort result) : IFrozenInputRun
    {
        public ISet<string> Held => cpu.Held;

        public void RunUntilResult(int value)
        {
            for (var attempts = 0; cpu.Ram(result) != (byte)value && attempts < 8; attempts++)
            {
                cpu.RunFrames(cpu.PhysicalFrames + 1);
            }

            Assert.Equal((byte)value, cpu.Ram(result));
        }
    }
}
