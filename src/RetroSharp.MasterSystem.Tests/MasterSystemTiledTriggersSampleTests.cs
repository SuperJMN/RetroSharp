namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.MasterSystem.Tests.MasterSystemManagedGame;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

/// <summary>samples/tiled-triggers on the Master System and the Game Gear, as <see cref="TiledTriggersScenario"/> plays it.</summary>
public sealed class MasterSystemTiledTriggersSampleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Doors_switch_rooms_and_music_and_signs_show_while_the_player_stands_by(bool gameGear)
    {
        var compiled = CompileProject(TiledTriggersScenario.SampleDirectory, profile: gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem);
        TiledTriggersScenario.Run(new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled), gameGear));
    }

    // Under Camera.Follow the door's world can be requested from anywhere (#1497): from a function outside
    // every class that the door's handler calls, or from an actor's step that the game runs.
    [Theory]
    [InlineData("Helper")]
    [InlineData("Actor")]
    public void A_world_requested_from_a_helper_or_an_actor_starts_with_the_camera_on_the_player(string activation)
    {
        var compiled = CompileProject(TiledTriggersScenario.SampleDirectory,
            (_, source) => TiledTriggersScenario.WithDoorActivation(source, Enum.Parse<DoorActivation>(activation)));
        TiledTriggersScenario.RunThroughTheDoors(new Machine(NewMachine(compiled), compiled, Variables(compiled), gameGear: false));
    }

    private sealed class Machine(MasterSystemTestMachine machine, MasterSystemCompileResult build, IReadOnlyDictionary<string, ushort> variables, bool gameGear) : TiledTriggersMachine
    {
        public override ISet<string> Held => machine.Held;

        public override int ScreenWidth => gameGear ? 160 : 256;

        // Where the playing theme loops and its bank, which Music.Play sets from the theme's data.
        public override int Theme => MasterSystemSampleObservation.Word(machine, build.RamAddress("audio.MusicLoop")) | machine.Peek(build.RamAddress("audio.MusicLoopBank")) << 16;

        public override int ActiveWorld => machine.Peek(build.RamAddress("world activation.ActiveWorld"));

        public override bool DisplayOn => (machine.VdpRegister(1) & 0x40) != 0;

        // Register 8 shifts the picture right by the Game Gear window's X less the camera's.
        public override int ScrollX =>
            ((gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem).WindowX - machine.VdpRegister(8)) & 0xFF;

        // The follow holds the camera at its start over the rooms, 18 rows of the Master System's 24, 24 pixels above
        // them, and at 0 on the Game Gear's 18 (#3635).
        public override int ScrollY => MasterSystemCameraTests.AppliedCamera(machine, build).Y;

        public override int Byte(string variable) => machine.Peek(variables[variable]);

        public override int Word(string variable) => SignedWord(machine, variables[variable]);

        public override IReadOnlyList<PixelBox> Sprites() =>
            ScreenSprites(machine, gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem);

        public override void Frame(string context)
        {
            var frame = Step(machine, QuietLine);
            AssertSafe(frame, context);
            AssertDisplayComesOnOutsideThePicture(frame, context);
        }
    }
}
