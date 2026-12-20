namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// A timed scene (#1316): a `for` loop that waits for a frame on each pass moves a row of three
/// markers down one line per frame, and a counted loop inside it draws the row. The frame loop's
/// passes never share a frame, so the draw takes the inner loop's bands and every marker of the
/// row shows, on every target. Each target's tables after two consecutive frames are passed here.
/// </summary>
internal static class FrameLoopBandScenario
{
    public const int Top = 64;
    public static readonly int[] Columns = [24, 40, 56];

    public const string Source = """
        import RetroSharp.Portable2D;

        SpriteAsset Marker = Sprite.Asset("marker.png");

        void Main()
        {
            Video.Init();
            while (true)
            {
                for (u8 t in 0..60)
                {
                    for (u8 i in 0..3)
                    {
                        Sprite.Draw(Marker, 24 + i * 16, 64 + t, 0);
                    }

                    Video.WaitVBlank();
                }
            }
        }
        """;

    /// <summary>A directory of its own holding the 8x8 marker, to compile <see cref="Source"/> from.</summary>
    public static string AssetDirectory() => SpriteLineRotationScenario.AssetDirectory();

    /// <summary>Each frame's table shows the whole row, and the row moves between the frames.</summary>
    public static void AssertEveryPassShows(string target, IReadOnlyList<ShownCell> first, IReadOnlyList<ShownCell> second)
    {
        var rows = new[] { Row(target, first), Row(target, second) };
        Assert.True(rows[0] != rows[1], $"{target}: the row stayed on line {rows[0]}, so the frame loop no longer runs a pass per frame.");
    }

    private static int Row(string target, IReadOnlyList<ShownCell> table)
    {
        var markers = table.Where(sprite => sprite.Y >= Top && sprite.Y < Top + 60 && Columns.Contains(sprite.X)).ToList();
        var columns = markers.Select(sprite => sprite.X).Order().ToArray();
        Assert.True(
            columns.SequenceEqual(Columns) && markers.Select(sprite => sprite.Y).Distinct().Count() == 1,
            $"{target}: the table shows markers at {string.Join(", ", markers.Select(sprite => $"({sprite.X}, {sprite.Y})"))}, not one at each of x {string.Join(", ", Columns)} on one row: a pass overwrote another.");
        return markers[0].Y;
    }
}
