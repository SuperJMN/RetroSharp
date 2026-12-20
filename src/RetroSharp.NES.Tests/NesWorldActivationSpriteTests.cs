namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// A world activation on the NES shows none of the old world's sprites on the new one: rendering
/// stays off from the request until the commit turns it back on, with an OAM written in its vertical blank.
/// </summary>
public sealed class NesWorldActivationSpriteTests
{
    // A first step on Stage2 that outlasts several frames before its first frame wait, after an
    // activation that no frame wait interrupts: the frames rendered before that wait show the OAM as
    // the activation left it, and no frame shows Stage1's crawler, neither the one Stage1 published
    // nor the draw it never published.
    [Fact]
    public void No_rendered_frame_shows_the_old_worlds_sprites_when_the_first_step_outlasts_a_frame()
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            WorldActivationOldSpriteProgram.Source,
            WorldActivationOldSpriteProgram.Directory());
        var phase = build.Report.UserVariables.Single(variable => variable.Name == "phase").Address;
        var cpu = new NesTestCpu(build.Rom);

        for (var frame = 1; frame <= 400 && cpu.Ram(phase) != 1; frame++) cpu.RunFrames(frame);
        Assert.Equal(1, cpu.Ram(phase));
        Assert.True(ShowsASprite(Oam()), "Stage1's crawler is not on screen at the request: the test has no old sprite to hide.");

        // Each frame, in the middle of its picture: whether it renders Stage2, and whether it shows a
        // sprite. Up to two frames past the one in which Stage2's first frame wait returns.
        var frames = new List<(int Frame, bool Stage2, bool ShowsSprite)>();
        int? waitFrame = null;
        for (var frame = cpu.PhysicalFrames + 1; waitFrame is null || frame <= waitFrame + 2; frame++)
        {
            Assert.True(frames.Count <= 400, "Stage2 never reaches its first frame wait.");
            cpu.RunFrames(frame);
            cpu.RunUntilScanline(120);
            frames.Add((frame, cpu.RenderingEnabled && cpu.Ram(phase) >= 2, ShowsASprite(Oam())));
            if (waitFrame is null && cpu.Ram(phase) == 4) waitFrame = frame;
        }

        var beforeWait = frames.Count(entry => entry.Stage2 && entry.Frame < waitFrame);
        Assert.True(beforeWait >= 2, $"Stage2 renders {beforeWait} frames before its first frame wait: the test no longer shows the frames before it.");
        var shown = frames.Where(entry => entry.Stage2 && entry.ShowsSprite).Select(entry => entry.Frame).ToArray();
        Assert.True(shown.Length == 0, $"Frames {string.Join(", ", shown)} show Stage1's crawler on Stage2.");

        // The OAM of the first picture on Stage2 is written in the commit's own vertical blank, not left unrefreshed
        // with rendering off since the activation's request, which a real 2C02 does not keep: the commit NMI makes a
        // DMA of a sprite table that hides every sprite before it turns rendering on, and nothing writes the OAM after.
        var commit = cpu.PpuWrites.Last(write => write.Register == 0x2001 && (write.Value & 0x18) != 0 && !write.RenderingEnabled);
        var commitNmi = Assert.Single(cpu.NmiObservations, observation =>
            commit.Cycle >= observation.StartCycle && commit.Cycle <= observation.Cycle);
        var dma = Assert.Single(cpu.OamDmaTransfers, transfer =>
            transfer.Cycle >= commitNmi.StartCycle && transfer.Cycle < commit.Cycle);
        Assert.False(ShowsASprite(dma.SourceSnapshot), "The commit's DMA publishes a sprite on Stage2's first picture.");
        Assert.DoesNotContain(cpu.OamWrites, write => write.Cycle > dma.Cycle + NesFramePlan.OamDmaCycles && write.Cycle < commit.Cycle);
        Assert.DoesNotContain(cpu.OamWrites, cpu.IsUnsafe);
        Assert.Equal(1, cpu.ResetCount);

        byte[] Oam() => Enumerable.Range(0, 256).Select(address => cpu.Oam((byte)address)).ToArray();
    }

    // Whether an OAM image places a sprite on the picture: a Y below 0xEF.
    private static bool ShowsASprite(IReadOnlyList<byte> oam) =>
        Enumerable.Range(0, 64).Any(entry => oam[entry * 4] < 0xEF);
}
