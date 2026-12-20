namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>The camera's set-up refuses on the Game Boy as on every other target (<see cref="CameraSetupConformanceCases"/>).</summary>
public sealed class CameraSetupConformanceTests
{
    public static TheoryData<string> Cases => CameraSetupConformanceCases.Names;

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_camera_set_up_program_has_its_conformant_outcome(string name) =>
        CameraSetupConformanceCases.Named(name).Assert("Game Boy", (source, files) => GameBoyCodegenRun.Run(ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, files), 50_000_000, displayTimed: true));

    [Fact]
    public void A_camera_nothing_moves_reads_its_start_whatever_ram_held_at_power_on() =>
        GameBoyCodegenRun.Run(ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(CameraSetupConformanceCases.UnmovedCameraReads), powerOnRam: 0xA5)
            .AssertValues(CameraSetupConformanceCases.UnmovedCameraValues);

    [Fact]
    public void A_camera_set_up_when_play_starts_shows_the_world_from_its_start_until_then() =>
        CameraStartScenario.ShowsTheWorldFromItsStartUntilCameraInitRuns(GameBoyUnderTest.Instance);
}
