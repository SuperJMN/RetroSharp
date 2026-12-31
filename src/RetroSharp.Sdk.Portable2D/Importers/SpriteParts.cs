namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;

/// <summary>
/// The frames of a character as the drawings of its parts, for a target that draws them apart instead of storing each
/// frame whole: every frame of the sheet, the file's own and those two animations make (<see cref="AsepriteOver"/>),
/// names the drawings it shows from back to front. A drawing is the layers of one part that lie together in a frame,
/// flattened and cut to its opaque pixels, and equal ones are one, wherever each frame places them.
/// </summary>
/// <param name="Drawings">Each distinct drawing.</param>
/// <param name="Frames">The drawings of each frame of the sheet and where each goes in the canvas, from the back.</param>
/// <param name="SamePicture">
/// Whether the drawings, one over another, show the pixels of the flattened frames. They do not where a translucent
/// pixel of a part lies over another part, which the flattened frame mixes.
/// </param>
public sealed record SpriteParts(IReadOnlyList<SpritePartDrawing> Drawings, IReadOnlyList<IReadOnlyList<SpritePartPlace>> Frames, bool SamePicture)
{
    /// <summary>
    /// The parts of <paramref name="frames"/>, whose flattened pictures are <paramref name="sheet"/>'s: the cels of each
    /// frame that <paramref name="shown"/> chooses, in their order, on a canvas of the sheet's size.
    /// </summary>
    internal static SpriteParts Of(SpriteSheet sheet, IReadOnlyList<AsepriteFrame> frames, Func<AsepriteLayer, bool> shown)
    {
        var (width, height) = (sheet.FrameWidth, sheet.FrameHeight);
        var drawings = new List<SpritePartDrawing>();
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        var same = true;
        var places = frames.Select((frame, index) =>
        {
            var seen = new PaletteRgb?[height, width];
            var placed = new List<SpritePartPlace>();
            foreach (var run in Runs(frame.Cels.Where(cel => shown(cel.Layer))))
            {
                var pixels = SpriteSheet.Opaque(AsepriteFile.Flatten(run, width, height), width, height);
                if (Trimmed(pixels) is not var (x, y, drawing)) continue;
                var key = drawing.Key();
                if (!numbers.TryGetValue(key, out var number))
                {
                    numbers.Add(key, number = drawings.Count);
                    drawings.Add(drawing);
                }

                placed.Add(new SpritePartPlace(number, x, y));
                for (var row = 0; row < height; row++)
                {
                    for (var column = 0; column < width; column++)
                    {
                        seen[row, column] = pixels[row, column] ?? seen[row, column];
                    }
                }
            }

            same &= Enumerable.Range(0, height).All(row => Enumerable.Range(0, width).All(column => seen[row, column] == sheet.Frames[index][row, column]));
            return (IReadOnlyList<SpritePartPlace>)placed;
        }).ToArray();
        return new SpriteParts(drawings, places, same);
    }

    // The cels of one part that no other part comes between, as one drawing: a part may lie both behind and before another.
    private static IEnumerable<IReadOnlyList<AsepriteCel>> Runs(IEnumerable<AsepriteCel> cels)
    {
        var run = new List<AsepriteCel>();
        foreach (var cel in cels)
        {
            if (run.Count > 0 && run[0].Layer.Part != cel.Layer.Part)
            {
                yield return run;
                run = [];
            }

            run.Add(cel);
        }

        if (run.Count > 0) yield return run;
    }

    private static (int X, int Y, SpritePartDrawing Drawing)? Trimmed(PaletteRgb?[,] pixels)
    {
        var (height, width) = (pixels.GetLength(0), pixels.GetLength(1));
        var opaque = (from y in Enumerable.Range(0, height) from x in Enumerable.Range(0, width) where pixels[y, x] is not null select (x, y)).ToArray();
        if (opaque.Length == 0) return null;
        var (left, top) = (opaque.Min(at => at.x), opaque.Min(at => at.y));
        var cut = new PaletteRgb?[opaque.Max(at => at.y) - top + 1, opaque.Max(at => at.x) - left + 1];
        foreach (var (x, y) in opaque) cut[y - top, x - left] = pixels[y, x];
        return (left, top, new SpritePartDrawing(cut));
    }
}

/// <summary>A drawing of a part: its opaque pixels by row and column, null where transparent, with none of them left out at an edge.</summary>
public sealed record SpritePartDrawing(PaletteRgb?[,] Pixels)
{
    public int Width => Pixels.GetLength(1);

    public int Height => Pixels.GetLength(0);

    internal string Key() =>
        $"{Width}x{Height}:" + string.Concat(Pixels.Cast<PaletteRgb?>().Select(pixel => pixel is { } color ? $"{color.R:x2}{color.G:x2}{color.B:x2}" : "-"));
}

/// <summary>A drawing in a frame: its number among <see cref="SpriteParts.Drawings"/> and where its corner goes in the canvas.</summary>
public readonly record struct SpritePartPlace(int Drawing, int X, int Y);
