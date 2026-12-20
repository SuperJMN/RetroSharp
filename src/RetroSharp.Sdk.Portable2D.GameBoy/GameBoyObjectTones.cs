namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.Sdk.Portable2D;

/// <summary>
/// What the pixels of some object patterns lose when an opaque entry of their object palette shows a shade: whoever
/// compiles the patterns adds each color's pixels, and the Game Boy chooses each object palette's shades from them.
/// </summary>
internal sealed class GameBoyObjectTones
{
    // loss[entry, shade]: each pixel on the entry weighs the perceptual distance from its color to the shade's gray.
    private readonly double[,] loss = new double[4, 4];
    private byte usedEntryMask;

    public void Add(int entry, PaletteRgb color, int pixels)
    {
        if (pixels > 0 && entry is >= 1 and <= 3)
        {
            usedEntryMask |= (byte)(1 << entry);
        }

        foreach (var shade in TargetColorPalette.Grayscale4.Colors)
        {
            loss[entry, shade.Id] += pixels * Math.Sqrt(PaletteColorMetric.DistanceSquared(color, shade.Color));
        }
    }

    public bool UsesEntry(int entry) => entry is >= 1 and <= 3 && (usedEntryMask & (1 << entry)) != 0;

    public double Loss(int entry, int shade) => loss[entry, shade];
}
