namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.NES.Lowering;

/// <summary>
/// The column a camera over a world kept whole in ROM (no packed camera, as on mapper 0) commits in a
/// vertical blank, and an upper bound on the CPU cycles it takes there (#1579): the pending column's
/// dispatch and load, one PPUADDR pair and a 32-step PPUDATA run of <paramref name="Rows"/> tiles, and
/// another pair for each further run of <paramref name="TileRuns"/> (#1585), then the
/// <paramref name="AttributeRows"/> attribute bytes of its block, each with its own PPUADDR pair.
/// One coefficient per emitted shape of <c>NesSdkOperationLowerer.EmitPendingCameraColumn</c>, worst
/// branch and page crossing included.
/// </summary>
/// <param name="Rows">The column's tile rows (<see cref="NesCameraConfig.RawColumnRows"/>).</param>
/// <param name="AttributeRows">The attribute bytes a column writes; 0 for a world without column attributes.</param>
/// <param name="WordCursor">Whether the world is wider than 255 columns, so the column is read through a 16-bit pointer.</param>
/// <param name="ActiveWorlds">
/// The worlds an activation plan dispatches each read over; 0 without one. They stay in fixed ROM: only
/// MMC3 banks them, its TVROM board always gives the camera four-screen nametables, 64 columns wide, and a
/// world activated whole fits the nametables, so its camera streams no columns.
/// </param>
/// <param name="WrappedColumnCheck">Whether the world's width is not a multiple of 4, so the commit tests for a wrapped column (#1563).</param>
/// <param name="StagedTiles">
/// Whether the main thread built the column in RAM before the vertical blank (#4717), in a program whose tiles change:
/// the commit then copies each tile from a fixed address, whatever cursor or activation plan reads the scene.
/// </param>
/// <param name="TileRuns">
/// The nametable runs of the column's tiles of fixed world rows: 1, or 2 for a band of four-screen nametables that
/// goes past row 30, whose rows from there lie in the nametable below.
/// </param>
internal readonly record struct NesRawColumnCommit(
    int Rows,
    int AttributeRows,
    bool WordCursor,
    int ActiveWorlds,
    bool WrappedColumnCheck,
    int TileRuns = 1,
    bool WordCursorLoad = false,
    bool ChecksOutsideScene = false,
    bool StagedTiles = false)
{
    // The pending-stream dispatch around the commit and the pending flag's clear.
    private const long SingleDispatchCycles = 22;

    // PendingColumnTarget/Source into the stream addresses; a word cursor also copies the source's high byte.
    private const long LoadCycles = 14;
    private const long WordCursorLoadCycles = 8;
    // Signed 16-bit outside-scene check before reading tiles or attributes for a non-repeating raw scene (#3902).
    private const long OutsideSceneCheckCycles = 24;

    // The latch reset, PPUCTRL's 32-step increment, the nametable select and the PPUADDR pair; a plain read
    // also loads the source column into X.
    private const long TileRunCycles = 36;
    private const long IndexedTileSetupCycles = 3;

    // One tile: its read and the PPUDATA store, or with a word cursor the row pointer's two stores, LDA (zp),Y
    // and the store.
    private const long PpuDataStoreCycles = 4;
    private const long WordCursorTileSetupCycles = 12;
    private const long WordCursorTileCycles = 23;

    // One staged tile: LDA abs.
    private const long StagedReadCycles = 4;

    // A further run's PPUADDR pair, both bytes from the target column: its nametable bit and the run's row, then the
    // column within the nametable (a further run starts at a nametable's first row).
    private const long FurtherTileRunCycles = 26;

    // The attribute pass: latch reset, both base address bytes, and the block index in X, or 16-bit in Y and
    // a scratch byte for a word cursor.
    private const long AttributeSetupCycles = 33;
    private const long BlockIndexCycles = 9;
    private const long WordCursorBlockIndexCycles = 23;
    private const long WrappedColumnCheckCycles = 12;

    // One attribute byte: its PPUADDR pair with both offsets and the PPUDATA store, then its read; a word
    // cursor's read sets the row pointer and reads it at Y.
    private const long AttributeAddressCycles = 26;
    private const long WordCursorAttributeReadCycles = 21;

    // A byte read from a world row label at X: LDA abs,X, or an activation plan's dispatch, where each world
    // it passes compares and jumps on, and the active one branches over that jump, across a page at worst,
    // reads its label and jumps out.
    private const long IndexedReadCycles = 5;
    private const long PassedWorldCycles = 11;
    private const long ActiveWorldReadCycles = 18;

    /// <summary>
    /// The column <c>NesSdkOperationLowerer.EmitPendingCameraColumn</c> commits for a camera of
    /// <paramref name="config"/> over the scenes <paramref name="setup"/> describes, which the camera starts over at
    /// the starts in <paramref name="background"/>, reading the lowerer's own predicates.
    /// </summary>
    internal static NesRawColumnCommit For(NesCameraConfig config, NesCameraSetupContext setup, Portable2DNesBackgroundSetup background) => new(
        config.RawColumnRows,
        setup.ColumnAttributeRowCount ?? 0,
        config.Plan.WideColumnCursor,
        setup.CompiledSceneWidths?.Count ?? 0,
        Portable2DNesCamera.ChecksWrappedColumnAttributesOf(config, setup),
        NameTableRuns(config).Count(),
        Portable2DNesCamera.KeepsColumnWordOf(config, setup, background),
        Portable2DNesCamera.StreamsPastShownOnceScenesOf(config, setup, background),
        setup.StagesPlainColumns);

    /// <summary>
    /// The nametable runs of a column that holds fixed world rows, in nametable order from the band's top row: a run
    /// ends at a nametable's 30th row, and the next one starts at the top of the nametable below.
    /// </summary>
    internal static IEnumerable<NesPackedColumnRun> NameTableRuns(NesCameraConfig config) =>
        new NesPackedColumnCommit(config.StreamY, config.RawColumnRows).TileRuns;

    /// <summary>The commit's CPU cycles in the vertical blank, at most.</summary>
    internal long Cycles
    {
        get
        {
            var tiles = ((TileRuns - 1) * FurtherTileRunCycles)
                + (ChecksOutsideScene ? OutsideSceneCheckCycles : 0)
                + (StagedTiles ? TileRunCycles + (Rows * (StagedReadCycles + PpuDataStoreCycles))
                    : WordCursor ? TileRunCycles + WordCursorTileSetupCycles + (Rows * WordCursorTileCycles)
                    : TileRunCycles + IndexedTileSetupCycles + (Rows * (WorldReadCycles + PpuDataStoreCycles)));
            var attributes = AttributeRows == 0
                ? 0
                : AttributeSetupCycles
                  + (WrappedColumnCheck ? WrappedColumnCheckCycles : 0)
                  + (WordCursor ? WordCursorBlockIndexCycles : BlockIndexCycles)
                  + (AttributeRows * (AttributeAddressCycles + (WordCursor ? WordCursorAttributeReadCycles : WorldReadCycles)));
            return SingleDispatchCycles + LoadCycles + (WordCursor || WordCursorLoad ? WordCursorLoadCycles : 0) + tiles + attributes;
        }
    }

    private long WorldReadCycles => ActiveWorlds == 0
        ? IndexedReadCycles
        : ((ActiveWorlds - 1) * PassedWorldCycles) + ActiveWorldReadCycles;
}
