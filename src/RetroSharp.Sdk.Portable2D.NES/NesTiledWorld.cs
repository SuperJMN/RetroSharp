namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Sdk.Portable2D;

/// <summary>
/// A Tiled scene lowered to the NES's 8x8 cells: its tiles, palettes and flags, its background layer, the tiles it
/// generates and the tiles its tilemap_set and SetTile draw, which the library builds and reads; the run time reads only
/// its shape (<see cref="RetroSharp.NES.NesRuntimeMap"/>).
/// </summary>
internal sealed record NesTiledWorld(
    int Width,
    int Height,
    int StreamY,
    int BackgroundWidth,
    int BackgroundHeight,
    int BackgroundOffsetY,
    int[]? BackgroundTileIds,
    byte[]? BackgroundPaletteSlots,
    int[] WorldTileIds,
    byte[] WorldPaletteSlots,
    byte[] WorldSourceTiles,
    WorldTileFlags[] WorldFlags,
    byte[] GeneratedTileData,
    byte[] BackgroundPalette)
{
    public string? PaletteWarning { get; init; }

    /// <summary>The world's table for tilemap_set and tilemap_fill (#2368), or null when the program places no tile.</summary>
    public SceneTileTable? Tiles { get; init; }

    /// <summary>The tiles of each tile SetTile draws in the world, by gid, whether the map places it or not (#3332).</summary>
    public IReadOnlyDictionary<uint, IReadOnlyList<int>> SetTilePictures { get; init; } = new Dictionary<uint, IReadOnlyList<int>>();

    /// <summary>The background palette each tile of <see cref="SetTilePictures"/> is drawn with, by gid.</summary>
    public IReadOnlyDictionary<uint, byte> SetTilePaletteSlots { get; init; } = new Dictionary<uint, byte>();
}
