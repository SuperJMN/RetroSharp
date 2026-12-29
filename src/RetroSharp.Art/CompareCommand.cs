namespace RetroSharp.Art;

using RetroSharp.Sdk.Portable2D;

/// <summary><c>compare</c>: the frames of two files that look different, with their boxes in the same place.</summary>
internal static class CompareCommand
{
    public static int Run(Arguments arguments, TextWriter output)
    {
        var (a, b) = (Selection.Of(arguments, arguments.Files[0]), Selection.Of(arguments, arguments.Files[1]));
        foreach (var selection in new[] { a, b }) DrawCommand.RequireFaithful(selection);
        var both = Math.Min(a.Frames.Count, b.Frames.Count);
        var frames = Enumerable.Range(0, both).Select(index => Difference(a.Sheet, a.Frames[index], b.Sheet, b.Frames[index])).OfType<object>().ToArray();
        var sameSize = (a.Sheet.Box.Width, a.Sheet.Box.Height) == (b.Sheet.Box.Width, b.Sheet.Box.Height);
        var same = frames.Length == 0 && a.Frames.Count == b.Frames.Count && sameSize;
        Json.Write(output, new
        {
            Same = same,
            Files = new[] { a, b }.Select(selection => new
            {
                File = Path.GetFileName(selection.File.SourcePath),
                Canvas = Json.Canvas(selection.File),
                Box = Json.Box(selection.File),
                Frames = selection.Frames.Count,
            }),
            Compared = both,
            Frames = frames,
            OnlyInFirst = a.Frames.Skip(both).Select(frame => frame + 1),
            OnlyInSecond = b.Frames.Skip(both).Select(frame => frame + 1),
        });
        return same ? Program.Done : Program.Found;
    }

    // The rectangle that holds every pixel that differs, from the boxes' corner.
    private static object? Difference(SpriteSheet a, int frameA, SpriteSheet b, int frameB)
    {
        var differ = new List<(int X, int Y)>();
        var (left, top) = (Math.Min(-a.Box.OriginX, -b.Box.OriginX), Math.Min(-a.Box.OriginY, -b.Box.OriginY));
        var (right, bottom) = (Math.Max(a.FrameWidth - a.Box.OriginX, b.FrameWidth - b.Box.OriginX), Math.Max(a.FrameHeight - a.Box.OriginY, b.FrameHeight - b.Box.OriginY));
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                if (At(a, frameA, x, y) != At(b, frameB, x, y)) differ.Add((x, y));
            }
        }

        if (differ.Count == 0) return null;
        var (minX, minY) = (differ.Min(pixel => pixel.X), differ.Min(pixel => pixel.Y));
        return new
        {
            Frame = frameA + 1,
            OtherFrame = frameB == frameA ? (int?)null : frameB + 1,
            Pixels = differ.Count,
            X = minX,
            Y = minY,
            Width = differ.Max(pixel => pixel.X) - minX + 1,
            Height = differ.Max(pixel => pixel.Y) - minY + 1,
        };
    }

    private static PaletteRgb? At(SpriteSheet sheet, int frame, int x, int y)
    {
        var (column, row) = (x + sheet.Box.OriginX, y + sheet.Box.OriginY);
        return column >= 0 && row >= 0 && column < sheet.FrameWidth && row < sheet.FrameHeight ? sheet.Frames[frame][row, column] : null;
    }
}
