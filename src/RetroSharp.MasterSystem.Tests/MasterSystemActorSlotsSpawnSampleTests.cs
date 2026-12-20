namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.MasterSystem.Tests.MasterSystemManagedGame;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;

/// <summary>
/// samples/actor-slots-spawn on the Master System: a scout walks the level and back, the camera
/// follows it, and the Tiled enemies come into a four-slot pool of the game's own union. What a
/// player sees: the scout stomps each of the four Walkers once on its first pass and none of them
/// ever comes back, while the Bats it left behind come back when it returns; the scout moves on
/// every frame, the game never resets and writes video memory and registers only off the picture.
/// </summary>
public sealed class MasterSystemActorSlotsSpawnSampleTests
{
    // The scout walks 922 px at 2 px a frame: out by about frame 470, back by about 940.
    private const int FirstPassFrames = 480;
    private const int Frames = 1000;

    [Fact]
    public void Defeated_walkers_never_return_and_bats_come_back()
    {
        var path = TestRepository.Path("samples/actor-slots-spawn/spawns.rcs");
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            File.ReadAllText(path),
            Path.GetDirectoryName(path),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        var variables = Variables(compiled);
        var machine = NewMachine(compiled);
        int Byte(string name) => machine.Peek(variables[name]);
        int ScoutX() => SignedWord(machine, variables["game.scout.x"]);

        for (var frame = 0; frame < 60; frame++)
        {
            AssertSafe(Step(machine, QuietLine), $"frame {frame}");
        }

        Assert.True(Byte("game.appearances") > 0, "No enemy came into view at the start, so the run does not exercise Tiled spawns.");
        var previousX = ScoutX();
        var stompsAfterFirstPass = -1;
        for (var frame = 60; frame < Frames; frame++)
        {
            AssertSafe(Step(machine, QuietLine), $"frame {frame}");

            // The scout moves 2 px on every step: a frame without one would show it stutter.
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
    }
}
