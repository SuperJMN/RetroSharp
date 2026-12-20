namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// <c>vblank_scroll_set</c> and <c>Tilemap.SetScroll</c> on the NES (#3346, #4818): frame waits publish PPUSCROLL with
/// OAM DMA in VBlank, Y wraps modulo 240, non-waiting programs wait for VBlank before writing PPUSCROLL, and runtime
/// tilemap drains restore the shadow scroll.
/// </summary>
public sealed class NesVBlankScrollTests : VBlankScrollTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    protected override int BackgroundWrapHeight => 240;

    protected override bool WrapsHorizontally => false;

    [Fact]
    public void Tilemap_set_scroll_with_band_cover_is_rejected_with_remedy() =>
        AssertRejectsBandCoverWithVBlankScroll();

    [Fact]
    public void A_sprite_drawn_at_a_world_place_stays_on_it_while_tilemap_set_scroll_pans()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-nes-vblank-scroll-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            TestPng.Write(Path.Combine(directory, HeroFile), HeroSize, HeroSize, (_, _) => ((byte)0xFF, (byte)0xFF, (byte)0xFF, (byte)0xFF));

            var run = Target.Run(PanSource, directory);
            run.RunFrames(6);

            var frames = new List<(int ScrollX, int ScrollY, (int X, int Y)? Sprite)>();
            for (var frame = 7; frame < 7 + PanFrames; frame++)
            {
                run.RunFrames(frame);
                var shown = run.ShownSprites;
                (int X, int Y)? sprite = shown.Count == 1 ? (shown[0].X, shown[0].Y) : null;
                frames.Add((run.ShownScrollX, run.ShownScrollY, sprite));
            }

            AssertSpriteStaysInTheWorld(frames, "NES");
            AssertSafe(run);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
