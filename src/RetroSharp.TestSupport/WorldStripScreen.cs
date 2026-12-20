namespace RetroSharp.TestSupport;

using RetroSharp.Core.Imaging;
using Xunit;

// The world-strip sample's corridor as a screen must show it: corridor.png is drawn 208 pixels wide
// with 16-pixel walls, the right one the left one mirrored. Across the visible width the screen shows
// the image's left wall, its 8-pixel floor after it repeated, and the image's own right wall, every
// 80 pixels down. The expectation is written from the image alone, independently of the compiler's
// layout. Targets show their own colors, so a screen matches when one fixed one-to-one mapping
// takes every image color to the color the screen shows for it.
internal sealed class WorldStripScreen
{
    internal const string Sample = "samples/world-strip/strip.rcs";
    internal const int Wall = 16;
    internal const int Floor = 8;
    internal const int Height = 80;
    internal const int ShipSize = 8;
    internal const int ShipScreenY = 72;

    private readonly PngImage image;
    private readonly int screenWidth;
    private readonly int left;
    private readonly Dictionary<uint, uint> shown = [];
    private readonly Dictionary<uint, uint> source = [];

    internal WorldStripScreen(string imagePath, int screenWidth, int left)
    {
        image = PngImage.Read(imagePath);
        Assert.Equal(Height, image.Height);
        this.screenWidth = screenWidth;
        this.left = left;
    }

    /// <summary>The leftmost X the ship may take, past the left wall.</summary>
    internal int ShipLeft => left + Wall;

    /// <summary>The rightmost X the ship may take, short of the right wall.</summary>
    internal int ShipRight => screenWidth - Wall - ShipSize;

    /// <summary>
    /// The world Y the screen's top row shows, modulo the image height: <paramref name="previous"/>
    /// or a pixel away when given, any when not. Fails when no Y explains the screen.
    /// </summary>
    internal int Match(Func<int, int, uint> pixel, int height, Func<int, bool> comparesRow, int? previous, string label)
    {
        var candidates = previous is { } y
            ? new[] { y, Wrap(y - 1), Wrap(y + 1) }
            : Enumerable.Range(0, Height).ToArray();
        string? firstMismatch = null;
        foreach (var candidate in candidates)
        {
            var mismatch = Compare(pixel, height, comparesRow, candidate, commit: false);
            if (mismatch is null)
            {
                Compare(pixel, height, comparesRow, candidate, commit: true);
                return candidate;
            }

            firstMismatch ??= $"world Y {candidate}: {mismatch}";
        }

        Assert.Fail($"{label}: the screen shows no corridor row near the last one; {firstMismatch}");
        return 0;
    }

    private string? Compare(Func<int, int, uint> pixel, int height, Func<int, bool> comparesRow, int top, bool commit)
    {
        var shownCopy = commit ? shown : new Dictionary<uint, uint>(shown);
        var sourceCopy = commit ? source : new Dictionary<uint, uint>(source);
        for (var y = 0; y < height; y++)
        {
            if (!comparesRow(y))
            {
                continue;
            }

            var imageY = (top + y) % Height;
            for (var x = left; x < screenWidth; x++)
            {
                var expected = Expected(x, imageY);
                var actual = pixel(x, y);
                if (shownCopy.TryGetValue(expected, out var known) ? known != actual : sourceCopy.ContainsKey(actual))
                {
                    return $"pixel ({x}, {y}) shows {actual:X6} where the image has {expected:X6}";
                }

                shownCopy[expected] = actual;
                sourceCopy[actual] = expected;
            }
        }

        return null;
    }

    // The image pixel the screen shows at visible X: the left wall, the floor repeated, the right wall.
    private uint Expected(int x, int imageY)
    {
        var visibleX = x - left;
        var visibleWidth = screenWidth - left;
        var imageX = visibleX < Wall
            ? visibleX
            : visibleX >= visibleWidth - Wall
                ? image.Width - (visibleWidth - visibleX)
                : Wall + (visibleX - Wall) % Floor;
        var offset = image.PixelOffset(imageX, imageY);
        return (uint)(image.RgbaPixels[offset] << 16 | image.RgbaPixels[offset + 1] << 8 | image.RgbaPixels[offset + 2]);
    }

    private static int Wrap(int y) => ((y % Height) + Height) % Height;
}
