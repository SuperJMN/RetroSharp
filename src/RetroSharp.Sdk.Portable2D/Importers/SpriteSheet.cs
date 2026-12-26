namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Core.Imaging;

/// <summary>
/// A sprite sheet read from its PNG before palettes are planned: frames of opaque RGB pixels
/// (null where transparent), with the pixel count of every color for the palette plan.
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
    /// <summary>
    /// The box a draw places and flips: the frame itself, or, in the explicit layout form, a logical
    /// box whose origin sits at <see cref="OriginX"/>, <see cref="OriginY"/> inside the source frame.
    /// </summary>
    public SpriteSheetLayout Layout { get; init; } = new(FrameWidth, FrameHeight, 0, 0);

    public static PaletteRgb? Pixel(PngImage image, int x, int y, int alphaThreshold = 128)
    {
        int i = image.PixelOffset(x, y);
        var rgba = image.RgbaPixels;
        return rgba[i + 3] < alphaThreshold ? null : new PaletteRgb(rgba[i], rgba[i + 1], rgba[i + 2]);
    }

    public static SpriteSheet Read(string target, string symbol, string name, string path, int? frameWidth, int? frameHeight)
    {
        if (!File.Exists(path))
        {
            throw ResourceFiles.Error(path, DiagnosticCodes.ResourceFileInvalid, $"{target} sprite asset file '{path}' does not exist.");
        }

        var image = PngImage.Read(path);
        var width = frameWidth ?? image.Width;
        var height = frameHeight ?? image.Height;
        if (width <= 0 || height <= 0 || image.Width % width != 0 || image.Height % height != 0)
        {
            throw ResourceFiles.Error(
                path,
                DiagnosticCodes.ResourceContentInvalid,
                $"{target} sprite asset '{name}' frames of {width}x{height} do not tile its {image.Width}x{image.Height} image.");
        }

        var frames = new List<PaletteRgb?[,]>();
        var counts = new Dictionary<PaletteRgb, int>();
        for (var top = 0; top < image.Height; top += height)
        {
            for (var left = 0; left < image.Width; left += width)
            {
                var pixels = new PaletteRgb?[height, width];
                for (var y = 0; y < height; y++)
                {
                    for (var x = 0; x < width; x++)
                    {
                        if (Pixel(image, left + x, top + y) is not { } color) continue;
                        pixels[y, x] = color;
                        counts[color] = counts.GetValueOrDefault(color) + 1;
                    }
                }

                frames.Add(pixels);
            }
        }

        return new SpriteSheet(symbol, name, path, width, height, frames, counts);
    }

    public static SpriteSheet Read(
        string target,
        SdkPluginSpriteAssetResourceDeclaration declaration,
        string path,
        SdkPluginSpriteAssetMetadata metadata)
    {
        var sprite = declaration.Descriptor;
        var source = Read(target,
            declaration.Handle.Symbol,
            declaration.Handle.Name,
            path,
            sprite.SourceFrameWidth,
            sprite.SourceFrameHeight);
        if (sprite.HasExplicitLayout)
        {
            // The explicit layout form names the logical box and its origin inside each source frame; the SDK binds
            // the four layout values together.
            source = source with
            {
                Layout = new SpriteSheetLayout(
                    sprite.LogicalWidth!.Value,
                    sprite.LogicalHeight!.Value,
                    sprite.LogicalOriginX!.Value,
                    sprite.LogicalOriginY!.Value),
            };
        }

        if (source.Layout.Width != metadata.LogicalWidth || source.Layout.Height != metadata.LogicalHeight || source.Frames.Count != metadata.FrameCount)
        {
            throw new InternalCompilerError(
                $"{target} sprite asset '{sprite.DisplayName}' decoded geometry disagrees with the Portable2D interpretation.");
        }

        return source;
    }
}

/// <summary>A sprite's logical box and where its origin sits in each source frame.</summary>
public readonly record struct SpriteSheetLayout(int Width, int Height, int OriginX, int OriginY);
