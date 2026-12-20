namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.MasterSystem.Tests.MasterSystemManagedGame;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

/// <summary>
/// samples/platformer-showcase on the Master System and the Game Gear, as <see cref="PlatformerShowcaseScenario"/>
/// plays it.
/// </summary>
public sealed class MasterSystemPlatformerShowcaseSampleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_hero_climbs_bounces_is_hurt_takes_coins_and_goes_through_both_doors(bool gameGear)
    {
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var compiled = CompileProject(PlatformerShowcaseScenario.SampleDirectory, profile: profile);
        var machine = NewMachine(compiled, gameGear);
        new PlatformerShowcaseScenario(new Machine(machine, compiled, Variables(compiled), profile)).Run();
        Assert.Equal(0, machine.ResetCount);
    }

    private sealed class Machine(MasterSystemTestMachine machine, MasterSystemCompileResult build, IReadOnlyDictionary<string, ushort> variables, MasterSystemProfile profile) : PlatformerShowcaseMachine
    {
        public override ISet<string> Held => machine.Held;

        // Button.A is the controller's button 2.
        public override string ButtonA => "2";

        public override int RingColumns => 32;

        public override int Theme => MasterSystemSampleObservation.Word(machine, build.RamAddress("audio.MusicLoop")) | machine.Peek(build.RamAddress("audio.MusicLoopBank")) << 16;

        public override int ActiveWorld => machine.Peek(build.RamAddress("world activation.ActiveWorld"));

        public override bool DisplayOn => (machine.VdpRegister(1) & 0x40) != 0;

        public override int Byte(string variable) => machine.Peek(variables[variable]);

        public override int Word(string variable) => SignedWord(machine, variables[variable]);

        // The world cell where the name table holds it (MasterSystemCameraTests.WorldCellTile).
        public override int ShownTile(int column, int row) => MasterSystemCameraTests.WorldCellTile(machine, build, column, row);

        public override IReadOnlyList<PixelBox> Sprites() => ScreenSprites(machine, profile);

        // The meadow and the cave, 18 rows of the Master System's 24, start the camera 24 pixels above their first row
        // there, which the image holds: the follow streams no row over them (#3635, #3656).
        public override (int X, int Y) ShownCamera() =>
            MasterSystemCameraTests.ShownCamera(machine, build, "the showcase", imageStartY: profile == MasterSystemProfile.MasterSystem ? -24 : 0);

        public override void Frame(string context)
        {
            var frame = Step(machine, QuietLine);
            AssertSafe(frame, context);
            AssertDisplayComesOnOutsideThePicture(frame, context);
        }
    }
}
