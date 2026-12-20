namespace RetroSharp.Core.Tests;

using RetroSharp.Core;
using RetroSharp.Core.Imaging;
using RetroSharp.TestSupport;
using Xunit;

public sealed class PngImageTests
{
    [Fact]
    public void Mirrored_image_swaps_columns_and_keeps_rows()
    {
        // 3x2 image: each pixel's red is its column, its green its row.
        var pixels = new byte[3 * 2 * 4];
        for (var y = 0; y < 2; y++)
        {
            for (var x = 0; x < 3; x++)
            {
                pixels[(y * 3 + x) * 4] = (byte)x;
                pixels[(y * 3 + x) * 4 + 1] = (byte)y;
                pixels[(y * 3 + x) * 4 + 3] = 0xFF;
            }
        }

        var image = new PngImage { Width = 3, Height = 2, RgbaPixels = pixels };
        var mirrored = image.MirroredX();

        Assert.Equal((3, 2), (mirrored.Width, mirrored.Height));
        for (var y = 0; y < 2; y++)
        {
            for (var x = 0; x < 3; x++)
            {
                var offset = mirrored.PixelOffset(x, y);
                Assert.Equal([(byte)(2 - x), (byte)y, 0, 0xFF], mirrored.RgbaPixels[offset..(offset + 4)]);
            }
        }

        Assert.Equal(0, image.RgbaPixels[image.PixelOffset(0, 0)]);
    }

    [Fact]
    public void A_file_that_is_not_a_png_is_an_error_in_that_file()
    {
        var path = Path.Combine(Path.GetTempPath(), $"retrosharp-not-a-png-{Guid.NewGuid():N}.png");
        File.WriteAllBytes(path, [1, 2, 3, 4, 5, 6, 7, 8, 9]);
        try
        {
            DiagnosticAssert.ThrowsInFile(() => PngImage.Read(path), DiagnosticCodes.ResourceFileInvalid, path);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
