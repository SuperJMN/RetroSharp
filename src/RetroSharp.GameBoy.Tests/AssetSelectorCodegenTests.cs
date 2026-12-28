namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// What a program does with asset selectors (#1445), run on the Game Boy: a selector that was never
/// assigned holds the first declared handle, assignment through a parameter and a copy keep the handle,
/// == and != compare handles, a local declared in a for and assigned in its step holds what the step assigns, and
/// Music.Play on a selector plays the track it holds.
/// </summary>
public sealed class AssetSelectorCodegenTests
{
    private const string Program = """
        import RetroSharp.Portable2D;

        MusicAsset First = Music.Asset("managed-audio/theme.vgz");
        MusicAsset Second = Music.Asset("platformer-assets/music/runner.vgz");

        struct Jukebox { MusicAsset music; }

        inline bool IsSecond(MusicAsset theme) => theme == Second;

        void Pick(ref Jukebox box, MusicAsset theme) { box.music = theme; }

        void Main()
        {
            u8 done = 0;
            u8 startsFirst = 0;
            u8 picked = 0;
            u8 second = 0;
            Jukebox box;
            if (box.music == First) { startsFirst = 1; }
            Pick(ref box, CHOSEN);
            MusicAsset copy = box.music;
            if (copy != First) { picked = 1; }
            if (IsSecond(copy)) { second = 1; }
            u8 turns = 0;
            for (MusicAsset turn = First; turns < 3; turn = Second) { if (turn == Second) { turns = 5; } turns += 1; }
            Audio.Init();
            Music.Play(copy);
            done = 1;
            Video.WaitVBlank();
            Music.Play(Second);
            done = 2;
            while (true) { Video.WaitVBlank(); Audio.Update(); }
        }
        """;

    [Fact]
    public void A_selector_holds_the_handle_it_was_given_and_plays_its_track()
    {
        var firstBuild = Build("First");
        var secondBuild = Build("Second");
        var first = GameBoyCodegenRun.Run(firstBuild);
        var second = GameBoyCodegenRun.Run(secondBuild);

        Assert.Equal(1, first.Value("startsFirst"));
        Assert.Equal(0, first.Value("picked"));
        Assert.Equal(0, first.Value("second"));
        Assert.Equal(1, second.Value("startsFirst"));
        Assert.Equal(1, second.Value("picked"));
        Assert.Equal(1, second.Value("second"));
        Assert.Equal(6, first.Value("turns"));

        // After the selector's track, each program plays Second by name: the selector that holds Second
        // started the same track, and the one that holds First another.
        var (firstBySelector, firstByName) = Tracks(first, firstBuild);
        var (secondBySelector, secondByName) = Tracks(second, secondBuild);
        Assert.True(firstBySelector != 0 && secondBySelector != 0, "No music started.");
        Assert.Equal(secondByName, secondBySelector);
        Assert.NotEqual(firstByName, firstBySelector);
    }

    private static (int BySelector, int ByName) Tracks(CodegenRun<GameBoyTestCpu> run, GameBoyRomBuildResult build)
    {
        var bySelector = MusicData(run, build);
        run.Machine.RunUntilWramEquals((ushort)run.Variables["done"].Address, 2);
        return (bySelector, MusicData(run, build));
    }

    private static GameBoyRomBuildResult Build(string chosen) =>
        ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(Program.Replace("CHOSEN", chosen, StringComparison.Ordinal), SharedAssets);

    private static int MusicData(CodegenRun<GameBoyTestCpu> run, GameBoyRomBuildResult build) =>
        run.Machine.Wram(build.RamAddress("audio.MusicDataPointerLow")) | run.Machine.Wram(build.RamAddress("audio.MusicDataPointerHigh")) << 8;

    private static string SharedAssets => TestRepository.Directory("samples/shared");
}
