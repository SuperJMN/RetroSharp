namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// One clipping rule on every target (#1685): a sprite piece shows where its coordinate puts it, read
/// as a signed word on both axes and a byte coordinate as 0..255, and a piece off the screen is hidden,
/// never brought back at the opposite edge. A 16x16 box is drawn from byte coordinates carried past 255
/// to the right and to the bottom, from words far past either edge whose low byte alone would lie on
/// the screen, half past each edge, and from a constant. Each target reads its sprite table and passes
/// it here with its screen size.
/// </summary>
internal static class SpriteClippingScenario
{
    private const int Size = 16;

    public static string Source => """
        import RetroSharp.Portable2D;

        SpriteAsset Box = Sprite.Asset("box.png", 16, 16);

        void Main() {
            Video.Init();
            u8 byteX = 250;
            u8 byteY = 250;
            i16 farX = 296;
            i16 farY = -216;
            i16 leftX = -8;
            i16 rightX = Viewport.Width - 8;
            i16 bottomY = Viewport.Height - 8;
            while (true) {
                Sprite.Draw(Box, byteX, 24, 0);
                Sprite.Draw(Box, 24, byteY, 0);
                Sprite.Draw(Box, farX, 48, 0);
                Sprite.Draw(Box, 64, farY, 0);
                Sprite.Draw(Box, leftX, 72, 0);
                Sprite.Draw(Box, rightX, 96, 0);
                Sprite.Draw(Box, 96, bottomY, 0);
                Sprite.Draw(Box, 250, 120, 0);
                Video.WaitVBlank();
            }
        }
        """;

    /// <summary>A directory of its own holding the box, a solid 16x16 sprite, to compile <see cref="Source"/> from.</summary>
    public static string AssetDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-sprite-clipping", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        TestPng.Write(Path.Combine(directory, "box.png"), Size, Size, (_, _) => (255, 255, 255, 255));
        return directory;
    }

    /// <summary>
    /// Checks the 8x8 cells a target's sprite table shows against the draws on a screen of
    /// <paramref name="width"/> by <paramref name="height"/>: every pixel a sprite shows lies inside a
    /// draw, and every 8x8 cell of a draw that lies whole on the screen shows. A target may hide a piece
    /// partly past an edge that it cannot show in part.
    /// </summary>
    public static void AssertShowsOnlyThePiecesOnTheScreen(string target, int width, int height, IReadOnlyList<ShownCell> table)
    {
        (int X, int Y)[] draws =
        [
            (250, 24), (24, 250), (296, 48), (64, -216), (-8, 72), (width - 8, 96), (96, height - 8), (250, 120),
        ];
        bool OnScreen(int x, int y) => x >= 0 && x < width && y >= 0 && y < height;
        bool Drawn(int x, int y) => draws.Any(draw => x >= draw.X && x < draw.X + Size && y >= draw.Y && y < draw.Y + Size);
        var shown = table
            .SelectMany(cell => Enumerable.Range(cell.X, 8)
                .SelectMany(x => Enumerable.Range(cell.Y, 8).Select(y => (X: x, Y: y))))
            .Where(pixel => OnScreen(pixel.X, pixel.Y))
            .ToHashSet();

        var stray = shown.Where(pixel => !Drawn(pixel.X, pixel.Y)).Order().ToList();
        Assert.True(
            stray.Count == 0,
            $"{target} shows sprite pixels where no draw lies, first at {(stray.Count == 0 ? "" : stray[0].ToString())}: a piece off the screen came back at the opposite edge.");

        var missing = draws
            .SelectMany(draw => new[] { (draw.X, draw.Y), (draw.X + 8, draw.Y), (draw.X, draw.Y + 8), (draw.X + 8, draw.Y + 8) })
            .Where(cell => OnScreen(cell.Item1, cell.Item2) && OnScreen(cell.Item1 + 7, cell.Item2 + 7))
            .Where(cell => !Enumerable.Range(0, 64).All(index => shown.Contains((cell.Item1 + (index % 8), cell.Item2 + (index / 8)))))
            .ToList();
        Assert.True(
            missing.Count == 0,
            $"{target} hides the cells at {string.Join(" ", missing)}, which lie whole on the screen.");
    }

    /// <summary>
    /// A program with a two-row HUD that draws single-piece and multi-piece (16x32) sprites around
    /// <c>Viewport.Height</c> through constants, <c>i16</c> and <c>u8</c> variables, <c>Sprite.Draw</c>,
    /// <c>Sprite.DrawTransformed</c>, and <c>Sprite.DrawWorld</c> (repeated multi-piece draws exercise the NES's
    /// shared sprite subroutines on both byte and word paths). Every piece whose top starts at or below
    /// <c>Viewport.Height</c> must be hidden, while pieces starting at <c>Viewport.Height - 1</c> or above must show
    /// (#3394).
    /// </summary>
    public static string HudSource => """
        import RetroSharp.Portable2D;

        FontAsset Ui = Font.Asset("font.png", "AB");
        SpriteAsset Dot = Sprite.Asset("dot.png", 8, 8);
        SpriteAsset Tall = Sprite.Asset("tall.png", 16, 32);

        void Main() {
            Video.Init();
            Hud.Print(Ui, 0, 0, "A");
            Hud.Print(Ui, 0, 1, "B");
            i16 wordShown = Viewport.Height - 1;
            i16 wordHidden = Viewport.Height;
            i16 wordStraddle = Viewport.Height - 16;
            i16 wordX1 = 96;
            i16 wordX2 = 112;
            u8 byteShown = Viewport.Height - 1;
            u8 byteHidden = Viewport.Height;
            u8 byteStraddle = Viewport.Height - 16;
            u8 byteWrap = 250;
            u8 byteX1 = 64;
            u8 byteX2 = 80;
            while (true) {
                // Inline constant, i16 and u8 draws at Viewport.Height - 1 (shown) and Viewport.Height (hidden).
                Sprite.Draw(Dot, 0, Viewport.Height - 1, 0);
                Sprite.Draw(Dot, 8, Viewport.Height, 0);
                Sprite.Draw(Dot, 16, wordShown, 0);
                Sprite.Draw(Dot, 24, wordHidden, 0);
                Sprite.Draw(Dot, 32, byteShown, 0);
                Sprite.Draw(Dot, 40, byteHidden, 0);

                // Inline u8 multi-piece draw straddling the HUD boundary and carrying past 255.
                Sprite.DrawTransformed(Tall, 48, byteStraddle, 0, false, false);
                Sprite.DrawTransformed(Tall, 128, byteWrap, 0, false, false);

                // Repeated u8 multi-piece draws (shared byte subroutine on NES).
                Sprite.Draw(Tall, byteX1, byteStraddle, 0);
                Sprite.Draw(Tall, byteX2, byteHidden, 0);

                // Repeated i16 multi-piece draws (shared word subroutine on NES).
                Sprite.DrawWorld(Tall, wordX1, wordStraddle, 0);
                Sprite.DrawWorld(Tall, wordX2, wordShown, 0);

                Video.WaitVBlank();
            }
        }
        """;

    /// <summary>A directory holding the font and solid 8x8 and 16x32 sprites for <see cref="HudSource"/>.</summary>
    public static string HudAssetDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-sprite-hud-clipping", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        TestPng.Write(Path.Combine(directory, "font.png"), 16, 8, (_, _) => (255, 255, 255, 255));
        TestPng.Write(Path.Combine(directory, "dot.png"), 8, 8, (_, _) => (255, 255, 255, 255));
        TestPng.Write(Path.Combine(directory, "tall.png"), 16, 32, (_, _) => (255, 255, 255, 255));
        return directory;
    }

    /// <summary>
    /// Checks <see cref="HudSource"/>'s published sprite table against a playfield of <paramref name="playfieldHeight"/>
    /// pixels: no hardware piece starts at or below <paramref name="playfieldHeight"/>, every expected playfield piece
    /// (including pieces straddling <paramref name="playfieldHeight"/> - 1) shows, and every hidden draw shows nothing.
    /// </summary>
    public static void AssertHidesPiecesStartingInTheHud(string target, int playfieldHeight, IReadOnlyList<ShownCell> table)
    {
        // Each hardware sprite's top line (an 8x16 Game Boy piece reports two 8x8 cells with the same Slot).
        var pieces = table
            .GroupBy(cell => cell.Slot)
            .Select(slot => (X: slot.First().X, TopY: slot.Min(cell => cell.Y)))
            .ToArray();

        var inHud = pieces.Where(piece => piece.TopY >= playfieldHeight).Order().ToArray();
        Assert.True(
            inHud.Length == 0,
            $"{target} shows {inHud.Length} sprite piece(s) starting in the HUD rows (playfieldHeight={playfieldHeight}), first at {inHud.FirstOrDefault()}.");

        // Every draw that starts inside the playfield must show its pieces at the expected top coordinates.
        (int X, int TopY)[] expectedShown =
        [
            (0, playfieldHeight - 1),
            (16, playfieldHeight - 1),
            (32, playfieldHeight - 1),
            (48, playfieldHeight - 16), (56, playfieldHeight - 16),
            (64, playfieldHeight - 16), (72, playfieldHeight - 16),
            (96, playfieldHeight - 16), (104, playfieldHeight - 16),
            (112, playfieldHeight - 1), (120, playfieldHeight - 1),
        ];
        var pieceSet = pieces.ToHashSet();
        var missing = expectedShown.Where(expected => !pieceSet.Contains(expected)).ToArray();
        Assert.True(
            missing.Length == 0,
            $"{target} hid expected playfield piece(s) {string.Join(" ", missing)} (playfieldHeight={playfieldHeight}).");

        // Columns reserved exclusively for hidden draws (x=8, 24, 40, 80, 88, 128, 136) must show nothing.
        int[] hiddenColumns = [8, 24, 40, 80, 88, 128, 136];
        var stray = pieces.Where(piece => hiddenColumns.Contains(piece.X)).Order().ToArray();
        Assert.True(
            stray.Length == 0,
            $"{target} showed sprite piece(s) for draws that should be hidden: {string.Join(" ", stray)}.");
    }
}
