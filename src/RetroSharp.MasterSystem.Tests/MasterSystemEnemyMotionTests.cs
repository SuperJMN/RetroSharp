namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The RetroSharp.Kinematics enemy pieces, embedded in ActorSlots actors and stepped through a run-time
/// slot, behave as the V1 behaviors they replace: Walker and Flyer move by a signed speed, Patrol turns
/// on its turnSteps-th step, Shooter fires on every cooldown-th step only, and Chaser turns toward its
/// target (<see cref="EnemyMotionProgram"/>).
/// </summary>
public sealed class MasterSystemEnemyMotionTests
{
    [Fact]
    public void Enemy_pieces_step_as_the_v1_behaviors_they_replace()
    {
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            EnemyMotionProgram.Source(),
            sdkLibraryRegistry: EnemyMotionProgram.Registry(),
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        var variables = compiled.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var machine = new MasterSystemTestMachine(compiled.Rom);

        machine.RunFrames(10);

        Assert.Equal(1, machine.Peek(variables["done"]));
        Assert.True(
            machine.Peek(variables["failures"]) == 0,
            $"{machine.Peek(variables["failures"])} checks failed; the last was check {machine.Peek(variables["lastFailure"])}.");
    }

    [Theory]
    [InlineData("sms")]
    [InlineData("gg")]
    public void Enemy_pieces_inside_union_cases_step_and_cost_only_their_fields(string id)
    {
        var profile = id == MasterSystemProfile.GameGear.Id ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            EnemyMotionProgram.UnionSource(),
            sdkLibraryRegistry: EnemyMotionProgram.Registry(),
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);
        var variables = compiled.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear: profile.IsGameGear);

        machine.RunFrames(10);

        Assert.Equal(1, machine.Peek(variables["done"]));
        Assert.True(
            machine.Peek(variables["failures"]) == 0,
            $"{machine.Peek(variables["failures"])} checks failed; the last was check {machine.Peek(variables["lastFailure"])}.");
        var report = MasterSystemCapacityReportProjection.Create(compiled, profile);
        EnemyMotionProgram.AssertUnionPool((report.UserStorage ?? report.Locals).Breakdown);
    }
}
