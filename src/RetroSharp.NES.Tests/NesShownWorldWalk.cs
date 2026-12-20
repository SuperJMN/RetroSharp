namespace RetroSharp.NES.Tests;

using RetroSharp.Sdk.Portable2D.NES;

/// <summary>A visible cell the walk leaves to <see cref="NesShownWorldWalk.OnFrame"/>: its world column and row and the tile it shows.</summary>
internal readonly record struct NesShownCell(int Column, int Row, byte Tile);

/// <summary>
/// Moves a program's camera target, its u16 variables <c>targetX</c> and <c>targetY</c>, a few pixels a frame, and
/// checks every visible cell of every frame against the world the nametables hold from row <c>firstRow</c>: world row r
/// in nametable row r plus that row, modulo the 60 rows of four-screen nametables in a world taller than them, world
/// column c in ring column c mod 64. Each cell shows the world's tile and the palette its 2x2 quadrant takes, voted
/// from the world's cells, cells outside the world voting as cells outside the world layer; a visible cell above or
/// below the world shows <see cref="EmptyTile"/> (#1800). The camera is the one the picture shows (<see cref="NesShownCamera"/>).
/// </summary>
/// <param name="tile">The tile the world shows at a world cell, or null where it varies, a cell the walk passes to <see cref="OnFrame"/>.</param>
/// <param name="paletteCell">The palette and world-layer bit the world gives a cell inside it.</param>
internal sealed class NesShownWorldWalk(
    NesTestCpu cpu,
    NesRomBuildReport report,
    int width,
    int height,
    int firstRow,
    Func<int, int, int?> tile,
    Func<int, int, NesPaletteCell> paletteCell)
{
    private const int ScreenRows = NesPackedCameraRuntime.NameTableRows;
    private readonly ushort targetX = report.UserVariables.First(variable => variable.Name.EndsWith("targetX", StringComparison.Ordinal)).Address;
    private readonly ushort targetY = report.UserVariables.First(variable => variable.Name.EndsWith("targetY", StringComparison.Ordinal)).Address;
    private int x;
    private int y;

    public int Frame { get; private set; }

    public long CellsChecked { get; private set; }

    public int StopsReached { get; private set; }

    public bool ColumnsStreamed { get; private set; }

    public int LowestCameraY { get; private set; }

    public List<string> Wrong { get; } = [];

    /// <summary>The world rows checked, from row 0: all the world's unless set.</summary>
    public int? CheckedRows { get; init; }

    /// <summary>
    /// How far a band as tall as the screen scrolls down so that its last row clears the bottom overscan
    /// (<see cref="OverscanInsetOf"/>): the camera shows that much lower, and the walk leaves the bottom overscan's
    /// lines unchecked, except where <see cref="ChecksBottomOverscan"/> says a column wrote the row there.
    /// </summary>
    public int OverscanInset { get; init; }

    /// <summary>The bottom overscan's lines are checked where they show a world row: its columns hold fixed rows that include it.</summary>
    public bool ChecksBottomOverscan { get; init; }

    /// <summary>The Y the camera takes for a requested Y, before <see cref="OverscanInset"/>.</summary>
    public Func<int, int> ShownY { get; init; } = requestedY => requestedY;

    /// <summary>The tile a visible cell outside the world shows.</summary>
    public const int EmptyTile = 0;

    /// <summary>The first world column checked.</summary>
    public int FirstColumn { get; set; }

    /// <summary>Called on each frame with the visible cells whose tile varies.</summary>
    public Action<IReadOnlyList<NesShownCell>>? OnFrame { get; set; }

    public void Start()
    {
        for (var frames = 0; frames < 120 && (cpu.PpuMask & 0x08) == 0; frames++)
        {
            CheckFrame();
        }
    }

    public void To(int destinationX, int destinationY, int pixelsPerFrame)
    {
        var limit = (Math.Max(Math.Abs(destinationX - x), Math.Abs(destinationY - y)) * 3 / pixelsPerFrame) + 120;
        var expected = (destinationX, ShownY(destinationY) + OverscanInset);
        for (var frames = 0; frames < limit && !(x == destinationX && y == destinationY && NesShownCamera.Read(cpu, report) == expected); frames++)
        {
            x += Math.Clamp(destinationX - x, -pixelsPerFrame, pixelsPerFrame);
            y += Math.Clamp(destinationY - y, -pixelsPerFrame, pixelsPerFrame);
            Set(targetX, x);
            Set(targetY, y);
            CheckFrame();
            LowestCameraY = Math.Max(LowestCameraY, NesShownCamera.Read(cpu, report).Y);
        }

        StopsReached += NesShownCamera.Read(cpu, report) == expected ? 1 : 0;
        for (var frames = 0; frames < SettleFrames; frames++)
        {
            CheckFrame();
        }
    }

    /// <summary>The frames a walk leg runs after the camera stops.</summary>
    public const int SettleFrames = 10;

    /// <summary>The pixels a band of the given rows from the given row scrolls down: a tile row when it fits the screen and reaches its last row.</summary>
    public static int OverscanInsetOf(int firstRow, int rows) => rows <= ScreenRows && firstRow + rows >= ScreenRows ? 8 : 0;

    private void Set(ushort address, int value)
    {
        cpu.SetRam(address, (byte)(value & 0xFF));
        cpu.SetRam((ushort)(address + 1), (byte)(value >> 8));
    }

    private void CheckFrame()
    {
        cpu.RunFrames(cpu.PhysicalFrames + 1);
        cpu.RunUntilScanline(240);
        Frame++;
        if ((cpu.PpuMask & 0x08) == 0)
        {
            return;
        }

        // The rows from the top of the screen in the stacked nametables, unwrapped around the camera.
        var (shownX, shownY) = NesShownCamera.Read(cpu, report);
        ColumnsStreamed |= shownX / 8 + NesNameTableRing.ScreenColumns > NesNameTableRing.RingColumns;
        var top = shownY >> 3;
        var lastRow = (shownY + (ScreenRows * 8) - 1) >> 3;
        var lastRowBeforeOverscan = (shownY + (ScreenRows * 8) - OverscanInset - 1) >> 3;
        var varying = new List<NesShownCell>();
        for (var row = top; row <= lastRow; row++)
        {
            var insideWorld = row >= firstRow && row < firstRow + height;
            if (insideWorld && row >= firstRow + (CheckedRows ?? height))
            {
                continue;
            }

            if (row > lastRowBeforeOverscan && !(ChecksBottomOverscan && insideWorld))
            {
                continue;
            }

            var nameTableRow = row % (2 * ScreenRows);
            for (var column = Math.Max(shownX / 8, FirstColumn); column <= Math.Min((shownX + 255) / 8, width - 1); column++)
            {
                CellsChecked++;
                var actual = cpu.PpuVram(NesNameTableRing.NameTableAddress(column, nameTableRow));
                var expected = insideWorld ? tile(column, row - firstRow) : EmptyTile;
                if (expected is null)
                {
                    varying.Add(new NesShownCell(column, row - firstRow, actual));
                }

                var shownTile = expected is null || actual == expected;
                var palette = NesNameTableRing.AttributeSlot(cpu, column, nameTableRow) == ShownSlot(column, row);
                if (!shownTile || !palette)
                {
                    Wrong.Add($"frame {Frame} (camera x {shownX}, scroll y {cpu.ScrollY}): cell ({column}, {row}){(shownTile ? string.Empty : $" has tile {actual}")}{(palette ? string.Empty : " has another palette")}");
                }
            }
        }

        OnFrame?.Invoke(varying);
    }

    private int ShownSlot(int column, int nameTableRow) =>
        NesAttributePaletteVote.MostCommonSlot(
            column & ~1,
            nameTableRow & ~1,
            (cellX, cellY) => cellY - firstRow is var worldRow && worldRow >= 0 && worldRow < height && cellX < width
                ? paletteCell(cellX, worldRow)
                : new NesPaletteCell(0, false));
}
