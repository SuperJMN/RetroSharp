namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// World transitions of a managed game on the Game Boy: the cases every target shares come from
/// <see cref="ManagedTransitionsTests"/>; this is how the Game Boy loads its first world and polls the input.
/// </summary>
public sealed class GameBoyManagedTransitionsTests : ManagedTransitionsTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    internal override SdkWorldActivationProgram PrepareWorlds(string source, string directory) =>
        GameBoyLibraryStaticSetup.Of(ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(source, directory, null, ["RetroSharp.Portable2D"], null)).ActivationProgram;

    internal override bool WorldLoading(ProgramRun run) => run.ByteAt(GameBoyUnderTest.SymbolAddress(run, "world activation.PendingWorld")) != 0;

    // B and Select go down once the first world starts loading, and the run stops at the first poll that reads them,
    // before the game's first callback. That poll runs after the pending-world flag has cleared, so the press does
    // not land during the loading.
    internal override int PressButtonsBeforeTheFirstCallback(ProgramRun run)
    {
        var frame = 0;
        while (frame < 60 && !WorldLoading(run)) run.RunFrames(++frame);
        Assert.True(WorldLoading(run), $"the first scene never started loading by frame {frame} on {run.Target}");
        run.Held.UnionWith(["b", "select"]);
        run.RunUntil(InputState.Held, 6);
        run.Held.Remove("select");
        return frame;
    }
}
