namespace RetroSharp.Core.Tests;

using RetroSharp.Core.Imaging;
using Xunit;

public sealed class CanonicalTileGeneratorTests
{
    [Fact]
    public void Keeps_each_pixel_color_of_a_full_size_tile()
    {
        // 8x8 image: left half white, right half black.
        var image = Image(8, 8, (x, _) => x < 4 ? 0xFFFFFF : 0x000000);

        var pattern = Assert.Single(Build(image, tileWidth: 8, tileHeight: 8));

        Assert.Equal(64, pattern.Length);
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                Assert.Equal(x < 4 ? 0xFFFFFF : 0x000000, pattern[y * 8 + x]);
            }
        }
    }

    [Fact]
    public void Downscaling_averages_the_opaque_source_pixels()
    {
        // 16x16 tile into one 8x8 cell: each output pixel covers a 2x2 block of red and blue columns.
        var image = Image(16, 16, (x, _) => x % 2 == 0 ? 0xFF0000 : 0x0000FF);

        var pattern = Assert.Single(Build(image, tileWidth: 16, tileHeight: 16));

        Assert.All(pattern, color => Assert.Equal(0x7F007F, color));
    }

    [Fact]
    public void Fully_transparent_pixels_are_marked_transparent()
    {
        var image = Image(8, 8, (x, _) => x < 4 ? 0x00FF00 : null);

        var pattern = Assert.Single(Build(image, tileWidth: 8, tileHeight: 8));

        Assert.Equal(0x00FF00, pattern[0]);
        Assert.Equal(CanonicalTileGenerator.Transparent, pattern[7]);
    }

    [Fact]
    public void A_tile_the_image_does_not_hold_is_an_error_at_the_tileset_declaration()
    {
        var image = new PngImage { Width = 8, Height = 8, RgbaPixels = new byte[8 * 8 * 4] };
        var source = new SourceFile("map.tmx", "<tileset/>");
        var at = new SourceSpan(source, 0, 10);

        var error = Assert.Throws<CompilerDiagnosticException>(
            () => CanonicalTileGenerator.BuildTiles(image, localId: 3, tileCount: 4, columns: 2, tileWidth: 8, tileHeight: 8, tilesWide: 1, tilesHigh: 1, at));

        Assert.Equal(DiagnosticCodes.ResourceContentInvalid, error.Diagnostics[0].Code);
        Assert.Equal(at, error.Diagnostics[0].Location);
    }

    private static IReadOnlyList<int[]> Build(PngImage image, int tileWidth, int tileHeight) =>
        CanonicalTileGenerator.BuildTiles(image, localId: 0, tileCount: 1, columns: 1, tileWidth, tileHeight, tilesWide: 1, tilesHigh: 1, default);

    private static PngImage Image(int width, int height, Func<int, int, int?> color)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (color(x, y) is not { } rgb)
                {
                    continue;
                }

                var offset = (y * width + x) * 4;
                pixels[offset] = (byte)(rgb >> 16);
                pixels[offset + 1] = (byte)(rgb >> 8);
                pixels[offset + 2] = (byte)rgb;
                pixels[offset + 3] = 255;
            }
        }

        return new PngImage { Width = width, Height = height, RgbaPixels = pixels };
    }
}
