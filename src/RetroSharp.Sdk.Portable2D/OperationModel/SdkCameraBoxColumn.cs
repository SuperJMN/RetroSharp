namespace RetroSharp.Sdk.Portable2D;

/// <summary>
/// The scene column under a pixel of a camera box, and the width a target computes it at (#3862). The pixel
/// is the camera's fine X, below a tile, plus the box's screen X; its tile, the tile offset, is added to the camera's
/// column, and the sum counted round at the scene's width or tested against its ends. Neither sum fits a byte by
/// itself: each target computes a step in a byte only where the range of its value, which this answers, does. This
/// answers for a screen X that is a byte; a camera box's screen X that is a word (an i16, #4030) may be negative or
/// past the screen, so its pixel and tile offset are signed words.
/// </summary>
public static class SdkCameraBoxColumn
{
    private const int LargestFineX = SdkCameraStreamPlan.TilePixels - 1;

    /// <summary>The most tile columns a box reads past the camera's column: the tile of the largest pixel sum.</summary>
    public const int MaxTileOffset = (LargestFineX + byte.MaxValue) / SdkCameraStreamPlan.TilePixels;

    /// <summary>
    /// Whether the pixel sum fits a byte: at a constant screen X, <paramref name="constantScreenX"/>, when that plus the
    /// largest fine X does; at a screen X the program computes, none given, it reaches 262 and does not.
    /// </summary>
    public static bool PixelFitsAByte(int? constantScreenX) =>
        constantScreenX is { } screenX && screenX + LargestFineX <= byte.MaxValue;

    /// <summary>
    /// Whether the column sum fits a byte, the camera standing at the columns <paramref name="cameraColumns"/>, first to
    /// last, or none given where the target keeps its column a word: the last column plus <see cref="MaxTileOffset"/>
    /// stays within a byte that also holds the columns left of column 0, each as itself plus 256.
    /// </summary>
    public static bool FitsAByte((int First, int Last)? cameraColumns) =>
        cameraColumns is var (first, last) && last + MaxTileOffset - Math.Min(first, 0) <= byte.MaxValue;
}
