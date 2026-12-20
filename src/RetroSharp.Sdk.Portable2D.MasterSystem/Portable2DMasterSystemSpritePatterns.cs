namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.Core;
using RetroSharp.MasterSystem;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// Portable2D's sprites as the tenant of the Master System's and the Game Gear's sprite patterns (#4929): the library
/// reads the program's sprite assets, keeps its animation clips, and plans the assets' tiles, colors, residency and
/// hardware sprites; the target offers the window (<see cref="MasterSystemObjectPatternWindow"/>) and loads
/// the pattern bytes at boot. The library's own draw, paged, effect and collision lowering
/// read the plans here.
/// </summary>
internal sealed class Portable2DMasterSystemSpritePatterns : IMasterSystemObjectPatterns
{
    private readonly MasterSystemObjectPatternSetup setup;
    private readonly Portable2DPlans plans;
    internal SpriteDrawTarget SpriteTarget { get; }
    internal SdkRuntimeTilemapSets TilemapSets { get; }
    internal SdkKeptCells KeptCells { get; }
    private readonly Sdk2DProgram program;
    private readonly Dictionary<string, int> logicalWidths = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SpriteAnimationClip> animationClips = new(StringComparer.Ordinal);
    private MasterSystemSpritePlanResult? planned;
    private IReadOnlyDictionary<string, MasterSystemSpriteAsset> assetsBySymbol = new Dictionary<string, MasterSystemSpriteAsset>(StringComparer.Ordinal);
    private IReadOnlySet<int> declaredEntries = new HashSet<int>();

    internal Portable2DMasterSystemSpritePatterns(MasterSystemObjectPatternSetup setup, Sdk2DProgram program, Portable2DPlans plans)
    {
        this.setup = setup;
        this.plans = plans;
        SpriteTarget = TargetFor(setup.Profile, plans.Setup.Hud);
        TilemapSets = plans.CellWrites(setup.MainBlock, setup.Functions, setup.ResourceDeclarations);
        KeptCells = plans.KeptCells(setup.Profile.Capabilities.ScreenTiles);
        this.program = program;
        TilePlan = SpriteTilePlan.Empty(MasterSystemSpritePalette.CreateTileTarget(setup.Profile));
    }

    private static SpriteDrawTarget TargetFor(MasterSystemProfile profile, SdkHud hud) =>
        new(profile.DisplayName, profile.Capabilities.SpriteCount)
        {
            Reserved = Portable2DMasterSystemHudSprites.ReservationOf(profile, hud),
        };

    /// <summary>The library's tenant among the target's answers, which only a program compiled with the library has.</summary>
    internal static Portable2DMasterSystemSpritePatterns Of(IMasterSystemObjectPatterns patterns) =>
        patterns as Portable2DMasterSystemSpritePatterns
        ?? throw new InternalCompilerError("The Master System's sprite patterns are not Portable2D's: the program was built without the library's machine extension.");

    /// <summary>The program's static setup, which the library's background setup walks after the sprites' (#4976).</summary>
    internal SdkStaticSetupPlan StaticSetup => plans.Setup;

    /// <summary>
    /// Whether the program calls audio, so the PSG player, its RAM and its streams exist (#4827).
    /// </summary>
    internal bool PlaysAudio() =>
        SdkAudioOperationCollector.Collect(setup.MainBlock, setup.Functions, setup.TargetIntrinsics, setup.ResourceDeclarations)
            .Count != 0;

    /// <summary>The scenes the program activates and where, which the library prepared (#4976).</summary>
    internal SdkWorldActivationProgram WorldActivation => plans.Program.WorldActivation;

    /// <summary>The sprite assets in load order, their tiles from the start of the sprite pattern table.</summary>
    internal IReadOnlyList<MasterSystemSpriteAsset> Assets => planned?.Assets ?? [];

    /// <summary>The orientations each sprite asset the program draws is drawn in (<see cref="SpriteDrawPlan.DrawnOrientations"/>).</summary>
    internal IReadOnlyDictionary<string, IReadOnlyList<SpriteTransform>> DrawnOrientations { get; private set; } =
        new Dictionary<string, IReadOnlyList<SpriteTransform>>();

    /// <summary>The logical width of every declared sprite asset (drawn or pruned), for <c>Sprite.Width</c>.</summary>
    internal IReadOnlyDictionary<string, int> LogicalWidths => logicalWidths;

    /// <summary>The Animation.Clip declarations, by symbol; Animation.Frame reads them as constants.</summary>
    internal IReadOnlyDictionary<string, SpriteAnimationClip> AnimationClips => animationClips;

    /// <summary>The unified Portable2D sprite tile and residency plan for this program (#4568).</summary>
    internal SpriteTilePlan TilePlan { get; private set; }

    /// <summary>Per-scene sprite residency classification and safe draw guards (#4569).</summary>
    internal SpriteResidencyPlan Residency => plans.Program.SpriteResidency;

    /// <summary>The sprite assets promoted to double-buffered VBlank paging (#4587), in promotion order.</summary>
    internal IReadOnlyList<MasterSystemPagedSpriteData> PagedAssets => planned?.PagedSprites ?? [];

    /// <summary>Where the sprites drawn with Flash or Glow show them (#4637).</summary>
    internal MasterSystemSpriteEffectColors Effects => planned?.SpriteEffects ?? MasterSystemSpriteEffectColors.None;

    /// <summary>Which draws show Flash and Glow in <see cref="Effects"/>, once the program's reached draws are known.</summary>
    internal SdkSpriteEffectPalette EffectPalette { get; private set; } = SdkSpriteEffectPalette.None;

    /// <summary>The logical width of a declared sprite asset, for <c>Sprite.Width</c> and the box queries.</summary>
    internal int LogicalWidth(string symbol) => SpriteTarget.Asset(logicalWidths, symbol);

    /// <summary>The whole-program hardware sprite placement of the draws (#4563), after the overlay's reserved sprites.</summary>
    internal SpritePlacementPlan PlanPlacement() => SpritePlacementPlan.Create(
        setup.MainBlock,
        setup.Functions,
        setup.Profile.Capabilities,
        setup.SharedBodies,
        new Sdk2DCollectionOptions(setup.TargetIntrinsics, setup.ResourceDeclarations),
        SpriteTarget,
        spriteId =>
        {
            var asset = SpriteTarget.Asset(assetsBySymbol, spriteId);
            return (asset.Name, flip => asset.FramesFor(flip).Select(frame => frame.Pieces.Count).ToArray());
        },
        FrameRegions,
        namesPassesByFirstSprite: true);

    /// <summary>The frame regions the program's draws run in, which the lowering's reader of calls places them by.</summary>
    internal Sdk2DFrameRegionSummary FrameRegions => plans.Program.FrameRegions;

    public bool IsEmpty => Assets.Count == 0;

    public IReadOnlyList<ushort> Cram => planned?.BootCram ?? [];

    public IReadOnlyList<int> RecoloredEntries => Effects.Entries;

    public byte[] BootPatterns => TilePlan.ResidentTileData;

    public (int First, int End) FreeTiles => (
        TilePlan.ResidentTileCount,
        TilePlan.PagedAssets.Select(asset => asset.BufferFirstTile).Append(TilePlan.SceneWindowFirstTile).Min());

    public byte[] BackgroundPatterns => planned?.BackgroundTileData ?? [];

    public IReadOnlyList<string> BackgroundArtWithLayout => planned?.BackgroundExplicitLayoutAssets ?? [];

    public IReadOnlyList<Diagnostic> Warnings => EffectPalette.Warnings;

    /// <summary>
    /// Reads the declared sprite assets and plans the drawn ones with cross-asset tile deduplication and the mirrored
    /// frames that flipped draws need: the VDP cannot flip sprites, so an asset that some draw may flip gets the frames
    /// that draw can show. Undrawn declarations take no sprite tiles, and no palette entries unless the program shows
    /// their tiles as background (ADR 0012).
    /// </summary>
    public void Place(MasterSystemSpritePlacement window)
    {
        var profile = setup.Profile;
        var operations = program.EachOnce();
        var drawnOrientations = SpriteDrawPlan.DrawnOrientations(operations);
        DrawnOrientations = drawnOrientations;
        var staticSetup = plans.Setup;
        var usesSpriteTilesAsBackground = staticSetup.UsesSpriteTilesAsBackground(window.FirstBackgroundTile);
        var sources = new List<MasterSystemSpriteSource>();
        foreach (var declaration in staticSetup.TypedResources)
        {
            switch (declaration)
            {
                case SdkPluginSpriteAssetResourceDeclaration sprite:
                    var path = PlatformAssetPathResolver.ResolvePngVariant(SdkCallReader.ResolveHostPath(sprite.Descriptor.DeclaredPath, setup.BaseDirectory), profile.Id);
                    var metadata = sprite.Interpret(profile.DisplayName, path);
                    logicalWidths[sprite.Handle.Symbol] = metadata.LogicalWidth;
                    if (drawnOrientations.ContainsKey(sprite.Handle.Symbol) || usesSpriteTilesAsBackground)
                    {
                        sources.Add(ReadSprite(sprite, path, metadata));
                    }

                    break;
                case SdkPluginAnimationClipResourceDeclaration clip:
                    if (!animationClips.TryAdd(clip.Handle.Symbol, SpriteAnimationClip.From(clip.Descriptor)))
                    {
                        throw new InternalCompilerError($"Animation clip '{clip.Handle.Name}' is already declared.");
                    }

                    break;
            }
        }

        var residency = Residency;
        var drawnResidency = drawnOrientations.Keys.ToDictionary(symbol => symbol, residency.ResidencyOf, StringComparer.Ordinal);
        var flips = drawnOrientations.ToDictionary(
            drawn => drawn.Key,
            drawn => (IReadOnlyList<SpriteTransform>)drawn.Value.Where(flip => flip != SpriteTransform.None).ToArray(),
            StringComparer.Ordinal);
        var drawnSources = sources.Where(source => drawnOrientations.ContainsKey(source.Symbol)).ToArray();
        IReadOnlyList<MasterSystemSpriteSource> backgroundSources = usesSpriteTilesAsBackground ? sources : [];
        if (backgroundSources.Count != 0 && staticSetup.SetupWritesSpriteTilesAsBackground(window.FirstBackgroundTile))
        {
            SdkStaticSetupPlan.RequireSpriteBackgroundTilesFit(
                $"Target '{profile.Id}'",
                window.FirstBackgroundTile,
                backgroundSources
                    .Select(source => (source.Name, source.SourcePath, MasterSystemSpriteAssetCompiler.BackgroundTileCount(source)))
                    .ToArray());
        }

        if (drawnSources.Length != 0 || backgroundSources.Count != 0 || window.PaintGlyphs is not null)
        {
            // The sprite entries a palette declaration fixes keep their tones, so the art's colors take the other ones;
            // a Palette.Set only recolors the entry it names.
            declaredEntries = window.DeclaredEntries;
            var result = MasterSystemSpritePalette.PlanProgram(
                profile,
                drawnSources,
                drawnResidency,
                flips,
                window.DeclaredEntries,
                window.Cram,
                backgroundSources,
                residency.DeclaredScenes,
                residency.SceneNames,
                residency.Assets,
                window.GlyphTiles,
                window.PaintGlyphs,
                SpriteDrawPlan.DrawnFlippedFrames(operations),
                effectSprites: staticSetup.SpriteEffectSprites(operations),
                writtenEntries: window.WrittenEntries);
            planned = result;
            TilePlan = result.TilePlan;
            assetsBySymbol = result.Assets.ToDictionary(asset => asset.Symbol, StringComparer.Ordinal);
        }

        EffectPalette = staticSetup.SpriteEffectColors(
            program.InCallOrder(),
            setup.TargetIntrinsics.TargetName,
            Effects.BlinksBecause);
    }

    public IReadOnlySet<int> TakenEntries(string? map) =>
        map is not null
        && planned is not null
        && planned.SceneSpritePalettes.ContainsKey(map)
        && planned.SceneEntriesTaken.TryGetValue(map, out var taken)
            ? taken
            : planned?.ResidentTaken ?? new HashSet<int>();

    public IReadOnlyList<ushort>? MapCram(string map) =>
        planned is not null && planned.SceneSpritePalettes.TryGetValue(map, out var cram) ? cram : null;

    public MasterSystemPatternSet? SetOf(string map)
    {
        if (!TilePlan.HasSceneSets)
        {
            return null;
        }

        var set = TilePlan.SceneOrEmpty(map);
        return new MasterSystemPatternSet(set.SetIndex, set.FirstTile, set.TileData);
    }

    // A draw in an arm that a constant condition removes has no mirrored frames planned; its authored frames stand in
    // for them.
    private IReadOnlyList<SdkSpriteBudgetFrame> BudgetFrames(string art, SpriteTransform flip)
    {
        var asset = SpriteTarget.Asset(assetsBySymbol, art);
        return asset.FramesFor(asset.Mirrored.ContainsKey(flip) ? flip : SpriteTransform.None)
            .Select(frame => new SdkSpriteBudgetFrame(frame.Pieces.Select(piece => new SdkSpriteBudgetPiece(piece.YOffset)).ToArray()))
            .ToArray();
    }

    /// <summary>
    /// Requires that every frame's sprites fit the machine's budgets, less the first sprites the overlay
    /// takes (#3241). A draw uses its frame (every frame when it is chosen at run time) in every flip it may show, as
    /// 8x8 sprites, one per piece.
    /// </summary>
    internal void RequireFrameBudgets()
    {
        var target = new SdkSpriteBudgetTarget(SpriteSizeMode.Sprite8x8, setup.Profile.Capabilities.ScreenPixels.Height);
        Portable2DAnalysis.ValidateFrameBudgets(
            setup.Profile.Capabilities,
            draw => SdkSpriteBudget.Draw(target, draw, SpriteDrawPlan.Flips(draw).Select(flip => BudgetFrames(draw.SpriteId, flip))),
            new Sdk2DCollectionOptions(setup.TargetIntrinsics, setup.ResourceDeclarations),
            plans.Program.FrameRegions,
            SpriteTarget.Reserved);
    }

    /// <summary>Builds the <c>sprites</c> build-report section (#4569, #4570, #4587).</summary>
    public BuildReportSprites? Report() => TilePlan.BuildReport(
        Residency,
        MasterSystemObjectPatternWindow.Tiles,
        MasterSystemSpritePalette.PaletteProfile(setup.Profile).ColorsPerPalette - 1,
        (sceneSymbol, activeSymbols) =>
        {
            var used = new HashSet<int>(declaredEntries);
            IReadOnlyDictionary<string, IReadOnlyList<int>>? sceneEntries = null;
            planned?.ScenePaletteEntriesByAsset.TryGetValue(sceneSymbol, out sceneEntries);
            foreach (var symbol in activeSymbols)
            {
                if (sceneEntries is not null && sceneEntries.TryGetValue(symbol, out var perScene))
                {
                    used.UnionWith(perScene);
                }
                else if (planned is not null && planned.PaletteEntriesByAsset.TryGetValue(symbol, out var entries))
                {
                    used.UnionWith(entries);
                }
            }

            return used.Count;
        });

    // Reads a Portable2D sprite asset, preferring the machine's own variant (.sms.png or .gg.png), and checks that it
    // decodes to the geometry the SDK interpreted.
    private static MasterSystemSpriteSource ReadSprite(
        SdkPluginSpriteAssetResourceDeclaration declaration,
        string path,
        SdkPluginSpriteAssetMetadata metadata)
    {
        var sprite = declaration.Descriptor;
        var source = MasterSystemSpriteAssetCompiler.Read(
            declaration.Handle.Symbol,
            declaration.Handle.Name,
            path,
            sprite.SourceFrameWidth,
            sprite.SourceFrameHeight);
        if (sprite.HasExplicitLayout)
        {
            // The explicit layout form names the logical box and its origin inside each source frame; the SDK binds
            // the four layout values together.
            source = source with
            {
                Layout = new MasterSystemSpriteLayout(
                    sprite.LogicalWidth!.Value,
                    sprite.LogicalHeight!.Value,
                    sprite.LogicalOriginX!.Value,
                    sprite.LogicalOriginY!.Value),
            };
        }

        if (source.Layout.Width != metadata.LogicalWidth || source.Layout.Height != metadata.LogicalHeight || source.Frames.Count != metadata.FrameCount)
        {
            throw new InternalCompilerError(
                $"Master System sprite asset '{sprite.DisplayName}' decoded geometry disagrees with the Portable2D interpretation.");
        }

        return source;
    }
}

/// <summary>
/// The room the Master System and the Game Gear offer the sprite patterns, once the program's palette writes are made:
/// the sprite pattern table from <c>$2000</c>, whose tiles the patterns take from tile 0, and the sprite palette, CRAM
/// 16-31, whose entry 0 is transparent. <paramref name="Cram"/> holds the sprite palette's 16 colors as the palette
/// writes leave it; <paramref name="DeclaredEntries"/> are the entries a palette declaration fixes, whose colors the
/// patterns keep, and <paramref name="WrittenEntries"/> those any palette write sets. A HUD drawn with sprites takes
/// <paramref name="GlyphTiles"/> tiles after the patterns every map shows, and <paramref name="PaintGlyphs"/> gives its
/// glyphs their colors once those patterns' colors are chosen; null without such a HUD. From
/// <paramref name="FirstBackgroundTile"/>, the background may show the patterns' tiles (ADR 0012).
/// </summary>
internal sealed record MasterSystemSpritePlacement(
    ushort[] Cram,
    IReadOnlySet<int> DeclaredEntries,
    IReadOnlySet<int> WrittenEntries,
    int GlyphTiles,
    Func<ushort[], IReadOnlySet<int>, MasterSystemObjectGlyphs>? PaintGlyphs,
    int FirstBackgroundTile);

/// <summary>
/// A HUD's glyphs drawn with sprites, painted in the sprite palette: <paramref name="Cram"/> is the palette with their
/// colors, which take the <paramref name="Entries"/>. <paramref name="PlaceFrom"/> places them from a sprite tile, and
/// refuses, naming the font, glyphs that the sprite pattern table has no room for from there.
/// </summary>
internal sealed record MasterSystemObjectGlyphs(ushort[] Cram, IReadOnlySet<int> Entries, Action<int> PlaceFrom);

/// <summary>Pattern bytes a map's activation loads, numbered <paramref name="Index"/> among the program's sets, from tile <paramref name="FirstTile"/>.</summary>
internal readonly record struct MasterSystemPatternSet(int Index, int FirstTile, byte[] Data);
