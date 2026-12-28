namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// A scrolling scene of <c>samples/pause-screen</c> under a camera that follows a walker: the game prints a line over
/// the scene outside the HUD, <c>WALK</c> optionally scrolls the camera over its cells, and a cover page prints over
/// the same cells before uncovering (#3950, #4788). Shared by the Master System, Game Gear, and Game Boy cover tests.
/// </summary>
internal static class SceneCoverPrintScenario
{
    public const string Program = """
        import RetroSharp.Portable2D;

        SceneAsset Zone = Scene.Load("assets/maps/zone.tmj");
        FontAsset Ui = Font.Asset("../shared/emberwick/assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

        // The zone's tileset names its tiles' kinds.
        enum TileKind { None, Chest, Bush, Heart, Gem }

        struct Walker : ICameraTarget
        {
            i16 x;
            i16 y;
            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct Probe : IGame
        {
            Walker walker;
            u8 frame;

            void Start()
            {
                walker.x = 290;
                walker.y = 226;
                Camera.Follow(walker);
            }

            void Update()
            {
                frame += 1;
                if (frame == 10) { Text.Print(Ui, 4, 2, "SIGN"); }
                if (frame > 12 && frame < 60) { WALK }
                if (frame == 200) { Scene.Cover(); Text.Print(Ui, 2, 2, "PAUSED"); }
                if (frame == 230) { Scene.Uncover(); }
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    public static string Source(string walk) => Program.Replace("WALK", walk, StringComparison.Ordinal);

    public static void AssertLineComesBackUnlessOverwritten<TPicture>(
        string walk,
        Action<string, int, Action> framesUntil,
        Func<bool> displayOn,
        Func<bool> showsPage,
        Func<int[]> lineCells,
        Func<TPicture> background,
        Action assertSafe)
    {
        framesUntil("game.frame", 9, () => { });
        var unprinted = background();
        var unprintedLine = lineCells();

        framesUntil("game.frame", 12, () => { });
        var line = lineCells();
        Assert.True(line.Zip(unprintedLine).All(cell => cell.First != cell.Second), "The printed line did not appear in the background map.");
        Assert.NotEqual(unprinted, background());

        framesUntil("game.frame", 198, () => { });
        var settled = background();
        framesUntil("game.frame", 199, () => { });
        var before = background();
        Assert.Equal(settled, before);
        Assert.True(
            walk.Length == 0 ? lineCells().SequenceEqual(line) : lineCells().Zip(line).All(cell => cell.First != cell.Second),
            "The camera's walk no longer decides whether its columns or rows write over the line's cells, so the run does not show a line kept or forgotten.");

        var pages = 0;
        var back = false;
        framesUntil("game.frame", 250, () =>
        {
            if (!displayOn())
            {
                return;
            }

            if (showsPage())
            {
                Assert.False(back, "The page shows again after the scene came back.");
                pages++;
                return;
            }

            // The scene: still the last picture before the cover, or back as it.
            Assert.Equal(before, background());
            back = pages != 0;
        });

        Assert.True(pages > 20, $"The page showed on {pages} frames, so the run does not cover the scene.");
        Assert.True(back, "The scene did not come back after the uncover.");
        assertSafe();
    }
}
