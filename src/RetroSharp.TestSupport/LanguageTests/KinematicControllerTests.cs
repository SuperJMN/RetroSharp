namespace RetroSharp.TestSupport;

using RetroSharp.TestFixtures;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// The SDK's RetroSharp.Kinematics library on every target that runs it, through the kinematic
/// controller fixture (<see cref="KinematicFixture.Sdk"/>): the body, its horizontal, vertical and
/// discrete profiles, one-way platforms and edited state. Each target project derives a sealed class
/// that names its <see cref="ITargetUnderTest"/>.
/// </summary>
[LongRunning]
public abstract class KinematicControllerTests(ITestOutputHelper output)
{
    private const string Step = "body.Step(rules, axis, Input.IsDown(Button.B), pressed, Input.IsDown(Button.A), 496, 304);";

    internal abstract ITargetUnderTest Target { get; }

    private KinematicControllerScenario Scenario => new(Target, output.WriteLine, Kinematics);

    private static KinematicFixture Kinematics => KinematicFixture.Sdk;

    [Theory]
    [InlineData(16)]
    [InlineData(18)]
    public void Horizontal_profile_preserves_inertia_wall_stop_and_escape(int width)
    {
        var source = Kinematics.Source
            .Replace("KinematicBody body;", "KinematicBody body; HorizontalMotion motion; PlatformerRules profile;", StringComparison.Ordinal)
            .Replace("body.x = 72;", "profile.SetDefaults(); body.x = 72;", StringComparison.Ordinal)
            .Replace(Step,
                """
                HorizontalDirection intent = HorizontalDirection.None;
                if (axis > 0) { intent = HorizontalDirection.Right; }
                if (axis < 0) { intent = HorizontalDirection.Left; }
                i16 nextX = motion.Step(profile, body.x, intent, !Input.IsDown(Button.A), Input.IsDown(Button.B),
                    Camera.X(), body.y + 8, WIDTH, Scene.Width() - WIDTH);
                body.x = nextX;
                """.Replace("WIDTH", width.ToString(), StringComparison.Ordinal), StringComparison.Ordinal);
        var run = Target.Run(source, Kinematics.Directory, Kinematics.Registry);
        run.RunFrames(150);
        var resets = run.Resets;
        var frame = 150;
        int Byte(string name) => run.Byte("game." + name);
        int X() => run.Word("game.body.x");
        void Advance(int frames, params string[] held)
        {
            run.Held.Clear();
            run.Held.UnionWith(held);
            frame += frames;
            run.RunFrames(frame);
        }

        var start = X();
        Advance(40, "right", "b");
        Assert.InRange(X() - start, 35, 70);
        Assert.Equal(32, Byte("motion.speed"));
        var moving = X();
        Advance(8, "a"); // Releasing direction in the air retains earned momentum.
        Assert.InRange(X() - moving, 14, 18);
        Assert.Equal(32, Byte("motion.speed"));
        Advance(8); // Release friction applies on ground.
        Assert.InRange(Byte("motion.speed"), 23, 25);
        var reversing = X();
        Advance(4, "left");
        Assert.True(X() > reversing, "A turn must first brake the previous momentum.");
        Advance(40, "left");
        Assert.True(X() < reversing, "The reversed input must eventually move left.");
        var hitWall = false;
        for (var step = 0; step < 240; step++)
        {
            Advance(1, "right", "b");
            if (Byte("motion.blocked") == 0) continue;
            hitWall = true;
            Assert.Equal(0, Byte("motion.speed"));
            break;
        }
        Assert.True(hitWall, "The rightward run must reach the wall.");
        Assert.InRange(X() + width, 334, 336);
        Assert.Equal(1, Byte("motion.blocked"));
        Assert.Equal(0, Byte("motion.speed"));
        var wall = X();
        Advance(8, "right", "b");
        Assert.Equal(wall, X());
        Assert.Equal(0, Byte("motion.speed"));
        Advance(24, "left");
        Assert.True(X() < wall - 8, "Turning away must clear a stale wall block.");
        Assert.Equal(0, Byte("motion.blocked"));
        for (var step = 0; step < 120 && Byte("motion.blocked") == 0; step++)
        {
            Advance(1, "right", "b");
        }
        Assert.Equal(1, Byte("motion.blocked"));
        Assert.Equal(0, Byte("motion.speed"));
        var wallAgain = X();
        for (var elevatedY = 264; elevatedY >= 176; elevatedY -= 8)
        {
            run.SetWord("game.body.y", elevatedY);
            Advance(1, "right", "b", "a");
        }
        Assert.Equal(0, Byte("motion.blocked"));
        Assert.True(Byte("motion.speed") > 0);
        Advance(8, "right", "b", "a");
        Assert.True(X() > wallAgain, "Held direction must regain motion after clearing the wall vertically.");
        Assert.Equal(resets, run.Resets);
        run.AssertVideoSafe();
    }

    [Fact]
    public void Horizontal_profile_stops_at_world_bounds_and_clamps_out_of_range_entry()
    {
        const int width = 16;
        const int maxX = 320 - width;
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-kinematic-bounds-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "assets"));
        try
        {
            foreach (var file in Directory.GetFiles(Path.Combine(Kinematics.Directory, "assets")))
                File.Copy(file, Path.Combine(directory, "assets", Path.GetFileName(file)));
            // Open 40x40 room (320x320 px, matching cave.tmx width): solid floor on row 36 only, no side walls.
            var rows = Enumerable.Range(0, 40).SelectMany(y => Enumerable.Range(0, 40).Select(x => y == 36 ? 2 : 1));
            File.WriteAllText(Path.Combine(directory, "assets", "room.tmx"),
                "<map orientation=\"orthogonal\" width=\"40\" height=\"40\" tilewidth=\"8\" tileheight=\"8\" infinite=\"0\"><properties><property name=\"retrosharpStreamY\" type=\"int\" value=\"0\"/></properties><tileset firstgid=\"1\" source=\"tiles.tsx\"/><layer name=\"scene\" width=\"40\" height=\"40\"><data encoding=\"csv\">" + string.Join(",", rows) + "</data></layer></map>");

            var source = Kinematics.Source
                .Replace("KinematicBody body;", "KinematicBody body; HorizontalMotion motion; PlatformerRules profile;", StringComparison.Ordinal)
                .Replace("body.x = 72;", "profile.SetDefaults(); body.x = 72;", StringComparison.Ordinal)
                .Replace(Step,
                    """
                    HorizontalDirection intent = HorizontalDirection.None;
                    if (axis > 0) { intent = HorizontalDirection.Right; }
                    if (axis < 0) { intent = HorizontalDirection.Left; }
                    i16 nextX = motion.Step(profile, body.x, intent, !Input.IsDown(Button.A), Input.IsDown(Button.B),
                        Camera.X(), body.y + 8, 16, Scene.Width() - 16);
                    body.x = nextX;
                    """, StringComparison.Ordinal);

            var run = Target.Run(source, directory, Kinematics.Registry);
            run.RunFrames(150);
            var resets = run.Resets;
            var frame = 150;
            int Byte(string name) => run.Byte("game." + name);
            int X() => run.Signed("game.body.x");
            void Advance(int frames, params string[] held)
            {
                run.Held.Clear();
                run.Held.UnionWith(held);
                frame += frames;
                run.RunFrames(frame);
            }

            // Running left from x = 72 reaches x = 0 and never crosses into negative X.
            Advance(80, "left", "b");
            Assert.Equal(0, X());
            Assert.Equal(1, Byte("motion.blocked"));
            Assert.Equal(0, Byte("motion.speed"));
            Assert.Equal(0, Byte("motion.moving"));

            // Holding left at the left edge stays cleanly blocked with zero speed (grounded and airborne).
            for (var step = 0; step < 5; step++)
            {
                Advance(1, "left");
                Assert.Equal(0, X());
                Assert.Equal(1, Byte("motion.blocked"));
                Assert.Equal(0, Byte("motion.speed"));
            }
            Advance(4, "left", "b", "a");
            Assert.Equal(0, X());
            Assert.Equal(1, Byte("motion.blocked"));
            Assert.Equal(0, Byte("motion.speed"));

            // Reversing right escapes cleanly and stops flush at maxX (Scene.Width() - width).
            Advance(16, "right");
            Assert.True(X() > 0, "Reversing right from the left edge must clear the block and move.");
            Assert.Equal(0, Byte("motion.blocked"));

            Advance(200, "right", "b");
            Assert.Equal(maxX, X());
            Assert.Equal(1, Byte("motion.blocked"));
            Assert.Equal(0, Byte("motion.speed"));
            Assert.Equal(0, Byte("motion.moving"));

            // Holding right at the right edge stays cleanly blocked with zero speed (grounded and airborne).
            for (var step = 0; step < 5; step++)
            {
                Advance(1, "right");
                Assert.Equal(maxX, X());
                Assert.Equal(1, Byte("motion.blocked"));
                Assert.Equal(0, Byte("motion.speed"));
            }
            Advance(4, "right", "b", "a");
            Assert.Equal(maxX, X());
            Assert.Equal(1, Byte("motion.blocked"));
            Assert.Equal(0, Byte("motion.speed"));

            // Reversing left escapes cleanly from the right edge.
            Advance(16, "left");
            Assert.True(X() < maxX, "Reversing left from the right edge must clear the block and move.");
            Assert.Equal(0, Byte("motion.blocked"));

            // Come to rest, then verify an out-of-range position injected between steps (e.g. moving-support carry)
            // is clamped into [0, maxX] even when speed is zero.
            Advance(30);
            Assert.Equal(0, Byte("motion.speed"));
            // A display boundary can fall between reading X and writing nextX.
            // Inject after Update commits and check exactly one update later.
            void FinishUpdate() => run.RunUntil("game.ticks", (Byte("ticks") + 1) & 255);
            FinishUpdate();
            run.SetWord("game.body.x", -4);
            FinishUpdate();
            Assert.Equal(0, X());

            run.SetWord("game.body.x", maxX + 4);
            FinishUpdate();
            Assert.Equal(maxX, X());

            Assert.Equal(resets, run.Resets);
            run.AssertVideoSafe();
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void Respawn_return_ends_at_the_spawn_grounded()
    {
        var source = Kinematics.Source
            .Replace("KinematicBody body;", "KinematicBody body; RespawnMotion respawn; VerticalMotion vertical; HorizontalMotion motion;", StringComparison.Ordinal)
            .Replace("body.y = 272;", "body.y = 400; vertical.y = 400;", StringComparison.Ordinal)
            .Replace(Step,
                """
                respawn.BeginIfFallen(vertical.grounded, vertical.y, 300, ref motion);
                if (respawn.IsActive()) { body.x = respawn.AdvanceReturn(body.x, ref vertical, 100, 257, 2, 4); }
                body.y = vertical.y;
                """, StringComparison.Ordinal);
        var run = Target.Run(source, Kinematics.Directory, Kinematics.Registry);
        var returning = false;
        for (var frame = 1; frame <= 300; frame++)
        {
            run.RunFrames(frame);
            if (run.Byte("game.respawn.phase") == 0) continue;
            returning = true;
            Assert.Equal(0, run.Byte("game.vertical.grounded"));
        }
        Assert.True(returning, "The fall must start a return.");
        Assert.Equal(100, run.Word("game.body.x"));
        Assert.Equal(257, run.Word("game.vertical.y"));
        Assert.Equal(1, run.Byte("game.vertical.grounded"));
        Assert.Equal(0, run.Byte("game.respawn.phase"));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(18)]
    public void Vertical_profile_preserves_variable_jump_landing_and_ceiling(int width)
    {
        var template = Kinematics.Source
            .Replace("KinematicBody body;", "KinematicBody body; VerticalMotion vertical; PlatformerRules profile;", StringComparison.Ordinal)
            .Replace("body.y = 272;", "body.y = 257; vertical.Land(257); profile.SetDefaults();", StringComparison.Ordinal)
            .Replace(Step,
                """
                i16 previousFoot = vertical.y + 31;
                vertical.Advance(profile, Input.IsDown(Button.A));
                i16 foot = vertical.y + 31;
                i16 screenX = body.x - Camera.X();
                vertical.ResolveTiles(profile, screenX, previousFoot, foot, WIDTH, 31, true);
                bool started = vertical.JumpInput(profile, 0, pressed, Input.WasReleased(Button.A));
                body.y = vertical.y;
                body.hitCeiling = vertical.hitCeiling;
                """.Replace("WIDTH", width.ToString(), StringComparison.Ordinal), StringComparison.Ordinal);

        (int Apex, int Ceiling) Jump(int heldFrames, bool ceiling = false, bool weaker = false)
        {
            var source = template;
            if (ceiling) source = source.Replace("body.x = 72;", "body.x = 160;", StringComparison.Ordinal);
            if (weaker) source = source.Replace("profile.SetDefaults();", "profile.SetDefaults(); profile.standingJump = -40;", StringComparison.Ordinal);
            var run = Target.Run(source, Kinematics.Directory, Kinematics.Registry);
            run.RunFrames(150);
            var resets = run.Resets;
            run.Held.Add("a");
            var apex = 257;
            for (var frame = 151; frame <= 310; frame++)
            {
                if (frame > 150 + heldFrames) run.Held.Clear();
                run.RunFrames(frame);
                apex = Math.Min(apex, run.Word("game.body.y"));
            }
            Assert.InRange(run.Word("game.body.y"), 256, 257);
            Assert.Equal(1, run.Byte("game.vertical.grounded"));
            Assert.InRange(run.Word("game.vertical.verticalSubpixel"), 0, 15);
            Assert.Equal(resets, run.Resets);
            run.AssertVideoSafe();
            return (apex, run.Word("game.ceilingContacts"));
        }

        var shortJump = Jump(2);
        var heldJump = Jump(30);
        var weakerJump = Jump(30, weaker: true);
        var ceilingJump = Jump(30, ceiling: true);
        Assert.True(heldJump.Apex < shortJump.Apex, $"Short apex={shortJump.Apex}, held={heldJump.Apex}");
        Assert.True(weakerJump.Apex > heldJump.Apex, "Editable impulse must change the trajectory.");
        Assert.True(ceilingJump.Ceiling > 0);
        Assert.True(ceilingJump.Apex > heldJump.Apex, "The ceiling must shorten the jump.");
    }

    // Frost Arena's hero rises at -3 with gravity cadences 7, 6 and 5. From the fixture's floor it meets the
    // ceiling block on its sixth rising tick, when its gravity counter has already reached 5: at or past each apex
    // cadence below.
    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Discrete_motion_falls_on_the_apex_cadence_after_a_ceiling_hit(int apexCadence)
    {
        var source = Kinematics.Source
            .Replace("KinematicBody body;", "KinematicBody body; DiscreteMotion motion; i16 stalled; i16 longestStall; i16 highest;", StringComparison.Ordinal)
            .Replace("body.x = 72;", "body.x = 176; motion.Reset(176, 272); highest = 272;", StringComparison.Ordinal)
            .Replace(Step,
                """
                i16 previousBottom = motion.y + 16;
                motion.Advance();
                motion.ResolveCeiling(motion.x - Camera.X());
                motion.FinishTiles(motion.x - Camera.X(), previousBottom, 3, 7, 6, APEX);
                if (pressed && motion.grounded) { motion.StartJump(-3); }
                body.x = motion.x;
                body.y = motion.y;
                if (motion.y < highest) { highest = motion.y; }
                if (!motion.grounded && motion.velocityY == 0) { stalled += 1; } else { stalled = 0; }
                if (stalled > longestStall) { longestStall = stalled; }
                """.Replace("APEX", apexCadence.ToString(), StringComparison.Ordinal), StringComparison.Ordinal);
        var run = Target.Run(source, Kinematics.Directory, Kinematics.Registry);
        run.RunFrames(150);
        Assert.Equal(272, run.Word("game.motion.y"));

        run.Held.Add("a");
        run.RunFrames(152);
        run.Held.Clear();
        run.RunFrames(240);

        // The ceiling block's underside is y 256: the hit leaves the head one pixel below it.
        Assert.Equal(255, run.Signed("game.highest"));
        Assert.Equal(1, run.Byte("game.motion.grounded"));
        Assert.Equal(272, run.Word("game.motion.y"));
        Assert.InRange(run.Word("game.longestStall"), 1, apexCadence);
        Assert.Equal(0, run.Resets);
    }

    [Fact]
    public void Source_library_and_manual_controller_produce_safe_observable_motion() =>
        Scenario.LibraryAndManualControllersMoveSafely();

    [Fact]
    public void Jump_height_ceiling_and_ledge_are_observable_in_world_coordinates() =>
        Scenario.JumpHeightCeilingAndLedgeShowInWorldCoordinates();

    // The SDK controller steps the body on every frame: 120 ticks in the probe's 120 frames.
    [Fact]
    public void Cadence_probe_separates_controller_cost_from_world_camera_work() =>
        Assert.Equal(120, Scenario.CadenceProbeSeparatesControllerCostFromCameraWork());

    [Theory]
    [InlineData(21, false)]
    [InlineData(32, true)]
    public void Jump_passes_up_through_platform_and_lands_only_after_crossing_its_top(int impulse, bool landsAbove)
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-kinematic-platform-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "assets"));
        try
        {
            foreach (var file in Directory.GetFiles(Path.Combine(Kinematics.Directory, "assets")))
                File.Copy(file, Path.Combine(directory, "assets", Path.GetFileName(file)));
            var tileset = Path.Combine(directory, "assets", "tiles.tsx");
            File.WriteAllText(tileset, File.ReadAllText(tileset).Replace("value=\"Solid\"", "value=\"Platform\"", StringComparison.Ordinal));
            var rows = Enumerable.Range(0, 40).SelectMany(y => Enumerable.Range(0, 64).Select(x => y is 8 or 12 && x is >= 8 and <= 20 ? 2 : 1));
            File.WriteAllText(Path.Combine(directory, "assets", "room.tmx"),
                "<map orientation=\"orthogonal\" width=\"64\" height=\"40\" tilewidth=\"8\" tileheight=\"8\" infinite=\"0\"><properties><property name=\"retrosharpStreamY\" type=\"int\" value=\"0\"/></properties><tileset firstgid=\"1\" source=\"tiles.tsx\"/><layer name=\"scene\" width=\"64\" height=\"40\"><data encoding=\"csv\">" + string.Join(",", rows) + "</data></layer></map>");
            var source = Kinematics.Source
                .Replace("body.y = 272;", "body.y = 80;", StringComparison.Ordinal)
                .Replace("rules.jumpImpulse = 32;", $"rules.jumpImpulse = {impulse};", StringComparison.Ordinal);
            var run = Target.Run(source, directory, Kinematics.Registry);
            int Y() => run.Word("game.body.y");
            run.RunFrames(150);
            Assert.Equal(80, Y());
            run.Held.Add("a");
            var apex = 80;
            for (var frame = 151; frame <= 250; frame++)
            {
                run.RunFrames(frame);
                apex = Math.Min(apex, Y());
                Assert.False(run.Byte("game.body.grounded") != 0 && Y() is > 48 and < 80, $"False platform support at Y={Y()}");
            }
            if (landsAbove) Assert.InRange(apex, 0, 48);
            else Assert.InRange(apex, 49, 63);
            Assert.Equal(landsAbove ? 48 : 80, Y());
            Assert.Equal(1, run.Byte("game.body.grounded"));
            Assert.Equal(0, run.Resets);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    // The game edits the body on its first update only and returns before stepping it on every later one,
    // so the state read is the one right after the step that repaired the edit: position into the limits,
    // velocityX into -24..24, velocityY into -64..32 (a spring launch rises faster than a jump), remainders
    // to 0 outside -7..7. Mid-air at -100, the body repairs to -64, gains the released gravity of 3 and
    // rises four pixels.
    [Theory]
    [InlineData(-300, -700, -300, -700, -300, 300, 0, 0, null)]
    [InlineData(900, 900, 700, 300, 300, -300, 496, 304, null)]
    [InlineData(100, 100, 0, -100, 0, 0, 100, 96, -61)]
    public void Edited_state_is_bounded_before_integration(int x, int y, int vx, int vy,
        int rx, int ry, int expectedX, int expectedY, int? expectedVelocityY)
    {
        var source = Kinematics.Source
            .Replace("i16 axis = 0;", $"if (ticks > 0) {{ return; }} body.x = {x}; body.y = {y}; body.velocityX = {vx}; body.velocityY = {vy}; body.remainderX = {rx}; body.remainderY = {ry}; i16 axis = 0;", StringComparison.Ordinal);
        var run = Target.Run(source, Kinematics.Directory, Kinematics.Registry);
        run.RunFrames(180);
        Assert.Equal(expectedX, run.Signed("game.body.x"));
        Assert.Equal(expectedY, run.Signed("game.body.y"));
        Assert.InRange(run.Signed("game.body.velocityX"), -24, 24);
        Assert.InRange(run.Signed("game.body.velocityY"), -64, 32);
        if (expectedVelocityY is { } velocityY)
        {
            Assert.Equal(velocityY, run.Signed("game.body.velocityY"));
        }
        Assert.InRange(run.Signed("game.body.remainderX"), -7, 7);
        Assert.InRange(run.Signed("game.body.remainderY"), -7, 7);
        Assert.Equal(0, run.Resets);
    }
}
