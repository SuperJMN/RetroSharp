namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.TestFixtures;
using Xunit;
using static RetroSharp.MasterSystem.Tests.MasterSystemManagedGame;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

// The frozen copy of runner (benchmarks/runner) on the Master System: its animated tiles refresh
// from authored frames whatever the animation state holds at power-on. That it plays smoothly and
// safely is FrozenBenchmarkTests' and the gameplay perception tests'; its sprites against their art,
// frame by frame, MasterSystemRunnerScenarioTests'.
[LongRunning]
public sealed class MasterSystemRunnerTests
{
    private const string Stage1Map = "benchmarks/runner/assets/maps/stage1.tmx";

    // The runner's loop runs from VBlank into the picture, so each frame is observed near the bottom
    // of the picture, where the loop has gone back to wait for the next frame.
    private const int QuietLine = 200;

    private static readonly Lazy<MasterSystemCompileResult> Runner = new(() => MasterSystemManagedGame.CompileProject("benchmarks/runner"));

    /// <summary>
    /// The animated tiles of stage1 refresh their patterns from the frames the map authors, even when
    /// the animation state holds junk at power-on, as the Game Boy runner test checks.
    /// </summary>
    [Fact]
    public void Runner_tile_animation_refreshes_patterns_from_nonzero_power_on_ram()
    {
        var animated = MasterSystemTiledWorldImporter.Import(MasterSystemProfile.MasterSystem, TestRepository.Path(Stage1Map)).AnimatedTiles;
        Assert.NotEmpty(animated);
        var machine = NewMachine(Runner.Value);
        var state = Layout.UserStorage;
        machine.Debugger.WriteMemory(state.Start, Enumerable.Repeat((byte)0xBF, state.Length).ToArray());
        var shown = animated.Select(_ => new HashSet<string>()).ToArray();
        for (var frame = 1; frame <= 300; frame++)
        {
            AssertSafe(Step(machine), $"frame {frame}");
            if (!machine.DisplayEnabled)
            {
                continue;
            }

            for (var index = 0; index < animated.Count; index++)
            {
                var tile = animated[index];
                var pattern = machine.Vram(tile.StableTile * 32, tile.Cells * 32);
                Assert.True(
                    tile.Frames.Any(authored => authored.Patterns.SequenceEqual(pattern)),
                    $"frame {frame}: animated tile {tile.StableTile} shows a pattern none of its frames has");
                shown[index].Add(Convert.ToHexString(pattern));
            }
        }

        // Over five seconds the animation runs through every pattern its frames author.
        Assert.All(
            animated.Select((tile, index) => (tile, index)),
            item => Assert.Equal(item.tile.Frames.Select(authored => Convert.ToHexString(authored.Patterns)).Distinct().Count(), shown[item.index].Count));
        Assert.Equal(0, machine.ResetCount);
    }

    /// <summary>
    /// The frozen runner and runner-lift animate roots of at most the room of a vertical blank, written whole (runner's
    /// one root in a blank, runner-lift's three four-cell roots one per blank), and their frames outlast a lap, so they build
    /// without the shared animated-tile warning, on both machines.
    /// </summary>
    [Theory]
    [InlineData("benchmarks/runner", false)]
    [InlineData("benchmarks/runner", true)]
    [InlineData("benchmarks/runner-lift", false)]
    [InlineData("benchmarks/runner-lift", true)]
    public void Runner_games_build_without_the_animated_tile_warning(string game, bool gameGear)
    {
        var result = MasterSystemManagedGame.CompileProject(game, profile: gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem);

        Assert.DoesNotContain(result.Warnings, warning => warning.Message.Contains("animated tiles", StringComparison.Ordinal));
    }

    private static ManagedFrame Step(MasterSystemTestMachine machine) => MasterSystemManagedGame.Step(machine, QuietLine);
}
