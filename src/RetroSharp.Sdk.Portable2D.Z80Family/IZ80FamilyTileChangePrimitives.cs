namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Where a Z80-family target keeps the tile-change runtime's state (ADR 0016 D3.2): the change list of the plan, the
/// scratch of the shared routines, the 8x8 cell a read locates, the redraw queue, the active world and the pending one.
/// </summary>
/// <param name="count">The number of changes the list holds.</param>
/// <param name="entries">
/// The changes, each the authored column, the authored row and the tile's number, in order of row, then column, in one
/// 256-byte page (#4071).
/// </param>
/// <param name="tile">The tile a change draws.</param>
/// <param name="column">The authored column of the cell a routine reads or changes.</param>
/// <param name="row">The authored row of that cell.</param>
/// <param name="boxLeft">The first authored column a box covers.</param>
/// <param name="boxRight">The last authored column a box covers.</param>
/// <param name="boxTop">The first authored row a box covers.</param>
/// <param name="boxBottom">The last authored row a box covers.</param>
/// <param name="widthLess1">A box's width less one; the walk of Scene.TouchTiles keeps its column count there (#3708).</param>
/// <param name="heightLess1">A box's height less one.</param>
/// <param name="mask">The flags a box asks for; while a change is made, 0 when its cell changed already.</param>
/// <param name="mode">How a box answers: whether it hits, or the top of its first row with a hit.</param>
/// <param name="tilesLow">The word of the active world's first tile picture.</param>
/// <param name="xLow">The word of the world pixel X a routine reads or changes the cell under.</param>
/// <param name="yLow">The word of that pixel's Y.</param>
/// <param name="cornerXLow">The word of a box's corner X.</param>
/// <param name="cornerYLow">The word of a box's corner Y.</param>
/// <param name="changeTopLow">
/// The first of four contiguous words giving the inclusive world-pixel bounds of the changed cells: top row, bottom
/// row, left column and right column. While the list holds a change, every changed cell lies inside these bounds.
/// </param>
/// <param name="locatedColumnLow">The word of the local 8x8 column the locate routine finds under a pixel, which the collectibles read.</param>
/// <param name="locatedRow">The local 8x8 row it finds.</param>
/// <param name="parts">
/// The first of the <see cref="Z80FamilyTileChanges.PartsBytes"/> bytes of the split of a box over changed cells into
/// the parts the world answers and those its changes answer (#4127); a box that walks its probes instead keeps their
/// offsets there.
/// </param>
/// <param name="queue">The queue of the redraws of collected and changed cells the tilemap holds.</param>
/// <param name="activeWorld">The runtime id of the active world, read when more than one world holds a tile.</param>
/// <param name="pendingWorld">
/// The byte that holds 0 unless a world activation is pending, read where the plans refuse a change or a collection
/// while one is (#1694).
/// </param>
public sealed class Z80FamilyTileChangeLayout(
    ushort? count,
    ushort? entries,
    ushort? tile,
    ushort? column,
    ushort? row,
    ushort? boxLeft,
    ushort? boxRight,
    ushort? boxTop,
    ushort? boxBottom,
    ushort? widthLess1,
    ushort? heightLess1,
    ushort? mask,
    ushort? mode,
    ushort? tilesLow,
    ushort? xLow,
    ushort? yLow,
    ushort? cornerXLow,
    ushort? cornerYLow,
    ushort? changeTopLow,
    ushort? locatedColumnLow,
    ushort? locatedRow,
    ushort? parts,
    Z80FamilyRedrawQueueLayout? queue,
    ushort? activeWorld,
    ushort? pendingWorld)
{
    public ushort Count => count ?? throw Absent(nameof(Count));

    public ushort Entries => entries ?? throw Absent(nameof(Entries));

    public ushort Tile => tile ?? throw Absent(nameof(Tile));

    public ushort Column => column ?? throw Absent(nameof(Column));

    public ushort Row => row ?? throw Absent(nameof(Row));

    public ushort BoxLeft => boxLeft ?? throw Absent(nameof(BoxLeft));

    public ushort BoxRight => boxRight ?? throw Absent(nameof(BoxRight));

    public ushort BoxTop => boxTop ?? throw Absent(nameof(BoxTop));

    public ushort BoxBottom => boxBottom ?? throw Absent(nameof(BoxBottom));

    public ushort WidthLess1 => widthLess1 ?? throw Absent(nameof(WidthLess1));

    public ushort HeightLess1 => heightLess1 ?? throw Absent(nameof(HeightLess1));

    public ushort Mask => mask ?? throw Absent(nameof(Mask));

    public ushort Mode => mode ?? throw Absent(nameof(Mode));

    public ushort TilesLow => tilesLow ?? throw Absent(nameof(TilesLow));

    public ushort XLow => xLow ?? throw Absent(nameof(XLow));

    public ushort YLow => yLow ?? throw Absent(nameof(YLow));

    public ushort CornerXLow => cornerXLow ?? throw Absent(nameof(CornerXLow));

    public ushort CornerYLow => cornerYLow ?? throw Absent(nameof(CornerYLow));

    public ushort ChangeTopLow => changeTopLow ?? throw Absent(nameof(ChangeTopLow));

    public ushort LocatedColumnLow => locatedColumnLow ?? throw Absent(nameof(LocatedColumnLow));

    public ushort LocatedRow => locatedRow ?? throw Absent(nameof(LocatedRow));

    public ushort Parts => parts ?? throw Absent(nameof(Parts));

    public Z80FamilyRedrawQueueLayout Queue => queue ?? throw Absent(nameof(Queue));

    public ushort ActiveWorld => activeWorld ?? throw Absent(nameof(ActiveWorld));

    public ushort PendingWorld => pendingWorld ?? throw Absent(nameof(PendingWorld));

    private static InternalCompilerError Absent(string name) =>
        new($"The tile-change routines read {name}, whose RAM the program reserved none for.");
}

/// <summary>
/// Where a Z80-family target keeps Scene.Collect's state beside the tile-change runtime's (ADR 0016 D3.2): the box's
/// corner, the kind a call takes and its count, the scratch of a collectible's lookup and its bits, which hold one
/// bit per collectible in a run that does not cross a 256-byte page.
/// </summary>
/// <param name="CornerXLow">The word of a call's box corner X.</param>
/// <param name="CornerYLow">The word of its corner Y.</param>
/// <param name="KindBits">The kind a call takes, shifted to the kind's place in a flags byte.</param>
/// <param name="Count">The collectibles a call took so far.</param>
/// <param name="Index">The index of the collectible a lookup found.</param>
/// <param name="End">The end of the run of collectibles a lookup scans.</param>
/// <param name="Bits">The first byte of the bits.</param>
/// <param name="BitBytes">The bytes the bits take.</param>
public sealed record Z80FamilyCollectibleLayout(
    ushort CornerXLow,
    ushort CornerYLow,
    ushort KindBits,
    ushort Count,
    ushort Index,
    ushort End,
    ushort Bits,
    int BitBytes);

/// <summary>
/// What the shared tile-change and collectible emitters (<see cref="Z80FamilyTileChanges"/>,
/// <see cref="Z80FamilyCollectibles"/>) need from a Z80-family target (ADR 0016 D3.2): the builder, the layout, the language core's operand services and the hardware primitives. No
/// member takes a plan type: the emitter reads the plan, the target answers about its machine.
/// </summary>
public interface IZ80FamilyTileChangePrimitives
{
    IZ80FamilyCodeBuilder Builder { get; }

    Z80FamilyTileChangeLayout Layout { get; }

    Z80FamilyCollectibleLayout CollectibleLayout { get; }

    /// <summary>Whether some query of the program reads the world's flags, so the routines that read a changed world's tiles one at a time are emitted.</summary>
    bool QueriesReadFlags { get; }

    /// <summary>Whether the program reads a cell's current entry from the change list (#4074), so <c>settile_change</c> is emitted.</summary>
    bool ReadsTileChanges { get; }

    /// <summary>
    /// The routine a change asks for room in the streamed edges that redraw its cell, or none: Column and Row = the
    /// cell, Mask = 0 when the cell changed already; carry set when an edge has no room for it.
    /// </summary>
    string? RoomLabel { get; }

    /// <summary>
    /// Jumps to <paramref name="once"/> while the tilemap holds each column of the active world at one place, so that a
    /// tile's redraw is one write. Asked only where the queue's <see cref="Z80FamilyRedrawQueueLayout.WritesPerTile"/>
    /// is more than 1. Changes only A.
    /// </summary>
    void EmitJumpWhenActiveWorldHeldOnce(string once) =>
        throw new InternalCompilerError("Only a target whose tilemap holds a world's column at several places tells the worlds it holds once.");

    void EmitByteExpressionToA(SdkByteExpression expression);

    void EmitWordExpressionToA(SdkWordExpression expression, bool highByte);

    /// <summary>DE = a word expression plus <paramref name="offset"/>, without touching WordScratch.</summary>
    void EmitWordExpressionToDe(SdkWordExpression expression, int offset = 0);

    /// <summary>HL = a word expression plus <paramref name="offset"/>, without touching WordScratch, keeping DE when <paramref name="keepDe"/> is true.</summary>
    void EmitWordExpressionToHl(SdkWordExpression expression, int offset = 0, bool keepDe = false);

    /// <summary>Loads the target's world box corner from <paramref name="x"/> and <paramref name="y"/>.</summary>
    void EmitWorldBoxCorner(SdkWordExpression x, int xOffset, SdkWordExpression y, int yOffset);

    /// <summary>Given Y already in DE, finishes loading the target's world box corner with <paramref name="x"/> in HL.</summary>
    void EmitWorldBoxXWithYInDe(SdkWordExpression x, int xOffset);

    /// <summary>Given X in HL and Y in DE, commits Y to the target's world box corner location.</summary>
    void EmitWorldBoxYFromDe();

    /// <summary>
    /// HL = a local 8x8 column (or, for <paramref name="rows"/>, row) of the active world: jumps to
    /// <paramref name="outside"/> unless it is below the world's width (or height). Keeps HL; may clobber A, B and C.
    /// </summary>
    void EmitJumpUnlessBelowWorldSize(bool rows, string outside);

    /// <summary>
    /// The body of a routine that reads the world as it holds it: XLow, YLow = a world pixel, A = the flags byte of
    /// the active world's cell under it as the target's world queries read it, then RET (or a jump to a routine that returns). It may
    /// call the shared locate routine, <see cref="Z80FamilyTileChanges.LocateLabel"/>. May clobber every register.
    /// </summary>
    void EmitWorldFlags();

    /// <summary>
    /// A call of the target's walk of a box of cells as the world holds it, as its world box queries make (#4127):
    /// HL = the box's first world pixel X, DE = its first world pixel Y, B = its width less one, C = its height less
    /// one, A = the flags it asks for: carry when a cell of the box has one of them. A cell outside the active world
    /// has none. May clobber every register.
    /// </summary>
    void EmitCallWorldBox();

    /// <summary>Whether the program asks a box query of the world or the camera, whose guard calls settile_box.</summary>
    bool AsksBoxQueries { get; }

    /// <summary>Whether the program walks the rows of a box of more than one cell (Scene.TouchTiles), which touch_rows reads.</summary>
    bool WalksBoxRows { get; }

    /// <summary>HL = the world X of the screen's left edge, which a camera query's screen X counts from. May clobber A, D and E.</summary>
    void EmitCameraLeftToHl();

    /// <summary>
    /// Whether <see cref="EmitCallWorldBox"/> returns a hit row relative to the box's top row (Master System) rather
    /// than an absolute world row index (Game Boy).
    /// </summary>
    bool WorldBoxReturnsRelativeRow { get; }

    /// <summary>
    /// Column wrap mode of the program's camera box queries, read straight from <see cref="SdkAabbQueryPlan"/>.
    /// </summary>
    SdkAabbColumnWrap BoxColumnWrap { get; }

    /// <summary>
    /// For camera boxes whose <see cref="SdkAabbBoxCoordinates.CountsColumnsRound"/> is set: when
    /// <paramref name="unwrappedLabel"/> is non-null (<see cref="SdkAabbBoxCoordinates.MixesColumnWrap"/>), jumps to
    /// <paramref name="unwrappedLabel"/> leaving <c>CornerXLow</c> untouched if the active scene shows once at run
    /// time; otherwise wraps the signed world pixel at <c>CornerXLow</c> into <c>[0, activeWidth * 8 - 1]</c>, stores
    /// the wrapped start back into <c>CornerXLow</c>, and returns <c>HL = wrappedStart</c> and
    /// <c>DE = activeWidth * 8</c> (pixel width). May clobber every register.
    /// </summary>
    void EmitWrapCornerXAndPixelWidthToDe(string? unwrappedLabel);
}
