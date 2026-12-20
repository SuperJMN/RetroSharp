namespace RetroSharp.NES.Tests;

using RetroSharp.Sdk.Portable2D.NES;

/// <summary>
/// The packed camera's nametable ring as a test reads it from a <see cref="NesTestCpu"/>: world
/// column <c>c</c> lives in ring column <c>c mod 64</c>, the left 32 ring columns in the nametable at
/// <c>$2000</c> and the right 32 in the one at <c>$2400</c>, and each 4x4-cell block of a nametable
/// takes its palettes from one attribute byte, two bits per 2x2-cell quadrant. With four-screen
/// nametables, rows 30 to 59 lie in the pair below, at <c>$2800</c> and <c>$2C00</c>, whose blocks
/// start again at row 30.
/// </summary>
internal static class NesNameTableRing
{
    public const int ScreenColumns = 32;
    public const int RingColumns = NesPackedCameraRuntime.RingColumns;

    /// <summary>The camera's tile column, a word.</summary>
    public static int CameraColumn(NesTestCpu cpu, NesRomBuildReport report) =>
        cpu.Ram(report.RamAddress("camera.TileColumn")) | (cpu.Ram(report.RamAddress("camera.TileColumnHigh")) << 8);

    /// <summary>
    /// The world columns the packed camera's committed window lists, as last folded: it keeps the low byte of its
    /// first column, which lies near the camera's tile column, and its width.
    /// </summary>
    public static (int First, int Last) Window(NesTestCpu cpu, NesRomBuildReport report)
    {
        var camera = CameraColumn(cpu, report);
        var first = camera + (sbyte)(byte)(cpu.Ram(report.RamAddress("packed camera.ColumnWindowLow")) - camera);
        return (first, first + cpu.Ram(report.RamAddress("packed camera.ColumnWindowWidth")) - 1);
    }

    /// <summary>
    /// The columns the window holds past the last one the screen can show from the camera's tile column, to the right
    /// (ADR 0015's lead when the camera runs right).
    /// </summary>
    public static int LeadRight(NesTestCpu cpu, NesRomBuildReport report) => Window(cpu, report).Last - (CameraColumn(cpu, report) + ScreenColumns);

    /// <summary>The columns the window holds before the camera's tile column (the lead when the camera runs left).</summary>
    public static int LeadLeft(NesTestCpu cpu, NesRomBuildReport report) => CameraColumn(cpu, report) - Window(cpu, report).First;

    /// <summary>The x the packed camera's picture shows, a word.</summary>
    public static int ShownCameraX(NesTestCpu cpu, NesRomBuildReport report) =>
        cpu.Ram(report.RamAddress("packed camera.VisibleCameraXLow")) | (cpu.Ram(report.RamAddress("packed camera.VisibleCameraXHigh")) << 8);

    /// <summary>The game's camera x.</summary>
    public static int CameraX(NesTestCpu cpu, NesRomBuildReport report) =>
        cpu.Ram(report.RamAddress("camera.X")) | (cpu.Ram(report.RamAddress("camera.XHigh")) << 8);

    /// <summary>
    /// The camera x the picture shows: the PPU scroll names the ring column at the screen's left edge,
    /// and the world column it holds is the one nearest the game's camera with that ring position.
    /// </summary>
    public static int VisibleCameraX(NesTestCpu cpu, int cameraX)
    {
        var ringColumn = (((cpu.PpuControl & 0x01) * ScreenColumns) + (cpu.ScrollX >> 3)) % RingColumns;
        var cameraColumn = cameraX >> 3;
        var offset = ((((ringColumn - cameraColumn) % RingColumns) + RingColumns + (RingColumns / 2)) % RingColumns) - (RingColumns / 2);
        return ((cameraColumn + offset) * 8) + (cpu.ScrollX & 0x07);
    }

    private static int Mod(int value, int modulus) => ((value % modulus) + modulus) % modulus;

    /// <summary>
    /// How the ring column of camera column <paramref name="column"/> differs from the world counted round
    /// in the nametable rows the world streams into, in tiles or in palettes, or null when it shows
    /// the column.
    /// Only the first <paramref name="nameTableRows"/> rows count: one nametable's, or the 60 rows of
    /// four-screen nametables.
    /// </summary>
    public static string? Difference(NesTestCpu cpu, NesTiledWorld world, int column, int nameTableRows = NesPackedCameraRuntime.NameTableRows)
    {
        var sceneColumn = Mod(column, world.Width);
        var rows = Enumerable.Range(0, world.Height)
            .Where(row => world.StreamY + row >= 0 && world.StreamY + row < nameTableRows)
            .ToArray();
        var tiles = rows
            .Where(row => cpu.PpuVram(NameTableAddress(column, world.StreamY + row)) != world.WorldTileIds[(row * world.Width) + sceneColumn])
            .ToArray();
        var palettes = rows
            .Where(row => AttributeSlot(cpu, column, world.StreamY + row) != WorldSlot(world, sceneColumn, row))
            .ToArray();
        if (tiles.Length == 0 && palettes.Length == 0)
        {
            return null;
        }

        var tileDifference = tiles.Length == 0 ? null : $"has other tiles in {tiles.Length} rows from row {tiles[0]}";
        var paletteDifference = palettes.Length == 0
            ? null
            : $"has another palette in {palettes.Length} rows from row {palettes[0]} " +
              $"(palette {AttributeSlot(cpu, column, world.StreamY + palettes[0])}, the scene's {WorldSlot(world, sceneColumn, palettes[0])})";
        return string.Join("; ", new[] { tileDifference, paletteDifference }.OfType<string>());
    }

    /// <summary>
    /// Asserts that every world column a picture whose left edge shows world x <paramref name="shownX"/> shows,
    /// partly or whole, holds the world's tiles and palettes in the nametable's rows.
    /// </summary>
    public static void AssertShowsTheWorld(NesTestCpu cpu, NesTiledWorld world, int shownX, string context)
    {
        foreach (var column in Enumerable.Range(shownX / 8, ((shownX + 255) / 8) - (shownX / 8) + 1).Where(column => column < world.Width))
        {
            var difference = Difference(cpu, world, column);
            Xunit.Assert.True(difference is null, $"{context}: scene column {column} (picture x {shownX}) {difference}.");
        }
    }

    /// <summary>The background palette the world gives a cell.</summary>
    public static int WorldSlot(NesTiledWorld world, int column, int row) => world.WorldPaletteSlots[(row * world.Width) + column] & 0x03;

    /// <summary>
    /// The two attribute bits that colour a nametable cell: the attribute byte of its 4x4-cell block,
    /// at the quadrant of its 2x2 group.
    /// </summary>
    public static int AttributeSlot(NesTestCpu cpu, int column, int nameTableRow)
    {
        var ringColumn = Mod(column, RingColumns);
        var row = nameTableRow % NesPackedCameraRuntime.NameTableRows;
        var screenColumn = ringColumn % ScreenColumns;
        var attribute = cpu.PpuVram((ushort)(NameTable(ringColumn, nameTableRow) + 0x3C0 + ((row / 4) * 8) + (screenColumn / 4)));
        var shift = (((row / 2) & 1) * 4) + (((screenColumn / 2) & 1) * 2);
        return (attribute >> shift) & 0x03;
    }

    /// <summary>The nametable address of a world column's cell in a nametable row.</summary>
    public static ushort NameTableAddress(int column, int nameTableRow)
    {
        var ringColumn = Mod(column, RingColumns);
        return (ushort)(NameTable(ringColumn, nameTableRow) + ((nameTableRow % NesPackedCameraRuntime.NameTableRows) * ScreenColumns) + (ringColumn % ScreenColumns));
    }

    // The nametable that holds a ring column's cell in a nametable row: $2000 or $2400 for rows 0 to 29,
    // $2800 or $2C00 below them.
    private static int NameTable(int ringColumn, int nameTableRow) =>
        0x2000 + ((nameTableRow / NesPackedCameraRuntime.NameTableRows) * 0x800) + ((ringColumn / ScreenColumns) * 0x400);
}
