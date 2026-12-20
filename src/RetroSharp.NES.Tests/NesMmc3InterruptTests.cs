namespace RetroSharp.NES.Tests;

using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// An MMC3 program runs with interrupts enabled once its boot is done, the ground the MMC3 scanline IRQ of the HUD
/// stands on (#3240): the frozen MMC3 games keep playing their music for 600 frames with the I flag clear.
/// </summary>
[LongRunning]
public sealed class NesMmc3InterruptTests
{
    private const int Mmc3Mapper = 4;

    [Theory]
    [InlineData("benchmarks/runner/runner.retrosharp.json")]
    [InlineData("benchmarks/frost-arena/frost-arena.retrosharp.json")]
    public void A_frozen_mmc3_game_plays_its_music_with_interrupts_enabled(string project)
    {
        var rom = NesSampleProjectBuilds.Build(project).Rom;
        Assert.True(
            ((rom[6] >> 4) | (rom[7] & 0xF0)) == Mmc3Mapper,
            $"{project} no longer builds for MMC3, so this test no longer exercises interrupts enabled.");
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(540);
        var apuWritesBefore = cpu.ApuWrites.Count;
        var mainInstructionsWithInterruptsDisabled = 0;
        cpu.OnStep = _ => mainInstructionsWithInterruptsDisabled += !cpu.InNmi && cpu.InterruptDisable ? 1 : 0;

        cpu.RunFrames(600);

        Assert.Equal(0, mainInstructionsWithInterruptsDisabled);
        Assert.Equal(1, cpu.ResetCount);
        Assert.True(cpu.ApuWrites.Count > apuWritesBefore, $"{project} wrote nothing to the APU in frames 540-600: its music stopped.");
    }
}
