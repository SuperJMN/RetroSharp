namespace RetroSharp.Sdk.CompilerModel;

/// <summary>
/// Target-neutral pixel descriptions of the six built-in 8x8 tiles (0 empty, 1-3 solid colors 1-3, 4 checkerboard of
/// colors 1 and 2, 5 frame in color 3). Each target encodes them into its own pattern format (Game Boy 2bpp
/// interleaved, NES 2bpp planar, Master System / Game Gear 4bpp planar).
/// </summary>
public static class BuiltinTilePatterns
{
    public const int Count = 6;
    public const int Size = 8;

    public static int PixelColor(int tile, int column, int row) => tile switch
    {
        1 => 1,
        2 => 2,
        3 => 3,
        4 => ((row + column) & 1) == 0 ? 1 : 2,
        5 => row is 0 or (Size - 1) || column is 0 or (Size - 1) ? 3 : 0,
        _ => 0,
    };
}
