namespace RetroSharp.Sdk.Portable2D;

/// <summary>
/// The widest and tallest of the worlds a program may activate, in tiles, and whether they differ (#2427): computed once
/// from their sizes; each target brings only its thresholds.
/// </summary>
public readonly record struct SdkWorldSetShape(int Width, int Height, bool SizeVaries)
{
    /// <summary>The rows of 8 pixels whose pixel offsets still fit a byte.</summary>
    public const int ByteMapRows = (byte.MaxValue + 1) >> SdkAabbWorldTiles.Shift;

    public static SdkWorldSetShape Of(IEnumerable<(int Width, int Height)> sizes)
    {
        var all = sizes.ToArray();
        var max = (Width: all.Select(size => size.Width).DefaultIfEmpty(0).Max(), Height: all.Select(size => size.Height).DefaultIfEmpty(0).Max());
        return new(max.Width, max.Height, all.Any(size => size != max));
    }

    /// <summary>Whether a world is wider than a byte column index or taller than <see cref="ByteMapRows"/>.</summary>
    public static bool ExceedsByteMap(int width, int height) => width > byte.MaxValue || height > ByteMapRows;
}
