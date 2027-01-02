namespace RetroSharp.Sdk.Portable2D;

using System.Collections.Immutable;
using System.Collections.ObjectModel;
using RetroSharp.Core;
using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D.Tiled;

// LegacySteps is the second phase of "Decision summary" in docs/ResourceDeclarationContract.md: the statement-form
// setup calls, after the typed resources. A resource call in statement form is rejected at binding (#2194), so it holds
// no resource step; it holds the other setup steps.
// WorldTileKinds are the program's tile kinds (#1442) in code order, the first standing for no kind, which every world
// import resolves its cells' 'kind' names against; empty when the program declares none.
public sealed record SdkStaticSetupPlan(
    ImmutableArray<SdkTypedResourceDeclaration> TypedResources,
    ImmutableArray<SdkStaticSetupStep> LegacySteps)
{
    /// <summary>
    /// Hands the plan to <paramref name="target"/> through the one walk (<see cref="SdkStaticSetupWalk"/>), which checks
    /// each declared value against the target's facts and composes the declared world.
    /// </summary>
    public void ApplyTo(ISdkStaticSetupTarget target) => SdkStaticSetupWalk.Apply(this, target);

    public IReadOnlyList<string> WorldTileKinds { get; init; } = [];

    // The first Scene.Collect call of each kind, keyed by its index in WorldTileKinds (#1444).
    public IReadOnlyDictionary<int, SourceSpan> CollectCalls { get; init; } = ImmutableDictionary<int, SourceSpan>.Empty;

    public IReadOnlyCollection<int> CollectibleCodes => [.. CollectCalls.Keys];

    // The names of the tiles the program draws with SetTile (#1502), in the numbering its calls carry; empty
    // when it draws none.
    public IReadOnlyList<WorldSetTileName> WorldSetTileNames { get; init; } = [];

    // Screen effects replace the activation's palette transfer. Sprite-only effects also read ROM colors.
    public bool ScreenEffects { get; init; }
    public bool ReadsSceneColors { get; init; }

    // The number no frame of the program's sprites has, which a draw shows nothing for: past a byte where they take two (#442).
    public int NoFrame { get; init; } = byte.MaxValue;

    // The calls of the draws whose effect Portable2D's sprite-effects analyzer found can be Flash or Glow (#2403, #2625),
    // which a collected draw's Span names (#4637).
    public IReadOnlyList<SourceSpan> SpriteEffectDraws { get; init; } = [];

    // The most rows a reached Scene.Cover(rows) covers, as Portable2D's cover analyzer found them (#4047); null when no
    // cover names its rows.
    public SdkCoverRows? CoverRows { get; init; }

    /// <summary>
    /// Whether a reached Scene.Cover may take the HUD's rows too, Scene.Cover(hud: true), in a program with a HUD (#4281):
    /// its page then shows down to the screen's last row and takes the run-time Text.Print calls at the HUD's rows.
    /// </summary>
    public bool CoversHud => Hud.Rows != 0 && CoverRows is { CoversHud: true };

    // The clips the program plays over another (Animation.Over), by the symbols of their handles, and the number Portable2D's
    // analyzer gave the first frame of each pair, in that order within a sprite.
    public IReadOnlyList<SpriteOver> AnimationOvers { get; init; } = [];

    /// <summary>The frames each sprite, by its symbol, has with variants its file does not show, in the order of their numbers.</summary>
    public IReadOnlyList<(string Sprite, SpriteLook Look)> SpriteLooks { get; init; } = [];

    // The run-time Text.Print calls that Portable2D's cover analyzer proved only ever run while the scene is covered
    // (#4059), by their authored call span; empty when no cover is reached.
    public IReadOnlySet<SourceSpan> CoveredPrints { get; init; } = new HashSet<SourceSpan>();

    // Of CoveredPrints, those whose every run is under a cover that takes the HUD's rows, Scene.Cover(hud: true) (#4284).
    public IReadOnlySet<SourceSpan> HudCoveredPrints { get; init; } = new HashSet<SourceSpan>();

    /// <summary>
    /// Where the program's sprites show Flash and Glow on a target of several sprite palettes, which it decides once it
    /// knows the operations its frames reach (<paramref name="operations"/>: a draw only an uncalled function makes
    /// neither takes a palette nor warns) and the sprite palettes its draws take (<paramref name="palettesOf"/>, by
    /// default the slot each names).
    /// </summary>
    public SdkSpriteEffectPalette SpriteEffectPalette(
        IEnumerable<SpriteDraw> operations,
        Target2DCapabilities capabilities,
        string targetName,
        Func<string, int, IReadOnlyList<int>>? palettesOf = null) =>
        SdkSpriteEffectPalette.Of(operations, capabilities, targetName, SpriteEffectDraws, palettesOf);

    /// <summary>
    /// The sprites the reached draws among <paramref name="operations"/> may show with Flash or Glow, for which a target
    /// whose sprites share one palette looks for colors of their own; none when no draw of the program can ask.
    /// </summary>
    public IReadOnlySet<string> SpriteEffectSprites(IEnumerable<SpriteDraw> operations) =>
        SdkSpriteEffectPalette.AskingSprites(operations, SpriteEffectDraws);

    /// <summary>
    /// Where the program's sprites show Flash and Glow on a target whose sprites share one palette: in the colors it
    /// found for <see cref="SpriteEffectSprites"/>, or, with <paramref name="blinksBecause"/>, nowhere.
    /// </summary>
    public SdkSpriteEffectPalette SpriteEffectColors(IEnumerable<SpriteDraw> operations, string targetName, Target2DCapabilities capabilities, string? blinksBecause) =>
        SdkSpriteEffectPalette.InOwnColors(operations, targetName, capabilities, SpriteEffectDraws, blinksBecause);

    // The tiles the program's tilemap_set and tilemap_fill calls may place (#2368), which every scene with a tileset
    // loads beside its own and numbers by its tilesets.
    public TilemapPlacedTiles PlacedTiles { get; init; } = TilemapPlacedTiles.None;

    private bool HasTilesetScene =>
        TypedResources.OfType<WorldAssetDeclaration>().Any()
        || LegacySteps.Any(step => step is SdkStaticSetupStep.WorldLoad or SdkStaticSetupStep.WorldStrip);

    /// <summary>Whether the program shows a scene: one it loads, declares, composes (Scene.Strip) or maps (Scene.Map).</summary>
    internal bool ShowsScene => HasTilesetScene || LegacySteps.Any(step => step is SdkStaticSetupStep.WorldMap);

    /// <summary>
    /// Whether a scene needs camera streaming. The early camera walk includes moves in helper arms that the
    /// target may discard after substituting arguments. CollectProgram checks the moves it actually emits.
    /// </summary>
    public bool StreamsScene => Camera.UsesCamera && ShowsScene;

    /// <summary>Exclusive end of the 256-tile ADR 0012 background pattern table shared by NES and Master System.</summary>
    public const int SpriteBackgroundTilesEnd = 256;

    /// <summary>
    /// Whether this program has no tileset scene of its own and static setup writes a tile at or above
    /// <paramref name="firstSpriteTile"/> via <c>tilemap_set</c>, <c>tilemap_fill</c>, or <c>world_column</c>
    /// (ADR 0012: sprite art numbered as background tiles from tile 6).
    /// </summary>
    public bool SetupWritesSpriteTilesAsBackground(int firstSpriteTile) =>
        !HasTilesetScene
        && LegacySteps.Any(step =>
            (step is SdkStaticSetupStep.SetTile set && set.Tile >= firstSpriteTile)
            || (step is SdkStaticSetupStep.FillTiles fill && fill.Tile >= firstSpriteTile)
            || (step is SdkStaticSetupStep.WorldColumn col && col.Tiles.Any(tile => tile >= firstSpriteTile)));

    /// <summary>
    /// Whether this program has no tileset scene of its own and either static setup or a runtime
    /// <c>tilemap_set</c>/<c>tilemap_fill</c> call may place a tile at or above <paramref name="firstSpriteTile"/>
    /// (ADR 0012: sprite art numbered as background tiles from tile 6).
    /// </summary>
    public bool UsesSpriteTilesAsBackground(int firstSpriteTile) =>
        SetupWritesSpriteTilesAsBackground(firstSpriteTile)
        || (!HasTilesetScene && PlacedTiles.MayPlaceAtOrAbove(firstSpriteTile));

    /// <summary>
    /// Verifies that the sequential un-deduplicated ADR 0012 sprite-as-background copy fits within the 256-tile
    /// background pattern table from <paramref name="firstSpriteTile"/>, throwing
    /// <see cref="DiagnosticCodes.ResourceLimitExceeded"/> on the first asset that crosses the limit.
    /// </summary>
    public static void RequireSpriteBackgroundTilesFit(
        string targetName,
        int firstSpriteTile,
        IReadOnlyList<(string Name, string SourcePath, int TileCount)> assets)
    {
        var available = SpriteBackgroundTilesEnd - firstSpriteTile;
        var total = 0;
        (string Name, string SourcePath, int TileCount)? overflowing = null;
        foreach (var asset in assets)
        {
            total += asset.TileCount;
            if (overflowing is null && total > available)
            {
                overflowing = asset;
            }
        }

        if (overflowing is not { } culprit)
        {
            return;
        }

        var names = string.Join(", ", assets.Select(asset => $"'{asset.Name}'"));
        throw ResourceFiles.Error(
            culprit.SourcePath,
            DiagnosticCodes.ResourceLimitExceeded,
            $"{targetName} background sprite tile copy for {names} needs {total} tiles, exceeding the {available} available in the 256-tile background pattern table from tile {firstSpriteTile}; '{culprit.Name}' crosses the limit.");
    }

    /// <summary>
    /// The glyphs the program's prints load, the setup's and the run-time ones, one entry for each font they use, in
    /// declaration order (#3232, #3233).
    /// </summary>
    public IReadOnlyList<SdkLoadedFont> Fonts { get; init; } = [];

    /// <summary>
    /// The glyphs that take the first background tiles a scene numbers, before every scene's own (#3234): the
    /// <see cref="Fonts"/> of a program with a scene that numbers its own tiles (a declared scene, a world load or a
    /// world strip in setup); none in another program, where the glyphs follow the sprite tiles.
    /// </summary>
    public SdkSceneGlyphs SceneGlyphs { get; init; } = SdkSceneGlyphs.None;

    /// <summary>The program's HUD (#3236), whose rows its Hud.Print calls name, on the target's screen; <see cref="SdkHud.None"/> without one.</summary>
    public SdkHud Hud { get; init; } = SdkHud.None;

    /// <summary>The program's camera, which the frontend describes once (#3620) and the HUD and every target read.</summary>
    public SdkCameraStreamingFeatures Camera { get; init; } = SdkCameraStreamingFeatures.None;

    internal IReadOnlyList<SdkSceneShape> Scenes { get; init; } = [];

    /// <summary>The build report's <c>layers</c> section: how each scene with several layers shows them; none without such a scene.</summary>
    public IEnumerable<BuildReportSection> LayerSections =>
        Scenes.Select(scene => scene.Layers).OfType<(string Name, LayerPlan Plan)>().ToArray() is { Length: > 0 } planned
            ? [new BuildReportSection("layers", planned.Select(scene => scene.Plan.Report(scene.Name)).ToArray())]
            : [];

    public IReadOnlyList<DiagnosticNote> SceneNotes(Func<Size2D, bool> conflicts) =>
        [.. Scenes.Where(scene => conflicts(scene.Cells)).Select(scene =>
            new DiagnosticNote(scene.Location, $"scene of {scene.Cells.Width}x{scene.Cells.Height} tiles defined here"))];

    /// <summary>
    /// The program's scenes, each with its size in cells, its stream row, whether it repeats vertically (the program's
    /// world does where Scene.RepeatVertically declares it, or a world strip composes it) and whether it repeats
    /// horizontally (Scene.RepeatHorizontally): each declared scene and each world_load, as the importer every
    /// target lowers them with reads them, and each world_map. A world strip is as wide as the screen, so it gives none.
    /// Each file is read as the sequence reaches it.
    /// </summary>
    internal IEnumerable<SdkSceneShape> SceneShapes(string? baseDirectory)
    {
        var repeatsY = RepeatsVertically.Any();
        var unnamedRepeatsX = RepeatsHorizontally.Any(step => step.Scene is null);
        var repeatingScenes = RepeatsHorizontally
            .Where(step => step.Scene is not null)
            .Select(step => step.Scene!.Symbol)
            .ToHashSet(StringComparer.Ordinal);
        return LegacySteps.OfType<SdkStaticSetupStep.WorldMap>()
            .Select(map => new SdkSceneShape(new Size2D(map.Width, map.Height), map.StreamY, repeatsY, unnamedRepeatsX) { Location = map.Span })
            .Concat(TiledScenes(TypedResources, LegacySteps, baseDirectory).Select(scene =>
            {
                var map = LogicalTiledMapImporter.Load(scene.Path);
                var geometry = map.Geometry;
                var symbol = scene.Declaration?.Handle.Symbol;
                var repeatsX = symbol is null ? unnamedRepeatsX : repeatingScenes.Contains(symbol);
                return new SdkSceneShape(
                    new Size2D(geometry.Width, geometry.Height),
                    geometry.StreamY,
                    repeatsY,
                    repeatsX,
                    symbol,
                    scene.Declaration?.Handle.Name)
                {
                    Location = map.WorldLayerAt,
                    LayeredMap = map.HasOtherLayers ? (scene.Declaration?.Handle.Name ?? Path.GetFileName(scene.Path), scene.Path, map) : null,
                };
            }));
    }

    /// <summary>
    /// The program's scenes (<see cref="SceneShapes"/>), each Tiled one with other layers with its layer plan, for the
    /// target's screen and tile map, a playfield of <paramref name="playfieldRows"/> rows above the HUD, the program's
    /// <paramref name="camera"/> and what <paramref name="console"/> can show.
    /// </summary>
    internal IEnumerable<SdkSceneShape> PlanLayers(
        IEnumerable<SdkSceneShape> scenes, Target2DCapabilities capabilities, int playfieldRows, SdkCameraStreamingFeatures camera, LayerConsole console)
    {
        var screen = capabilities.ScreenPixels;
        ScrollAxes Axes(bool horizontal, bool vertical) =>
            (horizontal ? ScrollAxes.Horizontal : ScrollAxes.None) | (vertical ? ScrollAxes.Vertical : ScrollAxes.None);
        SdkSceneShape[] shapes = [.. scenes];
        return shapes.Select(scene => scene.LayeredMap is not { } layered ? scene : scene with
        {
            Layers = (layered.Name, LayerPlan.Create(
                layered.Map,
                new LayerView((screen.Width, screen.Height), playfieldRows * capabilities.TileSize.Height, capabilities.BackgroundBufferTiles)
                {
                    SceneWidth = scene.Cells.Width,
                    WidestScene = shapes.Max(shape => shape.Cells.Width),
                    Repeats = Axes(scene.RepeatsHorizontally, scene.RepeatsVertically),
                    Moves = camera.MovingAxes,
                    Free = Axes(camera.MovesFreely(ScrollAxes.Horizontal), camera.MovesFreely(ScrollAxes.Vertical)),
                    HasPages = CoversScene,
                    HasBoxes = CoversRows,
                },
                console)),
        });
    }

    /// <summary>The layer plan of the declared scene of a handle symbol, or of the program's unnamed scene; null for one without other layers.</summary>
    public LayerPlan? LayersOf(string? symbol) => Scenes.FirstOrDefault(scene => scene.Symbol == symbol && scene.Layers is not null).Layers?.Plan;

    /// <summary>
    /// The tiles of the layers that some scene of the map file at a resolved <paramref name="path"/> shows in a form of
    /// their own (<see cref="LayerPlan.GidsApart"/>).
    /// </summary>
    internal IEnumerable<uint> GidsApart(string path) =>
        Scenes.Where(scene => scene.LayeredMap?.Path == path).SelectMany(scene => scene.Layers?.Plan.GidsApart ?? []).Distinct();

    // The Tiled files of the program's scenes: each declared scene, with its declaration, then each world_load. A world
    // strip composes its map from an image and a world map gives its numbers, so neither has one.
    internal static IEnumerable<(WorldAssetDeclaration? Declaration, string Path)> TiledScenes(
        IEnumerable<SdkTypedResourceDeclaration> typed,
        IEnumerable<SdkStaticSetupStep> steps,
        string? baseDirectory) =>
        typed.OfType<WorldAssetDeclaration>()
            .Select(scene => ((WorldAssetDeclaration?)scene, SdkCallReader.ResolveHostPath(scene.DeclaredPath, baseDirectory)))
            .Concat(steps.OfType<SdkStaticSetupStep.WorldLoad>().Select(load => ((WorldAssetDeclaration?)null, load.ResolvedPath)));

    /// <summary>
    /// The program's declarations that its scene repeats vertically, in walk order: each Scene.RepeatVertically() and each
    /// Scene.Strip, which composes a scene that repeats (<see cref="SdkVerticalRepeat.Require"/>).
    /// </summary>
    internal IEnumerable<SdkStaticSetupStep> RepeatsVertically =>
        LegacySteps.Where(step => step is SdkStaticSetupStep.WorldRepeatVertically or SdkStaticSetupStep.WorldStrip);

    /// <summary>The declaration of a vertical repeat, after <see cref="SdkVerticalRepeat.Require"/> checks uniqueness.</summary>
    public SourceSpan VerticalRepeatAt => RepeatsVertically.Single().Span;

    /// <summary>The program's Scene.RepeatHorizontally declarations, in walk order (<see cref="SdkHorizontalRepeat.Require"/>).</summary>
    internal IEnumerable<SdkStaticSetupStep.WorldRepeatHorizontally> RepeatsHorizontally => LegacySteps.OfType<SdkStaticSetupStep.WorldRepeatHorizontally>();

    /// <summary>The Text.Print calls that write their cells at run time (#3233), each placed at its call, in walk order.</summary>
    public IReadOnlyList<SdkStaticSetupStep.PrintText> RuntimePrints { get; init; } = [];

    /// <summary>
    /// The run-time prints that may write the HUD (#4284): every one but the Text.Print calls proved to run only under a
    /// page that covers the HUD's rows (<see cref="HudCoveredPrints"/>), which write the page's copy of the HUD's cells,
    /// so a HUD drawn with sprites neither shows their glyphs nor counts their cells.
    /// </summary>
    public IEnumerable<SdkStaticSetupStep.PrintText> HudPrints => RuntimePrints.Where(print => !HudCoveredPrints.Contains(print.Span));

    /// <summary>
    /// Whether the program covers the scene with a page at some point (<see cref="SdkRuntimeTilemapSets.ShowsPage"/>):
    /// a run-time print made while it is covered writes the page, at its screen cells.
    /// </summary>
    public bool CoversScene { get; init; }

    /// <summary>Whether such a page is a box over some rows of the scene, which shows above it (<see cref="SdkRuntimeTilemapSets.ShowsPageBand"/>).</summary>
    public bool CoversRows { get; init; }

    // Whether a setup call declares colors: a raw or logical palette, whose later changes
    // are the screen effects' (#2395).
    public static bool IsPalette(FunctionCall call, ProgramFunctions functions, SdkResourceDeclarationRegistry resources) =>
        Portable2DResources.Calls(call, Portable2DIds.RawPaletteResourceId, functions, resources)
        || Portable2DResources.Calls(call, Portable2DIds.BackgroundPaletteResourceId, functions, resources)
        || Portable2DResources.Calls(call, Portable2DIds.SpritePaletteResourceId, functions, resources);

    public bool QueuesBoardText(Target2DCapabilities target) =>
        target.QueuesBoardText && !PlacedTiles.IsEmpty && !CoversScene;

    /// <summary>The fonts the run-time prints use, by name, each once in walk order.</summary>
    public IEnumerable<string> RuntimeFonts => RuntimePrints.Select(print => print.Font.Handle.Name).Distinct();

    /// <summary>
    /// The run-time print <paramref name="print"/>'s calls stand for, as a backend meets them: the same parse as the
    /// planner's, of the declared font, the constant position, the text and the numbers.
    /// </summary>
    public SdkStaticSetupStep.PrintText RuntimePrint(SdkTextPrint print) =>
        SdkStaticSetupPlanner.ParseRuntimePrint(print, print.Print.Name, TypedResources);

    /// <summary>The name of the font a print started by <paramref name="begin"/> writes with (#3235).</summary>
    public string PrintFont(FunctionCall begin) =>
        SdkStaticSetupPlanner.Font(begin.Parameters.ElementAt(0), begin.Name, TypedResources).Handle.Name;

    /// <summary>The build warnings for setup fills with many run-time cells (#2350), one for each fill.</summary>
    public IReadOnlyList<Diagnostic> RuntimeFillWarnings { get; init; } = [];
}

/// <summary>
/// One legacy static setup step. The hierarchy is closed: every step dispatches through
/// <see cref="ISdkStaticSetupStepVisitor"/>, so a new step does not compile until every walk of the steps handles it.
/// </summary>
public abstract record SdkStaticSetupStep
{
    private SdkStaticSetupStep()
    {
    }

    /// <summary>
    /// The author's call that produced the step, where the errors of the checks made later are placed.
    /// </summary>
    public SourceSpan Span { get; init; }

    /// <summary>Calls the visitor's method for this step.</summary>
    internal abstract void Accept(ISdkStaticSetupStepVisitor visitor);

    public sealed record PluginRawPalette(SdkPluginRawPaletteDescriptor Descriptor) : SdkStaticSetupStep
    {
        internal override void Accept(ISdkStaticSetupStepVisitor visitor) => visitor.Visit(this);
    }

    internal sealed record LogicalPalette(
        SdkResourceDeclarationDescriptor Descriptor,
        string InvocationName,
        PaletteKind Kind,
        int Slot,
        ImmutableArray<int> Colors) : SdkStaticSetupStep
    {
        internal override void Accept(ISdkStaticSetupStepVisitor visitor) => visitor.Visit(this);
    }

    internal sealed record SetTile(
        string InvocationName,
        int X,
        int Y,
        int Tile) : SdkStaticSetupStep
    {
        internal override void Accept(ISdkStaticSetupStepVisitor visitor) => visitor.Visit(this);
    }

    internal sealed record FillTiles(
        string InvocationName,
        int X,
        int Y,
        int Width,
        int Height,
        int Tile) : SdkStaticSetupStep
    {
        internal override void Accept(ISdkStaticSetupStepVisitor visitor) => visitor.Visit(this);
    }

    /// <summary>
    /// A Text.Print (#3232): from column <paramref name="X"/> of row <paramref name="Y"/> of the screen, each
    /// character's glyph of <paramref name="Font"/>, or null for a cell that shows the blank background. A column or
    /// row is null where it is not a constant, known only at run time (#3264); a setup print has both. Its
    /// <see cref="Numbers"/> take cells among the glyphs, null there, which their digits write at run time (#3235).
    /// </summary>
    public sealed record PrintText(
        string InvocationName,
        SdkPluginFontAssetResourceDeclaration Font,
        int? X,
        int? Y,
        ImmutableArray<int?> Glyphs) : SdkStaticSetupStep
    {
        /// <summary>The print's numbers, in order.</summary>
        public ImmutableArray<PrintNumber> Numbers { get; init; } = [];

        /// <summary>
        /// The runs of constant text between the numbers, each by its first cell, counted from the print's first, and
        /// its glyphs.
        /// </summary>
        internal IEnumerable<(int Offset, ImmutableArray<int?> Glyphs)> Runs()
        {
            var start = 0;
            foreach (var number in Numbers.Append(new PrintNumber(Glyphs.Length, 0, [], SourceSpan.Program)))
            {
                if (number.Offset > start)
                {
                    yield return (start, Glyphs[start..number.Offset]);
                }

                start = number.Offset + number.Width;
            }
        }

        /// <summary>The glyphs the print can show: its text's, its numbers' digits and signs, and its ASCII runs' loaded glyphs.</summary>
        internal IEnumerable<int> Loaded => Glyphs.OfType<int>().Concat(Numbers.SelectMany(number => (number.Ascii?.LoadedGlyphs ?? number.Codes).OfType<int>()));

        internal override void Accept(ISdkStaticSetupStepVisitor visitor) => visitor.Visit(this);
    }

    /// <summary>
    /// A dynamic cell run of a print (#3235, #4211): its <paramref name="Width"/> cells from cell <paramref name="Offset"/>
    /// of the print, over either the numeric alphabet (<see cref="CodeCount"/> codes: 0 to 15 a digit, 16 '-', 17 a blank)
    /// or the font's declared ASCII alphabet (<see cref="Ascii"/>, when <see cref="IsAscii"/> is true).
    /// <paramref name="Span"/> is the hole the run is.
    /// </summary>
    public sealed record PrintNumber(int Offset, int Width, ImmutableArray<int?> Codes, SourceSpan Span, SdkAsciiGlyphs? Ascii = null)
    {
        /// <summary>The codes a number's cell shows.</summary>
        internal const int CodeCount = 18;

        /// <summary>The character each code shows, in order.</summary>
        internal const string CodeCharacters = "0123456789ABCDEF- ";

        /// <summary>Whether this run indexes the font's ASCII character table rather than the 18-entry numeric table.</summary>
        public bool IsAscii => Ascii is not null;
    }

    internal sealed record WorldColumn(
        SdkResourceDeclarationDescriptor Descriptor,
        string InvocationName,
        int Index,
        ImmutableArray<int> Tiles) : SdkStaticSetupStep
    {
        internal override void Accept(ISdkStaticSetupStepVisitor visitor) => visitor.Visit(this);
    }

    internal sealed record WorldFlags(SdkResourceDeclarationDescriptor Descriptor, string InvocationName, int Index, ImmutableArray<int> Flags) : SdkStaticSetupStep
    {
        internal override void Accept(ISdkStaticSetupStepVisitor visitor) => visitor.Visit(this);
    }

    internal sealed record WorldMap(
        SdkResourceDeclarationDescriptor Descriptor,
        string InvocationName,
        int Width,
        int StreamY,
        int Height) : SdkStaticSetupStep
    {
        internal override void Accept(ISdkStaticSetupStepVisitor visitor) => visitor.Visit(this);
    }

    /// <summary>The declared world repeats every height rows, so the camera Y runs past it without end.</summary>
    internal sealed record WorldRepeatVertically(SdkResourceDeclarationDescriptor Descriptor) : SdkStaticSetupStep
    {
        internal override void Accept(ISdkStaticSetupStepVisitor visitor) => visitor.Visit(this);
    }

    /// <summary>A scene repeats every width columns, so the camera X runs past it without end: the declared SceneAsset <paramref name="Scene"/>, or the unnamed scene when null.</summary>
    internal sealed record WorldRepeatHorizontally(SdkResourceDeclarationDescriptor Descriptor, SdkResourceHandle? Scene = null) : SdkStaticSetupStep
    {
        internal override void Accept(ISdkStaticSetupStepVisitor visitor) => visitor.Visit(this);
    }

    /// <summary>
    /// A scene a statement loads: its file, and the declaration the compiler writes for it, the resource the analyzers'
    /// view gives for the statement (SdkResourceBinder.StatementDeclaration, #4946).
    /// </summary>
    public sealed record WorldLoad(SdkResourceDeclarationDescriptor Descriptor, string ResolvedPath, WorldAssetDeclaration Scene) : SdkStaticSetupStep
    {
        internal override void Accept(ISdkStaticSetupStepVisitor visitor) => visitor.Visit(this);
    }

    // A world composed from one image for the screen: its start border, fill and end border, in
    // pixels; an end of 0 mirrors the start border.
    public sealed record WorldStrip(
        SdkResourceDeclarationDescriptor Descriptor,
        string ResolvedPath,
        int Border,
        int Fill,
        int End) : SdkStaticSetupStep
    {
        internal override void Accept(ISdkStaticSetupStepVisitor visitor) => visitor.Visit(this);
    }
}

internal static class SdkStaticSetupPlanner
{
    internal static SdkStaticSetupPlan Create(
        SdkProgramIndex index,
        IEnumerable<SdkTypedResourceDeclaration> typedResources,
        SdkResourceDeclarationRegistry resourceDeclarations,
        string? baseDirectory,
        IReadOnlySet<string> sdkServices,
        string target,
        IReadOnlyList<string>? worldTileKinds = null,
        IReadOnlyDictionary<int, SourceSpan>? collectCalls = null,
        IReadOnlyList<WorldSetTileName>? worldSetTileNames = null,
        SdkHud? hud = null)
    {
        var typed = typedResources.ToImmutableArray();
        hud ??= SdkHud.None;
        if (index.Main is null)
        {
            return new SdkStaticSetupPlan(typed, []) { WorldTileKinds = worldTileKinds ?? [], CollectCalls = collectCalls ?? ImmutableDictionary<int, SourceSpan>.Empty, WorldSetTileNames = worldSetTileNames ?? [] };
        }

        var steps = ImmutableArray.CreateBuilder<SdkStaticSetupStep>();
        string spell(string name) => $"'{index.Functions.Spell(name)}'";
        var runtimeSets = SdkRuntimeTilemapSets.Find(index.Main.Block, index.Functions, resourceDeclarations, hud);
        RequireSetupPosition(runtimeSets, index, resourceDeclarations, sdkServices, spell);

        foreach (var (call, descriptor, print, site) in SdkDirectCallTraversal.Enumerate(
                     index.Main.Block,
                     index.Functions,
                     resourceDeclarations))
        {
            void add(SdkStaticSetupStep step) => steps.Add(step with { Span = call.Span });

            // A print, met where its call stands with the text it prints (#3404), drawn with the setup unless it
            // runs at run time (#3235); its start and its parts are that print's.
            if (SdkTextPrint.IsPrintCall(call, index.Functions, resourceDeclarations))
            {
                if (print is not null && !runtimeSets.IsRuntimePrint(print, site, inSetupPosition: true))
                {
                    add(ParsePrint(print, spell(call.Name), typed));
                }

                continue;
            }

            // A set that is no setup cell, whose argument is not a constant or which follows a run-time write, is
            // written at run time by the backends, as they do outside setup position.
            if (runtimeSets.IsRuntimeSet(call, site, index.Functions, resourceDeclarations, inSetupPosition: true))
            {
                continue;
            }

            if (descriptor is not null)
            {
                add(ParseResource(
                    call,
                    descriptor,
                    index.Functions,
                    resourceDeclarations,
                    baseDirectory,
                    index.Functions.Spell(call.Name),
                    typed));
            }
        }

        RefuseCellsBeforeScenes(typed, steps);
        RefuseSecondScenes(typed, steps, target);
        RefuseDuplicatePalettes(typed, steps);
        SdkStaticSetupStep.PrintText[] runtimePrints =
            [.. runtimeSets.RuntimePrints.Select(print => ParseRuntimePrint(print, spell(print.Print.Name), typed))];
        var prints = steps.OfType<SdkStaticSetupStep.PrintText>().Concat(runtimePrints).ToArray();
        // A scene built from world columns and a world map takes the tile numbers its source gives, which leave the glyphs
        // no place; a scene that numbers its own tiles gives them the first (SceneGlyphs, #3234).
        if (prints.Length != 0 && steps.Any(step => step is SdkStaticSetupStep.WorldMap))
        {
            throw PrintOverMap(prints[0]);
        }

        var scenes = SceneNames(typed, steps);
        SdkLoadedFont[] fonts =
        [
            .. typed.OfType<SdkPluginFontAssetResourceDeclaration>()
                .Select(font => (font, glyphs: prints.Where(print => print.Font == font).SelectMany(print => print.Loaded).ToArray()))
                .Where(used => used.glyphs.Length != 0)
                .Select(used => SdkLoadedFont.Load(
                    used.font,
                    [.. typed.OfType<SdkPluginIconAssetResourceDeclaration>()],
                    used.glyphs,
                    prints.First(print => print.Font == used.font).Span,
                    prints.Where(print => print.Font == used.font).SelectMany(print => print.Numbers))),
        ];
        return new SdkStaticSetupPlan(typed, steps.ToImmutable())
        {
            RuntimePrints = runtimePrints,
            CoversScene = runtimeSets.ShowsPage,
            CoversRows = runtimeSets.ShowsPageBand,
            Hud = hud,
            Fonts = fonts,
            SceneGlyphs = scenes.Length != 0 ? new SdkSceneGlyphs(fonts, scenes) : SdkSceneGlyphs.None,
            WorldTileKinds = worldTileKinds ?? [],
            CollectCalls = collectCalls ?? ImmutableDictionary<int, SourceSpan>.Empty,
            WorldSetTileNames = WithCollectedTiles(worldSetTileNames ?? [], typed, steps, baseDirectory, worldTileKinds ?? [], collectCalls),
            PlacedTiles = runtimeSets.PlacedTiles,
            RuntimeFillWarnings =
            [
                .. runtimeSets.FillWarnings(
                    (call, function, ordinal) => (
                        QuotedCall(call, function, ordinal, index, resourceDeclarations, spell),
                        AuthoredCall(call, function, ordinal, index, resourceDeclarations).Span),
                    spell),
            ],
        };
    }

    /// <summary>
    /// Refuses a setup call out of setup position in the program the index reads, whatever arm a constant condition
    /// selects: a check over every arm, which the frontend runs before it removes those arms (#2880).
    /// </summary>
    internal static void RequireSetupPosition(
        SdkProgramIndex index,
        SdkResourceDeclarationRegistry resourceDeclarations,
        IReadOnlySet<string> sdkServices)
    {
        if (index.Main is { } main)
        {
            RequireSetupPosition(
                SdkRuntimeTilemapSets.Find(main.Block, index.Functions, resourceDeclarations),
                index,
                resourceDeclarations,
                sdkServices,
                name => $"'{index.Functions.Spell(name)}'");
        }
    }

    // A resource declaration other than a run-time set has no run-time form: static setup draws it, and only in setup
    // position (#2380).
    private static void RequireSetupPosition(
        SdkRuntimeTilemapSets runtimeSets,
        SdkProgramIndex index,
        SdkResourceDeclarationRegistry resourceDeclarations,
        IReadOnlySet<string> sdkServices,
        Func<string, string> spell)
    {
        if (runtimeSets.OutOfSetup is [var outOfSetup, ..])
        {
            throw OutsideSetup(outOfSetup, index, name => sdkServices.Contains(name), resourceDeclarations, spell);
        }
    }

    // The one diagnostic for a resource declaration static setup never reaches: it quotes the call with its arguments as
    // the author wrote them and names the function that holds it, which places it on that call, not on another call of
    // the same name, and what takes it out of setup: the if or
    // loop it stands in, or the one its function is called from. A managed game's frame loop is the SDK's, not the
    // author's, so from it the diagnostic names the game function the loop calls, such as Update. An if or a loop is
    // the SDK's when it calls an SDK service, which no author source may call; a program whose Main reaches one, through
    // the inline functions it calls such as Game.Run, runs a managed game, whose setup is Start. It says why the call
    // does nothing there and where to write it.
    private static CompilerDiagnosticException OutsideSetup(
        SetupCallOutOfSetup outOfSetup,
        SdkProgramIndex index,
        Func<string, bool> isService,
        SdkResourceDeclarationRegistry resourceDeclarations,
        Func<string, string> spell)
    {
        var (call, function, _, leftAt, leftIn, entered) = outOfSetup;
        var where = (leftAt is not null && ServiceCalls.Any(leftAt, isService), entered) switch
        {
            (true, { } game) when game != function => $", called from {spell(game)},",
            (true, _) => string.Empty,
            (false, null) => " inside an if or a loop",
            (false, _) => $", called from an if or a loop in {spell(leftIn)},",
        };
        var (setup, outside, start) = ServiceCalls.Any(index.Main!.Block, isService, index.Functions)
            ? ("Main or Start", "an if, a loop, Update or Draw", "Start")
            : ("Main", "an if or a loop", "Main");
        var hint = SdkRuntimeTilemapSets.IsTilemapWrite(call, index.Functions, resourceDeclarations)
            ? $", or use {SdkRuntimeTilemapSets.Call} for cells written later"
            : SdkStaticSetupPlan.IsPalette(call, index.Functions, resourceDeclarations)
                ? ", or use Screen.Play with Effect.FadeOut, Effect.FadeIn or Effect.Flash to change the colors later, or draw a sprite with effect: Effect.Blink to make it blink"
                : string.Empty;
        return Diagnostics.Error(
            AuthoredCall(call, function, outOfSetup.Ordinal, index, resourceDeclarations).Span,
            Portable2DDiagnosticCodes.SdkCallOutsideSetup,
            $"{QuotedCall(outOfSetup.Call, outOfSetup.Function, outOfSetup.Ordinal, index, resourceDeclarations, spell)} in function {spell(function)}{where} is setup, which the program draws once when it starts, so it works only at the top level of {setup} or in a helper called there, not inside {outside}; move it to the top level of {start}{hint}.");
    }

    // The call as the author wrote it, in single quotes, so the message tells the reader which call
    // it is about and not another call of the same name. The walk expanded the call (a helper's parameters are the caller's
    // arguments, a loop variable is renamed), so it is found again in the holder's own body, where the n-th
    // resource-declaration statement is the one the walk met n-th in the expansion of that body. A declared resource the
    // call names, such as a print's font, is the binder's symbol there, written back as its name.
    private static string QuotedCall(FunctionCall call, string function, int ordinal, SdkProgramIndex index, SdkResourceDeclarationRegistry resources, Func<string, string> spell)
    {
        index.Functions.TryGetValue(function, out var holder);
        call = AuthoredCall(call, function, ordinal, index, resources);
        var write = LanguageFrontend.SourceTextWriter(index.Functions.Values, index.Structs.Values, index.Declarations);
        var arguments = call.Parameters.Select(argument =>
            argument is IdentifierSyntax identifier && resources.TryResolveHandle(identifier.Identifier, out var handle)
                ? handle.Name
                : write(argument, holder));
        return $"{spell(call.Name)[..^1]}({string.Join(", ", arguments)})'";
    }

    // The call as the holder's own body spells it, which carries the place the author wrote it at.
    private static FunctionCall AuthoredCall(FunctionCall call, string function, int ordinal, SdkProgramIndex index, SdkResourceDeclarationRegistry resources) =>
        index.Functions.TryGetValue(function, out var holder)
            ? ResourceStatements.At(holder.Block, ordinal, index.Functions, resources) ?? call
            : call;

    // The resource-declaration statement of a body at an ordinal, in the order the Finder meets them.
    private sealed class ResourceStatements(
        int ordinal,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resources) : SyntaxWalker
    {
        private FunctionCall? found;
        private int seen;

        internal static FunctionCall? At(
            BlockSyntax body,
            int ordinal,
            ProgramFunctions functions,
            SdkResourceDeclarationRegistry resources)
        {
            var walker = new ResourceStatements(ordinal, functions, resources);
            walker.Visit(body);
            return walker.found;
        }

        protected override void VisitExpressionStatement(ExpressionStatementSyntax node)
        {
            if (node.Expression is FunctionCall call && SdkRuntimeTilemapSets.IsResourceStatement(call, functions, resources) && seen++ == ordinal)
            {
                found = call;
            }

            base.VisitExpressionStatement(node);
        }
    }

    // Whether a node calls an SDK service; given the program's functions, also through the bodies of the non-extern
    // functions it calls, each entered once.
    private sealed class ServiceCalls(Func<string, bool> isService, ProgramFunctions? functions) : SyntaxWalker
    {
        private readonly HashSet<string> entered = new(StringComparer.Ordinal);
        private bool found;

        internal static bool Any(ISyntax node, Func<string, bool> isService, ProgramFunctions? functions = null)
        {
            var walker = new ServiceCalls(isService, functions);
            walker.Visit(node);
            return walker.found;
        }

        protected override void VisitFunctionCall(FunctionCall node)
        {
            found |= isService(node.Name);
            base.VisitFunctionCall(node);
            if (functions is not null && functions.TryGetValue(node.Name, out var function) && !function.IsExtern && entered.Add(node.Name))
            {
                Visit(function.Block);
            }
        }
    }

    // A palette slot has one explicit declaration, a top-level declaration or a setup call; a setup call that a helper
    // makes each time it is called is one declaration while it gives the slot the same colors.
    private static void RefuseDuplicatePalettes(ImmutableArray<SdkTypedResourceDeclaration> typed, ImmutableArray<SdkStaticSetupStep>.Builder steps)
    {
        var palettes = typed.OfType<SdkPluginPaletteResourceDeclaration>()
            .Select(palette => (Kind: palette.Descriptor.Kind.ToString(), palette.Descriptor.Slot, Tones: palette.Descriptor.Tones, At: palette.Span))
            .Concat(steps.OfType<SdkStaticSetupStep.LogicalPalette>()
                .Select(palette => (Kind: palette.Kind.ToString(), palette.Slot, Tones: (IReadOnlyList<int>)palette.Colors, At: palette.Span)));
        var declared = new Dictionary<(string Kind, int Slot), (SourceSpan At, IReadOnlyList<int> Tones)>();
        foreach (var palette in palettes)
        {
            if (declared.TryAdd((palette.Kind, palette.Slot), (palette.At, palette.Tones)))
            {
                continue;
            }

            var first = declared[(palette.Kind, palette.Slot)];
            if (first.At != palette.At || !first.Tones.SequenceEqual(palette.Tones))
            {
                throw Diagnostics.Error(palette.At, DiagnosticCodes.ResourceDeclaration,
                    $"duplicate Palette.{palette.Kind} declaration for slot {palette.Slot}; keep one explicit override.");
            }
        }
    }

    // A setup cell is drawn when the program starts. In a program of several scenes no scene is active then, so no
    // scene's tileset numbers the cell's tile (#2368): the cell fails the build, on every target alike.
    private static void RefuseCellsBeforeScenes(ImmutableArray<SdkTypedResourceDeclaration> typed, ImmutableArray<SdkStaticSetupStep>.Builder steps)
    {
        var scenes = typed.OfType<WorldAssetDeclaration>().Count();
        if (scenes < 2)
        {
            return;
        }

        foreach (var step in steps)
        {
            (string Call, int Tile)? cell = step switch
            {
                SdkStaticSetupStep.SetTile set => (set.InvocationName, set.Tile),
                SdkStaticSetupStep.FillTiles fill => (fill.InvocationName, fill.Tile),
                _ => null,
            };
            if (cell is { } refused)
            {
                throw Diagnostics.Error(
                    step.Span,
                    DiagnosticCodes.SdkArgumentForm,
                    $"{refused.Call} with constant arguments is setup: it draws its cells when the program starts, at the top level of Main or Start, before any of its {scenes} scenes is active, "
                    + $"so no scene's tileset numbers tile {refused.Tile}. Write the cell with {WorldTileChanges.Call}(x, y, \"name\") and the name Tiled gives the tile, "
                    + "or declare a single scene, whose tileset numbers the setup's tiles.");
            }
        }
    }

    // A program shows one scene: the one a scene statement (a world map, a statement-form world load or a world strip)
    // gives it, or the SceneAsset scenes it declares, which it activates. Two cannot both show, so a second scene source
    // fails the build at its call, on every target alike (#1833).
    private static void RefuseSecondScenes(ImmutableArray<SdkTypedResourceDeclaration> typed, ImmutableArray<SdkStaticSetupStep>.Builder steps, string target)
    {
        const string load = SdkTileAnimationPlan.LoadedWorld;
        var first = typed.OfType<WorldAssetDeclaration>().FirstOrDefault() is { } scene ? $"SceneAsset {scene.Handle.Name}" : null;
        foreach (var step in steps)
        {
            var source = step switch
            {
                SdkStaticSetupStep.WorldMap map => map.InvocationName,
                SdkStaticSetupStep.WorldLoad => $"'{load}'",
                SdkStaticSetupStep.WorldStrip => $"'{SdkWorldStrip.Declaration}'",
                _ => null,
            };
            if (source is null)
            {
                continue;
            }

            if (first is null)
            {
                first = source;
                continue;
            }

            throw Diagnostics.Error(
                step.Span,
                DiagnosticCodes.SdkArgumentForm,
                $"Target '{target}': {source} is a second scene beside {first}. A program shows one scene, the one a Scene.Map, {load} or {SdkWorldStrip.Declaration} statement gives it, "
                + "or the SceneAsset scenes it declares, which it activates. Keep one scene statement, or declare each scene as a SceneAsset, "
                + $"such as SceneAsset Level = {load}(\"level.tmj\"), and activate it.");
        }
    }

    // The names the program's SetTile calls use, then the tiles a changed cell of a kind the game collects shows once
    // Scene.Collect takes it (#3710), read from the Tiled maps of the program's scenes (SdkStaticSetupPlan.TiledScenes).
    // A program that draws no tile or collects none reads no map for it.
    private static IReadOnlyList<WorldSetTileName> WithCollectedTiles(
        IReadOnlyList<WorldSetTileName> names,
        ImmutableArray<SdkTypedResourceDeclaration> typed,
        IEnumerable<SdkStaticSetupStep> steps,
        string? baseDirectory,
        IReadOnlyList<string> tileKinds,
        IReadOnlyDictionary<int, SourceSpan>? collectCalls)
    {
        if (names.Count == 0 || collectCalls is not { Count: > 0 })
        {
            return names;
        }

        var maps = SdkStaticSetupPlan.TiledScenes(typed, steps, baseDirectory).Select(scene => LogicalTiledMapImporter.Load(scene.Path));
        return WorldTileChanges.WithCollectedTiles(names, maps, tileKinds, collectCalls);
    }

    // The scenes of the program that number their own background tiles, as a declared scene, a world load and a world
    // strip do, from their art (a world map's are the numbers its source gives): a declared one by its declaration, the
    // others by their file.
    private static string[] SceneNames(ImmutableArray<SdkTypedResourceDeclaration> typed, IEnumerable<SdkStaticSetupStep> steps) =>
    [
        .. typed.OfType<WorldAssetDeclaration>().Select(scene => scene.Handle.Name),
        .. steps.Select(step => step switch
        {
            SdkStaticSetupStep.WorldLoad load => SdkSceneGlyphs.SceneName(load.ResolvedPath),
            SdkStaticSetupStep.WorldStrip strip => SdkSceneGlyphs.SceneName(strip.ResolvedPath),
            _ => null,
        }).OfType<string>(),
    ];

    private static CompilerDiagnosticException PrintOverMap(SdkStaticSetupStep.PrintText print) => Diagnostics.Error(
        print.Span,
        DiagnosticCodes.SdkArgumentForm,
        $"{print.InvocationName} does not draw yet in a program that builds a scene from columns and a map, whose tile numbers leave its glyphs no place; draw the text with tiles of the scene's tileset instead.");

    /// <summary>
    /// A Text.Print that writes its cells at run time (#3233), as the planner and the backends parse it, named
    /// <paramref name="invocationName"/> in its messages: the setup print's parse, at the call, whose column or row may
    /// be known only at run time (#3264).
    /// </summary>
    internal static SdkStaticSetupStep.PrintText ParseRuntimePrint(
        SdkTextPrint calls,
        string invocationName,
        ImmutableArray<SdkTypedResourceDeclaration> typed)
    {
        var print = ParsePrint(calls, invocationName, typed) with { Span = calls.Print.Span };
        if (print is { X: null } or { Y: null } && print.Glyphs.Length > MostRunTimePlacedCharacters)
        {
            throw Diagnostics.Error(
                calls.Print.Parameters.ElementAt(3).Span,
                DiagnosticCodes.SdkArgumentForm,
                $"{invocationName} at a column or row that is not a constant takes at most {MostRunTimePlacedCharacters} characters, which the run-time "
                + $"placement counts in a byte, and this text has {print.Glyphs.Length}; print it in parts of at most {MostRunTimePlacedCharacters}.");
        }

        return print;
    }

    // The characters a print whose column or row is not a constant may have: the routines that place it at run time count
    // them, and the ones before the screen's left edge, in a byte (#3264).
    private const int MostRunTimePlacedCharacters = 255;

    private static SdkStaticSetupStep ParseResource(
        FunctionCall call,
        SdkResourceDeclarationDescriptor descriptor,
        ProgramFunctions functions,
        SdkResourceDeclarationRegistry resourceDeclarations,
        string? baseDirectory,
        string spelling,
        ImmutableArray<SdkTypedResourceDeclaration> typed)
    {
        var lowered = call;
        if (descriptor.ResourceId is Portable2DIds.TilemapSetResourceId or Portable2DIds.TilemapFillResourceId)
        {
            call = SdkRuntimeTilemapSets.PlanOperands(call, functions);
        }
        call = new FunctionCall($"'{spelling}'", call.Parameters).From(lowered);
        RequireSceneArguments(descriptor.ResourceId, call.Name, call.Parameters.Count(), call.Span);
        // A palette is the one resource of its id, which says what it plans (#4950).
        switch (descriptor.ResourceId)
        {
            case Portable2DIds.RawPaletteResourceId:
                return ParseRawPalette(call);
            case Portable2DIds.BackgroundPaletteResourceId:
                return ParseLogicalPalette(call, descriptor, PaletteKind.Background);
            case Portable2DIds.SpritePaletteResourceId:
                return ParseLogicalPalette(call, descriptor, PaletteKind.Sprite);
        }

        return descriptor.ResourceId switch
        {
            Portable2DIds.TilemapSetResourceId => ParseTilemapSetup(call, fill: false),
            Portable2DIds.TilemapFillResourceId => ParseTilemapSetup(call, fill: true),
            Portable2DIds.WorldColumnResourceId => ParseWorldColumn(call, descriptor),
            Portable2DIds.WorldFlagsResourceId => ParseWorldFlags(call, descriptor),
            Portable2DIds.WorldMapResourceId => ParseWorldMap(call, descriptor),
            Portable2DIds.WorldRepeatVerticallyResourceId or Portable2DIds.WorldRepeatHorizontallyResourceId => ParseWorldRepeat(call, descriptor, typed),
            Portable2DIds.WorldAssetResourceId => ParseWorldLoad(call, functions[lowered.Name], descriptor, resourceDeclarations, baseDirectory),
            Portable2DIds.WorldStripResourceId => ParseWorldStrip(call, spelling, functions[lowered.Name], descriptor, baseDirectory),
            _ => throw new InternalCompilerError($"SDK resource '{descriptor.ResourceId}' is not a static setup resource."),
        };
    }

    private static SdkStaticSetupStep ParseTilemapSetup(FunctionCall call, bool fill)
    {
        SdkCallReader.RequireArity(call, fill ? 5 : 3);
        return fill
            ? new SdkStaticSetupStep.FillTiles(call.Name, ConstArg(call, 0), ConstArg(call, 1), ConstArg(call, 2), ConstArg(call, 3), ConstArg(call, 4))
            : new SdkStaticSetupStep.SetTile(call.Name, ConstArg(call, 0), ConstArg(call, 1), ConstArg(call, 2));
    }

    /// <summary>The declared font <paramref name="argument"/>, a print's, names by its handle.</summary>
    internal static SdkPluginFontAssetResourceDeclaration Font(ExpressionSyntax argument, string invocationName, ImmutableArray<SdkTypedResourceDeclaration> typed) =>
        Declared(argument, typed.OfType<SdkPluginFontAssetResourceDeclaration>())
        ?? throw Diagnostics.Error(argument.Span, DiagnosticCodes.SdkArgumentForm,
            $"{invocationName} argument 1 must be the name of a declared font, such as Ui of FontAsset Ui = Font.Asset(...).");

    // The declared icon among icons that argument, an icon hole of a print, names by its handle (#3376): an icon a local,
    // field or parameter holds is a handle here already (SdkResourceSelectorLowering), and any other form is refused
    // before, as for every asset.
    private static SdkPluginIconAssetResourceDeclaration Icon(ExpressionSyntax argument, IReadOnlyList<SdkPluginIconAssetResourceDeclaration> icons) =>
        Declared(argument, icons)
        ?? throw new InternalCompilerError($"An icon hole of a print reached its setup as '{argument.GetType().Name}', not a declared icon's handle.");

    // The declaration among declared that argument names by its handle, as the binder writes every reference to a
    // declared asset, or null when it names none of them.
    private static T? Declared<T>(ExpressionSyntax argument, IEnumerable<T> declared) where T : class, SdkTypedResourceDeclaration =>
        argument is IdentifierSyntax { Identifier: var symbol }
            ? declared.FirstOrDefault(declaration => declaration.Handle.Symbol == symbol)
            : null;

    // A print's calls (#3235): the font is a declared one, which the binder named by its handle; each text is a literal,
    // where a character the font lacks is reported, also when the print is a helper's that the literal was passed to,
    // each number's digits and signs are glyphs of the font too, or an error at its hole, and each icon is the font's
    // glyph after its characters (SdkLoadedFont.IconGlyph). A print whose column or row is not a constant, or that shows
    // a number, runs at run time (SdkRuntimeTilemapSets).
    private static SdkStaticSetupStep.PrintText ParsePrint(
        SdkTextPrint calls,
        string invocationName,
        ImmutableArray<SdkTypedResourceDeclaration> typed)
    {
        var font = Font(calls.Font, invocationName, typed);
        IReadOnlyList<int?> Glyphs(string text, SourceSpan at, bool number) => Portable2DResources.Glyphs(font.Descriptor, text, number, at);
        var glyphs = ImmutableArray.CreateBuilder<int?>();
        var numbers = ImmutableArray.CreateBuilder<SdkStaticSetupStep.PrintNumber>();
        foreach (var (kind, part, _) in calls.Parts)
        {
            if (kind == Portable2DIds.TextCellsResourceId)
            {
                glyphs.AddRange(Glyphs(SdkTextPrint.Text(part), part.Parameters.ElementAt(0).Span, number: false));
                continue;
            }

            if (kind == Portable2DIds.TextIconResourceId)
            {
                SdkPluginIconAssetResourceDeclaration[] icons = [.. typed.OfType<SdkPluginIconAssetResourceDeclaration>()];
                glyphs.Add(SdkLoadedFont.IconGlyph(font, icons, Icon(part.Parameters.ElementAt(0), icons)));
                continue;
            }

            var width = SdkTextPrint.Constant(part, 0);
            var radix = SdkTextPrint.Constant(part, 1);
            var span = part.Parameters.ElementAt(0).Span;
            if (radix == 0)
            {
                var ascii = SdkAsciiGlyphs.From(font.Descriptor);
                numbers.Add(new SdkStaticSetupStep.PrintNumber(glyphs.Count, width, [], span, ascii));
            }
            else
            {
                var signed = SdkTextPrint.Constant(part, 2) != 0;
                var shown = SdkStaticSetupStep.PrintNumber.CodeCharacters[..radix] + (signed ? "-" : string.Empty);
                var bound = Glyphs(shown, span, number: true);
                var blank = Glyphs(" ", span, number: true)[0];
                numbers.Add(new SdkStaticSetupStep.PrintNumber(
                    glyphs.Count,
                    width,
                    [.. Enumerable.Range(0, SdkStaticSetupStep.PrintNumber.CodeCount).Select(code => code < radix ? bound[code] : code == 16 ? signed ? bound[radix] : null : code == 17 ? blank : null)],
                    span));
            }

            glyphs.AddRange(Enumerable.Repeat<int?>(null, width));
        }

        return new SdkStaticSetupStep.PrintText(
            invocationName,
            font,
            SdkTextPrint.Position(calls.X),
            SdkTextPrint.Position(calls.Y),
            glyphs.ToImmutable())
        {
            Numbers = numbers.ToImmutable(),
        };
    }

    // The scene's load, column and flags calls take argument lists the bind leaves to the SDK. Those the program view gives
    // are judged before the analyzers, so no check of the program's scene takes an incomplete call for a missing one; the
    // plan judges every one it reads, a text sink's included, which the view does not give.
    internal static void RequireSceneArguments(SdkPluginProgramViewBuilder program)
    {
        foreach (var (at, function, resource, count) in program.ResourceCalls())
        {
            RequireSceneArguments(resource, function.Container is { } type ? $"'{type.Name}.{function.Name}'" : $"'{function.Name}'", count, at);
        }
    }

    private static void RequireSceneArguments(string resource, string name, int count, SourceSpan at)
    {
        var expected = resource switch
        {
            Portable2DIds.WorldAssetResourceId when count != 1 => $"1 arguments, got {count}",
            Portable2DIds.WorldColumnResourceId when count < 2 => "an index and at least one tile",
            Portable2DIds.WorldFlagsResourceId when count < 2 => "an index and at least one flag value",
            _ => null,
        };
        if (expected is not null)
        {
            throw Diagnostics.Error(at, DiagnosticCodes.SdkArgumentForm, $"{name} expects {expected}.");
        }
    }

    private static SdkStaticSetupStep ParseRawPalette(FunctionCall call)
    {
        SdkCallReader.RequireArity(call, 2);
        return new SdkStaticSetupStep.PluginRawPalette(new SdkPluginRawPaletteDescriptor(call.Name, [ConstArg(call, 0), ConstArg(call, 1)]));
    }

    private static SdkStaticSetupStep ParseLogicalPalette(
        FunctionCall call,
        SdkResourceDeclarationDescriptor descriptor,
        PaletteKind kind)
    {
        SdkCallReader.RequireArity(call, 5);
        return new SdkStaticSetupStep.LogicalPalette(
            descriptor,
            call.Name,
            kind,
            ConstArg(call, 0),
            call.Parameters.Skip(1).Select((_, index) => ConstArg(call, index + 1)).ToImmutableArray());
    }

    private static SdkStaticSetupStep ParseWorldColumn(FunctionCall call, SdkResourceDeclarationDescriptor descriptor)
    {
        var args = call.Parameters.ToList();
        return new SdkStaticSetupStep.WorldColumn(
            descriptor,
            call.Name,
            SdkCallReader.ConstValue(args[0], $"{call.Name} argument 1"),
            args.Skip(1)
                .Select((arg, index) => SdkCallReader.ConstValue(arg, $"{call.Name} argument {index + 2}"))
                .ToImmutableArray());
    }

    private static SdkStaticSetupStep ParseWorldFlags(FunctionCall call, SdkResourceDeclarationDescriptor descriptor)
    {
        var args = call.Parameters.ToList();
        return new SdkStaticSetupStep.WorldFlags(
            descriptor,
            call.Name,
            SdkCallReader.ConstValue(args[0], $"{call.Name} argument 1"),
            args.Skip(1)
                .Select((arg, index) => SdkCallReader.ConstValue(arg, $"{call.Name} argument {index + 2}"))
                .ToImmutableArray());
    }

    private static SdkStaticSetupStep ParseWorldMap(FunctionCall call, SdkResourceDeclarationDescriptor descriptor)
    {
        SdkCallReader.RequireArity(call, 3);
        return new SdkStaticSetupStep.WorldMap(
            descriptor,
            call.Name,
            ConstArg(call, 0),
            ConstArg(call, 1),
            ConstArg(call, 2));
    }

    // The axis is the resource's: world_repeat_x repeats a declared SceneAsset (1 arg) or the unnamed scene (0 args)
    // horizontally, and world_repeat_y the scene vertically.
    private static SdkStaticSetupStep ParseWorldRepeat(
        FunctionCall call,
        SdkResourceDeclarationDescriptor descriptor,
        ImmutableArray<SdkTypedResourceDeclaration> typed)
    {
        if (descriptor.ResourceId == Portable2DIds.WorldRepeatHorizontallyResourceId)
        {
            var args = call.Parameters.ToList();
            if (args.Count == 0)
            {
                return new SdkStaticSetupStep.WorldRepeatHorizontally(descriptor);
            }

            if (args.Count != 1)
            {
                throw Diagnostics.Error(
                    call.Span,
                    DiagnosticCodes.SdkArgumentForm,
                    $"{call.Name} expects at most 1 argument (a declared SceneAsset, or none for an unnamed scene), got {args.Count}.");
            }

            var argument = args[0];
            var world = Declared(argument, typed.OfType<WorldAssetDeclaration>())
                ?? throw Diagnostics.Error(
                    argument.Span,
                    DiagnosticCodes.SdkArgumentForm,
                    $"{call.Name} argument 1 must be the name of a declared scene, such as Level of SceneAsset Level = {SdkTileAnimationPlan.LoadedWorld}(...).");
            return new SdkStaticSetupStep.WorldRepeatHorizontally(descriptor, world.Handle);
        }

        SdkCallReader.RequireArity(call, 0);
        return descriptor.ResourceId switch
        {
            Portable2DIds.WorldRepeatVerticallyResourceId => new SdkStaticSetupStep.WorldRepeatVertically(descriptor),
            _ => throw new InternalCompilerError($"SDK resource '{descriptor.ResourceId}' repeats a scene on no axis."),
        };
    }

    private static SdkStaticSetupStep ParseWorldStrip(
        FunctionCall call,
        string spelling,
        FunctionSyntax function,
        SdkResourceDeclarationDescriptor descriptor,
        string? baseDirectory)
    {
        var arguments = LanguageFrontend.BindHelperArguments(function, new FunctionCall(spelling, call.Parameters).From(call));
        var bound = new FunctionCall(call.Name, function.Parameters.Select(parameter => arguments[parameter.Name])).From(call);
        return new SdkStaticSetupStep.WorldStrip(
            descriptor,
            SdkCallReader.ResolveHostPath(SdkCallReader.StringArg(bound, 0), baseDirectory),
            ConstArg(bound, 1),
            ConstArg(bound, 2),
            ConstArg(bound, 3));
    }

    private static SdkStaticSetupStep ParseWorldLoad(
        FunctionCall call,
        FunctionSyntax factory,
        SdkResourceDeclarationDescriptor descriptor,
        SdkResourceDeclarationRegistry resourceDeclarations,
        string? baseDirectory)
    {
        var path = SdkCallReader.StringArg(call, 0);
        if (!resourceDeclarations.TryResolveFactoryByResourceId(descriptor.ResourceId, factory.Span, call.Span, out var contract))
        {
            throw new InternalCompilerError($"The statement-form scene factory '{call.Name}' has no resource contract.");
        }

        return new SdkStaticSetupStep.WorldLoad(
            descriptor,
            SdkCallReader.ResolveHostPath(path, baseDirectory),
            new WorldAssetDeclaration(SdkResourceBinder.StatementHandle(contract, path), path, call.Span));
    }

    private static int ConstArg(FunctionCall call, int index) =>
        SdkCallReader.ConstValue(call.Parameters.ElementAt(index), $"{call.Name} argument {index + 1}");
}
