namespace RetroSharp.Core.Imaging;

// Produces target-neutral 8x8 color patterns from a tileset image. A source tileset
// tile is downscaled to (tilesWide*8 x tilesHigh*8) and each output pixel is the
// average opaque RGB of the source pixels it covers, or Transparent when it covers
// none. These canonical patterns are the shared logical tile unit: the palette plan
// chooses each color's palette entry, and each target encodes the entries into its
// own tile byte format.
public static class CanonicalTileGenerator
{
    public const int Transparent = -1;

    // Returns tilesWide*tilesHigh canonical patterns (row-major int[64] of 0xRRGGBB
    // colors or Transparent), one per 8x8 cell, for the tileset tile localId. A tile the
    // image does not hold is an error at the tileset's declaration, `at`.
    public static IReadOnlyList<int[]> BuildTiles(
        PngImage image,
        int localId,
        int tileCount,
        int columns,
        int tileWidth,
        int tileHeight,
        int tilesWide,
        int tilesHigh,
        SourceSpan at)
    {
        if (localId < 0 || localId >= tileCount)
        {
            throw new InternalCompilerError($"Tile id {localId} is outside a tileset of {tileCount} tiles, which the importer has checked.");
        }

        var sourceX = localId % columns * tileWidth;
        var sourceY = localId / columns * tileHeight;
        if (sourceX + tileWidth > image.Width || sourceY + tileHeight > image.Height)
        {
            throw Diagnostics.Error(at, DiagnosticCodes.ResourceContentInvalid, $"Tile id {localId} lies outside the tileset image, which is {image.Width}x{image.Height} pixels.");
        }

        var targetPixelWidth = tilesWide * 8;
        var targetPixelHeight = tilesHigh * 8;
        var tiles = new List<int[]>(tilesWide * tilesHigh);
        for (var tileY = 0; tileY < tilesHigh; tileY++)
        {
            for (var tileX = 0; tileX < tilesWide; tileX++)
            {
                var pattern = new int[64];
                for (var outY = 0; outY < 8; outY++)
                {
                    var targetY = tileY * 8 + outY;
                    var yStart = sourceY + targetY * tileHeight / targetPixelHeight;
                    var yEnd = sourceY + Math.Min(tileHeight, Math.Max((targetY + 1) * tileHeight / targetPixelHeight, targetY * tileHeight / targetPixelHeight + 1));
                    for (var outX = 0; outX < 8; outX++)
                    {
                        var targetX = tileX * 8 + outX;
                        var xStart = sourceX + targetX * tileWidth / targetPixelWidth;
                        var xEnd = sourceX + Math.Min(tileWidth, Math.Max((targetX + 1) * tileWidth / targetPixelWidth, targetX * tileWidth / targetPixelWidth + 1));
                        pattern[outY * 8 + outX] = AverageColor(image, xStart, xEnd, yStart, yEnd);
                    }
                }

                tiles.Add(pattern);
            }
        }

        return tiles;
    }

    private static int AverageColor(PngImage image, int xStart, int xEnd, int yStart, int yEnd)
    {
        var totalR = 0;
        var totalG = 0;
        var totalB = 0;
        var count = 0;
        for (var y = yStart; y < yEnd; y++)
        {
            for (var x = xStart; x < xEnd; x++)
            {
                var offset = image.PixelOffset(x, y);
                if (image.RgbaPixels[offset + 3] < 128)
                {
                    continue;
                }

                totalR += image.RgbaPixels[offset];
                totalG += image.RgbaPixels[offset + 1];
                totalB += image.RgbaPixels[offset + 2];
                count++;
            }
        }

        if (count == 0)
        {
            return Transparent;
        }

        return (totalR / count << 16) | (totalG / count << 8) | (totalB / count);
    }
}
