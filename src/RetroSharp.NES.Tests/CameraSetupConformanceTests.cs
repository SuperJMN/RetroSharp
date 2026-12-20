namespace RetroSharp.NES.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>The camera's set-up refuses on the NES as on every other target (<see cref="CameraSetupConformanceCases"/>).</summary>
public sealed class CameraSetupConformanceTests
{
    public static TheoryData<string> Cases => CameraSetupConformanceCases.Names;

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_camera_set_up_program_has_its_conformant_outcome(string name) =>
        CameraSetupConformanceCases.Named(name).Assert("NES", (source, files) => NesCodegenRun.Run(ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, files)));

    [Fact]
    public void A_camera_nothing_moves_reads_its_start_whatever_ram_held_at_power_on() =>
        NesCodegenRun.Run(ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(CameraSetupConformanceCases.UnmovedCameraReads), powerOnRam: 0xA5)
            .AssertValues(CameraSetupConformanceCases.UnmovedCameraValues);

    [Fact]
    public void A_camera_set_up_when_play_starts_shows_the_world_from_its_start_until_then() =>
        CameraStartScenario.ShowsTheWorldFromItsStartUntilCameraInitRuns(NesUnderTest.Instance);
}
