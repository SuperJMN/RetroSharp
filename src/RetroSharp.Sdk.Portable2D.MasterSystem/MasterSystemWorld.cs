namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.MasterSystem;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;

/// <summary>
/// A world declared with Scene.Column and Scene.Map, or loaded from a Tiled map with Scene.Load:
/// <see cref="Width"/> columns of <see cref="Height"/> tiles, drawn from name table row
/// <see cref="StreamY"/>, with their collision flags. Columns the source does not declare are empty.
/// </summary>
public sealed record MasterSystemWorld(int Width, int StreamY, int Height, byte[] ColumnMajorTiles, byte[] ColumnMajorFlags)
{
    /// <summary>Scene.RepeatVertically: the world repeats every <see cref="Height"/> rows, so the camera Y runs past it.</summary>
    public bool RepeatsVertically { get; init; }

    /// <summary>Scene.RepeatHorizontally: the world repeats every <see cref="Width"/> columns, so the camera X runs past it (#4016).</summary>
    public bool RepeatsHorizontally { get; init; }

    /// <summary>The layers that move across at a speed of their own, each on rows whose tiles here are its own art from its first column.</summary>
    public IReadOnlyList<LayerGroup> Bands { get; init; } = [];

    /// <summary>The tiles of each tile SetTile draws in the world, by gid, whether the map places it or not (#3332).</summary>
    public IReadOnlyDictionary<uint, IReadOnlyList<int>> SetTilePictures { get; init; } = new Dictionary<uint, IReadOnlyList<int>>();

    /// <summary>The rows a horizontal-only band shows in the name table, clamped to the rows from <see cref="StreamY"/>.</summary>
    public int BandRows => Math.Min(Height, MasterSystemVram.NameTableRows - StreamY);

    public int TileAt(int column, int row) => ColumnMajorTiles[(column * Height) + row];

    /// <summary>The Scene.Flags collision flags of a tile; a column without Scene.Flags has none.</summary>
    public WorldTileFlags FlagsAt(int column, int row) => (WorldTileFlags)ColumnMajorFlags[(column * Height) + row];
}
