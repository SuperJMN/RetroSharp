namespace RetroSharp.NES.Tests;

using RetroSharp.Sdk;
using RetroSharp.TestSupport;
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
        ActorSpawnProgram.AssertSearchesStopEarly(NesCodegenRun.Run(ActorSpawnProgram.SearchCostSource));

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
    public void A_scene_of_many_column_pages_starts_each_band_at_the_window_group_of_pages() =>
        Run(ActorSpawnProgram.PagesSource(), ActorSpawnProgram.PagesDirectory());

    [Fact]
    public void A_window_across_row_256_scans_the_layer_in_one_pass() =>
        ActorSpawnProgram.AssertAWindowAcrossTwoBandsScansOnce(NesCodegenRun.Run(
            ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(ActorSpawnProgram.BandCostSource, ActorSpawnProgram.BandCostDirectory())));

    [Fact]
    public void Activating_the_world_again_returns_its_spawns_to_the_map() =>
        Run(ActorSpawnProgram.ReactivationSource(), ActorSpawnProgram.WorldDirectory());

    [Fact]
    public void Activating_the_world_again_returns_a_spawn_state_past_the_threshold_to_the_map() =>
        Run(ActorSpawnProgram.ReactivationSource(), ActorSpawnProgram.LargeStateWorldDirectory(),
            setup: build =>
            {
                var report = NesCapacityReportProjection.Create(build);
                ActorSpawnProgram.AssertResetRunsItsLoops((report.UserStorage ?? report.Locals).Breakdown, "NES");
            });

    [Fact]
    public void Only_the_active_worlds_spawns_run() =>
        Run(ActorSpawnProgram.TwoWorldSource(), ActorSpawnProgram.TwoWorldDirectory());

    [Fact]
    public void A_pool_whose_actor_embeds_a_library_piece_is_filled_retired_and_reset() =>
        Run(ActorSpawnProgram.KinematicsSource(), ActorSpawnProgram.KinematicsDirectory(), EnemyMotionProgram.Registry());

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_first_frame_after_an_activation_draws_none_of_the_old_actors(bool follow)
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(ActorSpawnProgram.ManagedReactivationSource(follow), ActorSpawnProgram.WorldDirectory());
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var cpu = new NesTestCpu(build.Rom);

        cpu.RunUntilRamEquals(variables["game.done"], 1);

        Assert.True(cpu.Ram(variables["game.before"]) == 3, "the pool must hold actors when the activation is requested, or the test shows nothing.");
        Assert.Equal(0, cpu.Ram(variables["game.drawn"]));
        Assert.Equal(3, cpu.Ram(variables["game.after"]));
    }

    private static void Run(string source, string directory, SdkLibraryRegistry? libraries = null, Action<NesRomBuildResult>? setup = null)
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory, sdkLibraryRegistry: libraries);
        setup?.Invoke(build);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var cpu = new NesTestCpu(build.Rom);

        // One step a frame, and an activation uploads its world over many frames.
        cpu.RunUntilRamEquals(variables["game.done"], 1);

        Assert.True(
            cpu.Ram(variables["game.failures"]) == 0,
            $"{cpu.Ram(variables["game.failures"])} checks failed; the last was check {cpu.Ram(variables["game.lastFailure"])}.");
    }
}
