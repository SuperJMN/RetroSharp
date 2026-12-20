namespace RetroSharp.Sdk.Portable2D;

/// <summary>
/// A scene's table for <c>tilemap_set</c> and <c>tilemap_fill</c> (#2368): by tile number, the target's tile that shows
/// that tile of the scene's tilesets. A number past the table shows tile 0. A scene whose tilesets have tiles of
/// <paramref name="Scale"/> x <paramref name="Scale"/> background cells (16x16 pixels: 2, 32x32: 4) holds
/// <c>Scale * Scale</c> planes, one per cell of a tile in reading order, each with a target tile per number (#2373).
/// </summary>
public sealed record SceneTileTable(byte[] Tiles, int Scale = 1)
{
    /// <summary>The background cells a tile covers.</summary>
    public int Cells => Scale * Scale;

    /// <summary>How many tile numbers the table holds.</summary>
    public int Count => Tiles.Length / Cells;

    /// <summary>The target's tile that shows cell <paramref name="cell"/> of tile <paramref name="number"/>.</summary>
    public int Of(int number, int cell = 0) => number >= 0 && number < Count ? Tiles[(cell * Count) + number] : 0;

    /// <summary>The rows of the scene's tile grid over a tilemap of <paramref name="tilemapRows"/> cell rows: a row of tiles past it is dropped.</summary>
    public int GridRows(int tilemapRows) => GridCells(tilemapRows, Scale);

    /// <summary>
    /// The tiles of <paramref name="scale"/> cells that a tilemap of <paramref name="cells"/> columns or rows holds, the
    /// last one partial if they do not divide: the one size of a scene's grid, which every range check and run-time drop takes.
    /// </summary>
    public static int GridCells(int cells, int scale) => (cells + scale - 1) / scale;

    /// <summary>
    /// The smallest scale among <paramref name="scenes"/> scenes, <paramref name="tabled"/> holding the tables of those
    /// that have one: a scene without a table counts as 1.
    /// </summary>
    public static int SmallestScale(IEnumerable<SceneTileTable> tabled, int scenes)
    {
        var tables = tabled.ToArray();
        return tables.Length < scenes ? 1 : tables.Select(table => table.Scale).DefaultIfEmpty(1).Min();
    }

    /// <summary>The scale of <paramref name="table"/>, or 1 without one.</summary>
    public static int ScaleOf(SceneTileTable? table) => table?.Scale ?? 1;

    /// <summary>
    /// The background cells that tile <paramref name="tile"/> fills when placed at column <paramref name="x"/> and row
    /// <paramref name="y"/> of its tileset's grid: the one cell, with <paramref name="tile"/> as it is, when
    /// <paramref name="table"/> is null.
    /// </summary>
    public static IEnumerable<(int Column, int Row, int Tile)> CellsOf(SceneTileTable? table, int x, int y, int tile)
    {
        var scale = ScaleOf(table);
        for (var cell = 0; cell < scale * scale; cell++)
        {
            yield return ((x * scale) + (cell % scale), (y * scale) + (cell / scale), table?.Of(tile, cell) ?? tile);
        }
    }
}
