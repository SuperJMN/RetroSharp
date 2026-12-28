namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Core;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// ISceneLoaded on the Game Boy: the cases every target shares come from <see cref="SceneLoadedTests"/>. The game
/// analyzer's rules, which no target changes, are checked here once: the game's OnSceneLoaded is part of the program the
/// analyzer reads, so what Game.Run owns is reported in it, and a pool it fills from Tiled is found.
/// </summary>
public sealed class GameBoySceneLoadedTests : SceneLoadedTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_frame_wait_in_the_hook_is_reported_at_its_call(bool follow)
    {
        var source = Source(follow).Replace("loads += 1;", "loads += 1; Video.WaitVBlank();", StringComparison.Ordinal);

        var error = DiagnosticAssert.ThrowsAt(() => Target.Compile(source, Directory), DiagnosticCodes.PluginSourceError, "Video.WaitVBlank()");

        Assert.Contains("manual Video.WaitVBlank is incompatible", error.Message, StringComparison.Ordinal);
    }

    // A game that reaches ISceneLoaded through an interface of its own is told.
    [Fact]
    public void A_game_that_conforms_through_an_interface_of_its_own_is_told()
    {
        var run = Target.Run(Source(follow: false).Replace("RoomsGame : IGame, ISceneLoaded", "RoomsGame : IRooms", StringComparison.Ordinal), Directory);

        run.RunFrames(240);

        run.AssertValues("game.loads=1");
    }

    // A game whose interfaces compose in a cycle, which does not reach ISceneLoaded, gets the language's error for the
    // cycle: the search for ISceneLoaded ends.
    [Fact]
    public void A_game_whose_interfaces_compose_in_a_cycle_is_reported_by_the_language()
    {
        var source = Source(follow: false)
            .Replace("interface IRooms : IGame, ISceneLoaded { }", "interface IRooms : ILoop { }\ninterface ILoop : IRooms { }", StringComparison.Ordinal)
            .Replace("RoomsGame : IGame, ISceneLoaded", "RoomsGame : IGame, ILoop", StringComparison.Ordinal);

        var error = Assert.Throws<CompilerDiagnosticException>(() => Target.Compile(source, Directory));

        Assert.Contains(error.Diagnostics, diagnostic => diagnostic.Code == DiagnosticCodes.StaticInterfaceViolation && diagnostic.Message.Contains("composition cycle", StringComparison.Ordinal));
    }

    [Fact]
    public void A_pool_the_hook_fills_from_tiled_is_the_games()
    {
        var source = ActorSpawnProgram.ManagedReactivationSource()
            .Replace("struct SpawnGame : IGame", "struct SpawnGame : IGame, ISceneLoaded", StringComparison.Ordinal)
            .Replace("u8 done;", """u8 done; void OnSceneLoaded() { foes.SpawnWindow(Stage, "enemies", 0, 0, 0, 128); }""", StringComparison.Ordinal);

        Assert.NotEmpty(Target.Compile(source, ActorSpawnProgram.WorldDirectory()));
    }
}
