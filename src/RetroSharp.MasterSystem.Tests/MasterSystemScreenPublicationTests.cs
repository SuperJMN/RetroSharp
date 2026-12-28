namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.AI.Host;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.AI;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// What the build publishes about the screen (#4465) in the programs <c>samples/emberwick-ai</c> is not
/// (<see cref="EmberwickAIFrameViewTests"/>): one whose camera never leaves the origin and that covers nothing, and one
/// that covers its whole screen, with no band of rows. Each is read by the host that places the console's frame.
/// </summary>
public abstract class MasterSystemScreenPublicationTests
{
    internal abstract ITargetUnderTest Target { get; }

    // No camera and no page: the camera's place is the constant origin, nothing says of a page, and the frame is the
    // screen at the scene's origin.
    [Fact]
    public async Task A_program_with_no_camera_and_no_page_publishes_the_origin_and_its_frame_is_placed_there()
    {
        var build = Build(covers: false);
        var manifest = AIBuiltGame.Manifest(build);
        var run = Target.Run(build);
        run.RunFrames(40);

        var look = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run)));

        Assert.Equal(["x=0", "y=0"], manifest.Screen!.Camera.Fields.Select(field => $"{field.Name}={field.Storage.Value}"));
        Assert.Null(manifest.Screen.PageBand);
        Assert.Equal((Target.ScreenWidth, Target.ScreenHeight, 0, 0), (look.View!.Width, look.View.Height, look.View.WorldX, look.View.WorldY));
    }

    // A page over the whole screen only: the page's state has no row, the frame is the screen until the page shows, and
    // then gives no view of the scene.
    [Fact]
    public async Task A_program_that_covers_its_whole_screen_publishes_no_row_and_its_frame_gives_no_view_while_covered()
    {
        var build = Build(covers: true);
        var manifest = AIBuiltGame.Manifest(build);
        var run = Target.Run(build);
        run.RunFrames(20);
        var before = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run)));
        run.RunFrames(80);

        var covered = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run)));

        Assert.Equal(["shown"], manifest.Screen!.PageBand!.Fields.Select(field => field.Name));
        Assert.Equal(Target.ScreenHeight, before.View!.Height);
        Assert.Null(covered.View);
        Assert.Equal("The game's page covers the whole screen, so the console's frame shows nothing of the scene.", covered.Reason);
    }

    private HeadlessEmulatorTransport Console(ProgramRun run) =>
        new(run.ByteAt, run.SetByteAt, readFrame: () => EmberwickAIHeadlessGame.Frame(Target, run));

    private TargetBuild Build(bool covers)
    {
        var libraries = SdkLibraryRegistry.FromDirectories(
        [
            TestRepository.Directory("sdk/RetroSharp.Portable2D"),
            TestRepository.Directory("sdk/RetroSharp.AI"),
        ]);
        var plugins = Portable2DTestLibrary.WithPortable2D(new SdkPluginRegistry([AIPlugin.Create()]));
        return Target.Build(Program(covers ? "if (frames == 40) { Scene.Cover(); }" : string.Empty), libraries: libraries, plugins: plugins);
    }

    private static string Program(string step) => $$"""
        import RetroSharp.Portable2D;
        import RetroSharp.AI;

        struct GameContext
        {
            u8 frames;
        }

        static class Probe
        {
            static GameContext ctx;
        }

        void Main()
        {
            Video.Init();
            Video.Present();
            AI.Expose("ctx", Probe.ctx);
            u8 frames = 0;

            while (true)
            {
                AI.Poll(ref Probe.ctx, busy: false);
                if (frames < 200) { frames = (u8)(frames + 1); }
                {{step}}
                Video.WaitVBlank();
            }
        }
        """;
}

public sealed class MasterSystemScreenPublicationOnTheMasterSystemTests : MasterSystemScreenPublicationTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;
}

public sealed class MasterSystemScreenPublicationOnTheGameGearTests : MasterSystemScreenPublicationTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;
}
