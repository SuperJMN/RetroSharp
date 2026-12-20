namespace RetroSharp.NES.Tests;

using Xunit;

/// <summary>
/// samples/actor-slots-spawn on the NES: a scout walks the level and back, the camera follows it,
/// and the Tiled enemies come into a four-slot pool of the game's own union. What a player sees:
/// the scout stomps each of the four Walkers once on its first pass and none of them ever comes
/// back, while the Bats it left behind come back when it returns; the scout moves on every frame,
/// the game never resets and writes video memory only in vertical blank.
/// </summary>
public sealed class ActorSlotsSpawnSampleTests
{
    // The scout walks 922 px at 2 px a frame: out by about frame 470, back by about 940.
    private const int FirstPassFrames = 480;
    private const int Frames = 1000;

    [Fact]
    public void Defeated_walkers_never_return_and_bats_come_back()
    {
        var directory = TestRepository.Directory("samples/actor-slots-spawn");
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            File.ReadAllText(Path.Combine(directory, "spawns.rcs")),
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new NesTestCpu(build.Rom);
        int Byte(string name) => cpu.Ram(variables[name]);
        int ScoutX() => (short)(cpu.Ram(variables["game.scout.x"]) | cpu.Ram((ushort)(variables["game.scout.x"] + 1)) << 8);

        cpu.RunFrames(60);
        cpu.RunUntilScanline(240);
        Assert.True(Byte("game.appearances") > 0, "No enemy came into view at the start, so the run does not exercise Tiled spawns.");
        var previousX = ScoutX();
        var stompsAfterFirstPass = -1;
        for (var frame = 60; frame < Frames; frame++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            cpu.RunUntilScanline(240);

            // The scout moves 2 px on every step: a frame without one would show it stutter. Read at the
            // end of the picture, where the frame's step has run, not at the frame boundary it starts near.
            var x = ScoutX();
            Assert.True(Math.Abs(x - previousX) == 2, $"The scout moved {x - previousX} px on frame {frame}.");
            previousX = x;
            if (frame == FirstPassFrames)
            {
                stompsAfterFirstPass = Byte("game.stomps");
            }
        }

        Assert.Equal(4, stompsAfterFirstPass);
        Assert.True(Byte("game.stomps") == 4, $"A defeated Walker came back and was stomped again: {Byte("game.stomps")} stomps.");
        // Eight enemies come into view on the first pass; only Bats can come again.
        Assert.True(Byte("game.appearances") > 8, $"The Bats did not come back when the scout returned: {Byte("game.appearances")} appearances.");
        Assert.Equal(1, cpu.ResetCount);
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.DoesNotContain(cpu.OamWrites, cpu.IsUnsafe);
    }
}
