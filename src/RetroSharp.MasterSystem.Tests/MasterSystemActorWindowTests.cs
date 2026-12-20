namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// ActorSlots.InWindow answers whether an actor lies in the camera window widened by a margin, both
/// bounds included, also where the bounds pass the ends of the i16 range; pool.Retire gives a slot
/// its type's zero value, which is not active, for a single type and a union, through a constant
/// slot, a run-time one and a pool named by a parameter, and leaves the other slots as they were.
/// </summary>
public sealed class MasterSystemActorWindowTests
{
    [Fact]
    public void InWindow_and_Retire_answer_as_the_window_and_zero_value_rules()
    {
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            ActorWindowProgram.Source(),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        var variables = compiled.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address);
        var machine = new MasterSystemTestMachine(compiled.Rom);

        machine.RunFrames(10);

        Assert.Equal(1, machine.Peek(variables["done"]));
        Assert.True(
            machine.Peek(variables["failures"]) == 0,
            $"{machine.Peek(variables["failures"])} checks failed; the last was check {machine.Peek(variables["lastFailure"])}.");
    }
}
