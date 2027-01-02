namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.NES;
using RetroSharp.NES.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Portable2D;

/// <summary>Staged column slot layout exposed to tile-change/collectible emitters.</summary>
internal sealed record NesStagedSlotLayout(
    int SlotCount,
    Func<int, ushort> SlotMetadata,
    int StateOffset,
    int AxisOffset,
    int WorldEdgeLowOffset,
    int WorldEdgeHighOffset,
    int TargetOffset,
    int PayloadLengthOffset,
    byte ResidentState,
    byte ColumnAxis,
    int AttributeStagingOffset,
    string WrappedBlockHalvesLabel,
    ushort WrappedRightColumnLow,
    ushort WrappedRightColumnHigh,
    ushort WrappedLeftColumnLow,
    ushort WrappedLeftColumnHigh);

/// <summary>Where a cell-rows walk takes its box: first column and row (signed words), columns and rows.</summary>
internal readonly record struct NesCellRowsBox(ushort ColumnLow, ushort ColumnHigh, ushort RowLow, ushort RowHigh, ushort Columns, ushort Rows);

/// <summary>How background rows are restored to the nametables.</summary>
internal enum NesBackgroundReaderKind
{
    Image,
    PlainColumns,
    Lead,
}

/// <summary>Horizontal repetition mode of the compiled map set.</summary>
internal enum NesRepetitionMode
{
    Repeat,
    ShowOnce,
    ActiveEntry,
}

internal sealed class NesCameraSetupContext
{
    internal NesCameraSetupContext(
        bool useFourScreenNametables,
        bool usePackedColumns,
        bool isPackedWorldPlaced,
        bool emitsColumnAnimationTables,
        bool usesSeparateTables,
        bool hasStraddlingVisualPlanes,
        bool hasCompiledWorlds,
        bool packsWorlds,
        bool startsAboveAWorld,
        bool keepsActiveShape,
        bool variableWidth,
        bool showsOnceVaries,
        bool smallestStillRingXVaries,
        bool startVaries,
        bool startRowVaries,
        bool topVaries,
        bool holdsDisplay,
        bool holdsBootDisplay,
        bool bootHoldsRendering,
        bool repeatsWorldVertically,
        bool collectsTiles,
        bool setsTiles,
        bool stagesPlainColumns,
        bool hasScrollSplit,
        bool keepsScroll,
        bool needsVisibleTileColumnHigh,
        bool writesCellPalettes,
        int collectFallbackStreamY,
        int playfieldRows,
        int worldBandRow,
        int? singleMapWidth,
        int? singleMapHeight,
        int? columnAttributeRowCount,
        IReadOnlyList<int>? compiledSceneWidths,
        IReadOnlyList<int>? compiledSceneTopYs,
        IReadOnlyList<int>? compiledPackedVerticalRows,
        byte ppuControlBase,
        Func<string, Exception> mapper0BankedStreamingFailure,
        bool singleSceneRepeatsHorizontally,
        bool stagesPlainCellPalettes,
        bool usePackedCollision,
        int worldStreamY,
        int worldImageStartRow,
        int? packedWidth,
        int? packedHeight,
        int? scrollSplitTopScrollRow,
        int? scrollSplitNameTableRow,
        int? scrollSplitNameTableColumn,
        IReadOnlyList<bool>? compiledSceneRepeatsHorizontally,
        IReadOnlyList<(byte LowOffset, byte HighOffset)>? columnAttributeRowOffsets,
        Func<int, int, int, bool> hasDrawnTilesOutsideBand)
    {
        UseFourScreenNametables = useFourScreenNametables;
        UsePackedColumns = usePackedColumns;
        IsPackedWorldPlaced = isPackedWorldPlaced;
        EmitsColumnAnimationTables = emitsColumnAnimationTables;
        UsesSeparateTables = usesSeparateTables;
        HasStraddlingVisualPlanes = hasStraddlingVisualPlanes;
        HasCompiledWorlds = hasCompiledWorlds;
        PacksWorlds = packsWorlds;
        StartsAboveAWorld = startsAboveAWorld;
        KeepsActiveShape = keepsActiveShape;
        VariableWidth = variableWidth;
        ShowsOnceVaries = showsOnceVaries;
        SmallestStillRingXVaries = smallestStillRingXVaries;
        StartVaries = startVaries;
        StartRowVaries = startRowVaries;
        TopVaries = topVaries;
        HoldsDisplay = holdsDisplay;
        HoldsBootDisplay = holdsBootDisplay;
        BootHoldsRendering = bootHoldsRendering;
        RepeatsWorldVertically = repeatsWorldVertically;
        CollectsTiles = collectsTiles;
        SetsTiles = setsTiles;
        StagesPlainColumns = stagesPlainColumns;
        HasScrollSplit = hasScrollSplit;
        KeepsScroll = keepsScroll;
        NeedsVisibleTileColumnHigh = needsVisibleTileColumnHigh;
        WritesCellPalettes = writesCellPalettes;
        CollectFallbackStreamY = collectFallbackStreamY;
        PlayfieldRows = playfieldRows;
        WorldBandRow = worldBandRow;
        SingleMapWidth = singleMapWidth;
        SingleMapHeight = singleMapHeight;
        ColumnAttributeRowCount = columnAttributeRowCount;
        CompiledSceneWidths = compiledSceneWidths;
        CompiledSceneTopYs = compiledSceneTopYs;
        CompiledPackedVerticalRows = compiledPackedVerticalRows;
        PpuControlBase = ppuControlBase;
        Mapper0BankedStreamingFailure = mapper0BankedStreamingFailure;
        SingleSceneRepeatsHorizontally = singleSceneRepeatsHorizontally;
        StagesPlainCellPalettes = stagesPlainCellPalettes;
        UsePackedCollision = usePackedCollision;
        WorldStreamY = worldStreamY;
        WorldImageStartRow = worldImageStartRow;
        PackedWidth = packedWidth;
        PackedHeight = packedHeight;
        ScrollSplitTopScrollRow = scrollSplitTopScrollRow;
        ScrollSplitNameTableRow = scrollSplitNameTableRow;
        ScrollSplitNameTableColumn = scrollSplitNameTableColumn;
        CompiledSceneRepeatsHorizontally = compiledSceneRepeatsHorizontally;
        ColumnAttributeRowOffsets = columnAttributeRowOffsets;
        HasDrawnTilesOutsideBand = hasDrawnTilesOutsideBand;
    }

    public bool UseFourScreenNametables { get; }

    public bool UsePackedColumns { get; }

    public bool IsPackedWorldPlaced { get; }

    public bool EmitsColumnAnimationTables { get; }

    public bool UsesSeparateTables { get; }

    public bool HasStraddlingVisualPlanes { get; }

    public bool HasCompiledWorlds { get; }

    public bool PacksWorlds { get; }

    public bool StartsAboveAWorld { get; }

    public bool KeepsActiveShape { get; }

    public bool VariableWidth { get; }

    public bool ShowsOnceVaries { get; }

    public bool SmallestStillRingXVaries { get; }

    public bool StartVaries { get; }

    public bool StartRowVaries { get; }

    public bool TopVaries { get; }

    public bool HoldsDisplay { get; }

    public bool HoldsBootDisplay { get; }

    public bool BootHoldsRendering { get; }

    public bool RepeatsWorldVertically { get; }

    public bool CollectsTiles { get; }

    public bool SetsTiles { get; }

    public bool StagesPlainColumns { get; }

    /// <summary>Whether a split of the picture shows the HUD.</summary>
    public bool HasScrollSplit { get; }

    /// <summary>Whether the picture changes its scroll on the way down, for the HUD or for a band.</summary>
    public bool KeepsScroll { get; }

    public bool NeedsVisibleTileColumnHigh { get; }

    public bool WritesCellPalettes { get; }

    public int CollectFallbackStreamY { get; }

    public int PlayfieldRows { get; }

    public int WorldBandRow { get; }

    public int? SingleMapWidth { get; }

    public int? SingleMapHeight { get; }

    public int? ColumnAttributeRowCount { get; }

    public IReadOnlyList<int>? CompiledSceneWidths { get; }

    public IReadOnlyList<int>? CompiledSceneTopYs { get; }

    public IReadOnlyList<int>? CompiledPackedVerticalRows { get; }

    public byte PpuControlBase { get; }

    public Func<string, Exception> Mapper0BankedStreamingFailure { get; }

    public bool SingleSceneRepeatsHorizontally { get; }

    public bool StagesPlainCellPalettes { get; }

    public bool UsePackedCollision { get; }

    public int WorldStreamY { get; }

    public int WorldImageStartRow { get; }

    public int? PackedWidth { get; }

    public int? PackedHeight { get; }

    public int? ScrollSplitTopScrollRow { get; }

    public int? ScrollSplitNameTableRow { get; }

    public int? ScrollSplitNameTableColumn { get; }

    public IReadOnlyList<bool>? CompiledSceneRepeatsHorizontally { get; }

    public IReadOnlyList<(byte LowOffset, byte HighOffset)>? ColumnAttributeRowOffsets { get; }

    public Func<int, int, int, bool> HasDrawnTilesOutsideBand { get; }

    public int ScreenTileWidth => NesTarget.Capabilities.ScreenTiles.Width;

    public int ScreenTileHeight => NesTarget.Capabilities.ScreenTiles.Height;

    public int CroppedBottomRows => NesTarget.Capabilities.CroppedBottomRows;

    public int TileHeight => NesTarget.Capabilities.TileSize.Height;
}

/// <summary>Read-only compiled scene data exposed to NES lowering extensions.</summary>
internal sealed record NesCompiledSceneDescriptor(
    byte Index,
    string Symbol,
    string Name,
    int Width,
    int ChrPageBase,
    int ChrPage3,
    int SpriteChrPage,
    bool RepeatsHorizontally,
    int SmallestStillRingX,
    int StartColumn,
    int StartScrollRow,
    int TopY,
    byte[] NameTables,
    byte[] FullPalette,
    byte[][]? WorldMapTileRows,
    byte[][]? WorldMapFlagRows,
    byte[][]? ColumnAttributeRows);

/// <summary>Inputs handed to <see cref="Portable2DNesTileChanges"/> during NES compilation.</summary>
internal sealed class NesCellRedrawSetup
{
    internal NesCellRedrawSetup(
        IReadOnlyCollection<int> collectedKinds,
        INesObjectPatterns objectPatterns,
        int screenWidth,
        int rowCycle,
        bool useFourScreenNametables,
        bool usePacked,
        bool repeatsVertically,
        bool stagesPlainCellPalettes,
        bool writesCellPalettes,
        bool setsCellPalettes,
        bool collectsCellPalettes,
        bool collectsTiles,
        bool setsTiles,
        bool activatesMaps,
        bool startsWithoutActive,
        byte ppuControlBase)
    {
        CollectedKinds = collectedKinds;
        ObjectPatterns = objectPatterns;
        ScreenWidth = screenWidth;
        RowCycle = rowCycle;
        UseFourScreenNametables = useFourScreenNametables;
        UsePacked = usePacked;
        RepeatsVertically = repeatsVertically;
        StagesPlainCellPalettes = stagesPlainCellPalettes;
        WritesCellPalettes = writesCellPalettes;
        SetsCellPalettes = setsCellPalettes;
        CollectsCellPalettes = collectsCellPalettes;
        CollectsTiles = collectsTiles;
        SetsTiles = setsTiles;
        ActivatesMaps = activatesMaps;
        StartsWithoutActive = startsWithoutActive;
        PpuControlBase = ppuControlBase;
    }

    public IReadOnlyCollection<int> CollectedKinds { get; }

    /// <summary>The tenant of the object pattern table, whose art the queries measure.</summary>
    public INesObjectPatterns ObjectPatterns { get; }

    public int ScreenWidth { get; }

    public int RowCycle { get; }

    public bool UseFourScreenNametables { get; }

    public bool UsePacked { get; }

    public bool RepeatsVertically { get; }

    public bool StagesPlainCellPalettes { get; }

    public bool WritesCellPalettes { get; }

    public bool SetsCellPalettes { get; }

    public bool CollectsCellPalettes { get; }

    public bool CollectsTiles { get; }

    public bool SetsTiles { get; }

    public bool ActivatesMaps { get; }

    public bool StartsWithoutActive { get; }

    public byte PpuControlBase { get; }
}

/// <summary>Inputs handed to <see cref="Portable2DNesCollision"/> during NES compilation.</summary>
internal sealed class NesFlagQuerySetup
{
    internal NesFlagQuerySetup(
        INesObjectPatterns objectPatterns,
        int screenWidth,
        int rowCycle,
        bool repeatsVertically,
        bool startsWithoutActive,
        bool usePackedCollision,
        bool shareRepeatedOperations,
        bool collectsTiles,
        bool setsTiles,
        INesPackedRuntimePlan? packedPlan,
        bool packedPlaced)
    {
        ObjectPatterns = objectPatterns;
        ScreenWidth = screenWidth;
        RowCycle = rowCycle;
        RepeatsVertically = repeatsVertically;
        StartsWithoutActive = startsWithoutActive;
        UsePackedCollision = usePackedCollision;
        ShareRepeatedOperations = shareRepeatedOperations;
        CollectsTiles = collectsTiles;
        SetsTiles = setsTiles;
        PackedPlan = (NesWorldPackRuntimePlan?)packedPlan;
        PackedPlaced = packedPlaced;
    }

    /// <summary>The tenant of the object pattern table, whose art the queries measure.</summary>
    public INesObjectPatterns ObjectPatterns { get; }

    public int ScreenWidth { get; }

    public int RowCycle { get; }

    public bool RepeatsVertically { get; }

    public bool StartsWithoutActive { get; }

    public bool UsePackedCollision { get; }

    public bool ShareRepeatedOperations { get; }

    public bool CollectsTiles { get; }

    public bool SetsTiles { get; }

    internal NesWorldPackRuntimePlan? PackedPlan { get; }

    public bool PackedPlaced { get; }
}
