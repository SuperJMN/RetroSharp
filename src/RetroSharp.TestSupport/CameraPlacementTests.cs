namespace RetroSharp.TestSupport;

using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// A camera position is a world position, whether a program writes it as a literal or computes it, over a scene of
/// any width (#3609): each target project derives a sealed class that names its <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class CameraPlacementTests
{
    internal abstract ITargetUnderTest Target { get; }

    /// <summary>
    /// The camera X at which the target starts over the 11-column scene, where no call sets X: centred, half the
    /// columns the scene leaves free left of it, rounded down to a tile.
    /// </summary>
    protected virtual int NarrowStart => -((Target.ScreenWidth / 8) - CameraFollowFixture.NarrowColumns) / 2 * 8;

    /// <summary>
    /// The camera Y at which the target starts over the 18-row scene, where no call sets Y: 0, or above it on a target
    /// that centres a scene shorter than its playfield (#3635).
    /// </summary>
    protected virtual int NarrowTop => 0;

    /// <summary>
    /// <c>Camera.SetPosition(0, 0)</c> and the same call with variables that hold 0 give the camera the same world
    /// position, (0, 0), which <c>Camera.X</c> and <c>Camera.Y</c> read, and the screen the same scroll and background
    /// cells, over a scene narrower than every screen and over one wider.
    /// </summary>
    [Theory]
    [InlineData("narrow.tmj")]
    [InlineData("large.tmj")]
    public void A_position_written_as_a_literal_places_the_camera_where_the_same_value_computed_does(string scene)
    {
        var literal = Placed(scene, "Camera.SetPosition(0, 0);");
        var computed = Placed(scene, "Camera.SetPosition(x, y);");

        Assert.Equal((0, 0), literal.Camera);
        Assert.Equal(literal, computed);
    }

    /// <summary>
    /// <c>Camera.SetY</c> sets the camera's Y alone: its X rests where the target starts it over the narrow scene, whether
    /// the Y is written as a literal or computed.
    /// </summary>
    [Theory]
    [InlineData("Camera.SetY(0);")]
    [InlineData("Camera.SetY(y);")]
    public void A_call_that_sets_the_camera_y_alone_leaves_its_x_at_the_start(string placement)
    {
        Assert.Equal((NarrowStart, 0), Placed("narrow.tmj", placement).Camera);
    }

    /// <summary>A camera that only applies sets neither axis: it rests where the target starts it over the narrow scene.</summary>
    [Fact]
    public void A_camera_that_only_applies_rests_at_its_start()
    {
        Assert.Equal((NarrowStart, NarrowTop), Placed("narrow.tmj", "").Camera);
    }

    /// <summary>
    /// A camera that only sets a computed Y shows the narrow scene as one that sets the same Y as a literal does, the
    /// image holding its start on the axis no call moves (#3631): the same X, scroll and background cells.
    /// </summary>
    [Fact]
    public void A_camera_that_sets_only_a_computed_y_shows_a_narrow_scene_as_one_that_sets_a_literal_y_does()
    {
        Assert.Equal(Placed("narrow.tmj", "Camera.SetY(0);"), Placed("narrow.tmj", "Camera.SetY(y);"));
    }

    /// <summary>
    /// In a game with a call that moves the camera's X, which has not run, <c>Camera.SetY</c> still leaves the X where
    /// the target starts it over the narrow scene: an X written as a literal 0 moves it from there too (#3609).
    /// </summary>
    [Theory]
    [InlineData("if (frames > 250) { Camera.SetX(x); } Camera.SetY(0);")]
    [InlineData("if (frames > 250) { Camera.SetX(x); } Camera.SetY(y);")]
    [InlineData("if (frames > 250) { Camera.SetX(0); } Camera.SetY(y);")]
    public void A_call_that_sets_the_camera_y_alone_leaves_its_x_at_the_start_in_a_game_that_moves_the_x(string placement)
    {
        Assert.Equal((NarrowStart, 0), Placed("narrow.tmj", placement).Camera);
    }

    /// <summary>
    /// <c>Camera.SetX</c> and <c>Camera.SetY</c> each leave the other axis where the other call put it, whichever runs
    /// first.
    /// </summary>
    [Theory]
    [InlineData("if (frames < 20) { Camera.SetX(8); } else { Camera.SetY(16); }")]
    [InlineData("if (frames < 20) { Camera.SetY(16); } else { Camera.SetX(8); }")]
    public void A_call_that_sets_one_axis_keeps_the_other_where_it_stands(string placement)
    {
        Assert.Equal((8, 16), Placed("large.tmj", placement).Camera);
    }

    /// <summary>
    /// After <c>Camera.Init</c> starts the camera again, a call that sets one axis leaves the other at the start, not
    /// where a call before the restart set it: an X of one byte, or of two set with both axes, or a Y.
    /// </summary>
    [Theory]
    [InlineData("Camera.SetX(40);", "Camera.SetY(16);", 0, 16)]
    [InlineData("Camera.SetPosition(300, 8);", "Camera.SetY(16);", 0, 16)]
    [InlineData("Camera.SetY(24);", "Camera.SetX(16);", 16, 0)]
    public void A_call_that_sets_one_axis_after_a_camera_restart_leaves_the_other_at_the_start(string before, string after, int x, int y)
    {
        Assert.Equal(
            (x, y),
            Placed("large.tmj", $"if (frames < 10) {{ {before} }} else {{ {after} }} if (frames == 10) {{ Camera.Init(64, 0, 40); }}").Camera);
    }

    /// <summary>
    /// A camera started again shows the scene's first screen, as a camera that never left it does, over what it
    /// streamed 300 pixels away (#3849): started by two calls written out, or through a function called twice, whether
    /// the target expands the function where each call stands or emits its body once, which both calls reach.
    /// </summary>
    [Theory]
    [InlineData("Camera.Init(64, 0, 40);", "")]
    [InlineData("Restart();", "inline void Restart() { Camera.Init(64, 0, 40); }")]
    [InlineData("Restart(frames);", SharedRestart)]
    public void A_camera_started_again_shows_the_scenes_first_screen(string start, string declarations)
    {
        var placement = $"if (frames == 10) {{ {start} }} if (frames > 10 && frames < 30) {{ Camera.SetPosition(300, 8); }} if (frames == 30) {{ {start} }}";

        Assert.Equal(
            Placed("large.tmj", "if (frames == 10) { Camera.Init(64, 0, 40); } if (frames > 250) { Camera.SetPosition(300, 8); }"),
            Placed("large.tmj", placement, declarations));
    }

    // A function large enough for every target to emit it once and call it.
    private const string SharedRestart = """
        static class Tally { static u16 sum; static u8 starts; }
        void Restart(u8 frames)
        {
            Camera.Init(64, 0, 40);
            Tally.sum += frames;
            Tally.sum += frames;
            Tally.sum += frames;
            Tally.sum += frames;
            Tally.sum += frames;
            Tally.sum += frames;
            Tally.starts += 1;
        }
        """;

    /// <summary>
    /// <c>Camera.SetPosition(0, 0)</c> takes the camera back to the scene's corner from where an earlier call put it, on
    /// both axes, as the same 0 computed does.
    /// </summary>
    [Fact]
    public void A_position_of_0_takes_the_camera_back_from_where_another_call_put_it()
    {
        Assert.Equal((0, 0), Placed("large.tmj", "if (frames < 20) { Camera.SetPosition(8, 16); } else { Camera.SetPosition(0, 0); }").Camera);
    }

    /// <summary>
    /// Under <c>Camera.Follow</c>, <c>Camera.SetX</c> and <c>Camera.SetY</c> in one frame, in either order, take the
    /// camera to both; after <c>Camera.StopFollow</c>, <c>Camera.SetX</c> leaves the Y where following left it.
    /// </summary>
    [Fact]
    public void A_followed_camera_set_on_one_axis_keeps_the_other_where_it_stands()
    {
        using var fixture = new CameraFollowFixture();
        var run = Target.Run(CameraFollowFixture.OneAxisSource, fixture.DirectoryPath);
        for (var stage = 1; stage <= 4; stage++)
        {
            run.RunUntil("game.stage", stage);
        }

        run.RunUntil("game.done", 1);
        Assert.Equal(0, run.Resets);
        Assert.Equal(
            (40, 30, 24, 20, 8, run.Signed("game.heldY")),
            (run.Signed("game.firstX"), run.Signed("game.firstY"), run.Signed("game.secondX"), run.Signed("game.secondY"),
                run.Signed("game.stoppedX"), run.Signed("game.stoppedY")));
    }

    /// <summary>
    /// Under <c>Camera.Follow</c>, a game whose one placement is <c>Camera.SetPosition</c>, <c>Camera.SetX</c> or
    /// <c>Camera.SetY</c> pauses following and takes the camera to what it sets; an axis it does not set (null) stays where
    /// following left it.
    /// </summary>
    [Theory]
    [InlineData("Camera.SetPosition(12, 10);", 12, 10)]
    [InlineData("Camera.SetX(12);", 12, null)]
    [InlineData("Camera.SetY(10);", null, 10)]
    public void A_followed_camera_goes_where_its_one_placement_sets_it(string placement, int? x, int? y)
    {
        using var fixture = new CameraFollowFixture();
        var run = Target.Run(CameraFollowFixture.OnePlacementSource(placement), fixture.DirectoryPath);
        run.RunUntil("game.stage", 1);
        run.RunUntil("game.done", 1);
        Assert.Equal(0, run.Resets);
        Assert.Equal(
            (x ?? run.Signed("game.followedX"), y ?? run.Signed("game.followedY")),
            (run.Signed("game.placedX"), run.Signed("game.placedY")));
    }

    private Placement Placed(string scene, string placement, string declarations = "")
    {
        using var fixture = new CameraFollowFixture();
        var run = Target.Run(Source(scene, placement, declarations), fixture.DirectoryPath);
        run.RunUntil("done", 1);
        Assert.Equal(0, run.Resets);
        return new Placement((run.Signed("cameraX"), run.Signed("cameraY")), run.ShownScrollX, run.ShownScrollY, string.Join(",", run.BackgroundCells));
    }

    // The values the variables hold change only past the frames observed, so they are not constants.
    private static string Source(string scene, string placement, string declarations) => $$"""
        import RetroSharp.Portable2D;

        {{declarations}}

        void Main()
        {
            Video.Init();
            Scene.Load("{{scene}}");
            i16 cameraX = 99;
            i16 cameraY = 99;
            u8 done = 0;
            i16 x = 0;
            i16 y = 0;
            u8 frames = 0;
            while (true)
            {
                {{placement}}
                Video.WaitVBlank();
                Camera.Apply();
                cameraX = Camera.X();
                cameraY = Camera.Y();
                if (frames == 40) { done = 1; }
                if (frames == 200) { x = 8; y = 8; }
                if (frames < 250) { frames += 1; }
            }
        }
        """;

    private sealed record Placement((int X, int Y) Camera, int ScrollX, int ScrollY, string Cells);
}
