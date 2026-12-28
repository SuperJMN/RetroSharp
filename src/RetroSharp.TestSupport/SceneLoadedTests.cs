namespace RetroSharp.TestSupport;

using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// A game that implements <c>ISceneLoaded</c> is told, by <c>Game.Run</c>, once each <c>Scene.Activate</c> completes:
/// after the pools Tiled fills are emptied and before the scene's first picture, so the camera that follows a target the
/// game moves there starts on it, and a request the game makes there loads that scene before any <c>Draw</c>. The game is
/// the two rooms of validation/fixtures/portable2d-managed-game-v1/transitions, with and without a camera that follows the
/// player. Each target project derives a sealed class that names its <see cref="ITargetUnderTest"/>.
/// </summary>
public abstract class SceneLoadedTests
{
    private const string FollowX = "RetroSharp_Portable2D___rs_follow_Camera::x";

    internal abstract ITargetUnderTest Target { get; }

    // Told on the start activation of RoomA and on the switch to RoomB, which it moves the player across, and before
    // the first Draw after the switch.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_game_is_told_once_per_completed_activation(bool follow)
    {
        var run = Target.Run(Source(follow), Directory);

        run.RunFrames(240);
        run.AssertValues("game.loads=1 game.loadedInB=0");
        Switch(run, 240);
        run.RunFrames(540);

        run.AssertValues("game.loads=2 game.loadedInB=1 game.player.x=300 game.loadsAtFirstDraw=2 game.drawsWhilePending=0");
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    // The game moves the player across the next room in OnSceneLoaded: the camera that follows him settles there before
    // the room shows, so the first picture of the room is the one it keeps, with no pan toward him.
    [Fact]
    public void The_camera_starts_the_next_scene_on_the_target_the_game_moved()
    {
        var run = Target.Run(Source(follow: true), Directory);
        run.RunFrames(240);
        Switch(run, 240);

        var shown = new List<int>();
        for (var frame = 243; frame <= 540; frame++)
        {
            run.RunFrames(frame);
            if (run.Byte("game.loadedInB") != 0 && run.DisplayOn) shown.Add(run.Word(FollowX));
        }

        Assert.NotEmpty(shown);
        Assert.True(shown[^1] > 0, $"the camera did not scroll toward the moved player on {run.Target}: the test shows no settle");
        Assert.All(shown, scroll => Assert.Equal(shown[^1], scroll));
        Assert.Equal(0, run.Resets);
    }

    // OnSceneLoaded requests the other room once RoomB has loaded: that room loads before any Draw, the game is told of
    // it too, and Draw, which draws in the world, compiles without a guard.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_request_in_the_hook_loads_that_scene_before_any_draw(bool follow)
    {
        var source = Source(follow)
            .Replace("bool requested;", "bool requested; bool redirect;", StringComparison.Ordinal)
            .Replace("requested = true;", "requested = true; redirect = true;", StringComparison.Ordinal)
            .Replace("loads += 1;", "loads += 1; if (redirect && Scene.IsActive(RoomB)) { redirect = false; Scene.Activate(RoomA); }", StringComparison.Ordinal);
        var run = Target.Run(source, Directory);

        run.RunFrames(240);
        Switch(run, 240);
        run.RunFrames(700);

        run.AssertValues("game.loads=3 game.loadedInB=0 game.loadsAtFirstDraw=3 game.drawsWhilePending=0");
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    // The pools Tiled fills are already empty when the game is told: the reset of ActorSpawnProgram's managed
    // reactivation, which a game that does not follow runs on the first frame drawn after the activation.
    [Fact]
    public void The_pools_are_empty_when_the_game_is_told()
    {
        var source = ActorSpawnProgram.ManagedReactivationSource()
            .Replace("struct SpawnGame : IGame", "struct SpawnGame : IGame, ISceneLoaded", StringComparison.Ordinal)
            .Replace("u8 done;", "u8 done; u8 loads; u8 atLoad; void OnSceneLoaded() { loads += 1; atLoad = Count(); atLoad += 10; }", StringComparison.Ordinal);
        var run = Target.Run(source, ActorSpawnProgram.WorldDirectory());

        run.RunUntil("game.done", 1);

        run.AssertValues("game.before=3 game.loads=1 game.atLoad=10 game.drawn=0");
        Assert.Equal(0, run.Resets);
    }

    internal static string Directory => ManagedGameFixture.DirectoryPath("transitions");

    // Presses A, which switches rooms, for two frames from frame.
    private static void Switch(ProgramRun run, int frame)
    {
        run.Held.Add("a");
        run.RunFrames(frame + 2);
        run.Held.Clear();
    }

    // The transitions fixture as a game told of each loaded scene: it counts the calls, notes the room it was told of,
    // puts the player at 300 in RoomB and 72 in RoomA, and records how many calls the first Draw after a switch saw and
    // whether a Draw ran while a scene loaded.
    internal static string Source(bool follow)
    {
        var source = File.ReadAllText(Path.Combine(Directory, "main.rcs"))
            .Replace("struct RoomsGame : IGame", "interface IRooms : IGame, ISceneLoaded { }\n\nstruct RoomsGame : IGame, ISceneLoaded", StringComparison.Ordinal)
            .Replace("Player player;", """
                Player player;
                u8 loads;
                bool loadedInB;
                bool requested;
                u8 loadsAtFirstDraw;
                u8 drawsWhilePending;

                void OnSceneLoaded()
                {
                    loads += 1;
                    loadedInB = Scene.IsActive(RoomB);
                    player.x = loadedInB ? 300 : 72;
                }
            """, StringComparison.Ordinal)
            .Replace("Scene.Activate(RoomB);", "Scene.Activate(RoomB); requested = true;", StringComparison.Ordinal)
            .Replace("Sprite.DrawWorld(Hero", "if (Scene.IsActivating()) { drawsWhilePending += 1; } if (requested) { requested = false; loadsAtFirstDraw = loads; } Sprite.DrawWorld(Hero", StringComparison.Ordinal);
        Assert.Contains("loadsAtFirstDraw = loads", source);
        return follow ? source : source.Replace("Camera.Follow(player);", "", StringComparison.Ordinal);
    }
}
