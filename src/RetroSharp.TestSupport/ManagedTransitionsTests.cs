namespace RetroSharp.TestSupport;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// World transitions of a managed game on one target, the same on every target: <c>Scene.Activate</c>
/// loads the next room over frames while the game's callbacks wait, the transition paths a pending
/// load forbids are reported by the operation the author wrote, and the rooms collide, scroll and play
/// music as before once they show. The fixtures are under
/// validation/fixtures/portable2d-managed-game-v1/transitions. Each target project derives a sealed
/// class that names its <see cref="ITargetUnderTest"/> and says how its first world loads and polls the input.
/// </summary>
public abstract class ManagedTransitionsTests
{
    private const string FollowX = "RetroSharp_Portable2D___rs_follow_Camera::x";

    internal abstract ITargetUnderTest Target { get; }

    /// <summary>The world activations the target's frontend prepared for a source.</summary>
    internal abstract SdkWorldActivationProgram PrepareWorlds(string source, string directory);

    /// <summary>Whether the first world's activation is still loading, as the target's runtime keeps it.</summary>
    internal abstract bool WorldLoading(ProgramRun run);

    /// <summary>
    /// Holds B from power-on, or from when the first world starts loading, and presses Select so that an input poll
    /// sees both, then releases Select, with no game callback run yet. What each target guarantees about when the
    /// poll runs relative to the loading is stated by its override. Returns the frame it reached.
    /// </summary>
    internal abstract int PressButtonsBeforeTheFirstCallback(ProgramRun run);

    [Fact]
    public void Literal_rooms_contract_builds_and_returns_to_first_world_after_scroll()
    {
        var source = MainSource()
            .Replace("Player player;", "Player player; i16 updates; i16 draws; bool activeA; bool pending;", StringComparison.Ordinal)
            .Replace("if (Input.WasPressed(Button.A))", "updates += 1; activeA = Scene.IsActive(RoomA); if (Input.WasPressed(Button.A))", StringComparison.Ordinal)
            .Replace("return;", "pending = Scene.IsActivating(); return;", StringComparison.Ordinal)
            .Replace("Sprite.DrawWorld(Hero", "draws += 1; Sprite.DrawWorld(Hero", StringComparison.Ordinal);
        var run = Target.Run(source, Directory);
        bool Flag(string name) => run.Byte("game." + name) != 0;
        run.RunFrames(240);
        Assert.True(Flag("activeA")); Assert.True(run.Word("game.updates") > 0);
        run.Held.Add("right"); run.RunFrames(440); run.Held.Clear(); run.RunFrames(445);
        Assert.True(run.Word("game.player.x") > 200); Assert.True(run.Word(FollowX) > 0);
        run.Held.Add("a"); run.RunFrames(446); run.Held.Clear();
        run.RunFrames(750);
        Assert.False(Flag("activeA")); Assert.True(Flag("pending"));
        Assert.InRange(run.Word("game.player.x") - run.Word(FollowX), 0, Target.ScreenWidth - 1);
        run.Held.Add("a"); run.RunFrames(752); run.Held.Clear(); run.RunFrames(1050);
        Assert.True(Flag("activeA"));
        Assert.InRange(run.Word("game.draws") - run.Word("game.updates"), 0, 1);
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    [Fact]
    public void A_scene_path_instead_of_a_scene_asset_is_reported_at_the_call()
    {
        var error = DiagnosticAssert.ThrowsCode(() => Target.Compile(MainSourceWith("Scene.Activate(\"assets/room-a.tmx\");"), Directory), DiagnosticCodes.ResourceSymbolUse);
        Assert.Contains("Scene.Activate", error.Message, StringComparison.Ordinal);
    }

    // A statement of Update, the operation the error names and the call it is at.
    [Theory]
    [InlineData("bool ready = Scene.AdvanceActivation();", "Scene.AdvanceActivation", "Scene.AdvanceActivation()")]
    [InlineData("Scene.Activate(RoomB); Sprite.DrawWorld(Hero, 72, 64, 0);", "Sprite.DrawWorld", "Sprite.DrawWorld(Hero, 72, 64, 0)")]
    [InlineData("Scene.Activate(RoomB); bool hit = Scene.AabbTiles(72, 64, 16, 16, 1);", "Scene.AabbTiles", "Scene.AabbTiles(72, 64, 16, 16, 1)")]
    [InlineData("Scene.Activate(RoomB); i16 kind = Scene.TileKindAt(72, 64);", "Scene.TileKindAt", "Scene.TileKindAt(72, 64)")]
    [InlineData("Scene.Activate(RoomB); i16 cameraX = Camera.X();", "Camera.X", "Camera.X()")]
    // Every arm counts, the one a constant condition leaves out on this target included, as the source builds for others.
    [InlineData("Scene.Activate(RoomB); if (Viewport.Width > 0) { } else { Sprite.DrawWorld(Hero, 72, 64, 0); }", "Sprite.DrawWorld", "Sprite.DrawWorld(Hero, 72, 64, 0)")]
    public void Invalid_transition_paths_report_user_operations(string statement, string operation, string located)
    {
        var error = DiagnosticAssert.ThrowsAt(() => Target.Compile(MainSourceWith(statement), Directory), DiagnosticCodes.PluginSourceError, located);
        Assert.Contains(operation, error.Message);
    }

    [Theory]
    [InlineData("Scene.Activate(RoomB); Scene.Activate(RoomA); return;")]
    [InlineData("Scene.Activate(RoomB); Camera.SetLookahead(20, 0);")]
    [InlineData("Scene.Activate(RoomA); if (!Scene.IsActivating()) { Sprite.DrawWorld(Hero, 72, 64, 0); }")]
    [InlineData("Scene.Activate(RoomA); if (Scene.IsActivating()) { return; } Sprite.DrawWorld(Hero, 72, 64, 0);")]
    public void Repeated_requests_and_pending_guards_are_valid(string statement) =>
        Assert.NotEmpty(Target.Compile(MainSourceWith(statement), Directory));

    // A camera call while the scene activates, checked by its code and message.
    [Theory]
    [InlineData("Scene.Activate(RoomB); Camera.SetPosition(0, 0);", "Camera.SetPosition")]
    [InlineData("Scene.Activate(RoomB); i16 x = Camera.X();", "Camera.X")]
    public void Pending_paths_include_camera_operations(string statement, string operation)
    {
        var error = DiagnosticAssert.ThrowsCode(() => Target.Compile(MainSourceWith(statement), Directory), DiagnosticCodes.PluginSourceError);
        Assert.Contains(operation + " depends on the active scene", error.Message);
    }

    // A statement of Update, the operation the error names and the call it is at, the last one the author wrote.
    [Theory]
    [InlineData("Scene.Activate(RoomB); Query();", "Scene.AabbTiles", "Scene.AabbTiles(72, 64, 16, 16, 1)")]
    [InlineData("Request(); Query();", "Scene.AabbTiles", "Scene.AabbTiles(72, 64, 16, 16, 1)")]
    [InlineData("Manual();", "Scene.AdvanceActivation", "Scene.AdvanceActivation()")]
    public void Pending_paths_include_bound_helpers(string statement, string operation, string located)
    {
        var source = MainSourceWith(statement)
            .Replace("void Update()", "void Query() { bool hit = Scene.AabbTiles(72, 64, 16, 16, 1); } void Request() { Scene.Activate(RoomB); } void Manual() { bool ready = Scene.AdvanceActivation(); } void Update()", StringComparison.Ordinal);
        var error = DiagnosticAssert.ThrowsAt(() => Target.Compile(source, Directory), DiagnosticCodes.PluginSourceError, located);
        Assert.Contains(operation, error.Message);
        Assert.DoesNotContain("__rs_", error.Message);
    }

    [Fact]
    public void World_activations_keep_real_begin_and_advance_operations()
    {
        var activations = PrepareWorlds(MainSource(), Directory);
        var operations = activations.Operations;
        Assert.Contains(operations, operation => operation is SdkWorldActivationOperation.BeginActivate begin && begin.World.Name == "RoomA");
        Assert.Contains(operations, operation => operation is SdkWorldActivationOperation.BeginActivate begin && begin.World.Name == "RoomB");
        Assert.Contains(operations, operation => operation is SdkWorldActivationOperation.AdvanceActivation);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Replacing_pending_and_reactivating_same_world_finish_callback_and_reset_only_authored_state(bool sameWorld)
    {
        var source = MainSource()
            .Replace("Player player;", "Player player; u8 requests; bool pending; bool committedA; bool resumedA;", StringComparison.Ordinal)
            .Replace("if (Input.WasPressed(Button.A))", "resumedA = Scene.IsActive(RoomA); if (Input.WasPressed(Button.A))", StringComparison.Ordinal)
            .Replace("Scene.Activate(RoomB);", (sameWorld ? "" : "Scene.Activate(RoomB); ") + "Scene.Activate(RoomA); player.x = 72; pending = Scene.IsActivating(); committedA = Scene.IsActive(RoomA); requests += 1;", StringComparison.Ordinal);
        var run = Target.Run(source, Directory);
        run.RunFrames(220); run.Held.Add("right"); run.RunFrames(360); run.Held.Clear(); run.RunFrames(365);
        run.Held.Add("a"); run.RunFrames(369); run.Held.Clear(); run.RunFrames(600);
        run.AssertValues("game.requests=1 game.pending=1 game.committedA=1 game.resumedA=1 game.player.x=72");
        Assert.Equal(0, run.Word(FollowX));
        Assert.Equal(0, run.Resets);
    }

    [Fact]
    public void Combined_audio_world_scene_resets_on_return_and_collides_with_destination_walls()
    {
        var run = Target.Run(File.ReadAllText(Path.Combine(Directory, "audio.rcs")), Directory);
        int X() => run.Word("game.player.x");
        run.RunFrames(200); run.Held.Add("right"); run.RunFrames(700); run.Held.Clear(); run.RunFrames(705);
        Assert.Equal(336, X());
        run.Held.Add("a"); run.RunFrames(709); run.Held.Clear(); run.RunFrames(920);
        Assert.Equal(72, X());
        var notesBeforeReturn = run.NoteStarts;
        run.Held.Add("right"); run.RunFrames(1400); run.Held.Clear(); run.RunFrames(1405);
        Assert.Equal(288, X());
        run.Held.Add("a"); run.RunFrames(1409); run.Held.Clear(); run.RunFrames(1620);
        Assert.Equal(72, X()); Assert.Equal(0, run.Resets);
        Assert.True(run.NoteStarts > notesBeforeReturn, $"the music started no note on {run.Target} after the first return");
        run.AssertVideoSafe();
    }

    /// <summary>
    /// A commit shows the next world at its left edge and starts the camera there, however far the old
    /// world had scrolled: a camera the game stopped at that edge stays put once the world shows.
    /// </summary>
    [Fact]
    public void A_camera_stopped_at_the_left_edge_stays_there_once_the_next_world_shows()
    {
        var source = MainSourceWith("activeB = Scene.IsActive(RoomB);")
            .Replace("Player player;", "Player player; bool activeB;", StringComparison.Ordinal)
            .Replace("Scene.Activate(RoomB);", "Camera.SetPosition(0, 0); Scene.Activate(RoomB);", StringComparison.Ordinal);
        var run = Target.Run(source, Directory);
        run.RunFrames(220); run.Held.Add("right"); run.RunFrames(440); run.Held.Clear(); run.RunFrames(445);
        Assert.True(run.Word(FollowX) > 0, $"the camera did not scroll on {run.Target}: the test no longer starts the next scene from a scrolled one");
        run.Held.Add("a"); run.RunFrames(446); run.Held.Clear();
        int[] scrolls = [.. Enumerable.Range(447, 300).Select(frame => { run.RunFrames(frame); return run.ShownScrollX; })];
        var shown = Array.IndexOf(scrolls, 0);
        Assert.True(shown >= 0, $"the camera never reached the next scene's left edge on {run.Target}");
        Assert.All(scrolls[shown..], scroll => Assert.Equal(0, scroll));
        Assert.True(run.Byte("game.activeB") != 0, $"the next scene never committed on {run.Target}: the test no longer exercises the rebase");
        Assert.Equal(0, run.Word(FollowX));
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    [Fact]
    public void Loading_snapshots_suspend_callbacks_consume_transient_press_and_preserve_resume_edges()
    {
        var run = Target.Run(ManagedGameFixture.TransitionInputSource(), Directory);
        var frame = PressButtonsBeforeTheFirstCallback(run);
        Assert.Equal(0, run.Word("game.updates")); Assert.Equal(0, run.Word("game.draws"));
        while (frame < 180 && WorldLoading(run)) run.RunFrames(++frame);
        Assert.False(WorldLoading(run), $"the first scene still loading at frame {frame}");
        run.Held.Add("start"); run.RunFrames(frame + 10);
        Assert.True(run.Word("game.updates") > 0);
        Assert.Equal(0, run.Word("game.pressesB")); Assert.Equal(0, run.Word("game.pressesSelect")); Assert.Equal(1, run.Word("game.pressesStart"));
        Assert.Equal(1, run.Byte("game.downB")); Assert.True(run.Word("game.heldB") >= run.Word("game.updates"), "B stays held: one hold tick per update, never reset");
        Assert.InRange(run.Word("game.draws") - run.Word("game.updates"), 0, 1); Assert.Equal(0, run.Resets);
    }

    private static string Directory => ManagedGameFixture.DirectoryPath("transitions");

    private static string MainSource() => File.ReadAllText(Path.Combine(Directory, "main.rcs"));

    // Main runs before Game.Run's loop, so a scene Main requests is still pending while Start runs.
    [Fact]
    public void A_request_of_main_is_pending_in_start()
    {
        var source = MainSource()
            .Replace("RoomsGame game;", "RoomsGame game; Scene.Activate(RoomB);", StringComparison.Ordinal)
            .Replace("player.x = 72;", "player.x = 72; i16 kind = Scene.TileKindAt(72, 64);", StringComparison.Ordinal);
        Assert.Contains("Scene.Activate(RoomB); Game.Run", source.Replace("\n    ", " ", StringComparison.Ordinal));

        var error = DiagnosticAssert.ThrowsAt(() => Target.Compile(source, Directory), DiagnosticCodes.PluginSourceError, "Scene.TileKindAt(72, 64)");

        Assert.Contains("Scene.TileKindAt depends on the active scene", error.Message);
    }

    // The main fixture with a statement before Update's press check.
    private static string MainSourceWith(string statement) =>
        MainSource().Replace("if (Input.WasPressed(Button.A))", statement + " if (Input.WasPressed(Button.A))", StringComparison.Ordinal);
}
