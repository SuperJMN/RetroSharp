namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.NES;
using RetroSharp.NES.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// Portable2D's sprites as the tenant of the NES's object pattern table (#4930): the library compiles the program's
/// sprite assets, keeps its animation clips, and plans the assets' tiles, residency, banks and hardware sprites; the
/// NES places their colours in its object palettes, their patterns in CHR, and reads back only where they lie. The
/// library's own draw, paged and RAM lowering read the plans here.
/// </summary>
internal sealed class Portable2DNesSpritePatterns : INesObjectPatterns
{
    private sealed record MaterializedAsset(string Symbol, NesCompiledSpriteAsset Asset);

    private readonly NesObjectPatternSetup setup;
    private readonly List<MaterializedAsset> entriesInLoadOrder = [];
    private readonly List<NesCompiledSpriteAsset> backgroundAssets = [];
    private readonly Dictionary<string, NesCompiledSpriteAsset> assets = [];
    private readonly Dictionary<string, NesCompiledSpriteAsset> assetsByDisplayName = [];
    private readonly Dictionary<string, int> logicalWidths = new(StringComparer.Ordinal);
    private readonly HashSet<string> ambiguousAssetNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SpriteAnimationClip> animationClips = [];
    private readonly IReadOnlySet<string> drawnSpriteIds;
    private readonly HashSet<string> recoloredResident = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (int Request, Dictionary<string, byte[]> Bytes)> perMapBytes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> bankPagesByArt = new(StringComparer.Ordinal);
    private IReadOnlyList<NesPaletteRequest>? paletteRequests;
    private IReadOnlyList<string> paletteMaps = [];
    private SpriteTilePlan tilePlan = SpriteTilePlan.Empty(TileTarget());
    private SpritePlacementPlan? placement;
    private byte[] backgroundPatterns = [];

    internal static SpriteDrawTarget SpriteTarget { get; } = new("NES", NesTarget.Capabilities.SpriteCount);
    private readonly Portable2DPlans plans;
    internal SdkSpriteEffectPalette Effects { get; private set; } = SdkSpriteEffectPalette.None;
    internal SdkKeptCells KeptCells { get; }

    internal Portable2DNesSpritePatterns(NesObjectPatternSetup setup, Portable2DPlans plans)
    {
        this.setup = setup;
        this.plans = plans;
        KeptCells = plans.KeptCells(NesTarget.Capabilities.ScreenTiles);
        drawnSpriteIds = plans.Program.ReachableOperations
            .Select(draw => draw.SpriteId)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var declaration in plans.Setup.TypedResources)
        {
            switch (declaration)
            {
                case SdkPluginSpriteAssetResourceDeclaration sprite:
                    ApplySpriteAsset(sprite);
                    break;
                case SdkPluginAnimationClipResourceDeclaration clip:
                    ApplyAnimationClip(clip.Handle.Symbol, SpriteAnimationClip.From(clip.Descriptor));
                    break;
            }
        }
    }

    /// <summary>The library's tenant among the NES's answers, which only a program compiled with the library has.</summary>
    internal static Portable2DNesSpritePatterns Of(INesObjectPatterns patterns) =>
        patterns as Portable2DNesSpritePatterns
        ?? throw new InternalCompilerError("The NES's object patterns are not Portable2D's: the program was built without the library's machine extension.");

    /// <summary>The audio operations the program calls (<see cref="SdkAudioOperationCollector.Collect"/>).</summary>
    internal IReadOnlyList<SdkAudioCall> AudioOperations() =>
        SdkAudioOperationCollector.Collect(setup.MainBlock, setup.Functions, setup.TargetIntrinsics, setup.ResourceDeclarations);

    /// <summary>The program's static setup, which the library's background setup walks.</summary>
    internal SdkStaticSetupPlan StaticSetup => plans.Setup;

    /// <summary>The scenes the program activates and where, which the library's background setup compiles.</summary>
    internal SdkWorldActivationProgram WorldActivation => plans.Program.WorldActivation;

    internal IReadOnlyDictionary<string, NesCompiledSpriteAsset> Assets => assets;

    internal IReadOnlyDictionary<string, NesCompiledSpriteAsset> AssetsByDisplayName => assetsByDisplayName;

    internal IReadOnlyDictionary<string, int> LogicalWidths => logicalWidths;

    internal IReadOnlyDictionary<string, SpriteAnimationClip> AnimationClips => animationClips;

    /// <summary>The unified Portable2D sprite tile and residency plan for this program (#4568).</summary>
    internal SpriteTilePlan TilePlan => tilePlan;

    /// <summary>Per-scene sprite residency classification and safe draw guards (#4569).</summary>
    internal SpriteResidencyPlan Residency => plans.Program.SpriteResidency;

    /// <summary>The sprites paged through MMC3 R0 banks (#4571).</summary>
    internal IReadOnlyList<PlannedPagedSpriteAsset> PagedAssets => tilePlan.PagedAssets;

    /// <summary>The hardware sprites of each draw, planned once for the whole program (#4563).</summary>
    internal SpritePlacementPlan Placement =>
        placement ?? throw new InternalCompilerError("The NES's sprite placement was read before the program's objects were planned.");

    /// <summary>The logical width of the sprite asset <paramref name="symbol"/> names.</summary>
    internal int LogicalWidth(string symbol) => SpriteTarget.Asset(logicalWidths, symbol);

    /// <summary>The 1 KiB CHR page of each frame of the paged sprite <paramref name="spriteId"/>, or null when it is not paged.</summary>
    internal byte[]? BankPages(string spriteId) => bankPagesByArt.GetValueOrDefault(spriteId);

    public IReadOnlyList<NesPaletteRequest> PaletteRequests => paletteRequests ??= PlanPaletteRequests();

    public IReadOnlyList<string> PaletteMaps
    {
        get
        {
            _ = PaletteRequests;
            return paletteMaps;
        }
    }

    public string MapName(string map) => Residency.SceneDisplayName(map);

    public void Recolor(int request, IReadOnlyList<IReadOnlyList<int>?> entryMaps, string? map)
    {
        var art = PaletteRequests[request].Art;
        var asset = assets[art];
        if (map is null)
        {
            // Every use of a resident asset takes the same entry maps, so its patterns are recolored once.
            if (recoloredResident.Add(art))
            {
                asset.MoveLayerEntries(entryMaps);
            }

            return;
        }

        if (!perMapBytes.TryGetValue(art, out var recolored))
        {
            recolored = (request, new Dictionary<string, byte[]>(StringComparer.Ordinal));
            perMapBytes[art] = recolored;
        }

        // The first use of a scene asset fixes its bytes in each scene.
        if (recolored.Request == request)
        {
            recolored.Bytes[map] = asset.TileDataWithMovedLayerEntries(entryMaps);
        }
    }

    public int? Value(TargetIntrinsicDescriptor intrinsic) => Effects.Value(intrinsic);
    public IReadOnlyList<Diagnostic> PaletteWarnings => Effects.Warnings;
    public bool RecolorsObjects => Effects.Free is not null;

    public void Place(NesBackgroundImage image)
    {
        var background = ((Portable2DNesImage)image).Runtime;
        // The background copy keeps the colours the palettes gave the art (ADR 0012).
        backgroundPatterns = backgroundAssets.SelectMany(asset => asset.TileData).ToArray();

        var residency = Residency;
        var hasMultipleScenes = residency.DeclaredScenes.Count > 1;
        var hasSceneSets = hasMultipleScenes
            && entriesInLoadOrder.Any(entry =>
                residency.Assets.TryGetValue(entry.Symbol, out var info)
                && info.Residency == SpriteResidency.Scene
                && info.Scenes.Count > 0);
        var inputs = entriesInLoadOrder
            .Select(entry =>
            {
                var info = residency.Assets.GetValueOrDefault(entry.Symbol);
                IReadOnlyDictionary<string, byte[]>? perScene = perMapBytes.TryGetValue(entry.Symbol, out var recolored)
                    ? recolored.Bytes
                    : null;
                return new SpriteTileAssetInput(
                    entry.Symbol,
                    entry.Asset.Name,
                    entry.Asset.SourcePath,
                    info?.Residency ?? SpriteResidency.Resident,
                    entry.Asset.TileData,
                    info?.Scenes,
                    info?.KeptResidentBy,
                    perScene,
                    entry.Asset.FrameTileSlices(),
                    info?.MaxConcurrentInstances ?? 1,
                    info?.MultiInstanceDraws);
            })
            .ToArray();
        tilePlan = SpriteTilePlan.Create(
            TileTarget(hasSceneSets),
            inputs,
            hasMultipleScenes: hasMultipleScenes,
            declaredScenes: residency.DeclaredScenes,
            sceneDisplayNames: residency.DeclaredScenes.ToDictionary(
                scene => scene,
                residency.SceneDisplayName,
                StringComparer.Ordinal));

        for (var i = 0; i < entriesInLoadOrder.Count; i++)
        {
            var entry = entriesInLoadOrder[i];
            var priorAsset = entry.Asset;
            var placedAsset = priorAsset.WithTilePlan(tilePlan.Asset(entry.Symbol));
            entriesInLoadOrder[i] = entry with { Asset = placedAsset };
            assets[entry.Symbol] = placedAsset;
            if (assetsByDisplayName.TryGetValue(placedAsset.Name, out var displayedAsset)
                && ReferenceEquals(displayedAsset, priorAsset))
            {
                assetsByDisplayName[placedAsset.Name] = placedAsset;
            }
        }

        Effects = StaticSetup.SpriteEffectPalette(plans.Program.ReachableOperations, NesTarget.Capabilities, setup.TargetIntrinsics.TargetName, background.SpritePalettes);
    }

    public int FirstTile => tilePlan.FirstTile;

    public int TileCount => tilePlan.PeakTileCount;

    public byte[] ResidentPatterns => tilePlan.ResidentTileData;

    public IReadOnlyList<byte[]> WindowSets => tilePlan.HasSceneSets
        ? tilePlan.DistinctSceneSets.Select(set => set.TileData).ToArray()
        : [];

    public int? WindowSetOf(string map) =>
        tilePlan.HasSceneSets && tilePlan.SceneOrEmpty(map).SetIndex is >= 0 and var index ? index : null;

    public byte[] SpillPatterns => tilePlan.HasSceneSets ? [] : tilePlan.ResidentSpillTileData;

    public IReadOnlyList<NesPatternBanks> BankedPatterns => tilePlan.PagedAssets
        .Select(paged => new NesPatternBanks(paged.Banks.Select(bank => bank.TileData).ToArray()))
        .ToArray();

    public void PlaceBanks(int index, IReadOnlyList<int> pages)
    {
        var paged = tilePlan.PagedAssets[index];
        if (pages.Any(page => page >= NesObjectPatternTable.BankPages))
        {
            throw ResourceFiles.Error(
                paged.SourcePath,
                DiagnosticCodes.ResourceLimitExceeded,
                $"NES paged sprite asset '{paged.Name}' requires {paged.Banks.Count} MMC3 R0 banks, exceeding the 256 KiB CHR bank-address range.");
        }

        bankPagesByArt[paged.Symbol] = paged.Frames.Select(frame => (byte)pages[frame.BankIndex]).ToArray();
    }

    public byte[] BackgroundPatterns => backgroundPatterns;

    public int BackgroundTileCount => backgroundAssets.Sum(asset => asset.TileCount);

    internal int PlanObjects(
        BlockSyntax mainBlock,
        ProgramFunctions functions,
        SharedBodyPlan sharedBodies)
    {
        (string Name, Func<SpriteTransform, IReadOnlyList<int>> FramePieces) Asset(string spriteId)
        {
            var asset = SpriteTarget.Asset(assets, spriteId);
            var counts = asset.Frames.Select(frame => frame.Pieces.Count).ToArray();
            return (asset.Name, _ => counts);
        }

        // A frame over budget has its own diagnostic before we assign slots across frames.
        RequireFrameBudgets();
        placement = SpritePlacementPlan.Create(
            mainBlock,
            functions,
            NesTarget.Capabilities,
            sharedBodies,
            Collection,
            SpriteTarget,
            Asset,
            plans.Program.FrameRegions,
            namesPassesByFirstSprite: false);
        return SpriteHidePlan.Create(SpriteTarget, placement.MaxEnd).End;
    }

    internal Sdk2DCollectionOptions Collection =>
        new(setup.TargetIntrinsics, setup.ResourceDeclarations) { SkipUnreachableStatements = true };

    internal Sdk2DFrameRegionSummary FrameRegions => plans.Program.FrameRegions;

    internal int RetainedOamBytes(IEnumerable<SpriteDraw> draws) =>
        // A draw in a counted loop keeps one band of its pieces per pass.
        draws.Sum(draw => SpriteTarget.Asset(assets, draw.SpriteId).Pieces.Count * 4 * (draw.Band?.Count ?? 1));

    // Every draw uses 8x8 objects.
    private static readonly SdkSpriteBudgetTarget BudgetTarget = new(
        SpriteSizeMode.Sprite8x8,
        NesTarget.Capabilities.ScreenPixels.Height);

    /// <summary>Requires that every frame's objects fit the NES's budgets (<see cref="Portable2DAnalysis.ValidateFrameBudgets"/>).</summary>
    private void RequireFrameBudgets() =>
        Portable2DAnalysis.ValidateFrameBudgets(
            NesTarget.Capabilities,
            draw => SdkSpriteBudget.Draw(BudgetTarget, draw, BudgetFrames(draw.SpriteId)),
            new Sdk2DCollectionOptions(setup.TargetIntrinsics, setup.ResourceDeclarations),
            plans.Program.FrameRegions);

    // The overlay layer's pieces are optional: they take sprites in the frame but not on a line.
    private IReadOnlyList<SdkSpriteBudgetFrame> BudgetFrames(string art) =>
        SpriteTarget.Asset(assets, art).Frames
            .Select(frame => new SdkSpriteBudgetFrame(frame.Pieces
                .Select(piece => new SdkSpriteBudgetPiece(piece.YOffset, piece.Optional))
                .ToArray()))
            .ToArray();

    public IReadOnlyList<Diagnostic> Warnings => entriesInLoadOrder
        .Select(entry => (entry.Asset.Name, ExtraPieces: entry.Asset.Frames.Max(frame => frame.Pieces.Count(piece => piece.PaletteSlotOffset > 0))))
        .Where(asset => asset.ExtraPieces > 0)
        .Select(asset => Diagnostics.ResourceWarning(
            asset.Name,
            DiagnosticCodes.AssetLimitation,
            $"NES sprite asset '{asset.Name}' uses a PNG color overlay: each draw can reserve {asset.ExtraPieces} extra OAM {(asset.ExtraPieces == 1 ? "sprite" : "sprites")} (64 total, 8 per scanline)."))
        .ToArray();

    public BuildReportSprites? Report(Func<string, int, IReadOnlyList<int>> paletteSlots, Func<string, int?> mapEntries)
    {
        var drawsBySprite = plans.Program.ReachableOperations
            .GroupBy(draw => draw.SpriteId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(draw => draw.PaletteSlot).Distinct().ToArray(), StringComparer.Ordinal);
        return tilePlan.BuildReport(
            Residency,
            tilePlan.Target.MaxTiles - NesObjectPatternTable.FirstTile,
            paletteCapacity: NesTarget.Capabilities.SpritePaletteSlots * 3,
            (sceneSymbol, activeSymbols) =>
            {
                if (mapEntries(sceneSymbol) is { } sceneCount)
                {
                    return sceneCount;
                }

                var used = new HashSet<(int Slot, int Tone)>();
                foreach (var symbol in activeSymbols)
                {
                    if (!assets.TryGetValue(symbol, out var asset)
                        || !drawsBySprite.TryGetValue(symbol, out var requestedSlots))
                    {
                        continue;
                    }

                    foreach (var requested in requestedSlots)
                    {
                        var physicalSlots = paletteSlots(symbol, requested);
                        for (var layer = 0; layer < physicalSlots.Count && layer < asset.UsedPaletteToneMasks.Count; layer++)
                        {
                            var mask = asset.UsedPaletteToneMasks[layer];
                            for (var tone = 1; tone <= 3; tone++)
                            {
                                if ((mask & (1 << tone)) != 0)
                                {
                                    used.Add((physicalSlots[layer], tone));
                                }
                            }
                        }
                    }
                }

                return used.Count;
            });
    }

    private static SpriteTileTarget TileTarget(bool hasSceneSets = false) => new(
        Name: "NES",
        TileBytes: NesObjectPatternTable.TileBytes,
        FirstTile: NesObjectPatternTable.FirstTile,
        MaxTiles: NesObjectPatternTable.Tiles,
        Deduplication: SpriteTileDeduplication.FlipAware,
        TileAlignment: 1,
        TransformTile: NesSpriteAssetCompiler.FlipTile,
        WindowDescription: "the 256-tile sprite pattern table",
        ResidentMaxTiles: NesObjectPatternTable.ResidentTiles,
        SceneFirstTile: NesObjectPatternTable.WindowFirstTile,
        SceneWindowDescription: hasSceneSets ? "the 128-tile scene sprite window (MMC3 R1)" : null,
        PagingMode: SpritePagingMode.BankedResidentWindow,
        MaxPagedAssets: 1);

    // Ties keep a stable order by asset and requested slot; the palette placement places wider overlays first.
    private IReadOnlyList<NesPaletteRequest> PlanPaletteRequests()
    {
        var residency = Residency;
        var uses = plans.Program.ReachableOperations
            .Where(draw => draw.PaletteSlot >= 0 && assets.ContainsKey(draw.SpriteId))
            .Select(draw => (Art: draw.SpriteId, Slot: draw.PaletteSlot, draw.Span))
            .DistinctBy(use => (use.Art, use.Slot))
            .OrderBy(use => use.Art, StringComparer.Ordinal)
            .ThenBy(use => use.Slot)
            .ToArray();
        bool InScenes(string art) =>
            residency.ResidencyOf(art) == SpriteResidency.Scene
            && residency.Assets.TryGetValue(art, out var info)
            && info.Scenes.Count > 0;
        var hasSceneSprites = residency.DeclaredScenes.Count > 1 && uses.Any(use => InScenes(use.Art));
        paletteMaps = hasSceneSprites ? residency.DeclaredScenes : [];
        return uses
            .Select(use =>
            {
                var asset = assets[use.Art];
                var layers = asset.SuggestedPalettes
                    .Select((palette, offset) => palette is null
                        ? null
                        : new PaletteSlotLayer(palette.Select(color => (int)color).ToArray(), asset.UsedPaletteToneMasks[offset]))
                    .ToArray();
                return new NesPaletteRequest(
                    use.Art,
                    asset.Name,
                    asset.SourcePath,
                    use.Span,
                    new PaletteSlotRequest(use.Slot, asset.MaxPaletteSlotOffset + 1, layers, use.Art),
                    hasSceneSprites && InScenes(use.Art) ? residency.Assets[use.Art].Scenes : null);
            })
            .ToArray();
    }

    private void ApplySpriteAsset(SdkPluginSpriteAssetResourceDeclaration declaration)
    {
        var sprite = declaration.Descriptor;
        var symbol = declaration.Handle.Symbol;
        var path = PlatformAssetPathResolver.ResolvePngVariant(
            SdkCallReader.ResolveHostPath(sprite.DeclaredPath, setup.BaseDirectory),
            "nes");
        var metadata = declaration.Interpret(NesTarget.Intrinsics.TargetName, path);
        logicalWidths[symbol] = metadata.LogicalWidth;
        if (sprite.HasExplicitLayout && metadata.FrameCount > 256)
        {
            throw ResourceFiles.Error(
                path,
                DiagnosticCodes.ResourceLimitExceeded,
                $"NES sprite asset '{declaration.Handle.Name}' has {metadata.FrameCount} frames, but explicit layouts support at most 256.");
        }

        // Programs that write tiles >= 6 with no tileset scene draw the declared sprite art as background (ADR 0012),
        // from the same first tile in the background table; every other undrawn sprite asset is pruned and takes no tile.
        var isDrawn = drawnSpriteIds.Contains(symbol);
        var needsBackgroundCopy = plans.Setup.UsesSpriteTilesAsBackground(NesObjectPatternTable.FirstTile);
        if (!isDrawn && !needsBackgroundCopy)
        {
            return;
        }

        var asset = NesSpriteAssetCompiler.CompileFromFile(
            declaration.Handle.Name,
            path,
            firstTile: 0,
            sprite.SourceFrameWidth,
            sprite.SourceFrameHeight,
            sprite.MaxPaletteSlots,
            sprite.LogicalWidth,
            sprite.LogicalHeight,
            sprite.LogicalOriginX,
            sprite.LogicalOriginY,
            keepsCells: needsBackgroundCopy);
        if (asset.LogicalWidth != metadata.LogicalWidth || asset.LogicalHeight != metadata.LogicalHeight || asset.FrameCount != metadata.FrameCount)
        {
            throw new InternalCompilerError($"NES sprite asset '{sprite.DisplayName}' decoded geometry disagrees with the Portable2D interpretation.");
        }

        if (needsBackgroundCopy)
        {
            backgroundAssets.Add(asset);
            SdkStaticSetupPlan.RequireSpriteBackgroundTilesFit(
                "NES",
                NesObjectPatternTable.FirstTile,
                backgroundAssets.Select(item => (item.Name, item.SourcePath, item.TileCount)).ToArray());
        }

        if (!isDrawn)
        {
            return;
        }

        SdkResourcePresentation.AddCanonicalResourceWithDisplayProjection(
            symbol,
            sprite.DisplayName,
            asset,
            assets,
            assetsByDisplayName,
            ambiguousAssetNames);
        entriesInLoadOrder.Add(new MaterializedAsset(symbol, asset));
    }

    private void ApplyAnimationClip(string symbol, SpriteAnimationClip clip)
    {
        if (animationClips.ContainsKey(symbol))
        {
            throw new InternalCompilerError($"Animation clip '{clip.Name}' is already declared.");
        }

        animationClips.Add(symbol, clip);
    }
}

/// <summary>
/// The colours one use of an art asks of the object palettes: <paramref name="Colours"/> is what the palette slot
/// sharing places; <paramref name="Maps"/>, the maps it shows in, or null when it shows in all of them.
/// <paramref name="Name"/> and <paramref name="SourcePath"/> are what an error of the NES's palettes cites.
/// </summary>
internal sealed record NesPaletteRequest(
    string Art,
    string Name,
    string SourcePath,
    SourceSpan DrawAt,
    PaletteSlotRequest Colours,
    IReadOnlyList<string>? Maps);
