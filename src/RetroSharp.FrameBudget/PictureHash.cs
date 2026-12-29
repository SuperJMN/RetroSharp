namespace RetroSharp.FrameBudget;

/// <summary>
/// A 64-bit FNV-1a hash of the pixels the player sees. Nothing else enters it, such as a tile's number or its place in
/// video memory: two builds that show the same pixels show the same picture, wherever each keeps its tiles.
/// </summary>
internal static class PictureHash
{
    internal static ulong Of(ReadOnlySpan<byte> pixels)
    {
        var value = 14695981039346656037;
        foreach (var data in pixels)
        {
            value ^= data;
            value *= 1099511628211;
        }

        return value;
    }
}
