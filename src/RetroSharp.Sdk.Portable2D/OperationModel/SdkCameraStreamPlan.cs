namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// One axis of the camera's cursors (#1788): the cells of the background ring and of the world they wrap in, and the
/// cells a step brings into view at the leading edge (right or bottom) and the trailing one (left or top), relative to
/// the camera's tile once the step lands. Whether a target stores its cursors or derives them from the camera's tile,
/// and whether it writes an edge before or after it steps, is its encoding: a target that writes an edge before it
/// steps onto it rests its cursors on <see cref="NextLeading"/> and <see cref="NextTrailing"/>.
/// </summary>
/// <param name="RingCells">Cells of the background ring on this axis, which the buffer cursors wrap in.</param>
/// <param name="SourceCells">Cells of the world on this axis, which the source cursors wrap in.</param>
/// <param name="LeadingEdge">The cell a step forward brings into view, past the camera's tile.</param>
/// <param name="TrailingEdge">The cell a step back brings into view, past the camera's tile.</param>
public readonly record struct SdkCameraCursorAxis(int RingCells, int SourceCells, int LeadingEdge, int TrailingEdge)
{
    /// <summary>The cell the next step forward brings into view, past the camera's tile before that step.</summary>
    public int NextLeading => LeadingEdge + 1;

    /// <summary>The cell the next step back brings into view, past the camera's tile before that step.</summary>
    public int NextTrailing => TrailingEdge - 1;

    /// <summary>The ring cell <paramref name="offset"/> cells past ring cell 0.</summary>
    public int RingCell(int offset) => Wrap(offset, RingCells);

    /// <summary>The world cell <paramref name="offset"/> cells past world cell 0.</summary>
    public int SourceCell(int offset) => Wrap(offset, SourceCells);

    private static int Wrap(int offset, int cells) => ((offset % cells) + cells) % cells;
}

/// <summary>
/// Target-neutral decisions for streaming a world through a camera. A target supplies its visible
/// tile size, its background buffer size, the ring its cursors wrap in, the screen columns it hides,
/// and whether that buffer can stream rows; the plan answers which edges stream, which cells each
/// step brings into view and where its cursors wrap (<see cref="Columns"/>, <see cref="Rows"/>), and
/// which cursors and scroll positions need a high byte. Each target keeps only the physical emission.
/// </summary>
public sealed record SdkCameraStreamPlan
{
    public const int TilePixels = 8;

    private SdkCameraStreamPlan(int mapWidth, int mapHeight, int streamHeight, Size2D viewport, int playfieldRows, Size2D buffer, Size2D ring, int hiddenColumns, bool bufferStreamsRows, bool repeatsVertically, bool cameraLeavesWorld)
    {
        MapWidth = mapWidth;
        MapHeight = mapHeight;
        StreamHeight = streamHeight;
        Viewport = viewport;
        PlayfieldRows = playfieldRows;
        Buffer = buffer;
        Ring = ring;
        HiddenColumns = hiddenColumns;
        BufferStreamsRows = bufferStreamsRows;
        RepeatsVertically = repeatsVertically;
        CameraLeavesWorld = cameraLeavesWorld;
    }

    /// <summary>World width in tiles.</summary>
    public int MapWidth { get; }

    /// <summary>World height in tiles.</summary>
    public int MapHeight { get; }

    /// <summary>Buffered rows of the streamed band.</summary>
    public int StreamHeight { get; }

    /// <summary>Visible tiles on screen, right of the hidden columns.</summary>
    public Size2D Viewport { get; }

    /// <summary>
    /// The screen's rows above the HUD, the playfield's (#3237), which the camera's limits count (<see cref="LargestY"/>):
    /// the viewport's height without a HUD. The streaming covers the <see cref="Viewport"/>'s rows still, since the map
    /// may show behind the HUD.
    /// </summary>
    public int PlayfieldRows { get; }

    /// <summary>
    /// The largest camera Y over <paramref name="rows"/> rows below camera Y 0, which shows their last row on the
    /// playfield's (<see cref="SdkCameraInit.LargestY"/>, #3393).
    /// </summary>
    public int LargestY(int rows) => SdkCameraInit.LargestY(rows, PlayfieldRows);

    /// <summary>Tiles in the target's background buffer.</summary>
    public Size2D Buffer { get; }

    /// <summary>
    /// Tiles of the background ring the camera's buffer cursors wrap in: the buffer, or the wider
    /// physical background a target scrolls through when its buffer streams one screen.
    /// </summary>
    public Size2D Ring { get; }

    /// <summary>
    /// Columns at the screen's left that the target hides, which a fine scroll would otherwise show
    /// half-written: the camera's trailing edge sits right of them.
    /// </summary>
    public int HiddenColumns { get; }

    /// <summary>The buffer can receive streamed rows; otherwise only columns stream.</summary>
    public bool BufferStreamsRows { get; }

    /// <summary>
    /// The world repeats every <see cref="MapHeight"/> rows (Scene.RepeatVertically), so the camera Y
    /// runs past its last row, or above its first, without end.
    /// </summary>
    public bool RepeatsVertically { get; }

    /// <summary>
    /// The camera stands anywhere above or below a world that does not repeat vertically, however short, as one that
    /// streams rows over it does (#3640, #3651): it crosses rows there too and shows the rows past the world, so a step
    /// down brings the screen's bottom row into view (<see cref="BottomRowOffset"/>) and a column carries every row the
    /// screen shows (<see cref="ColumnRows"/>).
    /// </summary>
    public bool CameraLeavesWorld { get; }

    /// <summary>
    /// The rows a camera shows past the world's last row hold the blank tile, unless the world repeats vertically and
    /// they show its first rows again (<see cref="ShownRow"/>, #3374).
    /// </summary>
    public bool BlanksRowsPastWorld => !RepeatsVertically;

    /// <summary>
    /// The world row that shows <paramref name="row"/> rows below the first of a world of <paramref name="worldRows"/>
    /// rows: the row itself, or past the world's last row the row it repeats when <paramref name="repeats"/>, else none,
    /// where the blank tile shows (#3374).
    /// </summary>
    public static int? ShownRow(int row, int worldRows, bool repeats) =>
        row < worldRows ? row : repeats ? row % worldRows : null;

    /// <summary>
    /// Whether a camera shows the blank tile in the columns outside a world of <paramref name="worldColumns"/> columns,
    /// on a screen of <paramref name="screenColumns"/>: a world narrower than the screen shows once, never its columns
    /// again (#3330); a world at least as wide repeats every <paramref name="worldColumns"/> columns, as the camera's
    /// column cursors wrap.
    /// </summary>
    public static bool BlanksColumnsPastWorld(int worldColumns, int screenColumns) => worldColumns < screenColumns;

    /// <summary>
    /// The column a camera starts at over a world of <paramref name="worldColumns"/> columns, on a screen of
    /// <paramref name="screenColumns"/>: over a world narrower than the screen, which shows once (<see
    /// cref="BlanksColumnsPastWorld"/>), left of the world by half the columns it leaves free, rounded down, so the world
    /// shows centred (#3524); else column 0. The start is a multiple of <paramref name="cells"/>
    /// (<see cref="Target2DCapabilities.CentredStartCells"/>), the one nearest the centre, a tie going to the side before
    /// the world (#3666). Portable2D's follow keeps the camera there by the same rule (follow.rcs, <c>Start</c>).
    /// </summary>
    public static int StartColumn(int worldColumns, int screenColumns, int cells) =>
        BlanksColumnsPastWorld(worldColumns, screenColumns) ? CentredStart(screenColumns - worldColumns, cells) : 0;

    // The start that leaves half of `free` cells before the world, the multiple of `cells` nearest it.
    private static int CentredStart(int free, int cells) => -((free + cells - 1) / (2 * cells) * cells);

    /// <summary>
    /// The row a camera starts at over a world of <paramref name="worldRows"/> rows that shows once from the playfield's
    /// top (<see cref="SdkSceneShape.StartRow"/>), on a playfield of <paramref name="playfieldRows"/>: over a shorter
    /// world, above it by half the rows it leaves free, so the world shows centred (#3635), as
    /// <see cref="StartColumn"/> gives the column, a multiple of <paramref name="cells"/> as there; else row 0.
    /// Portable2D's follow keeps the camera there by the same rule (follow.rcs, <c>Start</c>).
    /// </summary>
    public static int StartRow(int worldRows, int playfieldRows, int cells) =>
        worldRows < playfieldRows ? CentredStart(playfieldRows - worldRows, cells) : 0;

    /// <summary>
    /// The world column that shows <paramref name="column"/> columns right of the first of a world of
    /// <paramref name="worldColumns"/> columns: the column itself, or past the world's last column the column it repeats,
    /// else none, where the blank tile shows when <paramref name="blanksPast"/> (#3330).
    /// </summary>
    public static int? ShownColumn(int column, int worldColumns, bool blanksPast) =>
        column < worldColumns ? column : blanksPast ? null : column % worldColumns;

    /// <summary>
    /// The world column that column <paramref name="x"/> of an image shows, the image showing the world from column
    /// <paramref name="start"/> (a camera's start where the image holds it, #3604, #3611, #3626): none left of the world,
    /// else as <see cref="ShownColumn"/> gives it.
    /// </summary>
    public static int? ImageColumn(int x, int start, int worldColumns, bool blanksPast) =>
        x + start is var column and >= 0 ? ShownColumn(column, worldColumns, blanksPast) : null;

    /// <summary>A world column index exceeds one byte.</summary>
    public bool WideColumnCursor => MapWidth > byte.MaxValue;

    /// <summary>A world row index exceeds one byte.</summary>
    public bool WideRowCursor => MapHeight > byte.MaxValue;

    /// <summary>The horizontal camera pixel position exceeds one byte.</summary>
    public bool WideScrollX => Math.Max(0, (MapWidth - Viewport.Width) * TilePixels) > byte.MaxValue;

    /// <summary>The vertical camera pixel position exceeds one byte.</summary>
    public bool WideScrollY => LargestY(MapHeight) > byte.MaxValue;

    /// <summary>The world is wider than the buffer, so columns stream as the camera moves.</summary>
    public bool CanStreamColumns => MapWidth > Buffer.Width;

    /// <summary>The world is taller than the buffer and the buffer can stream rows.</summary>
    public bool CanStreamRows => BufferStreamsRows && MapHeight > Buffer.Height;

    /// <summary>
    /// Rows from the camera's top tile to the bottom streamed edge: the visible height, or, in a world
    /// that does not repeat and that the camera does not leave (<see cref="CameraLeavesWorld"/>), the band's or the
    /// world's height when both are shorter. A step down
    /// brings the screen's bottom row into view however short the band (#1800): the world's rows
    /// below the band are on screen too. Offsetting by the buffer height instead would collapse the
    /// bottom edge onto the top one.
    /// </summary>
    public int BottomRowOffset => RepeatsVertically || CameraLeavesWorld ? Viewport.Height : Math.Min(Math.Max(StreamHeight, MapHeight), Viewport.Height);

    /// <summary>
    /// The world rows the buffer holds from <paramref name="streamY"/> in a buffer of <paramref name="bufferRows"/> rows:
    /// up to its last row when the world repeats vertically, else the world's own.
    /// </summary>
    public static int SeededRows(int bufferRows, int worldRows, int streamY, bool repeats) =>
        repeats ? bufferRows - streamY : Math.Min(worldRows, bufferRows - streamY);

    /// <summary>
    /// The rows a column that holds a fixed set of the world's rows writes from <paramref name="streamY"/>: those the
    /// buffer holds, no more than the band names nor <paramref name="maximum"/>, but always the rows the screen shows
    /// from the stream row (#1800), since the rows below a short band are on screen too, and <paramref name="rowsPastBand"/>
    /// more when the target shows rows past the band. The camera's stop does not count those.
    /// </summary>
    public int FixedColumnRows(int streamY, int? maximum = null, int rowsPastBand = 0)
    {
        var held = SeededRows(Buffer.Height, MapHeight, streamY, repeats: false);
        var shown = Math.Max(StreamHeight, Math.Min(Math.Max(Viewport.Height - streamY, 0), held)) + rowsPastBand;
        return Math.Min(shown, Math.Min(held, maximum ?? int.MaxValue));
    }

    /// <summary>
    /// The rows a streamed column writes from the camera's top row so that it covers every row the screen shows
    /// (#1800): the visible height and the row a fine scroll shows part of, or the world's rows when it is shorter and
    /// does not repeat. The band's height plays no part: rows below it are on screen too. A target whose buffer keeps
    /// each world row in one place may write those rows instead (the NES's <c>NesCameraConfig.RawColumnRows</c>).
    /// </summary>
    public int CameraColumnRows => RepeatsVertically ? Viewport.Height + 1 : Math.Min(Viewport.Height + 1, MapHeight);

    /// <summary>
    /// The rows a column carries above and below its <see cref="CameraColumnRows"/> when the camera crosses rows
    /// while the column waits to show (a target's own <paramref name="requestedRows"/>): none in a world no taller than
    /// the screen, which cannot scroll vertically.
    /// </summary>
    public int ColumnSlackRows(int requestedRows) => MapHeight > Viewport.Height ? requestedRows : 0;

    /// <summary>
    /// The rows a column carries from the camera's top row and its slack above and below them (a target's own
    /// <paramref name="requestedSlack"/>). Where the camera leaves the world (<see cref="CameraLeavesWorld"/>) the column
    /// carries every row the screen shows, the one a fine scroll shows part of included, with the slack; otherwise it
    /// is <see cref="CameraColumnRows"/> with <see cref="ColumnSlackRows"/>.
    /// </summary>
    public (int Rows, int SlackRows) ColumnRows(int requestedSlack) =>
        CameraLeavesWorld ? (Viewport.Height + 1, requestedSlack) : (CameraColumnRows, ColumnSlackRows(requestedSlack));

    /// <summary>
    /// The camera's column cursors. A step brings into view the column right past the hidden ones and
    /// the visible width, which a fine scroll shows part of, and the first one right of the hidden
    /// columns; they wrap in the ring's width and the world's.
    /// </summary>
    public SdkCameraCursorAxis Columns => new(Ring.Width, MapWidth, HiddenColumns + Viewport.Width, HiddenColumns);

    /// <summary>
    /// The camera's row cursors. A step brings into view the bottom streamed edge
    /// (<see cref="BottomRowOffset"/>) and the camera's top row; they wrap in the ring's height and the
    /// world's.
    /// </summary>
    public SdkCameraCursorAxis Rows => new(Ring.Height, MapHeight, BottomRowOffset, 0);

    /// <param name="ring">The ring the buffer cursors wrap in; the buffer when null.</param>
    /// <param name="hiddenColumns">Columns at the screen's left the target hides, left of the viewport.</param>
    /// <param name="playfieldRows">The <see cref="PlayfieldRows"/>; the viewport's height when null.</param>
    /// <param name="cameraLeavesWorld">The <see cref="CameraLeavesWorld"/>.</param>
    public static SdkCameraStreamPlan Create(
        int mapWidth,
        int mapHeight,
        int streamHeight,
        Size2D viewport,
        Size2D buffer,
        bool bufferStreamsRows,
        bool repeatsVertically = false,
        Size2D? ring = null,
        int hiddenColumns = 0,
        int? playfieldRows = null,
        bool cameraLeavesWorld = false)
    {
        if (mapWidth < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(mapWidth), mapWidth, "A streamed scene needs at least one column.");
        }

        if (mapHeight < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(mapHeight), mapHeight, "A streamed scene needs at least one row.");
        }

        if (streamHeight < 1 || streamHeight > buffer.Height)
        {
            throw new ArgumentOutOfRangeException(nameof(streamHeight), streamHeight, $"The streamed band must have 1..{buffer.Height} buffered rows.");
        }

        if (viewport.Width < 1 || viewport.Height < 1 || buffer.Width < viewport.Width || buffer.Height < viewport.Height)
        {
            throw new ArgumentOutOfRangeException(
                nameof(buffer),
                $"The buffer {buffer.Width}x{buffer.Height} must cover the viewport {viewport.Width}x{viewport.Height}.");
        }

        var cursorRing = ring ?? buffer;
        if (cursorRing.Width < buffer.Width || cursorRing.Height < buffer.Height)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ring),
                $"The cursor ring {cursorRing.Width}x{cursorRing.Height} must cover the buffer {buffer.Width}x{buffer.Height}.");
        }

        if (hiddenColumns < 0 || hiddenColumns + viewport.Width > cursorRing.Width)
        {
            throw new ArgumentOutOfRangeException(
                nameof(hiddenColumns),
                hiddenColumns,
                $"The hidden columns and the viewport's {viewport.Width} must fit the ring's {cursorRing.Width}.");
        }

        var playfield = playfieldRows ?? viewport.Height;
        if (playfield < 1 || playfield > viewport.Height)
        {
            throw new ArgumentOutOfRangeException(nameof(playfieldRows), playfield, $"The playfield must have 1..{viewport.Height} rows.");
        }

        return new SdkCameraStreamPlan(mapWidth, mapHeight, streamHeight, viewport, playfield, buffer, cursorRing, hiddenColumns, bufferStreamsRows, repeatsVertically, cameraLeavesWorld);
    }
}
