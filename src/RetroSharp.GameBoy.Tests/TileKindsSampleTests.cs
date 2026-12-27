namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// samples/tile-kinds on the Game Boy: the game declares its own tile kinds, Mud and Wind, the Tiled map
/// names them on its tiles, and the game calls its own code for each kind Scene.TouchTiles walks under the runner.
/// What a player sees: the runner slows in the mud and speeds up in the wind on exactly the frames it
/// touches them (<see cref="TileKindsSampleObservation"/>), Scene.TileKindAt finds the mud by name, the
/// game never resets and writes video memory only outside the displayed lines.
/// </summary>
public sealed class TileKindsSampleTests
{
    [Fact]
    public void TileContactLoop() => TileKindsSampleObservation.CheckTileContactLoop(GameBoyUnderTest.Instance);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_runner_slows_in_the_mud_and_speeds_up_in_the_wind(bool primed)
    {
        var directory = TestRepository.Directory("samples/tile-kinds");
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            TileKindsSampleObservation.Source(Path.Combine(directory, "kinds.rcs"), primed),
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        int Byte(string name) => cpu.Wram(variables[name]);
        var observation = new TileKindsSampleObservation(
            () => (short)(Byte("game.runner.x") | cpu.Wram((ushort)(variables["game.runner.x"] + 1)) << 8),
            () => Byte("game.mudFrames"),
            () => Byte("game.windFrames"),
            () => Byte("game.onMud") != 0,
            primed ? Byte : null);

        cpu.RunFrames(TileKindsSampleObservation.StartFrames);
        observation.Start();
        for (var frame = TileKindsSampleObservation.StartFrames; frame < TileKindsSampleObservation.Frames; frame++)
        {
            cpu.RunPhysicalFrame();
            observation.Observe(frame);
        }

        observation.Finish();
        Assert.InRange(cpu.ResetCount, 0, 1);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
    }
}
