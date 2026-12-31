namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>How a drawn sprite asset's pattern tiles reside in video memory (#4568, roadmap #4565).</summary>
public enum SpriteResidency
{
    /// <summary>Loaded once at boot and kept available across every scene (HUD, drops, shots, common effects).</summary>
    Resident,

    /// <summary>Loaded with a scene's sprite set at scene activation (#4569, #4570).</summary>
    Scene,

    /// <summary>Swapped on demand for a single-owner large-sheet actor (#4571).</summary>
    Paged,
}

/// <summary>How <see cref="SpriteTilePlan"/> shares identical pattern tiles across drawn sprite assets.</summary>
public enum SpriteTileDeduplication
{
    /// <summary>Keep every asset's tiles verbatim in declaration order.</summary>
    None,

    /// <summary>
    /// Share byte-identical tiles across frames, mirrored copies, and assets, <see cref="SpriteTileTarget.TileAlignment"/> of
    /// them together (Master System / Game Gear, and Game Boy 8x16 pairs).
    /// </summary>
    Exact,

    /// <summary>Share tiles that match directly or under hardware X/Y flips across frames and assets (NES).</summary>
    FlipAware,
}

/// <summary>Hardware paging strategy supported by a target for <see cref="SpriteResidency.Paged"/> assets (#4571).</summary>
public enum SpritePagingMode
{
    /// <summary>Target does not automatically promote sprite assets to paged residency.</summary>
    None,

    /// <summary>
    /// Target switches a hardware CHR bank holding the resident prefix plus one group of paged frames per bank
    /// (NES MMC3 R0 2 KiB banks).
    /// </summary>
    BankedResidentWindow,

    /// <summary>
    /// Target reserves a contiguous <c>2 * SlotTiles</c> double buffer in video memory per paged asset and uploads
    /// frames incrementally during vertical blank.
    /// </summary>
    DoubleBufferedSlot,
}

/// <summary>Raw tile slice <c>[FirstTile .. FirstTile + TileCount)</c> belonging to one selectable frame of an asset (#4571).</summary>
public readonly record struct SpriteTileFrameSlice(int FirstTile, int TileCount);

/// <summary>
/// A target's hardware sprite pattern window and tile encoding constraints (#4568, #4570, #4571). Targets report only their
/// hardware facts; <see cref="SpriteTilePlan"/> places tiles, deduplicates them, promotes paged assets on overflow, and
/// reports capacity overflows.
/// </summary>
/// <param name="Name">Target display name or id used in capacity diagnostics.</param>
/// <param name="TileBytes">Encoded size in bytes of one pattern tile (16 for 2bpp GB/NES, 32 for 4bpp SMS/GG).</param>
/// <param name="FirstTile">Preferred first pattern-table tile index available for sprite tiles.</param>
/// <param name="MaxTiles">Exclusive upper bound of the hardware sprite pattern-table window.</param>
/// <param name="Deduplication">Tile deduplication strategy supported by the target.</param>
/// <param name="TileAlignment">Required alignment of the starting tile index (2 for Game Boy 8x16, 1 for 8x8 targets).</param>
/// <param name="PreferredSplitEnd">Optional split-window ceiling (128 on Game Boy) used when combined tiles pass <paramref name="MaxTiles"/>.</param>
/// <param name="TransformTile">Target 8x8 tile flip transform, required when <paramref name="Deduplication"/> is <see cref="SpriteTileDeduplication.FlipAware"/>.</param>
/// <param name="WindowDescription">Optional hardware pattern-window description for overflow diagnostics.</param>
/// <param name="OverflowNote">Optional extra context inserted after the tile count in overflow diagnostics (e.g. mirrored assets).</param>
/// <param name="ResidentMaxTiles">
/// Optional exclusive ceiling for the fixed resident bank when per-scene sprite sets or banked paging are active (e.g. 128 for NES MMC3 R0).
/// Resident tiles past this ceiling spill into the opening slots of every scene's bank (or static R1) so programs retain the
/// full pattern-table capacity minus the busiest scene.
/// </param>
/// <param name="SceneFirstTile">Optional fixed start tile for per-scene sprite sets (e.g. 128 for NES MMC3 R1); when null, follows resident tiles + <paramref name="SceneGapTiles"/>.</param>
/// <param name="SceneGapTiles">Optional constant tile gap reserved between resident tiles and per-scene tiles (e.g. Master System sprite-HUD glyphs).</param>
/// <param name="SceneWindowDescription">Optional description of the per-scene sprite window for overflow diagnostics.</param>
/// <param name="PagingMode">Hardware paging strategy for promoting overflowing sprite assets to <see cref="SpriteResidency.Paged"/>.</param>
/// <param name="MaxPagedAssets">Maximum number of simultaneously paged sprite assets supported by the target.</param>
/// <param name="MaxSplitPeakTiles">
/// Optional split-window peak sprite tile ceiling reflecting remaining pattern headroom beside background tiles
/// (e.g. <c>128 + (256 - maxSceneBgTiles)</c> when sprites and background share a 384-tile split pattern budget).
/// </param>
/// <param name="MaxInstancesPerPagedAsset">
/// Maximum bounded concurrent instances allowed for one <see cref="SpritePagingMode.DoubleBufferedSlot"/> paged asset
/// (1 for single-owner-only targets; <see cref="int.MaxValue"/> for targets reserving <c>2 * SlotTiles * InstanceCount</c> slots).
/// </param>
/// <param name="MaxPagedSlots">Maximum total concurrent paged instance slots supported by the target's runtime state.</param>
public sealed record SpriteTileTarget(
    string Name,
    int TileBytes,
    int FirstTile,
    int MaxTiles,
    SpriteTileDeduplication Deduplication = SpriteTileDeduplication.None,
    int TileAlignment = 1,
    int? PreferredSplitEnd = null,
    Func<ReadOnlySpan<byte>, SpriteTransform, byte[]>? TransformTile = null,
    string? WindowDescription = null,
    string? OverflowNote = null,
    int? ResidentMaxTiles = null,
    int? SceneFirstTile = null,
    int SceneGapTiles = 0,
    string? SceneWindowDescription = null,
    SpritePagingMode PagingMode = SpritePagingMode.None,
    int MaxPagedAssets = 0,
    int? MaxSplitPeakTiles = null,
    int MaxInstancesPerPagedAsset = 1,
    int MaxPagedSlots = int.MaxValue);

/// <summary>Raw encoded pattern tiles of one drawn sprite asset before unified placement and deduplication.</summary>
public sealed record SpriteTileAssetInput(
    string Symbol,
    string Name,
    string SourcePath,
    SpriteResidency Residency,
    byte[] TileData,
    IReadOnlyList<string>? Scenes = null,
    IReadOnlyList<SpriteResidentDraw>? KeptResidentBy = null,
    IReadOnlyDictionary<string, byte[]>? TileDataByScene = null,
    IReadOnlyList<SpriteTileFrameSlice>? FrameSlices = null,
    int MaxConcurrentInstances = 1,
    IReadOnlyList<SpriteResidentDraw>? MultiInstanceDraws = null,
    SpriteSheet? Sheet = null,
    bool Pageable = true);

/// <summary>Final placement of one authored tile: its pattern-table index and the hardware flip needed to recover it.</summary>
public readonly record struct PlacedSpriteTile(int TileIndex, SpriteTransform Flip);

/// <summary>Planned tile placement and residency for one drawn sprite asset.</summary>
public sealed record PlannedSpriteTileAsset(
    string Symbol,
    string Name,
    string SourcePath,
    SpriteResidency Residency,
    int FirstTile,
    int UniqueTilesAdded,
    IReadOnlyList<PlacedSpriteTile> Tiles,
    IReadOnlyList<string>? Scenes = null,
    IReadOnlyList<SpriteResidentDraw>? KeptResidentBy = null);

/// <summary>One distinct non-empty scene sprite tile set shared by one or more scenes (#4570).</summary>
public sealed record PlannedSceneSpriteSet(
    int Index,
    int FirstTile,
    int TileCount,
    byte[] TileData);

/// <summary>Planned scene-scoped sprite pattern tiles uploaded or bank-switched at <c>Scene.Activate</c> (#4570).</summary>
public sealed record PlannedSceneSpriteTiles(
    string SceneSymbol,
    int SetIndex,
    int FirstTile,
    int TileCount,
    byte[] TileData);

/// <summary>Planned frame bank assignment and tile mapping for one selectable frame of a <see cref="SpriteResidency.Paged"/> asset (#4571).</summary>
public sealed record PlannedPagedSpriteFrame(
    int BankIndex,
    IReadOnlyList<PlacedSpriteTile> Tiles);

/// <summary>One banked resident+paged CHR window payload for <see cref="SpritePagingMode.BankedResidentWindow"/> targets (#4571).</summary>
public sealed record PlannedPagedSpriteBank(
    int BankIndex,
    int FirstTile,
    int TileCount,
    byte[] TileData);

/// <summary>Planned paging assignment for one <see cref="SpriteResidency.Paged"/> sprite asset (#4571, #4586, #4587).</summary>
public sealed record PlannedPagedSpriteAsset(
    string Symbol,
    string Name,
    string SourcePath,
    int SlotTiles,
    int StoredTileCount,
    IReadOnlyList<PlannedPagedSpriteFrame> Frames,
    IReadOnlyList<PlannedPagedSpriteBank> Banks,
    IReadOnlyList<string>? Scenes = null,
    int BufferFirstTile = 0,
    int InstanceCount = 1);

/// <summary>
/// Unified whole-program sprite tile and residency plan computed once before emission for every target (#4568,
/// #4569, #4570, sibling to <see cref="SpritePlacementPlan"/> under ADR 0019). Classifies drawn sprite assets into
/// <see cref="SpriteResidency"/> classes, prunes undrawn declarations, performs target-configured tile deduplication,
/// places resident tiles once and overlays per-scene sprite sets in the shared scene pattern region, and reports
/// capacity overflows with one diagnostic.
/// </summary>
public sealed class SpriteTilePlan
{
    private static readonly SpriteTransform[] FlipOrderWithNone =
    [
        SpriteTransform.None,
        SpriteTransform.FlipX,
        SpriteTransform.FlipY,
        SpriteTransform.FlipX | SpriteTransform.FlipY,
    ];

    private readonly IReadOnlyList<RelativeAsset> relativeAssets;
    private readonly IReadOnlyList<RelativePagedAsset> relativePagedAssets;
    private readonly IReadOnlyDictionary<string, PlannedSpriteTileAsset> assetsBySymbol;
    private readonly IReadOnlyDictionary<string, PlannedPagedSpriteAsset> pagedAssetsBySymbol;
    private readonly IReadOnlyDictionary<string, RelativeSceneBlob> relativeSceneBlobs;
    private readonly IReadOnlyList<string> sceneOrder;
    private readonly IReadOnlyDictionary<string, string>? sceneDisplayNames;
    private readonly int residentSpillCount;
    private readonly bool hasMultipleScenes;
    private IReadOnlyList<SpriteTileAssetInput> inputs = [];

    private SpriteTilePlan(
        SpriteTileTarget target,
        int firstTile,
        int residentTileCount,
        int residentSpillCount,
        int sceneWindowFirstTile,
        int peakTileCount,
        int totalStoredTiles,
        bool usesSplitWindow,
        bool hasSceneSets,
        byte[] residentTileData,
        byte[] residentSpillTileData,
        IReadOnlyList<PlannedSpriteTileAsset> assets,
        IReadOnlyList<PlannedPagedSpriteAsset> pagedAssets,
        IReadOnlyList<PlannedSceneSpriteSet> distinctSceneSets,
        IReadOnlyDictionary<string, PlannedSceneSpriteTiles> scenes,
        IReadOnlyList<RelativeAsset> relativeAssets,
        IReadOnlyList<RelativePagedAsset> relativePagedAssets,
        IReadOnlyDictionary<string, RelativeSceneBlob> relativeSceneBlobs,
        IReadOnlyList<string> sceneOrder,
        IReadOnlyDictionary<string, string>? sceneDisplayNames,
        bool hasMultipleScenes)
    {
        Target = target;
        FirstTile = firstTile;
        ResidentTileCount = residentTileCount;
        this.residentSpillCount = residentSpillCount;
        SceneWindowFirstTile = sceneWindowFirstTile;
        PeakTileCount = peakTileCount;
        TotalStoredTiles = totalStoredTiles;
        UsesSplitWindow = usesSplitWindow;
        HasSceneSets = hasSceneSets;
        ResidentTileData = residentTileData;
        ResidentSpillTileData = residentSpillTileData;
        Assets = assets;
        PagedAssets = pagedAssets;
        DistinctSceneSets = distinctSceneSets;
        Scenes = scenes;
        this.relativeAssets = relativeAssets;
        this.relativePagedAssets = relativePagedAssets;
        this.relativeSceneBlobs = relativeSceneBlobs;
        this.sceneOrder = sceneOrder;
        this.sceneDisplayNames = sceneDisplayNames;
        this.hasMultipleScenes = hasMultipleScenes;
        assetsBySymbol = assets.ToDictionary(asset => asset.Symbol, StringComparer.Ordinal);
        pagedAssetsBySymbol = pagedAssets.ToDictionary(asset => asset.Symbol, StringComparer.Ordinal);
    }

    /// <summary>The hardware pattern window and deduplication facts this plan was built for.</summary>
    public SpriteTileTarget Target { get; }

    /// <summary>The first pattern-table tile index assigned to resident sprite tiles.</summary>
    public int FirstTile { get; }

    /// <summary>The number of unique resident pattern tiles placed in <see cref="ResidentTileData"/>.</summary>
    public int ResidentTileCount { get; }

    /// <summary>The first pattern-table tile index where per-scene sprite sets are loaded at <c>Scene.Activate</c>.</summary>
    public int SceneWindowFirstTile { get; }

    /// <summary>
    /// Peak concurrent sprite tiles active in the hardware pattern window (aligned resident tiles plus the busiest
    /// scene's tile count, or <see cref="ResidentTileCount"/> when no scene sets exist).
    /// </summary>
    public int PeakTileCount { get; }

    /// <summary>Total sprite pattern tiles stored in ROM across resident tiles, distinct non-empty scene blobs, and paged assets.</summary>
    public int TotalStoredTiles { get; }

    /// <summary>Whether placement switched to the target's split sprite pattern window.</summary>
    public bool UsesSplitWindow { get; }

    /// <summary>Whether this plan overlaps per-scene sprite tile sets loaded at <c>Scene.Activate</c>.</summary>
    public bool HasSceneSets { get; }

    /// <summary>Whether any drawn sprite asset was promoted to <see cref="SpriteResidency.Paged"/> (#4571).</summary>
    public bool HasPagedAssets => PagedAssets.Count > 0;

    /// <summary>The packed unique resident pattern-table tile bytes, in tile order starting at <see cref="FirstTile"/>.</summary>
    public byte[] ResidentTileData { get; }

    /// <summary>
    /// Resident tiles spilled into the static secondary window (e.g. NES R1 CHR page 2) when banked paging is active in
    /// a single-scene program with no per-scene sets; empty when per-scene sets carry the spill or no spill occurred.
    /// </summary>
    public byte[] ResidentSpillTileData { get; }

    /// <summary>The planned drawn sprite assets, in declaration order.</summary>
    public IReadOnlyList<PlannedSpriteTileAsset> Assets { get; }

    /// <summary>The planned <see cref="SpriteResidency.Paged"/> sprite assets, in promotion order (#4571).</summary>
    public IReadOnlyList<PlannedPagedSpriteAsset> PagedAssets { get; }

    /// <summary>Content-deduplicated non-empty scene sprite sets, indexed by <see cref="PlannedSceneSpriteTiles.SetIndex"/>.</summary>
    public IReadOnlyList<PlannedSceneSpriteSet> DistinctSceneSets { get; }

    /// <summary>Per-scene sprite tile sets keyed by canonical <c>SceneAsset</c> symbol.</summary>
    public IReadOnlyDictionary<string, PlannedSceneSpriteTiles> Scenes { get; }

    /// <summary>Returns the planned scene tile set for <paramref name="sceneSymbol"/>, or an empty set if none.</summary>
    public PlannedSceneSpriteTiles SceneOrEmpty(string sceneSymbol) =>
        Scenes.TryGetValue(sceneSymbol, out var scene)
            ? scene
            : new PlannedSceneSpriteTiles(sceneSymbol, SetIndex: -1, SceneWindowFirstTile, 0, []);

    /// <summary>Looks up the planned placement for drawn sprite asset <paramref name="symbol"/>.</summary>
    public PlannedSpriteTileAsset Asset(string symbol) =>
        assetsBySymbol.TryGetValue(symbol, out var asset)
            ? asset
            : throw new InternalCompilerError($"Sprite tile plan has no placement for sprite asset '{symbol}'.");

    /// <summary>Looks up the planned paged assignment for <paramref name="symbol"/> when promoted to <see cref="SpriteResidency.Paged"/>.</summary>
    public bool TryGetPagedAsset(string symbol, out PlannedPagedSpriteAsset asset) =>
        pagedAssetsBySymbol.TryGetValue(symbol, out asset!);

    /// <summary>Creates an empty tile plan for a program with no drawn sprite assets.</summary>
    public static SpriteTilePlan Empty(SpriteTileTarget target) => Create(target, []);

    /// <summary>
    /// Deduplicates and places all <paramref name="assets"/> into <paramref name="target"/>'s hardware pattern window,
    /// placing <see cref="SpriteResidency.Resident"/> assets once and overlaying <see cref="SpriteResidency.Scene"/>
    /// assets per scene when <paramref name="hasMultipleScenes"/> and <paramref name="allowSceneSets"/> hold.
    /// Throws <see cref="DiagnosticCodes.ResourceLimitExceeded"/> when resident or any scene's tiles exceed capacity.
    /// </summary>
    public static SpriteTilePlan Create(
        SpriteTileTarget target,
        IReadOnlyList<SpriteTileAssetInput> assets,
        string? overflowSuffix = null,
        bool hasMultipleScenes = false,
        IReadOnlyList<string>? declaredScenes = null,
        IReadOnlyDictionary<string, string>? sceneDisplayNames = null,
        bool allowSceneSets = true)
    {
        if (CreateCore(
                target,
                assets,
                overflowSuffix,
                hasMultipleScenes,
                declaredScenes,
                sceneDisplayNames,
                allowSceneSets,
                out var lastOverflow,
                out var pagingHint) is { } plan)
        {
            plan.inputs = assets;
            return plan;
        }

        ThrowOverflow(lastOverflow!, pagingHint);
        throw new InternalCompilerError("Unreachable sprite tile overflow throw.");
    }

    /// <summary>
    /// Attempts to create a sprite tile plan for <paramref name="target"/> and returns <see langword="null"/> instead
    /// of throwing when placement still exceeds capacity after paging promotion.
    /// </summary>
    public static SpriteTilePlan? TryCreate(
        SpriteTileTarget target,
        IReadOnlyList<SpriteTileAssetInput> assets,
        string? overflowSuffix = null,
        bool hasMultipleScenes = false,
        IReadOnlyList<string>? declaredScenes = null,
        IReadOnlyDictionary<string, string>? sceneDisplayNames = null,
        bool allowSceneSets = true)
    {
        var plan = CreateCore(
            target,
            assets,
            overflowSuffix,
            hasMultipleScenes,
            declaredScenes,
            sceneDisplayNames,
            allowSceneSets,
            out _,
            out _);
        if (plan is not null) plan.inputs = assets;
        return plan;
    }

    private static SpriteTilePlan? CreateCore(
        SpriteTileTarget target,
        IReadOnlyList<SpriteTileAssetInput> assets,
        string? overflowSuffix,
        bool hasMultipleScenes,
        IReadOnlyList<string>? declaredScenes,
        IReadOnlyDictionary<string, string>? sceneDisplayNames,
        bool allowSceneSets,
        out OverflowFailure? lastOverflow,
        out string pagingHint)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(assets);
        if (target.TileBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(target), "TileBytes must be positive.");
        }

        if (target.TileAlignment <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(target), "TileAlignment must be positive.");
        }

        if (target.MaxTiles <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(target), "MaxTiles must be positive.");
        }

        if (target.MaxSplitPeakTiles is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(target), "MaxSplitPeakTiles must be positive when specified.");
        }

        if (target.SceneGapTiles < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(target), "SceneGapTiles cannot be negative.");
        }

        if (target.MaxInstancesPerPagedAsset <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(target), "MaxInstancesPerPagedAsset must be positive.");
        }

        if (target.MaxPagedSlots <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(target), "MaxPagedSlots must be positive.");
        }

        if (target.Deduplication == SpriteTileDeduplication.FlipAware && target.TransformTile is null)
        {
            throw new ArgumentException("FlipAware deduplication requires a tile transform.", nameof(target));
        }

        foreach (var asset in assets)
        {
            ValidateAssetData(asset, target.TileBytes, SharedRunTiles(target));
        }

        var initial = TryBuildLayout(
            target,
            assets,
            pagedSymbols: [],
            overflowSuffix,
            hasMultipleScenes,
            declaredScenes,
            sceneDisplayNames,
            allowSceneSets);
        if (initial.Plan is { } staticPlan)
        {
            lastOverflow = null;
            pagingHint = string.Empty;
            return staticPlan;
        }

        lastOverflow = initial.Overflow!;
        var pagedSymbols = new List<string>();
        IReadOnlyList<PagedCandidate> remainingCandidates = [];

        if (target.PagingMode != SpritePagingMode.None && target.MaxPagedAssets > 0)
        {
            var candidates = RankPagedCandidates(target, assets, initial.StaticUniqueTilesBySymbol);
            var chosen = new HashSet<string>(StringComparer.Ordinal);
            var usedSlots = 0;
            foreach (var candidate in candidates)
            {
                if (pagedSymbols.Count >= target.MaxPagedAssets)
                {
                    break;
                }

                if ((long)usedSlots + candidate.InstanceCount > target.MaxPagedSlots)
                {
                    continue;
                }

                pagedSymbols.Add(candidate.Symbol);
                chosen.Add(candidate.Symbol);
                usedSlots += candidate.InstanceCount;
                var attempt = TryBuildLayout(
                    target,
                    assets,
                    pagedSymbols,
                    overflowSuffix,
                    hasMultipleScenes,
                    declaredScenes,
                    sceneDisplayNames,
                    allowSceneSets);
                if (attempt.Plan is { } pagedPlan)
                {
                    lastOverflow = null;
                    pagingHint = string.Empty;
                    return pagedPlan;
                }

                lastOverflow = attempt.Overflow!;
            }

            remainingCandidates = candidates.Where(candidate => !chosen.Contains(candidate.Symbol)).ToArray();
        }

        pagingHint = FormatPagingRefusalHint(
            target,
            assets,
            pagedSymbols,
            remainingCandidates,
            initial.StaticUniqueTilesBySymbol,
            lastOverflow.OverflowingPool);
        return null;
    }

    private static LayoutAttempt TryBuildLayout(
        SpriteTileTarget target,
        IReadOnlyList<SpriteTileAssetInput> assets,
        IReadOnlyList<string> pagedSymbols,
        string? overflowSuffix,
        bool hasMultipleScenes,
        IReadOnlyList<string>? declaredScenes,
        IReadOnlyDictionary<string, string>? sceneDisplayNames,
        bool allowSceneSets)
    {
        var pagedSet = pagedSymbols.Count == 0
            ? null
            : new HashSet<string>(pagedSymbols, StringComparer.Ordinal);
        var hasPaged = pagedSymbols.Count > 0;
        var hasBankedPaging = hasPaged && target.PagingMode == SpritePagingMode.BankedResidentWindow;
        var hasSceneSets = allowSceneSets
            && hasMultipleScenes
            && assets.Any(asset =>
                (pagedSet is null || !pagedSet.Contains(asset.Symbol))
                && asset.Residency == SpriteResidency.Scene
                && asset.Scenes is { Count: > 0 });

        var sceneOrder = hasSceneSets ? BuildSceneOrder(declaredScenes, assets, pagedSet) : [];
        var alignedFirst = AlignUp(target.FirstTile, target.TileAlignment);
        var maxBankedPagedFrameTiles = hasBankedPaging
            ? pagedSymbols.Max(symbol =>
            {
                var input = assets.First(asset => string.Equals(asset.Symbol, symbol, StringComparison.Ordinal));
                return AlignUp(input.FrameSlices!.Max(slice => slice.TileCount), target.TileAlignment);
            })
            : 0;

        StaticPlacement placement;
        if (hasBankedPaging)
        {
            // Measure unspilled resident and scene-only tile counts via the single placement routine, then spill
            // residents into free R1 room first so the switched R0 bank keeps the largest window for paged frames.
            var unspilled = PlaceStaticResidentsAndScenes(
                target,
                assets,
                pagedSet,
                hasSceneSets,
                sceneOrder,
                hasBankedPaging,
                residentWindowCapacity: int.MaxValue);
            var bankedMax = target.ResidentMaxTiles ?? target.MaxTiles;
            var r0Capacity = Math.Max(0, bankedMax - alignedFirst);
            var r1Capacity = Math.Max(0, target.MaxTiles - (target.SceneFirstTile ?? bankedMax));
            var maxSceneOnlyTiles = hasSceneSets && unspilled.SceneSlots.Count > 0
                ? unspilled.SceneSlots.Values.Max(slots => SceneSlotTileCount(slots, target.TileAlignment))
                : 0;
            var r1FreeForResident = Math.Max(0, r1Capacity - maxSceneOnlyTiles);
            var neededInR0 = Math.Max(0, unspilled.ResidentTiles.Count - r1FreeForResident);
            var residentWindowCapacity = Math.Min(Math.Max(0, r0Capacity - maxBankedPagedFrameTiles), neededInR0);
            placement = residentWindowCapacity < unspilled.ResidentTiles.Count
                ? PlaceStaticResidentsAndScenes(
                    target,
                    assets,
                    pagedSet,
                    hasSceneSets,
                    sceneOrder,
                    hasBankedPaging,
                    residentWindowCapacity)
                : unspilled;
        }
        else
        {
            var residentWindowCapacity = hasSceneSets && target.ResidentMaxTiles is { } residentMax
                ? Math.Max(0, residentMax - alignedFirst)
                : int.MaxValue;
            placement = PlaceStaticResidentsAndScenes(
                target,
                assets,
                pagedSet,
                hasSceneSets,
                sceneOrder,
                hasBankedPaging,
                residentWindowCapacity);
        }

        var residentTiles = placement.ResidentTiles;
        var residentIndexByTile = placement.ResidentIndexByTile;
        var staticSpillSlots = placement.StaticSpillSlots;
        var sceneSlots = placement.SceneSlots;
        var residentSpillCount = placement.ResidentSpillCount;
        var relativeByIndex = placement.RelativeByIndex;
        var staticUniqueTilesBySymbol = placement.StaticUniqueTilesBySymbol;

        // Step 3: pack promoted paged assets (in promotion order).
        var relativePagedAssets = new List<RelativePagedAsset>(pagedSymbols.Count);
        foreach (var symbol in pagedSymbols)
        {
            var assetIndex = FindAssetIndex(assets, symbol);
            var asset = assets[assetIndex];
            var (relativeAsset, relativePaged) = target.PagingMode == SpritePagingMode.DoubleBufferedSlot
                ? PackDoubleBufferedPagedAsset(target, asset)
                : PackBankedPagedAsset(target, asset, residentTiles, residentIndexByTile, alignedFirst);
            relativeByIndex[assetIndex] = relativeAsset;
            relativePagedAssets.Add(relativePaged);
        }

        var residentPacked = PackTiles(residentTiles, target.TileBytes);
        var residentSpillPacked = !hasSceneSets && staticSpillSlots.Count > 0
            ? PackTiles(staticSpillSlots, target.TileBytes)
            : [];
        var relativeSceneBlobs = new Dictionary<string, RelativeSceneBlob>(sceneOrder.Count, StringComparer.Ordinal);
        foreach (var scene in sceneOrder)
        {
            var slots = sceneSlots[scene];
            var tileCount = SceneSlotTileCount(slots, target.TileAlignment);
            var data = new byte[tileCount * target.TileBytes];
            for (var i = 0; i < slots.Count; i++)
            {
                if (slots[i] is { } tile)
                {
                    tile.CopyTo(data, i * target.TileBytes);
                }
            }

            relativeSceneBlobs[scene] = new RelativeSceneBlob(tileCount, data);
        }

        var (plan, overflow) = TryPlace(
            target,
            residentTiles.Count,
            residentSpillCount,
            residentPacked,
            residentSpillPacked,
            hasSceneSets,
            relativeByIndex,
            relativePagedAssets,
            relativeSceneBlobs,
            sceneOrder,
            sceneDisplayNames,
            overflowSuffix,
            hasMultipleScenes);

        return new LayoutAttempt(plan, overflow, staticUniqueTilesBySymbol);
    }

    /// <summary>
    /// Recomputes placement for a new starting tile (for targets such as Game Boy whose background tiles determine
    /// the sprite window start after sprite tile counts are known), reusing the already-deduplicated tiles.
    /// </summary>
    public SpriteTilePlan Rebase(int newFirstTile, string? overflowSuffix = null)
    {
        var (plan, overflow) = TryPlace(
            Target with { FirstTile = newFirstTile },
            ResidentTileCount,
            residentSpillCount,
            ResidentTileData,
            ResidentSpillTileData,
            HasSceneSets,
            relativeAssets,
            relativePagedAssets,
            relativeSceneBlobs,
            sceneOrder,
            sceneDisplayNames,
            overflowSuffix,
            hasMultipleScenes);
        if (plan is not null)
        {
            plan.inputs = inputs;
            return plan;
        }

        ThrowOverflow(overflow!, pagingHint: string.Empty);
        throw new InternalCompilerError("Unreachable sprite tile rebase overflow throw.");
    }

    /// <summary>
    /// Builds the <c>sprites</c> build-report section (#4569, #4570, #4571): whole-program and per-scene breakdown of resident
    /// tiles, scene-set tiles, paged buffers, room left in <paramref name="windowTiles"/>, and sprite palette entries.
    /// Returns <see langword="null"/> when the program draws no sprite assets.
    /// </summary>
    public BuildReportSprites? BuildReport(
        SpriteResidencyPlan residency,
        int windowTiles,
        int paletteCapacity,
        Func<string, IReadOnlyList<string>, int> scenePaletteEntries)
    {
        ArgumentNullException.ThrowIfNull(residency);
        ArgumentNullException.ThrowIfNull(scenePaletteEntries);
        if (Assets.Count == 0)
        {
            return null;
        }

        var residentAssets = Assets.Where(asset => asset.Residency == SpriteResidency.Resident).ToArray();
        var residentSymbols = residentAssets.Select(asset => asset.Symbol).ToArray();
        var residentTileCount = ResidentTileCount + residentSpillCount;
        var effectiveWindow = Math.Max(0, windowTiles - Target.SceneGapTiles);
        var pagedBufferTiles = PagedAssets.Count == 0
            ? 0
            : Target.PagingMode == SpritePagingMode.DoubleBufferedSlot
                ? PagedAssets.Sum(asset => asset.SlotTiles * 2 * asset.InstanceCount)
                : PagedAssets.Max(asset => asset.SlotTiles);

        var reportAssets = Assets.Select(asset =>
        {
            var scenes = asset.Residency == SpriteResidency.Scene
                ? (asset.Scenes ?? []).Select(residency.SceneDisplayName).ToArray()
                : null;
            var keptResidentBy = asset.Residency == SpriteResidency.Resident && asset.KeptResidentBy is { Count: > 0 } reasons
                ? reasons.Select(reason => reason.Format()).ToArray()
                : null;
            return new BuildReportSpriteAsset(
                asset.Name,
                ResidencyLabel(asset.Residency),
                StoredTiles(asset),
                scenes,
                keptResidentBy);
        }).ToArray();

        var reportScenes = new List<BuildReportSpriteScene>(residency.DeclaredScenes.Count);
        foreach (var sceneSymbol in residency.DeclaredScenes)
        {
            var sceneAssets = Assets
                .Where(asset => asset.Residency == SpriteResidency.Scene
                    && asset.Scenes is { } scenes
                    && scenes.Contains(sceneSymbol, StringComparer.Ordinal))
                .ToArray();
            var activePagedSymbols = PagedAssets
                .Where(paged => paged.Scenes is null or { Count: 0 }
                    || paged.Scenes.Contains(sceneSymbol, StringComparer.Ordinal))
                .Select(paged => paged.Symbol);
            var sceneSetTiles = Scenes.TryGetValue(sceneSymbol, out var plannedScene)
                ? plannedScene.TileCount
                : 0;
            var additionalSceneTiles = Math.Max(0, sceneSetTiles - residentSpillCount);
            var activeSymbols = residentSymbols
                .Concat(activePagedSymbols)
                .Concat(sceneAssets.Select(asset => asset.Symbol))
                .ToArray();
            var paletteEntries = scenePaletteEntries(sceneSymbol, activeSymbols);
            var roomLeft = effectiveWindow - (residentTileCount + additionalSceneTiles + pagedBufferTiles);
            reportScenes.Add(new BuildReportSpriteScene(
                residency.SceneDisplayName(sceneSymbol),
                residentTileCount,
                additionalSceneTiles,
                pagedBufferTiles,
                roomLeft,
                paletteEntries,
                paletteCapacity,
                sceneAssets.Select(asset => asset.Name).ToArray()));
        }

        return new BuildReportSprites(
            effectiveWindow,
            residentTileCount,
            pagedBufferTiles,
            TotalStoredTiles,
            reportAssets,
            reportScenes);
    }

    /// <summary>
    /// The build report's sections of the characters with parts, if any, on a target that draws them all whole:
    /// <c>spriteForms</c>, with <paramref name="whole"/> as what decided it and the hardware sprites, <paramref name="height"/>
    /// rows high, that <paramref name="framesOf"/> gives for a symbol, and <c>spriteVariants</c>, with the tiles this plan
    /// stores for each variant.
    /// </summary>
    public IEnumerable<BuildReportSection> CharacterReport(string whole, int height, Func<string, IEnumerable<SdkSpriteBudgetFrame>> framesOf)
    {
        var forms = inputs.Where(input => input.Sheet?.Parts is not null).Select(input => new SpriteFormChoice(input.Name, new SpriteFormCost(
            SpriteForm.Whole,
            StoredTiles(assetsBySymbol[input.Symbol]),
            RomBytes: null,
            [.. framesOf(input.Symbol).Select(frame => frame.Pieces.Select(piece => new SpriteFormPiece(piece.YOffset, 8, height)).ToArray())]), Other: null, whole)).ToArray();
        return
        [
            .. SpriteFormPlan.Report(forms),
            .. BuildReportSpriteVariants.Section(inputs.Where(input => input is { Sheet.Variants.Count: > 0, FrameSlices: not null })
                .Select(input => BuildReportSpriteVariants.Of(input.Sheet!, frame => TilesOf(input, frame)))),
        ];

        // Those of the frame in each orientation the asset stores. A bank and a double buffer number the tiles of each on their own.
        IEnumerable<(int Store, int Tile)> TilesOf(SpriteTileAssetInput input, int frame)
        {
            for (var at = frame; at < input.FrameSlices!.Count; at += input.Sheet!.Frames.Count)
            {
                var slice = input.FrameSlices[at];
                IEnumerable<PlacedSpriteTile> placed = pagedAssetsBySymbol.TryGetValue(input.Symbol, out var paged)
                    ? paged.Frames[at].Tiles : assetsBySymbol[input.Symbol].Tiles.Skip(slice.FirstTile).Take(slice.TileCount);
                var store = paged is null ? 0 : Target.PagingMode == SpritePagingMode.DoubleBufferedSlot ? at : paged.Frames[at].BankIndex;
                foreach (var tile in placed) yield return (store, tile.TileIndex);
            }
        }
    }

    private static (SpriteTilePlan? Plan, OverflowFailure? Overflow) TryPlace(
        SpriteTileTarget target,
        int residentTileCount,
        int residentSpillCount,
        byte[] residentTileData,
        byte[] residentSpillTileData,
        bool hasSceneSets,
        IReadOnlyList<RelativeAsset> relativeAssets,
        IReadOnlyList<RelativePagedAsset> relativePagedAssets,
        IReadOnlyDictionary<string, RelativeSceneBlob> relativeSceneBlobs,
        IReadOnlyList<string> sceneOrder,
        IReadOnlyDictionary<string, string>? sceneDisplayNames,
        string? overflowSuffix,
        bool hasMultipleScenes)
    {
        var hasBankedPaging = relativePagedAssets.Count > 0 && target.PagingMode == SpritePagingMode.BankedResidentWindow;
        var hasDoubleBufferedPaging = relativePagedAssets.Count > 0 && target.PagingMode == SpritePagingMode.DoubleBufferedSlot;
        var pagedBufferTiles = hasDoubleBufferedPaging
            ? relativePagedAssets.Sum(asset => asset.SlotTiles * 2 * asset.InstanceCount)
            : 0;
        var maxSceneTileCount = hasSceneSets && relativeSceneBlobs.Count > 0
            ? relativeSceneBlobs.Values.Max(blob => blob.TileCount)
            : 0;
        var alignedResidentCount = AlignUp(residentTileCount, target.TileAlignment);
        var peakTileCount = hasSceneSets
            ? alignedResidentCount + maxSceneTileCount + pagedBufferTiles
            : hasBankedPaging
                ? alignedResidentCount + residentSpillCount + relativePagedAssets.Max(asset => asset.SlotTiles)
                : hasDoubleBufferedPaging
                    ? alignedResidentCount + pagedBufferTiles
                    : residentTileCount;

        var alignedFirst = AlignUp(target.FirstTile, target.TileAlignment);
        var peakWindowSpan = hasSceneSets
            ? target.SceneFirstTile is { } fixedSceneStart
                ? Math.Max(alignedResidentCount, fixedSceneStart + maxSceneTileCount - alignedFirst) + pagedBufferTiles
                : alignedResidentCount + target.SceneGapTiles + maxSceneTileCount + pagedBufferTiles
            : hasDoubleBufferedPaging
                ? alignedResidentCount + target.SceneGapTiles + pagedBufferTiles
                : residentTileCount + target.SceneGapTiles;

        var exceedsSplitPeak = target.MaxSplitPeakTiles is { } splitPeak && peakWindowSpan > splitPeak;
        var usesSplitWindow = target.PreferredSplitEnd is not null
            && (alignedFirst + peakWindowSpan > target.MaxTiles || exceedsSplitPeak);
        var effectiveLimit = (usesSplitWindow || exceedsSplitPeak) && target.MaxSplitPeakTiles is { } splitLimit
            ? Math.Min(target.MaxTiles, splitLimit)
            : target.MaxTiles;
        var splitEnd = target.PreferredSplitEnd is { } preferredSplitEnd
            ? target.MaxSplitPeakTiles is { } splitCeiling
                ? Math.Min(preferredSplitEnd, splitCeiling)
                : preferredSplitEnd
            : 0;
        var windowFirstTile = usesSplitWindow
            ? AlignDown(Math.Max(0, splitEnd - peakWindowSpan), target.TileAlignment)
            : alignedFirst;

        var sceneWindowFirst = hasSceneSets || hasBankedPaging
            ? target.SceneFirstTile ?? AlignUp(windowFirstTile + residentTileCount + target.SceneGapTiles, target.TileAlignment)
            : AlignUp(windowFirstTile + residentTileCount + target.SceneGapTiles, target.TileAlignment);

        if (!hasSceneSets)
        {
            if (hasBankedPaging && residentSpillCount > 0 && sceneWindowFirst + residentSpillCount > effectiveLimit)
            {
                var spilledAssets = relativeAssets.Where(asset => asset.SpillsIntoSceneWindow).ToArray();
                return (null, new OverflowFailure(
                    target,
                    spilledAssets.Length > 0 ? spilledAssets : relativeAssets,
                    relativeAssets,
                    residentSpillCount,
                    sceneWindowFirst,
                    effectiveLimit,
                    target.SceneWindowDescription ?? target.WindowDescription,
                    SceneName: null,
                    overflowSuffix,
                    hasMultipleScenes));
            }

            var nonSceneLimit = effectiveLimit - target.SceneGapTiles;
            var staticPlusPaged = hasDoubleBufferedPaging ? alignedResidentCount + pagedBufferTiles : residentTileCount;
            if (!hasBankedPaging && windowFirstTile + staticPlusPaged > nonSceneLimit)
            {
                return (null, new OverflowFailure(
                    target,
                    relativeAssets,
                    relativeAssets,
                    staticPlusPaged,
                    windowFirstTile,
                    nonSceneLimit,
                    target.WindowDescription,
                    SceneName: null,
                    overflowSuffix,
                    hasMultipleScenes));
            }
        }
        else
        {
            var residentLimit = effectiveLimit - target.SceneGapTiles;
            var residentPlusPaged = hasDoubleBufferedPaging ? alignedResidentCount + pagedBufferTiles : residentTileCount;
            if (target.ResidentMaxTiles is null && windowFirstTile + residentPlusPaged > residentLimit)
            {
                var residentOnly = relativeAssets.Where(asset => !asset.IsSceneRelative).ToArray();
                return (null, new OverflowFailure(
                    target,
                    residentOnly.Length > 0 ? residentOnly : relativeAssets,
                    relativeAssets,
                    residentPlusPaged,
                    windowFirstTile,
                    residentLimit,
                    target.WindowDescription,
                    SceneName: null,
                    overflowSuffix,
                    hasMultipleScenes));
            }

            foreach (var scene in sceneOrder)
            {
                var blob = relativeSceneBlobs[scene];
                if (sceneWindowFirst + blob.TileCount + pagedBufferTiles > effectiveLimit)
                {
                    var sceneCandidates = relativeAssets
                        .Where(asset => (asset.Residency == SpriteResidency.Scene
                                && asset.Scenes.Contains(scene, StringComparer.Ordinal))
                            || asset.SpillsIntoSceneWindow)
                        .ToArray();
                    var displayName = sceneDisplayNames is not null && sceneDisplayNames.TryGetValue(scene, out var name)
                        ? name
                        : scene;
                    return (null, new OverflowFailure(
                        target,
                        sceneCandidates.Length > 0 ? sceneCandidates : relativeAssets,
                        relativeAssets,
                        blob.TileCount + pagedBufferTiles,
                        sceneWindowFirst,
                        effectiveLimit,
                        target.SceneWindowDescription ?? target.WindowDescription,
                        displayName,
                        overflowSuffix,
                        hasMultipleScenes));
                }
            }
        }

        // Materialize paged assets with final absolute tile indices / double-buffer bases.
        var nextPagedBufferTile = AlignUp(
            hasSceneSets
                ? sceneWindowFirst + maxSceneTileCount
                : windowFirstTile + alignedResidentCount + target.SceneGapTiles,
            target.TileAlignment);
        var bufferFirstBySymbol = new Dictionary<string, int>(relativePagedAssets.Count, StringComparer.Ordinal);
        var plannedPagedAssets = new List<PlannedPagedSpriteAsset>(relativePagedAssets.Count);
        foreach (var relativePaged in relativePagedAssets)
        {
            if (hasDoubleBufferedPaging)
            {
                var bufferFirst = nextPagedBufferTile;
                nextPagedBufferTile += relativePaged.SlotTiles * 2 * relativePaged.InstanceCount;
                bufferFirstBySymbol[relativePaged.Symbol] = bufferFirst;

                var slotFrames = new PlannedPagedSpriteFrame[relativePaged.Frames.Count];
                for (var f = 0; f < relativePaged.Frames.Count; f++)
                {
                    var frame = relativePaged.Frames[f];
                    var slotTiles = new PlacedSpriteTile[frame.Tiles.Length];
                    for (var t = 0; t < frame.Tiles.Length; t++)
                    {
                        var tile = frame.Tiles[t];
                        slotTiles[t] = new PlacedSpriteTile(tile.Index, tile.Flip);
                    }

                    slotFrames[f] = new PlannedPagedSpriteFrame(0, slotTiles);
                }

                plannedPagedAssets.Add(new PlannedPagedSpriteAsset(
                    relativePaged.Symbol,
                    relativePaged.Name,
                    relativePaged.SourcePath,
                    relativePaged.SlotTiles,
                    relativePaged.StoredTileCount,
                    slotFrames,
                    Banks: [],
                    relativePaged.Scenes,
                    BufferFirstTile: bufferFirst,
                    InstanceCount: relativePaged.InstanceCount));
                continue;
            }

            var plannedFrames = new PlannedPagedSpriteFrame[relativePaged.Frames.Count];
            for (var f = 0; f < relativePaged.Frames.Count; f++)
            {
                var frame = relativePaged.Frames[f];
                var shiftedFrameTiles = new PlacedSpriteTile[frame.Tiles.Length];
                for (var t = 0; t < frame.Tiles.Length; t++)
                {
                    var tile = frame.Tiles[t];
                    var tileBase = tile.IsSceneRelative ? sceneWindowFirst : windowFirstTile;
                    shiftedFrameTiles[t] = new PlacedSpriteTile(tileBase + tile.Index, tile.Flip);
                }

                plannedFrames[f] = new PlannedPagedSpriteFrame(frame.BankIndex, shiftedFrameTiles);
            }

            var plannedBanks = relativePaged.Banks
                .Select(bank => new PlannedPagedSpriteBank(bank.BankIndex, windowFirstTile, bank.TileCount, bank.TileData))
                .ToArray();

            plannedPagedAssets.Add(new PlannedPagedSpriteAsset(
                relativePaged.Symbol,
                relativePaged.Name,
                relativePaged.SourcePath,
                relativePaged.SlotTiles,
                relativePaged.StoredTileCount,
                plannedFrames,
                plannedBanks,
                relativePaged.Scenes));
        }

        var planned = new PlannedSpriteTileAsset[relativeAssets.Count];
        for (var i = 0; i < relativeAssets.Count; i++)
        {
            var relative = relativeAssets[i];
            var assetBufferFirst = 0;
            var isDoubleBufferedAsset = hasDoubleBufferedPaging
                && relative.Residency == SpriteResidency.Paged
                && bufferFirstBySymbol.TryGetValue(relative.Symbol, out assetBufferFirst);

            var shifted = new PlacedSpriteTile[relative.Tiles.Length];
            for (var t = 0; t < relative.Tiles.Length; t++)
            {
                var tile = relative.Tiles[t];
                var baseTile = isDoubleBufferedAsset
                    ? assetBufferFirst
                    : tile.IsSceneRelative ? sceneWindowFirst : windowFirstTile;
                shifted[t] = new PlacedSpriteTile(baseTile + tile.Index, tile.Flip);
            }

            var assetBase = isDoubleBufferedAsset
                ? assetBufferFirst
                : relative.IsSceneRelative ? sceneWindowFirst : windowFirstTile;
            planned[i] = new PlannedSpriteTileAsset(
                relative.Symbol,
                relative.Name,
                relative.SourcePath,
                relative.Residency,
                assetBase + relative.FirstAddedUniqueTile,
                relative.UniqueTilesAdded,
                shifted,
                relative.Scenes,
                relative.KeptResidentBy);
        }

        var plannedScenes = new Dictionary<string, PlannedSceneSpriteTiles>(sceneOrder.Count, StringComparer.Ordinal);
        var distinctSceneSets = new List<PlannedSceneSpriteSet>();
        var setIndexByKey = new Dictionary<TileKey, int>();
        foreach (var scene in sceneOrder)
        {
            var blob = relativeSceneBlobs[scene];
            var setIndex = -1;
            if (blob.TileCount > 0)
            {
                var key = new TileKey(blob.TileData);
                if (!setIndexByKey.TryGetValue(key, out setIndex))
                {
                    setIndex = distinctSceneSets.Count;
                    setIndexByKey[key] = setIndex;
                    distinctSceneSets.Add(new PlannedSceneSpriteSet(setIndex, sceneWindowFirst, blob.TileCount, blob.TileData));
                }
            }

            plannedScenes[scene] = new PlannedSceneSpriteTiles(scene, setIndex, sceneWindowFirst, blob.TileCount, blob.TileData);
        }

        var pagedStoredTiles = 0;
        foreach (var paged in plannedPagedAssets)
        {
            if (hasDoubleBufferedPaging)
            {
                pagedStoredTiles += paged.StoredTileCount;
                continue;
            }

            for (var b = 0; b < paged.Banks.Count; b++)
            {
                pagedStoredTiles += b == 0
                    ? Math.Max(0, paged.Banks[b].TileCount - residentTileCount)
                    : paged.Banks[b].TileCount;
            }
        }

        var staticSpillStoredTiles = !hasSceneSets ? residentSpillCount : 0;
        var totalStoredTiles = residentTileCount + staticSpillStoredTiles + distinctSceneSets.Sum(set => set.TileCount) + pagedStoredTiles;

        return (new SpriteTilePlan(
            target,
            windowFirstTile,
            residentTileCount,
            residentSpillCount,
            sceneWindowFirst,
            peakTileCount,
            totalStoredTiles,
            usesSplitWindow,
            hasSceneSets,
            residentTileData,
            residentSpillTileData,
            planned,
            plannedPagedAssets,
            distinctSceneSets,
            plannedScenes,
            relativeAssets,
            relativePagedAssets,
            relativeSceneBlobs,
            sceneOrder,
            sceneDisplayNames,
            hasMultipleScenes), null);
    }

    private static void ThrowOverflow(OverflowFailure failure, string pagingHint)
    {
        if (failure.OverflowingPool.Count == 0)
        {
            throw new InternalCompilerError(
                $"Sprite tile window start ({failure.WindowFirstTile}) exceeds target '{failure.Target.Name}' limit ({failure.LimitTiles}) with zero sprite assets.");
        }

        var overflowing = failure.OverflowingPool.FirstOrDefault(asset => asset.UniqueTilesAdded > 0 && failure.WindowFirstTile + asset.EndUniqueTile > failure.LimitTiles)
            ?? failure.OverflowingPool[^1];
        var assetNames = string.Join(", ", failure.OverflowingPool.Select(asset => $"'{asset.Name}'"));
        var available = Math.Max(0, failure.LimitTiles - failure.WindowFirstTile);
        var windowDesc = failure.WindowDescription ?? $"the {failure.LimitTiles}-tile sprite pattern table";
        var fromClause = failure.WindowFirstTile > 0 ? $" from tile {failure.WindowFirstTile}" : string.Empty;
        var sceneClause = failure.SceneName is null ? string.Empty : $" in scene '{failure.SceneName}'";
        var note = failure.Target.OverflowNote ?? string.Empty;
        var suffix = failure.OverflowSuffix ?? string.Empty;
        var residentHint = FormatResidentOverflowDetails(failure.AllAssets, failure.HasMultipleScenes);
        var message =
            $"{failure.Target.Name} sprite assets {assetNames}{sceneClause} need {failure.NeededTiles} tiles{note}, exceeding the {available} available in {windowDesc}{fromClause}; '{overflowing.Name}' crosses the limit.{suffix}{residentHint}{pagingHint}";

        throw ResourceFiles.Error(overflowing.SourcePath, DiagnosticCodes.ResourceLimitExceeded, message);
    }

    private sealed record StaticPlacement(
        List<byte[]> ResidentTiles,
        Dictionary<TileKey, ResidentSlot>? ResidentIndexByTile,
        List<byte[]> StaticSpillSlots,
        Dictionary<string, List<byte[]?>> SceneSlots,
        int ResidentSpillCount,
        RelativeAsset[] RelativeByIndex,
        Dictionary<string, int> StaticUniqueTilesBySymbol);

    private static StaticPlacement PlaceStaticResidentsAndScenes(
        SpriteTileTarget target,
        IReadOnlyList<SpriteTileAssetInput> assets,
        HashSet<string>? pagedSet,
        bool hasSceneSets,
        IReadOnlyList<string> sceneOrder,
        bool hasBankedPaging,
        int residentWindowCapacity)
    {
        var sceneSlots = sceneOrder.ToDictionary(scene => scene, _ => new List<byte[]?>(), StringComparer.Ordinal);
        var staticSpillSlots = new List<byte[]>();
        var residentTiles = new List<byte[]>();
        var residentIndexByTile = target.Deduplication == SpriteTileDeduplication.None
            ? null
            : new Dictionary<TileKey, ResidentSlot>();
        var residentSpillCount = 0;
        var runTiles = SharedRunTiles(target);
        var relativeByIndex = new RelativeAsset[assets.Count];
        var staticUniqueTilesBySymbol = new Dictionary<string, int>(assets.Count, StringComparer.Ordinal);

        // Step 1: place all resident assets (or every non-paged asset when scene sets are disabled) in declaration order.
        // On targets with a fixed resident bank ceiling (NES MMC3 R0 = 128), resident tiles beyond the ceiling
        // spill into the opening slots of every scene's bank (or static R1 when single-scene banked paging is active).
        for (var index = 0; index < assets.Count; index++)
        {
            var asset = assets[index];
            if (pagedSet is not null && pagedSet.Contains(asset.Symbol))
            {
                continue;
            }

            if (hasSceneSets && asset.Residency == SpriteResidency.Scene && asset.Scenes is { Count: > 0 })
            {
                continue;
            }

            var rawCount = asset.TileData.Length / target.TileBytes;
            var placed = new RelativeTile[rawCount];
            var firstAdded = residentTiles.Count;
            var firstSpillAdded = int.MaxValue;
            var spilledEnd = 0;
            var uniqueAdded = 0;
            for (var i = 0; i < rawCount; i += runTiles)
            {
                var slice = asset.TileData.AsSpan(i * target.TileBytes, runTiles * target.TileBytes);
                var tile = PlaceResidentRun(
                    target,
                    residentTiles,
                    residentIndexByTile,
                    residentWindowCapacity,
                    hasBankedPaging,
                    sceneOrder,
                    sceneSlots,
                    staticSpillSlots,
                    ref residentSpillCount,
                    slice,
                    out var addedNew);
                PlaceRun(placed, i, runTiles, tile);
                if (addedNew)
                {
                    uniqueAdded += runTiles;
                    if (tile.IsSceneRelative)
                    {
                        firstSpillAdded = Math.Min(firstSpillAdded, tile.Index);
                        spilledEnd = Math.Max(spilledEnd, tile.Index + runTiles);
                    }
                }
            }

            var spilledIntoSceneWindow = spilledEnd > 0;
            staticUniqueTilesBySymbol[asset.Symbol] = uniqueAdded > 0 ? uniqueAdded : CountUniqueRawTiles(target, asset.TileData);
            relativeByIndex[index] = new RelativeAsset(
                asset.Symbol,
                asset.Name,
                asset.SourcePath,
                asset.Residency,
                IsSceneRelative: spilledIntoSceneWindow && firstAdded >= residentWindowCapacity,
                SpillsIntoSceneWindow: spilledIntoSceneWindow,
                FirstAddedUniqueTile: spilledIntoSceneWindow && firstAdded >= residentWindowCapacity ? firstSpillAdded : firstAdded,
                UniqueTilesAdded: uniqueAdded,
                EndUniqueTile: spilledIntoSceneWindow ? spilledEnd : residentTiles.Count,
                placed,
                asset.Scenes ?? [],
                asset.KeptResidentBy ?? []);
        }

        // Step 2: place scene-scoped non-paged assets (widest multi-scene sets first so shared assets stay aligned,
        // declaration order on ties; single-scene assets pack tightly and backfill gaps).
        var sceneAssetOrder = hasSceneSets
            ? Enumerable.Range(0, assets.Count)
                .Where(index =>
                    (pagedSet is null || !pagedSet.Contains(assets[index].Symbol))
                    && assets[index].Residency == SpriteResidency.Scene
                    && assets[index].Scenes is { Count: > 0 })
                .OrderByDescending(index => assets[index].Scenes!.Count)
                .ThenBy(index => index)
                .ToArray()
            : [];

        foreach (var index in sceneAssetOrder)
        {
            var asset = assets[index];
            var assetScenes = asset.Scenes!;
            var rawCount = asset.TileData.Length / target.TileBytes;
            var placed = new RelativeTile[rawCount];
            var firstSceneSlot = int.MaxValue;
            var maxSceneEnd = 0;
            var sceneSlotsAdded = 0;

            if (target.Deduplication == SpriteTileDeduplication.None)
            {
                var rel = FindContiguousFreeOffset(sceneSlots, assetScenes, rawCount, target.TileAlignment);
                foreach (var scene in assetScenes)
                {
                    SetSlots(sceneSlots[scene], rel, TileSpanInScene(asset, scene, 0, rawCount, target.TileBytes), target.TileBytes);
                }

                PlaceRun(placed, 0, rawCount, new RelativeTile(IsSceneRelative: true, rel, SpriteTransform.None));
                firstSceneSlot = rel;
                maxSceneEnd = rel + rawCount;
                sceneSlotsAdded = rawCount;
            }
            else
            {
                for (var i = 0; i < rawCount; i += runTiles)
                {
                    if (TryMatchResident(target, residentIndexByTile!, asset, assetScenes, i, out var residentMatch))
                    {
                        PlaceRun(placed, i, runTiles, residentMatch);
                        continue;
                    }

                    if (TryMatchExistingSceneSlot(target, sceneSlots, asset, assetScenes, i, out var sceneMatch))
                    {
                        PlaceRun(placed, i, runTiles, new RelativeTile(IsSceneRelative: true, sceneMatch.TileIndex, sceneMatch.Flip));
                        firstSceneSlot = Math.Min(firstSceneSlot, sceneMatch.TileIndex);
                        maxSceneEnd = Math.Max(maxSceneEnd, sceneMatch.TileIndex + runTiles);
                        continue;
                    }

                    var slot = FindContiguousFreeOffset(sceneSlots, assetScenes, runTiles, runTiles);
                    foreach (var scene in assetScenes)
                    {
                        SetSlots(sceneSlots[scene], slot, TileSpanInScene(asset, scene, i, runTiles, target.TileBytes), target.TileBytes);
                    }

                    PlaceRun(placed, i, runTiles, new RelativeTile(IsSceneRelative: true, slot, SpriteTransform.None));
                    firstSceneSlot = Math.Min(firstSceneSlot, slot);
                    maxSceneEnd = Math.Max(maxSceneEnd, slot + runTiles);
                    sceneSlotsAdded += runTiles;
                }

                if (firstSceneSlot == int.MaxValue)
                {
                    firstSceneSlot = 0;
                }
            }

            staticUniqueTilesBySymbol[asset.Symbol] = sceneSlotsAdded > 0 ? sceneSlotsAdded : CountUniqueRawTiles(target, asset.TileData);
            relativeByIndex[index] = new RelativeAsset(
                asset.Symbol,
                asset.Name,
                asset.SourcePath,
                asset.Residency,
                IsSceneRelative: maxSceneEnd > 0,
                SpillsIntoSceneWindow: maxSceneEnd > 0,
                FirstAddedUniqueTile: firstSceneSlot,
                UniqueTilesAdded: sceneSlotsAdded,
                EndUniqueTile: maxSceneEnd,
                placed,
                assetScenes,
                asset.KeptResidentBy ?? []);
        }

        return new StaticPlacement(
            residentTiles,
            residentIndexByTile,
            staticSpillSlots,
            sceneSlots,
            residentSpillCount,
            relativeByIndex,
            staticUniqueTilesBySymbol);
    }

    private static int SceneSlotTileCount(List<byte[]?> slots, int tileAlignment)
    {
        var lastOccupied = slots.Count - 1;
        while (lastOccupied >= 0 && slots[lastOccupied] is null)
        {
            lastOccupied--;
        }

        return lastOccupied < 0 ? 0 : AlignUp(lastOccupied + 1, tileAlignment);
    }

    private static IReadOnlyList<PagedCandidate> RankPagedCandidates(
        SpriteTileTarget target,
        IReadOnlyList<SpriteTileAssetInput> assets,
        IReadOnlyDictionary<string, int> staticUniqueTilesBySymbol)
    {
        var candidates = new List<PagedCandidate>();
        var isDoubleBuffered = target.PagingMode == SpritePagingMode.DoubleBufferedSlot;
        var alignedFirst = AlignUp(target.FirstTile, target.TileAlignment);
        var windowCapacity = isDoubleBuffered
            ? Math.Max(0, Math.Min(target.MaxTiles, target.MaxSplitPeakTiles ?? target.MaxTiles) - target.SceneGapTiles)
            : (target.ResidentMaxTiles ?? target.MaxTiles) - alignedFirst;
        var maxInstances = isDoubleBuffered ? target.MaxInstancesPerPagedAsset : 1;

        for (var index = 0; index < assets.Count; index++)
        {
            var asset = assets[index];
            if (!asset.Pageable || asset.FrameSlices is not { Count: > 1 } slices)
            {
                continue;
            }

            if (asset.MaxConcurrentInstances == int.MaxValue || asset.MaxConcurrentInstances > maxInstances)
            {
                continue;
            }

            var instanceCount = Math.Max(1, asset.MaxConcurrentInstances);
            if (instanceCount > target.MaxPagedSlots)
            {
                continue;
            }

            if (!TryGetUniformPagedTileData(asset, out _))
            {
                continue;
            }

            var maxFrameTiles = AlignUp(slices.Max(slice => slice.TileCount), target.TileAlignment);
            var slotCostLong = isDoubleBuffered ? (long)maxFrameTiles * 2 * instanceCount : maxFrameTiles;
            if (maxFrameTiles <= 0 || slotCostLong > windowCapacity)
            {
                continue;
            }

            var slotCost = (int)slotCostLong;
            var staticTiles = staticUniqueTilesBySymbol.TryGetValue(asset.Symbol, out var measured)
                ? measured
                : CountUniqueRawTiles(target, asset.TileData);
            if (staticTiles <= slotCost)
            {
                continue;
            }

            candidates.Add(new PagedCandidate(asset.Symbol, asset.Name, index, staticTiles, staticTiles - slotCost, instanceCount));
        }

        return candidates
            .OrderBy(candidate => candidate.InstanceCount > 1)
            .ThenByDescending(candidate => candidate.NetSavings)
            .ThenBy(candidate => candidate.DeclarationIndex)
            .ToArray();
    }

    private static string FormatPagingRefusalHint(
        SpriteTileTarget target,
        IReadOnlyList<SpriteTileAssetInput> assets,
        IReadOnlyList<string> pagedSymbols,
        IReadOnlyList<PagedCandidate> remainingCandidates,
        IReadOnlyDictionary<string, int> staticUniqueTilesBySymbol,
        IReadOnlyList<RelativeAsset> overflowingPool)
    {
        if (target.PagingMode == SpritePagingMode.None)
        {
            return string.Empty;
        }

        var poolSymbols = overflowingPool.Select(asset => asset.Symbol).ToHashSet(StringComparer.Ordinal);
        var pagedSet = pagedSymbols.ToHashSet(StringComparer.Ordinal);
        var maxInstances = target.PagingMode == SpritePagingMode.DoubleBufferedSlot ? target.MaxInstancesPerPagedAsset : 1;

        // 1. Report the largest multi-instance asset in the overflowing pool that could not be paged.
        var multiInstanceBlocker = assets
            .Where(asset =>
                poolSymbols.Contains(asset.Symbol)
                && !pagedSet.Contains(asset.Symbol)
                && asset is { Pageable: true, FrameSlices.Count: > 1 }
                && (asset.MaxConcurrentInstances == int.MaxValue || asset.MaxConcurrentInstances > maxInstances))
            .OrderByDescending(asset => staticUniqueTilesBySymbol.GetValueOrDefault(asset.Symbol, asset.TileData.Length / target.TileBytes))
            .FirstOrDefault();
        if (multiInstanceBlocker is not null)
        {
            var tiles = staticUniqueTilesBySymbol.GetValueOrDefault(
                multiInstanceBlocker.Symbol,
                multiInstanceBlocker.TileData.Length / target.TileBytes);
            var instanceClause = multiInstanceBlocker.MaxConcurrentInstances == int.MaxValue
                ? "in an uncounted loop"
                : $"up to {multiInstanceBlocker.MaxConcurrentInstances} times per frame";
            var location = multiInstanceBlocker.MultiInstanceDraws is { Count: > 0 } draws
                ? $" at {draws[0].Format()}"
                : string.Empty;
            var requirement = maxInstances == 1
                ? $"paging requires a single-owner draw on {target.Name}"
                : multiInstanceBlocker.MaxConcurrentInstances == int.MaxValue
                    ? $"paging requires a bounded concurrent instance count on {target.Name}"
                    : $"paging supports at most {maxInstances} concurrent instances on {target.Name}";
            return $" Cannot page '{multiInstanceBlocker.Name}' ({tiles} tiles) because it is drawn {instanceClause}{location}; {requirement}.";
        }

        // 2. Report when additional candidates exceeded MaxPagedAssets.
        var unpagedCandidate = remainingCandidates.FirstOrDefault(candidate => poolSymbols.Contains(candidate.Symbol))
            ?? remainingCandidates.FirstOrDefault();
        if (unpagedCandidate is not null && pagedSymbols.Count >= target.MaxPagedAssets)
        {
            var unit = target.MaxPagedAssets == 1 ? "asset" : "assets";
            return $" Cannot page additional single-owner asset '{unpagedCandidate.Name}' ({unpagedCandidate.StaticTiles} tiles): {target.Name} supports at most {target.MaxPagedAssets} paged sprite {unit} at a time.";
        }

        return string.Empty;
    }

    private static (RelativeAsset Asset, RelativePagedAsset Paged) PackDoubleBufferedPagedAsset(
        SpriteTileTarget target,
        SpriteTileAssetInput asset)
    {
        var slices = asset.FrameSlices!;
        _ = TryGetUniformPagedTileData(asset, out var sourceBytes);
        var rawCount = sourceBytes.Length / target.TileBytes;
        var placedAll = new RelativeTile[rawCount];
        var maxFrameTiles = AlignUp(slices.Max(slice => slice.TileCount), target.TileAlignment);
        var instanceCount = Math.Max(1, asset.MaxConcurrentInstances);

        var frames = new List<RelativePagedFrame>(slices.Count);
        var storedTiles = 0;
        for (var f = 0; f < slices.Count; f++)
        {
            var slice = slices[f];
            var frameTiles = new RelativeTile[slice.TileCount];
            for (var i = 0; i < slice.TileCount; i++)
            {
                var placedTile = new RelativeTile(IsSceneRelative: false, i, SpriteTransform.None);
                frameTiles[i] = placedTile;
                placedAll[slice.FirstTile + i] = placedTile;
            }

            storedTiles += slice.TileCount;
            frames.Add(new RelativePagedFrame(BankIndex: 0, frameTiles));
        }

        var relativeAsset = new RelativeAsset(
            asset.Symbol,
            asset.Name,
            asset.SourcePath,
            SpriteResidency.Paged,
            IsSceneRelative: false,
            SpillsIntoSceneWindow: false,
            FirstAddedUniqueTile: 0,
            UniqueTilesAdded: storedTiles,
            EndUniqueTile: maxFrameTiles * 2 * instanceCount,
            placedAll,
            asset.Scenes ?? [],
            asset.KeptResidentBy ?? []);

        var relativePaged = new RelativePagedAsset(
            asset.Symbol,
            asset.Name,
            asset.SourcePath,
            SlotTiles: maxFrameTiles,
            StoredTileCount: storedTiles,
            frames,
            Banks: [],
            asset.Scenes,
            InstanceCount: instanceCount);

        return (relativeAsset, relativePaged);
    }

    private static (RelativeAsset Asset, RelativePagedAsset Paged) PackBankedPagedAsset(
        SpriteTileTarget target,
        SpriteTileAssetInput asset,
        List<byte[]> residentTiles,
        Dictionary<TileKey, ResidentSlot>? residentIndexByTile,
        int alignedFirst)
    {
        var slices = asset.FrameSlices!;
        _ = TryGetUniformPagedTileData(asset, out var sourceBytes);
        var rawCount = sourceBytes.Length / target.TileBytes;
        var placedAll = new RelativeTile[rawCount];
        var bankMax = (target.ResidentMaxTiles ?? target.MaxTiles) - alignedFirst;
        var slotCapacity = bankMax - residentTiles.Count;
        var maxFrameTiles = AlignUp(slices.Max(slice => slice.TileCount), target.TileAlignment);

        var banks = new List<RelativePagedBank>();
        var frames = new List<RelativePagedFrame>(slices.Count);
        var currentExtraTiles = new List<byte[]>();
        var currentBankLookup = target.Deduplication == SpriteTileDeduplication.None
            ? null
            : new Dictionary<TileKey, int>();
        var storedUniqueTiles = 0;

        void SealCurrentBank()
        {
            var bankTiles = new List<byte[]>(residentTiles.Count + currentExtraTiles.Count);
            bankTiles.AddRange(residentTiles);
            bankTiles.AddRange(currentExtraTiles);
            banks.Add(new RelativePagedBank(banks.Count, bankTiles.Count, PackTiles(bankTiles, target.TileBytes)));
            storedUniqueTiles += currentExtraTiles.Count;
            currentExtraTiles.Clear();
            currentBankLookup?.Clear();
        }

        for (var f = 0; f < slices.Count; f++)
        {
            var slice = slices[f];
            var newNeeded = CountNewTilesForBankedFrame(target, sourceBytes, slice, residentIndexByTile, currentBankLookup);
            if (currentExtraTiles.Count > 0 && currentExtraTiles.Count + newNeeded > slotCapacity)
            {
                SealCurrentBank();
            }

            var bankIndex = banks.Count;
            var frameTiles = new RelativeTile[slice.TileCount];
            for (var i = 0; i < slice.TileCount; i++)
            {
                var rawIndex = slice.FirstTile + i;
                var tileSpan = sourceBytes.AsSpan(rawIndex * target.TileBytes, target.TileBytes);
                RelativeTile placedTile;
                if (TryLookupResidentTile(target, residentIndexByTile, tileSpan, out var residentMatch))
                {
                    placedTile = residentMatch;
                }
                else if (TryLookupBankTile(target, currentBankLookup, tileSpan, out var bankMatch))
                {
                    placedTile = new RelativeTile(IsSceneRelative: false, residentTiles.Count + bankMatch.TileIndex, bankMatch.Flip);
                }
                else
                {
                    var extraIndex = currentExtraTiles.Count;
                    var bytes = tileSpan.ToArray();
                    currentExtraTiles.Add(bytes);
                    currentBankLookup?.TryAdd(new TileKey(bytes), extraIndex);
                    placedTile = new RelativeTile(IsSceneRelative: false, residentTiles.Count + extraIndex, SpriteTransform.None);
                }

                frameTiles[i] = placedTile;
                placedAll[rawIndex] = placedTile;
            }

            frames.Add(new RelativePagedFrame(bankIndex, frameTiles));
        }

        if (currentExtraTiles.Count > 0 || banks.Count == 0)
        {
            SealCurrentBank();
        }

        var relativeAsset = new RelativeAsset(
            asset.Symbol,
            asset.Name,
            asset.SourcePath,
            SpriteResidency.Paged,
            IsSceneRelative: false,
            SpillsIntoSceneWindow: false,
            FirstAddedUniqueTile: residentTiles.Count,
            UniqueTilesAdded: storedUniqueTiles,
            EndUniqueTile: residentTiles.Count + maxFrameTiles,
            placedAll,
            asset.Scenes ?? [],
            asset.KeptResidentBy ?? []);

        var relativePaged = new RelativePagedAsset(
            asset.Symbol,
            asset.Name,
            asset.SourcePath,
            SlotTiles: maxFrameTiles,
            StoredTileCount: storedUniqueTiles,
            frames,
            banks,
            asset.Scenes);

        return (relativeAsset, relativePaged);
    }

    private static int CountNewTilesForBankedFrame(
        SpriteTileTarget target,
        byte[] sourceBytes,
        SpriteTileFrameSlice slice,
        Dictionary<TileKey, ResidentSlot>? residentIndexByTile,
        Dictionary<TileKey, int>? currentBankLookup)
    {
        if (target.Deduplication == SpriteTileDeduplication.None)
        {
            return slice.TileCount;
        }

        var added = new Dictionary<TileKey, int>();
        var count = 0;
        for (var i = 0; i < slice.TileCount; i++)
        {
            var tileSpan = sourceBytes.AsSpan((slice.FirstTile + i) * target.TileBytes, target.TileBytes);
            if (TryLookupResidentTile(target, residentIndexByTile, tileSpan, out _)
                || TryLookupBankTile(target, currentBankLookup, tileSpan, out _)
                || TryLookupBankTile(target, added, tileSpan, out _))
            {
                continue;
            }

            added.TryAdd(new TileKey(tileSpan.ToArray()), count++);
        }

        return count;
    }

    private static bool TryLookupBankTile(
        SpriteTileTarget target,
        Dictionary<TileKey, int>? lookup,
        ReadOnlySpan<byte> slice,
        out PlacedSpriteTile match)
    {
        if (lookup is null || target.Deduplication == SpriteTileDeduplication.None)
        {
            match = default;
            return false;
        }

        var flips = target.Deduplication == SpriteTileDeduplication.FlipAware ? FlipOrderWithNone : [SpriteTransform.None];
        foreach (var flip in flips)
        {
            var candidate = flip == SpriteTransform.None ? slice.ToArray() : target.TransformTile!(slice, flip);
            if (lookup.TryGetValue(new TileKey(candidate), out var index))
            {
                match = new PlacedSpriteTile(index, flip);
                return true;
            }
        }

        match = default;
        return false;
    }

    private static bool TryGetUniformPagedTileData(SpriteTileAssetInput asset, out byte[] tileData)
    {
        if (asset.TileDataByScene is not { Count: > 0 } byScene || asset.Scenes is not { Count: > 0 } scenes)
        {
            tileData = asset.TileData;
            return true;
        }

        byte[]? first = null;
        foreach (var scene in scenes)
        {
            var data = byScene.TryGetValue(scene, out var sceneBytes) ? sceneBytes : asset.TileData;
            if (first is null)
            {
                first = data;
            }
            else if (!first.AsSpan().SequenceEqual(data))
            {
                tileData = [];
                return false;
            }
        }

        tileData = first ?? asset.TileData;
        return true;
    }

    private static int CountUniqueRawTiles(SpriteTileTarget target, byte[] tileData)
    {
        var rawCount = tileData.Length / target.TileBytes;
        if (target.Deduplication == SpriteTileDeduplication.None)
        {
            return rawCount;
        }

        var seen = new Dictionary<TileKey, int>();
        var runBytes = SharedRunTiles(target) * target.TileBytes;
        for (var offset = 0; offset < tileData.Length; offset += runBytes)
        {
            var span = tileData.AsSpan(offset, runBytes);
            if (!TryLookupBankTile(target, seen, span, out _))
            {
                seen.TryAdd(new TileKey(span.ToArray()), seen.Count);
            }
        }

        return seen.Count * SharedRunTiles(target);
    }

    private static int FindAssetIndex(IReadOnlyList<SpriteTileAssetInput> assets, string symbol)
    {
        for (var i = 0; i < assets.Count; i++)
        {
            if (string.Equals(assets[i].Symbol, symbol, StringComparison.Ordinal))
            {
                return i;
            }
        }

        throw new InternalCompilerError($"Sprite tile plan could not locate paged asset '{symbol}'.");
    }

    private static void ValidateAssetData(SpriteTileAssetInput asset, int tileBytes, int runTiles)
    {
        if (asset.TileData.Length % tileBytes != 0)
        {
            throw new InternalCompilerError(
                $"Sprite asset '{asset.Name}' tile data length ({asset.TileData.Length}) is not a multiple of {tileBytes} bytes.");
        }

        var rawCount = asset.TileData.Length / tileBytes;
        if (rawCount % runTiles != 0)
        {
            throw new InternalCompilerError($"Sprite asset '{asset.Name}' stores {rawCount} tiles, which its target shares {runTiles} at a time.");
        }

        if (asset.FrameSlices is { } slices)
        {
            foreach (var slice in slices)
            {
                if (slice.FirstTile < 0 || slice.TileCount < 0 || slice.FirstTile + slice.TileCount > rawCount)
                {
                    throw new InternalCompilerError(
                        $"Sprite asset '{asset.Name}' frame slice [{slice.FirstTile}..{slice.FirstTile + slice.TileCount}) exceeds its {rawCount} raw tiles.");
                }
            }
        }

        if (asset.TileDataByScene is { } byScene)
        {
            foreach (var (scene, data) in byScene)
            {
                if (data.Length != asset.TileData.Length)
                {
                    throw new InternalCompilerError(
                        $"Sprite asset '{asset.Name}' scene '{scene}' tile data length ({data.Length}) differs from base length ({asset.TileData.Length}).");
                }
            }
        }
    }

    private static IReadOnlyList<string> BuildSceneOrder(
        IReadOnlyList<string>? declaredScenes,
        IReadOnlyList<SpriteTileAssetInput> assets,
        HashSet<string>? pagedSet)
    {
        var order = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (declaredScenes is not null)
        {
            foreach (var scene in declaredScenes)
            {
                if (seen.Add(scene))
                {
                    order.Add(scene);
                }
            }
        }

        foreach (var asset in assets)
        {
            if ((pagedSet is null || !pagedSet.Contains(asset.Symbol))
                && asset.Residency == SpriteResidency.Scene
                && asset.Scenes is { } scenes)
            {
                foreach (var scene in scenes)
                {
                    if (seen.Add(scene))
                    {
                        order.Add(scene);
                    }
                }
            }
        }

        return order;
    }

    // How many tiles are shared, and placed, together: the pair a Game Boy 8x16 piece shows.
    private static int SharedRunTiles(SpriteTileTarget target) =>
        target.Deduplication == SpriteTileDeduplication.None ? 1 : target.TileAlignment;

    private static void PlaceRun(RelativeTile[] placed, int first, int tileCount, RelativeTile tile)
    {
        for (var i = 0; i < tileCount; i++)
        {
            placed[first + i] = tile with { Index = tile.Index + i };
        }
    }

    private static ReadOnlySpan<byte> TileSpanInScene(SpriteTileAssetInput asset, string scene, int tileIndex, int tileCount, int tileBytes)
    {
        var source = asset.TileDataByScene is { } byScene && byScene.TryGetValue(scene, out var sceneData)
            ? sceneData
            : asset.TileData;
        return source.AsSpan(tileIndex * tileBytes, tileCount * tileBytes);
    }

    private static int FindContiguousFreeOffset(
        Dictionary<string, List<byte[]?>> sceneSlots,
        IReadOnlyList<string> assetScenes,
        int count,
        int alignment)
    {
        for (var rel = 0; ; rel += alignment)
        {
            var fits = true;
            foreach (var scene in assetScenes)
            {
                var slots = sceneSlots[scene];
                for (var i = 0; i < count; i++)
                {
                    if (rel + i < slots.Count && slots[rel + i] is not null)
                    {
                        fits = false;
                        break;
                    }
                }

                if (!fits)
                {
                    break;
                }
            }

            if (fits)
            {
                return rel;
            }
        }
    }

    private static void SetSlots(List<byte[]?> slots, int index, ReadOnlySpan<byte> tiles, int tileBytes)
    {
        var end = index + tiles.Length / tileBytes;
        while (slots.Count < end)
        {
            slots.Add(null);
        }

        for (var slot = index; slot < end; slot++)
        {
            slots[slot] = tiles.Slice((slot - index) * tileBytes, tileBytes).ToArray();
        }
    }

    // Whether the occupied slots from `index` hold these tiles.
    private static bool SlotsHold(List<byte[]?> slots, int index, ReadOnlySpan<byte> tiles, int tileBytes)
    {
        for (var offset = 0; offset < tiles.Length; offset += tileBytes)
        {
            if (!slots[index + offset / tileBytes].AsSpan().SequenceEqual(tiles.Slice(offset, tileBytes)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryLookupResidentTile(
        SpriteTileTarget target,
        Dictionary<TileKey, ResidentSlot>? residentIndexByTile,
        ReadOnlySpan<byte> slice,
        out RelativeTile match)
    {
        if (target.Deduplication == SpriteTileDeduplication.None)
        {
            match = default;
            return false;
        }

        if (target.Deduplication is not (SpriteTileDeduplication.Exact or SpriteTileDeduplication.FlipAware))
        {
            throw new InternalCompilerError($"Unsupported sprite tile deduplication mode '{target.Deduplication}'.");
        }

        var flips = target.Deduplication == SpriteTileDeduplication.FlipAware ? FlipOrderWithNone : [SpriteTransform.None];
        foreach (var flip in flips)
        {
            var candidate = flip == SpriteTransform.None ? slice.ToArray() : target.TransformTile!(slice, flip);
            if (residentIndexByTile!.TryGetValue(new TileKey(candidate), out var residentSlot))
            {
                match = new RelativeTile(residentSlot.IsSceneRelative, residentSlot.Index, flip);
                return true;
            }
        }

        match = default;
        return false;
    }

    private static bool TryMatchResident(
        SpriteTileTarget target,
        Dictionary<TileKey, ResidentSlot> residentIndexByTile,
        SpriteTileAssetInput asset,
        IReadOnlyList<string> assetScenes,
        int tileIndex,
        out RelativeTile match)
    {
        if (!TryLookupResidentTile(target, residentIndexByTile, TileSpanInScene(asset, assetScenes[0], tileIndex, SharedRunTiles(target), target.TileBytes), out var first))
        {
            match = default;
            return false;
        }

        for (var i = 1; i < assetScenes.Count; i++)
        {
            var slice = TileSpanInScene(asset, assetScenes[i], tileIndex, SharedRunTiles(target), target.TileBytes);
            var candidate = first.Flip == SpriteTransform.None ? slice.ToArray() : target.TransformTile!(slice, first.Flip);
            if (!residentIndexByTile.TryGetValue(new TileKey(candidate), out var other)
                || other.IsSceneRelative != first.IsSceneRelative
                || other.Index != first.Index)
            {
                match = default;
                return false;
            }
        }

        match = first;
        return true;
    }

    private static bool TryMatchExistingSceneSlot(
        SpriteTileTarget target,
        Dictionary<string, List<byte[]?>> sceneSlots,
        SpriteTileAssetInput asset,
        IReadOnlyList<string> assetScenes,
        int tileIndex,
        out PlacedSpriteTile match)
    {
        var runTiles = SharedRunTiles(target);
        var maxSlots = 0;
        foreach (var scene in assetScenes)
        {
            maxSlots = Math.Max(maxSlots, sceneSlots[scene].Count);
        }

        var flips = target.Deduplication == SpriteTileDeduplication.FlipAware ? FlipOrderWithNone : [SpriteTransform.None];
        foreach (var flip in flips)
        {
            for (var slot = 0; slot < maxSlots; slot += runTiles)
            {
                var matchedAnyOccupied = false;
                var compatible = true;
                foreach (var scene in assetScenes)
                {
                    var slots = sceneSlots[scene];
                    if (slot >= slots.Count || slots[slot] is null)
                    {
                        continue;
                    }

                    var slice = TileSpanInScene(asset, scene, tileIndex, runTiles, target.TileBytes);
                    var candidate = flip == SpriteTransform.None ? slice : target.TransformTile!(slice, flip);
                    if (!SlotsHold(slots, slot, candidate, target.TileBytes))
                    {
                        compatible = false;
                        break;
                    }

                    matchedAnyOccupied = true;
                }

                if (compatible && matchedAnyOccupied)
                {
                    foreach (var scene in assetScenes)
                    {
                        var slots = sceneSlots[scene];
                        if (slot < slots.Count && slots[slot] is not null)
                        {
                            continue;
                        }

                        var slice = TileSpanInScene(asset, scene, tileIndex, runTiles, target.TileBytes);
                        var candidate = flip == SpriteTransform.None ? slice.ToArray() : target.TransformTile!(slice, flip);
                        SetSlots(slots, slot, candidate, target.TileBytes);
                    }

                    match = new PlacedSpriteTile(slot, flip);
                    return true;
                }
            }
        }

        match = default;
        return false;
    }

    private static byte[] PackTiles(List<byte[]> tiles, int tileBytes)
    {
        var packed = new byte[tiles.Count * tileBytes];
        for (var i = 0; i < tiles.Count; i++)
        {
            tiles[i].CopyTo(packed, i * tileBytes);
        }

        return packed;
    }

    private int StoredTiles(PlannedSpriteTileAsset asset) =>
        pagedAssetsBySymbol.TryGetValue(asset.Symbol, out var paged) ? paged.StoredTileCount : CountAssetUniqueTiles(asset);

    private static int CountAssetUniqueTiles(PlannedSpriteTileAsset asset) =>
        asset.Tiles.Select(tile => tile.TileIndex).Distinct().Count();

    private static string ResidencyLabel(SpriteResidency residency) => residency switch
    {
        SpriteResidency.Resident => "resident",
        SpriteResidency.Scene => "scene",
        SpriteResidency.Paged => "paged",
        _ => throw new InternalCompilerError($"Unsupported sprite residency '{residency}'."),
    };

    private static RelativeTile PlaceResidentRun(
        SpriteTileTarget target,
        List<byte[]> residentTiles,
        Dictionary<TileKey, ResidentSlot>? indexByTile,
        int residentWindowCapacity,
        bool hasBankedPaging,
        IReadOnlyList<string> sceneOrder,
        Dictionary<string, List<byte[]?>> sceneSlots,
        List<byte[]> staticSpillSlots,
        ref int residentSpillCount,
        ReadOnlySpan<byte> slice,
        out bool addedNew)
    {
        if (TryLookupResidentTile(target, indexByTile, slice, out var existing))
        {
            addedNew = false;
            return existing;
        }

        var bytes = slice.ToArray();
        addedNew = true;
        if (residentTiles.Count < residentWindowCapacity || (!hasBankedPaging && sceneOrder.Count == 0))
        {
            var index = residentTiles.Count;
            SetSlots(residentTiles!, index, bytes, target.TileBytes);
            indexByTile?.TryAdd(new TileKey(bytes), new ResidentSlot(IsSceneRelative: false, index));
            return new RelativeTile(IsSceneRelative: false, index, SpriteTransform.None);
        }

        // Resident tiles past a fixed resident bank ceiling (e.g. NES MMC3 R0) occupy the same opening slots
        // in every scene's bank (or the static secondary bank when single-scene banked paging is active) so every
        // scene keeps them without runtime dispatch.
        var spillIndex = residentSpillCount;
        residentSpillCount += SharedRunTiles(target);
        if (sceneOrder.Count > 0)
        {
            foreach (var scene in sceneOrder)
            {
                SetSlots(sceneSlots[scene], spillIndex, bytes, target.TileBytes);
            }
        }
        else
        {
            SetSlots(staticSpillSlots!, spillIndex, bytes, target.TileBytes);
        }

        indexByTile?.TryAdd(new TileKey(bytes), new ResidentSlot(IsSceneRelative: true, spillIndex));
        return new RelativeTile(IsSceneRelative: true, spillIndex, SpriteTransform.None);
    }

    private static string FormatResidentOverflowDetails(IReadOnlyList<RelativeAsset> relativeAssets, bool hasMultipleScenes)
    {
        var residentWithDraws = relativeAssets
            .Where(asset => asset.Residency == SpriteResidency.Resident && asset.KeptResidentBy.Count > 0)
            .OrderByDescending(asset => asset.UniqueTilesAdded)
            .ThenByDescending(asset => asset.Tiles.Length)
            .Take(3)
            .ToArray();
        if (residentWithDraws.Length == 0)
        {
            return string.Empty;
        }

        var entries = residentWithDraws.Select(asset =>
        {
            var tiles = asset.UniqueTilesAdded > 0 ? asset.UniqueTilesAdded : asset.Tiles.Length;
            var unit = tiles == 1 ? "tile" : "tiles";
            var keptBy = asset.KeptResidentBy[0].Format();
            return $"'{asset.Name}' ({tiles} {unit}, kept resident by {keptBy})";
        });
        var sceneHint = hasMultipleScenes
            ? " Guard scene-specific draws with if (Scene.IsActive(...)) or spawn actors with pool.SpawnLayer(...) to move them out of resident art."
            : string.Empty;
        return $" Largest resident assets: {string.Join(", ", entries)}.{sceneHint}";
    }

    private static int AlignUp(int value, int alignment) =>
        alignment == 1 ? value : ((value + alignment - 1) / alignment) * alignment;

    private static int AlignDown(int value, int alignment) =>
        alignment == 1 ? value : (value / alignment) * alignment;

    private readonly record struct ResidentSlot(bool IsSceneRelative, int Index);

    private readonly record struct RelativeTile(bool IsSceneRelative, int Index, SpriteTransform Flip);

    private sealed record RelativeSceneBlob(int TileCount, byte[] TileData);

    private sealed record RelativePagedFrame(int BankIndex, RelativeTile[] Tiles);

    private sealed record RelativePagedBank(int BankIndex, int TileCount, byte[] TileData);

    private sealed record RelativePagedAsset(
        string Symbol,
        string Name,
        string SourcePath,
        int SlotTiles,
        int StoredTileCount,
        IReadOnlyList<RelativePagedFrame> Frames,
        IReadOnlyList<RelativePagedBank> Banks,
        IReadOnlyList<string>? Scenes,
        int InstanceCount = 1);

    private sealed record PagedCandidate(
        string Symbol,
        string Name,
        int DeclarationIndex,
        int StaticTiles,
        int NetSavings,
        int InstanceCount);

    private sealed record OverflowFailure(
        SpriteTileTarget Target,
        IReadOnlyList<RelativeAsset> OverflowingPool,
        IReadOnlyList<RelativeAsset> AllAssets,
        int NeededTiles,
        int WindowFirstTile,
        int LimitTiles,
        string? WindowDescription,
        string? SceneName,
        string? OverflowSuffix,
        bool HasMultipleScenes);

    private sealed record LayoutAttempt(
        SpriteTilePlan? Plan,
        OverflowFailure? Overflow,
        IReadOnlyDictionary<string, int> StaticUniqueTilesBySymbol);

    private sealed record RelativeAsset(
        string Symbol,
        string Name,
        string SourcePath,
        SpriteResidency Residency,
        bool IsSceneRelative,
        bool SpillsIntoSceneWindow,
        int FirstAddedUniqueTile,
        int UniqueTilesAdded,
        int EndUniqueTile,
        RelativeTile[] Tiles,
        IReadOnlyList<string> Scenes,
        IReadOnlyList<SpriteResidentDraw> KeptResidentBy);

    private readonly struct TileKey : IEquatable<TileKey>
    {
        private readonly byte[] bytes;
        private readonly int hash;

        public TileKey(byte[] bytes)
        {
            this.bytes = bytes;
            unchecked
            {
                var h = (int)2166136261;
                foreach (var b in bytes)
                {
                    h = (h ^ b) * 16777619;
                }

                hash = h;
            }
        }

        public bool Equals(TileKey other) => bytes.AsSpan().SequenceEqual(other.bytes);

        public override bool Equals(object? obj) => obj is TileKey other && Equals(other);

        public override int GetHashCode() => hash;
    }
}
