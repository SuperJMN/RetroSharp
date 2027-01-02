namespace RetroSharp.NES;

using RetroSharp.Core;

/// <summary>
/// The HUD's split of the picture (#1226): from <paramref name="Line"/> to its last line the PPU draws the name-table rows
/// from <paramref name="NameTableRow"/>, of the 60 the left or the right name tables stack
/// (<paramref name="NameTableColumn"/> 0 or 32, #3361), from their first column. It is the last event of the frame's
/// <see cref="NesScrollSchedule"/>, which the MMC3's interrupt shows.
/// </summary>
public sealed record NesScrollSplit(int Line, int NameTableRow, int NameTableColumn)
{
    // The picture's lines, the rows and columns of one name table, and the rows of the four stacked.
    internal const int PictureLines = 240;
    internal const int NameTableRows = 30;
    internal const int NameTableColumns = 32;
    internal const int FourScreenRows = 60;

    // A name table's attribute byte colors a block of 4 rows, from its row 0.
    private const int AttributeBlockRows = 4;

    /// <summary>
    /// The split from <paramref name="line"/> over name tables whose rows 0 to <paramref name="rowsTaken"/> - 1 and columns
    /// 0 to <paramref name="columnsTaken"/> - 1 something else writes: the right name tables from their first row when
    /// those columns are all in the left ones, which the camera then never shows; otherwise rows from the first attribute
    /// block at or past the rows taken, whose bytes none of those writes reaches, and past the rows above the line, which
    /// the screen shows from a camera at Y 0 below a scene shorter than them (#3671); null when those would pass the 60.
    /// </summary>
    public static NesScrollSplit? Beside(int line, int rowsTaken, int columnsTaken)
    {
        if (columnsTaken <= NameTableColumns)
        {
            return new NesScrollSplit(line, 0, NameTableColumns);
        }

        var row = FirstBlockRow(Math.Max(rowsTaken, line / 8));
        return row + RowsFrom(line) <= FourScreenRows ? new NesScrollSplit(line, row, 0) : null;
    }

    /// <summary>The most rows something else may write beside a split from <paramref name="line"/>.</summary>
    public static int MostRowsTakenBeside(int line) =>
        Enumerable.Range(0, FourScreenRows - RowsFrom(line) + 1).Last(row => FirstBlockRow(row) == row);

    /// <summary>The name-table rows the split shows, the last one's 8 lines to the picture's end.</summary>
    internal int Rows => RowsFrom(Line);

    /// <summary>What the PPU takes to draw the split's rows.</summary>
    public NesScrollEvent Event => new(Line, NameTableRow, NameTableColumn);

    /// <summary>
    /// The highest scroll row the four-screen ring lets a camera start or stand at without showing this split's rows
    /// above row 0: negative by the blank rows past the split's last row when the split shares the scenes' columns
    /// (<see cref="NameTableColumn"/> 0), or null when the split sits in the right name tables (#3701).
    /// </summary>
    public int? TopScrollRow => NameTableColumn == 0 ? NameTableRow + Rows - FourScreenRows : null;

    /// <summary>The name-table address of <paramref name="column"/> of the split's row <paramref name="row"/>, from 0.</summary>
    internal ushort Address(int row, int column)
    {
        var stacked = NameTableRow + row;
        return (ushort)(0x2000 + (NameTableOf(stacked) * 0x400) + (stacked % NameTableRows * NameTableColumns) + column);
    }

    /// <summary>
    /// Contiguous VRAM runs covering the split's rows in reading order: one run within a single name table, or two
    /// when the split crosses from row 29 of an upper name table into row 0 of the lower one (#4293).
    /// </summary>
    internal (ushort Address, int Offset, int Count)[] SplitRuns()
    {
        var upper = NameTableRow < NameTableRows ? Math.Min(Rows, NameTableRows - NameTableRow) : 0;
        if (upper == 0 || upper == Rows)
        {
            return [(Address(0, 0), 0, Rows * NameTableColumns)];
        }

        return
        [
            (Address(0, 0), 0, upper * NameTableColumns),
            (Address(upper, 0), upper * NameTableColumns, (Rows - upper) * NameTableColumns),
        ];
    }

    // The name table, 0 to 3, that holds the split's stacked row: of the upper or the lower pair, the left or the right one.
    private int NameTableOf(int stackedRow) => (stackedRow / NameTableRows * 2) + (NameTableColumn / NameTableColumns);

    private static int RowsFrom(int line) => (PictureLines - line) / 8;

    // The first row at or past row where a name table's attribute block starts, or the 60th past the last.
    private static int FirstBlockRow(int row) =>
        Enumerable.Range(row, FourScreenRows + 1 - row).First(candidate => candidate % NameTableRows % AttributeBlockRows == 0);
}
