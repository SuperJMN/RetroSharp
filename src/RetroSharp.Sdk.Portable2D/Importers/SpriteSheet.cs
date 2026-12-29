namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core.Imaging;

/// <summary>
/// The pixels of a sprite asset, as every target receives them before it plans palettes: frames of opaque RGB pixels
/// (null where transparent), with the pixel count of every color for the palette plan. A target reads no sprite file:
/// <see cref="SpriteArt"/> gives it the sheet of each asset.
/// </summary>
public sealed record SpriteSheet(
    string Symbol,
    string Name,
    string SourcePath,
    int FrameWidth,
    int FrameHeight,
    IReadOnlyList<PaletteRgb?[,]> Frames,
    IReadOnlyDictionary<PaletteRgb, int> ColorCounts)
{
    // A pixel at least half opaque shows; hardware sprites have no partial transparency.
    private const int OpaqueAlpha = 128;

    /// <summary>
    /// The box a draw places and flips: the frame itself, or, in the explicit layout form, a logical
    /// box whose origin sits at <see cref="SpriteSheetBox.OriginX"/>, <see cref="SpriteSheetBox.OriginY"/> inside the source frame.
    /// </summary>
    public SpriteSheetBox Box { get; init; } = new(FrameWidth, FrameHeight, 0, 0);

    /// <summary>
    /// Whether the asset is declared in the explicit layout form, or marks its box in its Aseprite file, for which the
    /// Game Boy and the NES list the hardware sprites of each frame instead of giving every frame the same ones.
    /// </summary>
    public bool HasExplicitLayout { get; init; }

    /// <summary>The animations the file names, in its order; none in a PNG.</summary>
    public IReadOnlyList<SpriteTag> Tags { get; init; } = [];

    /// <summary>
    /// The sheet of the PNG at <paramref name="path"/>: whole frames of this size side by side, or one frame the size of
    /// the image without one.
    /// </summary>
    public static SpriteSheet Read(string symbol, string name, string path, int? frameWidth = null, int? frameHeight = null)
    {
        var image = PngImage.Read(path);
        return Cut(symbol, name, path, image, frameWidth ?? image.Width, frameHeight ?? image.Height);
    }

    internal static SpriteSheet Cut(string symbol, string name, string path, PngImage image, int frameWidth, int frameHeight) =>
        Of(symbol, name, path, frameWidth, frameHeight, image.Width / frameWidth, (frame, x, y) =>
        {
            var i = image.PixelOffset((frame * frameWidth) + x, y);
            var rgba = image.RgbaPixels;
            return (new PaletteRgb(rgba[i], rgba[i + 1], rgba[i + 2]), rgba[i + 3]);
        });

    /// <summary>The sheet of a file's frames, whose pixels <paramref name="pixel"/> gives by frame, column and row, with their alpha.</summary>
    internal static SpriteSheet Of(
        string symbol,
        string name,
        string path,
        int frameWidth,
        int frameHeight,
        int frameCount,
        Func<int, int, int, (PaletteRgb Color, byte Alpha)> pixel)
    {
        var frames = new List<PaletteRgb?[,]>();
        var counts = new Dictionary<PaletteRgb, int>();
        for (var frame = 0; frame < frameCount; frame++)
        {
            var pixels = new PaletteRgb?[frameHeight, frameWidth];
            for (var y = 0; y < frameHeight; y++)
            {
                for (var x = 0; x < frameWidth; x++)
                {
                    var (color, alpha) = pixel(frame, x, y);
                    if (alpha < OpaqueAlpha) continue;
                    pixels[y, x] = color;
                    counts[color] = counts.GetValueOrDefault(color) + 1;
                }
            }

            frames.Add(pixels);
        }

        return new SpriteSheet(symbol, name, path, frameWidth, frameHeight, frames, counts);
    }

    /// <summary>
    /// The frames as rows of color indexes, a digit for each pixel: the entry <paramref name="entryOf"/> gives its color,
    /// or '0' where it is transparent.
    /// </summary>
    public List<List<string>> Indexed(Func<PaletteRgb, int> entryOf) =>
        [.. Frames.Select(pixels => Enumerable.Range(0, FrameHeight)
            .Select(y => string.Create(FrameWidth, 0, (row, _) =>
            {
                for (var x = 0; x < row.Length; x++)
                {
                    row[x] = (char)('0' + (pixels[y, x] is { } color ? entryOf(color) : 0));
                }
            }))
            .ToList())];
}

/// <summary>A sprite's logical box and where its origin sits in each source frame.</summary>
public readonly record struct SpriteSheetBox(int Width, int Height, int OriginX, int OriginY);

/// <summary>
/// An animation a sprite's file names: the frames of the sheet it holds, in the direction it plays, and the drawings it
/// plays in order, each by its frame and the milliseconds it shows, the way back of a ping-pong one included.
/// </summary>
public sealed record SpriteTag(string Name, SdkPluginAnimationRepeat Repeat, IReadOnlyList<int> Poses, IReadOnlyList<(int Frame, int Milliseconds)> Drawings)
{
    /// <summary>Each file of the character and how many frames this tag holds there.</summary>
    public IReadOnlyList<(string File, int Poses)> Files { get; init; } = [];

    public long Milliseconds => Drawings.Sum(drawing => (long)drawing.Milliseconds);
}
