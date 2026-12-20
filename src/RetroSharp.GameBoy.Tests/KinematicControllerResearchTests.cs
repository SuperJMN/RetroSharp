namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;

/// <summary>The kinematic controller research fixture on the Game Boy (<see cref="KinematicControllerScenario"/>).</summary>
public sealed class KinematicControllerResearchTests(ITestOutputHelper output)
{
    private readonly KinematicControllerScenario scenario = new(GameBoyUnderTest.Instance, output.WriteLine, KinematicFixture.Research);

    [Fact]
    public void Source_library_and_manual_controller_produce_safe_observable_motion() =>
        scenario.LibraryAndManualControllersMoveSafely();

    [Fact]
    public void Jump_height_ceiling_and_ledge_are_observable_in_world_coordinates() =>
        scenario.JumpHeightCeilingAndLedgeShowInWorldCoordinates();

    [Fact]
    public void Cadence_probe_separates_controller_cost_from_world_camera_work() =>
        scenario.CadenceProbeSeparatesControllerCostFromCameraWork();
}
