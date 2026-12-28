namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// pool.SpawnWindow fills an ActorSlots pool from a Tiled layer with the lifecycle a player
/// expects: each kind comes in as its case with its authored fields and its Spawn run last, stays
/// while its spawn is in the window, leaves past the margin, the layer's largest object size and at
/// least 16 px, once its spawn is not, comes in again once the window has left it and returned, also when the
/// game made it inactive, and never again once defeated; for a pool of a union and for a pool of a
/// single class, whose slots are written field by field, also one that embeds a RetroSharp.Kinematics
/// piece (ActorSpawnProgram). Activating a world returns the pools to the map, and with several
/// worlds only the active one's spawns run.
/// </summary>
[LongRunning]
public sealed class ActorSpawnTests
{
    [Fact]
    public void Tiled_spawns_follow_the_camera_window_lifecycle() =>
        Run(ActorSpawnProgram.Source(), ActorSpawnProgram.MapDirectory());

    [Fact]
    public void A_window_wider_than_a_page_right_of_the_camera_follows_the_same_lifecycle() =>
        Run(ActorSpawnProgram.WideWindowSource(), ActorSpawnProgram.MapDirectory());

    [Fact]
    public void Searching_the_slots_stops_at_what_it_looks_for() =>
        ActorSpawnProgram.AssertSearchesStopEarly(GameBoyCodegenRun.Run(ActorSpawnProgram.SearchCostSource));

    [Fact]
    public void A_case_that_takes_its_spawn_from_its_interface_follows_the_same_lifecycle() =>
        Run(ActorSpawnProgram.InterfaceSpawnSource(), ActorSpawnProgram.MapDirectory());

    [Fact]
    public void A_pool_of_a_single_type_follows_the_same_lifecycle() =>
        Run(ActorSpawnProgram.SingleTypeSource(), ActorSpawnProgram.MapDirectory(ActorSpawnProgram.SingleTypeMap()));

    [Fact]
    public void In_a_zone_taller_than_the_screen_a_spawn_comes_in_and_leaves_by_the_window_rows() =>
        Run(ActorSpawnProgram.TallSource(), ActorSpawnProgram.TallDirectory());

    [Fact]
    public void An_actor_stays_until_all_of_it_lies_past_the_window_or_while_its_spawn_is_in_view() =>
        Run(ActorSpawnProgram.WideActorSource(), ActorSpawnProgram.WideActorDirectory());

    [Fact]
    public void In_a_zone_taller_than_the_screen_a_spawn_window_reads_the_same_rows() =>
        Run(ActorSpawnProgram.TallWindowSource(), ActorSpawnProgram.TallDirectory());

    [Fact]
    public void A_spawn_below_row_256_comes_in_through_the_second_band_of_the_window_rows() =>
        Run(ActorSpawnProgram.BandSource(), ActorSpawnProgram.BandDirectory());

    [Fact]
    public void A_scene_of_many_column_pages_starts_each_band_at_the_window_group_of_pages() =>
        Run(ActorSpawnProgram.PagesSource(), ActorSpawnProgram.PagesDirectory());

    [Fact]
    public void A_spawn_below_a_scene_no_taller_than_the_playfield_comes_in_with_its_columns() =>
        Run(ActorSpawnProgram.BelowSource(), ActorSpawnProgram.BelowDirectory());

    [Fact]
    public void Spawns_in_a_band_of_rows_the_window_does_not_reach_cost_the_scan_nothing() =>
        ActorSpawnProgram.AssertSpawnsOfAnotherBandCostNothing(GameBoyCodegenRun.Run(
            ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(ActorSpawnProgram.BandCostSource, ActorSpawnProgram.BandCostDirectory())));

    [Fact]
    public void A_layer_whose_spawns_lie_in_one_band_of_rows_is_scanned_in_one_pass() =>
        ActorSpawnProgram.AssertAWindowAcrossTwoBandsScansOnce(GameBoyCodegenRun.Run(
            ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(ActorSpawnProgram.BandCostSource, ActorSpawnProgram.OneBandCostDirectory())));

    [Fact]
    public void Activating_the_world_again_returns_its_spawns_to_the_map() =>
        Run(ActorSpawnProgram.ReactivationSource(), ActorSpawnProgram.WorldDirectory());

    [Fact]
    public void Activating_the_world_again_returns_a_spawn_state_past_the_threshold_to_the_map() =>
        Run(ActorSpawnProgram.ReactivationSource(), ActorSpawnProgram.LargeStateWorldDirectory(),
            setup: build =>
            {
                var report = GameBoyCapacityReportProjection.Create(build);
                ActorSpawnProgram.AssertResetRunsItsLoops((report.UserStorage ?? report.Locals).Breakdown, "Game Boy");
            });

    [Fact]
    public void Only_the_active_worlds_spawns_run() =>
        Run(ActorSpawnProgram.TwoWorldSource(), ActorSpawnProgram.TwoWorldDirectory());

    [Fact]
    public void A_pool_whose_actor_embeds_a_library_piece_is_filled_retired_and_reset() =>
        Run(ActorSpawnProgram.KinematicsSource(), ActorSpawnProgram.KinematicsDirectory(), EnemyMotionProgram.Registry());

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void The_first_frame_after_an_activation_draws_none_of_the_old_actors(bool follow, bool staticPool)
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(ActorSpawnProgram.ManagedReactivationSource(follow, staticPool), ActorSpawnProgram.WorldDirectory());
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        // An activation waits for the vertical blank, which needs LY to follow the cycles.
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };

        cpu.RunUntilWramEquals(variables["game.done"], 1);

        Assert.True(cpu.Wram(variables["game.before"]) == 3, "the pool must hold actors when the activation is requested, or the test shows nothing.");
        Assert.Equal(0, cpu.Wram(variables["game.drawn"]));
        Assert.Equal(3, cpu.Wram(variables["game.after"]));
    }

    // How the program names the game Game.Run runs: the game's struct header, declarations of its own, Main's body, the
    // place of the game's fields and whether it follows a target. Game.Run takes the game's type and place from the
    // language, so each form empties the pool when the activation completes.
    public static TheoryData<string, string, string, string, bool> GameForms => new()
    {
        { "struct SpawnGame : IGame", "struct Holder { u8 tag; SpawnGame game; }", "Holder holder; Game.Run(ref holder.game);", "holder.game", true },
        { "struct SpawnGame : IGame", "static class Held { static SpawnGame game; }", "Game.Run(ref Held.game);", "Held::game", false },
        { "struct SpawnGame : IGame", "type Played = SpawnGame;", "Played game; Game.Run(ref game);", "game", false },
        { "struct SpawnGame : IGame", "", "SpawnGame game; Game.Run<SpawnGame>(ref game);", "game", false },
        { "struct SpawnGame : IGame", "", "SpawnGame game; RetroSharp.Portable2D.Game.Run(ref game);", "game", false },
        { "struct SpawnGame : RetroSharp.Portable2D.IGame", "", "SpawnGame game; Game.Run(ref game);", "game", false },
        { "struct SpawnGame : IPlayable", "interface IPlayable : IGame { }", "SpawnGame game; Game.Run(ref game);", "game", false },
    };

    [Theory]
    [MemberData(nameof(GameForms))]
    public void An_activation_empties_the_pool_of_the_game_however_the_program_names_it(string header, string declarations, string main, string place, bool follow)
    {
        var source = ActorSpawnProgram.ManagedReactivationSource(follow)
            .Replace("struct SpawnGame : IGame", declarations + "\n" + header, StringComparison.Ordinal)
            .Replace("SpawnGame game;\n    Game.Run(ref game);", main, StringComparison.Ordinal);
        Assert.Contains(main, source);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, ActorSpawnProgram.WorldDirectory());
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };

        cpu.RunUntilWramEquals(variables[place + ".done"], 1);

        Assert.True(cpu.Wram(variables[place + ".before"]) == 3, "the pool must hold actors when the activation is requested, or the test shows nothing.");
        Assert.Equal(0, cpu.Wram(variables[place + ".drawn"]));
    }

    private static void Run(string source, string directory, SdkLibraryRegistry? libraries = null, Action<GameBoyRomBuildResult>? setup = null)
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory, sdkLibraryRegistry: libraries);
        setup?.Invoke(build);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);

        // Game.Run waits for the vertical blank, which needs LY to follow the cycles.
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };

        cpu.RunUntilWramEquals(variables["game.done"], 1);

        Assert.True(
            cpu.Wram(variables["game.failures"]) == 0,
            $"{cpu.Wram(variables["game.failures"])} checks failed; the last was check {cpu.Wram(variables["game.lastFailure"])}.");
    }
}
