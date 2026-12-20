using RetroSharp.Core.Imaging;
using RetroSharp.Sdk.Portable2D;

using RetroSharp.GameBoy;

namespace RetroSharp.Sdk.Portable2D.GameBoy;

internal static class GameBoyPngSpriteSheet
{
    public static (int Width, int Height) Dimensions(string path)
    {
        var image = PngImage.Read(path);
        return (image.Width, image.Height);
    }

    /// <summary>The frames of a sheet planned as one set, whose colors keep one entry across its frames.</summary>
    public static GameBoyPngSprite ReadSheet(string path, int frameWidth, int frameHeight) =>
        Read(path, frameWidth, frameHeight, useFrameLocalPalette: false);

    /// <summary>The frames of a sheet each planned on its own.</summary>
    public static GameBoyPngSprite ReadFrameLocal(string path, int frameWidth, int frameHeight) =>
        Read(path, frameWidth, frameHeight, useFrameLocalPalette: true);

    private static GameBoyPngSprite Read(
        string path,
        int frameWidth,
        int frameHeight,
        bool useFrameLocalPalette)
    {
        SpriteSheetFrames.RequirePositiveFrameSize(frameWidth, frameHeight);
        var image = PngImage.Read(path);
        var frameCount = SpriteSheetFrames.Count(path, image.Width, image.Height, frameWidth, frameHeight);

        var frames = new List<GameBoyPngSpriteFrame>();
        var sets = PaletteSets(image, frameCount, frameWidth, frameHeight, useFrameLocalPalette);
        var plan = PalettePlan.Create(GameBoyPalettePlan.Profile, sets);
        var tones = new GameBoyObjectTones();
        foreach (var set in sets)
        {
            var assignment = plan.AssignmentFor(set.Id);
            foreach (var (color, pixels) in set.Colors)
            {
                tones.Add(assignment.Colors[color].Entry, color, pixels);
            }
        }

        for (var frameIndex = 0; frameIndex < frameCount; frameIndex++)
        {
            var frame = new List<string>();
            var occupied = new bool[frameWidth * frameHeight];
            var frameStartX = frameIndex * frameWidth;
            var assignment = plan.AssignmentFor(useFrameLocalPalette ? FrameSetId(frameIndex) : SheetSetId);
            for (var y = 0; y < frameHeight; y++)
            {
                var row = new char[frameWidth];
                for (var x = 0; x < frameWidth; x++)
                {
                    var sourceIndex = y * image.Width + frameStartX + x;
                    var occupiedPixel = IsOccupied(image, sourceIndex, useFrameLocalPalette);
                    row[x] = occupiedPixel
                        ? (char)('0' + assignment.Colors[PaletteRgb.FromKey(RgbKey(image, sourceIndex))].Entry)
                        : '0';
                    occupied[y * frameWidth + x] = occupiedPixel;
                }

                frame.Add(new string(row));
            }

            frames.Add(new GameBoyPngSpriteFrame(frame, occupied, frameWidth, frameHeight));
        }

        return new GameBoyPngSprite(frames, tones);
    }

    private const string SheetSetId = "sheet";

    private static string FrameSetId(int frame) => $"frame {frame}";

    // Frame-local palettes plan each frame on its own; the legacy sheet path plans the whole sheet's
    // legacy-opaque colors as one set.
    private static IReadOnlyList<PaletteColorSet> PaletteSets(
        PngImage image,
        int frameCount,
        int frameWidth,
        int frameHeight,
        bool useFrameLocalPalette)
    {
        if (!useFrameLocalPalette)
        {
            return [GameBoyPalettePlan.ColorSet(
                SheetSetId,
                PaletteKind.Sprite,
                Enumerable.Range(0, image.Width * image.Height)
                    .Where(index => IsOccupied(image, index, useFrameLocalPalette: false))
                    .Select(index => RgbKey(image, index)))];
        }

        return Enumerable.Range(0, frameCount)
            .Select(frame => GameBoyPalettePlan.ColorSet(
                FrameSetId(frame),
                PaletteKind.Sprite,
                Enumerable.Range(0, frameWidth * frameHeight)
                    .Select(index => (index / frameWidth * image.Width) + (frame * frameWidth) + (index % frameWidth))
                    .Where(sourceIndex => IsOccupied(image, sourceIndex, useFrameLocalPalette: true))
                    .Select(sourceIndex => RgbKey(image, sourceIndex))))
            .ToArray();
    }

    // Frame-local palettes take every pixel with any alpha; the legacy sheet path only those at least half opaque.
    private static bool IsOccupied(PngImage image, int pixel, bool useFrameLocalPalette)
    {
        var alpha = image.RgbaPixels[pixel * 4 + 3];
        return useFrameLocalPalette ? alpha != 0 : alpha >= 128;
    }

    private static int RgbKey(PngImage image, int pixel) =>
        image.RgbaPixels[pixel * 4] << 16 | image.RgbaPixels[pixel * 4 + 1] << 8 | image.RgbaPixels[pixel * 4 + 2];
}

internal sealed record GameBoyPngSpriteFrame(
    List<string> Rows,
    bool[] Opaque,
    int Width,
    int Height)
{
    public bool IsOpaque(int x, int y) => Opaque[y * Width + x];
}

/// <summary>A sprite sheet's frames, and what its pixels lose in each shade an object palette may show them in.</summary>
internal sealed record GameBoyPngSprite(List<GameBoyPngSpriteFrame> Frames, GameBoyObjectTones Tones);
