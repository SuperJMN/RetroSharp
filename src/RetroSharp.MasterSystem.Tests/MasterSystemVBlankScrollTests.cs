namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;
using static MasterSystemSampleObservation;

/// <summary>
/// <c>vblank_scroll_set</c> and <c>Tilemap.SetScroll</c> on the Master System and the Game Gear (#1183, #3346, #4818):
/// the frame wait writes VDP registers 8 and 9 in VBlank alongside the sprites so a sprite drawn at a world place
/// stays aligned while the view pans, and the scroll registers never change on a visible scanline.
/// </summary>
public abstract class MasterSystemVBlankScrollTestBase : VBlankScrollTests
{
    private const int WarmUpFrames = 20;

    internal abstract MasterSystemProfile Profile { get; }

    protected override int BackgroundWrapHeight => 224;

    internal override (int X, int Y) LogicalScroll(ProgramRun run)
    {
        Assert.InRange(run.ShownScrollY, 0, 223);
        return ((Profile.WindowX - run.ShownScrollX) & 0xFF, (run.ShownScrollY + Profile.WindowY) % 224);
    }

    [Fact]
    public void Tilemap_set_scroll_with_band_cover_is_rejected_with_remedy() =>
        AssertRejectsBandCoverWithVBlankScroll();

    [Fact]
    public void A_sprite_drawn_at_a_world_place_stays_on_it_while_tilemap_set_scroll_pans()
    {
        var gameGear = Profile == MasterSystemProfile.GameGear;
        var directory = MasterSystemSpriteAssetTests.WritePng(
            HeroFile,
            HeroSize,
            HeroSize,
            (_, _) => (0xFF, 0xFF, 0xFF));
        var machine = new MasterSystemTestMachine(Compile(PanSource, directory, Profile), gameGear);
        machine.RunFrames(WarmUpFrames);
        machine.WatchVideoRegisterWrites();

        var frames = new List<(int ScrollX, int ScrollY, (int X, int Y)? Sprite)>();
        for (var frame = 0; frame < PanFrames; frame++)
        {
            machine.RunFrame();
            Assert.All(
                machine.LastFrameVideoRegisterWrites.Where(write => write.Space == "vdp" && write.Address is 8 or 9),
                write => Assert.False(
                    MasterSystemTestMachine.IsActiveDisplayLine(write.Scanline),
                    $"frame {frame} wrote register {write.Address} on visible line {write.Scanline}"));

            // The program places its sprites from the screen's corner: the LCD window's on the Game Gear.
            var (scrollX, scrollY) = Scroll(machine, Profile);
            var shown = ShownPositions(machine);
            (int X, int Y)? sprite = shown.Count == 1 ? (shown.Single().X - Profile.WindowX, shown.Single().Y - Profile.WindowY) : null;
            frames.Add((scrollX, scrollY, sprite));
        }

        AssertSpriteStaysInTheWorld(frames, Profile.DisplayName);
        Assert.Equal(0, machine.ResetCount);
    }

    // The background pixel the scroll registers put at the screen's corner: the LCD window's on the Game Gear.
    private static (int X, int Y) Scroll(MasterSystemTestMachine machine, MasterSystemProfile profile) =>
        ((profile.WindowX - machine.VdpRegister(8)) & 0xFF, (machine.VdpRegister(9) + profile.WindowY) % 224);

    private static byte[] Compile(string source, string? directory, MasterSystemProfile profile) =>
        MasterSystemRomCompiler.CompileSource(
            source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);
}

public sealed class MasterSystemVBlankScrollTests : MasterSystemVBlankScrollTestBase
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;

    internal override MasterSystemProfile Profile => MasterSystemProfile.MasterSystem;
}

public sealed class GameGearVBlankScrollTests : MasterSystemVBlankScrollTestBase
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;

    internal override MasterSystemProfile Profile => MasterSystemProfile.GameGear;
}
