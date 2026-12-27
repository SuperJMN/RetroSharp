namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// samples/tile-kinds on the NES: the game declares its own tile kinds, Mud and Wind, the Tiled map names
/// them on its tiles, and the game calls its own code for each kind Scene.TouchTiles walks under the runner. What
/// a player sees: the runner slows in the mud and speeds up in the wind on exactly the frames it touches
/// them (<see cref="TileKindsSampleObservation"/>), Scene.TileKindAt finds the mud by name, the game never
/// resets and writes video memory only in vertical blank.
/// </summary>
public sealed class TileKindsSampleTests
{
    [Fact]
    public void TileContactLoop() => TileKindsSampleObservation.CheckTileContactLoop(NesUnderTest.Instance);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_runner_slows_in_the_mud_and_speeds_up_in_the_wind(bool primed)
    {
        var directory = TestRepository.Directory("samples/tile-kinds");
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            TileKindsSampleObservation.Source(Path.Combine(directory, "kinds.rcs"), primed),
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new NesTestCpu(build.Rom);
        int Byte(string name) => cpu.Ram(variables[name]);
        var observation = new TileKindsSampleObservation(
            () => (short)(Byte("game.runner.x") | cpu.Ram((ushort)(variables["game.runner.x"] + 1)) << 8),
            () => Byte("game.mudFrames"),
            () => Byte("game.windFrames"),
            () => Byte("game.onMud") != 0,
            primed ? Byte : null);

        cpu.RunFrames(TileKindsSampleObservation.StartFrames);
        observation.Start();
        for (var frame = TileKindsSampleObservation.StartFrames; frame < TileKindsSampleObservation.Frames; frame++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            observation.Observe(frame);
        }

        observation.Finish();
        Assert.Equal(1, cpu.ResetCount);
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.DoesNotContain(cpu.OamWrites, cpu.IsUnsafe);
    }
}
