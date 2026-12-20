namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// A world activation on the Game Boy shows none of the old world's sprites on the new one: it turns
/// the LCD off, empties the OAM and publishes the new world as it turns the LCD back on, so no frame
/// depends on when the game's next frame wait comes.
/// </summary>
public sealed class GameBoyWorldActivationSpriteTests
{
    private const int FrameCycles = 70_224;

    // A first step on Stage2 that outlasts the frame the LCD draws as it comes back on, which the
    // Game Boy does not display, so later frames show the OAM as the activation left it: no frame
    // shows Stage1's crawler, neither the one Stage1 published nor the draw it never published.
    [Fact]
    public void No_displayed_frame_shows_the_old_worlds_sprites_when_the_first_step_outlasts_a_frame()
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            WorldActivationOldSpriteProgram.Source,
            WorldActivationOldSpriteProgram.Directory());
        var phase = build.Report.UserVariables.Single(variable => variable.Name == "phase").Address;
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };

        cpu.RunUntilWramEquals(phase, 1);
        Assert.True(ShowsASprite(Oam()), "Stage1's crawler is not on screen at the request: the test has no old sprite to hide.");
        cpu.RunUntilWramEquals(phase, 2);
        var lcdEnable = cpu.IoWrites.Last(write => write.Register == 0xFF40 && (write.Value & 0x80) != 0);
        Assert.False(ShowsASprite(Oam()), "Stage2 turns the LCD back on with Stage1's sprite in OAM.");

        // Every frame from the second after the LCD comes back on is displayed: sample OAM in the
        // middle of each, up to two frames past the first publication on Stage2.
        var shown = new List<int>();
        long? publication = null;
        for (var frame = 1; publication is null || frame <= ((publication - lcdEnable.Cycles) / FrameCycles) + 2; frame++)
        {
            Assert.True(frame <= 30, "Stage2 never reaches its first frame wait.");
            var sample = lcdEnable.Cycles + (frame * FrameCycles) + (72 * 456);
            while (cpu.Cycles < sample) cpu.StepInstruction();
            if (ShowsASprite(Oam())) shown.Add(frame);
            publication ??= cpu.OamDmaTransfers
                .Where(transfer => transfer.StartCycle > lcdEnable.Cycles)
                .Select(transfer => (long?)transfer.StartCycle)
                .FirstOrDefault();
        }

        Assert.True(
            publication > lcdEnable.Cycles + (2 * FrameCycles),
            "Stage2's first frame wait comes within a displayed frame of the LCD coming back on: the test no longer shows the frames before it.");
        Assert.Equal(4, cpu.Wram(phase));
        Assert.True(shown.Count == 0, $"Displayed frames {string.Join(", ", shown)} after the LCD came back on show Stage1's crawler on Stage2.");
        Assert.Equal(0, cpu.ResetCount);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);

        byte[] Oam() => Enumerable.Range(0, 160).Select(offset => cpu.Oam((ushort)(0xFE00 + offset))).ToArray();
    }

    // Whether an OAM image places a sprite on the picture: a Y from 1 to 159.
    private static bool ShowsASprite(IReadOnlyList<byte> oam) =>
        Enumerable.Range(0, 40).Any(entry => oam[entry * 4] is > 0 and < 160);
}
