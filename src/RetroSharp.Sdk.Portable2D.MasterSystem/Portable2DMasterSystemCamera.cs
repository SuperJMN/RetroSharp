namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.Core;
using RetroSharp.MasterSystem;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;
using Scroll = RetroSharp.MasterSystem.Lowering.MasterSystemLoweringMemory.VBlankScroll;

/// <summary>Camera streaming geometry used when placing a held camera (#1509, #3331).</summary>
internal sealed record Portable2DMasterSystemHeldPlacePlan(
    bool StreamsColumns,
    bool StreamsRows,
    int ColumnTrailingEdge,
    int ColumnLeadingEdge,
    int ColumnSourceCells,
    int RowRingCells,
    int RowSourceCells,
    int VerticalWrapLines,
    ushort? RuntimeWidthAddress,
    ushort? RuntimeHeightAddress);

/// <summary>
/// The camera over a Scene.Map or Scene.Load world: the name table holds the world around the camera, and
/// Camera.Apply moves the camera toward the position Camera.SetPosition asked for, at most 8 pixels
/// per axis, writes the one column and one row of tiles that move brings into view, and sets the
/// VDP scroll registers. The application has two phases (#1566, #1571, #2158): Camera.Apply only steps the camera,
/// wherever the loop calls it, and the next frame wait writes the column, the row and the scroll registers in the
/// vertical blank that uploads the sprites drawn with that camera. A program that never waits for frames has the
/// application wait for that vertical blank itself, as a frame wait would.
/// </summary>
/// <remarks>
/// <para>
/// The name table is 32 columns wide, as wide as the screen, so it has no spare column to fill ahead
/// of the camera. The VDP blanks the leftmost 8 pixels instead: the visible world is the 248 pixels
/// from camera X + 8, at most 32 tiles, and the column under the blank one is the one rewritten.
/// </para>
/// <para>
/// Vertically the name table holds 28 rows for 24 visible, so the camera wraps at 224 lines and
/// streams rows into the spare ones. A camera that only scrolls horizontally keeps the world as a band
/// of rows from <see cref="MasterSystemWorld.StreamY"/>; one that scrolls vertically needs the world
/// to start at the top row and repeats it every <see cref="MasterSystemWorld.Height"/> rows.
/// </para>
/// <para>
/// The Game Gear's LCD shows the 160x144 window of that image from (48, 24): the scroll registers add
/// the window's offset, the camera plans for 20x18 tiles, and the 12 spare columns take the edge a
/// step writes, so no column is blanked.
/// </para>
/// </remarks>
public sealed partial class Portable2DMasterSystemCamera
{
    internal const string ResetLabel = "camera_reset";
    internal const string ResetStateLabel = "camera_reset_state";
    private const string ApplyLabel = "camera_apply";
    internal const string StepXLabel = "camera_step_x";
    internal const string StepYLabel = "camera_step_y";
    internal const string CommitLabel = "camera_commit";
    private const string WriteColumnLabel = "camera_write_column";
    private const string WriteRowLabel = "camera_write_row";
    private const string StageRowLabel = "camera_stage_row";
    private const string StageLabel = "camera_stage";
    private const string RowRunLabel = "camera_row_run";
    private const string ColumnTableLabel = "camera_world_columns";

    /// <summary>
    /// The one routine that writes the scene's rows whole with the display off (uncover, placing a held camera, or
    /// restart, #3996), looping <see cref="StageSceneRowOneLabel"/> and <see cref="WriteRowLabel"/>.
    /// </summary>
    internal const string SceneWriteLabel = "scene_write";

    /// <summary>
    /// Over a scene no camera streams, whose HUD is the name table's last rows, in a program whose page may take them
    /// (<see cref="Portable2DMasterSystemScenePage.CoversHudRows"/>, #4290): the routine that writes the HUD's rows again,
    /// whole, from its kept cells, with the display off. It clobbers every register and leaves interrupts on.
    /// </summary>
    internal const string HudWriteLabel = "scene_write_hud";
    private const string StageSceneRowOneLabel = "scene_row_stage";
    private const string ScrollLabel = "camera_scroll";
    private const string StageBlankLabel = "camera_stage_blank";
    private const string RowInWorldLabel = "camera_row_in_world";
    private const string RowOnScreenLabel = "camera_row_on_screen";
    private const string BlankRowsLabel = "camera_blank_rows";
    private const string BlankRowsEndLabel = "camera_blank_rows_end";
    private const string ColumnInWorldLabel = "camera_column_in_world";
    private const string StageColumnLabel = "camera_stage_column";
    private const string StageBlankColumnLabel = "camera_stage_blank_column";
    private const string WriteBlankColumnLabel = "camera_write_blank_column";
    private const string StageBlankOutsideLabel = "camera_stage_blank_outside";

    // Built-in tile 0, every pixel entry 0: the rows a camera shows outside a scene that does not repeat vertically (#3374).
    private const byte BlankTile = 0;

    // The edges an axis queue holds: one column or row waits for the commit at a time (PendingColumn, PendingRow),
    // so the camera crosses one tile edge a frame on each axis.
    private const int QueuedEdgesPerAxis = 1;
    // The program's Camera.Init, which every later one repeats (SdkCameraInit.Setup, #3686), or the camera over the world
    // in a program that uses the camera and names none.
    private readonly SdkCameraInitCall? setup;

    private int NameTableColumns => hardware.NameTableColumns;

    private int NameTableRows => hardware.NameTableRows;

    private int NameTableRowBytes => hardware.NameTableRowBytes;

    private int VerticalWrapLines => NameTableRows * 8;

    // The name table as a VDP write address, and the high byte one row past its last.
    private ushort NameTableWrite => hardware.VramWriteCommand(hardware.NameTableVramAddress);

    private byte NameTableWriteEndHigh => (byte)((NameTableWrite + (NameTableRows * NameTableRowBytes)) >> 8);

    // The height the camera's setup names, over a world that repeats vertically the world's: Camera.VerticalScrollMax
    // answers within it, or, in a program that never moves the camera, within the camera over the world (#1717).
    internal int? CameraHeight => setup is null ? null : World.RepeatsVertically ? Rules().WorldHeight : setup.Height;

    // The screen's tile rows: 24 on the Master System, 18 in the Game Gear's window.
    private int VisibleRows => profile.Capabilities.ScreenTiles.Height;

    // The rows the camera's limits count: the screen's less the HUD's (#3237), which its stream plan counts too (#3393).
    public int PlayfieldRows { get; }

    /// <summary>The screen's tile rows, which a world must fit to scroll only sideways.</summary>
    internal int ScreenHeightTiles => VisibleRows;

    private bool HasColumnLists => tileChanges?.HasColumnLists ?? false;

    // Whether the column a step brings into view is staged in RAM when the step takes it, for the commit to copy
    // (#4715): in a program that collects or changes tiles, whose cells go into the staged column, or that shows bands,
    // whose columns are lists of cells. Another program's commit writes the column from the scene, which costs its steps
    // nothing.
    private bool StagesColumns => Features.StreamsColumns && (HasColumnLists || HasBands);

    private bool HasRowLists => tileChanges?.HasRowLists ?? false;

    private bool HasRedraws => tileChanges?.UsesQueue ?? false;

    /// <summary>The world rows the name table holds from the top row cursor, which a column writes.</summary>
    internal int StreamedRows => Plan.Rows.LeadingEdge - Plan.Rows.TrailingEdge + 1;

    /// <summary>The world columns the name table holds, from the camera's left tile past the blanked ones.</summary>
    internal int ResidentColumns => Plan.Columns.LeadingEdge - Plan.Columns.TrailingEdge + 1;

    /// <summary>The plan's ring: the name table's columns and rows, which the cursors wrap in.</summary>
    internal Size2D Ring => Plan.Ring;

    // A screen as wide as the name table has no spare column for the edge a step writes, so the VDP
    // blanks the leftmost one and the screen shows 31 columns and a fine scroll part of one more. The
    // Game Gear's 20-column window leaves 12 spare, and blanks none.
    private int BlankedColumns => BlankedColumnsFor(profile);

    private static int BlankedColumnsFor(MasterSystemProfile profile) =>
        profile.Capabilities.ScreenTiles.Width == profile.Capabilities.BackgroundBufferTiles.Width ? 1 : 0;

    // The streaming viewport the shared camera plan sees: the rows a screen shows, and the columns
    // right of the blanked one.
    private Size2D StreamingViewport => new(profile.Capabilities.ScreenTiles.Width - BlankedColumns, VisibleRows);

    private Size2D NameTableBuffer => new(NameTableColumns, NameTableRows);

    private readonly IZ80FamilyCodeBuilder builder;
    private readonly IMasterSystemHardwarePrimitives hardware;
    private readonly Portable2DMasterSystemRam ram;
    private readonly IZ80FamilyRamAllocator ramAllocator;
    private readonly Portable2DMasterSystemBackgroundSetup background;
    private readonly MasterSystemWorld? world;
    private readonly MasterSystemProfile profile;
    private readonly bool activatesWorlds;
    private readonly IReadOnlySet<Sdk2DCallSite> restarts;
    private readonly MasterSystemWorldSizesSummary? sizes;
    internal Portable2DMasterSystemWorldActivationEmitter ActivationEmitter { get; }
    private Portable2DMasterSystemTileChanges? tileChanges;
    private Portable2DMasterSystemTilemapWrites? tilemapWrites;
    private readonly Portable2DMasterSystemScenePage page;
    private readonly bool holdsDisplay;
    private MasterSystemLineTable? table;

    internal Portable2DMasterSystemCamera(
        MasterSystemVideoSetup setup,
        Sdk2DProgram operations,
        Portable2DMasterSystemBackgroundSetup background,
        Portable2DMasterSystemRam ram,
        Portable2DMasterSystemScenePage page)
    {
        builder = setup.Builder;
        hardware = setup.Hardware;
        this.ram = ram;
        ramAllocator = setup.Ram;
        this.page = page;
        this.background = background;
        ActivationEmitter = new Portable2DMasterSystemWorldActivationEmitter(background.Video, this, setup, ram);
        world = background.World;
        profile = setup.Hardware.Profile;
        activatesWorlds = background.Video.ActivatesWorlds;
        restarts = SdkCameraInit.Restarts(operations.CameraProgram, background.Video.ActivatesWorlds);
        sizes = background.WorldSizes;
        PlayfieldRows = background.PlayfieldRows;
        Features = background.StaticSetup.Camera;
        IsUsed = background.StaticSetup.StreamsScene;
        holdsDisplay = background.Video.HoldsDisplay;
        this.setup = SdkCameraInit.Setup(operations.CameraProgram, operations.CollisionProgram, Rules);
        ram.ReserveCamera(
            setup.Ram,
            position: Resets,
            edges: IsUsed,
            sceneRows: StagesSceneRows,
            stagedRow: StagesRows);
    }

    private Portable2DMasterSystemRam.CameraBlock Cam => ram.Camera.Required();

    private Portable2DMasterSystemRam.CameraEdgesBlock CamEdges => ram.CameraEdges.Required();

    private Portable2DMasterSystemRam.WorldActivationBlock Activation => ram.WorldActivation.Required();

    private Portable2DMasterSystemRam.SceneRowsBlock SceneRowsRam => ram.SceneRows.Required();

    private ushort StagedRowStart => ram.StagedRow.Required().Start;

    private ushort StagedColumnStart => ram.StagedColumn.Required().Start;

    private int StagedColumnBytes => NameTableRows;

    /// <summary>The library's RAM blocks this camera reads, which its siblings read too.</summary>
    internal Portable2DMasterSystemRam Ram => ram;

    /// <summary>
    /// The bytes, each nonzero while an edge waits for the next vertical blank's commit: the column and the row a step
    /// left, under a camera the program places that streams them, and a band's staged row.
    /// </summary>
    internal IReadOnlyList<ushort> PendingNameTableEdges =>
    [
        .. HasBands ? [Bands.Count] : IsUsed && Features.StreamsColumns ? [CamEdges.PendingColumn] : Array.Empty<ushort>(),
        .. IsUsed && Features.StreamsRows ? [CamEdges.PendingRow] : Array.Empty<ushort>(),
        .. WritesSceneRows ? [SceneRowsRam.Staged] : Array.Empty<ushort>(),
    ];

    /// <summary>
    /// The byte, nonzero while the bands bring in more cells than a column has, which then take the time of one more job of
    /// the vertical blank.
    /// </summary>
    internal IReadOnlyList<ushort> PendingSecondColumn => HasBands ? [Bands.SecondColumn] : [];

    /// <summary>What the capacity report says of the rows and the columns this camera stages.</summary>
    internal IReadOnlyList<string> CapacityNotes =>
    [
        .. IsUsed && Features.StreamsRows
            ? [$"camera rows: the camera streams rows, which stage the row they bring into view in {ram.StagedRow.Required().Length} bytes of RAM at ${StagedRowStart:X4}, outside the vertical blank."]
            : Array.Empty<string>(),
        .. ram.StagedColumn is { } column
            ? [$"camera columns: the camera streams columns over {(HasBands ? "bands that move at speeds of their own" : "tiles the program collects or changes")}, so it stages the column it brings into view in {column.Length} bytes of RAM at ${column.Start:X4}, outside the vertical blank."]
            : Array.Empty<string>(),
    ];

    internal void AttachTileChanges(Portable2DMasterSystemTileChanges value)
    {
        tileChanges = value;
        if (StagesColumns)
        {
            ram.ReserveStagedColumn(ramAllocator, NameTableRows, HasBands);
        }

        ReserveBands();
    }

    internal void AttachTilemapWrites(Portable2DMasterSystemTilemapWrites value) => tilemapWrites = value;

    internal IReadOnlyList<int>? WorldHeights => sizes?.Worlds.Select(w => w.Height).ToArray();

    // What a Camera.Init names over the world: its width and stream row, and up to its rows, which the camera over the
    // world covers.
    internal SdkCameraInitRules Rules() =>
        new(TargetId, Shape.Width, Shape.Height) { WorldRow = Shape.StreamY, StartsAtWorldRow = true, CoversWorldWidth = true };

    internal bool ShapeRepeatsVertically => Shape.RepeatsVertically;

    internal bool WorldRepeatsVertically => World.RepeatsVertically;

    internal int ShapeHeight => Shape.Height;

    internal IReadOnlySet<Sdk2DCallSite> Restarts => restarts;

    /// <summary>
    /// Whether a later Camera.Init draws the screen again (<see cref="SdkCameraInit.Restarts"/>), as the boot drew it, for
    /// a camera that streams.
    /// </summary>
    internal bool RestartsScreen => IsUsed && restarts.Count != 0 && WritesEdges;

    internal int ConstantStartRow => ConstantStart.Row;

    public SdkCameraStreamingFeatures Features { get; }

    internal SourceSpan VerticalRepeatAt => background.StaticSetup.VerticalRepeatAt;

    /// <summary>The target the camera is built for, as diagnostics name it.</summary>
    internal string TargetId => profile.Id;

    /// <summary>The width of the screen the camera shows, which a camera box at a constant screen X must fit.</summary>
    internal int ScreenWidth => profile.Capabilities.ScreenPixels.Width;

    /// <summary>
    /// How many columns past the camera's left tile the left column cursor stays: the blanked column
    /// on the Master System, none on the Game Gear.
    /// </summary>
    internal int LeftSourceOffset => Plan.Columns.TrailingEdge;

    /// <summary>Whether the program places the camera, so boot resets it and the routines are emitted.</summary>
    public bool IsUsed { get; }

    /// <summary>
    /// Whether boot and each activation commit put the camera at its start (<see cref="ResetLabel"/>): the program places
    /// it, or it starts left of a scene narrower than the screen or above one shorter than the playfield, where Camera.X,
    /// Camera.Y, Sprite.DrawWorld and the camera's boxes read it even in a program with no camera call (#3604, #3635).
    /// </summary>
    public bool Resets => IsUsed || Features.StartsOffOrigin != ScrollAxes.None;

    /// <summary>
    /// For the activation's descriptors: the column the camera starts at over each world, by its activated id, in a
    /// program whose worlds differ in size and that starts the camera left of one narrower than the screen, which the
    /// reset then reads from RAM; else null.
    /// </summary>
    public Func<int, int>? DescriptorStart =>
        sizes is not null && StartsLeft ? id => Start(background.ActivatedWorld(id), Features).Column : null;

    // Where the camera and the image start over a world, as the program's camera says
    // (SdkCameraStreamingFeatures.StartOver): left of one narrower than the screen (#3524) and above one shorter than the
    // playfield that shows once from its top (#3635), which shows centred.
    private static SdkCameraStart Start(MasterSystemWorld shown, SdkCameraStreamingFeatures features) =>
        features.StartOver(new Size2D(shown.Width, shown.Height), shown.StreamY);

    // The start of every world a program whose worlds have one size shows. Where they differ in size, each activation's
    // descriptor gives its world's start on the axes a world starts off 0 on (DescriptorStart, DescriptorStartRow), and
    // the others start at 0.
    private SdkCameraStart ConstantStart => world is null || sizes is not null ? default : Start(world, Features);

    /// <summary>
    /// For the activation's descriptors: the row the camera starts at over each world, by its activated id, in a program
    /// whose worlds differ in size and that starts the camera above a scene shorter than the playfield, which the reset
    /// then reads from RAM; else null.
    /// </summary>
    public Func<int, int>? DescriptorStartRow =>
        sizes is not null && StartsAbove ? id => Start(background.ActivatedWorld(id), Features).Row : null;

    // Whether the camera may start above row 0, as the program's camera says: over worlds of several sizes, each
    // activation's descriptor gives its world's start row.
    private bool StartsAbove => Features.StartsOffOrigin.HasFlag(ScrollAxes.Vertical);

    /// <summary>
    /// The name table row a world's first row shows at under a camera that does not stream rows: its stream row, below
    /// it by the rows above the world its start shows. No call moves such a camera vertically, so the image holds its
    /// start (<see cref="SdkCameraStart.ImageRow"/>, #3635): its name table rows are the screen's, where the background
    /// HUD, Text.Print and Tilemap.Set stay, and register 9 stays at the window's Y.
    /// </summary>
    internal static int ImageRow(MasterSystemWorld shown, SdkCameraStreamingFeatures features) =>
        shown.StreamY - Start(shown, features).ImageRow;

    /// <summary>
    /// A = A plus the name table row the active world's first row shows at (<see cref="ImageRow"/>): a constant, or, where
    /// it varies with the world, row 0 less the active world's start row its activation copied to RAM (every world starts
    /// at one stream row, and a world that starts above it starts at row 0). Keeps BC, DE and HL.
    /// </summary>
    public void EmitAddImageRowToA()
    {
        if (DescriptorStartRow is null)
        {
            var row = world is null ? 0 : ImageRow(world, Features);
            if (row != 0)
            {
                builder.AddAImmediate(unchecked((byte)(row)));
            }

            return;
        }

        builder.Emit(0xE5); // PUSH HL
        builder.LoadHl(Activation.StartRow);
        builder.Emit(0x96); // SUB (HL): the rows above the world the start shows
        builder.Emit(0xE1); // POP HL
    }

    // A = A less the name table row the active world's first row shows at, as EmitAddImageRowToA adds it: A name-table
    // row's world row under a camera that does not stream rows. Clobbers HL.
    private void EmitSubtractImageRowFromA()
    {
        if (DescriptorStartRow is null)
        {
            var row = world is null ? 0 : ImageRow(world, Features);
            if (row != 0)
            {
                builder.SubtractAImmediate(unchecked((byte)(row)));
            }

            return;
        }

        builder.LoadHl(Activation.StartRow);
        builder.Emit(0x86); // ADD A,(HL): the rows above the world the start shows, back
    }

    // Whether the camera may start left of column 0, as the program's camera says (#3620): over worlds of several sizes,
    // each activation's descriptor gives its world's start.
    private bool StartsLeft => Features.StartsOffOrigin.HasFlag(ScrollAxes.Horizontal);

    // Whether the camera's start shows in the name table's image rather than through register 8 (#3604), as the camera's
    // description says (#3631): a camera that starts left of a scene and that no call moves horizontally, whose name
    // table columns are the screen's, where the background HUD, Text.Print, Tilemap.Set and the screen effects' scrolls
    // stay, so the image shows the world from the start column and register 8 stays at the window's X.
    private static bool ImageHoldsStart(SdkCameraStreamingFeatures features) => features.ImageHoldsStartOn.HasFlag(ScrollAxes.Horizontal);

    /// <summary>
    /// Whether the camera scrolls on a screen as wide as the name table, so boot blanks the leftmost
    /// column: the name table has no spare column, and the one under the blank is rewritten as the
    /// camera moves. The Game Gear's window leaves spare columns.
    /// </summary>
    public bool BlanksLeftColumn => BlanksLeftColumnFor(Features, profile);

    /// <summary>The pixels at the screen's left that boot blanks (<see cref="BlanksLeftColumn"/>), 0 when it blanks none.</summary>
    public int BlankedLeftPixels => BlanksLeftColumn ? BlankedColumns * 8 : 0;

    private static bool BlanksLeftColumnFor(SdkCameraStreamingFeatures features, MasterSystemProfile profile) =>
        (features.StreamsColumns || features.StreamsRows) && BlankedColumnsFor(profile) != 0;

    /// <summary>
    /// Whether at least one scene of the program shows once, so the columns outside a non-repeating scene show the blank
    /// tile, never its columns again (#3330, #3900, #4016). A program whose scenes all declare Scene.RepeatHorizontally
    /// keeps only the repeating path.
    /// </summary>
    internal bool ShowsAnySceneOnce => world is not null && Features.ShowsAnySceneOnceHorizontally;

    /// <summary>
    /// Whether the program activates both a scene that declares Scene.RepeatHorizontally and one that shows once, so
    /// the camera and collision routines check the active scene's flag in RAM (#4016).
    /// </summary>
    public bool MixesHorizontalRepeat => world is not null && Features.MixesHorizontalRepeat;

    /// <summary>
    /// For <see cref="MixesHorizontalRepeat"/>: carry set when the active scene declares Scene.RepeatHorizontally.
    /// Changes only A and flags.
    /// </summary>
    public void EmitCarryWhenActiveSceneRepeats()
    {
        builder.LoadA(Activation.RepeatsHorizontally);
        builder.Emit(0x0F); // RRCA: bit 0 (0 or 1) into carry
    }

    /// <summary>
    /// Whether the camera's own writes find a column's place in the scene from its X (#3330): a camera that streams
    /// columns over at least one scene that shows once. One that does not stream columns shows the single copy the boot drew.
    /// </summary>
    internal bool BlanksColumns => Features.StreamsColumns && ShowsAnySceneOnce;

    // Whether a staged row's columns outside a scene that shows once take the blank tile (#3330): its cursors wrap to the
    // scene's first columns whether or not the camera streams columns. A fixed scene reads its placed name table, which
    // already holds the blank tile outside a narrow scene.
    private bool BlanksStagedColumns => WritesEdges && StagesRows && ShowsAnySceneOnce;

    // Whether any path stages rows into the staged row: a camera that streams rows, a band, or whole-scene writes.
    private bool StagesRows => Features.StreamsRows || StagesSceneRows;

    // Whether a staged row may take the blank tile in every column: past a non-repeating scene, a box row, or outside a
    // fixed scene's drawn rows.
    private bool StagesBlankRows => Features.StreamsRows ? Plan.BlanksRowsPastWorld || page.ShowsBand : StagesSceneRows;

    /// <summary>
    /// Which column and row each camera step writes, from the shared camera plan: the name table holds
    /// the world columns from the camera's left tile past the blanked ones (+ 1 on the Master System,
    /// + 0 on the Game Gear) to its leading column, and the rows from its top tile to the bottom edge.
    /// </summary>
    private SdkCameraStreamPlan Plan => PlanFor(Shape, Features);

    // The world the camera code is built for: the program's, or the largest of the worlds it activates when they differ
    // in size (#2271), whose routines then read the active world's size from RAM (WidthLow, HeightLow, BandRows).
    private MasterSystemWorld Shape => sizes?.Largest ?? World;

    // The active world's width and height at run time, when the worlds differ in size; the plan's constants otherwise.
    private ushort? RuntimeWidth => sizes is null ? null : Activation.WidthLow;

    private ushort? RuntimeHeight => sizes is null ? null : Activation.HeightLow;

    private MasterSystemCameraEdgePrimitives EdgePrimitives => new(builder, ram);

    private Portable2DZ80FamilyCameraEdges Edges => new(EdgePrimitives);

    internal SdkCameraStepPlan Step => SdkCameraStepPlan.Create(PlanFor(sizes?.Largest ?? World, Features), World.StreamY, Features, StepTarget);

    // The Master System facts of the camera's step. Its queues never fill at a crossing: the camera takes one step
    // between two commits, which write every edge it queued. Their vertical blank writes the column and the row
    // together, with the lists of the cells they redraw (#2232).
    private SdkCameraStepTarget StepTarget => new()
    {
        HorizontalEdgesPerFrame = QueuedEdgesPerAxis,
        VerticalEdgesPerFrame = QueuedEdgesPerAxis,
        ColumnAndRowWaitTogether = Features.StreamsColumns && Features.StreamsRows,
        CommitsColumnAndRowTogether = true,
    };

    private SdkCameraStreamPlan PlanFor(MasterSystemWorld world, SdkCameraStreamingFeatures features) =>
        SdkCameraStreamPlan.Create(
            world.Width,
            world.Height,
            features.StreamsRows ? NameTableRows : world.BandRows,
            StreamingViewport,
            NameTableBuffer,
            bufferStreamsRows: features.StreamsRows,
            repeatsVertically: world.RepeatsVertically,
            hiddenColumns: BlankedColumns,
            playfieldRows: PlayfieldRows);

    /// <summary>
    /// Checks the world a program's camera and SDK operations need, once they are collected, and
    /// draws the world into the boot name table around the camera's start, or each world a program
    /// activates into the name table its activation copies.
    /// </summary>
    internal static void PlaceWorld(MasterSystemVideoImage image, SdkCameraStreamingFeatures features)
    {
        if (image.World is not { } world)
        {
            return;
        }

        if (features.StreamsRows)
        {
            if (world.StreamY != 0)
            {
                throw Diagnostics.Error(
                    features.StreamsRowsAt,
                    DiagnosticCodes.SdkOperationTarget,
                    $"Target '{image.Profile.Id}' scrolls a scene vertically only when it starts at the top row; it starts at row {world.StreamY}. Start the scene at row 0.");
            }

            // Worlds of different sizes all stream through the tallest's byte cursors.
            var height = image.WorldSizes?.Height ?? world.Height;
            if (height > byte.MaxValue)
            {
                throw Diagnostics.Error(
                    features.StreamsRowsAt,
                    DiagnosticCodes.SdkOperationTarget,
                    $"Target '{image.Profile.Id}' scrolls scenes up to {byte.MaxValue} rows tall vertically; this scene has {height}. Use a shorter scene or keep the camera fixed vertically.");
            }
        }

        if (image.ActivatesWorlds)
        {
            // Each world is drawn into its own name table, which its activation copies.
            image.DrawActivatedWorlds((activatedWorld, setTile) => DrawWorld(activatedWorld, features, image.Profile, setTile));
            return;
        }

        image.DrawWorld(setTile => DrawWorld(world, features, image.Profile, setTile));
    }

    internal static void CollectRomData(MasterSystemRomDataContext context, Portable2DMasterSystemBackgroundSetup background)
    {
        if (!background.StaticSetup.StreamsScene)
        {
            return;
        }

        if (background.Video.ActivatesWorlds)
        {
            foreach (var scene in background.Video.ActivatedWorlds)
            {
                foreach (var blob in WorldTable(scene.Tiled.World, scene.Id, background.WorldSizes?.TilesSplit ?? false).RomDataBlobs())
                {
                    context.RomData.Add(blob);
                }
            }

            return;
        }

        if (background.World is { } world)
        {
            foreach (var blob in WorldTable(world).RomDataBlobs())
            {
                context.RomData.Add(blob);
            }
        }
    }

    // Draws the world around the camera's start (#3524): every name table row of a vertically scrolling or
    // repeating world, or the band of rows from its image row: StreamY, or below it where the image holds a start above
    // a world shorter than the playfield (#3635). A column outside a world narrower than the screen shows the blank tile
    // (#3330), as a row past one that does not repeat vertically does (#3374).
    private static void DrawWorld(MasterSystemWorld world, SdkCameraStreamingFeatures features, MasterSystemProfile profile, Action<int, int, int> setTile)
    {
        int Tile(int column, int row) =>
            BootSource(world, column, StartColumn(world, row, features), features, profile) is { } source ? world.TileAt(source, row) : BlankTile;

        var bufferColumns = profile.Capabilities.BackgroundBufferTiles.Width;
        var bufferRows = profile.Capabilities.BackgroundBufferTiles.Height;
        if (features.StreamsRows || world.RepeatsVertically)
        {
            for (var row = 0; row < bufferRows; row++)
            {
                var shown = SdkCameraStreamPlan.ShownRow(row, world.Height, world.RepeatsVertically);
                for (var column = 0; column < bufferColumns; column++)
                {
                    setTile(column, row, shown is { } source ? Tile(column, source) : BlankTile);
                }
            }

            return;
        }

        var imageRow = ImageRow(world, features);
        for (var row = 0; row < world.BandRows; row++)
        {
            for (var column = 0; column < bufferColumns; column++)
            {
                setTile(column, imageRow + row, Tile(column, row));
            }
        }
    }

    // The world column boot draws into a name table column, for a camera at its start column. Where the image holds the
    // start, the name table columns are the screen's, so column c shows the start plus c (#3604, #3631). Under a camera
    // whose scroll shows the start they hold the 32 world columns from the start, or from the first one past the blank, whose blanked name table column holds its leading
    // one, each at its own column mod 32, which register 8 shows from the start (#3524).
    private static int BootColumn(int column, int start, SdkCameraStreamingFeatures features, MasterSystemProfile profile)
    {
        if (ImageHoldsStart(features))
        {
            return start + column;
        }

        var columns = profile.Capabilities.BackgroundBufferTiles.Width;
        var first = start + (BlanksLeftColumnFor(features, profile) ? BlankedColumnsFor(profile) : 0);
        return first + ((((column - first) % columns) + columns) % columns);
    }

    // The world column boot shows in a name table column, from a row's start (BootColumn), or none where the blank
    // tile shows: outside a world that shows once (#3330, #3900), left of one narrower than the screen, which it starts
    // left of (#3524).
    private static int? BootSource(MasterSystemWorld world, int column, int start, SdkCameraStreamingFeatures features, MasterSystemProfile profile)
    {
        var shown = BootColumn(column, start, features, profile);
        return shown < 0 ? null : SdkCameraStreamPlan.ShownColumn(shown, world.Width, blanksPast: !world.RepeatsHorizontally);
    }

    /// <summary>
    /// Camera.Apply steps the camera. It writes no video and needs no particular line; the frame's commit does.
    /// </summary>
    internal void EmitApply()
    {
        EnsureWorld();
        builder.JumpAbsolute(0xCD, ApplyLabel); // CALL
    }

    /// <summary>
    /// The commit, in the vertical blank of a frame wait or of a Camera.Apply in a program that never waits, with
    /// interrupts off: the column and the row the last step brought into view (<see cref="EmitApply"/>).
    /// </summary>
    public void EmitCommit() => builder.JumpAbsolute(0xCD, CommitLabel); // CALL

    /// <summary>
    /// Before the frame wait whose vertical blank commits the camera, outside it: stages the row the last step brought
    /// into view in RAM, or a band's next row, with the collected and changed cells it redraws, and the cells of the
    /// scene's column in a program with bands, so the commit only copies them. Nothing for a camera that stages neither.
    /// </summary>
    public void EmitStage()
    {
        if (Stages)
        {
            builder.JumpAbsolute(0xCD, StageLabel); // CALL
        }
    }

    private bool Stages => Features.StreamsRows || WritesSceneRows || HasBands;

    // Whether a held display places a streaming camera that is away from its target before scene_write.
    // Asked before the activation's RAM, which HeldPlacePlan reads, is reserved.
    internal bool HasSceneWritePrefix => holdsDisplay && WritesEdges;

    internal Portable2DMasterSystemHeldPlacePlan? HeldPlacePlan() => WritesEdges
        ? new Portable2DMasterSystemHeldPlacePlan(
            Features.StreamsColumns,
            Features.StreamsRows,
            Plan.Columns.TrailingEdge,
            Plan.Columns.LeadingEdge,
            Plan.Columns.SourceCells,
            Plan.Rows.RingCells,
            Plan.Rows.SourceCells,
            VerticalWrapLines,
            RuntimeWidth,
            RuntimeHeight)
        : null;

    /// <summary>
    /// Whether the program's page shows over a band of rows (<see cref="Portable2DMasterSystemScenePage.ShowsBand"/>), which
    /// asks for a band of the scene's rows again (#3975): the band's row is then one more row the stage prepares and the
    /// commit writes, a row in each vertical blank, and the camera takes no step until the last is written.
    /// </summary>
    public bool WritesSceneRows => page.ShowsBand;

    /// <summary>
    /// A = the name-table column the screen's first column shows, in its low five bits: the cell the screen's left edge
    /// falls in, which a camera off the cell grid shows from a pixel inside it.
    /// </summary>
    internal void EmitLeftNameTableColumnToA() => EmitTileOfX(0);

    /// <summary>A = the name-table row the camera's top edge tile is in, under a camera that streams rows. Keeps BC, DE and HL.</summary>
    internal void EmitTopNameTableRowToA() => builder.LoadA(Cam.TopSlot);

    // Whether the program writes the scene's rows whole through scene_write: uncover, held camera place, or restart.
    private bool EmitsSceneWrite => page.IsUsed || HasSceneWritePrefix || RestartsScreen;

    /// <summary>Whether any path stages a row of the scene through <see cref="StageSceneRowOneLabel"/>.</summary>
    public bool StagesSceneRows => WritesSceneRows || EmitsSceneWrite;

    /// <summary>
    /// After a compare that left Z set, with the display off: the scene's cells written again
    /// (<see cref="SceneWriteLabel"/>), under a camera that streams with its scroll into the shadow and the registers
    /// (#3746). Returns with interrupts on.
    /// </summary>
    internal void EmitWriteSceneIfZero() => builder.JumpAbsolute(0xCC, SceneWriteLabel); // CALL Z

    /// <summary>Whether a step of the camera may write an edge into the name table.</summary>
    public bool WritesEdges => Features.StreamsColumns || Features.StreamsRows;

    /// <summary>The camera routines, in the fixed region, and the world columns, which may be in a data bank.</summary>
    public void EmitRoutinesAndData(MasterSystemLoweringContext context)
    {
        EmitResetRoutine(context.Video);
        if (RestartsScreen)
        {
            EmitRestartRoutine(context);
        }

        EmitApplyRoutine();
        EmitCommitRoutine();
        if (Features.StreamsColumns)
        {
            Portable2DMasterSystemCameraEmitter.EmitStepRoutine(true, StepXLabel, context, this);
        }

        if (Features.StreamsRows)
        {
            Portable2DMasterSystemCameraEmitter.EmitStepRoutine(false, StepYLabel, context, this);
            if (Plan.BlanksRowsPastWorld)
            {
                EmitRowInWorldRoutine();
            }

            if (HasRowLists)
            {
                EmitRowOnScreenRoutine();
            }
        }

        if (WritesEdges && StagesRows)
        {
            EmitStageRowRoutine();
        }

        EmitSceneRowSupport(context, withCommit: false);
        if (StagesColumns)
        {
            EmitStageColumnRoutine();
            if (HasBands)
            {
                EmitBandRoutines(context);
            }
            else
            {
                EmitWriteStagedColumnRoutine();
            }
        }
        else if (Features.StreamsColumns)
        {
            EmitWriteColumnFromSceneRoutine();
        }

        if (BlanksColumns)
        {
            EmitColumnInWorldRoutine();
            if (StagesColumns)
            {
                EmitStageBlankColumnRoutine();
            }
            else
            {
                EmitWriteBlankColumnRoutine();
            }
        }

        if (BlanksStagedColumns)
        {
            EmitStageBlankOutsideRoutine();
        }

        EmitWorldData();
    }

    public void EmitStartAndSceneRowRoutines(MasterSystemLoweringContext context)
    {
        if (Resets)
        {
            EmitStartRoutine();
        }

        if (StagesSceneRows)
        {
            EmitSceneRowSupport(context, withCommit: true);
        }
    }

    private void EmitSceneRowSupport(MasterSystemLoweringContext context, bool withCommit)
    {
        if (Stages)
        {
            EmitStageRoutine();
        }

        EmitStageBlankRoutine();
        if (StagesSceneRows)
        {
            EmitStageSceneRowOne(context);
        }

        if (withCommit && WritesSceneRows)
        {
            builder.Label(CommitLabel);
            EmitCommitSceneRow();
            builder.Emit(0xC9); // RET
        }

        if (StagesRows)
        {
            EmitWriteRowRoutine();
        }

        if (EmitsSceneWrite)
        {
            EmitSceneWriteRoutine(context);
        }
    }

    private MasterSystemWorld World => world ?? throw new InternalCompilerError("The camera reached emission without scene data.");

    private MasterSystemLineTable Table => table ??= WorldTable(
        World,
        split: sizes?.TilesSplit,
        activeStart: activatesWorlds ? Activation.TilesStart : null,
        activeEnd: activatesWorlds ? Activation.TilesEnd : null);

    private void EnsureWorld() => _ = World;

    // The camera at its start, (0, 0) or left of a world narrower than the screen (#3524): both scroll registers to
    // show it there from the screen's corner (zero, or the Game Gear's window), for callers that run with the display
    // off, then the state: position and target at the start, the top row cursors and the vertical scroll to zero, no
    // edge left for the frame wait nor edge list taken, and the edge cursors past the start column. The boot's and the
    // activation's name tables hold a narrow world's columns once and the blank tile in the rest, which wrap left of it,
    // so they need nothing of the start; where the image holds the start they show the world from it in their first
    // column, so register 8 stays at the window's X (#3604, #3631). Camera.Init runs with the display on, so it resets the state alone and
    // the next commit sets the registers.
    private void EmitResetRoutine(MasterSystemVideoTransfers video)
    {
        var clear = $"{ResetLabel}_clear";
        builder.Label(ResetLabel);
        if (DescriptorStart is not null && !ImageHoldsStart(Features))
        {
            EmitStartXToHl();
            builder.LoadAFromL();
            builder.Emit(0xED, 0x44); // NEG
            if (profile.WindowX != 0)
            {
                builder.AddAImmediate(unchecked((byte)(profile.WindowX)));
            }
        }
        else
        {
            builder.LoadAConstant(unchecked((byte)((profile.WindowX - (ConstantStart.ScrollColumn * 8)) & 0xFF)));
        }

        builder.StoreA(Scroll.Register8);
        EmitRegisterFromA(8);
        if (ScrollShowsStartRow)
        {
            EmitStartVScrollToA();
            EmitWindowFromVScroll($"{ResetLabel}_window_y");
        }
        else
        {
            builder.LoadAConstant(hardware.WindowScrollY);
        }

        builder.StoreA(Scroll.Register9);
        EmitRegisterFromA(9);
        if (HasBands)
        {
            builder.JumpAbsolute(0xCD, ResetStateLabel); // CALL
            video.EmitShowScrollSplits();
            builder.Emit(0xC9); // RET
        }

        builder.Label(ResetStateLabel);
        builder.XorA();
        builder.LoadHl(Cam.XLow);
        builder.Emit(0x06, checked((byte)Cam.Length)); // LD B,n
        builder.Label(clear);
        builder.StoreAToHl();
        builder.IncrementHl();
        builder.DecrementBJumpIfNotZero(clear);
        builder.StoreA(CamEdges.PendingColumn); // no edge left for the frame wait, and no step since it
        builder.StoreA(CamEdges.PendingRow);
        builder.StoreA(CamEdges.Moved);
        if (WritesSceneRows)
        {
            // A band was of the scene as the camera stood: the reset shows it whole. No staged row waits here: the
            // frame wait that stages one commits it.
            builder.StoreA(SceneRowsRam.Count);
        }

        EmitStoreStart();
        if (HasColumnLists)
        {
            tileChanges!.ColumnLists!.EmitClear();
        }

        if (HasRowLists)
        {
            tileChanges!.RowLists!.EmitClear();
        }
        var columns = Plan.Columns;
        var rows = Plan.Rows;
        EmitStoreSourceCursor(CamEdges.LeftSource, columns, columns.TrailingEdge, RuntimeWidth);
        EmitStoreSourceCursor(CamEdges.RightSource, columns, columns.LeadingEdge, RuntimeWidth);
        if (Features.StreamsRows)
        {
            if (ScrollShowsStartRow)
            {
                EmitStartVScrollToA();
                builder.StoreA(Cam.VScroll);
                EmitStoreRowCursors(rows.TrailingEdge, Cam.TopSource, Cam.TopSlot);
            }

            EmitStoreRowCursors(rows.LeadingEdge, CamEdges.BottomSource, CamEdges.BottomSlot);
        }

        if (HasBands)
        {
            builder.JumpAbsolute(0xCD, BandsResetLabel); // CALL
        }

        builder.Emit(0xC9); // RET
    }

    // The source column cursor of an edge at the camera's start: the start column plus the edge, mod the world's width,
    // counted at run time when the worlds differ in size, from the active world's start column when it may be left of
    // column 0, whose sum may then be negative.
    private void EmitStoreSourceCursor(ushort cursor, SdkCameraCursorAxis axis, int edge, ushort? size)
    {
        if (size is null)
        {
            EmitStoreWordImmediate(cursor, axis.SourceCell(ConstantStart.Column + edge));
            return;
        }

        if (DescriptorStart is null)
        {
            builder.LoadHl((ushort)edge);
        }
        else
        {
            EmitStartColumnToHl();
            builder.LoadDe(unchecked((ushort)edge));
            builder.AddHlDe();
        }

        hardware.EmitHlModulo(axis.SourceCells, size, signed: DescriptorStart is not null);
        builder.StoreHlAbsolute(cursor);
    }

    /// <summary>
    /// The reset of a program with no camera call that shows a scene narrower than the screen (<see cref="Resets"/>): the
    /// camera's X at the start, which Camera.X, Sprite.DrawWorld and the camera's boxes read; no other camera routine
    /// runs (#3604).
    /// </summary>
    internal void EmitStartRoutine()
    {
        builder.Label(ResetLabel);
        EmitStoreStart();
        builder.Emit(0xC9); // RET
    }

    // The camera's position and its target at the start on the axes it starts off 0 on, so the next application stays
    // there; the reset's clear leaves the others at 0.
    private void EmitStoreStart()
    {
        if (StartsLeft)
        {
            EmitStartXToHl();
            builder.StoreHlAbsolute(Cam.XLow);
            builder.StoreHlAbsolute(Cam.TargetXLow);
        }

        if (StartsAbove)
        {
            EmitStartRowToHl();
            builder.Emit(0x29, 0x29, 0x29); // ADD HL,HL three times: the row's pixels
            builder.StoreHlAbsolute(Cam.YLow);
            builder.StoreHlAbsolute(Cam.TargetYLow);
        }
    }

    // Whether register 9 shows the camera's start row: a camera that starts above a scene and streams rows, which a call
    // moves vertically (#3635).
    private bool ScrollShowsStartRow => StartsAbove && Features.StreamsRows;

    // HL = the camera's start row: the constant one, or the active world's, a signed byte its activation copied to RAM.
    internal void EmitStartRowToHl()
    {
        if (DescriptorStartRow is null)
        {
            builder.LoadHl(unchecked((ushort)ConstantStart.Row));
            return;
        }

        EmitSignedByteToHl(Activation.StartRow);
    }

    // A = the vertical scroll of the camera's start, its Y modulo 224 lines: the start row's pixels, a signed byte from
    // -96 to 0, and 224 more when negative.
    private void EmitStartVScrollToA()
    {
        if (DescriptorStartRow is null)
        {
            builder.LoadAConstant(unchecked((byte)(((ConstantStart.Row * 8) + VerticalWrapLines) % VerticalWrapLines)));
            return;
        }

        var positive = builder.CreateLabel("camera_start_vscroll");
        builder.LoadA(Activation.StartRow);
        builder.Emit(0x87, 0x87, 0x87); // ADD A,A three times: the row's pixels, Z when row 0
        builder.JumpRelative(0x28, positive); // JR Z: row 0
        builder.AddAImmediate((byte)VerticalWrapLines);
        builder.Label(positive);
    }

    // A = the vertical scroll A less the Game Gear window's Y, wrapping at 224 lines: the value register 9 takes.
    private void EmitWindowFromVScroll(string windowed)
    {
        if (profile.WindowY == 0)
        {
            return;
        }

        builder.SubtractAImmediate(unchecked((byte)(profile.WindowY)));
        builder.JumpRelative(0x30, windowed); // JR NC
        builder.AddAImmediate((byte)VerticalWrapLines);
        builder.Label(windowed);
    }

    /// <summary>
    /// For a cell redraw under a camera that does not stream columns, L = a world column the name table holds, below 32:
    /// A = the name table column that shows it, the column itself, or the column less the start where the image holds
    /// the start, whose name table shows the world from it (#3604, #3631). Keeps HL and DE.
    /// </summary>
    public void EmitNameTableColumnToA()
    {
        if (!ImageHoldsStart(Features))
        {
            builder.LoadAFromL();
        }
        else if (DescriptorStart is null)
        {
            builder.LoadAFromL();
            builder.AddAImmediate(unchecked((byte)(-ConstantStart.ImageColumn)));
        }
        else
        {
            builder.LoadA(Activation.StartColumn);
            builder.Emit(0xED, 0x44); // NEG
            builder.Emit(0x85); // ADD A,L
        }

        builder.AndImmediate((byte)(NameTableColumns - 1));
    }

    /// <summary>
    /// DE = a world column: A = the name-table column that shows it and L = its distance from the first column held
    /// (below <see cref="ResidentColumns"/>), with carry clear, or a jump to <paramref name="outside"/> when the name
    /// table holds it nowhere. The name table holds the <see cref="ResidentColumns"/> columns from the camera's left
    /// tile past the blanked ones, counted from its X: the column's distance from the first of them, taken in the
    /// scene's width over a scene that repeats, where the camera may stand any number of widths from column 0, and as
    /// it is over a scene that shows once (#3330), is below their count, and its place is that far past the first
    /// one's (#3509). The column cursors cannot answer: both wrap in the scene's width, so over a scene no wider than
    /// the columns held they do not say how many lie between them. Over a scene narrower than those columns that
    /// repeats, the place is the first that shows the column, and <see cref="EmitNextHeldColumnToA"/> steps from L to
    /// each further place (#3812). Changes HL and DE; keeps BC.
    /// </summary>
    public void EmitHeldColumnToA(string outside)
    {
        EmitCameraLeftTileToHl();
        builder.Emit(0xEB); // EX DE,HL: HL = the column, DE = the camera's left tile
        builder.Emit(0xB7); // OR A
        builder.Emit(0xED, 0x52); // SBC HL,DE
        builder.LoadDe(unchecked((ushort)-LeftSourceOffset));
        builder.AddHlDe(); // HL = the column's distance from the first one held, a signed word
        if (!ShowsAnySceneOnce)
        {
            hardware.EmitHlModulo(Plan.Columns.SourceCells, RuntimeWidth, signed: true);
        }
        else if (MixesHorizontalRepeat)
        {
            var shownOnce = builder.CreateLabel("held_column_shown_once");
            EmitCarryWhenActiveSceneRepeats();
            builder.JumpRelative(0x30, shownOnce); // JR NC
            hardware.EmitHlModulo(Plan.Columns.SourceCells, RuntimeWidth, signed: true);
            builder.Label(shownOnce);
        }

        builder.LoadAFromH();
        builder.Emit(0xB7); // OR A
        builder.JumpRelative(0x20, outside); // JR NZ: left of the columns held, or far right of them
        builder.LoadAFromL();
        builder.CompareImmediate(unchecked((byte)(ResidentColumns)));
        builder.JumpRelative(0x30, outside); // JR NC: right of them
        EmitTileOfX(Plan.Columns.TrailingEdge);
        builder.Emit(0x85); // ADD A,L
        builder.AndImmediate(unchecked((byte)(Plan.Columns.RingCells - 1)));
    }

    /// <summary>
    /// L = a held column's distance from the first column the name table holds (below <see cref="ResidentColumns"/>),
    /// as <see cref="EmitHeldColumnToA"/> left it: returns with carry set when the name table holds no further place
    /// of that column, else L = the next distance (an active scene's width on) and A = its name-table column with
    /// carry clear (#3812). Keeps BC and DE.
    /// </summary>
    public void EmitNextHeldColumnToA()
    {
        if (MixesHorizontalRepeat)
        {
            builder.LoadA(Activation.RepeatsHorizontally);
            builder.Emit(0xB7); // OR A
            builder.Emit(0x37); // SCF
            builder.Emit(0xC8); // RET Z: a scene that shows once has no second place
        }

        if (RuntimeWidth is { } width)
        {
            builder.LoadA((ushort)(width + 1));
            builder.Emit(0xB7); // OR A
            builder.Emit(0x37); // SCF
            builder.Emit(0xC0); // RET NZ: 256 columns wide or wider
            builder.LoadA(width);
        }
        else
        {
            builder.LoadAImmediate(unchecked((byte)(Plan.Columns.SourceCells)));
        }

        builder.Emit(0x85); // ADD A,L
        builder.Emit(0xD8); // RET C: past 255
        builder.LoadLFromA();
        var held = builder.CreateLabel("held_column_next");
        builder.CompareImmediate(unchecked((byte)(ResidentColumns)));
        builder.JumpRelative(0x38, held); // JR C
        builder.Emit(0x37); // SCF: past the columns held
        builder.Emit(0xC9); // RET
        builder.Label(held);
        EmitTileOfX(Plan.Columns.TrailingEdge);
        builder.Emit(0x85); // ADD A,L
        builder.AndImmediate(unchecked((byte)(Plan.Columns.RingCells - 1)));
        builder.Emit(0xC9); // RET
    }

    // HL = the camera's start X in pixels: the constant start column's, or the active world's, read from RAM.
    private void EmitStartXToHl()
    {
        if (DescriptorStart is null)
        {
            builder.LoadHl(unchecked((ushort)(ConstantStart.Column * 8)));
            return;
        }

        EmitStartColumnToHl();
        builder.Emit(0x29, 0x29, 0x29); // ADD HL,HL three times: the column's pixels
    }

    // HL = the active world's start column, a signed byte its activation copied to RAM, as a word.
    private void EmitStartColumnToHl() => EmitSignedByteToHl(Activation.StartColumn);

    // HL = the signed byte at address, as a word.
    private void EmitSignedByteToHl(ushort address)
    {
        builder.LoadA(address);
        builder.Emit(0x6F); // LD L,A
        builder.Emit(0x87); // ADD A,A: the sign into carry
        builder.Emit(0x9F); // SBC A,A: 0 or -1
        builder.Emit(0x67); // LD H,A
    }

    // A Camera.Init after the boot's: from a vertical blank, with the display off, the name table back to the boot's (a
    // camera that streams rows clears it first, since its rows may have reached the rows the boot left blank), the camera and its scroll at its start as the boot puts them, and the cells the
    // program collected or changed painted again; then the display on in the next vertical blank, with the frame
    // interrupt's flag read so that wait ends at its start, unless the boot still holds it off for a follow (#2370).
    private void EmitRestartRoutine(MasterSystemLoweringContext context)
    {
        builder.Label(SdkCameraInit.RestartLabel);
        if (page.IsUsed)
        {
            // Under the spare page the name table is the page's: the camera goes to its start, and the scene is
            // written from there when the page closes.
            var shown = builder.CreateLabel("camera_restart_shown");
            builder.LoadA(ram.ScenePage.Required().Shown);
            builder.Emit(0xB7); // OR A
            builder.JumpRelative(0x28, shown); // JR Z
            // Under a page over a band of rows (#4012) the name table is the scene's: it is written again as below, and
            // the frame waits that follow open the box again with its prints.
            page.EmitJumpIfBandAtRestart(shown, () => tilemapWrites?.EmitPrintPageAgain());
            if (HasRedraws)
            {
                tileChanges!.EmitDropAll();
            }

            builder.JumpAbsolute(ResetLabel);
            builder.Label(shown);
        }

        builder.XorA();
        builder.StoreA(hardware.FramePendingAddress);
        hardware.EmitAwaitFrameInterrupt();
        hardware.EmitDisplayOffWithInterruptsOff();
        if (Features.StreamsRows)
        {
            // Over a scene taller than the name table's rows, the camera wrote its last rows into the places of its
            // first ones, which scene_write leaves out past StreamedRows.
            hardware.EmitClearNameTable(NameTableRows);
        }

        builder.JumpAbsolute(0xCD, ResetLabel); // CALL
        if (HasRedraws)
        {
            tileChanges!.EmitDropAll(); // the name table holds the start's places again, which scene_write paints
        }

        builder.JumpAbsolute(0xCD, SceneWriteLabel); // CALL
        builder.Emit(0xF3); // DI
        hardware.EmitReadVdpStatusToA(); // the frame flag the long redraw left pending
        builder.XorA();
        builder.StoreA(hardware.FramePendingAddress);
        hardware.EmitAwaitFrameInterrupt();
        if (!ActivationEmitter.TryEmitRestartShow(context))
        {
            hardware.EmitDisplayOnWithInterruptsOff();
        }
        builder.Emit(0xFB); // EI
        builder.Emit(0xC9); // RET
    }

    // The source row and the name table row of the row edge rows below the camera's start row (#3635): the source counts
    // round the active world's height and the slot round the ring's rows, from a start row that may lie above the world.
    private void EmitStoreRowCursors(int edge, ushort source, ushort slot)
    {
        var rows = Plan.Rows;
        if (DescriptorStartRow is null)
        {
            // Without a start row from RAM, the worlds that differ in size start at row 0.
            var row = ConstantStart.Row + edge;
            if (RuntimeHeight is { } height)
            {
                builder.LoadHl((ushort)row);
                hardware.EmitHlModulo(rows.SourceCells, height);
                builder.LoadAFromL();
            }
            else
            {
                builder.LoadAImmediate(unchecked((byte)(rows.SourceCell(row))));
            }

            builder.StoreA(source);
            builder.LoadAImmediate(unchecked((byte)(rows.RingCell(row))));
            builder.StoreA(slot);
            return;
        }

        var activeHeight = RuntimeHeight ?? throw new InternalCompilerError("A start row from RAM comes with the worlds' sizes.");
        EmitStartRowToHl();
        builder.LoadDe((ushort)edge);
        builder.AddHlDe();
        hardware.EmitHlModulo(rows.SourceCells, activeHeight, signed: true);
        builder.LoadAFromL();
        builder.StoreA(source);
        var inRing = builder.CreateLabel("camera_start_slot");
        builder.LoadA(Activation.StartRow);
        builder.AddAImmediate(unchecked((byte)(edge)));
        builder.JumpAbsolute(0xF2, inRing); // JP P: a start row from -12 to 0 and an edge below 28 sum to a row from -12 to 27
        builder.AddAImmediate(unchecked((byte)(rows.RingCells)));
        builder.Label(inRing);
        builder.StoreA(slot);
    }

    // While a world activation is pending, the name table belongs to the activation's copy, so the
    // camera waits for the new world, which puts it back at its start. The camera takes one step between two
    // commits: an application after one that moved it does nothing, so the commit has one column and one row at most
    // to write, for the camera it shows.
    private void EmitApplyRoutine()
    {
        builder.Label(ApplyLabel);
        page.EmitReturnWhileCovered(); // the name table is the page's, about to be, or getting a box's rows, which are named from the camera's top row
        if (activatesWorlds)
        {
            builder.LoadA(Activation.PendingWorld);
            builder.Emit(0xB7); // OR A
            builder.Emit(0xC0); // RET NZ
        }

        builder.LoadA(CamEdges.Moved);
        builder.Emit(0xB7); // OR A
        builder.Emit(0xC0); // RET NZ: it stepped since the last commit

        if (Features.StreamsColumns)
        {
            builder.JumpAbsolute(0xCD, StepXLabel); // CALL
        }

        if (Features.StreamsRows)
        {
            builder.JumpAbsolute(0xCD, StepYLabel); // CALL
        }

        if (HasBands)
        {
            builder.LoadA(CamEdges.Moved);
            builder.Emit(0xB7); // OR A
            builder.Emit(0xC8); // RET Z: every position stays
            builder.JumpAbsolute(0xCD, ScrollLabel); // CALL
            builder.JumpAbsolute(0xCD, BandColumnsLabel); // CALL
        }

        if (StagesColumns)
        {
            EmitStageQueuedColumn();
        }

        if (HasBands)
        {
            builder.Emit(0xC9); // RET
        }

        // The VDP shifts the background right by register 8, so camera X scrolls it by -X, plus the
        // Game Gear window's X; register 9 scrolls it up, so the window's Y comes off the line the
        // camera's top shows, wrapping at 224. The values stay in the shadow for the commit's
        // frame work to write; the place calls this tail for the position it sets. Where the image holds the start the
        // camera stands at it, which the name table's image shows, so register 8 stays at the window's X (#3604, #3631).
        builder.Label(ScrollLabel);
        if (ImageHoldsStart(Features))
        {
            builder.LoadAConstant(unchecked((byte)(profile.WindowX)));
        }
        else
        {
            builder.LoadA(Cam.XLow);
            builder.Emit(0xED, 0x44); // NEG
            if (profile.WindowX != 0)
            {
                builder.AddAImmediate(unchecked((byte)(profile.WindowX)));
            }
        }

        builder.StoreA(Scroll.Register8);
        if (Features.StreamsRows)
        {
            builder.LoadA(Cam.VScroll);
            EmitWindowFromVScroll($"{ApplyLabel}_window_y");
            builder.StoreA(Scroll.Register9);
        }

        if (HasBands)
        {
            builder.JumpAbsolute(BandsLabel); // JP: tail-call, register 8 line by line
        }
        else
        {
            builder.Emit(0xC9); // RET
        }
    }

    // The one routine that writes the scene's rows whole with the display off (uncover, placing a held camera, or
    // restart): stages each row through StageSceneRowOneLabel and writes it with WriteRowLabel, leaving the bottom row
    // cursors at the leading edge under a camera that streams rows.
    private void EmitSceneWriteRoutine(MasterSystemLoweringContext context)
    {
        var loop = $"{SceneWriteLabel}_row";
        var done = $"{SceneWriteLabel}_done";
        if (HasSceneWritePrefix)
        {
            Portable2DMasterSystemHeldPlaceEmitter.EmitPlacePrefixRoutine(context, this);
        }

        // Where the page may take the rows of a HUD in the name table (#4290), the scene's rows go on to the screen's
        // last, the HUD's from its kept cells, and scene_write_hud writes those alone.
        var hudRows = page.HudRows;
        var from = $"{SceneWriteLabel}_from";
        if (hudRows != 0)
        {
            builder.Label(HudWriteLabel);
            builder.Emit(0xF3); // DI
            builder.LoadAImmediate((byte)PlayfieldRows);
            builder.Emit(0x06, (byte)hudRows); // LD B,n
            builder.JumpRelative(0x18, from); // JR
        }

        builder.Label(SceneWriteLabel);
        builder.Emit(0xF3); // DI
        if (WritesEdges)
        {
            EmitPlacedScroll(context.Video);
        }

        if (page.ShowsBand && hudRows == 0)
        {
            builder.LoadAImmediate(Portable2DMasterSystemRam.SceneRowsBlock.NoBlank);
            builder.StoreA(SceneRowsRam.Blank);
        }

        builder.XorA();
        if (hudRows != 0)
        {
            builder.Emit(0x06, (byte)(PlayfieldRows + hudRows)); // LD B,n
            builder.Label(from);
        }

        builder.StoreA(SceneRowsRam.Row);
        if (page.ShowsBand && hudRows != 0)
        {
            builder.LoadAImmediate(Portable2DMasterSystemRam.SceneRowsBlock.NoBlank);
            builder.StoreA(SceneRowsRam.Blank);
            builder.XorA();
        }

        if (WritesSceneRows)
        {
            builder.StoreA(SceneRowsRam.Count);
        }

        if (Features.StreamsRows)
        {
            builder.LoadA(Cam.TopSource);
            builder.StoreA(SceneRowsRam.Source);
            builder.LoadA(Cam.TopSlot);
            builder.StoreA(SceneRowsRam.Slot);
        }

        var rowCount = Features.StreamsRows
            ? StreamedRows
            : Features.StreamsColumns ? NameTableRows : PlayfieldRows;
        if (hudRows == 0)
        {
            builder.Emit(0x06, (byte)rowCount); // LD B,n
        }

        builder.Label(loop);
        builder.PushBc();
        builder.JumpAbsolute(0xCD, StageSceneRowOneLabel); // CALL
        EmitWriteRowAt(SceneRowsRam.Slot);
        builder.PopBc();
        builder.Emit(0x05); // DEC B
        builder.JumpRelative(0x28, done); // JR Z
        builder.LoadHl(SceneRowsRam.Row);
        builder.Emit(0x34); // INC (HL)
        if (Features.StreamsRows)
        {
            Edges.EmitStep(new(SceneRowsRam.Slot), Plan.Rows.RingCells, forward: true);
            Edges.EmitStep(new(SceneRowsRam.Source), Plan.Rows.SourceCells, forward: true, size: RuntimeHeight);
        }

        builder.JumpAbsolute(loop);
        builder.Label(done);
        if (Features.StreamsRows)
        {
            builder.LoadA(SceneRowsRam.Slot);
            builder.StoreA(CamEdges.BottomSlot);
            builder.LoadA(SceneRowsRam.Source);
            builder.StoreA(CamEdges.BottomSource);
        }

        builder.Emit(0xFB); // EI
        builder.Emit(0xC9); // RET
    }

    // With the display and the interrupts off: the scroll of the camera's position into the shadows, as Camera.Apply
    // leaves it, and into the registers.
    private void EmitPlacedScroll(MasterSystemVideoTransfers video)
    {
        if (HasBands)
        {
            builder.JumpAbsolute(0xCD, BandsResetLabel); // CALL
            video.EmitShowScrollSplits();
        }
        else
        {
            builder.JumpAbsolute(0xCD, ScrollLabel); // CALL
            builder.LoadA(Scroll.Register8);
            EmitRegisterFromA(8);
        }

        if (Features.StreamsRows)
        {
            builder.LoadA(Scroll.Register9);
            EmitRegisterFromA(9);
        }
    }

    // Writes the column and the row the last step brought into view, from the cursors that step left, then
    // leaves nothing pending and lets the next application step again. The column comes first, over the rows from
    // the top cursor, and the row then writes every resident column, the new one included.
    private void EmitCommitRoutine()
    {
        var row = $"{CommitLabel}_row";
        var done = $"{CommitLabel}_done";
        builder.Label(CommitLabel);
        if (HasBands)
        {
            EmitWriteBandCells(row);
        }
        else if (Features.StreamsColumns)
        {
            var left = $"{CommitLabel}_left";
            builder.LoadA(CamEdges.PendingColumn);
            builder.Emit(0xB7); // OR A
            builder.JumpAbsolute(0xCA, row); // JP Z
            builder.DecrementA();
            builder.JumpAbsolute(0xC2, left); // JP NZ
            EmitWriteEdgeColumn(Plan.Columns.LeadingEdge, CamEdges.RightSource);
            builder.JumpAbsolute(row);
            builder.Label(left);
            EmitWriteEdgeColumn(Plan.Columns.TrailingEdge, CamEdges.LeftSource);
        }

        builder.Label(row);
        if (Features.StreamsRows)
        {
            var up = $"{CommitLabel}_up";
            builder.LoadA(CamEdges.PendingRow);
            builder.Emit(0xB7); // OR A
            builder.JumpAbsolute(0xCA, done); // JP Z
            builder.DecrementA();
            builder.JumpAbsolute(0xC2, up); // JP NZ
            EmitWriteRowAt(CamEdges.BottomSlot);
            builder.JumpAbsolute(done);
            builder.Label(up);
            EmitWriteRowAt(Cam.TopSlot);
        }

        builder.Label(done);
        if (WritesSceneRows)
        {
            EmitCommitSceneRow();
        }

        builder.XorA();
        builder.StoreA(CamEdges.PendingColumn);
        builder.StoreA(CamEdges.PendingRow);
        builder.StoreA(CamEdges.Moved);
        builder.Emit(0xC9); // RET
    }

    // The row of a band the stage prepared.
    private void EmitCommitSceneRow()
    {
        var none = builder.CreateLabel($"{CommitLabel}_no_band");
        builder.LoadA(SceneRowsRam.Staged);
        builder.Emit(0xB7); // OR A
        builder.JumpRelative(0x28, none); // JR Z
        builder.XorA();
        builder.StoreA(SceneRowsRam.Staged);
        EmitWriteRowAt(SceneRowsRam.Slot);
        builder.Label(none);
    }

    // The column offset columns past the camera's left tile, whose source column the cursor holds. A program that stages
    // its columns copies the staged one and frees its list, whose cells the staged column holds; another writes the
    // column from the scene, blank when it lies outside a scene that shows once (#3330).
    private void EmitWriteEdgeColumn(int offset, ushort cursor)
    {
        if (StagesColumns)
        {
            EmitTileOfX(offset);
            builder.JumpAbsolute(0xCD, WriteColumnLabel); // CALL
            tileChanges!.ColumnLists!.EmitClear();
            return;
        }

        var written = builder.CreateLabel("camera_edge_written");
        var outside = builder.CreateLabel("camera_edge_outside");
        if (BlanksColumns)
        {
            builder.LoadAImmediate(unchecked((byte)(offset)));
            builder.JumpAbsolute(0xCD, ColumnInWorldLabel); // CALL
            builder.JumpAbsolute(0xD2, outside); // JP NC
        }

        EmitTileOfX(offset);
        builder.LoadHlAbsolute(cursor);
        builder.JumpAbsolute(0xCD, WriteColumnLabel); // CALL
        if (BlanksColumns)
        {
            builder.JumpAbsolute(written);
            builder.Label(outside);
            EmitTileOfX(offset);
            builder.JumpAbsolute(0xCD, WriteBlankColumnLabel); // CALL
            builder.Label(written);
        }
    }

    // One frame of the camera's walk on X toward the target. Each tile edge it crosses moves both column cursors and
    // leaves the column that came into view for the commit: the leading column on the right, the first one past the
    // blanked columns on the left (the left tile on the Game Gear). The commit empties the queue before the next walk,
    // After the steps of an application: the column its X step queued is staged, for the commit to copy. It is staged
    // after the Y step, so its rows are those the commit writes.
    private void EmitStageQueuedColumn()
    {
        var left = builder.CreateLabel("camera_stage_left");
        var none = builder.CreateLabel("camera_stage_no_column");
        builder.LoadA(CamEdges.PendingColumn);
        builder.Emit(0xB7); // OR A
        builder.JumpAbsolute(0xCA, none); // JP Z
        builder.DecrementA();
        builder.JumpAbsolute(0xC2, left); // JP NZ
        EmitStageEdgeColumn(Plan.Columns.LeadingEdge, CamEdges.RightSource);
        builder.JumpAbsolute(none);
        builder.Label(left);
        EmitStageEdgeColumn(Plan.Columns.TrailingEdge, CamEdges.LeftSource);
        builder.Label(none);
    }

    // The step brought into view the column at the camera's left tile plus offset, whose source column the cursor holds:
    // the queued writes of its name-table column leave the queue, its tiles are staged, blank when it lies outside a
    // scene that shows once (#3330), and its edge list is taken and filled, which writes its collected and changed
    // cells into the staged column, as a change or a collection of the column does until the commit.
    private void EmitStageEdgeColumn(int offset, ushort cursor)
    {
        if (HasColumnLists)
        {
            EmitTileOfX(offset);
            builder.AndImmediate(unchecked((byte)(Plan.Columns.RingCells - 1)));
            builder.StoreA(tileChanges!.ColumnTargetColumn);
            if (HasRedraws)
            {
                tileChanges!.EmitDropColumn();
            }
        }

        // A column outside a scene that shows once is blank, with no cell of the source column its cursor wrapped to.
        var staged = builder.CreateLabel("camera_column_staged");
        var outside = builder.CreateLabel("camera_column_outside");
        if (BlanksColumns)
        {
            builder.LoadAImmediate(unchecked((byte)(offset)));
            builder.JumpAbsolute(0xCD, ColumnInWorldLabel); // CALL
            builder.JumpAbsolute(0xD2, outside); // JP NC
        }

        builder.LoadHlAbsolute(cursor);
        builder.JumpAbsolute(0xCD, StageColumnLabel); // CALL
        if (HasColumnLists)
        {
            tileChanges!.ColumnLists!.EmitQueued(tileChanges.ColumnTargetColumn, cursor, (ushort)(cursor + 1));
        }

        if (BlanksColumns)
        {
            builder.JumpAbsolute(staged);
            builder.Label(outside);
            builder.JumpAbsolute(0xCD, StageBlankColumnLabel); // CALL
            builder.Label(staged);
        }
    }

    // The step brought into view the row whose name-table row the slot holds and whose source row the cursor holds: its
    // edge list is taken and filled with its cells in the columns the cursors hold, which the row writes, for the commit
    // that writes it.
    private void EmitRowQueued(ushort slot, ushort source)
    {
        if (!HasRowLists)
        {
            return;
        }

        var span = tileChanges!.RowSpan;
        if (!WritesEdges)
        {
            if (DescriptorStart is not null)
            {
                EmitStartColumnToHl();
            }
            else
            {
                builder.LoadHl(unchecked((ushort)ConstantStart.Column));
            }

            builder.StoreHlAbsolute(span);
            builder.XorA();
            builder.StoreA((ushort)(span + 2));
            builder.LoadAImmediate((byte)NameTableColumns);
            builder.StoreA((ushort)(span + 3));
            tileChanges!.RowLists!.EmitQueued(slot, source);
            return;
        }

        var repeats = MixesHorizontalRepeat ? builder.CreateLabel("row_queued_repeats") : string.Empty;
        var done = MixesHorizontalRepeat ? builder.CreateLabel("row_queued_span") : string.Empty;
        if (MixesHorizontalRepeat)
        {
            EmitCarryWhenActiveSceneRepeats();
            builder.JumpRelative(0x38, repeats); // JR C
        }

        if (ShowsAnySceneOnce)
        {
            // Over scenes that show once the span starts at the camera's left column, a signed word, not at the cursor,
            // which wraps to the scene's first columns: a cell joins where the screen shows it (#3330).
            EmitCameraLeftTileToHl();
            builder.LoadDe((ushort)Plan.Columns.TrailingEdge);
            builder.AddHlDe();
        }

        if (MixesHorizontalRepeat)
        {
            builder.JumpRelative(0x18, done); // JR
            builder.Label(repeats);
        }

        if (MixesHorizontalRepeat || !ShowsAnySceneOnce)
        {
            builder.LoadHlAbsolute(CamEdges.LeftSource);
        }

        if (MixesHorizontalRepeat)
        {
            builder.Label(done);
        }

        builder.StoreHlAbsolute(span);
        EmitTileOfX(Plan.Columns.TrailingEdge);
        builder.AndImmediate(unchecked((byte)(Plan.Columns.RingCells - 1)));
        builder.StoreA((ushort)(span + 2));
        builder.LoadAImmediate(unchecked((byte)(ResidentColumns)));
        builder.StoreA((ushort)(span + 3));
        tileChanges!.RowLists!.EmitQueued(slot, source);
    }

    // The camera is about to move: it takes no other step before the commit. Keeps the flags and HL.
    internal void EmitMoved()
    {
        builder.LoadAImmediate(1);
        builder.StoreA(CamEdges.Moved);
    }

    // Moves the camera's position A pixels on the axis, and on Y the vertical scroll with it, wrapping at 224 lines.
    internal void EmitMoveInsideTile(bool horizontal, bool forward)
    {
        var position = horizontal ? Cam.XLow : Cam.YLow;
        builder.LoadCFromA();
        builder.LoadHlAbsolute(position);
        builder.Emit(0x59);       // LD E,C
        builder.LoadDImmediate(0);
        if (forward)
        {
            builder.AddHlDe();
        }
        else
        {
            builder.Emit(0xB7);       // OR A
            builder.Emit(0xED, 0x52); // SBC HL,DE
        }

        builder.StoreHlAbsolute(position);
        if (!horizontal)
        {
            EmitScrollVertically(forward);
        }
    }

    // VScroll = VScroll + C or - C, wrapping at 224 lines, for C from 1 to 8.
    private void EmitScrollVertically(bool forward)
    {
        var scrolled = builder.CreateLabel("camera_vscroll_wrapped");
        builder.LoadA(Cam.VScroll);
        if (forward)
        {
            builder.AddAFromC();
            builder.CompareImmediate((byte)VerticalWrapLines);
            builder.JumpRelative(0x38, scrolled); // JR C
            builder.SubtractAImmediate((byte)VerticalWrapLines);
        }
        else
        {
            builder.SubtractAFromC();
            builder.JumpRelative(0x30, scrolled); // JR NC
            builder.AddAImmediate((byte)VerticalWrapLines);
        }

        builder.Label(scrolled);
        builder.StoreA(Cam.VScroll);
    }

    // The camera at its tile's edge crosses it by one pixel: both cursors of the axis follow and the edge that came
    // into view waits for the commit.
    internal void EmitCross(bool horizontal, bool forward)
    {
        builder.LoadAImmediate(1);
        EmitMoveInsideTile(horizontal, forward);
        var direction = forward ? Portable2DMasterSystemRam.CameraEdgesBlock.PendingForward : Portable2DMasterSystemRam.CameraEdgesBlock.PendingBack;
        if (horizontal)
        {
            Edges.EmitStepColumns(Plan, forward, RuntimeWidth);
            if (tilemapWrites is { HoldsScenePrints: true } horizontalPrints)
            {
                // The column takes its name-table column: a print the scene made in its cells is under it, and
                // does not come back with the scene (#3971).
                if (HasBands)
                {
                    builder.XorA();
                    builder.StoreA(Bands.Band);
                }

                EmitTileOfX(forward ? Plan.Columns.LeadingEdge : Plan.Columns.TrailingEdge);
                builder.AndImmediate((byte)(Plan.Columns.RingCells - 1));
                horizontalPrints.EmitForgetColumnCall();
            }

            Edges.EmitEnqueue(EdgePrimitives.Columns, direction, []);
            return;
        }

        Edges.EmitStepRows(Plan, forward, RuntimeHeight);
        if (HasBands)
        {
            EmitBandRowCrossed(forward ? StreamedRows - 1 : 0, forward ? CamEdges.BottomSlot : Cam.TopSlot);
        }

        if (tilemapWrites is { HoldsScenePrints: true } verticalPrints)
        {
            // The row takes its name-table row, and the scene's prints in it are under it, as a column's.
            builder.LoadA(forward ? CamEdges.BottomSlot : Cam.TopSlot);
            verticalPrints.EmitForgetRowCall();
        }

        // The queued writes of the row's name-table row leave the queue, as its commit writes the row whole, blank or not.
        if (HasRedraws)
        {
            tileChanges!.EmitDropRow(forward ? CamEdges.BottomSlot : Cam.TopSlot);
        }

        // A row outside the scene shows the blank tile, with no cell of the source row its cursor wrapped to. Row lists
        // exist only over a scene with collected or changed cells, which does not repeat vertically (WorldCollectiblePlan,
        // WorldTileChangePlan), so its rows outside it show blank.
        var queued = builder.CreateLabel("camera_row_queued");
        if (HasRowLists)
        {
            builder.LoadAImmediate((byte)(forward ? StreamedRows - 1 : 0));
            EmitJumpIfRowPastWorld(queued);
        }

        if (forward)
        {
            EmitRowQueued(CamEdges.BottomSlot, CamEdges.BottomSource);
        }
        else
        {
            EmitRowQueued(Cam.TopSlot, Cam.TopSource);
        }

        builder.Label(queued);

        Edges.EmitEnqueue(EdgePrimitives.Rows, direction, []);
    }

    // A = the camera's left tile plus offset, correct in its low five bits (modulo 32): only its name
    // table column matters, and the low byte of X holds the tile's low five bits. Where the image holds the start, the
    // camera stays at it, whose left tile shows at name table column 0 (#3631).
    private void EmitTileOfX(int offset)
    {
        if (ImageHoldsStart(Features))
        {
            builder.LoadAImmediate(unchecked((byte)(offset)));
            return;
        }

        EmitXLowToA();
        EmitTileOfA(offset);
    }

    // A = the low byte of a position: A = its tile plus offset, as EmitTileOfX gives the camera's.
    private void EmitTileOfA(int offset)
    {
        builder.Emit(0x0F, 0x0F, 0x0F); // RRCA x3: bits 3-7 to 0-4; bits 5-7 are dropped mod 32
        builder.AddAImmediate(unchecked((byte)(offset)));
    }

    // Copies the staged row into the name-table row of the slot.
    private void EmitWriteRowAt(ushort slot)
    {
        builder.LoadA(slot);
        builder.JumpAbsolute(0xCD, WriteRowLabel); // CALL
    }

    // Stages the row of the source cursor for the name table's row of the slot: its tiles into the staged row, then the
    // list of its collected and changed cells.
    private void EmitStageRowAt(ushort slot, ushort source)
    {
        if (HasBands)
        {
            builder.LoadA(slot);
            builder.JumpAbsolute(0xCD, BandRowPositionLabel); // CALL
        }

        builder.LoadA(source);
        builder.LoadCFromA();
        builder.JumpAbsolute(0xCD, StageRowLabel); // CALL
        if (HasRowLists)
        {
            tileChanges!.RowLists!.EmitCommitted(source);
        }
        if (BlanksStagedColumns)
        {
            // The staged columns outside a scene that shows once, which its cursors wrapped to its first, and the cells its list
            // painted there, show blank (#3330).
            builder.JumpAbsolute(0xCD, StageBlankOutsideLabel); // CALL
        }
    }

    // HL = a source column. Stages its tiles into CameraStage.Column (one byte per name-table row, wrapping at 28
    // rows) using contiguous LDIR copies (#4801): the band of rows for a horizontal-only camera, or StreamedRows from
    // the camera's top row with blank tiles above row 0 and past the scene's last row (#3374).
    private void EmitStageColumnRoutine()
    {
        var columnAddress = StagedColumnStart;
        var columnLow = (byte)(columnAddress & 0xFF);
        var columnHigh = (byte)(columnAddress >> 8);
        var columnEndLow = (byte)((columnAddress + StagedColumnBytes) & 0xFF);
        if (columnLow + StagedColumnBytes >= 0x100)
        {
            throw new InternalCompilerError("The Master System staged column must lie within one 256-byte RAM page.");
        }

        EmitWorldReader(StageColumnLabel);
        if (!Features.StreamsRows)
        {
            // Horizontal-only scrolling stages BandRows (<= world.Height) tiles from row 0 into
            // CameraStage.Column + ImageRow (ImageRow + BandRows <= 28), so neither source nor destination wraps.
            EmitColumnBaseToDe();
            builder.Emit(0xEB); // EX DE,HL: HL = source column base
            var bandRows = EmitColumnFirstRowToA();
            if (columnLow != 0)
            {
                builder.AddAImmediate(columnLow);
            }

            builder.LoadEFromA();
            builder.LoadDImmediate(columnHigh);
            EmitColumnRowsToB(bandRows);
            builder.Emit(0x48); // LD C,B
            builder.Emit(0x06, 0x00); // LD B,0
            builder.Emit(0xED, 0xB0); // LDIR
            builder.Emit(0xC9); // RET
            return;
        }

        if (!Plan.BlanksRowsPastWorld)
        {
            throw new InternalCompilerError("Staged columns require a non-repeating vertical scene.");
        }

        var rows = StreamedRows;
        var copyWrap = $"{StageColumnLabel}_copy";
        var copySplit = $"{StageColumnLabel}_copy_split";
        var partialBelow = $"{StageColumnLabel}_partial_below";
        var copyThenBlank = $"{StageColumnLabel}_copy_then_blank";
        var outside = $"{StageColumnLabel}_outside";
        var aboveAndBelow = $"{StageColumnLabel}_above_and_below";
        var allBlankPop2 = $"{StageColumnLabel}_all_blank_pop2";
        var allBlankPop = $"{StageColumnLabel}_all_blank_pop";

        void EmitLoadTopSlotToDe()
        {
            builder.LoadA(Cam.TopSlot);
            if (columnLow != 0)
            {
                builder.AddAImmediate(columnLow);
            }

            builder.LoadEFromA();
            builder.LoadDImmediate(columnHigh);
        }

        EmitColumnBaseToDe();
        builder.Emit(0xD5); // PUSH DE: column base
        builder.XorA();
        builder.JumpAbsolute(0xCD, RowInWorldLabel); // CALL: HL = topRow - height, DE = height (1..255), C iff 0 <= topRow < height
        builder.JumpRelative(0x30, outside); // JR NC

        // Hot path (0 <= topRow < height <= 255): NEG(L) = height - topRow (1..255), HL + DE = topRow.
        builder.LoadAFromL();
        builder.Emit(0xED, 0x44); // NEG: A = inScene = height - topRow
        builder.LoadBFromA();
        builder.AddHlDe(); // HL = topRow
        builder.Emit(0xD1); // POP DE: column base
        builder.AddHlDe(); // HL = column base + topRow
        EmitLoadTopSlotToDe();
        builder.LoadAFromB();
        builder.CompareImmediate(unchecked((byte)(rows)));
        builder.JumpRelative(0x38, partialBelow); // JR C: inScene < rows
        builder.LoadAImmediate(unchecked((byte)(rows)));

        // A = count (1..28), HL = source, DE = destination in CameraStage.Column: copies count bytes into the circular
        // 28-byte buffer via one LDIR (or two when wrapping past columnEndLow), leaving DE at the next wrapped slot.
        builder.Label(copyWrap);
        builder.LoadCFromA(); // C = count
        builder.LoadAImmediate(columnEndLow);
        builder.SubtractE(); // A = room = columnEndLow - E (1..28)
        builder.Emit(0xB9); // CP C: carry iff room < count
        builder.JumpRelative(0x38, copySplit); // JR C
        builder.Emit(0x06, 0x00); // LD B,0
        builder.Emit(0xED, 0xB0); // LDIR
        builder.LoadAFromE();
        builder.CompareImmediate(columnEndLow);
        builder.Emit(0xC0); // RET NZ
        builder.Emit(0x1E, columnLow); // LD E,columnLow
        builder.Emit(0xC9); // RET

        builder.Label(copySplit);
        builder.LoadBFromA(); // B = room
        builder.Emit(0x79); // LD A,C: count
        builder.SubtractB(); // A = second = count - room (1..27)
        builder.Emit(0x48); // LD C,B: room
        builder.Emit(0x06, 0x00); // LD B,0
        builder.Emit(0xED, 0xB0); // LDIR: B = 0, E = columnEndLow
        builder.Emit(0x1E, columnLow); // LD E,columnLow
        builder.LoadCFromA(); // BC = second (B is 0 after LDIR)
        builder.Emit(0xED, 0xB0); // LDIR
        builder.Emit(0xC9); // RET

        // In-scene but fewer than rows left before the scene's last row: copy B scene rows, then rows - B blank rows.
        builder.Label(partialBelow);
        builder.LoadAImmediate(unchecked((byte)(rows)));
        builder.SubtractB(); // A = tailBlank = rows - inScene

        // B = scene rows to copy from HL, A = trailing blank rows: copies scene rows then blank rows into circular DE.
        builder.Label(copyThenBlank);
        builder.PushAf();
        builder.LoadAFromB();
        builder.JumpAbsolute(0xCD, copyWrap); // CALL
        builder.PopAf();
        builder.LoadHlLabel(BlankRowsLabel);
        builder.JumpAbsolute(copyWrap); // JP: tail-call

        // Cold path: topRow < 0 or topRow >= height. Stack = [colBase], HL = topRow - height, DE = height (1..255).
        builder.Label(outside);
        builder.Emit(0xCB, 0x7C); // BIT 7,H: clear when topRow >= height (past bottom)
        builder.JumpRelative(0x28, allBlankPop); // JR Z
        builder.AddHlDe(); // HL = topRow (< 0)
        builder.Emit(0xD5); // PUSH DE: height
        builder.LoadDe((ushort)rows);
        builder.AddHlDe(); // HL = topRow + rows
        builder.Emit(0xCB, 0x7C); // BIT 7,H: set when topRow + rows < 0
        builder.JumpRelative(0x20, allBlankPop2); // JR NZ
        builder.LoadAFromH();
        builder.Emit(0xB5); // OR L: zero when topRow + rows == 0
        builder.JumpRelative(0x28, allBlankPop2); // JR Z

        // 0 < topRow + rows < rows (H == 0, L = afterTop in 1..rows-1): blank top rows, then scene rows (and bottom blanks if short).
        builder.PopBc(); // C = height
        builder.Emit(0x45); // LD B,L: afterTop
        EmitLoadTopSlotToDe();
        builder.PushBc(); // [afterTop/height, colBase]
        builder.LoadAImmediate(unchecked((byte)(rows)));
        builder.SubtractB(); // A = topBlank = rows - afterTop
        builder.LoadHlLabel(BlankRowsLabel);
        builder.JumpAbsolute(0xCD, copyWrap); // CALL
        builder.PopBc(); // B = afterTop, C = height
        builder.Emit(0xE1); // POP HL: colBase
        builder.Emit(0x79); // LD A,C: height
        builder.CompareB(); // carry iff height < afterTop
        builder.JumpRelative(0x38, aboveAndBelow); // JR C
        builder.LoadAFromB(); // A = afterTop
        builder.JumpAbsolute(copyWrap); // JP: tail-call

        builder.Label(aboveAndBelow);
        builder.LoadAFromB(); // A = afterTop
        builder.SubtractAFromC(); // A = afterTop - height (bottomBlank)
        builder.Emit(0x41); // LD B,C: height
        builder.JumpRelative(0x18, copyThenBlank); // JR

        builder.Label(allBlankPop2);
        builder.Emit(0xD1); // POP DE: discard height
        builder.Label(allBlankPop);
        builder.Emit(0xE1); // POP HL: discard colBase
        EmitLoadTopSlotToDe();
        builder.LoadHlLabel(BlankRowsLabel);
        builder.LoadAImmediate(unchecked((byte)(rows)));
        builder.JumpAbsolute(copyWrap); // JP: tail-call

        builder.Label(BlankRowsLabel);
        builder.Emit(Enumerable.Repeat(BlankTile, rows).ToArray());
    }

    // HL = a source column, A = the world column (low byte). Writes its tiles directly into name table column A mod 32
    // in the vertical blank: the rows a screen can show from the top row cursor, or the band of a world that scrolls
    // only horizontally. Past the world's last row the source wraps to its first when the world repeats vertically,
    // else rows above its first and past its last are blank (#3374).
    private void EmitWriteColumnFromSceneRoutine()
    {
        var loop = $"{WriteColumnLabel}_loop";
        var sourceReady = $"{WriteColumnLabel}_source_ready";
        var rowReady = $"{WriteColumnLabel}_row_ready";
        EmitWorldReader(WriteColumnLabel);
        builder.AndImmediate(unchecked((byte)(Plan.Columns.RingCells - 1)));
        builder.AddAFromA();
        builder.LoadCFromA(); // C = byte offset of the column in a name table row

        EmitColumnBaseToDe();
        if (RuntimeHeight is { } height)
        {
            builder.LoadHlAbsolute(height);
        }
        else
        {
            builder.LoadHl((ushort)Plan.Rows.SourceCells);
        }

        builder.AddHlDe();
        builder.StoreHlAbsolute(CamEdges.ColumnEnd);
        if (Features.StreamsRows)
        {
            // The rows from the top tile to the bottom edge.
            var sourceOffset = $"{WriteColumnLabel}_source_offset";
            builder.LoadA(Cam.TopSource);
            builder.Emit(0x83); // ADD A,E
            builder.LoadEFromA();
            builder.JumpRelative(0x30, sourceOffset); // JR NC
            builder.Emit(0x14); // INC D
            builder.Label(sourceOffset);
        }

        builder.Emit(0xD5); // PUSH DE: the first source tile
        var rows = EmitColumnFirstRowToDe();

        var blanksPast = Features.StreamsRows && Plan.BlanksRowsPastWorld;
        if (blanksPast)
        {
            EmitColumnSourceOutsideTheScene(rows);
        }
        else
        {
            builder.Emit(0xE1); // POP HL: HL = source
        }

        EmitColumnRowsToB(rows);
        builder.Label(loop);
        hardware.EmitVdpControlWordFromDe();
        builder.LoadAFromHl();
        hardware.EmitVdpTileEntryFromA(); // its palette, no flip, tiles 0-255

        builder.IncrementHl();
        builder.LoadA(CamEdges.ColumnEnd);
        builder.Emit(0xBD); // CP L
        builder.JumpRelative(0x20, sourceReady); // JR NZ
        builder.LoadA((ushort)(CamEdges.ColumnEnd + 1));
        builder.Emit(0xBC); // CP H
        builder.JumpRelative(0x20, sourceReady); // JR NZ
        if (blanksPast)
        {
            // C = 1 while the rows above the scene are read: their blank tiles end where the column's first row
            // starts, whose source the stack holds, and the column's end is its own again. Otherwise past the
            // scene's last row: the rest of the rows are blank, and HL never meets the column's end again.
            var below = $"{WriteColumnLabel}_below";
            builder.Emit(0x0D); // DEC C
            builder.JumpRelative(0x20, below); // JR NZ
            builder.Emit(0xE1); // POP HL: the column's first source tile
            builder.Emit(0xD5); // PUSH DE
            builder.Emit(0xE5); // PUSH HL
            EmitLoadHeightToDe();
            builder.AddHlDe();
            builder.StoreHlAbsolute(CamEdges.ColumnEnd);
            builder.Emit(0xE1); // POP HL
            builder.Emit(0xD1); // POP DE
            builder.JumpRelative(0x18, sourceReady); // JR
            builder.Label(below);
            builder.LoadHlLabel(BlankRowsLabel);
        }
        else
        {
            builder.Emit(0xD5); // PUSH DE
            EmitLoadHeightToDe();
            builder.Emit(0xB7);       // OR A
            builder.Emit(0xED, 0x52); // SBC HL,DE: back to the column's first tile
            builder.Emit(0xD1); // POP DE
        }

        builder.Label(sourceReady);
        EmitStepNameTableRow(rowReady);

        builder.DecrementBJumpIfNotZero(loop);
        builder.Emit(0xC9); // RET
        if (blanksPast)
        {
            builder.Label(BlankRowsLabel);
            builder.Emit(Enumerable.Repeat(BlankTile, rows).ToArray());
            builder.Label(BlankRowsEndLabel);
        }
    }

    // A = name table column. Copies the staged column into it, over the rows a column holds, in the vertical blank or
    // with the display off: each row's address, then its tile and its attribute.
    private void EmitWriteStagedColumnRoutine()
    {
        var loop = $"{WriteColumnLabel}_loop";
        var rowReady = $"{WriteColumnLabel}_row_ready";
        builder.Label(WriteColumnLabel);
        builder.AndImmediate(unchecked((byte)(Plan.Columns.RingCells - 1)));
        builder.AddAFromA();
        builder.LoadCFromA(); // C = byte offset of the column in a name table row
        var rows = EmitColumnFirstRowToA();
        EmitNameTableRowAddressFromA(); // keeps A
        builder.Emit(0x59); // LD E,C
        builder.LoadDImmediate(0);
        builder.AddHlDe();
        builder.Emit(0xEB); // EX DE,HL: DE = VDP write address
        builder.AddAImmediate(unchecked((byte)(StagedColumnStart & 0xFF)));
        builder.LoadLFromA();
        builder.LoadHImmediate(unchecked((byte)(StagedColumnStart >> 8))); // HL = the staged byte of the column's first row
        EmitColumnRowsToB(rows);
        hardware.EmitLoadVdpControlPortToC(); // OUT (C),E / OUT (C),D saves 6 T/row
        builder.Label(loop);
        hardware.EmitVdpControlWordFromDeViaC();
        builder.LoadAFromHl();
        hardware.EmitVdpTileEntryFromA(); // its palette, no flip, tiles 0-255
        builder.Emit(0x2C); // INC L: the staged column lies in one page

        // DE steps a row down, from the name table's last row to its first, and the staged column with it.
        EmitStepNameTableRow(rowReady, () => builder.Emit(0x2E, (byte)(StagedColumnStart & 0xFF))); // LD L,n
        builder.DecrementBJumpIfNotZero(loop);
        builder.Emit(0xC9); // RET
    }

    // The stack holds the source of the column's top row, which the row cursor wraps at the scene's height, and DE the
    // VDP write address of that row. Pops the source to HL with C = 0 when the camera's top row lies in the scene, or blank tiles to
    // the end of the column when the whole column lies above the scene or past its last row (#3374). When the top row
    // lies n rows above the scene, HL = the last n blank tiles, the column's end is theirs, the stack holds the column's
    // first source tile in place of the top row's and C = 1, for the column's routine to switch to it.
    private void EmitColumnSourceOutsideTheScene(int rows)
    {
        var sourceSet = $"{WriteColumnLabel}_source_set";
        var inScene = $"{WriteColumnLabel}_in_scene";
        var allBlank = $"{WriteColumnLabel}_all_blank";
        builder.Emit(0xD5); // PUSH DE
        builder.Emit(0x0E, 0); // LD C,0
        builder.XorA();
        builder.JumpAbsolute(0xCD, RowInWorldLabel); // CALL
        builder.JumpRelative(0x38, inScene); // JR C
        builder.Emit(0xCB, 0x7C); // BIT 7,H
        builder.JumpRelative(0x28, allBlank); // JR Z: past the last row
        builder.AddHlDe(); // HL = the top row, negative
        builder.LoadDe((ushort)rows);
        builder.AddHlDe();
        builder.Emit(0xCB, 0x7C); // BIT 7,H
        builder.JumpRelative(0x20, allBlank); // JR NZ: the whole column lies above the scene
        builder.Emit(0xEB); // EX DE,HL
        builder.LoadHlLabel(BlankRowsLabel);
        builder.AddHlDe();
        builder.Emit(0x44); // LD B,H
        builder.Emit(0x4D); // LD C,L
        builder.LoadHlAbsolute(CamEdges.ColumnEnd);
        EmitLoadHeightToDe();
        builder.Emit(0xED, 0x52); // SBC HL,DE: the column's first source tile, after an ADD HL,DE that left carry clear
        builder.Emit(0xD1); // POP DE
        builder.Emit(0xE3); // EX (SP),HL
        builder.LoadHlLabel(BlankRowsEndLabel);
        builder.StoreHlAbsolute(CamEdges.ColumnEnd);
        builder.Emit(0x60); // LD H,B
        builder.Emit(0x69); // LD L,C
        builder.Emit(0x0E, 1); // LD C,1
        builder.JumpRelative(0x18, sourceSet); // JR
        builder.Label(inScene);
        builder.Emit(0xD1); // POP DE
        builder.Emit(0xE1); // POP HL
        builder.JumpRelative(0x18, sourceSet); // JR
        builder.Label(allBlank);
        builder.Emit(0xD1); // POP DE
        builder.Emit(0xE1); // POP HL
        builder.LoadHlLabel(BlankRowsLabel);
        builder.Label(sourceSet);
    }

    // The row the last step brought into view, staged: the bottom row going down, the top row going up.
    // Without row streaming, the stage is a band's alone (#3984).
    private void EmitStageRoutine()
    {
        var up = $"{StageLabel}_up";
        var band = $"{StageLabel}_band";
        builder.Label(StageLabel);
        if (HasBands)
        {
            EmitStageSceneCells();
        }

        if (!Features.StreamsRows)
        {
            if (WritesSceneRows)
            {
                EmitStageSceneRow(band);
            }
            else
            {
                builder.Emit(0xC9); // RET
            }

            return;
        }

        builder.LoadA(CamEdges.PendingRow);
        builder.Emit(0xB7); // OR A
        if (WritesSceneRows)
        {
            builder.JumpAbsolute(0xCA, band); // JP Z: the stage is free for a band's row
        }
        else
        {
            builder.Emit(0xC8); // RET Z
        }

        builder.DecrementA();
        builder.JumpRelative(0x20, up); // JR NZ
        EmitStageEdgeRow(StreamedRows - 1, CamEdges.BottomSlot, CamEdges.BottomSource);
        builder.Label(up);
        EmitStageEdgeRow(0, Cam.TopSlot, Cam.TopSource);
        if (WritesSceneRows)
        {
            EmitStageSceneRow(band);
        }
    }

    // A row outside the scene: the blank tile in every staged column.
    private void EmitStageBlankRoutine()
    {
        if (!StagesBlankRows)
        {
            return;
        }

        var entry = $"{StageBlankLabel}_entry";
        builder.Label(StageBlankLabel);
        builder.LoadHl(StagedRowStart);
        builder.Emit(0x06, (byte)NameTableColumns); // LD B,n
        builder.LoadAImmediate(BlankTile);
        builder.Label(entry);
        builder.StoreAToHl();
        builder.IncrementHl();
        builder.DecrementBJumpIfNotZero(entry);
        builder.Emit(0xC9); // RET
    }

    // The stage of a band's next row (#3975), when the camera's step left none of its own:
    // nothing while the band has no row left, the name table is the page's or a scene activation is pending. Else
    // finds the row's slot and source when streaming rows, stages it through StageSceneRowOneLabel, and advances.
    private void EmitStageSceneRow(string label)
    {
        var step = $"{label}_step";
        var found = $"{label}_found";
        var writes = $"{label}_writes";
        builder.Label(label);
        page.EmitJumpIfWritingBand(writes); // the rows of a box are the page's own band (#4012): the page shows, and they go on
        page.EmitReturnWhileCovered();
        builder.Label(writes);
        if (activatesWorlds)
        {
            builder.LoadA(Activation.PendingWorld);
            builder.Emit(0xB7); // OR A
            builder.Emit(0xC0); // RET NZ
        }

        builder.LoadA(SceneRowsRam.Count);
        builder.Emit(0xB7); // OR A
        builder.Emit(0xC8); // RET Z
        if (Features.StreamsRows)
        {
            var rows = Plan.Rows;
            builder.LoadA(Cam.TopSource);
            builder.StoreA(SceneRowsRam.Source);
            builder.LoadA(Cam.TopSlot);
            builder.StoreA(SceneRowsRam.Slot);
            builder.LoadA(SceneRowsRam.Row);
            builder.Emit(0xB7); // OR A
            builder.JumpAbsolute(0xCA, found); // JP Z
            builder.LoadBFromA();
            builder.Label(step);
            builder.PushBc();
            Edges.EmitStep(new(SceneRowsRam.Slot), rows.RingCells, forward: true);
            Edges.EmitStep(new(SceneRowsRam.Source), rows.SourceCells, forward: true, size: RuntimeHeight);
            builder.PopBc();
            builder.Emit(0x05); // DEC B
            builder.JumpAbsolute(0xC2, step); // JP NZ
            builder.Label(found);
        }

        builder.JumpAbsolute(0xCD, StageSceneRowOneLabel); // CALL
        builder.LoadHl(SceneRowsRam.Row);
        builder.Emit(0x34); // INC (HL)
        builder.LoadHl(SceneRowsRam.Count);
        builder.Emit(0x35); // DEC (HL)
        builder.LoadAImmediate(1);
        builder.StoreA(SceneRowsRam.Staged);
        builder.Emit(0xC9); // RET
    }

    // Stages one row of the scene into CameraStage.Row (for a band row, uncover, placing a held camera, or restart),
    // with its collected and changed cells and the scene's prints in its name-table row, or blank for a box row, or,
    // where the page may take the rows of a HUD in the name table, a row of the HUD from its kept cells.
    // Input: SceneRows.Row (and SceneRows.Slot/Source when StreamsRows). Leaves SceneRows.Slot set.
    private void EmitStageSceneRowOne(MasterSystemLoweringContext context)
    {
        var past = $"{StageSceneRowOneLabel}_past";
        var staged = $"{StageSceneRowOneLabel}_staged";
        var boxRow = $"{StageSceneRowOneLabel}_box";
        var hudRow = $"{StageSceneRowOneLabel}_hud";
        builder.Label(StageSceneRowOneLabel);
        if (!Features.StreamsRows)
        {
            builder.LoadA(SceneRowsRam.Row);
            builder.StoreA(SceneRowsRam.Slot);
        }

        void EmitRowToSourceOrJump(string outside)
        {
            EmitSubtractImageRowFromA();
            builder.StoreA(SceneRowsRam.Source);
            EmitCompareBandRows();
            builder.JumpAbsolute(0xD2, outside); // JP NC: above or past the scene's rows
        }

        EmitJumpIfBoxRow(boxRow);
        if (page.CoversHudRows)
        {
            // A row past the playfield's is the HUD's, in the name table's last rows (#4290).
            builder.LoadA(SceneRowsRam.Row);
            builder.CompareImmediate((byte)PlayfieldRows);
            builder.JumpAbsolute(0xD2, hudRow); // JP NC
        }

        if (WritesEdges)
        {
            var blanksPast = Features.StreamsRows ? Plan.BlanksRowsPastWorld : true;
            if (Features.StreamsRows)
            {
                if (blanksPast)
                {
                    builder.LoadA(SceneRowsRam.Row);
                    EmitJumpIfRowPastWorld(past);
                }
            }
            else
            {
                EmitRowToSourceOrJump(past);
            }

            EmitRowQueued(SceneRowsRam.Slot, SceneRowsRam.Source);
            EmitStageRowAt(SceneRowsRam.Slot, SceneRowsRam.Source);
            if (blanksPast)
            {
                builder.JumpAbsolute(staged);
                builder.Label(past);
                if (Features.StreamsRows)
                {
                    EmitStageBlankRowAt(SceneRowsRam.Source);
                }
                else
                {
                    builder.LoadA(SceneRowsRam.Slot);
                    EmitStageImageNameTableRow(context);
                }

                builder.Label(staged);
            }
        }
        else
        {
            EmitStageImageNameTableRow(context);

            if (HasRowLists)
            {
                builder.LoadA(SceneRowsRam.Slot);
                EmitRowToSourceOrJump(staged);
                EmitRowQueued(SceneRowsRam.Slot, SceneRowsRam.Source);
                tileChanges!.RowLists!.EmitCommitted(SceneRowsRam.Source);
                builder.Label(staged);
            }
        }

        if (tilemapWrites is { HoldsScenePrints: true } rowPrints)
        {
            builder.LoadA(SceneRowsRam.Slot);
            rowPrints.EmitPatchRowPrintsCall();
        }

        builder.Emit(0xC9); // RET
        if (page.ShowsBand)
        {
            builder.Label(boxRow);
            builder.JumpAbsolute(StageBlankLabel); // JP: tail-call
        }

        if (page.CoversHudRows)
        {
            // The HUD as last printed, over a blank row.
            builder.Label(hudRow);
            builder.JumpAbsolute(0xCD, StageBlankLabel); // CALL
            builder.LoadA(SceneRowsRam.Row);
            tilemapWrites?.EmitStageHudRowCall();
            builder.Emit(0xC9); // RET
        }
    }

    // Compares A against the active scene's band row count (carry set while A < BandRows).
    private void EmitCompareBandRows()
    {
        if (sizes is not null)
        {
            builder.LoadHl(Activation.BandRows);
            builder.Emit(0xBE); // CP (HL)
        }
        else
        {
            builder.CompareImmediate(unchecked((byte)(World.BandRows)));
        }
    }

    private void EmitStageImageNameTableRow(MasterSystemLoweringContext context)
    {
        var blank = builder.CreateLabel("stage_image_blank");
        var done = builder.CreateLabel("stage_image_done");
        if (!ActivationEmitter.TryEmitStageActiveNameTableRow(blank, context))
        {
            if (hardware.DrawnNameTableRange is not { } drawn) builder.JumpRelative(0x18, blank); // JR
            else
            {
                if (drawn.FirstRow != 0)
                {
                    builder.SubtractAImmediate((byte)drawn.FirstRow);
                    builder.JumpRelative(0x38, blank); // JR C
                }

                builder.CompareImmediate((byte)drawn.RowCount);
                builder.JumpRelative(0x30, blank); // JR NC
                builder.LoadDeLabel(hardware.NameTableLabel);
                var banked = hardware.IsNameTableBanked;
                EmitStageNameTableRow(builder, hardware, StagedRowStart, banked, banked ? () => hardware.EmitSelectDataBank(hardware.NameTableLabel) : null);
            }
        }

        builder.JumpRelative(0x18, done); // JR
        builder.Label(blank);
        builder.JumpAbsolute(0xCD, StageBlankLabel); // CALL
        builder.Label(done);
    }

    // HL = A * 64 (the byte offset of name-table row A).
    private static void EmitRowOffsetToHl(IZ80FamilyCodeBuilder builder)
    {
        builder.LoadLFromA();
        builder.LoadHImmediate(0);
        for (var shift = 0; shift < 6; shift++)
        {
            builder.Emit(0x29); // ADD HL,HL: row * 64
        }
    }

    // A = row index, DE = name table base in ROM: maps optional bank, copies its 32 tile bytes to CameraStage.Row, restores bank.
    internal static void EmitStageNameTableRow(
        IZ80FamilyCodeBuilder builder,
        IMasterSystemHardwarePrimitives hardware,
        ushort stageRowAddress,
        bool banked,
        Action? selectBank)
    {
        var loop = builder.CreateLabel("stage_nt_row_copy");
        EmitRowOffsetToHl(builder);
        builder.AddHlDe();
        selectBank?.Invoke();
        builder.LoadDe(stageRowAddress);
        builder.Emit(0x06, (byte)hardware.NameTableColumns); // LD B,32
        builder.Label(loop);
        builder.LoadAFromHl();
        builder.Emit(0x12); // LD (DE),A
        builder.IncrementHl();
        builder.IncrementHl();
        builder.Emit(0x13); // INC DE
        builder.DecrementBJumpIfNotZero(loop);
        if (banked)
        {
            hardware.EmitRestoreFlowBank();
        }
    }

    // In the stage of a band's row, in a program whose page shows over a band of rows (#4012): jumps to box when the row
    // is one the band writes blank, a box's, at or past the band's first blank row: in a program whose page may cover
    // the HUD's rows too (#4282), a row past the playfield's only when the band covers them (SceneRows.HudBlank). A =
    // the band's row either way.
    private void EmitJumpIfBoxRow(string box)
    {
        if (page.ShowsBand)
        {
            builder.LoadA(SceneRowsRam.Blank);
            builder.LoadBFromA();
            builder.LoadA(SceneRowsRam.Row);
            builder.CompareB();
            if (!page.CoversHud)
            {
                builder.JumpAbsolute(0xD2, box); // JP NC
                return;
            }

            var scene = builder.CreateLabel("stage_box_scene");
            builder.JumpRelative(0x38, scene); // JR C: above the box
            builder.CompareImmediate((byte)PlayfieldRows);
            builder.JumpAbsolute(0xDA, box); // JP C: the playfield's
            builder.LoadA(SceneRowsRam.HudBlank);
            builder.OrAFromA();
            builder.LoadA(SceneRowsRam.Row); // keeps the flags
            builder.JumpAbsolute(0xC2, box); // JP NZ: the HUD's, which the band covers
            builder.Label(scene);
        }
    }

    // Stages the edge row offset rows below the camera's top row, whose source row the cursor holds, and returns: blank
    // outside the scene, else its tiles.
    private void EmitStageEdgeRow(int offset, ushort slot, ushort source)
    {
        if (Plan.BlanksRowsPastWorld)
        {
            var blank = builder.CreateLabel("camera_stage_past");
            builder.LoadAImmediate(unchecked((byte)(offset)));
            EmitJumpIfRowPastWorld(blank);
            EmitStageRowAt(slot, source);
            builder.Emit(0xC9); // RET
            builder.Label(blank);
            EmitStageBlankRowAt(source);
        }
        else
        {
            EmitStageRowAt(slot, source);
        }

        builder.Emit(0xC9); // RET
    }

    // Stages a row outside the scene as blank, then the list of its source row as a staged row's: none, since the step
    // that queued the row took none (EmitCross).
    private void EmitStageBlankRowAt(ushort source)
    {
        builder.JumpAbsolute(0xCD, StageBlankLabel); // CALL
        if (HasRowLists)
        {
            tileChanges!.RowLists!.EmitCommitted(source);
        }
    }

    // Jumps to past when the row A rows below the camera's top row lies above the scene or past its last row (#3374).
    // Keeps BC.
    private void EmitJumpIfRowPastWorld(string past)
    {
        builder.JumpAbsolute(0xCD, RowInWorldLabel); // CALL
        builder.JumpAbsolute(0xD2, past); // JP NC
    }

    // A = rows below the camera's top row: carry set when that row lies in the scene, clear above its first row or past
    // its last (#3374), and then HL = row - height is negative above it and not past it; DE = height. The row is counted
    // from the camera's Y, a signed word, not from the row cursors, which wrap at the scene's height. Keeps BC.
    private void EmitRowInWorldRoutine()
    {
        builder.Label(RowInWorldLabel);
        EmitCameraTopRowToHl();

        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.AddHlDe();
        EmitLoadHeightToDe();
        builder.Emit(0xB7);       // OR A
        builder.Emit(0xED, 0x52); // SBC HL,DE: carry while the row, a row above the scene as a large unsigned one, is less than the height
        builder.Emit(0xC9); // RET
    }

    /// <summary>
    /// A = a world row: A = its row below the camera's top row, carry set when it lies among the rows the camera
    /// streams, clear above or below them. Keeps BC, DE and HL. A collected or changed cell finds its name-table
    /// row from the camera's Y with it, not from the top row cursor, which wraps at the scene's height (#3374).
    /// </summary>
    public void EmitRowOnScreen() => builder.JumpAbsolute(0xCD, RowOnScreenLabel); // CALL

    private void EmitRowOnScreenRoutine()
    {
        var outside = $"{RowOnScreenLabel}_outside";
        builder.Label(RowOnScreenLabel);
        builder.Emit(0xE5); // PUSH HL
        builder.Emit(0xD5); // PUSH DE
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        EmitCameraTopRowToHl();
        builder.Emit(0xEB); // EX DE,HL: HL = the world row, DE = the camera's top row
        builder.Emit(0xB7);       // OR A
        builder.Emit(0xED, 0x52); // SBC HL,DE
        builder.LoadAFromH();
        builder.Emit(0xB7); // OR A: carry clear
        builder.JumpRelative(0x20, outside); // JR NZ: above the camera's top row, or 256 rows below it
        builder.LoadAFromL();
        builder.CompareImmediate(unchecked((byte)(StreamedRows)));
        builder.Label(outside);
        builder.Emit(0xD1); // POP DE
        builder.Emit(0xE1); // POP HL
        builder.Emit(0xC9); // RET
    }

    /// <summary>HL = the camera's top row, the world row of its Y as a signed word, negative above the scene.</summary>
    internal void EmitCameraTopRowToHl()
    {
        EmitPositionToHl(isX: false);
        EmitHlPixelsToCells();
    }

    // DE = the active scene's height in rows.
    private void EmitLoadHeightToDe()
    {
        if (RuntimeHeight is { } height)
        {
            builder.Emit(0xED, 0x5B, (byte)(height & 0xFF), (byte)(height >> 8)); // LD DE,(height)
        }
        else
        {
            builder.LoadDe((ushort)Plan.Rows.SourceCells);
        }
    }

    // A = columns past the camera's left tile: carry set when that column lies in the scene, clear left of its first
    // column or past its last (#3330). The column is counted from the camera's X, a signed word, not from the column
    // cursors, which wrap at the scene's width. Keeps BC.
    private void EmitColumnInWorldRoutine()
    {
        builder.Label(ColumnInWorldLabel);
        builder.LoadEFromA();
        if (MixesHorizontalRepeat)
        {
            EmitCarryWhenActiveSceneRepeats();
            builder.Emit(0xD8); // RET C: a repeating scene has no column outside it
        }

        builder.LoadDImmediate(0);
        EmitCameraLeftTileToHl();
        builder.AddHlDe();
        EmitLoadWidthToDe();
        builder.Emit(0xB7);       // OR A
        builder.Emit(0xED, 0x52); // SBC HL,DE: carry while the column, a column left of the scene as a large unsigned one, is less than the width
        builder.Emit(0xC9); // RET
    }

    /// <summary>
    /// HL = the camera's X or Y: its word, or the scene's origin in a program whose camera never resets, which no path
    /// moves off it, so it reserves no position (<see cref="Portable2DMasterSystemRam.Camera"/>).
    /// </summary>
    internal void EmitPositionToHl(bool isX)
    {
        if (ram.Camera is { } cam)
        {
            builder.LoadHlAbsolute(isX ? cam.XLow : cam.YLow);
        }
        else
        {
            builder.LoadHl(0);
        }
    }

    /// <summary>A = the low byte of the camera's X, as <see cref="EmitPositionToHl"/> reads it. Keeps the flags.</summary>
    internal void EmitXLowToA()
    {
        if (ram.Camera is { } cam)
        {
            builder.LoadA(cam.XLow);
        }
        else
        {
            builder.LoadAImmediate(0);
        }
    }

    /// <summary>HL = the camera's left tile, the world column of its X as a signed word, negative left of the scene.</summary>
    internal void EmitCameraLeftTileToHl()
    {
        EmitPositionToHl(isX: true);
        EmitHlPixelsToCells();
    }

    // HL = a position in pixels, a signed word: the cell it lies in.
    private void EmitHlPixelsToCells()
    {
        for (var shift = 0; shift < 3; shift++)
        {
            builder.Emit(0xCB, 0x2C); // SRA H
            builder.Emit(0xCB, 0x1D); // RR L
        }
    }

    // DE = the active scene's width in columns.
    private void EmitLoadWidthToDe()
    {
        if (RuntimeWidth is { } width)
        {
            builder.Emit(0xED, 0x5B, (byte)(width & 0xFF), (byte)(width >> 8)); // LD DE,(width)
        }
        else
        {
            builder.LoadDe((ushort)Plan.Columns.SourceCells);
        }
    }

    // A column outside a scene that shows once (#3330): the blank tile in every row of the staged column.
    private void EmitStageBlankColumnRoutine()
    {
        var entry = $"{StageBlankColumnLabel}_entry";
        builder.Label(StageBlankColumnLabel);
        builder.LoadHl(StagedColumnStart);
        builder.Emit(0x06, (byte)StagedColumnBytes); // LD B,n
        builder.LoadAImmediate(BlankTile);
        builder.Label(entry);
        builder.StoreAToHl();
        builder.IncrementHl();
        builder.DecrementBJumpIfNotZero(entry);
        builder.Emit(0xC9); // RET
    }

    // A = name table column. Writes the blank tile into it, over the rows a column writes (#3330).
    private void EmitWriteBlankColumnRoutine()
    {
        var loop = $"{WriteBlankColumnLabel}_loop";
        var rowReady = $"{WriteBlankColumnLabel}_row_ready";
        builder.Label(WriteBlankColumnLabel);
        builder.AndImmediate(unchecked((byte)(Plan.Columns.RingCells - 1)));
        builder.AddAFromA();
        builder.LoadCFromA(); // C = byte offset of the column in a name table row
        EmitColumnRowsToB(EmitColumnFirstRowToDe());
        builder.Label(loop);
        hardware.EmitVdpControlWordFromDe();
        builder.LoadAImmediate(BlankTile);
        hardware.EmitVdpDataByteFromA();
        builder.XorA();
        hardware.EmitVdpDataByteFromA(); // palette 0, no flip, tiles 0-255
        EmitStepNameTableRow(rowReady);
        builder.DecrementBJumpIfNotZero(loop);
        builder.Emit(0xC9); // RET
    }

    // C = the byte offset of a column in a name table row: DE = the VDP write address of the first row a column writes,
    // the camera's top slot when it streams rows, else the band's first row, its image row (#3635). Returns how many rows
    // it writes.
    private int EmitColumnFirstRowToDe()
    {
        int rows;
        if (Features.StreamsRows)
        {
            rows = StreamedRows;
            builder.LoadA(Cam.TopSlot);
            EmitNameTableRowAddressFromA();
        }
        else if (DescriptorStartRow is not null)
        {
            rows = World.BandRows;
            builder.XorA();
            EmitAddImageRowToA();
            EmitNameTableRowAddressFromA();
        }
        else
        {
            rows = World.BandRows;
            builder.LoadHl((ushort)(NameTableWrite + (ImageRow(World, Features) * NameTableRowBytes)));
        }

        builder.Emit(0x59); // LD E,C
        builder.LoadDImmediate(0);
        builder.AddHlDe();
        builder.Emit(0xEB); // EX DE,HL: DE = VDP write address
        return rows;
    }

    // DE = a VDP write address in the name table: steps it a row down, from the last row to the first, where it emits
    // what the caller wraps with it. D only reaches NameTableWriteEndHigh when E + NameTableRowBytes carries.
    private void EmitStepNameTableRow(string rowReady, Action? wrap = null)
    {
        builder.LoadAFromE();
        builder.AddAImmediate((byte)NameTableRowBytes);
        builder.LoadEFromA();
        builder.JumpRelative(0x30, rowReady); // JR NC: D did not advance
        builder.Emit(0x14); // INC D
        builder.LoadAFromD();
        builder.CompareImmediate(NameTableWriteEndHigh);
        builder.JumpRelative(0x20, rowReady); // JR NZ
        builder.LoadDImmediate((byte)(NameTableWrite >> 8));
        wrap?.Invoke();
        builder.Label(rowReady);
    }

    // A = the name-table row of the first row a column holds: the camera's top slot when it streams rows, else the
    // band's first row, its image row (#3635). Returns how many rows it holds. Keeps BC and DE.
    private int EmitColumnFirstRowToA()
    {
        if (Features.StreamsRows)
        {
            builder.LoadA(Cam.TopSlot);
            return StreamedRows;
        }

        builder.XorA();
        EmitAddImageRowToA();
        return World.BandRows;
    }

    // B = how many rows a column writes: the rows from the top slot, or the band, the active world's when the worlds'
    // sizes differ.
    private void EmitColumnRowsToB(int rows)
    {
        if (sizes is not null && !Features.StreamsRows)
        {
            builder.LoadA(Activation.BandRows);
            builder.LoadBFromA(); // B = the active world's band
        }
        else
        {
            builder.Emit(0x06, (byte)rows); // LD B,rows
        }
    }

    // The staged row's columns that lie outside the scene take the blank tile: of the 32 from the camera's left column,
    // each at its name table column, those left of the scene's first column and those past its last (#3330). The
    // columns inside the scene are skipped as one run, so a row wholly inside it, the usual one, costs no loop (#3900).
    private void EmitStageBlankOutsideRoutine()
    {
        var left = $"{StageBlankOutsideLabel}_left";
        var inside = $"{StageBlankOutsideLabel}_inside";
        var right = $"{StageBlankOutsideLabel}_right";
        builder.Label(StageBlankOutsideLabel);
        if (MixesHorizontalRepeat)
        {
            EmitCarryWhenActiveSceneRepeats();
            builder.Emit(0xD8); // RET C: a repeating scene keeps its wrapped columns
        }

        EmitRowLeftTileToHl();
        builder.LoadDe((ushort)Plan.Columns.TrailingEdge);
        builder.AddHlDe(); // HL = the world column of the left cursor
        if (ImageHoldsStart(Features))
        {
            EmitTileOfX(Plan.Columns.TrailingEdge);
        }
        else
        {
            builder.LoadAFromL();
        }

        builder.AndImmediate(unchecked((byte)(Plan.Columns.RingCells - 1)));
        builder.LoadCFromA(); // C = its name table column
        builder.Emit(0x06, (byte)Plan.Columns.RingCells); // LD B,n: the columns left to place

        // The columns left of the scene's first, while the column is negative.
        builder.Label(left);
        builder.Emit(0xCB, 0x7C); // BIT 7,H
        builder.JumpRelative(0x28, inside); // JR Z
        EmitBlankStagedColumn();
        builder.IncrementHl();
        builder.DecrementBJumpIfNotZero(left);
        builder.Emit(0xC9); // RET

        // HL = a column at or past the scene's first: the columns from it to the scene's last are skipped.
        builder.Label(inside);
        builder.Emit(0xEB); // EX DE,HL
        if (RuntimeWidth is { } width)
        {
            builder.LoadHlAbsolute(width);
        }
        else
        {
            builder.LoadHl((ushort)Plan.Columns.SourceCells);
        }

        builder.Emit(0xB7);       // OR A
        builder.Emit(0xED, 0x52); // SBC HL,DE: the scene's columns from this one on; none when the column is past its last
        builder.JumpRelative(0x38, right); // JR C
        builder.JumpRelative(0x28, right); // JR Z
        builder.LoadAFromH();
        builder.Emit(0xB7); // OR A
        builder.Emit(0xC0); // RET NZ: the scene holds every column left
        builder.LoadAFromL();
        builder.Emit(0xB8); // CP B
        builder.Emit(0xD0); // RET NC: the scene holds every column left
        builder.LoadEFromA();
        builder.LoadAFromB();
        builder.Emit(0x93); // SUB E
        builder.LoadBFromA(); // B = the columns past the scene's last
        builder.Emit(0x79); // LD A,C
        builder.Emit(0x83); // ADD A,E
        builder.AndImmediate(unchecked((byte)(Plan.Columns.RingCells - 1)));
        builder.LoadCFromA(); // C = the name table column of the first of them

        builder.Label(right);
        EmitBlankStagedColumn();
        builder.DecrementBJumpIfNotZero(right);
        builder.Emit(0xC9); // RET
    }

    // The staged row's byte of name table column C takes the blank tile, and C moves to the next column, wrapping at the
    // name table's width. Changes A and DE.
    private void EmitBlankStagedColumn()
    {
        builder.Emit(0x79); // LD A,C
        builder.AddAImmediate(unchecked((byte)(StagedRowStart & 0xFF)));
        builder.LoadEFromA();
        builder.LoadDImmediate(unchecked((byte)(StagedRowStart >> 8)));
        builder.LoadAImmediate(BlankTile);
        builder.Emit(0x12); // LD (DE),A
        builder.Emit(0x79); // LD A,C
        builder.IncrementA();
        builder.AndImmediate(unchecked((byte)(Plan.Columns.RingCells - 1)));
        builder.LoadCFromA();
    }

    // C = source row. Stages the 32 resident world columns, from the left column cursor, into the staged row, a byte per
    // name-table column, wrapping from name table column 31 to 0 and from the last source column to the first.
    private void EmitStageRowRoutine()
    {
        var entry = $"{RowRunLabel}_entry";
        var walkerReady = $"{RowRunLabel}_walker_ready";
        EmitWorldReader(StageRowLabel);
        EmitRowTileOfX(Plan.Columns.TrailingEdge);
        builder.AndImmediate(unchecked((byte)(Plan.Columns.RingCells - 1)));
        builder.LoadBFromA(); // B = name table column of the left edge
        builder.AddAImmediate(unchecked((byte)(StagedRowStart & 0xFF)));
        builder.LoadLFromA();
        builder.LoadHImmediate(unchecked((byte)(StagedRowStart >> 8)));
        builder.Emit(0xE5); // PUSH HL
        builder.Emit(0xDD, 0xE1); // POP IX: the staged byte of the left edge's column
        builder.Emit(0xC5); // PUSH BC
        builder.LoadAImmediate(unchecked((byte)(Plan.Columns.RingCells)));
        builder.SubtractB();
        builder.LoadBFromA(); // entries before the name table row wraps
        builder.LoadHlAbsolute(RowLeftSource);
        Table.EmitEntryAddressToHl(builder);
        builder.Emit(0xEB); // EX DE,HL: DE walks the column table
        builder.JumpAbsolute(0xCD, RowRunLabel); // CALL
        builder.Emit(0xC1); // POP BC: B = entries after the wrap
        builder.LoadAFromB();
        builder.Emit(0xB7); // OR A
        builder.Emit(0xC8); // RET Z
        builder.Emit(0xDD, 0x21, (byte)(StagedRowStart & 0xFF), (byte)(StagedRowStart >> 8)); // LD IX,nn

        // B entries from the column DE points at, each the tile C rows down that column.
        builder.Label(RowRunLabel);
        builder.Label(entry);
        Table.EmitWalkEntryToHl(builder);
        builder.LoadAFromHl();
        builder.Emit(0xDD, 0x77, 0x00); // LD (IX+0),A
        builder.Emit(0xDD, 0x23); // INC IX
        Table.EmitWrapWalker(builder, walkerReady);
        builder.DecrementBJumpIfNotZero(entry);
        builder.Emit(0xC9); // RET
    }

    // A = name table row. Writes the staged row, in the vertical blank or with the display off.
    private void EmitWriteRowRoutine()
    {
        var entry = $"{WriteRowLabel}_entry";
        builder.Label(WriteRowLabel);
        EmitNameTableRowAddressFromA();
        hardware.EmitVdpControlWordFromHl();
        builder.LoadHl(StagedRowStart);
        builder.Emit(0x06, (byte)NameTableColumns); // LD B,n
        builder.Label(entry);
        builder.LoadAFromHl();
        hardware.EmitVdpTileEntryFromA();
        builder.IncrementHl();
        builder.DecrementBJumpIfNotZero(entry);
        builder.Emit(0xC9); // RET
    }

    // HL = VDP write address of name table row A.
    private void EmitNameTableRowAddressFromA()
    {
        EmitRowOffsetToHl(builder);
        builder.LoadDe(NameTableWrite);
        builder.AddHlDe();
    }

    // DE = first tile of source column HL, from the column table, with its bank mapped.
    private void EmitColumnBaseToDe()
    {
        Table.EmitEntryAddressToHl(builder);
        Table.EmitReadEntryToDe(builder);
    }

    // Multi-scene tables are emitted per compiled world in MasterSystemRomBuilder.DataBlobs.
    private void EmitWorldData()
    {
        if (activatesWorlds)
        {
            return;
        }

        foreach (var blob in Table.RomDataBlobs())
        {
            hardware.EmitRomDataBlobIfFixed(blob);
        }
    }

    /// <summary>
    /// The world's tiles as lines: a pointer per source column, then the columns, each Height tiles
    /// from the top; a world larger than a bank is split across banks.
    /// </summary>
    /// <remarks>
    /// In a program that activates worlds, tables that fit one bank pack into shared data banks (#4577)
    /// while multi-bank split tables take consecutive bank-aligned banks. Worlds of different sizes take
    /// one entry size (<paramref name="split"/>), and the camera's reader finds the active table's start
    /// and end in RAM (<paramref name="activeStart"/>, <paramref name="activeEnd"/>).
    /// </remarks>
    public static MasterSystemLineTable WorldTable(MasterSystemWorld world, int? activatedId = null, bool? split = null, ushort? activeStart = null, ushort? activeEnd = null) =>
        new(WorldTableLabel(activatedId ?? 1), WorldTableEndLabel(activatedId ?? 1), world.Width, world.Height,
            column => world.ColumnMajorTiles.AsSpan(column * world.Height, world.Height).ToArray(),
            split, activeStart, activeEnd);

    /// <summary>The label of a world's column table: the first world's, or that of an activated world by id.</summary>
    internal static string WorldTableLabel(int worldId) => worldId == 1 ? ColumnTableLabel : $"{ColumnTableLabel}_world{worldId}";

    /// <summary>The label past the last entry of a world's column table.</summary>
    internal static string WorldTableEndLabel(int worldId) => $"{WorldTableLabel(worldId)}_end";

    // A routine that reads the world: when the world lives in a data bank, its entry maps that bank
    // (the active world's, in a program that activates worlds) into slot 2 around the body and then
    // maps the program flow's bank back. A keeps its value.
    private void EmitWorldReader(string label)
    {
        if (!hardware.IsDataBanked(ColumnTableLabel))
        {
            builder.Label(label);
            return;
        }

        var body = $"{label}_body";
        builder.Label(label);
        builder.PushAf();
        if (activatesWorlds)
        {
            hardware.EmitSelectStoredSlot2Bank(Activation.TilesBank);
        }
        else
        {
            hardware.EmitSelectDataBank(ColumnTableLabel);
        }

        builder.PopAf();
        builder.JumpAbsolute(0xCD, body); // CALL
        hardware.EmitRestoreFlowBank();
        builder.Emit(0xC9); // RET
        builder.Label(body);
    }

    private void EmitStoreWordImmediate(ushort address, int value)
    {
        builder.LoadHl((ushort)value);
        builder.StoreHlAbsolute(address);
    }

    private void EmitRegisterFromA(int register) =>
        hardware.EmitRegisterWriteFromAWithInterruptsOff(register);

    private sealed class MasterSystemCameraEdgePrimitives(IZ80FamilyCodeBuilder builder, Portable2DMasterSystemRam ram) : IPortable2DZ80FamilyCameraEdgePrimitives
    {
        public IZ80FamilyCodeBuilder Builder => builder;

        private Portable2DMasterSystemRam.CameraBlock Cam => ram.Camera.Required();

        private Portable2DMasterSystemRam.CameraEdgesBlock CamEdges => ram.CameraEdges.Required();

        public Portable2DZ80FamilyCameraAxis Columns => new(
            [],
            [
                new(CamEdges.LeftSource, (ushort)(CamEdges.LeftSource + 1)),
                new(CamEdges.RightSource, (ushort)(CamEdges.RightSource + 1)),
            ],
            new(CamEdges.PendingColumn, null, QueuedEdgesPerAxis));

        public Portable2DZ80FamilyCameraAxis Rows => new(
            [new(Cam.TopSlot), new(CamEdges.BottomSlot)],
            [new(Cam.TopSource), new(CamEdges.BottomSource)],
            new(CamEdges.PendingRow, null, QueuedEdgesPerAxis));
    }
}
