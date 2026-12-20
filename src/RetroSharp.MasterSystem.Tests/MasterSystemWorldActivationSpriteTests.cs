namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;

/// <summary>
/// A world activation that no frame wait interrupts, followed by a first step on the new world that
/// outlasts several frames before its first frame wait: the frames displayed before that wait show
/// the sprite table as the activation left it, and no frame shows a sprite of the old world, neither
/// one it published nor a draw it never published.
/// </summary>
public sealed class MasterSystemWorldActivationSpriteTests
{
    [Fact]
    public void No_displayed_frame_shows_the_old_worlds_sprites_when_the_first_step_outlasts_a_frame()
    {
        var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
            WorldActivationOldSpriteProgram.Source,
            WorldActivationOldSpriteProgram.Directory(),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        var phase = Variables(compiled)["phase"];
        var machine = new MasterSystemTestMachine(compiled.Rom);

        for (var frame = 1; frame <= 400 && machine.Peek(phase) != 1; frame++) machine.RunFrame();
        Assert.Equal(1, machine.Peek(phase));
        Assert.True(ShownPieces(machine).Count != 0, "Stage1's crawler is not on screen at the request: the test has no old sprite to hide.");

        // Each frame, at its first active line: whether it displays Stage2, and whether it shows a
        // sprite. Up to two frames past the one in which Stage2's first frame wait returns.
        var frames = new List<(int Frame, bool Stage2, bool ShowsSprite)>();
        int? waitFrame = null;
        for (var frame = 1; waitFrame is null || frame <= waitFrame + 2; frame++)
        {
            Assert.True(frame <= 400, "Stage2 never reaches its first frame wait.");
            machine.RunFrame();
            frames.Add((frame, machine.DisplayEnabled && machine.Peek(phase) >= 2, ShownPieces(machine).Count != 0));
            if (waitFrame is null && machine.Peek(phase) == 4) waitFrame = frame;
        }

        var beforeWait = frames.Count(entry => entry.Stage2 && entry.Frame < waitFrame);
        Assert.True(beforeWait >= 2, $"Stage2 displays {beforeWait} frames before its first frame wait: the test no longer shows the frames before it.");
        var shown = frames.Where(entry => entry.Stage2 && entry.ShowsSprite).Select(entry => entry.Frame).ToArray();
        Assert.True(shown.Length == 0, $"Frames {string.Join(", ", shown)} after the request show Stage1's crawler on Stage2.");
        Assert.Equal(0, machine.ResetCount);
    }
}
