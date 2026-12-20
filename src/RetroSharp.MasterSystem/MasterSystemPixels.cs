namespace RetroSharp.MasterSystem;

/// <summary>The VDP's 4bpp planar tile format; <see cref="MasterSystemProfile.CramColor"/> gives its colors.</summary>
public static class MasterSystemPixels
{
    /// <summary>
    /// Sets a pixel of a 4bpp tile at an offset in a pattern buffer: each row is four bytes, one per
    /// bit plane, and the leftmost pixel is bit 7.
    /// </summary>
    public static void SetPixel(byte[] patterns, int tileOffset, int x, int y, int entry)
    {
        for (var plane = 0; plane < 4; plane++)
        {
            if ((entry & (1 << plane)) != 0)
            {
                patterns[tileOffset + (y * 4) + plane] |= (byte)(0x80 >> x);
            }
        }
    }
}
