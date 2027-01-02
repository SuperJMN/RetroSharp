namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.NES;
using RetroSharp.Language.Frontend;

/// <summary>
/// Portable2D's static setup on the NES (ADR 0019): the program's scenes, worlds, fonts and logical palettes, which
/// <see cref="SdkStaticSetupWalk"/> drives, laid out beside the object patterns of the same build as the background the
/// boot loads and the run time reads (<see cref="NesBackgroundImage"/>).
/// </summary>
internal sealed class Portable2DNesBackgroundSetup
{
    private Portable2DNesBackgroundSetup(NesBackgroundSetup setup, Portable2DNesSpritePatterns sprites)
    {
        ObjectPatterns = sprites;
        var plan = sprites.StaticSetup;
        AudioOperations = sprites.AudioOperations();
        Palettes = new NesPalettes();
        var splitsHud = plan.Hud.UnderScrollingCamera(plan.Camera);
        SplitTopRow = splitsHud ? plan.Hud.Top : null;
        Background = new NesBackgroundWorld(
            setup.PathOf,
            // A split shows rows past the scenes', so the boot and each activation upload the four name tables.
            plan.Camera.StreamsRows || splitsHud,
            Palettes,
            // The images show each scene from its camera's start (#3611, #3666) on the axes the camera's description
            // says (#3631).
            plan.Camera,
            // A camera that never moves horizontally shows the left name tables only, so a split takes the right ones
            // and the scenes leave them (#3361).
            splitsHud && !plan.Camera.StreamsColumns ? 32 : 64);
    }

    internal NesPalettes Palettes { get; }

    /// <summary>The music and sound effects the setup declares, compiled for the APU.</summary>
    internal Portable2DNesAudioAssets Audio { get; } = new();

    /// <summary>The audio operations the program calls.</summary>
    internal IReadOnlyList<SdkAudioCall> AudioOperations { get; }

    /// <summary>
    /// Whether the program has the audio driver: it calls audio or declares music or sound effects, whose streams the ROM
    /// carries.
    /// </summary>
    internal bool UsesAudio => AudioOperations.Count != 0 || Audio.Any;

    internal NesBackgroundWorld Background { get; }

    /// <summary>The scenes the static setup activates, as it builds them; null when it activates none.</summary>
    internal NesActivatedMaps? CompiledWorlds { get; set; }

    /// <summary>What Portable2D reads of the scenes <see cref="CompiledWorlds"/> holds, in its order; null when it activates none.</summary>
    internal IReadOnlyList<Portable2DNesActivatedScene>? ActivatedScenes { get; set; }

    /// <summary>The glyphs of the program's prints (#3232).</summary>
    internal SdkGlyphTiles Glyphs { get; private set; } = SdkGlyphTiles.None;

    internal SdkStaticSetupPlan StaticSetupPlan => ObjectPatterns.StaticSetup;

    /// <summary>The program's camera, as the frontend describes it once for the build (<see cref="SdkStaticSetupPlan.Camera"/>).</summary>
    internal SdkCameraStreamingFeatures CameraStreaming => StaticSetupPlan.Camera;

    /// <summary>The tenant of the object patterns of the same build.</summary>
    internal Portable2DNesSpritePatterns ObjectPatterns { get; }
    internal SdkKeptCells KeptCells => ObjectPatterns.KeptCells;
    internal SdkRuntimeTilemapSets TilemapSets { get; set; } = null!;

    private int? SplitTopRow { get; }
    internal bool ShowsSplit(int row) => SplitTopRow is { } top && row >= top;

    /// <summary>The background the boot loads and the run time reads, once the object palettes are placed.</summary>
    internal Portable2DNesImage Image { get; private set; } = null!;

    /// <summary>The scenes as Portable2D's run-time code reads them, which <see cref="Image"/> leaves out.</summary>
    internal Portable2DNesScenes Scenes { get; private set; } = null!;

    /// <summary>
    /// The walk over the program's static setup, then the object palettes placed in palette RAM, then the background as
    /// plain data.
    /// </summary>
    internal static Portable2DNesBackgroundSetup Run(NesBackgroundSetup setup)
    {
        var sprites = Portable2DNesSpritePatterns.Of(setup.ObjectPatterns);
        var result = new Portable2DNesBackgroundSetup(setup, sprites);
        NesStaticSetupTarget.Apply(result, sprites.StaticSetup, sprites.WorldActivation, setup);
        // Every music and sound effect is loaded by now; recompiling the music for arbitration belongs to the setup so
        // that its resource errors get the declaration note.
        result.Audio.PrepareMusicForSoundEffectArbitration();
        result.Palettes.PlaceObjectPalettes(sprites);
        result.Image = result.ImageOfBackground();
        result.Scenes = result.ScenesOfBackground();
        return result;
    }

    // The glyphs follow the object patterns a program without a scene reads as background
    // (INesObjectPatterns.BackgroundPatterns), from the background pattern table's first tile; in a program whose scenes
    // number their own tiles they take that tile on in every scene's CHR set, each scene numbering its own after them
    // (NesBackgroundWorld.FirstSceneTile, #3292).
    internal SdkGlyphTiles LoadFonts(IReadOnlyList<SdkLoadedFont> fonts) =>
        Glyphs = new SdkGlyphTiles(
            fonts,
            StaticSetupPlan.SceneGlyphs.Count != 0 ? NesBackgroundPatternTable.FirstTile : NesBackgroundPatternTable.FirstTile + ObjectPatterns.BackgroundTileCount,
            NesTarget.Intrinsics.TargetName);

    // The background the setup leaves the boot to load, as plain data, once the object palettes are in palette RAM.
    private Portable2DNesImage ImageOfBackground()
    {
        var runtime = RuntimeOfBackground();
        return new Portable2DNesImage
        {
            WindowKeys = runtime.ActivatedMaps?.Worlds.Select(map => map.Handle.Symbol).ToArray() ?? [],
            BootHoldsRendering = ObjectPatterns.WorldActivation.HoldsBootDisplay || runtime.ActivatedMaps is not null,
            HoldsBootDisplay = ObjectPatterns.WorldActivation.HoldsBootDisplay,
            StreamsMap = StaticSetupPlan.StreamsScene,
            StreamsColumns = CameraStreaming.StreamsColumns,
            PlayfieldRows = KeptCells.HudTop,
            Split = SplitTopRow is { } top ? (top, StaticSetupPlan.Hud.Rows, StaticSetupPlan.Hud.At) : null,
            CoversSplit = KeptCells.PageHudCells != 0,
            PaletteRam = Palettes.Bytes,
            NameTables = Background.NameTable,
            UploadsFourNameTables = Background.UsesFourScreenNametables,
            PatternSets = Background.PatternSets,
            GlyphPatterns = Glyphs.TileData,
            GlyphFirstTile = Glyphs.FirstTile,
            Fonts = Glyphs.Fonts,
            Warnings = [.. Background.AssetWarnings, .. Glyphs.Warnings, .. Audio.Warnings],
            ImageStartRow = Background.WorldImageStartRow,
            RowsTaken = Background.RowsTaken,
            ColumnsTaken = Background.ColumnsTaken,
            Runtime = runtime,
        };
    }

    // The scenes the setup leaves the run time to read, as plain data, once the object palettes are placed: each activated
    // scene with the sprite palette its sprites show in over it (#4570).
    private NesRuntimeBackground RuntimeOfBackground() => new()
    {
        MapSize = Background.WorldMap is { } map ? new Size2D(map.Width, map.Height) : null,
        MapColumnAttributes = Background.WorldColumnAttributes,
        MapStreamY = Background.WorldStreamY,
        MapBandRow = Background.WorldBandRow,
        MapStartScrollRow = MapStart.ScrollRow,
        RepeatsVertically = Background.RepeatsWorldVertically,
        RepeatsHorizontally = Background.RepeatsHorizontally,
        PackedMap = Background.PackedWorld is { } packed
            ? packed.ForRunTime(Background.BandRow(packed.LoweredWorld)) with
            {
                // The commit of the one scene's tile animation keeps its collected cells collected (#1444).
                AnimatedCollectibles = Background.CollectCalls.Count != 0 ? packed.AnimatedCollectibles(packed.Animations) : null,
            }
            : null,
        ActivatedMaps = CompiledWorlds is { } scenes
            ? scenes with
            {
                Worlds = [.. scenes.Worlds.Select(world => world with
                {
                    SpritePalette = Palettes.SpritePaletteFor(world.Handle.Symbol, world.BackgroundPalette[0]),
                })],
            }
            : null,
        SetsTiles = Background.SetTileNames.Count != 0,
        CollectedKinds = StaticSetupPlan.CollectibleCodes,
        SpritePaletteSlots = Palettes.SpritePaletteSlots(),
        MapOpaqueSpriteEntries = Palettes.MapOpaqueSpriteEntries(),
    };

    // Where the camera starts over the one scene, or the first activated scene; default without one.
    private SdkCameraStart MapStart =>
        Background.WorldMap is { } map ? Background.StartOver(map.Width, map.Height, Background.WorldStreamY) : default;

    // The scenes as the library's run-time code reads them.
    private Portable2DNesScenes ScenesOfBackground() =>
        new(Background.WorldMap, Background.WorldTileGrid, MapStart, Background.PackedWorld, ActivatedScenes, Glyphs);
}

// The NES's hardware actions for SdkStaticSetupWalk. Several worlds, or worlds the activation program
// switches, load once every other typed resource is applied, each from the same nametable and palette seed.
internal sealed class NesStaticSetupTarget(
    Portable2DNesBackgroundSetup program,
    NesBackgroundSetup setup,
    SdkWorldActivationProgram? worldActivationProgram,
    bool activatesWorlds) : ISdkStaticSetupTarget
{
    private readonly List<WorldAssetDeclaration> worlds = [];

    internal static void Apply(
        Portable2DNesBackgroundSetup program,
        SdkStaticSetupPlan plan,
        SdkWorldActivationProgram? worldActivationProgram,
        NesBackgroundSetup setup)
    {
        program.Background.TileKinds = plan.WorldTileKinds;
        program.Background.CollectCalls = plan.CollectCalls;
        program.Background.SetTileNames = plan.WorldSetTileNames;
        program.Background.PlacedTiles = plan.PlacedTiles;
        program.Background.SceneGlyphs = plan.SceneGlyphs;
        var reach = SdkTextPrints.ReachByFont(plan.RuntimePrints, NesTarget.Capabilities.ScreenTiles);
        program.Background.HudFonts = [.. plan.Fonts.Where(font => reach.TryGetValue(font.Name, out var cells) && cells.Any(cell => program.ShowsSplit(cell.Row)))];
        var activatesWorlds = plan.TypedResources.OfType<WorldAssetDeclaration>().Count() > 1
                              || worldActivationProgram?.RequiresTargetAdapter == true;
        plan.ApplyTo(new NesStaticSetupTarget(program, setup, worldActivationProgram, activatesWorlds));
    }

    public Target2DCapabilities Capabilities => NesTarget.Capabilities;

    public string TargetName => NesTarget.Intrinsics.TargetName;

    public Size2D Tilemap => NesTarget.Capabilities.ScreenTiles;

    public bool PalettesFirst => false;

    public void ApplyMusicAsset(SdkPluginMusicAssetResourceDeclaration music) => program.Audio.AddMusic(music, setup.PathOf);

    public void ApplySoundEffectAsset(SoundEffectAssetDeclaration soundEffect) => program.Audio.AddSoundEffect(soundEffect, setup.PathOf);

    public void ApplyWorldAsset(WorldAssetDeclaration world)
    {
        if (activatesWorlds)
        {
            worlds.Add(world);
            return;
        }

        program.Background.ApplyWorldLoad(world.DeclaredPath, world.Span, program.StaticSetupPlan.LayersOf(world.Handle.Symbol), world.Handle.Name, world.Handle.Symbol);
    }

    public void CompleteTypedResources()
    {
        if (!activatesWorlds)
        {
            return;
        }

        if (worlds.Count > byte.MaxValue)
        {
            throw Diagnostics.Error(
                worlds[byte.MaxValue].Span,
                DiagnosticCodes.ResourceLimitExceeded,
                "NES scene activation supports at most 255 declared scenes. Combine smaller scenes or remove unused declarations.");
        }

        var paletteSeed = program.Palettes.BackgroundSnapshot();
        // Worlds that stream upload images that hold the whole ring of each, so the seed is chosen before they load.
        var shapes = worlds.Select(world => program.Background.ReadWorldShape(world.DeclaredPath)).ToArray();
        program.Background.SeedsWholeRing = program.CameraStreaming.UsesCamera && !NesCompiledWorlds.FitsResidentSurface(shapes);
        // They stream as one shape, which one band shows.
        program.Background.StreamedShapeRows = program.Background.SeedsWholeRing
            ? SdkWorldSetShape.Of(shapes.Select(shape => (shape.Width, shape.Height))).Height
            : null;
        var compiledWorlds = BuildCompiledWorlds(paletteSeed);
        program.CompiledWorlds = compiledWorlds;
        if (worlds.Count > 1)
        {
            Array.Clear(program.Background.NameTable);
            program.Palettes.RestoreBackground(paletteSeed);
        }

        program.Background.PackedWorld = null;
        program.Background.WorldMap = program.ActivatedScenes![0].Map;
        program.Background.WorldTileGrid = program.ActivatedScenes[0].Tiles;
        program.Background.WorldColumnAttributes = compiledWorlds.Worlds[0].ColumnAttributes;
    }

    private NesActivatedMaps BuildCompiledWorlds(byte[] paletteSeed)
    {
        var descriptors = new List<NesActivatedMap>(worlds.Count);
        var scenes = new List<Portable2DNesActivatedScene>(worlds.Count);
        for (var index = 0; index < worlds.Count; index++)
        {
            Array.Clear(program.Background.NameTable);
            program.Palettes.RestoreBackground(paletteSeed);
            program.Background.ApplyWorldLoad(worlds[index].DeclaredPath, worlds[index].Span, program.StaticSetupPlan.LayersOf(worlds[index].Handle.Symbol), worlds[index].Handle.Name, worlds[index].Handle.Symbol);
            var packed = program.Background.PackedWorld
                         ?? throw new InternalCompilerError(
                             "NES SceneAsset materialization did not produce a WorldPack descriptor.");
            var backgroundTiles = program.Background.CurrentBackgroundTileSet
                                  ?? throw new InternalCompilerError(
                                      "NES SceneAsset materialization did not produce a background working set.");
            var map = program.Background.WorldMap
                      ?? throw new InternalCompilerError(
                          "NES SceneAsset materialization did not produce collision data.");
            var tiles = program.Background.WorldTileGrid
                        ?? throw new InternalCompilerError(
                            "NES SceneAsset materialization did not produce tile data.");
            var start = program.Background.StartOver(packed.LoweredWorld.Width, packed.LoweredWorld.Height, packed.LoweredWorld.StreamY);
            scenes.Add(new Portable2DNesActivatedScene(checked((byte)index), worlds[index].Handle.Name, worlds[index].Span, packed, map, tiles, start));
            descriptors.Add(new NesActivatedMap(
                checked((byte)index),
                worlds[index].Handle,
                packed.ForRunTime(program.Background.BandRow(packed.LoweredWorld)),
                backgroundTiles.ChrPageBase,
                program.Palettes.BackgroundSnapshot(),
                program.Background.NameTable.ToArray(),
                TileRows(map, tiles),
                FlagRows(map),
                program.Background.WorldColumnAttributes,
                program.CameraStreaming.RepeatsHorizontally(worlds[index].Handle.Symbol))
            {
                StartColumn = start.Column,
                StartScrollRow = start.ScrollRow,
                PrintPalettes = SdkTextPrints.ReachByFont(program.StaticSetupPlan.RuntimePrints, NesTarget.Capabilities.ScreenTiles)
                    .ToDictionary(
                        font => font.Key,
                        // A split's HUD shows rows past every scene's, whose attributes give palette 0 (#1226).
                        IReadOnlyList<int> (font) => [.. font.Value.Select(cell => program.ShowsSplit(cell.Row) ? 0 : program.Background.PaletteAt(cell.Column, cell.Row)).Distinct()],
                        StringComparer.Ordinal),
            });
        }

        if (worldActivationProgram is null || !worldActivationProgram.RequiresTargetAdapter)
        {
            throw new InternalCompilerError(
                "NES multiple-scene materialization requires the shared activation program.");
        }

        program.ActivatedScenes = scenes;
        return NesCompiledWorlds.Compile(
            descriptors,
            scenes,
            program.Background.UsesFourScreenNametables,
            program.CameraStreaming.UsesCamera,
            holdsDisplay: worldActivationProgram.HoldsDisplay,
            cameraMovesVertically: program.CameraStreaming.StreamsRows,
            cameraUsesSignedStillRingX: program.CameraStreaming.ScrollsBeforeOrigin(ScrollAxes.Horizontal),
            keepsStartOn: program.CameraStreaming.StartVariesOn
                          & (ScrollAxes.Horizontal | (descriptors.Any(world => world.StartScrollRow != 0) ? ScrollAxes.Vertical : ScrollAxes.None)));
    }

    // A scene's 8x8 tiles, row by row, which a camera that keeps the scenes whole in ROM streams.
    private static int[][] TileRows(WorldMap2D map, WorldTileGrid tiles) =>
        [.. Enumerable.Range(0, map.Height).Select(row => Enumerable.Range(0, map.Width).Select(column => tiles.TileIdAt(column, row)).ToArray())];

    // A scene's collision flags, row by row, which the collision code of a camera that keeps the scenes whole reads.
    private static byte[][] FlagRows(WorldMap2D map) =>
        [.. Enumerable.Range(0, map.Height).Select(row => Enumerable.Range(0, map.Width).Select(column => (byte)map.FlagsAt(column, row)).ToArray())];

    public void ApplyLogicalPalette(int slot, IReadOnlyList<int> tones, PaletteKind kind) =>
        program.Palettes.ApplyLogical(slot, tones, kind);

    public void SetRawPaletteColor(SdkStaticSetupStep.PluginRawPalette step)
    {
        var descriptor = step.Descriptor;
        // The 32 palette RAM entries, each one of the PPU's 64 colors.
        var index = SdkArgumentRange.Checked(
            descriptor.Values[0], 0, 31, $"{descriptor.InvocationName} argument 1", step.Span, NesTarget.Intrinsics.TargetName, "a palette entry from 0 to 31");
        program.Palettes.SetRaw(index, (byte)SdkArgumentRange.Checked(
            descriptor.Values[1], 0, 63, $"{descriptor.InvocationName} argument 2", step.Span, NesTarget.Intrinsics.TargetName, "a PPU color from 0 to 63"));
    }

    // The scene static setup draws on: the program's one scene, which boot activates or the program loads. A program
    // of several scenes has no setup cells (SdkStaticSetupPlanner).
    public SceneTileTable? SetupTiles => program.ActivatedScenes is { } scenes
        ? scenes[0].Packed.Tiles
        : program.Background.PackedWorld?.Tiles;

    public void SetTile(int x, int y, int tile) => program.Background.SetTile(x, y, tile);

    public SdkGlyphTiles LoadFonts(IReadOnlyList<SdkLoadedFont> fonts) => program.LoadFonts(fonts);

    public void PaintGlyphs() => program.Palettes.PaintGlyphs(program.Glyphs, besideScenes: program.StaticSetupPlan.SceneGlyphs.Count != 0, PrintsOverScenes());

    // The palettes the cells each font's run-time prints reach show over each scene the program activates (#3324): each
    // world's background palettes its attributes give those cells, entry 0 the backdrop every palette shows.
    private SdkGlyphScenes PrintsOverScenes() =>
        program.CompiledWorlds is { } plan
            ? new SdkGlyphScenes(program.StaticSetupPlan.RuntimeFonts.ToDictionary(
                font => font,
                IReadOnlyList<SdkScenePalette> (font) => [.. plan.Worlds.SelectMany(world => world.PrintPalettes[font].Select(slot => new SdkScenePalette(
                    world.Handle.Name,
                    [NesPalette.Rgb(world.BackgroundPalette[0]), .. world.BackgroundPalette.Skip((slot * 4) + 1).Take(3).Select(NesPalette.Rgb)])))],
                StringComparer.Ordinal))
            : SdkGlyphScenes.None;

    public void UseWorldMap(WorldMap2D map, WorldTileGrid tiles, int streamY) =>
        program.Background.UseWorldMap(map, tiles, streamY);

    public void RepeatWorldVertically() => program.Background.RepeatWorldVertically();

    public void LoadWorld(SdkStaticSetupStep.WorldLoad step) => program.Background.ApplyWorldLoad(step.ResolvedPath, step.Span, program.StaticSetupPlan.LayersOf(null));

    public void LoadWorldStrip(SdkStaticSetupStep.WorldStrip step) =>
        program.Background.ApplyWorldStrip(step.ResolvedPath, step.Border, step.Fill, step.End, step.Span);
}
