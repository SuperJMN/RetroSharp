namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// ActorSlots.InWindow answers whether an actor lies in the camera window widened by a margin, both
/// bounds included, also where the bounds pass the ends of the i16 range; pool.Retire gives a slot
/// its type's zero value, which is not active, for a single type and a union, through a constant
/// slot, a run-time one and a pool named by a parameter, and leaves the other slots as they were.
/// </summary>
public sealed class ActorWindowTests
{
    [Fact]
    public void InWindow_and_Retire_answer_as_the_window_and_zero_value_rules()
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(ActorWindowProgram.Source());
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var cpu = new GameBoyTestCpu(build.Rom);

        cpu.RunUntilWramEquals(variables["done"], 1);

        Assert.True(
            cpu.Wram(variables["failures"]) == 0,
            $"{cpu.Wram(variables["failures"])} checks failed; the last was check {cpu.Wram(variables["lastFailure"])}.");
    }
}
