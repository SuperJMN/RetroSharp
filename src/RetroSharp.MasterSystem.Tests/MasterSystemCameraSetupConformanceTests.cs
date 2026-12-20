namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>The camera's set-up refuses on the Master System as on every other target (<see cref="CameraSetupConformanceCases"/>).</summary>
public sealed class MasterSystemCameraSetupConformanceTests
{
    public static TheoryData<string> Cases => CameraSetupConformanceCases.Names;

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_camera_set_up_program_has_its_conformant_outcome(string name) =>
        CameraSetupConformanceCases.Named(name).Assert("Master System", (source, files) => MasterSystemCodegenRun.Run(Compile(source, files), maxFrames: 60));

    // The Game Gear's screen shows 18 rows, as the Game Boy's: its playfield is 16 of them under a HUD of two (#3237).
    [Fact]
    public void A_hud_leaves_the_game_gears_playfield_its_rows_less_the_huds()
    {
        var hud = CameraSetupConformanceCases.Named(CameraSetupConformanceCases.HudPlayfieldCase);
        MasterSystemCodegenRun.Run(Compile(hud.Source, hud.Worlds!.Value, MasterSystemProfile.GameGear), maxFrames: 12, gameGear: true)
            .AssertValues("height=128 observed=112");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_camera_nothing_moves_reads_its_start_whatever_ram_held_at_power_on(bool gameGear) =>
        MasterSystemCodegenRun.Run(Compile(CameraSetupConformanceCases.UnmovedCameraReads), gameGear: gameGear, powerOnRam: 0xA5)
            .AssertValues(CameraSetupConformanceCases.UnmovedCameraValues);

    private static MasterSystemCompileResult Compile(string source, string? files = null, MasterSystemProfile? profile = null) => MasterSystemRomCompiler.CompileSourceWithReport(
        "import RetroSharp.Portable2D;\n" + source,
        files,
        sdkLibraryRegistry: Portable2DTestLibrary.Registry,
        sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
        profile: profile);
}
