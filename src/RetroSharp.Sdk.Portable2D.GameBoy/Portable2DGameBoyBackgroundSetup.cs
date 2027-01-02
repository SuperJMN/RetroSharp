namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.Core;
using RetroSharp.Core.Imaging;
using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// Portable2D's static setup on the Game Boy (ADR 0019): the program's scenes, worlds, fonts and logical palettes, which
/// <see cref="SdkStaticSetupWalk"/> drives, laid out as the background the boot loads (<see cref="GameBoyBackgroundImage"/>)
/// beside the object patterns of the same build. The library's extension keeps the setup it ran (#4978): the image
/// holds only what the machine loads and sizes, and the library's camera, tile changes, flag queries and cell writes
/// read here what only they understand of the same maps.
/// </summary>
internal sealed class Portable2DGameBoyBackgroundSetup : ISdkStaticSetupTarget
{
    private readonly GameBoyBackgroundSetup setup;
    private readonly Portable2DGameBoySpritePatterns sprites;
    private IReadOnlyList<Portable2DGameBoyMap>? maps;
    private IReadOnlyList<SdkCollisionWorld>? flagMaps;
    private readonly List<byte> generatedBackgroundTileData = [];
    private readonly List<(WorldAssetDeclaration Declaration, GameBoyTiledWorldPack World, byte[] TileMap)> typedWorlds = [];
    private readonly List<WorldAssetDeclaration> declaredWorlds = [];

    // The declaration the compiler writes for the map a statement loads, which its import carries (#4946).
    private WorldAssetDeclaration? statementDeclaration;

    private Portable2DGameBoyBackgroundSetup(GameBoyBackgroundSetup setup)
    {
        this.setup = setup;
        sprites = Portable2DGameBoySpritePatterns.Of(setup.ObjectPatterns);
        Background = new GameBoyBackgroundWorld(StaticSetup.Camera);
        AudioOperations = sprites.AudioOperations();
    }

    /// <summary>
    /// The walk over the program's static setup, then the object palettes the patterns' tones ask for, for the map the
    /// boot shows; <see cref="Image"/> is the background it leaves the boot to load.
    /// </summary>
    internal static Portable2DGameBoyBackgroundSetup Run(GameBoyBackgroundSetup setup)
    {
        var background = new Portable2DGameBoyBackgroundSetup(setup);
        background.ReserveSceneGlyphTiles();
        background.StaticSetup.ApplyTo(background);
        background.Palettes.PlanObjects(background.sprites, background.CompositeWorld?.StartupMap?.Declaration.Handle.Symbol);
        return background;
    }

    internal GameBoyPalettes Palettes { get; } = new();

    /// <summary>The music and sound effects the setup declares, compiled for the APU.</summary>
    internal Portable2DGameBoyAudioAssets Audio { get; } = new();

    /// <summary>The audio operations the program calls.</summary>
    internal IReadOnlyList<SdkAudioCall> AudioOperations { get; }

    /// <summary>
    /// Whether the program has the audio driver: it calls audio or declares music or sound effects, whose streams the ROM
    /// carries and whose effects the driver's release serves, even when no call plays them.
    /// </summary>
    internal bool UsesAudio => AudioOperations.Count != 0 || Audio.Music.Count != 0 || Audio.SoundEffects.Count != 0;

    /// <summary>Whether the program ticks its audio, which the packed camera's waits then do too.</summary>
    internal bool UpdatesAudio => AudioOperations.Contains(SdkAudioCall.Update);

    internal GameBoyBackgroundWorld Background { get; }

    internal GameBoyCompositeWorld? CompositeWorld { get; private set; }

    /// <summary>The glyphs of the program's prints (#3232).</summary>
    internal SdkGlyphTiles Glyphs { get; private set; } = SdkGlyphTiles.None;

    /// <summary>The program's static setup, which the object patterns' tenant of the same build carries.</summary>
    internal SdkStaticSetupPlan StaticSetup => sprites.StaticSetup;

    internal SdkRuntimeTilemapSets TilemapSets => sprites.TilemapSets;
    internal SdkKeptCells KeptCells => sprites.KeptCells;
    internal SdkWorldActivationProgram ActivationProgram => sprites.WorldActivation;

    /// <summary>Where the camera and the image start over the program's one scene; the origin in a program that activates scenes.</summary>
    internal SdkCameraStart Start => Background.Start;

    /// <summary>
    /// The program's maps as the library reads them: each scene it activates, or its one map, which has no world in a
    /// program that loads none.
    /// </summary>
    internal IReadOnlyList<Portable2DGameBoyMap> Maps => maps ??= CompositeWorld is { } composite
        ? [.. composite.Maps.Select(map => new Portable2DGameBoyMap(map.RuntimeId, map.Declaration.Handle.Name, map.World))]
        : [new Portable2DGameBoyMap(0, null, Background.PackedWorld)];

    /// <summary>The bands of the program's scenes; none where no scene shows one.</summary>
    internal Portable2DGameBoyBandScenes? Bands => Portable2DGameBoyBandScenes.Of(Maps);

    /// <summary>The map the machine numbers <paramref name="runtimeId"/>.</summary>
    internal Portable2DGameBoyMap Map(int runtimeId) => Maps.Single(map => map.RuntimeId == runtimeId);

    /// <summary>The flags of each scene the program activates, or of its one world; none in a program without a world.</summary>
    internal IReadOnlyList<SdkCollisionWorld> FlagMaps => flagMaps ??= CompositeWorld is { } composite
        ? [.. composite.Maps.Select(map => SdkCollisionWorld.Of(
            map.Declaration.Handle.Name,
            map.World.LoweredMap.Width,
            map.World.LoweredMap.Height,
            SdkCollisionWorld.FlagsOf(map.World.LoweredMap.WorldFlags),
            map.World.TileChanges))]
        : Background.WorldMap is { } world
            ? [SdkCollisionWorld.Of(world, changes: Background.PackedWorld?.TileChanges)]
            : [];

    /// <summary>
    /// Whether the camera streams rows over a world whose tiles change (#1503, #3651), so a streamed row redraws its
    /// collected and changed cells as a streamed column does. The camera's description says over which worlds it moves
    /// vertically (<see cref="SdkCameraStreamingFeatures.StreamsRowsOver"/>, #3654).
    /// </summary>
    internal bool StreamsRowsOverChangedTiles
    {
        get
        {
            return Maps.Any(map => map.World is { } world
                && ((CollectsTiles && world.Collectibles is not null) || (SetsTiles && world.TileChanges is not null))
                && StaticSetup.Camera.StreamsRowsOver(new Size2D(world.LoweredMap.Width, world.LoweredMap.Height)));
        }
    }

    private IGameBoyObjectPatterns ObjectPatterns => setup.ObjectPatterns;

    private bool PadsAnimatedTiles => setup.PadsAnimatedTiles;

    // The program's tile kinds (#1442), which every Tiled world it loads resolves its cells' kinds against.
    private IReadOnlyList<string> TileKinds => StaticSetup.WorldTileKinds;

    // The codes of the kinds the program collects with Scene.Collect (#1444), which each world numbers its cells of.
    internal bool CollectsTiles => StaticSetup.CollectCalls.Count != 0;

    internal bool SetsTiles => SetTileNames.Count != 0;

    internal IReadOnlyCollection<int> CollectibleCodes => StaticSetup.CollectibleCodes;

    // The names of the tiles the program draws with SetTile (#1502), in the numbering its calls carry.
    internal IReadOnlyList<WorldSetTileName> SetTileNames => StaticSetup.WorldSetTileNames;

    // The tiles the program's tilemap_set and tilemap_fill may place, which each scene loads (#2368).
    private TilemapPlacedTiles PlacedTiles => StaticSetup.PlacedTiles;

    // The glyphs that take background tiles before every scene's own (#3234); none without such a scene.
    private SdkSceneGlyphs SceneGlyphs => StaticSetup.SceneGlyphs;

    private int GeneratedBackgroundTileCount => generatedBackgroundTileData.Count / 16;

    private int SpriteTileCount => ObjectPatterns.TileCount;

    // The numbers of the background's tiles beside the program's sprite tiles (#4485).
    private GameBoyBackgroundTiles BackgroundTiles => GameBoyBackgroundTiles.Beside(SpriteTileCount);

    public Target2DCapabilities Capabilities => GameBoyTarget.Capabilities;

    public string TargetName => GameBoyTarget.Intrinsics.TargetName;

    public Size2D Tilemap => GameBoyTarget.Capabilities.BackgroundBufferTiles;

    public bool PalettesFirst => false;

    public void ApplyMusicAsset(SdkPluginMusicAssetResourceDeclaration music) => Audio.AddMusic(music, setup.PathOf);

    public void ApplySoundEffectAsset(SoundEffectAssetDeclaration soundEffect) => Audio.AddSoundEffect(soundEffect, setup.PathOf);

    public void ApplyWorldAsset(WorldAssetDeclaration world)
    {
        Background.ShowsOneScene = !ActivationProgram.RequiresTargetAdapter;
        declaredWorlds.Add(world);
    }

    public void CompleteTypedResources() => CompleteTypedWorlds();

    public void ApplyLogicalPalette(int slot, IReadOnlyList<int> tones, PaletteKind kind) =>
        Palettes.ApplyLogical(slot, tones, kind);

    public void SetRawPaletteColor(SdkStaticSetupStep.PluginRawPalette step)
    {
        var descriptor = step.Descriptor;
        var (index, color) = CheckedRawColor(descriptor.InvocationName, descriptor.Values[0], descriptor.Values[1], step.Span);
        Palettes.SetBackgroundColor(index, color);
    }

    // The scene static setup draws on: the one scene activation starts with, or the scene the program loads. A program
    // of several scenes has no setup cells (SdkStaticSetupPlanner).
    public SceneTileTable? SetupTiles => CompositeWorld is { } activation
        ? activation.Maps.FirstOrDefault(world => world.RuntimeId == activation.StartupMapId)?.World.Tiles
        : Background.PackedWorld?.Tiles;

    public void SetTile(int x, int y, int tile) => Background.SetTile(x, y, tile);

    // The glyphs of a program whose scenes number their own tiles take the first background tiles, before every scene's
    // (#3234), where the background reads them whether sprites share its table or not. Without such a scene they follow
    // the sprite assets' tiles in the table background and sprites share, which such a program splits only when its
    // sprite tiles pass the 256th, where no glyph fits either.
    public SdkGlyphTiles LoadFonts(IReadOnlyList<SdkLoadedFont> fonts) =>
        Glyphs = fonts.Count == 0
            ? SdkGlyphTiles.None
            : new SdkGlyphTiles(
                fonts,
                SceneGlyphs.Count != 0 ? GameBoyBackgroundImage.FirstTile : ObjectPatterns.FirstTile + SpriteTileCount,
                GameBoyTarget.Intrinsics.TargetName);

    // BGP keeps its four shades, as a scene's background does (GameBoyPalettePlan), so they are all fixed and a glyph's
    // pixel takes the shade of its color's identity, its lightness: every color has one, so no font loses a color. The
    // backdrop's tone takes index 0 and white the tone's index (GameBoyPalettes.WithBackdropTone), as BGP shows them when
    // the setup draws its cells. Over each scene the program activates, a run-time print shows the shades of that scene's
    // backdrop tone (#3324): the tone BGP starts with is the one most scenes share, so the glyphs keep their shades over
    // those, and the build warns at the font naming the others.
    public void PaintGlyphs()
    {
        var shown = StaticSetup.RuntimePrints.Count != 0 && CompositeWorld is { } plan
            ? new SdkGlyphScenes(StaticSetup.RuntimeFonts.ToDictionary(
                font => font,
                IReadOnlyList<SdkScenePalette> (_) => [.. plan.Maps.Select(world => new SdkScenePalette(world.Declaration.Handle.Name, Shades(world.World.BackdropTone)))],
                StringComparer.Ordinal))
            : SdkGlyphScenes.None;
        Glyphs.Paint(new SdkGlyphPalette(
            Shades(Background.BackdropTone),
            new HashSet<int> { 0, 1, 2, 3 },
            TargetColorPalette.Grayscale4,
            GameBoyTiledMapImporter.EncodeGameBoyTile,
            GameBoyTarget.Intrinsics.TargetId) { Shown = shown });
        if (SceneGlyphs.Count != 0)
        {
            // The tiles ReserveSceneGlyphTiles kept blank: the glyphs are background tiles like the scenes', which every
            // layout copies where the background reads them.
            var data = Glyphs.TileData;
            for (var i = 0; i < data.Length; i++)
            {
                generatedBackgroundTileData[i] = data[i];
            }
        }
    }

    public void UseWorldMap(WorldMap2D map, WorldTileGrid tiles, int streamY) =>
        Background.UseWorldMap(map, tiles, streamY, sceneSymbol: null);

    public void RepeatWorldVertically() => Background.RepeatWorldVertically();

    // A scene a statement loads, named by its file.
    public void LoadWorld(SdkStaticSetupStep.WorldLoad step)
    {
        statementDeclaration = step.Scene;
        ApplyWorldLoad(step.ResolvedPath, name: null, sceneSymbol: null);
    }

    public void LoadWorldStrip(SdkStaticSetupStep.WorldStrip step) =>
        ApplyWorldStrip(step.ResolvedPath, step.Border, step.Fill, step.End, step.Span);

    // The DMG's four shades, in a background or object palette of four entries.
    private static (int Index, int Color) CheckedRawColor(string invocationName, int index, int color, SourceSpan at) =>
        (SdkArgumentRange.Checked(index, 0, 3, $"{invocationName} argument 1", at, GameBoyTarget.Intrinsics.TargetName, "a palette entry from 0 to 3"),
            SdkArgumentRange.Checked(color, 0, 3, $"{invocationName} argument 2", at, GameBoyTarget.Intrinsics.TargetName, "a shade from 0 to 3"));

    // BGP's four shades as a scene of that backdrop tone shows them: the tone at index 0 and white at the tone's index
    // (GameBoyPalettes.WithBackdropTone).
    private static PaletteRgb[] Shades(int tone)
    {
        PaletteRgb[] shades = [new(0xFF, 0xFF, 0xFF), new(0xAA, 0xAA, 0xAA), new(0x55, 0x55, 0x55), new(0, 0, 0)];
        (shades[0], shades[tone]) = (shades[tone], shades[0]);
        return shades;
    }

    // The Game Boy's room for one scene's tiles, after tile 0: fewer by each sprite tile past 128.
    private string SceneRoom => BackgroundTiles.Skip == 0
        ? "the 256 background tiles the Game Boy numbers"
        : $"the {BackgroundTiles.End} background tiles the Game Boy numbers beside {SpriteTileCount} sprite tiles";

    // The tiles the background holds beside sprite tiles past 128, which its errors name; null beside no such tile.
    private string? RoomBesideSprites => BackgroundTiles.Skip == 0
        ? null
        : $"the {BackgroundTiles.End - 1} background tiles the Game Boy holds beside {SpriteTileCount} sprite tiles";

    // The error for a scene loaded from `path` whose tiles find no number left: beside the glyphs before them, or beside
    // the sprite tiles past 128; none, for the importer's own, without either.
    private Func<Exception>? NoRoom(string scene, string path) =>
        SceneGlyphs.Count == 0 && BackgroundTiles.Skip == 0 ? null : () => ScenesPastRoom([scene], path, string.Empty);

    // The error for scenes whose own tiles pass the background's numbers (#3702, #4485), at the first one's file: it
    // names the glyphs before them when the program prints, else the sprite tiles past 128 that take numbers from them,
    // and what the tiles the program changes cost them (WorldTileChanges.Cost).
    private Exception ScenesPastRoom(IReadOnlyList<string> scenes, string path, string tileChangesCost)
    {
        if (SceneGlyphs.Count != 0)
        {
            return SceneGlyphs.NoRoom(scenes, GameBoyBackgroundImage.FirstTile, SceneRoom);
        }

        return ResourceFiles.Error(
            path,
            DiagnosticCodes.ResourceLimitExceeded,
            $"Game Boy {(scenes.Count == 1 ? "scene" : "scenes")} {string.Join(", ", scenes.Select(scene => $"'{scene}'"))} "
            + $"{(scenes.Count == 1 ? "draws" : "each draw")} with more than {RoomBesideSprites ?? throw new InternalCompilerError("A scene passes the background's tiles beside no sprite tile past 128, which the importer reports.")}: "
            + "sprites and background share 256 tiles, and past that the background keeps 255 less each sprite tile past 128. "
            + $"Draw {(scenes.Count == 1 ? "the scene" : "each of them")} with fewer tiles, or the sprites with fewer.{PlacedTilesCost}{tileChangesCost}");
    }

    // The declared scenes, which apply once every typed sprite has (#4485): their tiles' numbers depend on the sprite
    // tiles past 128, and their busiest background tile count sets the split-VRAM sprite ceiling for paging (#4586).
    // Then the layout of the scenes the program activates, each of which numbers its own tiles after the glyphs and must
    // find room there.
    private void CompleteTypedWorlds()
    {
        var activates = ActivationProgram.RequiresTargetAdapter;
        if (activates)
        {
            foreach (var declaration in declaredWorlds)
            {
                ApplyTypedWorldAsset(declaration, deferPatternPlacement: true);
            }

            var maxSceneBgTiles = GameBoyBackgroundImage.FirstTile
                + SceneGlyphs.Count
                + (typedWorlds.Count == 0 ? 0 : typedWorlds.Max(world => world.World.GeneratedTileData.Length / 16));
            PlanSpritesForBackgroundDemand(maxSceneBgTiles, onlyWhenOverflowingRoom: false);
        }
        else
        {
            PlanSpritesForBackgroundDemand(GameBoyBackgroundImage.FirstTile + SceneGlyphs.Count, onlyWhenOverflowingRoom: false);
        }

        // The glyphs' numbers are their slots (SdkGlyphTiles): beside sprite tiles past 128 they must end below 128.
        if (BackgroundTiles.Skip != 0 && GameBoyBackgroundImage.FirstTile + SceneGlyphs.Count > GameBoyBackgroundTiles.SignedHigh)
        {
            throw Diagnostics.Error(
                SceneGlyphs.Fonts[0].At,
                DiagnosticCodes.ResourceLimitExceeded,
                $"'Text.Print' loads {SceneGlyphs.Count} glyphs, which pass background tile 127 beside {SpriteTileCount} sprite tiles, "
                + $"whose {BackgroundTiles.Skip} past 128 take the background's tiles from 128 on; {SdkLoadedFont.FewerGlyphs(SceneGlyphs.Fonts)}, or draw the sprites with fewer tiles.");
        }

        if (!activates)
        {
            foreach (var declaration in declaredWorlds)
            {
                ApplyTypedWorldAsset(declaration, deferPatternPlacement: false);
            }

            return;
        }

        var firstSceneTile = GameBoyBackgroundImage.FirstTile + SceneGlyphs.Count;
        var past = typedWorlds.Where(world => firstSceneTile + (world.World.GeneratedTileData.Length / 16) > BackgroundTiles.End).ToArray();
        if (past.Length != 0)
        {
            throw ScenesPastRoom(
                [.. past.Select(world => world.Declaration.Handle.Name)],
                ScenePath(past[0].Declaration),
                WorldTileChanges.Cost(past.Select(world => world.World.TileChanges)));
        }

        var inputs = typedWorlds
            .Select(item => new GameBoyDeclaredMapInput(
                item.Declaration.Handle.Symbol,
                item.Declaration.Handle.Name,
                item.Declaration.Span,
                item.World.LoweredMap.Width,
                item.World.LoweredMap.Height,
                item.World.LoweredMap.StreamY,
                item.World.GeneratedTileData.Length / 16,
                item.TileMap,
                item.World.LoweredMap.WorldTileIds,
                item.World.LoweredMap.WorldFlags,
                item.World.LoweredMap.BackgroundTileIds,
                item.World.LoweredMap.Tiles?.Tiles,
                item.World.LoweredMap.SetTilePictures,
                item.World.Animations.TileIds()))
            .ToArray();

        var layout = Portable2DGameBoyWorldActivationPlan.Layout(new GameBoyMapLayoutRequest(
            ActivationProgram,
            StaticSetup.Camera,
            SceneGlyphs.Count,
            BackgroundTiles.Number,
            inputs));
        var compiledMaps = layout.PlacedMaps
            .Select(placed =>
            {
                var source = typedWorlds[placed.InputIndex];
                var lowered = source.World.LoweredMap with
                {
                    BackgroundTileIds = placed.BackgroundTileIds,
                    WorldTileIds = placed.WorldTileIds,
                    Tiles = source.World.LoweredMap.Tiles is { } tiles && placed.SceneTiles is { } rebasedTiles
                        ? tiles with { Tiles = rebasedTiles }
                        : source.World.LoweredMap.Tiles,
                    SetTilePictures = placed.SetTilePictures,
                };
                var animations = source.World.Animations with
                {
                    Definitions = source.World.Animations.Definitions
                        .Select((definition, index) => definition with
                        {
                            StableTileIds = placed.Animations[index].StableTileIds,
                            Frames = definition.Frames
                                .Select((frame, frameIndex) => frame with { SourceTileIds = placed.Animations[index].FrameSourceTileIds[frameIndex] })
                                .ToArray(),
                        })
                        .ToArray(),
                };
                return new GameBoyCompiledMap(
                    source.Declaration,
                    source.World with { LoweredMap = lowered, Animations = animations },
                    placed.TileMap,
                    placed.OriginTileX,
                    placed.RuntimeId,
                    placed.RepeatsHorizontally);
            })
            .ToArray();
        var compositeAnimations = new GameBoyTiledAnimationPlan(layout.Size.Width, layout.Size.Height, StreamY: 0, MetatileWidth: 1, MetatileHeight: 1, [], []);
        var compositeLowered = new GameBoyTiledMap(
            layout.Size.Width,
            layout.Size.Height,
            StreamY: 0,
            layout.Size.Width,
            layout.Size.Height,
            BackgroundOffsetY: 0,
            BackgroundTileIds: null,
            layout.CompositeTileIds,
            layout.CompositeFlags,
            GeneratedTileData: []);
        var compositeWorld = new GameBoyTiledWorldPack(
            layout.CompositePack.Pack,
            layout.CompositePack.SerializedBytes,
            GeneratedTileData: [],
            compositeLowered,
            compositeAnimations);
        CompositeWorld = new GameBoyCompositeWorld(compiledMaps, compositeWorld, layout);
        ApplyCompositeWorld(CompositeWorld);
    }

    /// <summary>
    /// The background the setup leaves the boot to load. The glyphs of the setup's prints follow the sprite assets'
    /// tiles (#3232), unless a scene's tiles follow them, when they are among the background's own tiles (#3234).
    /// </summary>
    internal Portable2DGameBoyImage Image() => new()
    {
        CellWrites = TilemapSets.Queue,
        WindowRows = StaticSetup.Hud.Rows,
        PlayfieldRows = StaticSetup.Hud.PlayfieldRows(GameBoyTarget.Capabilities.ScreenTiles),
        HoldsDisplay = ActivationProgram.HoldsDisplay,
        HoldsBootDisplay = ActivationProgram.HoldsBootDisplay,
        StreamsMap = StaticSetup.Camera.UsesCamera,
        StreamsColumns = StaticSetup.Camera.StreamsColumns,
        StreamsRows = StaticSetup.Camera.StreamsRows,
        MixesHorizontalRepeat = StaticSetup.Camera.MixesHorizontalRepeat,
        Patterns = generatedBackgroundTileData.ToArray(),
        TileMap = Background.TileMap,
        Bgp = GameBoyPalettes.WithBackdropTone(Palettes.Background, Background.BackdropTone),
        Obp0 = Palettes.Object0,
        Obp1 = Palettes.Object1,
        GlyphPatterns = SceneGlyphs.Count != 0 ? [] : Glyphs.TileData,
        GlyphFirstTile = Glyphs.FirstTile,
        Fonts = Glyphs.Fonts,
        Warnings = [.. Glyphs.Warnings, .. Audio.Warnings],
        Scenes = CompositeWorld is { } composite
            ? new Portable2DGameBoyMaps(
                [.. composite.Maps.Select(map => MapImageOf(
                    map.RuntimeId,
                    map.Declaration,
                    map.World,
                    map.TileMap,
                    map.OriginTileX,
                    map.RepeatsHorizontally,
                    Palettes.ObjectsFor(map.Declaration.Handle.Symbol)))],
                composite.FirstSceneTile,
                composite.StartupMapId,
                composite.StartupMap?.Declaration.Handle.Symbol)
            : null,
        Map = CompositeWorld is null && Background.PackedWorld is { } world
            ? MapImageOf(
                0,
                typedWorlds is [var only] ? only.Declaration : statementDeclaration,
                world,
                Background.TileMap,
                originTileX: 0,
                Background.RepeatsHorizontally,
                (Palettes.Object0, Palettes.Object1))
            : null,
        FlagMapSize = Background.WorldMap is { } map ? new Size2D(map.Width, map.Height) : null,
        RepeatsVertically = Background.RepeatsWorldVertically,
        ShowsMapOnce = Background.ShowsSceneOnce,
        Columns = new GameBoyMapColumns(
            Background.MapColumns,
            Background.MapColumnHeight,
            Background.BackgroundColumns,
            Background.MapRowPadding,
            Background.MapFlagColumns,
            Background.MapFlagColumnHeight),
        RepeatsHorizontally = Background.RepeatsHorizontally,
        PackedMap = Background.PackedWorld is { } packed
            ? new GameBoyPackedMap(packed.SerializedBytes, packed.Pack.Descriptor.HardwareWidth, packed.Pack.Descriptor.HardwareHeight)
            : null,
    };

    // A map the program imports as the ROM and the run time read it, which BGP shows with its backdrop's tone.
    private Portable2DGameBoyMapImage MapImageOf(
        byte runtimeId,
        WorldAssetDeclaration? declaration,
        GameBoyTiledWorldPack world,
        byte[] tileMap,
        int originTileX,
        bool repeatsHorizontally,
        (byte Object0, byte Object1) objects) => new()
    {
        RuntimeId = runtimeId,
        Name = declaration?.Handle.Name,
        Symbol = declaration?.Handle.Symbol,
        TileMap = tileMap,
        Patterns = world.GeneratedTileData,
        OriginTileX = originTileX,
        Width = world.LoweredMap.Width,
        Height = world.LoweredMap.Height,
        StreamY = world.LoweredMap.StreamY,
        RepeatsHorizontally = repeatsHorizontally,
        TileIds = world.LoweredMap.WorldTileIds,
        TilePictures = world.LoweredMap.SetTilePictures,
        Animations = world.Animations.Tiles(),
        Bgp = GameBoyPalettes.WithBackdropTone(Palettes.Background, world.BackdropTone),
        Obp0 = objects.Object0,
        Obp1 = objects.Object1,
    };

    private void ApplyTypedWorldAsset(
        WorldAssetDeclaration declaration,
        bool deferPatternPlacement)
    {
        Array.Clear(Background.TileMap);
        if (deferPatternPlacement)
        {
            var packed = GameBoyTiledMapImporter.CompileWorldPack(
                ScenePath(declaration),
                GameBoyBackgroundImage.FirstTile,
                TileKinds,
                StaticSetup.CollectCalls,
                SetTileNames,
                PlacedTiles,
                highSlot: PadsAnimatedTiles ? GameBoyBackgroundTiles.SignedHigh - SceneGlyphs.Count : null,
                layers: StaticSetup.LayersOf(declaration.Handle.Symbol));
            Background.ApplyPackedWorld(packed, declaration.Handle.Symbol);
        }
        else
        {
            ApplyWorldLoad(declaration.DeclaredPath, declaration.Handle.Name, declaration.Handle.Symbol);
        }

        typedWorlds.Add((
            declaration,
            Background.PackedWorld ?? throw new InternalCompilerError($"Game Boy SceneAsset '{declaration.Handle.Name}' did not produce a WorldPack."),
            Background.TileMap.ToArray()));
    }

    private string ScenePath(WorldAssetDeclaration declaration) => setup.PathOf(declaration.DeclaredPath);

    // The background's tiles at boot: the glyphs, then the tiles of the scene the boot shows, with room for those of the
    // largest scene, which an activation loads over them (#3702). Sprite tiles follow that room.
    private void ApplyCompositeWorld(GameBoyCompositeWorld plan)
    {
        generatedBackgroundTileData.Clear();
        ReserveSceneGlyphTiles();
        var shown = plan.StartupMap?.World.GeneratedTileData ?? [];
        generatedBackgroundTileData.AddRange(shown);
        generatedBackgroundTileData.AddRange(new byte[plan.SceneTileRoom * 16 - shown.Length]);
        RebaseSpriteTiles();
        Background.ApplyCompositeWorld(plan);
    }

    // A scene loaded in setup, or the one declared scene, named by its declaration or else its file.
    private void ApplyWorldLoad(string relativePath, string? name, string? sceneSymbol)
    {
        name ??= SdkSceneGlyphs.SceneName(relativePath);
        var path = setup.PathOf(relativePath);
        var layers = StaticSetup.LayersOf(sceneSymbol);
        GameBoyTiledWorldPack? probe = null;
        if (BackgroundTiles.Skip > 0 && !ObjectPatterns.IsEmpty)
        {
            Func<Exception>? fullRoomError = SceneGlyphs.Count != 0
                ? () => SceneGlyphs.NoRoom([name], GameBoyBackgroundImage.FirstTile, "the 256 background tiles the Game Boy numbers")
                : null;
            probe = GameBoyTiledMapImporter.CompileWorldPack(
                path,
                GameBoyBackgroundImage.FirstTile + GeneratedBackgroundTileCount,
                TileKinds,
                StaticSetup.CollectCalls,
                SetTileNames,
                PlacedTiles,
                fullRoomError,
                highSlot: PadsAnimatedTiles ? GameBoyBackgroundTiles.SignedHigh : null,
                layers: layers);
            var neededBgSlots = GameBoyBackgroundImage.FirstTile + GeneratedBackgroundTileCount + (probe.GeneratedTileData.Length / 16);
            if (!PlanSpritesForBackgroundDemand(neededBgSlots, onlyWhenOverflowingRoom: true))
            {
                probe = null;
            }
        }

        var packed = probe is not null && BackgroundTiles.Skip == 0
            ? probe
            : GameBoyTiledMapImporter.CompileWorldPack(
                path,
                GameBoyBackgroundImage.FirstTile + GeneratedBackgroundTileCount,
                TileKinds,
                StaticSetup.CollectCalls,
                SetTileNames,
                PlacedTiles,
                NoRoom(name, path),
                BackgroundTiles,
                PadsAnimatedTiles ? GameBoyBackgroundTiles.SignedHigh : null,
                RoomBesideSprites,
                layers);
        Background.ApplyPackedWorld(packed, sceneSymbol);
        AppendGeneratedBackgroundTileData(packed.GeneratedTileData);
    }

    // The scene's tiles follow the glyphs' (#3234), blank until the glyphs are painted.
    private void ReserveSceneGlyphTiles() => generatedBackgroundTileData.AddRange(new byte[SceneGlyphs.Count * 16]);

    // A Scene.Strip: the world the screen's width, composed from the image, that repeats vertically.
    private void ApplyWorldStrip(string relativePath, int border, int fill, int end, SourceSpan at)
    {
        var path = setup.PathOf(relativePath);
        var imagePath = SdkWorldStrip.ResolveImage(path, "gb", at);
        var image = PngImage.Read(imagePath);
        var logical = SdkWorldStrip.Compose(
            "gb",
            imagePath,
            image.Width,
            image.Height,
            border,
            fill,
            end,
            GameBoyTarget.Capabilities.ScreenTiles.Width,
            GameBoyTarget.Capabilities.ScrollingLeftInset / 8,
            at);
        if (BackgroundTiles.Skip > 0 && !ObjectPatterns.IsEmpty)
        {
            var probe = GameBoyTiledMapImporter.Lower(
                logical,
                Path.GetFileName(path),
                GameBoyBackgroundImage.FirstTile + GeneratedBackgroundTileCount);
            var neededBgSlots = GameBoyBackgroundImage.FirstTile + GeneratedBackgroundTileCount + (probe.GeneratedTileData.Length / 16);
            PlanSpritesForBackgroundDemand(neededBgSlots, onlyWhenOverflowingRoom: true);
        }

        var map = GameBoyTiledMapImporter.Lower(
            logical,
            Path.GetFileName(path),
            GameBoyBackgroundImage.FirstTile + GeneratedBackgroundTileCount,
            NoRoom(SdkSceneGlyphs.SceneName(path), path),
            BackgroundTiles,
            RoomBesideSprites);
        AppendGeneratedBackgroundTileData(map.GeneratedTileData);
        Background.ApplyWorldStrip(map);
    }

    private void AppendGeneratedBackgroundTileData(byte[] tileData)
    {
        if (tileData.Length == 0)
        {
            return;
        }

        if (tileData.Length % 16 != 0)
        {
            throw new InternalCompilerError("Generated Game Boy background tile data must be aligned to 16-byte tiles.");
        }

        generatedBackgroundTileData.AddRange(tileData);
        RebaseSpriteTiles();
    }

    private bool PlanSpritesForBackgroundDemand(int backgroundTileDemand, bool onlyWhenOverflowingRoom)
    {
        if (onlyWhenOverflowingRoom && (BackgroundTiles.Skip == 0 || backgroundTileDemand <= BackgroundTiles.End))
        {
            return false;
        }

        ObjectPatterns.Place(new GameBoyObjectPatternWindow(CombinedFirstSpriteTile, MaxSplitPeakTilesFor(backgroundTileDemand), PlacedTilesCost));
        return true;
    }

    private int MaxSplitPeakTilesFor(int maxSceneBgTiles)
    {
        if (GameBoyBackgroundImage.FirstTile + SceneGlyphs.Count > GameBoyBackgroundTiles.SignedHigh)
        {
            return GameBoyBackgroundTiles.SignedHigh;
        }

        var clampedBg = Math.Min(256, maxSceneBgTiles);
        return Math.Min(256, GameBoyBackgroundTiles.SignedHigh + (256 - clampedBg));
    }

    private int CombinedFirstSpriteTile => Math.Max(
        GameBoyObjectPatternWindow.FirstPatternTile,
        AlignToEven(GameBoyBackgroundImage.FirstTile + GeneratedBackgroundTileCount));

    // Sprites follow the background's tiles in the one table they share while together they fit its 256 tiles. Past
    // that they split (LCDC bit 4 clear): sprites take tiles from $8000, and end at tile 128 when they fit below it, so
    // the background reads the tiles from $8800 the sprites leave (GameBoyBackgroundTiles, #4485).
    private void RebaseSpriteTiles() => ObjectPatterns.Move(CombinedFirstSpriteTile, PlacedTilesCost);

    // What tilemap_set's tiles add to the scenes' (#2368), for an error on tiles that do not fit; empty without any.
    private string PlacedTilesCost =>
        (CompositeWorld is { } plan ? plan.Maps.Any(world => world.World.Tiles is not null) : Background.PackedWorld?.Tiles is not null)
            ? PlacedTiles.Cost
            : string.Empty;

    private static int AlignToEven(int value)
    {
        return (value & 1) == 0 ? value : value + 1;
    }
}

/// <summary>
/// A map of the program as the library reads it (#4978): the machine's number for it, its SceneAsset's name (null for
/// the only map of a program that activates none) and the world the library compiled it from, whose tile changes,
/// collectibles and tile table the machine never reads.
/// </summary>
internal sealed record Portable2DGameBoyMap(int RuntimeId, string? Name, GameBoyTiledWorldPack? World)
{
    /// <summary>The cells SetTile may change (#1502), none in a map the program never changes.</summary>
    public WorldTileChanges? TileChanges => World?.TileChanges;

    /// <summary>The map's collectibles (#1444), none in a map the program never collects from.</summary>
    public WorldCollectibles? Collectibles => World?.Collectibles;

    /// <summary>The table that numbers tilemap_set's tiles by the map's tilesets (#2368), where it has one.</summary>
    public SceneTileTable? Tiles => World?.Tiles;
}
