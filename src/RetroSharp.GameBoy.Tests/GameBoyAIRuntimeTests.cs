namespace RetroSharp.GameBoy.Tests;

using RetroSharp.AI.Host;
using RetroSharp.GameBoy.Testing;
using RetroSharp.TestSupport;
using Xunit;

public sealed class GameBoyAIRuntimeTests : AIRuntimeTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    // #4459: a game of one scene that shows no page over a band of rows publishes its camera alone, with no scene's origin
    // to take off it, and the view of its screen is drawn from the registers as they stand.
    [Fact]
    public async Task The_view_of_a_game_with_one_scene_and_no_page_band_is_the_reference_emulators_frame()
    {
        var build = RuntimeProbeBuild;
        var manifest = AIBuiltGame.Manifest(build);
        using var machine = new GameBoyReferenceMachine(build.Rom);
        machine.RunFrames(60);
        machine.RunUntilLine(1);
        var console = new HeadlessEmulatorTransport(address => machine.Read(address), (_, _) => { }, readBus: address => machine.Read(address));

        var look = await AIScreen.LookAsync(new AIGameSession(manifest, console));

        Assert.Equal(["x", "y"], manifest.Screen!.Camera.Fields.Select(field => field.Name));
        Assert.Null(manifest.Screen.PageBand);
        machine.RunFrames(1);
        Assert.Equal(machine.Frame(), look.View!.Pixels);
        Assert.Equal((0, 0), (look.View.WorldX, look.View.WorldY));
    }
}
