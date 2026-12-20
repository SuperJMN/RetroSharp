namespace RetroSharp.Cli.Tests;

using RetroSharp.GameBoy;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// What the Game Boy shows of a frozen consumer's ROMs (<see cref="IFrozenConsumerTarget"/>): each
/// ROM runs on <see cref="GameBoyTestCpu"/>, with LY timed to the cycle and video writes outside the
/// blanking periods dropped where the check reads the picture.
/// </summary>
internal sealed class GameBoyFrozenConsumer : IFrozenConsumerTarget
{
    private const long MaxInstructions = 500_000;

    public static GameBoyFrozenConsumer Instance { get; } = new();

    public string Target => "gb";

    public string Extension => ".gb";

    public void AssertRawPalette(byte[] rom)
    {
        var cpu = Strict(rom);
        cpu.RunFrames(3, maxInstructions: MaxInstructions);
        Assert.Equal(0x1B, cpu.IoRegister(0xFF47));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
    }

    public void AssertPaletteDeclaration(byte[] rom)
    {
        var cpu = Strict(rom);
        cpu.RunFrames(3, maxInstructions: MaxInstructions);
        Assert.Equal(0x9C, cpu.IoRegister(0xFF47));
        Assert.Equal(0xD0, cpu.IoRegister(0xFF48));
        Assert.Equal(0x6C, cpu.IoRegister(0xFF49));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
    }

    public void AssertTilemap(byte[] rom, int tile)
    {
        var cpu = Strict(rom);
        cpu.RunFrames(3, maxInstructions: MaxInstructions);
        Assert.Equal(tile, cpu.Vram(0x9843));
        Assert.Equal(tile, cpu.Vram(0x9844));
        Assert.Equal(tile, cpu.Vram(0x9845));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
    }

    public void AssertLanguageBoot(byte[] rom, ushort marker)
    {
        var cpu = new GameBoyTestCpu(rom);
        Assert.Equal(0, cpu.Wram(marker));
        cpu.RunUntilWramEquals(marker, FrozenSdkConsumerFixture.LanguageBootMarker, maxInstructions: MaxInstructions);
        Assert.Equal(FrozenSdkConsumerFixture.LanguageBootMarker, cpu.Wram(marker));
    }

    public IFrozenInputRun StartInputQueries(byte[] rom, ushort result)
    {
        var run = new InputRun(new GameBoyTestCpu(rom), result);
        // Main stores 9 before its first poll, so every later result is a query's.
        run.RunUntilResult(9);
        return run;
    }

    public void AssertSfxPlays(byte[] rom)
    {
        var cpu = new GameBoyTestCpu(rom);
        cpu.RunFrames(5);
        Assert.NotEmpty(cpu.ApuWrites);
        Assert.Equal(0, cpu.ResetCount);
    }

    public void AssertSpriteAsset(byte[] rom)
    {
        var cpu = Strict(rom);
        cpu.RunUntilWramEquals((ushort)(GameBoyRuntimeMemoryLayout.UserLocals.Start + 1), 3, maxInstructions: MaxInstructions);
        Assert.Equal(8, cpu.Wram(GameBoyRuntimeMemoryLayout.UserLocals.Start));
        Assert.True(cpu.OamDmaTransfers.Count >= 3);
        var lastTransfer = cpu.OamDmaTransfers[^1];
        Assert.Equal((byte)(GameBoyRuntimeMemoryLayout.SpriteOamShadow.Start >> 8), lastTransfer.SourcePage);
        Assert.Equal(40, lastTransfer.SourceSnapshot[0]);
        Assert.Equal(24, lastTransfer.SourceSnapshot[1]);
        Assert.Equal(0, lastTransfer.SourceSnapshot[3]);
        for (var slot = 1; slot < 40; slot++)
        {
            Assert.Equal(0, lastTransfer.SourceSnapshot[slot * 4]);
        }

        Assert.Equal(1152, cpu.VramWrites.Count);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
        Assert.True(cpu.Cycles <= 400_000, $"Execution exceeded 400,000 cycles: {cpu.Cycles}.");
    }

    public void AssertWorldAsset(byte[] rom)
    {
        var cpu = Strict(rom);
        cpu.RunUntilWramEquals(GameBoyRuntimeMemoryLayout.UserLocals.Start, 3, maxInstructions: MaxInstructions);
        GameBoyTileVramAssert.AssertStage1IsTheOnlyTileData(cpu);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
        Assert.True(cpu.Cycles <= 400_000, $"Execution exceeded 400,000 cycles: {cpu.Cycles}.");
    }

    public void AssertAnimationFrame(byte[] rom)
    {
        var cpu = new GameBoyTestCpu(rom);
        cpu.RunUntilWramEquals((ushort)(GameBoyRuntimeMemoryLayout.UserLocals.Start + 3), 1, maxInstructions: MaxInstructions);
        Assert.Equal(2, cpu.Wram((ushort)(GameBoyRuntimeMemoryLayout.UserLocals.Start + 2)));
    }

    private static GameBoyTestCpu Strict(byte[] rom) => new(rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };

    private sealed class InputRun(GameBoyTestCpu cpu, ushort result) : IFrozenInputRun
    {
        public ISet<string> Held => cpu.Held;

        public void RunUntilResult(int value) =>
            cpu.RunUntilWramEquals(result, (byte)value, maxInstructions: MaxInstructions);
    }
}
