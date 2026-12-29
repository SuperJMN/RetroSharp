namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// Portable2D's sprites as the tenant of the Game Boy's object pattern memory (#4916): the library compiles the
/// program's sprite assets, keeps its animation clips, and plans the assets' tiles, residency and hardware sprites;
/// the Game Boy offers the window (<see cref="GameBoyObjectPatternWindow"/>) and reads back only where the patterns
/// lie, their bytes and their tones. The library's own draw, paged, effect and RAM lowering read the plans here.
/// </summary>
internal sealed class Portable2DGameBoySpritePatterns : IGameBoyObjectPatterns
{
    // The paged sprite assets the tile plan double-buffers at once, whose copies share each vertical blank's one cursor.
    private const int MaxPagedSpriteAssets = 6;

    // The object palettes' opaque entries a build report counts: three in each of OBP0 and OBP1.
    private const int PaletteCapacity = 6;

    private sealed record MaterializedAsset(string Symbol, GameBoyCompiledSpriteAsset Asset);

    internal static SpriteDrawTarget SpriteTarget { get; } = new("Game Boy", GameBoyTarget.Capabilities.SpriteCount);

    private readonly GameBoyObjectPatternSetup setup;
    private readonly Portable2DPlans plans;
    internal SdkRuntimeTilemapSets TilemapSets { get; }
    internal SdkKeptCells KeptCells { get; }
    private readonly List<MaterializedAsset> entriesInLoadOrder = [];
    private readonly Dictionary<string, GameBoyCompiledSpriteAsset> assets = [];
    private readonly Dictionary<string, GameBoyCompiledSpriteAsset> assetsByDisplayName = [];
    private readonly Dictionary<string, int> logicalWidths = new(StringComparer.Ordinal);
    private readonly HashSet<string> ambiguousAssetNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SpriteAnimationClip> animationClips = [];
    private readonly IReadOnlySet<string> drawnSpriteIds;
    private SpriteTilePlan tilePlan;
    private SpritePlacementPlan? placement;

    // The sheets drawn in the four grays, by symbol, and why each shows only three (#371): null when it shows them all.
    private readonly Dictionary<string, SpriteSheet> fourGraySheets = new(StringComparer.Ordinal);
    private string? threeGraysBecause;

    // The object palette the first layer of those sheets shows in; the gray it leaves out shows in the other one.
    private int fourGrayPalette;

    /// <param name="plans">The final plans of this program.</param>
    /// <param name="setup">What the Game Boy offers the tenant of its object patterns.</param>
    /// <param name="operations">The program's operations, which the library's extension collected for this run.</param>
    internal Portable2DGameBoySpritePatterns(GameBoyObjectPatternSetup setup, Sdk2DProgram operations, Portable2DPlans plans)
    {
        this.setup = setup;
        this.plans = plans;
        TilemapSets = plans.CellWrites(setup.MainBlock, setup.Functions, setup.ResourceDeclarations);
        KeptCells = plans.KeptCells(GameBoyTarget.Capabilities.ScreenTiles);
        Operations = operations.EachOnce();
        EffectPalette = plans.Setup.SpriteEffectPalette(
            operations.InCallOrder(),
            GameBoyTarget.Capabilities,
            setup.TargetIntrinsics.TargetName);
        drawnSpriteIds = Operations.Select(draw => draw.SpriteId).ToHashSet(StringComparer.Ordinal);
        tilePlan = SpriteTilePlan.Empty(TileTarget(setup.FirstTile));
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

        if (fourGraySheets.Count > 0)
        {
            threeGraysBecause = ShowFourGrays();
        }
    }

    /// <summary>The library's tenant among the Game Boy's answers, which only a program compiled with the library has.</summary>
    internal static Portable2DGameBoySpritePatterns Of(IGameBoyObjectPatterns patterns) =>
        patterns as Portable2DGameBoySpritePatterns
        ?? throw new InternalCompilerError("The Game Boy's object patterns are not Portable2D's: the program was built without the library's machine extension.");

    /// <summary>The audio operations the program calls (<see cref="SdkAudioOperationCollector.Collect"/>).</summary>
    internal IReadOnlyList<SdkAudioCall> AudioOperations() =>
        SdkAudioOperationCollector.Collect(setup.MainBlock, setup.Functions, setup.TargetIntrinsics, setup.ResourceDeclarations);

    /// <summary>The program's static setup, which the library's background setup walks after the sprites' (#4978).</summary>
    internal SdkStaticSetupPlan StaticSetup => plans.Setup;

    /// <summary>The scenes the program activates and where, which the library prepared (#4978).</summary>
    internal SdkWorldActivationProgram WorldActivation => plans.Program.WorldActivation;

    /// <summary>The program's SDK operations, which name each sprite it draws and the orientations it draws it in.</summary>
    internal IReadOnlyList<SpriteDraw> Operations { get; }

    internal IReadOnlyDictionary<string, GameBoyCompiledSpriteAsset> Assets => assets;

    internal IReadOnlyDictionary<string, GameBoyCompiledSpriteAsset> AssetsByDisplayName => assetsByDisplayName;

    internal IReadOnlyDictionary<string, int> LogicalWidths => logicalWidths;

    internal IReadOnlyDictionary<string, SpriteAnimationClip> AnimationClips => animationClips;

    /// <summary>The unified Portable2D sprite tile and residency plan for this program (#4568).</summary>
    internal SpriteTilePlan TilePlan => tilePlan;

    /// <summary>The displayed-frame regions of <c>Main</c>, which the reader of a pass places each draw's loop by.</summary>
    internal Sdk2DFrameRegionSummary FrameRegions => plans.Program.FrameRegions;

    /// <summary>Per-scene sprite residency classification and safe draw guards (#4569).</summary>
    internal SpriteResidencyPlan Residency => plans.Program.SpriteResidency;

    /// <summary>The sprites paged through a double buffer of tiles (#4586), in the order of their slots.</summary>
    internal IReadOnlyList<PlannedPagedSpriteAsset> PagedAssets => tilePlan.PagedAssets;

    /// <summary>The object palette no draw uses, in which Flash and Glow draws show (#2403), chosen from the program's draws.</summary>
    internal SdkSpriteEffectPalette EffectPalette { get; }

    /// <summary>The hardware sprites of each draw, planned once for the whole program (#4563).</summary>
    internal SpritePlacementPlan Placement => placement ??= PlanPlacement();

    /// <summary>The logical width of the sprite asset <paramref name="symbol"/> names.</summary>
    internal int LogicalWidth(string symbol) => SpriteTarget.Asset(logicalWidths, symbol);

    // Whether the program writes sprite tiles as background by their number (ADR 0012), so every cell keeps its own tile.
    private bool NumbersTilesAsBackground => plans.Setup.UsesSpriteTilesAsBackground(setup.FirstTile);

    public bool IsEmpty => entriesInLoadOrder.Count == 0;

    public int FirstTile => tilePlan.FirstTile;

    public int TileCount => tilePlan.PeakTileCount;

    public bool Splits => tilePlan.UsesSplitWindow;

    public IReadOnlyList<Diagnostic> Warnings =>
    [
        .. EffectPalette.Warnings,
        .. fourGraySheets.Keys.Select(sprite => Diagnostics.ResourceWarning(
            assets[sprite].Name,
            DiagnosticCodes.AssetLimitation,
            $"Game Boy sprite asset '{assets[sprite].Name}' is drawn in four grays and an object palette shows three: "
            + (threeGraysBecause is null
                ? $"the hardware sprites a draw adds for the fourth are up to {assets[sprite].Frames.Max(frame => frame.Pieces.Count(piece => piece.Layer > 0))} (40 in total, 10 on a line). Draw it in three grays, or declare maxPaletteSlots: 1, to save them."
                : $"its light and dark gray show as one because {threeGraysBecause}."))),
    ];

    public void Place(GameBoyObjectPatternWindow window)
    {
        // A paged sheet stores the tiles of every frame whole, so frames cut from rows of their own share none there, and
        // each would only need its own list of pieces: cut such a sheet from its first row, and plan again.
        var plan = Plan(window);
        while (CutPagedSheetsFromFirstRow(plan))
        {
            plan = Plan(window);
        }

        Apply(plan);
    }

    private bool CutPagedSheetsFromFirstRow(SpriteTilePlan plan)
    {
        var cut = false;
        for (var i = 0; i < entriesInLoadOrder.Count; i++)
        {
            if (entriesInLoadOrder[i] is { Asset.CutFromFirstRow: { } cutFromFirstRow } entry && plan.TryGetPagedAsset(entry.Symbol, out _))
            {
                Replace(i, cutFromFirstRow());
                cut = true;
            }
        }

        return cut;
    }

    private SpriteTilePlan Plan(GameBoyObjectPatternWindow window)
    {
        var residency = Residency;
        var inputs = entriesInLoadOrder
            .Select(entry =>
            {
                var info = residency.Assets.GetValueOrDefault(entry.Symbol);
                return new SpriteTileAssetInput(
                    entry.Symbol,
                    entry.Asset.Name,
                    entry.Asset.SourcePath,
                    info?.Residency ?? SpriteResidency.Resident,
                    entry.Asset.TileData,
                    info?.Scenes,
                    info?.KeptResidentBy,
                    FrameSlices: !NumbersTilesAsBackground && entry.Asset.FrameCount <= byte.MaxValue ? entry.Asset.FrameTileSlices() : null,
                    MaxConcurrentInstances: info?.MaxConcurrentInstances ?? 1,
                    MultiInstanceDraws: info?.MultiInstanceDraws);
            })
            .ToArray();
        var hasMultipleScenes = residency.DeclaredScenes.Count > 1;
        var sceneDisplayNames = residency.DeclaredScenes.ToDictionary(
            scene => scene,
            residency.SceneDisplayName,
            StringComparer.Ordinal);
        if (window.PeakLimit is { } splitLimit && splitLimit < GameBoyObjectPatternWindow.TableTiles
            && SpriteTilePlan.TryCreate(
                TileTarget(window.FirstTile, splitLimit),
                inputs,
                window.TakenNote,
                hasMultipleScenes,
                residency.DeclaredScenes,
                sceneDisplayNames) is { } splitPlan)
        {
            return splitPlan;
        }

        return SpriteTilePlan.Create(
            TileTarget(window.FirstTile),
            inputs,
            window.TakenNote,
            hasMultipleScenes,
            residency.DeclaredScenes,
            sceneDisplayNames);
    }

    // Sprites follow the background's tiles in the one table they share while together they fit its 256 tiles. Past
    // that they split (LCDC bit 4 clear): sprites take tiles from $8000, and end at tile 128 when they fit below it, so
    // the background reads the tiles from $8800 the sprites leave (#4485).
    public void Move(int firstTile, string takenNote) => Apply(tilePlan.Rebase(firstTile, takenNote));

    public int BootTileCount(string? shown) => tilePlan.HasSceneSets && shown is null
        ? tilePlan.ResidentTileCount
        : tilePlan.PeakTileCount - (tilePlan.HasPagedAssets
            ? tilePlan.PagedAssets.Sum(asset => asset.SlotTiles * 2)
            : 0);

    public IReadOnlyList<GameBoyPatternRun> BootPatterns(string? shown)
    {
        var runs = new List<GameBoyPatternRun> { new(tilePlan.FirstTile, tilePlan.ResidentTileData) };
        if (tilePlan.HasSceneSets && shown is not null)
        {
            var scene = tilePlan.SceneOrEmpty(shown);
            if (scene.TileData.Length != 0)
            {
                runs.Add(new GameBoyPatternRun(scene.FirstTile, scene.TileData));
            }
        }

        return runs;
    }

    // Per-scene sprite tile sets loaded during display-off Scene.Activate (#4570), already content-deduplicated by
    // SpriteTilePlan.DistinctSceneSets.
    public IReadOnlyList<GameBoyPatternSet> Sets =>
        tilePlan.DistinctSceneSets.Select(set => new GameBoyPatternSet(set.Index, set.TileData)).ToArray();

    public GameBoyPatternSetPlace? SetOf(string activated) =>
        tilePlan.SceneOrEmpty(activated) is { SetIndex: >= 0 } scene
            ? new GameBoyPatternSetPlace(scene.SetIndex, scene.FirstTile)
            : null;

    // In multi-scene programs (#4570) each scene shows the resident sprites and its own.
    public IReadOnlyList<string> PaletteMaps => Residency.DeclaredScenes.Count > 1 ? Residency.DeclaredScenes : [];

    // Gives the sheets drawn in the four grays a second layer in the object palette no other sprite uses, for the gray the
    // first palette leaves out (#371). The first keeps the shades it has without the layers, so no other sprite changes.
    // Answers why they show three grays instead, or null.
    private string? ShowFourGrays()
    {
        if (plans.Setup.TypedResources.OfType<SdkPluginPaletteResourceDeclaration>().Any(palette => palette.Descriptor.Kind == PaletteKind.Sprite))
        {
            return "the program declares a sprite palette";
        }

        if (plans.Setup.SpriteEffectSprites(Operations).Count > 0)
        {
            return "Effect.Flash and Effect.Glow take the other object palette";
        }

        var others = Operations.Where(draw => !fourGraySheets.ContainsKey(draw.SpriteId)).Select(draw => draw.PaletteSlot & 1).ToHashSet();
        if (others.Count == 2)
        {
            return "other sprites are drawn in the other object palette";
        }

        fourGrayPalette = others.SingleOrDefault(0);
        var draws = Operations.Where(draw => fourGraySheets.ContainsKey(draw.SpriteId) || (draw.PaletteSlot & 1) == fourGrayPalette).ToArray();
        var separate = new HashSet<int?>();
        foreach (var map in PaletteMaps.Append(null))
        {
            var sprites = DrawnIn(draws, map).Select(draw => draw.SpriteId).ToHashSet(StringComparer.Ordinal);
            if (!sprites.Overlaps(fourGraySheets.Keys))
            {
                continue;
            }

            byte Shades(IEnumerable<string> shown) => GameBoyPalettePlan.ObjectPalette([.. shown.SelectMany(sprite => assets[sprite].LayerTones)]);
            var together = Shades(sprites);
            var before = DrawnIn(draws, map).Where(draw => (draw.PaletteSlot & 1) == fourGrayPalette).Select(draw => draw.SpriteId).Distinct(StringComparer.Ordinal).ToArray();
            separate.Add(before.All(fourGraySheets.ContainsKey) || Shades(before) == together ? GameBoyPalettePlan.GrayLeftOut(together) : null);
        }

        if (separate.Count != 1 || separate.Single() is not { } gray)
        {
            return "the other sprites of its object palette ask for other shades";
        }

        for (var i = 0; i < entriesInLoadOrder.Count; i++)
        {
            if (fourGraySheets.TryGetValue(entriesInLoadOrder[i].Symbol, out var sheet))
            {
                Replace(i, GameBoySpriteAssetCompiler.Compile(sheet, separateGray: gray));
            }
        }

        return null;
    }

    /// <summary>
    /// The object palette a layer of a sprite shows in: the one of the draw's slot's low bit, or, for a sheet of two layers,
    /// the same whatever slot the draw names.
    /// </summary>
    internal int LayerPalette(string sprite, int paletteSlot, int layer) =>
        assets[sprite].LayerTones.Count > 1 ? (fourGrayPalette + layer) & 1 : paletteSlot & 1;

    // In multi-scene programs each scene shows the resident sprites and its own; no map, only the resident ones.
    private IEnumerable<SpriteDraw> DrawnIn(IEnumerable<SpriteDraw> draws, string? map)
    {
        var residency = Residency;
        return residency.DeclaredScenes.Count <= 1
            ? draws
            : draws.Where(draw =>
                residency.ResidencyOf(draw.SpriteId) != SpriteResidency.Scene
                || (map is not null
                    && residency.Assets.TryGetValue(draw.SpriteId, out var info)
                    && info.Scenes.Contains(map, StringComparer.Ordinal)));
    }

    public IReadOnlyList<GameBoyObjectTones> Tones(int palette, string? map) =>
        DrawnIn(Operations, map)
            .SelectMany(draw => assets[draw.SpriteId].LayerTones.Where((_, layer) => LayerPalette(draw.SpriteId, draw.PaletteSlot, layer) == palette))
            .Distinct()
            .ToArray();

    // Every draw uses 8x16 objects.
    private static readonly SdkSpriteBudgetTarget BudgetTarget = new(
        SpriteSizeMode.Sprite8x16,
        GameBoyTarget.Capabilities.ScreenPixels.Height);

    /// <summary>Requires that every frame's objects fit the Game Boy's budgets (<see cref="Portable2DAnalysis.ValidateFrameBudgets"/>).</summary>
    internal void RequireFrameBudgets() =>
        Portable2DAnalysis.ValidateFrameBudgets(
            GameBoyTarget.Capabilities,
            draw => SdkSpriteBudget.Draw(BudgetTarget, draw, BudgetFrames(draw.SpriteId)),
            new Sdk2DCollectionOptions(setup.TargetIntrinsics, setup.ResourceDeclarations),
            plans.Program.FrameRegions);

    private IReadOnlyList<SdkSpriteBudgetFrame> BudgetFrames(string art) =>
        SpriteTarget.Asset(assets, art).Frames
            .Select(frame => new SdkSpriteBudgetFrame(frame.Pieces.Select(piece => new SdkSpriteBudgetPiece(piece.YOffset, Optional: piece.Layer > 0)).ToArray()))
            .ToArray();

    /// <summary>Builds the <c>sprites</c> build-report section for Game Boy (#4569, #4586).</summary>
    public BuildReportSprites? Report()
    {
        var effectiveMaxTiles = tilePlan.UsesSplitWindow && tilePlan.Target.MaxSplitPeakTiles is { } splitLimit
            ? Math.Min(tilePlan.Target.MaxTiles, splitLimit)
            : tilePlan.Target.MaxTiles;
        var windowTiles = effectiveMaxTiles - (tilePlan.UsesSplitWindow ? 0 : tilePlan.FirstTile);
        var drawsBySprite = Operations
            .GroupBy(draw => draw.SpriteId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(draw => draw.PaletteSlot & 1).Distinct().ToArray(), StringComparer.Ordinal);
        return tilePlan.BuildReport(
            Residency,
            windowTiles,
            PaletteCapacity,
            (_, activeSymbols) =>
            {
                var used = new HashSet<(int Slot, int Entry)>();
                foreach (var symbol in activeSymbols)
                {
                    if (!assets.TryGetValue(symbol, out var asset)
                        || !drawsBySprite.TryGetValue(symbol, out var slots))
                    {
                        continue;
                    }

                    foreach (var slot in slots)
                    {
                        for (var layer = 0; layer < asset.LayerTones.Count; layer++)
                        {
                            for (var entry = 1; entry <= 3; entry++)
                            {
                                if (asset.LayerTones[layer].UsesEntry(entry))
                                {
                                    used.Add((LayerPalette(symbol, slot, layer), entry));
                                }
                            }
                        }
                    }
                }

                return used.Count;
            });
    }

    private SpriteTileTarget TileTarget(int firstTile, int? maxSplitPeakTiles = null) => new(
        Name: "Game Boy",
        TileBytes: GameBoyObjectPatternWindow.TileBytes,
        FirstTile: firstTile,
        MaxTiles: GameBoyObjectPatternWindow.TableTiles,
        Deduplication: NumbersTilesAsBackground ? SpriteTileDeduplication.None : SpriteTileDeduplication.Exact,
        TileAlignment: GameBoyObjectPatternWindow.ObjectTiles,
        PreferredSplitEnd: GameBoyObjectPatternWindow.SplitEnd,
        WindowDescription: "the 256 tile VRAM index range",
        PagingMode: SpritePagingMode.DoubleBufferedSlot,
        MaxPagedAssets: MaxPagedSpriteAssets,
        MaxSplitPeakTiles: maxSplitPeakTiles);

    private void ApplySpriteAsset(SdkPluginSpriteAssetResourceDeclaration declaration)
    {
        var sprite = declaration.Descriptor;
        var symbol = declaration.Handle.Symbol;
        var sheet = declaration.ReadSheet(GameBoyTarget.Intrinsics.TargetName, "gb", setup.BaseDirectory);
        logicalWidths[symbol] = sheet.Box.Width;

        if (!drawnSpriteIds.Contains(symbol)
            && !NumbersTilesAsBackground)
        {
            // Programs without a tileset scene may draw declared sprite art via tilemap_set/tilemap_fill/world_column >= 6
            // (ADR 0012); all other undrawn sprite assets are pruned and consume 0 sprite tiles.
            return;
        }

        var asset = GameBoySpriteAssetCompiler.Compile(sheet, keepsCells: NumbersTilesAsBackground);
        SdkResourcePresentation.AddCanonicalResourceWithDisplayProjection(
            symbol,
            sprite.DisplayName,
            asset,
            assets,
            assetsByDisplayName,
            ambiguousAssetNames);
        entriesInLoadOrder.Add(new MaterializedAsset(symbol, asset));
        if (sprite.MaxPaletteSlots > 1 && !NumbersTilesAsBackground && GameBoySpriteAssetCompiler.UsesFourGrays(sheet))
        {
            fourGraySheets.Add(symbol, sheet);
        }
    }

    private void ApplyAnimationClip(string symbol, SpriteAnimationClip clip)
    {
        if (animationClips.ContainsKey(symbol))
        {
            throw new InternalCompilerError($"Animation clip '{clip.Name}' is already declared.");
        }

        animationClips.Add(symbol, clip);
    }

    private void Apply(SpriteTilePlan plan)
    {
        tilePlan = plan;
        for (var i = 0; i < entriesInLoadOrder.Count; i++)
        {
            var entry = entriesInLoadOrder[i];
            int? pagedSlotTiles = plan.TryGetPagedAsset(entry.Symbol, out var paged) ? paged.SlotTiles : null;
            Replace(i, entry.Asset.WithTilePlan(plan.Asset(entry.Symbol), pagedSlotTiles));
        }
    }

    private void Replace(int index, GameBoyCompiledSpriteAsset asset)
    {
        var entry = entriesInLoadOrder[index];
        entriesInLoadOrder[index] = entry with { Asset = asset };
        assets[entry.Symbol] = asset;
        if (assetsByDisplayName.TryGetValue(asset.Name, out var displayedAsset)
            && ReferenceEquals(displayedAsset, entry.Asset))
        {
            assetsByDisplayName[asset.Name] = asset;
        }
    }

    // The whole-program hardware sprite placement plan (#4563).
    private SpritePlacementPlan PlanPlacement()
    {
        (string Name, Func<SpriteTransform, IReadOnlyList<int>> FramePieces) Asset(string spriteId)
        {
            var asset = SpriteTarget.Asset(assets, spriteId);
            var counts = asset.Frames.Select(frame => frame.Pieces.Count).ToArray();
            return (asset.Name, _ => counts);
        }

        return SpritePlacementPlan.Create(
            setup.MainBlock,
            setup.Functions,
            GameBoyTarget.Capabilities,
            setup.SharedBodies,
            new Sdk2DCollectionOptions(setup.TargetIntrinsics, setup.ResourceDeclarations),
            SpriteTarget,
            Asset,
            plans.Program.FrameRegions,
            namesPassesByFirstSprite: true);
    }
}
