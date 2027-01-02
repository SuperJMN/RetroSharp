namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Portable2D's per-compilation Game Boy RAM reservations. Every block is carved on demand from the Game Boy
/// target's WRAM or HRAM allocator (<see cref="IZ80FamilyRamAllocator"/>) only when the program uses that family,
/// and the fields of each block, in order, are declared here rather than in <c>RetroSharp.GameBoy</c>.
/// </summary>
internal sealed class Portable2DGameBoyRam
{
    internal CameraBlock? Camera { get; private set; }

    internal CameraStreamingBlock? CameraStreaming { get; private set; }

    internal CameraRowWordsBlock? CameraRowWords { get; private set; }

    internal CameraColumnRowsBlock? CameraColumnRows { get; private set; }

    internal ExtendedCameraStreamingBlock? ExtendedCameraStreaming { get; private set; }

    internal UnpackedStagedEdgesBlock? UnpackedStagedEdges { get; private set; }

    internal PackedCameraBlock? PackedCamera { get; private set; }

    internal BandsBlock? Bands { get; private set; }

    internal BandRowsBlock? BandRows { get; private set; }

    internal WorldPackValidationBlock? WorldPackValidation { get; private set; }

    internal WorldPackStateBlock? WorldPackState { get; private set; }

    internal CollisionQueryBlock? CollisionQuery { get; private set; }

    internal RuntimeRamRange? WorldPackStaging { get; private set; }

    internal RuntimeRamRange? CollisionMemo { get; private set; }

    internal WorldActivationBlock? WorldActivation { get; private set; }

    internal CollectiblesBlock? Collectibles { get; private set; }

    internal CollectibleEdgeListsBlock? CollectibleEdgeLists { get; private set; }

    internal CollectibleRowsBlock? CollectibleRows { get; private set; }

    internal TileChangesBlock? TileChanges { get; private set; }

    internal WorldBoxBlock? WorldBox { get; private set; }

    internal TileFlagsScratchBlock? TileFlagsScratch { get; private set; }

    internal TileTouchScratchBlock? TileTouchScratch { get; private set; }

    internal Z80FamilyTextCellsBlock? TextCells { get; private set; }

    internal ScenePageBlock? ScenePage { get; private set; }

    internal SpriteTableBlock? SpriteTable { get; private set; }

    internal SpriteDrawBlock? SpriteDraw { get; private set; }

    internal SpritePassesBlock? SpritePasses { get; private set; }

    internal PagedSpritesBlock? PagedSprites { get; private set; }

    internal SpriteEffectBlock? SpriteEffect { get; private set; }

    internal AudioBlock? Audio { get; private set; }

    internal ushort ScreenTileFlagsColumn =>
        CameraStreaming?.ScreenTileFlagsColumn ?? TileFlagsScratch.Required().Column;

    internal ushort ScreenTileFlagsColumnHigh =>
        CameraStreaming.Required().ScreenTileFlagsColumnHigh;

    internal ushort TileTouchXLow =>
        TileChanges?.XLow ?? TileTouchScratch.Required().XLow;

    internal ushort TileTouchYLow =>
        TileChanges?.YLow ?? TileTouchScratch.Required().YLow;

    internal ushort TileTouchLocatedColumnLow =>
        Collectibles?.ColumnLow ?? TileTouchScratch.Required().LocatedColumnLow;

    internal ushort TileTouchLocatedRow =>
        Collectibles?.Row ?? TileTouchScratch.Required().LocatedRow;

    internal void ReserveWorldPack(IZ80FamilyRamAllocator ram, int stagingBytes, bool enableCollisionMemo)
    {
        WorldPackValidation = ram.Reserve(fields => new WorldPackValidationBlock(fields), Z80FamilyRamClass.HighRam);
        WorldPackState = ram.Reserve(fields => new WorldPackStateBlock(fields));
        CollisionQuery = ram.Reserve(fields => new CollisionQueryBlock(fields));
        var staging = ram.Allocate(
            "world_pack_staging",
            stagingBytes,
            alignment: 1,
            memoryClass: Z80FamilyRamClass.WorkRam);
        WorldPackStaging = new RuntimeRamRange("WorldPack staging", staging.Start, staging.Length);
        if (enableCollisionMemo)
        {
            var memo = ram.Allocate(
                "collision_memo",
                GameBoyWorldPackRuntimeLayout.CollisionMemoBytes,
                alignment: 1,
                memoryClass: Z80FamilyRamClass.WorkRam);
            CollisionMemo = new RuntimeRamRange("collision memo state", memo.Start, memo.Length);
        }
    }

    internal void ReserveWorldActivation(IZ80FamilyRamAllocator ram) =>
        WorldActivation = ram.Reserve(fields => new WorldActivationBlock(fields));

    internal void ReserveCamera(IZ80FamilyRamAllocator ram, bool needsRowWords, bool needsColumnRows)
    {
        Camera = ram.Reserve(fields => new CameraBlock(fields), Z80FamilyRamClass.HighRam);
        CameraStreaming = ram.Reserve(fields => new CameraStreamingBlock(fields), Z80FamilyRamClass.HighRam);
        if (needsRowWords)
        {
            CameraRowWords = ram.Reserve(fields => new CameraRowWordsBlock(fields), Z80FamilyRamClass.HighRam);
        }

        if (needsColumnRows)
        {
            CameraColumnRows = ram.Reserve(fields => new CameraColumnRowsBlock(fields), Z80FamilyRamClass.HighRam);
        }

        ExtendedCameraStreaming = ram.Reserve(fields => new ExtendedCameraStreamingBlock(fields));
    }

    internal void ReserveAudio(IZ80FamilyRamAllocator ram) =>
        Audio = ram.Reserve(fields => new AudioBlock(fields));

    internal void ReservePackedCamera(IZ80FamilyRamAllocator ram, bool bands) =>
        PackedCamera = ram.Reserve(fields => new PackedCameraBlock(fields, bands));

    /// <summary>The state of the bands of a program's scenes, of which one scene has <paramref name="bands"/> at most.</summary>
    internal void ReserveBands(IZ80FamilyRamAllocator ram, int bands, int cells)
    {
        Bands = ram.Reserve(fields => new BandsBlock(fields, bands, cells));
        BandRows = ram.Reserve(fields => new BandRowsBlock(fields));
    }

    internal void ReserveUnpackedStagedEdges(IZ80FamilyRamAllocator ram) =>
        UnpackedStagedEdges = ram.Reserve(fields => new UnpackedStagedEdgesBlock(fields));

    internal void ReserveTileChanges(IZ80FamilyRamAllocator ram, bool changesTiles, bool setsTiles, bool streamsRows)
    {
        if (!changesTiles)
        {
            return;
        }

        Collectibles = ram.Reserve(fields => new CollectiblesBlock(fields));
        CollectibleEdgeLists = ram.Reserve(fields => new CollectibleEdgeListsBlock(fields));
        if (streamsRows)
        {
            CollectibleRows = ram.Reserve(fields => new CollectibleRowsBlock(fields));
        }

        TileChanges = ram.Reserve(fields => new TileChangesBlock(fields));
    }

    internal void ReserveWorldBox(IZ80FamilyRamAllocator ram) =>
        WorldBox = ram.Reserve(fields => new WorldBoxBlock(fields), Z80FamilyRamClass.HighRam);

    internal void ReserveTileFlagsScratch(IZ80FamilyRamAllocator ram)
    {
        if (CameraStreaming is not null || TileFlagsScratch is not null)
        {
            return;
        }

        TileFlagsScratch = ram.Reserve(fields => new TileFlagsScratchBlock(fields));
    }

    internal void ReserveTileTouchScratch(IZ80FamilyRamAllocator ram)
    {
        if (TileChanges is not null || TileTouchScratch is not null)
        {
            return;
        }

        TileTouchScratch = ram.Reserve(fields => new TileTouchScratchBlock(fields));
    }

    internal void ReserveTextCells(IZ80FamilyRamAllocator ram, int keptCellCount) =>
        TextCells = Z80FamilyTextCellsBlock.Reserve(ram, keptCellCount);

    /// <summary>
    /// The state of the page that covers the scene (<see cref="Portable2DGameBoyScenePage"/>), for a program that calls the
    /// operation: its blanking where the run-time prints land on it, its line where it shows over a band of rows.
    /// </summary>
    internal void ReserveScenePage(IZ80FamilyRamAllocator ram, bool erases, bool band, bool published) =>
        ScenePage = ram.Reserve(fields => new ScenePageBlock(fields, erases, band, published));

    /// <summary>
    /// The sprites' RAM (#4908): the table's state, the draw's and the passes' marks and entries for a program that draws
    /// sprites, the double buffers' state for its paged assets, and the recolored object palette's state for a program
    /// whose draws ask for Flash or Glow.
    /// </summary>
    internal void ReserveSprites(IZ80FamilyRamAllocator ram, bool draws, int pagedSlots, bool recolorsPalette)
    {
        if (draws)
        {
            SpriteTable = ram.Reserve(fields => new SpriteTableBlock(fields), Z80FamilyRamClass.HighRam);
            SpriteDraw = ram.Reserve(fields => new SpriteDrawBlock(fields), Z80FamilyRamClass.HighRam);
            SpritePasses = ram.Reserve(fields => new SpritePassesBlock(fields));
        }

        if (pagedSlots > 0)
        {
            PagedSprites = ram.Reserve(fields => new PagedSpritesBlock(fields, pagedSlots));
        }

        if (recolorsPalette)
        {
            SpriteEffect = ram.Reserve(fields => new SpriteEffectBlock(fields), Z80FamilyRamClass.HighRam);
        }
    }

    /// <summary>
    /// Contiguous camera, streaming, packed-world, and collision-cache blocks zeroed on scene activation. No memo of
    /// collision reads: only a pack of 2x2 metatiles keeps one, and activated scenes share a pack of single cells.
    /// </summary>
    internal IEnumerable<RamBlock> WorldActivationResetBlocks() =>
        new RamBlock?[] { Camera, CameraStreaming, ExtendedCameraStreaming, PackedCamera, CollisionQuery, WorldPackState }.OfType<RamBlock>();

    internal sealed class CameraBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "camera";

        internal RamField XLow { get; } = ram.Field(1, "camera");
        internal RamField XHigh { get; } = ram.Field(1, "camera");
        internal RamField FineX { get; } = ram.Field(1, "camera");
        internal RamField ScreenLeftColumn { get; } = ram.Field(1, "camera");
        internal RamField RightBackgroundColumn { get; } = ram.Field(1, "camera");
        internal RamField LeftBackgroundColumn { get; } = ram.Field(1, "camera");
        internal RamField RightSourceColumn { get; } = ram.Field(1, "camera");
        internal RamField LeftSourceColumn { get; } = ram.Field(1, "camera");
        internal RamField YLow { get; } = ram.Field(1, "camera");
        internal RamField YHigh { get; } = ram.Field(1, "camera");
        internal RamField FineY { get; } = ram.Field(1, "camera");
        internal RamField TopBackgroundRow { get; } = ram.Field(1, "camera");
        internal RamField BottomBackgroundRow { get; } = ram.Field(1, "camera");
        internal RamField TopSourceRow { get; } = ram.Field(1, "camera");
        internal RamField BottomSourceRow { get; } = ram.Field(1, "camera");
    }

    // A streamed column's rows, and the entry of the unrolled copy that writes them (Portable2DGameBoyCamera.ColumnRows).
    internal sealed class CameraColumnRowsBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "camera_column_rows";

        internal RamField Rows { get; } = ram.Field(1, "camera");
        internal RamField CopyEntry { get; } = ram.Field(2, "camera");
    }

    internal sealed class CameraStreamingBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "camera_streaming";

        internal RamField PendingStreamKind { get; } = ram.Field(1, "camera");
        internal RamField PendingStreamTarget { get; } = ram.Field(1, "camera");
        internal RamField PendingStreamSource { get; } = ram.Field(1, "camera");
        internal RamField PendingStreamRowDataLow { get; } = ram.Field(1, "camera");
        internal RamField PendingStreamRowDataHigh { get; } = ram.Field(1, "camera");
        internal RamField PendingDiagonalColumnKind { get; } = ram.Field(1, "camera");
        internal RamField PendingDiagonalColumnTarget { get; } = ram.Field(1, "camera");
        internal RamField PendingDiagonalColumnSource { get; } = ram.Field(1, "camera");
        internal RamField PendingDiagonalRowKind { get; } = ram.Field(1, "camera");
        internal RamField PendingDiagonalRowTarget { get; } = ram.Field(1, "camera");
        internal RamField PendingDiagonalRowSource { get; } = ram.Field(1, "camera");
        internal RamField ScreenTileFlagsColumn { get; } = ram.Field(1, "camera");
        internal RamField ScreenTileFlagsColumnHigh { get; } = ram.Field(1, "camera");
        internal RamField PendingDiagonalNextStreamKind { get; } = ram.Field(1, "camera");
        internal RamField StreamSourceRowScratch { get; } = ram.Field(1, "camera");
        internal RamField StreamBackgroundRowScratch { get; } = ram.Field(1, "camera");
        internal RamField StreamSourceColumnScratch { get; } = ram.Field(1, "camera");
        internal RamField StreamTargetColumnScratch { get; } = ram.Field(1, "camera");
        internal RamField StreamColumnsRemaining { get; } = ram.Field(1, "camera");
        internal RamField SetPositionTarget { get; } = ram.Field(1, "camera");
        internal RamField SetPositionStepsRemaining { get; } = ram.Field(1, "camera");
    }

    internal sealed class CameraRowWordsBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "camera_row_words";

        internal RamField TopSourceRowHigh { get; } = ram.Field(1, "camera");
        internal RamField BottomSourceRowHigh { get; } = ram.Field(1, "camera");
        internal RamField ColumnSpanSourceRow { get; } = ram.Field(1, "camera");
        internal RamField ColumnSpanTilemapRow { get; } = ram.Field(1, "camera");
    }

    internal sealed class ExtendedCameraStreamingBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "camera_extended_streaming";

        internal RamField PendingStreamCount { get; } = ram.Field(1, "camera");
        internal RamField PendingStreamSecondTarget { get; } = ram.Field(1, "camera");
        internal RamField PendingStreamSecondSource { get; } = ram.Field(1, "camera");
        internal RamField PendingDiagonalColumnCount { get; } = ram.Field(1, "camera");
        internal RamField PendingDiagonalColumnSecondTarget { get; } = ram.Field(1, "camera");
        internal RamField PendingDiagonalColumnSecondSource { get; } = ram.Field(1, "camera");
        internal RamField PendingDiagonalRowCount { get; } = ram.Field(1, "camera");
        internal RamField PendingDiagonalRowSecondTarget { get; } = ram.Field(1, "camera");
        internal RamField PendingDiagonalRowSecondSource { get; } = ram.Field(1, "camera");
        internal RamField ScreenLeftColumnHigh { get; } = ram.Field(1, "camera");
        internal RamField RightSourceColumnHigh { get; } = ram.Field(1, "camera");
        internal RamField LeftSourceColumnHigh { get; } = ram.Field(1, "camera");
        internal RamField PendingStreamSourceHigh { get; } = ram.Field(1, "camera");
        internal RamField PendingStreamSecondSourceHigh { get; } = ram.Field(1, "camera");
        internal RamField PendingDiagonalColumnSourceHigh { get; } = ram.Field(1, "camera");
        internal RamField PendingDiagonalColumnSecondSourceHigh { get; } = ram.Field(1, "camera");
        internal RamField SetPositionTargetHigh { get; } = ram.Field(1, "camera");
        internal RamField StreamLogicalSourceColumnLow { get; } = ram.Field(1, "camera");
        internal RamField StreamLogicalSourceColumnHigh { get; } = ram.Field(1, "camera");
    }

    internal sealed class UnpackedStagedEdgesBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "camera_staged_edges";

        private const int SlotMetadataBytes = GameBoyPackedCameraRuntime.SlotMetadataBytes;
        private const int SlotCount = 2;
        private const int PayloadBytes = 32;

        private RamField Metadata { get; } = ram.Field(SlotCount * SlotMetadataBytes);

        private RamField Payloads { get; } = ram.Field(SlotCount * PayloadBytes);

        internal ushort SlotMetadata(int slot) => checked((ushort)(Metadata + (slot * SlotMetadataBytes)));

        internal ushort Payload(int slot) => checked((ushort)(Payloads + (slot * PayloadBytes)));
    }

    internal sealed class PackedCameraBlock(RamBlockFields ram, bool bands) : RamBlock(ram), IRamBlock
    {
        public static string Name => "packed_camera";

        internal const int VisualCacheSlotCount = 6;

        internal RamField VisibleCameraXLow { get; } = ram.Field(1, "packed camera");
        internal RamField VisibleCameraXHigh { get; } = ram.Field(1, "packed camera");
        internal RamField VisibleCameraYLow { get; } = ram.Field(1, "packed camera");
        internal RamField VisibleCameraYHigh { get; } = ram.Field(1, "packed camera");
        internal RamField IteratorLow { get; } = ram.Field(1);
        internal RamField IteratorHigh { get; } = ram.Field(1);
        internal RamField PreparedSlot { get; } = ram.Field(1);
        internal RamField CommitTarget { get; } = ram.Field(1);
        internal RamField CommitTargetStart { get; } = ram.Field(1);
        internal RamField CommitWorldEdgeLow { get; } = ram.Field(1);
        internal RamField PendingDiagonalColumnDirection { get; } = ram.Field(1);
        internal RamField PendingDiagonalColumnSecondDirection { get; } = ram.Field(1);
        internal RamField PendingDiagonalColumnSlot { get; } = ram.Field(1);
        internal RamField PendingDiagonalColumnSecondSlot { get; } = ram.Field(1);
        internal RamField PendingDiagonalRowDirection { get; } = ram.Field(1);
        internal RamField PendingDiagonalRowSecondDirection { get; } = ram.Field(1);
        internal RamField PendingDiagonalRowSlot { get; } = ram.Field(1);
        internal RamField PendingDiagonalRowSecondSlot { get; } = ram.Field(1);
        internal RamField CommitWorldEdgeHigh { get; } = ram.Field(1);
        internal RamField CommitDirection { get; } = ram.Field(1);
        internal RamField CommitAxis { get; } = ram.Field(1);
        internal RamField SelectedSlot { get; } = ram.Field(1, "packed camera");
        internal RamField Slot0 { get; } = ram.Field(GameBoyPackedCameraRuntime.SlotMetadataBytes, "packed camera");
        internal RamField Slot1 { get; } = ram.Field(GameBoyPackedCameraRuntime.SlotMetadataBytes, "packed camera");

        /// <summary>The slot of the bands' columns, which hold it only while their cells are listed.</summary>
        internal RamField BandSlot { get; } = ram.Field(GameBoyPackedCameraRuntime.SlotMetadataBytes, "packed camera", used: bands);
        internal RamField DestinationLow { get; } = ram.Field(1);
        internal RamField DestinationHigh { get; } = ram.Field(1);
        internal RamField PayloadRemaining { get; } = ram.Field(1);
        internal RamField TileScratch { get; } = ram.Field(1);
        internal RamField VisualCacheValid { get; } = ram.Field(1, "packed camera");
        internal RamField VisualCacheChunkLow { get; } = ram.Field(1);
        internal RamField VisualCacheChunkHigh { get; } = ram.Field(1);
        internal RamField PendingVisualChunkLow { get; } = ram.Field(1);
        internal RamField PendingVisualChunkHigh { get; } = ram.Field(1);
        internal RamField VisualSelectedSlot { get; } = ram.Field(1);
        internal RamField VisualCache1Valid { get; } = ram.Field(1);
        internal RamField VisualCache1ChunkLow { get; } = ram.Field(1);
        internal RamField VisualCache1ChunkHigh { get; } = ram.Field(1);
        internal RamField VisualReplacementNext { get; } = ram.Field(1);
        internal RamField WaitAudioEnabled { get; } = ram.Field(1, "packed camera");
        internal RamField WaitAudioTicked { get; } = ram.Field(1, "packed camera");
        internal RamField CurrentLy { get; } = ram.Field(1);
        internal RamField LastObservedLy { get; } = ram.Field(1);
        internal RamField LastObservedLyValid { get; } = ram.Field(1);
        internal RamField AudioTickCount { get; } = ram.Field(1, "packed camera");
        internal RamField EdgePreparationBankSession { get; } = ram.Field(1, "packed camera");
        internal RamField EdgeSubcellX { get; } = ram.Field(1);
        internal RamField EdgeSubcellY { get; } = ram.Field(1);
        internal RamField EdgeLocalX { get; } = ram.Field(1);
        internal RamField EdgeLocalY { get; } = ram.Field(1);
        internal RamField EdgeValidWidth { get; } = ram.Field(1);
        internal RamField EdgeValidHeight { get; } = ram.Field(1);
        internal RamField EdgeReuseReady { get; } = ram.Field(1);
        internal RamField EdgeVisualSlot { get; } = ram.Field(1);
        internal RamField EdgeCellIndex { get; } = ram.Field(1);
        internal RamField EdgeSameMetatile { get; } = ram.Field(1);
        internal RamField EdgeExpansionAddressLow { get; } = ram.Field(1);
        internal RamField EdgeExpansionAddressHigh { get; } = ram.Field(1);
        internal RamField EdgeExpansionBank { get; } = ram.Field(1);
        internal RamField DiagonalTargetXLow { get; } = ram.Field(1);
        internal RamField DiagonalTargetXHigh { get; } = ram.Field(1);
        internal RamField DiagonalTargetYLow { get; } = ram.Field(1);
        internal RamField DiagonalTargetYHigh { get; } = ram.Field(1);
        internal RamField DiagonalColumnPrefetchLatch { get; } = ram.Field(1, "packed camera");
        internal RamField DiagonalVerticalMotionCountdown { get; } = ram.Field(1);
        internal RamField DiagonalRowPrefetchLatch { get; } = ram.Field(1, "packed camera");
        internal RamField VisualCache2Valid { get; } = ram.Field(1);
        internal RamField VisualCache2ChunkLow { get; } = ram.Field(1);
        internal RamField VisualCache2ChunkHigh { get; } = ram.Field(1);
        internal RamField VisualCache3Valid { get; } = ram.Field(1);
        internal RamField VisualCache3ChunkLow { get; } = ram.Field(1);
        internal RamField VisualCache3ChunkHigh { get; } = ram.Field(1);
        internal RamField VisualCache4Valid { get; } = ram.Field(1);
        internal RamField VisualCache4ChunkLow { get; } = ram.Field(1);
        internal RamField VisualCache4ChunkHigh { get; } = ram.Field(1);
        internal RamField VisualCache5Valid { get; } = ram.Field(1);
        internal RamField VisualCache5ChunkLow { get; } = ram.Field(1);
        internal RamField VisualCache5ChunkHigh { get; } = ram.Field(1);
        internal RamField VisualCache0Age { get; } = ram.Field(1);
        internal RamField VisualCache1Age { get; } = ram.Field(1);
        internal RamField VisualCache2Age { get; } = ram.Field(1);
        internal RamField VisualCache3Age { get; } = ram.Field(1);
        internal RamField VisualCache4Age { get; } = ram.Field(1);
        internal RamField VisualCache5Age { get; } = ram.Field(1);
        internal RamField VisualPendingRowGroupLow { get; } = ram.Field(1);
        internal RamField VisualPendingRowGroupHigh { get; } = ram.Field(1);
        internal RamField VisualPendingColumnGroupLow { get; } = ram.Field(1);
        internal RamField VisualPendingColumnGroupHigh { get; } = ram.Field(1);
        internal RamField VisualLastColumnGroupValid { get; } = ram.Field(1);
        internal RamField VisualLastColumnGroupLow { get; } = ram.Field(1);
        internal RamField VisualLastColumnGroupHigh { get; } = ram.Field(1);
        internal RamField VisualLastRowGroupValid { get; } = ram.Field(1);
        internal RamField VisualLastRowGroupLow { get; } = ram.Field(1);
        internal RamField VisualLastRowGroupHigh { get; } = ram.Field(1);
        internal RamField VisualCacheRowGroupLowStart { get; } = ram.Field(VisualCacheSlotCount);
        internal RamField VisualCacheRowGroupHighStart { get; } = ram.Field(VisualCacheSlotCount);
        internal RamField VisualCacheColumnGroupLowStart { get; } = ram.Field(VisualCacheSlotCount);
        internal RamField VisualCacheColumnGroupHighStart { get; } = ram.Field(VisualCacheSlotCount);
        internal RamField DiagonalColumnPrefetchRow { get; } = ram.Field(1);
        internal RamField DiagonalColumnPrefetchRowHigh { get; } = ram.Field(1);
    }

    /// <summary>
    /// The bands' state (<see cref="Portable2DZ80FamilyBands"/>): the camera's X they were placed for and the scratch of
    /// placing them; the band whose columns are being staged; where the staged column's tiles are and its column of the
    /// tile map; the LCDC of the picture's entries, and the last line under which one may start; for the scene and each
    /// band, its position and the column the tile map holds it from, both words; and the cells the commit writes, how
    /// many, how many of them a second column of a band takes, where the next goes, each a tile map address and a tile.
    /// </summary>
    internal sealed class BandsBlock(RamBlockFields ram, int bands, int cells) : RamBlock(ram), IRamBlock
    {
        internal const int CellBytes = 3;

        public static string Name => "camera_bands";

        internal RamField PlacedX { get; } = ram.Field(2, "camera bands");

        internal RamField Placing { get; } = ram.Field(LayerMotion.ScratchBytes, "camera bands");

        internal RamField Band { get; } = ram.Field(1, "camera bands");

        internal RamField Payload { get; } = ram.Field(2, "camera bands");

        internal RamField Place { get; } = ram.Field(1, "camera bands");

        internal RamField Lcdc { get; } = ram.Field(1, "camera bands");

        internal RamField LastLine { get; } = ram.Field(1, "camera bands");

        internal RamField Movers { get; } = ram.Field(Portable2DZ80FamilyBands.MoverBytes * (bands + 1), "camera bands");

        internal RamField Count { get; } = ram.Field(1, "camera bands");

        internal RamField Listed { get; } = ram.Field(1, "camera bands");

        internal RamField Extra { get; } = ram.Field(1, "camera bands");

        internal RamField NextCell { get; } = ram.Field(2, "camera bands");

        internal RamField Cells { get; } = ram.Field(CellBytes * cells, "camera bands");

        internal Portable2DZ80FamilyBandState State(ushort rowMovers) => new(PlacedX, Placing, Band, Movers, Count, NextCell, rowMovers);
    }

    /// <summary>Who moves each row of the tile map, 0 for the scene, within one page.</summary>
    internal sealed class BandRowsBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        private const int Rows = 32;

        public static string Name => "camera_band_rows";

        public static int Alignment => Rows;

        internal RamField Movers { get; } = ram.Field(Rows, "camera band rows");
    }

    internal sealed class WorldPackValidationBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "world_pack_validation";

        internal RamField ValidationState { get; } = ram.Field(1, "WorldPack");
    }

    internal sealed class WorldPackStateBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "world_pack_state";

        internal RamField ScratchPacketCount { get; } = ram.Field(1, "WorldPack");
        internal RamField ScratchXLow { get; } = ram.Field(1);
        internal RamField ScratchXHigh { get; } = ram.Field(1);
        internal RamField ScratchYLow { get; } = ram.Field(1);
        internal RamField ScratchYHigh { get; } = ram.Field(1);
        internal RamField ScratchCellIndex { get; } = ram.Field(1);
        internal RamField ScratchStoredRemaining { get; } = ram.Field(1);
        internal RamField ScratchSourceBank { get; } = ram.Field(1);
        internal RamField ScratchReadByte { get; } = ram.Field(1);
        internal RamField ScratchSubcellIndex { get; } = ram.Field(1);
        internal RamField ScratchSubcellIndexHigh { get; } = ram.Field(1);
        internal RamField Cache0Valid { get; } = ram.Field(1, "collision");
        internal RamField Cache0ChunkLow { get; } = ram.Field(1);
        internal RamField Cache0ChunkHigh { get; } = ram.Field(1);
        internal RamField Cache1Valid { get; } = ram.Field(1, "collision");
        internal RamField Cache1ChunkLow { get; } = ram.Field(1);
        internal RamField Cache1ChunkHigh { get; } = ram.Field(1);
        internal RamField ReplacementNext { get; } = ram.Field(1);
        internal RamField DecodeCountLow { get; } = ram.Field(1, "collision");
        internal RamField DecodeCountHigh { get; } = ram.Field(1, "collision");
        internal RamField CellValid { get; } = ram.Field(1, "collision");
        internal RamField CellXLow { get; } = ram.Field(1);
        internal RamField CellXHigh { get; } = ram.Field(1);
        internal RamField CellYLow { get; } = ram.Field(1);
        internal RamField CellYHigh { get; } = ram.Field(1);
        internal RamField CellResult { get; } = ram.Field(1, "collision");
        internal RamField PendingChunkLow { get; } = ram.Field(1);
        internal RamField PendingChunkHigh { get; } = ram.Field(1);
        internal RamField MemoHitCount { get; } = ram.Field(1, "collision");
    }

    internal sealed class CollisionQueryBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "collision_query";

        internal RamField QueryXLow { get; } = ram.Field(1, "collision");
        internal RamField QueryXHigh { get; } = ram.Field(1, "collision");
        internal RamField QueryYLow { get; } = ram.Field(1, "collision");
        internal RamField QueryYHigh { get; } = ram.Field(1, "collision");
        internal RamField SelectedSlot { get; } = ram.Field(1, "collision");
    }

    /// <summary>
    /// The audio driver's state: the music's and the effect's flags, ticks, data and cursor pointers and, when streams
    /// sit in switchable banks, their banks; then the music's last write to each channel register and wave RAM byte, which
    /// an effect's end writes back. The block starts a page, so a shadow byte's low address is its register's offset from
    /// $FF00 (NR10 at page:$10, wave RAM at page:$30): a shadowed write is LD E,C; LD (DE),A with D = the page.
    /// </summary>
    internal sealed class AudioBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "audio";

        public static int Alignment => 256;

        internal RamField MusicActive { get; } = ram.Field(1, Name);
        internal RamField MusicTick { get; } = ram.Field(1, Name);
        internal RamField MusicDataPointerLow { get; } = ram.Field(1, Name);
        internal RamField MusicDataPointerHigh { get; } = ram.Field(1, Name);
        internal RamField MusicCurrentPointerLow { get; } = ram.Field(1, Name);
        internal RamField MusicCurrentPointerHigh { get; } = ram.Field(1, Name);
        internal RamField MusicDataBank { get; } = ram.Field(1, Name);
        internal RamField MusicCurrentBank { get; } = ram.Field(1, Name);
        internal RamField SfxActive { get; } = ram.Field(1, Name);
        internal RamField SfxTick { get; } = ram.Field(1, Name);
        internal RamField SfxDataPointerLow { get; } = ram.Field(1, Name);
        internal RamField SfxDataPointerHigh { get; } = ram.Field(1, Name);
        internal RamField SfxCurrentPointerLow { get; } = ram.Field(1, Name);
        internal RamField SfxCurrentPointerHigh { get; } = ram.Field(1, Name);
        internal RamField SfxDataBank { get; } = ram.Field(1, Name);
        internal RamField SfxCurrentBank { get; } = ram.Field(1, Name);

        /// <summary>NR10-NR3F's shadow, at page:$10.</summary>
        internal RamField ChannelShadow { get; } = ram.Field(0x30, Name);

        internal byte ShadowPage => (byte)(ChannelShadow >> 8);

        /// <summary>The wave RAM's shadow, at page:$30.</summary>
        internal ushort WaveRamShadow => checked((ushort)(ChannelShadow + 0x20));
    }

    internal sealed class WorldActivationBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "world_activation";

        internal RamField ActiveWorld { get; } = ram.Field(1, "world activation");
        internal RamField PendingWorld { get; } = ram.Field(1, "world activation");
        internal RamField OriginTileXLow { get; } = ram.Field(1, "world activation");
        internal RamField OriginTileXHigh { get; } = ram.Field(1, "world activation");
        internal RamField WidthLow { get; } = ram.Field(1, "world activation");
        internal RamField WidthHigh { get; } = ram.Field(1, "world activation");
        internal RamField HeightLow { get; } = ram.Field(1, "world activation");
        internal RamField HeightHigh { get; } = ram.Field(1, "world activation");
        internal RamField StreamY { get; } = ram.Field(1, "world activation");
        internal RamField SavedLcdc { get; } = ram.Field(1, "world activation");
        internal RamField SavedRomBank { get; } = ram.Field(1, "world activation");
        internal RamField OriginPixelXLow { get; } = ram.Field(1, "world activation");
        internal RamField OriginPixelXHigh { get; } = ram.Field(1, "world activation");
        internal RamField PaletteProvenance { get; } = ram.Field(1, "world activation");
        internal RamField TilesetProvenance { get; } = ram.Field(1, "world activation");
        internal RamField HoldsDisplay { get; } = ram.Field(1, "world activation");
        internal RamField SavedSoundPanning { get; } = ram.Field(1, "world activation");
        internal RamField StartColumn { get; } = ram.Field(1, "world activation");
        internal RamField StartRow { get; } = ram.Field(1, "world activation");
        internal RamField RepeatsHorizontally { get; } = ram.Field(1, "world activation");
    }

    internal sealed class CollectiblesBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "collectibles";

        public static int Alignment => 128;

        internal const int BitBytes = 32;
        internal const int QueueEntryBytes = 4;
        internal const int QueueCapacity = 8;
        internal const int CollectedTilesPerColumn = 16;
        internal const int MaximumColumnPayloadTiles = 21;
        internal const int EdgeListEntries = CollectedTilesPerColumn + MaximumColumnPayloadTiles;
        internal const int EdgeListEntryBytes = 3;
        internal const int EdgeListHeaderBytes = Z80FamilyColumnLists.HeaderBytes;
        internal const int EdgeListBytes = EdgeListHeaderBytes + (EdgeListEntries * EdgeListEntryBytes);
        internal const int FreeEdgeList = 0xFF;

        internal RamField Bits { get; } = ram.Field(BitBytes, "collectibles");
        internal RamField QueueCount { get; } = ram.Field(1, "collectibles");
        internal RamField XLow { get; } = ram.Field(1);
        internal RamField XHigh { get; } = ram.Field(1);
        internal RamField YLow { get; } = ram.Field(1);
        internal RamField YHigh { get; } = ram.Field(1);
        internal RamField ColumnLow { get; } = ram.Field(1);
        internal RamField ColumnHigh { get; } = ram.Field(1);
        internal RamField Row { get; } = ram.Field(1);
        internal RamField KindBits { get; } = ram.Field(1);
        internal RamField Count { get; } = ram.Field(1);
        internal RamField Index { get; } = ram.Field(1);
        internal RamField End { get; } = ram.Field(1);
        internal RamField TargetColumn { get; } = ram.Field(1);
        internal RamField SourceLow { get; } = ram.Field(1);
        internal RamField SourceHigh { get; } = ram.Field(1);
        internal RamField Tile { get; } = ram.Field(1);
        internal RamField Scratch { get; } = ram.Field(1);
        internal RamField Mode { get; } = ram.Field(1, "collectibles");
        internal RamField StreamRows { get; } = ram.Field(1);
        internal RamField MapWidthLow { get; } = ram.Field(1);
        internal RamField MapWidthHigh { get; } = ram.Field(1, "collectibles");
        internal RamField EdgeListLow { get; } = ram.Field(1);
        internal RamField EdgeListHigh { get; } = ram.Field(1);
        internal RamField Queue { get; } = ram.Field(QueueCapacity * QueueEntryBytes, "collectibles");
    }

    internal sealed class CollectibleEdgeListsBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "collectible_edge_lists";

        internal RamField EdgeList0 { get; } = ram.Field(CollectiblesBlock.EdgeListBytes, "collectibles");
        internal RamField EdgeList1 { get; } = ram.Field(CollectiblesBlock.EdgeListBytes, "collectibles");
    }

    internal sealed class CollectibleRowsBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "collectible_rows";

        public static int Alignment => 64;

        internal const int QueueEntryBytes = 5;
        internal const int RowListEntries = 32;
        internal const int RowListHeaderBytes = Z80FamilyRowLists.HeaderBytes;
        internal const int RowListBytes = RowListHeaderBytes + (RowListEntries * CollectiblesBlock.EdgeListEntryBytes);

        internal RamField SpanLow { get; } = ram.Field(1, "collectible rows");
        internal RamField SpanHigh { get; } = ram.Field(1);
        internal RamField SpanTarget { get; } = ram.Field(1);
        internal RamField SpanLength { get; } = ram.Field(1);
        internal RamField TargetRow { get; } = ram.Field(1);
        internal RamField SourceRow { get; } = ram.Field(1);
        internal RamField ListLow { get; } = ram.Field(1);
        internal RamField ListHigh { get; } = ram.Field(1);
        internal RamField Relative { get; } = ram.Field(1);
        internal RamField Joined { get; } = ram.Field(1);
        internal RamField LocalColumn { get; } = ram.Field(1);
        internal RamField Capacity { get; } = ram.Field(1);
        internal RamField CountLow { get; } = ram.Field(1);
        internal RamField CountHigh { get; } = ram.Field(1);
        internal RamField AddressLow { get; } = ram.Field(1);
        internal RamField AddressHigh { get; } = ram.Field(1);
        internal RamField TilesLow { get; } = ram.Field(1);
        internal RamField TilesHigh { get; } = ram.Field(1);
        internal RamField SubRow { get; } = ram.Field(1);
        internal RamField LocalColumnHigh { get; } = ram.Field(1);
        internal RamField Queue { get; } = ram.Field(CollectiblesBlock.QueueCapacity * QueueEntryBytes, "collectible rows");
        internal RamField RowList0 { get; } = ram.Field(RowListBytes, "collectible rows");
        internal RamField RowList1 { get; } = ram.Field(RowListBytes, "collectible rows");
    }

    internal sealed class TileChangesBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "tile_changes";

        public static int Alignment => 128;

        internal RamField Count { get; } = ram.Field(1, "tile changes");
        internal RamField Entries { get; } = ram.Field(WorldTileChanges.Capacity * WorldTileChanges.EntryBytes, "tile changes");
        internal RamField Tile { get; } = ram.Field(1);
        internal RamField Column { get; } = ram.Field(1);
        internal RamField Row { get; } = ram.Field(1);
        internal RamField Mask { get; } = ram.Field(1);
        internal RamField TilesLow { get; } = ram.Field(1);
        internal RamField TilesHigh { get; } = ram.Field(1);
        internal RamField SubColumn { get; } = ram.Field(1);
        internal RamField CellRow { get; } = ram.Field(1);
        internal RamField Left { get; } = ram.Field(1);
        internal RamField XLow { get; } = ram.Field(2);
        internal RamField YLow { get; } = ram.Field(2);
    }

    internal sealed class WorldBoxBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "world_box";

        internal RamField Columns { get; } = ram.Field(1, "world box");
        internal RamField RowEnd { get; } = ram.Field(1);
        internal RamField FirstColumnLow { get; } = ram.Field(1);
        internal RamField FirstColumnHigh { get; } = ram.Field(1);
        internal RamField Row { get; } = ram.Field(1);
        internal RamField Found { get; } = ram.Field(1, "world box");
        internal RamField RowBase { get; } = ram.Field(1);
        internal RamField RangeCount { get; } = ram.Field(1);
        internal RamField RangeBefore { get; } = ram.Field(1);
        internal RamField Flags { get; } = ram.Field(1);
        internal RamField MarksRows { get; } = ram.Field(1);
    }

    /// <summary>The state of the page that covers the scene (<see cref="Portable2DGameBoyScenePage"/>, #3705).</summary>
    internal sealed class ScenePageBlock(RamBlockFields ram, bool erases, bool band, bool published) : RamBlock(ram), IRamBlock
    {
        public static string Name => "scene_page";

        /// <summary>The state the program last set: bit 0 while the run-time prints land on the page, bit 1 while the display is to show it, bit 2 while it covers the HUD's rows too.</summary>
        internal RamField State { get; } = ram.Field(1, "scene page");

        /// <summary>Two bytes: where, in the table of the kept cells' places, the page's blanking has got to (0 in the high byte when none is under way).</summary>
        internal RamField Erase { get; } = ram.Field(2, "scene page", used: erases);

        /// <summary>The last scanline above the page's first row, $FF for a page over the whole screen.</summary>
        internal RamField Line { get; } = ram.Field(1, "scene page", used: band);

        /// <summary>What the last picture written shows of the page: 0 for nothing, 1 for a band, 2 for the whole of it.</summary>
        internal RamField Shown { get; } = ram.Field(1, "scene page", used: published);
    }

    // The column of a flag read in a program with no camera, whose read of its one scene needs no high byte; the
    // camera's block holds both bytes in the others, which any program that activates scenes is.
    internal sealed class TileFlagsScratchBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "tile_flags_scratch";

        internal RamField Column { get; } = ram.Field(1);
    }

    // The pixel a read of kinds asks for and the cell it locates, in a program that changes no tile, whose reads need
    // no more; TileChangesBlock and CollectiblesBlock hold them in the others.
    internal sealed class TileTouchScratchBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "tile_touch_scratch";

        internal RamField XLow { get; } = ram.Field(2);
        internal RamField YLow { get; } = ram.Field(2);
        internal RamField LocatedColumnLow { get; } = ram.Field(2);
        internal RamField LocatedRow { get; } = ram.Field(1);
    }

    // The next entry of the OAM shadow a draw's pass takes, the mark of the sprites' period and the cursor at the last
    // publication (#4516, Z80FamilySpriteTable): every draw reads the first two.
    internal sealed class SpriteTableBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "sprite_table";

        internal RamField Cursor { get; } = ram.Field(1, "sprites");
        internal RamField Mark { get; } = ram.Field(1, "sprites");
        internal RamField PublishedEnd { get; } = ram.Field(1, "sprites");
    }

    // The draw being written (#1725): its position as words, the OAM X of the piece being stored and the palette bit of
    // its attributes.
    internal sealed class SpriteDrawBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "sprite_draw";

        internal RamField DrawXLow { get; } = ram.Field(2, "sprites");
        internal RamField DrawYLow { get; } = ram.Field(2, "sprites");
        internal RamField DrawPieceX { get; } = ram.Field(1, "sprites");
        internal RamField DrawPalette { get; } = ram.Field(1, "sprites");
    }

    // For each hardware sprite that starts a draw's pass, the mark of the period in which the pass last took entries of
    // the shadow, and the first entry it took at the same place of the next page (#4516): the table's routines move from
    // one to the other with the page alone, so the marks stay within a page (the alignment) and the entries lie a page on.
    internal sealed class SpritePassesBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "sprite_passes";

        public static int Alignment => 64;

        private const int PageBytes = 0x100;

        internal RamField PassMarks { get; } = ram.Field(GameBoyLoweringMemory.Sprites.HardwareSpriteCount, "sprites");
        internal RamField BetweenTables { get; } = ram.Field(PageBytes - GameBoyLoweringMemory.Sprites.HardwareSpriteCount);
        internal RamField PassEntries { get; } = ram.Field(GameBoyLoweringMemory.Sprites.HardwareSpriteCount, "sprites");
    }

    // The double buffers of the paged sprites (#4586): eight bytes per paged instance (the frames in its two buffers and its
    // loading one, a word each whose high byte is 0 for none and one more than the frame's, the buffer it shows and one
    // spare), then the one copy cursor the vertical blank resumes.
    internal sealed class PagedSpritesBlock(RamBlockFields ram, int slots) : RamBlock(ram), IRamBlock
    {
        public static string Name => "paged_sprites";

        internal const int BytesPerSlot = 8;

        // A shared paged sheet guarantees at least two slots. Their spare bytes hold the
        // per-period claim bits and the current draw's tile offset, outside the upload cursor.
        internal ushort Claims => SlotAddress(0, 7);
        internal ushort DrawTileOffset => SlotAddress(1, 7);

        // The byte that is 0 while the asset loads no frame.
        internal const int LoadingFrameOffset = 5;
        internal const int ShownBufferBitOffset = 6;

        internal RamField Slots { get; } = ram.Field(slots * BytesPerSlot, "paged sprites");
        internal RamField CursorActive { get; } = ram.Field(1, "paged sprites");
        internal RamField CursorRemain { get; } = ram.Field(1, "paged sprites");
        internal RamField CursorBank { get; } = ram.Field(1, "paged sprites");
        internal RamField CursorSrcLow { get; } = ram.Field(1, "paged sprites");
        internal RamField CursorSrcHigh { get; } = ram.Field(1, "paged sprites");
        internal RamField CursorDestLow { get; } = ram.Field(1, "paged sprites");
        internal RamField CursorDestHigh { get; } = ram.Field(1, "paged sprites");
        internal RamField CursorArmMark { get; } = ram.Field(1, "paged sprites");

        internal ushort SlotAddress(int slotIndex, int offset = 0) =>
            checked((ushort)(Slots + (slotIndex * BytesPerSlot) + offset));
    }

    // Sprite Flash and Glow (#2403): what the object palette no draw uses asks of the next frame wait.
    internal sealed class SpriteEffectBlock(RamBlockFields ram) : RamBlock(ram), IRamBlock
    {
        public static string Name => "sprite_effect";

        internal RamField Asked { get; } = ram.Field(1, "sprite effect");
    }
}
