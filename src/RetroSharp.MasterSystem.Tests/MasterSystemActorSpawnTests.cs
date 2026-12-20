namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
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
public sealed class MasterSystemActorSpawnTests
{
    [Fact]
    public void Tiled_spawns_follow_the_camera_window_lifecycle() =>
        Run(ActorSpawnProgram.Source(), ActorSpawnProgram.MapDirectory());

    [Fact]
    public void A_window_wider_than_a_page_right_of_the_camera_follows_the_same_lifecycle() =>
        Run(ActorSpawnProgram.WideWindowSource(), ActorSpawnProgram.MapDirectory());

    [Fact]
    public void Searching_the_slots_stops_at_what_it_looks_for() =>
        ActorSpawnProgram.AssertSearchesStopEarly(MasterSystemCodegenRun.Run(MasterSystemRomCompiler.CompileSourceWithReport(
            ActorSpawnProgram.SearchCostSource,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()))));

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
        ActorSpawnProgram.AssertAWindowAcrossTwoBandsScansOnce(BandCost(MasterSystemProfile.MasterSystem));

    [Fact]
    public void On_the_Game_Gear_spawns_in_a_band_of_rows_the_window_does_not_reach_cost_the_scan_nothing() =>
        ActorSpawnProgram.AssertSpawnsOfAnotherBandCostNothing(BandCost(MasterSystemProfile.GameGear));

    private static CodegenRun<MasterSystemTestMachine> BandCost(MasterSystemProfile profile) =>
        MasterSystemCodegenRun.Run(
            MasterSystemRomCompiler.CompileSourceWithReport(
                ActorSpawnProgram.BandCostSource,
                baseDirectory: ActorSpawnProgram.BandCostDirectory(),
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
                profile: profile),
            gameGear: profile == MasterSystemProfile.GameGear);

    [Fact]
    public void Activating_the_world_again_returns_its_spawns_to_the_map() =>
        Run(ActorSpawnProgram.ReactivationSource(), ActorSpawnProgram.WorldDirectory());

    [Fact]
    public void Activating_the_world_again_returns_a_spawn_state_past_the_threshold_to_the_map() =>
        Run(ActorSpawnProgram.ReactivationSource(), ActorSpawnProgram.LargeStateWorldDirectory(),
            setup: compiled =>
            {
                var report = MasterSystemCapacityReportProjection.Create(compiled, MasterSystemProfile.MasterSystem);
                ActorSpawnProgram.AssertResetRunsItsLoops((report.UserStorage ?? report.Locals).Breakdown, "Master System");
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
        var (machine, variables) = Start(ActorSpawnProgram.ManagedReactivationSource(follow), ActorSpawnProgram.WorldDirectory());

        RunUntilDone(machine, variables["game.done"], 300);

        Assert.True(machine.Peek(variables["game.before"]) == 3, "the pool must hold actors when the activation is requested, or the test shows nothing.");
        Assert.Equal(0, machine.Peek(variables["game.drawn"]));
        Assert.Equal(3, machine.Peek(variables["game.after"]));
    }

    private static void Run(string source, string directory, SdkLibraryRegistry? libraries = null, Action<MasterSystemCompileResult>? setup = null)
    {
        var (machine, variables) = Start(source, directory, libraries, setup);

        // One step a frame, and an activation takes several.
        RunUntilDone(machine, variables["game.done"], 300);

        Assert.Equal(1, machine.Peek(variables["game.done"]));
        Assert.True(
            machine.Peek(variables["game.failures"]) == 0,
            $"{machine.Peek(variables["game.failures"])} checks failed; the last was check {machine.Peek(variables["game.lastFailure"])}.");
    }

    private static (MasterSystemTestMachine Machine, Dictionary<string, ushort> Variables) Start(
        string source, string directory, SdkLibraryRegistry? libraries = null, Action<MasterSystemCompileResult>? setup = null)
    {
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            baseDirectory: directory,
            sdkLibraryRegistry: libraries ?? Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        setup?.Invoke(compiled);
        return (new MasterSystemTestMachine(compiled.Rom), compiled.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address));
    }

    // Runs frames until done is 1, or at most frames of them: an activation takes several.
    private static void RunUntilDone(MasterSystemTestMachine machine, ushort done, int frames)
    {
        for (var frame = 0; frame < frames && machine.Peek(done) != 1; frame++)
        {
            machine.RunFrame();
        }
    }
}
