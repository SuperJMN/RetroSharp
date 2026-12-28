namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using RetroSharp.Sdk;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Camera follow on one target, the same on every target: the follow window, the follow profile and the
/// lookahead move the camera as the screen of the target fits them, without jitter and within the world.
/// A policy the build cannot decide is <see cref="CameraFollowDynamicPolicyTests"/>'s, a class of its own because a
/// class's tests run one after another and a build with that policy is slow.
/// Each target project derives a sealed class that names its <see cref="ITargetUnderTest"/>, the
/// window and lookahead values its screen fits and the worlds its activation takes.
/// </summary>
[LongRunning]
public abstract class CameraFollowTests
{
    // lookahead.tmj, 64 by 48 tiles of 8 pixels.
    private const int WorldWidth = 512;
    private const int WorldHeight = 384;

    internal abstract ITargetUnderTest Target { get; }

    /// <summary>A follow window this screen fits, as <c>Camera.SetFollowWindow</c> takes it.</summary>
    internal abstract (int Left, int Right, int Top, int Bottom) FollowWindow { get; }

    /// <summary>A step back and forth on each frame that the lookahead camera of this screen ignores.</summary>
    internal abstract int LookaheadJitter { get; }

    /// <summary>The fewest pixels the 20-pixel horizontal lookahead shows ahead when the target moves left.</summary>
    internal abstract int LeftLookahead { get; }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Fixed_follow_window_waits_for_the_edge_and_applies_the_selected_vertical_policy(bool bottomLock)
    {
        using var fixture = new CameraFollowFixture();
        var (left, right, top, bottom) = FollowWindow;
        var run = Target.Run(CameraFollowFixture.FollowWindowRegression(left, right, top, bottom, bottomLock), fixture.DirectoryPath);
        run.RunUntil("game.done", 1);
        Assert.Equal(right, run.Unsigned("game.initialScreenX"));
        Assert.Equal(right, run.Unsigned("game.forwardScreenX"));
        Assert.Equal(run.Unsigned("game.steadyX"), run.Unsigned("game.correctionX"));
        Assert.Equal(run.Unsigned("game.steadyX"), run.Unsigned("game.restoredX"));
        Assert.Equal(left, run.Unsigned("game.reverseScreenX"));
        Assert.True(run.Unsigned("game.reverseCameraX") < run.Unsigned("game.steadyX"));
        if (bottomLock)
        {
            Assert.Equal(WorldHeight - Target.ScreenHeight, run.Unsigned("game.initialCameraY"));
            Assert.Equal(run.Unsigned("game.initialCameraY"), run.Unsigned("game.reverseCameraY"));
        }
        else
        {
            Assert.True(run.Unsigned("game.reverseCameraY") < run.Unsigned("game.initialCameraY"));
        }
        run.AssertVideoSafe();
        Assert.Equal(0, run.Resets);
    }

    [Fact]
    public void Follow_profile_centers_x_and_waits_for_the_y_reversal_threshold()
    {
        using var fixture = new CameraFollowFixture();
        // A centered axis ignores its lead and threshold: the horizontal ones here must not move the camera.
        var run = Target.Run(CameraFollowFixture.FollowProfileRegression(CameraFollowFixture.CenteredAxisFollowSetup), fixture.DirectoryPath);
        AssertCentersXAndWaitsForTheYReversal(Target, run);
    }

    [Fact]
    public void Zero_lookahead_keeps_the_legacy_camera_still_on_a_small_correction()
    {
        using var fixture = new CameraFollowFixture();
        Assert.Equal(Run(false), Run(true));

        (int RightX, int CorrectionX) Run(bool configure)
        {
            var run = Target.Run(CameraFollowFixture.ZeroLookaheadParityRegression(configure), fixture.DirectoryPath);
            run.RunUntil("game.done", 1);
            return (run.Unsigned("game.rightX"), run.Unsigned("game.correctionX"));
        }
    }

    // Every policy keeps a 16x16 hero's centre where it says on the screen, so the margins ahead of it are equal on both
    // sides of each axis (#4163): the default dead zone, from 3/8 to 5/8 of each axis; centred axes, at the middle; a
    // window 16 pixels each side of the middle, where the follow first places the centre at its right and bottom edges;
    // and a 16-pixel horizontal lead, which keeps the centre 16 pixels behind the middle, on the side it comes from.
    [Theory]
    [InlineData("default")]
    [InlineData("centred")]
    [InlineData("window")]
    [InlineData("lead")]
    public void Every_policy_keeps_a_sized_target_centre_where_it_says(string policy)
    {
        var (width, height) = (Target.ScreenWidth, Target.ScreenHeight);
        var (setup, start, marginX, marginY) = policy switch
        {
            "default" => ("", (width / 2 - 8, height / 2 - 8), width * 3 / 8 - 8, height * 3 / 8 - 8),
            "centred" => ("Camera.SetFollowProfile(0, 0, 1, 1, true, true);", (width / 2 - 8, height / 2 - 8), width / 2 - 8, height / 2 - 8),
            "window" => ("Camera.SetFollowWindow(Viewport.Width / 2 - 16, Viewport.Width / 2 + 16, Viewport.Height / 2 - 16, Viewport.Height / 2 + 16);",
                (width / 2 + 8, height / 2 + 8), width / 2 - 24, height / 2 - 24),
            _ => ("Camera.SetLookahead(16, 0);", (width / 2 - 8, height / 2 - 8), width / 2 + 8, height * 3 / 8 - 8),
        };
        using var fixture = new CameraFollowFixture();
        var run = Target.Run(CameraFollowFixture.CentredTargetRegression(setup), fixture.DirectoryPath);
        run.RunUntil("game.done", 1);
        Assert.Equal(
            (start.Item1, start.Item2, marginX, marginX, marginY, marginY),
            (run.Signed("game.startX"), run.Signed("game.startY"), run.Signed("game.leftMargin"), run.Signed("game.rightMargin"),
                run.Signed("game.topMargin"), run.Signed("game.bottomMargin")));
        run.AssertVideoSafe();
        Assert.Equal(0, run.Resets);
    }

    [Fact]
    public void Small_direction_changes_do_not_move_the_lookahead_camera()
    {
        using var fixture = new CameraFollowFixture();
        var run = Target.Run(CameraFollowFixture.LookaheadJitterRegression(LookaheadJitter), fixture.DirectoryPath);
        run.RunUntil("game.done", 1);
        run.AssertValues("game.startupMoved=0 game.jitterMoved=0 game.jitterTicks=24");
        Assert.True(run.Unsigned("game.reverseX") < run.Unsigned("game.steadyX"));
        Assert.True(run.Unsigned("game.reverseY") < run.Unsigned("game.steadyY"));
        run.AssertVideoSafe();
        Assert.Equal(0, run.Resets);
    }

    [Fact]
    public void Directional_lookahead_tracks_each_axis_reverses_and_clamps_at_world_edges()
    {
        using var fixture = new CameraFollowFixture();
        var baseline = Run(0, 0, configure: false);
        var zero = Run(0, 0);
        var horizontal = Run(20, 0);
        var vertical = Run(0, 20);
        var clamped = Run(-5, 1000);

        Assert.Equal(baseline, zero);
        Assert.True(horizontal.ForwardX > baseline.ForwardX);
        Assert.True(horizontal.ReverseX < baseline.ReverseX);
        Assert.True(160 - horizontal.ReverseX >= LeftLookahead,
            $"Moving left should show at least {LeftLookahead} pixels ahead; screenX={160 - horizontal.ReverseX}.");
        Assert.Equal(baseline.ForwardY, horizontal.ForwardY);
        Assert.Equal(baseline.ReverseY, horizontal.ReverseY);
        Assert.True(vertical.ForwardY > baseline.ForwardY);
        Assert.True(vertical.ReverseY < baseline.ReverseY);
        Assert.Equal(baseline.ForwardX, vertical.ForwardX);
        Assert.Equal(baseline.ReverseX, vertical.ReverseX);
        // Lead is clamped to zero through a quarter of the viewport on each axis.
        Assert.Equal(Run(0, Target.ScreenHeight / 4), clamped);
        Assert.Equal(baseline.ForwardX, clamped.ForwardX);

        (int ForwardX, int ForwardY, int ReverseX, int ReverseY) Run(int x, int y, bool configure = true)
        {
            var run = Target.Run(CameraFollowFixture.LookaheadRegression(x, y, configure), fixture.DirectoryPath);
            var frames = 0;
            while (run.Unsigned("game.ticks") < 10 && frames < 320) run.RunFrames(++frames);
            Assert.Equal(10, run.Unsigned("game.ticks"));
            run.RunFrames(frames + 40);
            Assert.Equal(50, run.Unsigned("game.ticks"));
            run.RunUntil("game.done", 1);
            Assert.Equal(0, run.Unsigned("game.jumped"));
            Assert.Equal(run.Unsigned("game.forwardX"), run.Unsigned("game.idleX"));
            Assert.Equal(run.Unsigned("game.forwardY"), run.Unsigned("game.idleY"));
            Assert.Equal(WorldWidth - Target.ScreenWidth, run.Unsigned("game.edgeX"));
            Assert.Equal(WorldHeight - Target.ScreenHeight, run.Unsigned("game.edgeY"));
            run.AssertVideoSafe();
            Assert.Equal(0, run.Resets);
            return (run.Unsigned("game.forwardX"), run.Unsigned("game.forwardY"), run.Unsigned("game.reverseX"), run.Unsigned("game.reverseY"));
        }
    }

    /// <summary>
    /// What a game's <c>Start</c> runs before <c>Camera.Follow</c>. In the first the boot holds the one scene's display
    /// off for the follow's first settle (#2370), and a second camera initialization restarts the camera while the boot
    /// still holds the display, before the settle places the camera far enough to write columns. In the second, an
    /// activation of its only scene that never runs, behind a condition read at run time, makes the program show its
    /// scenes itself: the follow holds no boot display.
    /// </summary>
    public static TheoryData<string> BeforeFollow => new()
    {
        "Camera.Init(64, 0, 48); Camera.Init(64, 0, 48);",
        "u8 never = 0; if (never == 1) { Scene.Activate(Large); }",
    };

    [Theory]
    [MemberData(nameof(BeforeFollow))]
    public void A_program_shows_the_followed_scene_once_the_follow_has_placed_the_camera(string beforeRegistration) =>
        AssertShowsTheFollowedSceneOnce(Target, beforeRegistration);

    /// <summary>
    /// Up to frame 200, the display comes on once and stays on with the followed scene: no camera the follow has not
    /// placed flashes on screen.
    /// </summary>
    internal static void AssertShowsTheFollowedSceneOnce(ITargetUnderTest target, string beforeRegistration)
    {
        using var fixture = new CameraFollowFixture();
        var run = target.Run(CameraFollowFixture.FollowProfileRegression(CameraFollowFixture.CompactFollowSetup, beforeRegistration), fixture.DirectoryPath);
        RunShowingOnce(run, frame => frame >= 200, "the follow has settled");
        run.AssertVideoSafe();
        Assert.Equal(0, run.Resets);
    }

    // Advances `run` until `stop(frame)` holds, asserting that the display turns on once and remains on, and invokes
    // `onFirstShown` on the first frame the display turns on.
    private static void RunShowingOnce(ProgramRun run, Func<int, bool> stop, string context, Action? onFirstShown = null)
    {
        var (shown, on, frames) = (0, false, 0);
        while (!stop(frames))
        {
            run.RunFrames(++frames);
            if (run.DisplayOn && !on)
            {
                shown++;
                if (shown == 1) onFirstShown?.Invoke();
            }

            on = run.DisplayOn;
        }

        Assert.True(on, $"The display is off once {context}.");
        Assert.Equal(1, shown);
    }

    /// <summary>
    /// A <c>Camera.SetPosition</c>, <c>Camera.SetX</c> or <c>Camera.SetY</c> before <c>Camera.Follow</c> (directly,
    /// after a <c>Camera.Init</c> in <c>Main</c>, or through a helper under a runtime condition that holds) makes a
    /// placed start (#3013): the camera settles unseen to that placement, shows it on the first frame with the display
    /// coming on once, and walks from there to the target while the game runs.
    /// </summary>
    [Theory]
    [InlineData("", "Camera.SetPosition(32, 0);", "", 32, 0)]
    [InlineData("Camera.Init(64, 0, 48); ", "Camera.SetPosition(32, 0);", "", 32, 0)]
    [InlineData("", "Camera.SetPosition(120, 64);", "", 120, 64)]
    [InlineData("", "Camera.SetX(32);", "", 32, 0)]
    [InlineData("", "Camera.SetY(48);", "", 0, 48)]
    [InlineData("", "Camera.SetPosition(32, 0); Camera.Init(64, 0, 48); Camera.SetY(48);", "", 0, 48)]
    [InlineData("", "u8 place = 1; PlaceIf(place);", "void PlaceIf(u8 place) { if (place == 1) { Camera.SetPosition(32, 0); } }", 32, 0)]
    public void A_camera_placed_before_the_follow_walks_to_the_target(
        string beforeRun, string beforeRegistration, string declarations, int expectedX, int expectedY) =>
        AssertPlacedStartShowsAndWalksToTarget(Target, beforeRun, beforeRegistration, declarations, expectedX, expectedY);

    /// <summary>
    /// Proves that a placed start settles unseen to <paramref name="expectedX"/>, <paramref name="expectedY"/> before
    /// the display comes on once, reports that placement on the first frame, and walks from there to the target at x 250.
    /// </summary>
    internal static void AssertPlacedStartShowsAndWalksToTarget(
        ITargetUnderTest target, string beforeRun, string beforeRegistration, string declarations, int expectedX, int expectedY)
    {
        using var fixture = new CameraFollowFixture();
        var source = CameraFollowFixture.FollowProfileRegression(
                CameraFollowFixture.CompactFollowSetup,
                beforeRegistration,
                declarations: declarations,
                firstFrame: "firstX = Camera.X(); firstY = Camera.Y(); firstRecorded = 1;",
                fields: "i16 firstX; i16 firstY; u8 firstRecorded;")
            .Replace("void Main() { ", "void Main() { " + beforeRun, StringComparison.Ordinal);
        var run = target.Run(source, fixture.DirectoryPath);
        RunShowingOnce(run, frame => run.Byte("game.done") != 0 || frame >= 1200, "the follow has finished",
            () => Assert.Equal(1, run.Byte("game.firstRecorded")));

        Assert.Equal(1, run.Byte("game.done"));
        Assert.Equal(expectedX, run.Signed("game.firstX"));
        Assert.Equal(expectedY, run.Signed("game.firstY"));
        Assert.Equal(target.ScreenWidth / 2, run.Unsigned("game.forwardScreenX"));
        run.AssertVideoSafe();
        Assert.Equal(0, run.Resets);
    }

    /// <summary>
    /// A camera placed before <c>Camera.Follow</c> in a program that also places the camera after registration
    /// (<c>Positioned</c> and <c>PlacedStart</c>) still shows the initial placement on the first frame, walks to the
    /// target, and later pauses following to move to the post-registration placement (#3013).
    /// </summary>
    [Theory]
    [InlineData("Camera.SetPosition(32, 0);", "Camera.SetPosition(16, 24);", 32, 0)]
    [InlineData("Camera.SetX(32); Camera.SetY(48);", "Camera.SetX(16); Camera.SetY(24);", 32, 48)]
    public void A_camera_placed_before_and_after_the_follow_honors_both_placements(
        string before, string after, int expectedX, int expectedY) =>
        AssertPlacedBeforeAndAfterFollow(Target, before, after, expectedX, expectedY);

    internal static void AssertPlacedBeforeAndAfterFollow(
        ITargetUnderTest target,
        string before = "Camera.SetPosition(32, 0);",
        string after = "Camera.SetPosition(16, 24);",
        int expectedX = 32,
        int expectedY = 0)
    {
        using var fixture = new CameraFollowFixture();
        var source = ScriptedGame.Source(
            "SceneAsset Large = Scene.Load(\"lookahead.tmj\"); struct Enemy : ICameraTarget { i16 x; i16 y; inline pure i16 X() => x; inline pure i16 Y() => y; }",
            "Enemy enemy; i16 firstX; i16 firstY; u8 firstRecorded; i16 followedScreenX; i16 manualX; i16 manualY; u8 done;",
            $"enemy.x = 250; enemy.y = 160; {before} Camera.Follow(enemy); " + CameraFollowFixture.CompactFollowSetup,
            "firstX = Camera.X(); firstY = Camera.Y(); firstRecorded = 1;",
            ScriptedGame.Wait(60),
            $"followedScreenX = enemy.x - Camera.X(); {after}",
            ScriptedGame.Wait(120),
            "manualX = Camera.X(); manualY = Camera.Y(); done = 1;");
        var run = target.Run(source, fixture.DirectoryPath);
        RunShowingOnce(run, frame => run.Byte("game.done") != 0 || frame >= 1200, "the follow has finished",
            () => Assert.Equal(1, run.Byte("game.firstRecorded")));

        Assert.Equal(1, run.Byte("game.done"));
        Assert.Equal(expectedX, run.Signed("game.firstX"));
        Assert.Equal(expectedY, run.Signed("game.firstY"));
        Assert.Equal(target.ScreenWidth / 2, run.Unsigned("game.followedScreenX"));
        Assert.Equal(16, run.Signed("game.manualX"));
        Assert.Equal(24, run.Signed("game.manualY"));
        run.AssertVideoSafe();
        Assert.Equal(0, run.Resets);
    }

    /// <summary>
    /// A <c>Camera.SetPosition</c> before <c>Camera.Follow</c> in a program that declares two scenes without activating
    /// any (unheld boot on targets whose multi-scene adapter does not hold the boot display) still shows the placement
    /// on the first frame and walks to the target (#3013).
    /// </summary>
    [Fact]
    public void A_camera_placed_before_the_follow_with_a_second_unactivated_scene_shows_the_placement()
    {
        using var fixture = new CameraFollowFixture();
        var source = CameraFollowFixture.FollowProfileRegression(
                CameraFollowFixture.CompactFollowSetup,
                "Camera.SetPosition(32, 0);",
                declarations: "SceneAsset Small = Scene.Load(\"small.tmj\");",
                firstFrame: "firstX = Camera.X(); firstY = Camera.Y();",
                fields: "i16 firstX; i16 firstY;");
        var run = Target.Run(source, fixture.DirectoryPath);
        run.RunUntil("game.done", 1);
        Assert.Equal(32, run.Signed("game.firstX"));
        Assert.Equal(0, run.Signed("game.firstY"));
        Assert.Equal(Target.ScreenWidth / 2, run.Unsigned("game.forwardScreenX"));
        run.AssertVideoSafe();
        Assert.Equal(0, run.Resets);
    }

    /// <summary>
    /// A <c>Camera.Init</c> after the placement clears the staged placement, and a runtime-conditional placement whose
    /// condition is false leaves the camera unplaced: in both cases the follow settles unseen onto the target before the
    /// first frame (#1717, #3013).
    /// </summary>
    [Theory]
    [InlineData("Camera.SetPosition(32, 0); Camera.Init(64, 0, 48);", "")]
    [InlineData("u8 place = 0; PlaceIf(place);", "void PlaceIf(u8 place) { if (place == 1) { Camera.SetPosition(32, 0); } }")]
    public void A_camera_initialized_after_its_placement_starts_on_the_target(string beforeRegistration, string declarations)
    {
        using var fixture = new CameraFollowFixture();
        var run = Target.Run(CameraFollowFixture.FollowProfileRegression(CameraFollowFixture.CompactFollowSetup,
            beforeRegistration, declarations: declarations, firstFrame: "firstX = Camera.X(); firstRecorded = 1;", fields: "i16 firstX; u8 firstRecorded;"), fixture.DirectoryPath);
        RunShowingOnce(run, frame => run.Byte("game.done") != 0 || frame >= 1200, "the follow has finished",
            () => Assert.Equal(1, run.Byte("game.firstRecorded")));

        Assert.Equal(1, run.Byte("game.done"));
        Assert.Equal(250 - (Target.ScreenWidth / 2), run.Signed("game.firstX"));
        run.AssertVideoSafe();
        Assert.Equal(0, run.Resets);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Vertical_follow_prevents_the_fixed_camera_regression(bool follow)
    {
        using var fixture = new CameraFollowFixture();
        var run = Target.Run(CameraFollowFixture.VerticalRegression(follow), fixture.DirectoryPath);
        run.RunUntil("game.done", 1);
        Assert.Equal(follow ? 0 : 1, run.Unsigned("game.invisible"));
        if (follow) Assert.True(run.Value("game.finalY") < run.Value("game.initialY"));
        else Assert.Equal(run.Value("game.initialY"), run.Value("game.finalY"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Registered_enemy_follows_both_axes_preserves_manual_mode_and_reuses_worlds_safely(bool activateWorlds)
    {
        using var fixture = new CameraFollowFixture();
        var run = Target.Run(activateWorlds ? CameraFollowFixture.Source : CameraFollowFixture.SingleWorldSource, fixture.DirectoryPath);
        run.RunUntil("game.done", 1);
        var (largeX, largeY) = MaximumCamera(fixture.LargeSize);
        Assert.Equal(run.Unsigned("game.startX"), run.Unsigned("game.quietX"));
        Assert.Equal(run.Unsigned("game.startY"), run.Unsigned("game.quietY"));
        Assert.True(run.Unsigned("game.ascendedX") < run.Unsigned("game.startX"));
        Assert.True(largeY == 0
            ? run.Unsigned("game.ascendedY") == 0
            : run.Unsigned("game.ascendedY") < run.Unsigned("game.startY"));
        Assert.Equal(0, run.Byte("game.outside"));
        Assert.Equal(largeX, run.Unsigned("game.edgeX"));
        Assert.Equal(largeY, run.Unsigned("game.edgeY"));
        Assert.Equal(12, run.Unsigned("game.manualX"));
        Assert.Equal(Math.Min(10, largeY), run.Unsigned("game.manualY"));
        Assert.True(run.Unsigned("game.resumedX") > run.Unsigned("game.manualX"));
        Assert.True(largeY == 0
            ? run.Unsigned("game.resumedY") == 0
            : run.Unsigned("game.resumedY") > run.Unsigned("game.manualY"));
        if (activateWorlds)
        {
            var (smallX, smallY) = MaximumCamera(fixture.SmallSize);
            Assert.Equal(smallX, run.Unsigned("game.smallX"));
            Assert.Equal(smallY, run.Unsigned("game.smallY"));
            Assert.Equal(largeX, run.Unsigned("game.reusedX"));
            Assert.Equal(largeY, run.Unsigned("game.reusedY"));
        }
        Assert.Equal(0, run.Unsigned("game.originX"));
        Assert.Equal(0, run.Unsigned("game.originY"));
        run.AssertVideoSafe();
        Assert.Equal(0, run.Resets);
    }

    // The platformer template's staircase, run by Game.Run and played closed-loop from the game's player: it walks
    // to the right-hand pipe, jumps onto it and jumps left up the reverse staircase, from each of two power-ons.
    [Fact]
    public void Staircase_ascent_keeps_the_player_visible_and_video_writes_safe_after_each_boot()
    {
        var directory = CameraFollowFixture.StaircaseDirectory;
        var build = Target.Build(File.ReadAllText(Path.Combine(directory, "main.rcs")), directory);
        for (var boot = 0; boot < 2; boot++)
        {
            var run = Target.Run(build);
            var frames = 0;
            // Power-on writes the snapshot twice, as it clears RAM and as it sets the library's fields; the first poll
            // of the game loop is the third write.
            AdvanceUntil([], () => Grounded() && PlayerY() == 241 && run.Writes(RuntimeByte.InputPrevious) > 2, 180, "The game loop did not start with the player on the lower floor.");

            AdvanceRightToPipe();
            ReleaseInput();
            var initialCameraY = run.ShownScrollY;

            var lowerFloorY = PlayerY();
            JumpAndLand(["A"], 120, "The jump onto the right-hand pipe did not land.");
            Assert.True(PlayerY() < lowerFloorY, $"The player did not land on the right-hand pipe: y={PlayerY()}.");

            for (var jump = 0; PlayerY() >= 80 && jump < 4; jump++)
            {
                ReleaseInput();
                var previousX = PlayerX();
                var previousY = PlayerY();
                JumpAndLand(["Left", "A"], 120, "A reverse-staircase jump did not land.");
                Assert.True(PlayerX() < previousX, "A reverse-staircase jump did not move left.");
                Assert.True(PlayerY() <= previousY, "A reverse-staircase jump descended instead of retaining or gaining height.");
            }

            var playerY = PlayerY();
            var cameraY = run.ShownScrollY;
            // Measured under Game.Run (Nov 2026): 468 frames on Game Boy and 491 on NES for the first boot, as in the
            // fixture's former own loop (468 and 488). 800 leaves a margin but fails if the game's step rate halves.
            Assert.True(frames < 800, $"The ascent took {frames} frames, more than the 800 allowed.");
            Assert.True(playerY < 80, $"The player did not reach the upper staircase: y={playerY}.");
            Assert.InRange(cameraY, 0, initialCameraY - 1);
            Assert.InRange(playerY - cameraY, 0, Target.ScreenHeight - 32);
            Assert.InRange(run.Word("RetroSharp_Portable2D___rs_follow_Camera::x"), 0, WorldWidth - Target.ScreenWidth);
            run.AssertVideoSafe();
            Assert.Equal(0, run.Resets);

            void AdvanceUntil(IReadOnlyList<string> buttons, Func<bool> condition, int maximumPhysicalFrames, string failure)
            {
                for (var frame = 0; frame < maximumPhysicalFrames && !condition(); frame++)
                {
                    Advance(buttons);
                }

                Assert.True(condition(), $"{failure} x={PlayerX()}, y={PlayerY()}, grounded={Grounded()}, frame={frames}.");
            }

            void JumpAndLand(IReadOnlyList<string> buttons, int maximumPhysicalFrames, string failure)
            {
                var sawAirborne = false;
                for (var frame = 0; frame < maximumPhysicalFrames; frame++)
                {
                    Advance(buttons);
                    sawAirborne |= !Grounded();
                    if (sawAirborne && Grounded())
                    {
                        return;
                    }
                }

                Assert.Fail($"{failure} x={PlayerX()}, y={PlayerY()}, grounded={Grounded()}, frame={frames}.");
            }

            void AdvanceRightToPipe()
            {
                const int pipeX = 416;
                for (var obstacle = 0; obstacle < 8 && PlayerX() < pipeX; obstacle++)
                {
                    var previousX = PlayerX();
                    var stableFrames = 0;
                    for (var frame = 0; frame < 400 && PlayerX() < pipeX && stableFrames < 12; frame++)
                    {
                        Advance(["Right"]);
                        var currentX = PlayerX();
                        stableFrames = Grounded() && currentX == previousX ? stableFrames + 1 : 0;
                        previousX = currentX;
                    }

                    if (PlayerX() >= pipeX)
                    {
                        return;
                    }

                    var approachX = PlayerX();
                    var approachY = PlayerY();
                    ReleaseInput();
                    JumpAndLand(["Right", "A"], 160, "A rightward staircase jump did not land.");
                    Assert.True(PlayerX() > approachX, "A rightward staircase jump did not clear its obstacle.");
                    Assert.True(PlayerY() <= approachY, "A rightward staircase jump descended instead of retaining or gaining height.");
                }

                Assert.True(PlayerX() >= pipeX, $"The player did not align with the right-hand pipe: x={PlayerX()}, y={PlayerY()}.");
            }

            // Two input snapshots with nothing held: the game has seen the release.
            void ReleaseInput()
            {
                var releasedSnapshots = run.Writes(RuntimeByte.InputPrevious) + 2;
                AdvanceUntil([], () => run.Writes(RuntimeByte.InputPrevious) >= releasedSnapshots, 16, "Input release did not reach two gameplay boundaries.");
            }

            void Advance(IReadOnlyList<string> buttons)
            {
                run.Held.Clear();
                run.Held.UnionWith(buttons.Select(button => button.ToLowerInvariant()));
                frames++;
                run.RunFrames(frames);
            }

            int PlayerX() => run.Word("game.player.x");
            int PlayerY() => run.Word("game.player.y");
            bool Grounded() => run.Byte("game.player.grounded") != 0;
        }
    }

    // Before any activation the camera follows within the first world the game declares, the one the boot shows, whether
    // the game never activates another or opens a door to one later.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Several_worlds_follow_within_the_first_before_an_activation(bool doorLater)
    {
        using var fixture = new CameraFollowFixture();
        var source = doorLater
            ? CameraFollowFixture.Source.Replace("Scene.Activate(Large); enemy.x = 300;", "enemy.x = 300;", StringComparison.Ordinal)
            : CameraFollowFixture.SingleWorldSource.Replace(
                "SceneAsset Large = Scene.Load(\"large.tmj\");",
                "SceneAsset Large = Scene.Load(\"large.tmj\");\nSceneAsset Small = Scene.Load(\"small.tmj\");",
                StringComparison.Ordinal);
        var run = Target.Run(source, fixture.DirectoryPath);
        run.RunUntil("game.done", 1);
        Assert.True(run.Word("game.startX") > 0, $"The camera stayed at X {run.Word("game.startX")} with the target at X 300.");
        Assert.True(run.Word("game.edgeX") > run.Word("game.startX"), "The camera did not follow the target right.");
        run.AssertVideoSafe();
    }

    [Fact]
    public void Constants_of_a_physical_namespace_project_configure_the_static_follow_policy()
    {
        using var fixture = new CameraFollowFixture();
        const string lead = "Viewport.Height == 144 ? 36 : 40";
        var literal = Build(CameraFollowFixture.FollowProfileRegression(
            $"Camera.SetFollowProfile(0, {lead}, 1, {lead}, true, false);"));

        Assert.Equal(literal, Build(CameraFollowFixture.FollowProfileRegression(
            "Camera.SetFollowProfile(0, Lead, 1, Lead, true, false);",
            declarations: $"const i16 Lead = {lead};")));
        Assert.Equal(literal, Build(CameraFollowFixture.FollowProfileRegression(
            "Camera.SetFollowProfile(0, Follow.Lead, 1, Follow.Lead, true, false);",
            declarations: $"static class Follow {{ const i16 Lead = {lead}; }}")));
        Assert.Equal(literal, Build(CameraFollowFixture.FollowProfileRegression(
            "Camera.SetFollowProfile(verticalThreshold: Follow.Lead, centerVertical: false, horizontalLead: 0, " +
            "centerHorizontal: true, horizontalThreshold: 1, verticalLead: Lead);",
            declarations: $"const i16 Lead = {lead}; static class Follow {{ const i16 Lead = {lead}; }}")));

        var condition = Build(CameraFollowFixture.FollowProfileRegression(CameraFollowFixture.NamedConstantCondition("144")));
        Assert.Equal(condition, Build(CameraFollowFixture.FollowProfileRegression(
            CameraFollowFixture.NamedConstantCondition("Short"), declarations: "const i16 Short = 144;")));
        Assert.Equal(condition, Build(CameraFollowFixture.FollowProfileRegression(
            CameraFollowFixture.NamedConstantCondition("View.Short"), declarations: "static class View { const i16 Short = 144; }")));

        // A const local to the first method of a class is not a member of it.
        var undeclared = DiagnosticAssert.ThrowsCode(() => Build(CameraFollowFixture.FollowProfileRegression(
            CameraFollowFixture.NamedConstantCondition("View.Short"), declarations: "struct View { void M() { const i16 Short = 144; } }")), DiagnosticCodes.UndeclaredVariable);
        Assert.Contains("View.Short'", undeclared.Message, StringComparison.Ordinal);

        // Only `Name` and `Class.Name` resolve completely; a longer chain whose first name nothing declares is an error
        // at that name.
        // It compiles without the composer, whose name mangling would rename the chain the error names.
        var chained = DiagnosticAssert.ThrowsCode(() => Target.Compile(CameraFollowFixture.FollowProfileRegression(
            CameraFollowFixture.NamedConstantCondition("X.View.Short"), declarations: "static class View { const i16 Short = 144; }"), fixture.DirectoryPath), DiagnosticCodes.UndeclaredVariable);
        Assert.Contains("Use of undeclared name 'X'", chained.Message, StringComparison.Ordinal);

        byte[] Build(string source)
        {
            var sourceRoot = Path.Combine(fixture.DirectoryPath, "src");
            var physical = SdkProjectSources.InNamespaces(
                [new PhysicalNamespaceSourceFile(Path.Combine(sourceRoot, "main.rcs"), source)], "Lift", sourceRoot);
            return Target.Compile(physical, fixture.DirectoryPath);
        }
    }

    // Per target because the Viewport conditions select 36 on the Game Boy screen and 40 on the NES one: the
    // equivalent spellings of one static policy build the same program, which another policy does not.
    [Fact]
    public void Equivalent_static_follow_profiles_build_the_same_program()
    {
        using var fixture = new CameraFollowFixture();
        var roms = CameraFollowFixture.EquivalentStaticFollowProfiles()
            .Select(source => Target.Compile(source, fixture.DirectoryPath))
            .ToArray();
        Assert.All(roms, rom => Assert.Equal(roms[0], rom));
        Assert.NotEqual(roms[0], Target.Compile(
            CameraFollowFixture.FollowProfileRegression("Camera.SetFollowProfile(0, 20, 1, 20, true, false);"), fixture.DirectoryPath));
    }

    // The highest camera position a world of this size in pixels allows on this screen.
    private (int X, int Y) MaximumCamera((int Width, int Height) world) =>
        (Math.Max(0, world.Width - Target.ScreenWidth), Math.Max(0, world.Height - Target.ScreenHeight));

    /// <summary>The follow profile with the vertical lead this screen fits centers x and moves y only past the threshold.</summary>
    internal static void AssertCentersXAndWaitsForTheYReversal(ITargetUnderTest target, ProgramRun run)
    {
        run.RunUntil("game.done", 1);
        Assert.Equal(target.ScreenWidth / 2, run.Unsigned("game.forwardScreenX"));
        Assert.Equal(target.ScreenWidth / 2, run.Unsigned("game.correctionScreenX"));
        Assert.Equal(run.Unsigned("game.forwardY"), run.Unsigned("game.correctionY"));
        Assert.True(run.Unsigned("game.reverseY") < run.Unsigned("game.correctionY"));
        run.AssertVideoSafe();
        Assert.Equal(0, run.Resets);
    }
}
