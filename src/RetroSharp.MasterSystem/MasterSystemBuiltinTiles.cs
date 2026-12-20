namespace RetroSharp.MasterSystem;

using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The background tiles every Master System program can draw without assets, in 4bpp planar form:
/// tile 0 empty, 1-3 solid in colors 1-3, 4 a checkerboard of colors 1 and 2, 5 a frame in color 3.
/// </summary>
internal static class MasterSystemBuiltinTiles
{
    internal const int Count = BuiltinTilePatterns.Count;

    internal static byte[] Patterns { get; } = Build();

    private static byte[] Build()
    {
        var patterns = new byte[Count * MasterSystemVram.TileBytes];
        for (var tile = 1; tile < Count; tile++)
        {
            for (var row = 0; row < BuiltinTilePatterns.Size; row++)
            {
                for (var column = 0; column < BuiltinTilePatterns.Size; column++)
                {
                    MasterSystemPixels.SetPixel(patterns, tile * MasterSystemVram.TileBytes, column, row, BuiltinTilePatterns.PixelColor(tile, column, row));
                }
            }
        }

        return patterns;
    }
}
