namespace RetroSharp.TestSupport;

using RetroSharp.Sdk;
using Xunit;

/// <summary>
/// A kinematic controller fixture (<see cref="KinematicFixture"/>) on one target: a source library
/// controller and the same controller written into the game move a body alike, accelerate, coast,
/// turn, stop at a wall and jump once per press; a held jump climbs higher than a tapped one, the head
/// meets a ceiling and the body falls off a ledge; and a cadence probe counts the controller's steps
/// and reports what it costs beside the camera and the drawing. The game copies the body's
/// velocity at the end of each step, so a frame observed mid-step still reads a whole step.
/// </summary>
internal sealed class KinematicControllerScenario(ITargetUnderTest target, Action<string> output, KinematicFixture kinematics)
{
    public void LibraryAndManualControllersMoveSafely()
    {
        var fixture = kinematics.Directory;
        var source = kinematics.Source;
        var reusable = target.Run(source, fixture, kinematics.Registry);
        var manualBody = File.ReadAllText(Path.Combine(kinematics.Library, "src", "kinematics.rcs"))
            .Replace("import RetroSharp.Portable2D;", "", StringComparison.Ordinal);
        var manualSource = source.Replace(kinematics.Import, "", StringComparison.Ordinal)
            .Replace("SpriteAsset Hero =", manualBody + "\nSpriteAsset Hero =", StringComparison.Ordinal);
        var manual = target.Run(manualSource, fixture);

        var libraryPath = Trace(reusable);
        var manualPath = Trace(manual);
        output($"source={libraryPath}; inline={manualPath}");
        AssertMotion(libraryPath);
        AssertMotion(manualPath);
    }

    public void JumpHeightCeilingAndLedgeShowInWorldCoordinates()
    {
        var fixture = kinematics.Directory;
        var source = kinematics.Source;
        var registry = kinematics.Registry;

        int JumpApex(int heldFrames)
        {
            var run = target.Run(source, fixture, registry);
            run.RunFrames(150);
            Assert.InRange(run.Word("game.body.y"), 264, 280);
            run.Held.Add("a");
            var apex = 272;
            for (var frame = 151; frame <= 300; frame++)
            {
                if (frame > 150 + heldFrames) run.Held.Clear();
                run.RunFrames(frame);
                apex = Math.Min(apex, run.Word("game.body.y"));
            }

            Assert.InRange(run.Word("game.body.y"), 264, 280);
            Assert.Equal(1, run.Byte("game.body.grounded"));
            Assert.Equal(0, run.Resets);
            return apex;
        }

        var shortApex = JumpApex(2);
        var longApex = JumpApex(30);
        Assert.True(longApex < shortApex, $"short={shortApex}, held={longApex}");

        var ceiling = target.Run(source.Replace("body.x = 72;", "body.x = 160;", StringComparison.Ordinal), fixture, registry);
        ceiling.RunFrames(150);
        ceiling.Held.Add("a");
        var sawCeiling = false;
        var lowestY = 272;
        for (var frame = 151; frame <= 230; frame++)
        {
            ceiling.RunFrames(frame);
            sawCeiling |= ceiling.Byte("game.ceilingContacts") != 0;
            lowestY = Math.Min(lowestY, ceiling.Word("game.body.y"));
        }

        Assert.True(sawCeiling, $"lowest y={lowestY}");
        Assert.Equal(0, ceiling.Resets);

        var ledge = target.Run(source.Replace("body.x = 72;", "body.x = 360;", StringComparison.Ordinal), fixture, registry);
        ledge.RunFrames(150);
        ledge.Held.UnionWith(["right", "b"]);
        ledge.RunFrames(260);
        Assert.True(ledge.Word("game.body.x") > 384);
        Assert.True(ledge.Word("game.body.y") > 272);
        Assert.Equal(0, ledge.Resets);
    }

    /// <summary>Reports the probe's figures and returns the controller's ticks over 120 frames.</summary>
    public int CadenceProbeSeparatesControllerCostFromCameraWork()
    {
        var fixture = kinematics.Directory;
        var source = kinematics.Source;
        var registry = kinematics.Registry;

        int Ticks(string program)
        {
            var run = target.Run(program, fixture, registry);
            run.RunFrames(150);
            var before = run.Word("game.ticks");
            run.Held.UnionWith(["right", "b"]);
            run.RunFrames(270);
            Assert.Equal(0, run.Resets);
            return run.Word("game.ticks") - before;
        }

        var candidate = Ticks(source);
        var noController = Ticks(source.Replace(
            kinematics.Step,
            "body.x += 2;", StringComparison.Ordinal));
        var noCamera = Ticks(source.Replace("Camera.Follow(body);", "", StringComparison.Ordinal)
            .Replace("Sprite.DrawWorld(Hero, body.x, body.y, 0);", "", StringComparison.Ordinal));
        var noDraw = Ticks(source.Replace("Sprite.DrawWorld(Hero, body.x, body.y, 0);", "", StringComparison.Ordinal));
        var noFollow = Ticks(source.Replace("Camera.Follow(body);", "", StringComparison.Ordinal));
        // The hero is 16 pixels square: drawn by hand only where it fits on the screen.
        var projected = Ticks(source.Replace("Sprite.DrawWorld(Hero, body.x, body.y, 0);",
            $"i16 drawX = Camera.ScreenX(body.x); i16 drawY = Camera.ScreenY(body.y); if (drawX >= 0 && drawX <= {target.ScreenWidth - 16} && drawY >= 0 && drawY <= {target.ScreenHeight - 16}) {{ Sprite.Draw(Hero, drawX, drawY, 0); }}",
            StringComparison.Ordinal));
        output($"{target.Name}: controller={candidate}, scene+camera={noController}, controller+scene={noCamera}, follow-no-draw={noDraw}, draw-no-follow={noFollow}, projected={projected}");
        return candidate;
    }

    private static void AssertMotion(TraceResult trace)
    {
        Assert.True(trace.EarlyX > trace.FirstX, trace.ToString());
        Assert.True(trace.MiddleX - trace.EarlyX > trace.EarlyX - trace.FirstX, trace.ToString());
        Assert.True(trace.CruiseX > trace.MiddleX && trace.CruiseX < 320, trace.ToString());
        Assert.InRange(trace.CruiseVelocityX, 1, trace.RunSpeed);
        Assert.True(trace.CoastX > trace.CruiseX && trace.CoastX < 320, trace.ToString());
        Assert.Equal(0, trace.CoastVelocityX);
        Assert.True(trace.TurnStartX > trace.CoastX && trace.TurnStartX < 320, trace.ToString());
        Assert.InRange(trace.TurnStartVelocityX, 1, trace.RunSpeed);
        Assert.True(trace.EarlyTurnX > trace.TurnStartX && trace.EarlyTurnX < 320, trace.ToString());
        Assert.InRange(trace.EarlyTurnVelocityX, 1, trace.TurnStartVelocityX - 1);
        Assert.True(trace.ReversedX < trace.EarlyTurnX && trace.ReversedX < 320, trace.ToString());
        Assert.InRange(trace.ReversedVelocityX, -trace.WalkSpeed, -1);
        Assert.InRange(trace.WallX, 256, 320);
        Assert.Equal(1, trace.JumpEdges);
    }

    private TraceResult Trace(ProgramRun run)
    {
        int X() => run.Word("game.body.x");
        int VelocityX() => run.Signed("game.completedVelocityX");

        run.RunFrames(150);
        var firstX = X();
        run.Held.UnionWith(["right", "b"]);
        run.RunFrames(160);
        var earlyX = X();
        run.RunFrames(170);
        var middleX = X();
        run.RunFrames(210);
        var cruiseX = X();
        var cruiseVelocityX = VelocityX();
        run.Held.Clear();
        run.RunFrames(230);
        var coastX = X();
        var coastVelocityX = VelocityX();
        run.Held.UnionWith(["right", "b"]);
        run.RunFrames(250);
        var turnStartX = X();
        var turnStartVelocityX = VelocityX();
        run.Held.Clear();
        run.Held.Add("left");
        run.RunFrames(254);
        var earlyTurnX = X();
        var earlyTurnVelocityX = VelocityX();
        run.RunFrames(274);
        var reversedX = X();
        var reversedVelocityX = VelocityX();
        run.Held.Clear();
        run.Held.UnionWith(["right", "b"]);
        run.RunFrames(450);
        var wallX = X();
        run.Held.Clear();
        run.Held.Add("a");
        run.RunFrames(454);
        run.Held.Clear();
        run.RunFrames(490);

        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
        target.AssertIdleVideoSafe(run.Rom);
        return new(firstX, earlyX, middleX, cruiseX, cruiseVelocityX, coastX, coastVelocityX,
            turnStartX, turnStartVelocityX, earlyTurnX, earlyTurnVelocityX, reversedX, reversedVelocityX,
            wallX, run.Word("game.jumpEdges"), run.Word("game.rules.walkSpeed"), run.Word("game.rules.runSpeed"));
    }

    private sealed record TraceResult(int FirstX, int EarlyX, int MiddleX, int CruiseX, int CruiseVelocityX,
        int CoastX, int CoastVelocityX, int TurnStartX, int TurnStartVelocityX, int EarlyTurnX,
        int EarlyTurnVelocityX, int ReversedX, int ReversedVelocityX, int WallX, int JumpEdges,
        int WalkSpeed, int RunSpeed);
}

/// <summary>
/// A game in validation/fixtures that drives a <c>KinematicBody</c> from a source library: the
/// research canary with its own library, or the SDK's RetroSharp.Kinematics.
/// </summary>
internal sealed record KinematicFixture(string Directory, string Library, string Import, string Step)
{
    public static KinematicFixture Research { get; } = Find("kinematic-controller-research-v1", "library",
        "import Research.Kinematics;", "body.Step(rules, axis, Input.IsDown(Button.B), pressed, Input.IsDown(Button.A));");

    public static KinematicFixture Sdk { get; } = Find("kinematic-controller-v1", "../../../sdk/RetroSharp.Kinematics",
        "import RetroSharp.Kinematics;", "body.Step(rules, axis, Input.IsDown(Button.B), pressed, Input.IsDown(Button.A), 496, 304);");

    public string Source => File.ReadAllText(Path.Combine(Directory, "main.rcs"));

    public SdkLibraryRegistry Registry =>
        SdkLibraryRegistry.FromDirectories([Path.GetFullPath("../../../sdk/RetroSharp.Portable2D", Directory), Library]);

    private static KinematicFixture Find(string name, string library, string import, string step)
    {
        var candidate = TestRepository.Directory($"validation/fixtures/{name}");
        return new(candidate, Path.GetFullPath(library, candidate), import, step);
    }
}
