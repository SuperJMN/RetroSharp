namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// Writes the art of a test's sprite as a game's is: an Aseprite file of its frames, or a PNG of its one picture, as the
/// extension of the file says.
/// </summary>
internal static class TestSprite
{
    /// <summary>
    /// The frames <paramref name="pixel"/> draws side by side, as one picture: its column runs on from a
    /// frame to the next. <paramref name="box"/> marks the sprite's box in an Aseprite file, for which the Game Boy and the
    /// NES list the hardware sprites of each frame.
    /// </summary>
    public static void Write(
        string path,
        int frameWidth,
        int frameHeight,
        int frameCount,
        Func<int, int, (byte R, byte G, byte B, byte A)> pixel,
        (int X, int Y, int Width, int Height)? box = null)
    {
        if (Path.GetExtension(path) == ".png")
        {
            Assert.True(frameCount == 1 && box is null, $"'{path}' is a PNG, which holds one picture without a box: name an Aseprite file.");
            TestPng.Write(path, frameWidth, frameHeight, pixel);
            return;
        }

        var art = TestAseprite.Of(frameWidth, frameHeight, frameCount, pixel);
        if (box is var (x, y, width, height)) art.Slice("box", (0, x, y, width, height));
        art.Write(path);
    }

    // Opaque pixels; null is fully transparent.
    public static void Write(
        string path,
        int frameWidth,
        int frameHeight,
        int frameCount,
        Func<int, int, (byte R, byte G, byte B)?> pixel,
        (int X, int Y, int Width, int Height)? box = null) =>
        Write(path, frameWidth, frameHeight, frameCount, (x, y) => pixel(x, y) is { } rgb ? (rgb.R, rgb.G, rgb.B, (byte)0xFF) : ((byte)0, (byte)0, (byte)0, (byte)0), box);

    /// <summary>The frames, each rows of palette indices from '0'.</summary>
    public static void Write(
        string path,
        IReadOnlyList<(byte R, byte G, byte B, byte A)> palette,
        string[][] frames,
        (int X, int Y, int Width, int Height)? box = null)
    {
        var width = frames[0][0].Length;
        Write(path, width, frames[0].Length, frames.Length, (x, y) => palette[frames[x / width][y][x % width] - '0'], box);
    }
}
