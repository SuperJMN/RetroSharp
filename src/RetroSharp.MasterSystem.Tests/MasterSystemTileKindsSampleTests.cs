namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.MasterSystem.Tests.MasterSystemManagedGame;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;

/// <summary>
/// samples/tile-kinds on the Master System and the Game Gear: the game declares its own tile kinds, Mud and Wind, the Tiled
/// map names them on its tiles, and the game calls its own code for each kind Scene.TouchTiles walks under the
/// runner. What a player sees: the runner slows in the mud and speeds up in the wind on exactly the
/// frames it touches them (<see cref="TileKindsSampleObservation"/>), Scene.TileKindAt finds the mud by
/// name, the game never resets and writes video memory and registers only off the picture.
/// </summary>
public sealed class MasterSystemTileKindsSampleTests
{
    [Fact]
    public void TileContactLoop_on_game_gear() => TileKindsSampleObservation.CheckTileContactLoop(MasterSystemUnderTest.GameGear);

    [Fact]
    public void TileContactLoop() => TileKindsSampleObservation.CheckTileContactLoop(MasterSystemUnderTest.MasterSystem);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void The_runner_slows_in_the_mud_and_speeds_up_in_the_wind(bool gameGear, bool primed)
    {
        var path = TestRepository.Path("samples/tile-kinds/kinds.rcs");
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            TileKindsSampleObservation.Source(path, primed),
            Path.GetDirectoryName(path),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem);
        var variables = Variables(compiled);
        var machine = NewMachine(compiled, gameGear);
        int Byte(string name) => machine.Peek(variables[name]);
        var observation = new TileKindsSampleObservation(
            () => SignedWord(machine, variables["game.runner.x"]),
            () => Byte("game.mudFrames"),
            () => Byte("game.windFrames"),
            () => Byte("game.onMud") != 0,
            primed ? Byte : null);

        for (var frame = 0; frame < TileKindsSampleObservation.StartFrames; frame++)
        {
            AssertSafe(Step(machine, QuietLine), $"frame {frame}");
        }

        observation.Start();
        for (var frame = TileKindsSampleObservation.StartFrames; frame < TileKindsSampleObservation.Frames; frame++)
        {
            AssertSafe(Step(machine, QuietLine), $"frame {frame}");
            observation.Observe(frame);
        }

        observation.Finish();
    }
}
