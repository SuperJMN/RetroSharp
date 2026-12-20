namespace RetroSharp.NES.Tests;

using RetroSharp.NES.Testing;
using Xunit;

/// <summary>Screen.Play on the NES: the cases every target shares come from <see cref="ScreenEffectTests"/>.</summary>
public sealed class NesScreenEffectTests : ScreenEffectTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    // A scene's commit shows the colors SDK source wrote since its preparation, and the frame boundaries after it, where
    // no color changes, write none (#4956): from update 40, once the fade out ended, to update 59, the palette is written
    // in the vertical blank of room B's commit only.
    [Fact]
    public void A_scene_activated_in_the_dark_writes_the_palette_in_its_commit_only()
    {
        var run = Target.Run(Source, RoomBWithItsOwnBackdrop());
        var cpu = NesUnderTest.Cpu(run);
        var frame = 0;
        while (run.Byte("game.updates") < 40 && frame < 900)
        {
            run.RunFrames(++frame);
        }

        var from = cpu.PpuWrites.Count;
        while (run.Byte("game.updates") < 59 && frame < 900)
        {
            run.RunFrames(++frame);
        }

        var blanks = cpu.PpuWrites.Skip(from)
            .Where(write => write.Register == 0x2007 && write.VramAddress is >= 0x3F00 and < 0x3F20)
            .Select(write => write.Cycle * 3 / (341 * 262))
            .Distinct();
        Assert.True(run.Byte("game.roomB") != 0, "room B never became active");
        Assert.Single(blanks);
    }
}
