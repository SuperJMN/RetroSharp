namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.Core;
using RetroSharp.Core.Imaging;
using RetroSharp.MasterSystem;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;

/// <summary>
/// The video memory a program's static setup draws before its first frame: the name table, the
/// colors written to CRAM, and the built-in background tiles. Boot uploads it with the display off.
/// It also carries the setup's world and audio assets.
/// </summary>
internal sealed class MasterSystemVideoImage(MasterSystemProfile profile, SdkStaticSetupPlan staticSetupPlan, Portable2DMasterSystemSpritePatterns objectPatterns)
{
    private const int NameTableColumns = MasterSystemVram.NameTableColumns;
    private const int NameTableRows = MasterSystemVram.NameTableRows;
    private const int CramEntries = MasterSystemVram.CramEntries;

    private readonly ushort[] nameTable = new ushort[NameTableColumns * NameTableRows];

    // The cells Tilemap.Set and Tilemap.Fill write once the boot scene is held, which show over its map as on the other targets.
    private readonly List<(int X, int Y, int Tile)> cellsOverWorld = [];

    // CRAM colors as the machine holds them, one per entry, the background's first ones the defaults.
    private readonly ushort[] cram =
    [
        .. MasterSystemBackgroundImage.DefaultBackgroundColors.Select(color => profile.CramFromSmsColor(color)),
        .. new ushort[CramEntries - MasterSystemBackgroundImage.DefaultBackgroundColors.Count],
    ];
    private readonly bool[] explicitColors = new bool[CramEntries];
    private readonly bool[] declaredColors = new bool[CramEntries];

    /// <summary>The machine the image is for.</summary>
    internal MasterSystemProfile Profile => profile;

    /// <summary>The tenant of the sprite patterns and the sprite palette (<see cref="IMasterSystemObjectPatterns"/>).</summary>
    internal Portable2DMasterSystemSpritePatterns ObjectPatterns => objectPatterns;

    /// <summary>Whether boot has anything to upload: drawn cells, colors or sprite assets.</summary>
    private bool NeedsUpload { get; set; }

    /// <summary>
    /// The name table rows that differ from cleared VRAM, as the first row and its little-endian words
    /// (tile index, attributes). Boot has already zeroed the rest, so only these rows are uploaded.
    /// </summary>
    private (int FirstRow, byte[] Bytes)? DrawnNameTableRows()
    {
        var rows = Enumerable.Range(0, NameTableRows)
            .Where(row => Enumerable.Range(0, NameTableColumns).Any(column => nameTable[(row * NameTableColumns) + column] != 0))
            .ToArray();
        if (rows.Length == 0)
        {
            return null;
        }

        var first = rows[0];
        var bytes = nameTable
            .Skip(first * NameTableColumns)
            .Take((rows[^1] - first + 1) * NameTableColumns)
            .Select(entry => (ushort)(entry | PaletteAttribute(entry)))
            .SelectMany(entry => new[] { (byte)entry, (byte)(entry >> 8) })
            .ToArray();
        return (first, bytes);
    }

    /// <summary>
    /// Whether the background's tiles from 6 hold the sprite assets' tiles (ADR 0012): the shared
    /// <see cref="SdkStaticSetupPlan.UsesSpriteTilesAsBackground"/> decision holds and the tiles fit in the
    /// background pattern table. <see cref="BackgroundImage"/> decides it once the scenes are placed; until then it is false.
    /// </summary>
    private bool SpriteTilesShowAsBackground { get; set; }

    // A cell takes the sprite palette (name table attribute bit 3) when its tile is one of SpritePaletteTiles.
    private ushort PaletteAttribute(ushort entry) =>
        SpritePaletteTiles is var (first, end) && entry >= first && entry < end ? SpritePaletteAttribute : (ushort)0;

    /// <summary>
    /// The tiles every write of a name-table cell gives the sprite palette, at boot, on activation and at run time: the
    /// sprite assets' tiles when they show as background, below the glyphs, which keep the background's (#4066); else the
    /// tiles whose art shows in the sprite palette in some scene (#4157); null when there are none.
    /// </summary>
    private (int First, int End)? SpritePaletteTiles =>
        SpriteTilesShowAsBackground ? (MasterSystemBackgroundImage.FirstTile, Glyphs.FirstTile) : ScenesSpritePaletteTiles;

    // The tiles whose art shows in the sprite palette in every scene of the program (#4157), from the lowest first one of
    // any scene to the 256th; null when no scene has one.
    private (int First, int End)? ScenesSpritePaletteTiles =>
        (ActivatesWorlds ? ActivatedWorlds.Select(world => world.Tiled) : tiledWorld is { } single ? [single] : [])
            .Where(tiled => tiled.SpritePalettePatterns.Length != 0)
            .Select(tiled => (int?)tiled.SpritePaletteFirstTile)
            .Min() is { } first ? (first, 256) : null;

    // The Scene.Load or Scene.Strip world, which may show tiles in the sprite palette (#4157), and its name.
    private MasterSystemTiledWorld? tiledWorld;
    private string? tiledWorldName;

    /// <summary>The build report's scenes whose tiles show in the sprite palette (#4157), with those tiles and the entries they fill.</summary>
    internal IReadOnlyList<MasterSystemSpritePaletteScene> SpritePaletteScenes =>
        (ActivatesWorlds
            ? ActivatedWorlds.Select(world => (Name: (string?)world.Name, world.Tiled))
            : tiledWorld is { } single ? [(tiledWorldName, single)] : [])
        .Where(scene => scene.Tiled.SpritePalettePatterns.Length != 0)
        .Select(scene => new MasterSystemSpritePaletteScene(
            scene.Name ?? "scene",
            scene.Tiled.SpritePaletteTileNames,
            [.. scene.Tiled.SpritePaletteColors.Keys.Order().Select(entry => BorderEntry + entry)]))
        .ToArray();

    /// <summary>The patterns of the Scene.Load world's tiles that show in the sprite palette, from their first tile (#4157).</summary>
    private (int FirstTile, byte[] Patterns) SpritePalettePatterns =>
        tiledWorld is { } tiled ? (tiled.SpritePaletteFirstTile, tiled.SpritePalettePatterns) : (256, []);

    /// <summary>
    /// The glyphs of the program's prints (#3232), from the first tile after the sprite assets' copies, or after the
    /// built-in tiles before every scene's own (#3291).
    /// </summary>
    internal SdkGlyphTiles Glyphs { get; private set; } = SdkGlyphTiles.None;

    /// <summary>The static setup plan, which holds the run-time prints and parses one as the runtime meets it (#3233).</summary>
    internal SdkStaticSetupPlan StaticSetupPlan => staticSetupPlan;

    // The background font placement and the subset of glyphs a HUD drawn with sprites can show (#4248), computed once
    // from the immutable setup plan so sprite planning already knows the sprite-HUD glyph tile reservation (#4557).
    private readonly (IReadOnlyList<SdkLoadedFont> Placed, IReadOnlyList<SdkLoadedFont> Shown) fontPlacement =
        staticSetupPlan.Hud.Sprites
            ? staticSetupPlan.Hud.SpriteGlyphs(staticSetupPlan.Fonts, [.. staticSetupPlan.HudPrints], profile.Capabilities.ScreenTiles)
            : (staticSetupPlan.Fonts, []);

    private IReadOnlyList<SdkLoadedFont> HudFonts => fontPlacement.Shown;

    private int HudGlyphCount => HudFonts.Sum(font => font.Glyphs.Length);

    /// <summary>
    /// The name table's rows, from the first, that a scene activation writes (#4121): all of them, but under a HUD in the
    /// background those above its top, so its rows keep what the HUD showed and it shows whole in the new scene's first
    /// picture; the rows below the screen show only through Tilemap.SetScroll's raw scroll.
    /// </summary>
    internal int ActivatedNameTableRows =>
        StaticSetupPlan.Hud is { Rows: not 0, Sprites: false } hud ? hud.PlayfieldRows(profile.Capabilities.ScreenTiles) : NameTableRows;

    /// <summary>
    /// Places the fonts' glyphs from <paramref name="firstFreeTile"/> on, among the 256 a name table cell reaches without
    /// its high tile bit; in a program whose scenes number their own tiles, from the first tile after the built-in ones,
    /// where every scene numbers its own after them (<see cref="SceneRoom"/>). Under a HUD drawn with sprites, the glyphs
    /// the HUD can show come first, which <see cref="DrawHudWithSprites"/> copies (#4248).
    /// </summary>
    internal SdkGlyphTiles LoadFonts(int firstFreeTile) =>
        Glyphs = new SdkGlyphTiles(
            fontPlacement.Placed,
            StaticSetupPlan.SceneGlyphs.Count != 0 ? MasterSystemBackgroundImage.FirstTile : firstFreeTile,
            profile.DisplayName);

    /// <summary>
    /// What each scene's own art takes beside the glyphs (#3291): in a program whose scenes number their own tiles, the
    /// tiles after the glyphs', which follow the built-in ones, and the background palette's entries before the glyphs'
    /// colors. Those take the last entries the program's palette writes leave, which <c>ApplyPalettes</c> has made by
    /// then, one for each color identity of the fonts that no written entry shows, from entry 2 on, so that a scene keeps
    /// its entry 0 and one more. Otherwise a scene takes every tile after the built-in ones and the whole palette.
    /// </summary>
    internal MasterSystemSceneRoom SceneRoom => SceneRoomFor(sceneSymbol: null);

    internal MasterSystemSceneRoom SceneRoomFor(string? sceneSymbol)
    {
        var glyphs = StaticSetupPlan.SceneGlyphs;
        var spriteRoom = SpriteRoomFor(sceneSymbol);
        if (glyphs.Count == 0)
        {
            return MasterSystemSceneRoom.Whole with { Sprites = spriteRoom };
        }

        var identity = profile.ColorPalette.Identity;
        var written = Enumerable.Range(0, MasterSystemObjectPatternWindow.CramBase).Where(entry => explicitColors[entry]);
        var colors = SdkGlyphTiles.Unheld(glyphs.Fonts, written.Select(entry => profile.CramRgb(cram[entry])), identity)
            .Select(identity)
            .Distinct()
            .Count();
        var glyphEntries = Enumerable.Range(2, MasterSystemObjectPatternWindow.CramBase - 2).Reverse().Where(entry => !explicitColors[entry]).Take(colors);
        var first = MasterSystemBackgroundImage.FirstTile;
        return new MasterSystemSceneRoom(
            first + glyphs.Count,
            glyphEntries.DefaultIfEmpty(MasterSystemObjectPatternWindow.CramBase).Min(),
            scene => glyphs.NoRoom([scene], first, $"the {256 - first} background tiles the {profile.DisplayName} numbers for a scene"))
        {
            // Only a font of one color identity hides in an entry 0 of that identity: a font of several always shows.
            Inks = [.. glyphs.Fonts.SelectMany(font => font.Art.Where(art => art.Kind == "font" && art.Colors.Select(identity).Distinct().Count() == 1)
                .Select(art => (font.Name, art.Colors[0])))],
            Sprites = spriteRoom,
        };
    }

    /// <summary>
    /// The sprite palette's entries a scene's tiles may show (#4157), once the sprites are planned: those the sprite
    /// assets' colors, HUD glyph colors, or the program's palette writes fix, with their colors, and the others but
    /// those Flash and Glow change (#4637).
    /// None when the program writes the sprite palette's entry 0, which the scene's tiles in that palette show where
    /// their art shows the scene's entry 0.
    /// </summary>
    private MasterSystemSpriteRoom? SpriteRoomFor(string? sceneSymbol)
    {
        if (explicitColors[BorderEntry])
        {
            return null;
        }

        var spriteEntries = Enumerable.Range(1, SpriteEntries - 1);
        var takenEntries = objectPatterns.TakenEntries(sceneSymbol);
        var sourceCram = (sceneSymbol is null ? null : objectPatterns.MapCram(sceneSymbol)) ?? cram.Skip(BorderEntry).Take(SpriteEntries).ToArray();
        var fixedEntries = spriteEntries
            .Where(entry => takenEntries.Contains(entry) || hudReservedSpriteEntries.Contains(entry) || explicitColors[BorderEntry + entry])
            .ToDictionary(entry => entry, entry => explicitColors[BorderEntry + entry] ? cram[BorderEntry + entry] : sourceCram[entry]);
        var free = spriteEntries.Where(entry => !fixedEntries.ContainsKey(entry) && !objectPatterns.RecoloredEntries.Contains(entry)).ToArray();
        return fixedEntries.Count + free.Length == 0 ? null : new MasterSystemSpriteRoom(fixedEntries, free);
    }

    /// <summary>
    /// Gives the glyphs the background palette, CRAM 0-15, which their cells show (#3253): entry 0 and the entries the
    /// setup set keep their colors, and the glyphs' colors take the others; in a program whose scenes color their own
    /// entries (<see cref="SceneRoom"/>), only the others after them, the same in every scene.
    /// </summary>
    internal void PaintGlyphs()
    {
        var palette = new SdkGlyphPalette(
            [.. cram.Take(MasterSystemObjectPatternWindow.CramBase).Select(profile.CramRgb)],
            Enumerable.Range(0, MasterSystemObjectPatternWindow.CramBase).Where(entry => explicitColors[entry]).ToHashSet(),
            profile.ColorPalette,
            EncodeGlyph,
            profile.Id);
        if (StaticSetupPlan.SceneGlyphs.Count != 0)
        {
            palette = palette with { Scenes = Enumerable.Range(0, SceneRoom.Colors).Where(entry => !explicitColors[entry]).ToHashSet() };
        }

        foreach (var (entry, color) in Glyphs.Paint(palette))
        {
            cram[entry] = profile.CramFromIdentity(color.Id);
        }

        Warnings.AddRange(Glyphs.Warnings);
    }

    private static byte[] EncodeGlyph(byte[] entries)
    {
        var tile = new byte[MasterSystemVram.TileBytes];
        for (var pixel = 0; pixel < 64; pixel++)
        {
            MasterSystemPixels.SetPixel(tile, 0, pixel % 8, pixel / 8, entries[pixel]);
        }

        return tile;
    }

    private const ushort SpritePaletteAttribute = MasterSystemVram.SpritePaletteAttribute;

    // The border, and the left column a scrolling camera blanks, show sprite entry 0 (register 7).
    // Sprites never show that entry, so it copies the world's background entry (entry 0 without a
    // Scene.Load world), unless the program sets it.
    private const int BorderEntry = MasterSystemObjectPatternWindow.CramBase;

    // The entries of the sprite palette, CRAM 16-31.
    private const int SpriteEntries = CramEntries - MasterSystemObjectPatternWindow.CramBase;

    private byte[] CramBytes
    {
        get
        {
            var colors = cram.ToArray();
            colors[BorderEntry] = BorderColor(colors, worldBorderSource);
            return profile.CramBytes(colors);
        }
    }

    // The background entry the Scene.Load world's border copies.
    private int? worldBorderSource;

    // The border's color for the background colors in effect, so a color set on the entry it copies
    // reaches it too.
    private ushort BorderColor(IReadOnlyList<ushort> background, int? source) =>
        explicitColors[BorderEntry] ? cram[BorderEntry] : background[source ?? 0];

    /// <summary>The Scene.Map or Scene.Load world, if the program declares one; the camera places it in the name table.</summary>
    internal MasterSystemWorld? World { get; set; }

    /// <summary>The codes of the kinds the program collects with Scene.Collect (#1444); empty when it collects none.</summary>
    internal IReadOnlyCollection<int> CollectibleCodes { get; set; } = [];

    /// <summary>The collectibles of the Scene.Load world (#1444), or null.</summary>
    internal WorldCollectibles? WorldCollectibles { get; private set; }

    /// <summary>
    /// Whether the program collects tiles some world holds, or a tile Scene.SetTile draws (#3710), so the collectible
    /// runtime is emitted, whether or not a Scene.Collect call is left in the emitted code (#2934).
    /// </summary>
    internal bool Collects => CollectibleCodes.Count != 0 && ((ActivatesWorlds
        ? ActivatedWorlds.Any(activated => activated.Tiled.Collectibles is not null)
        : WorldCollectibles is not null) || CompiledMaps.Any(map => map.TileChanges?.DrawsCollectibles == true));

    /// <summary>The names of the tiles the program draws with Scene.SetTile (#1502), in its numbering; empty when it draws none.</summary>
    internal IReadOnlyList<WorldSetTileName> SetTileNames { get; set; } = [];

    /// <summary>The tiles Scene.SetTile may draw in the Scene.Load world (#1502), or null.</summary>
    internal WorldTileChanges? WorldTileChanges { get; private set; }

    /// <summary>The tiles the program's Tilemap.Set and Tilemap.Fill may place (#2368), which each scene loads.</summary>
    internal TilemapPlacedTiles PlacedTiles { get; init; } = TilemapPlacedTiles.None;

    /// <summary>The table of the Scene.Load world for Tilemap.Set and Tilemap.Fill (#2368), or null.</summary>
    internal SceneTileTable? WorldTiles { get; private set; }

    /// <summary>
    /// The table static setup's Tilemap.Set and Tilemap.Fill place through (#2368): the Scene.Load world's, or that of
    /// the one scene a program activates at boot; null to keep their tile numbers.
    /// </summary>
    internal SceneTileTable? SetupTiles { get; set; }

    /// <summary>
    /// The worlds a program that activates worlds declares, by id. None is drawn at boot: each one
    /// is copied into the VDP when it is activated. <see cref="World"/> is then the first one, whose
    /// size the camera and collision code is built for when every world shares it, and otherwise the
    /// largest (<see cref="WorldSizes"/>); the flags a box query reads are each world's own
    /// (<see cref="CompiledMaps"/>).
    /// </summary>
    internal IReadOnlyList<MasterSystemCompiledWorld> ActivatedWorlds { get; private set; } = [];

    /// <summary>Whether the program activates worlds.</summary>
    internal bool ActivatesWorlds => ActivatedWorlds.Count != 0;

    /// <summary>The sizes of the worlds the program activates, when they differ (#2271); null otherwise.</summary>
    internal MasterSystemWorldSizesSummary? WorldSizes { get; private set; }

    /// <summary>
    /// The compiled maps with their runtime ids, names, symbols, tile-change tables and collectibles:
    /// every activated map, or the single map with id 0 and null name/symbol.
    /// </summary>
    internal IReadOnlyList<MasterSystemCompiledMapData> CompiledMaps => ActivatesWorlds
        ? ActivatedWorlds.Select(activated => new MasterSystemCompiledMapData(
            activated.Id,
            activated.Name,
            activated.Symbol,
            activated.Tiled.World,
            activated.Tiled.TileChanges,
            activated.Tiled.Collectibles)).ToArray()
        : World is { } single
            ? [new MasterSystemCompiledMapData(0, null, null, single, WorldTileChanges, WorldCollectibles)]
            : [];

    /// <summary>
    /// The tables of the scenes that number Tilemap.Set's tiles by their tilesets (#2368), with the ids of
    /// <see cref="CompiledMaps"/>.
    /// </summary>
    internal IReadOnlyList<(int Id, SceneTileTable Table)> SceneTileTables => ActivatesWorlds
        ? ActivatedWorlds.Where(activated => activated.Tiled.Tiles is not null).Select(activated => (activated.Id, activated.Tiled.Tiles!)).ToArray()
        : WorldTiles is { } tiles ? [(0, tiles)] : [];

    /// <summary>Whether boot activates the program's only world, as Game Boy and NES start with it.</summary>
    internal bool StartsWithActiveWorld { get; private set; }

    /// <summary>
    /// Whether the program shows each activated world itself once its camera is in place (#1507), so a commit
    /// leaves the display off.
    /// </summary>
    internal bool HoldsDisplay { get; private set; }

    /// <summary>Whether the boot leaves the one scene's display off for a follow camera's first settle (#2370).</summary>
    internal bool HoldsBootDisplay { get; private set; }

    /// <summary>Whether a commit leaves the display off for the colors the program writes at its frame waits after it (#4955).</summary>
    internal bool HoldsDisplayForPalettes { get; private set; }

    internal void SetDisplayHold(SdkWorldActivationProgram? activation)
    {
        HoldsDisplay = activation?.HoldsDisplay == true;
        HoldsBootDisplay = activation?.HoldsBootDisplay == true;
        HoldsDisplayForPalettes = activation?.HoldsDisplayForPalettes(writesPaletteAtFrameWaits: true) == true;
    }

    /// <summary>The background patterns a Scene.Load world's tiles use, from the first tile after the built-in ones.</summary>
    private byte[] BackgroundPatterns { get; set; } = [];

    internal Dictionary<string, IReadOnlyList<MasterSystemAnimatedTile>> AnimatedTiles { get; } = new(StringComparer.Ordinal);

    /// <summary>What the setup lowered with a loss the program should hear about, such as quantized colors.</summary>
    internal List<Diagnostic> Warnings { get; } = [];

    /// <summary>
    /// Takes a Scene.Load world: its tiles and flags, its background patterns, and the background
    /// palette planned from its art; an explicit Palette.Set on an entry wins.
    /// </summary>
    internal void SetTiledWorld(MasterSystemTiledWorld tiled, string? worldName, string? symbol = null)
    {
        World = tiled.World;
        WorldCollectibles = tiled.Collectibles;
        WorldTileChanges = tiled.TileChanges;
        WorldTiles = tiled.Tiles;
        SetupTiles = tiled.Tiles;
        BackgroundPatterns = tiled.Patterns;
        tiledWorld = tiled;
        tiledWorldName = worldName;
        foreach (var (entry, color) in tiled.SpritePaletteColors)
        {
            cram[BorderEntry + entry] = color;
        }

        worldBorderSource = tiled.BorderSource;
        if (symbol is not null) RegisterAnimations(symbol, worldName, tiled);
        for (var entry = 0; entry < tiled.BackgroundColors.Count; entry++)
        {
            if (tiled.BackgroundColors[entry] is { } color && !explicitColors[entry])
            {
                cram[entry] = color;
            }
        }

        Warnings.AddRange(tiled.Warnings);

        NeedsUpload = true;
    }

    private void RegisterAnimations(string symbol, string? worldName, MasterSystemTiledWorld tiled)
    {
        var tiles = tiled.AnimatedTiles;
        if (tiles.Count == 0) return;

        var name = worldName ?? SdkTileAnimationPlan.LoadedWorld;
        const int room = MasterSystemTileUploads.TilesPerVBlank;
        foreach (var tile in tiles)
        {
            if (tile.Cells > room)
            {
                throw Diagnostics.Error(tiled.WorldLayerAt, DiagnosticCodes.ResourceLimitExceeded,
                    $"Target '{profile.Id}' animates Tiled tiles of at most {room} 8x8 cells; scene '{name}' has one of {tile.Cells} cells.");
            }
        }

        var plan = SdkTileAnimationPlan.Create(profile.Id,
            tiles.Select(tile => tile.Frames.Select(frame => (ushort)frame.DurationTicks)),
            tiles.Select(tile => tile.Cells), room);
        if (plan.Warning(worldName) is { } warning)
        {
            Warnings.Add(Diagnostics.ResourceWarning(worldName, DiagnosticCodes.TileAnimationTooShort, warning));
        }

        AnimatedTiles.Add(symbol, tiles);
    }

    /// <summary>
    /// Takes the worlds a program activates, which must all start at one stream row, and their warnings.
    /// </summary>
    internal void SetActivatedWorlds(IReadOnlyList<MasterSystemCompiledWorld> worlds, bool startsWithActiveWorld)
    {
        var first = worlds[0];
        foreach (var world in worlds)
        {
            // The name table holds every world's rows from one row, which the camera counts from.
            var streamY = world.Tiled.World.StreamY;
            if (streamY != first.Tiled.World.StreamY)
            {
                throw new InvalidOperationException(
                    $"Target 'sms' activates scenes that start at one name table row: '{first.Name}' starts at row {first.Tiled.World.StreamY}, but '{world.Name}' at row {streamY}; give every scene the same 'retrosharpStreamY'.");
            }

            Warnings.AddRange(world.Tiled.Warnings);
            RegisterAnimations(world.Symbol, world.Name, world.Tiled);
        }

        // Every scene's tiles that show in the background palette lie below those any scene shows in the sprite palette,
        // which one tile number tells apart (#4157).
        if (worlds.Where(world => world.Tiled.SpritePalettePatterns.Length != 0).MinBy(world => world.Tiled.SpritePaletteFirstTile) is { } lowest
            && worlds.FirstOrDefault(world => world.Tiled.BackgroundPaletteEnd > lowest.Tiled.SpritePaletteFirstTile) is { } crossing)
        {
            throw Diagnostics.Error(
                crossing.Tiled.WorldLayerAt,
                DiagnosticCodes.ResourceLimitExceeded,
                $"Scene '{crossing.Name}' needs tiles {crossing.Tiled.FirstTile} to {crossing.Tiled.BackgroundPaletteEnd - 1} in the {profile.DisplayName} background palette, but scene '{lowest.Name}' shows tiles from {lowest.Tiled.SpritePaletteFirstTile} in the sprite palette, and a tile's number chooses its palette in every scene; draw either scene in fewer tiles or colors.");
        }

        WorldSizes = MasterSystemWorldSizes.Of(worlds);
        World = first.Tiled.World;
        ActivatedWorlds = worlds;
        StartsWithActiveWorld = startsWithActiveWorld;
    }

    /// <summary>
    /// A world's view once it is activated: the boot name table's static cells with the world
    /// drawn over them, as little-endian words, and the background colors with its planned palette
    /// (an explicit Palette.Set wins), then the border entry.
    /// </summary>
    private MasterSystemCompiledWorld Activated(MasterSystemCompiledWorld world, Action<Action<int, int, int>> drawWorld)
    {
        var cells = nameTable.ToArray();
        drawWorld((x, y, tile) => cells[(y * NameTableColumns) + x] = (ushort)tile);
        var colors = cram.Take(16).ToArray();
        for (var entry = 0; entry < world.Tiled.BackgroundColors.Count; entry++)
        {
            if (world.Tiled.BackgroundColors[entry] is { } color && !explicitColors[entry])
            {
                colors[entry] = color;
            }
        }

        // The colors run on to the border entry, so the border follows the world's background, and on to the last sprite
        // entry the world fills (#4157), or all 16 sprite palette entries when per-scene sprite palettes are active (#4570).
        ushort[] spriteColors;
        if (objectPatterns.MapCram(world.Symbol) is { } mapCram)
        {
            spriteColors = mapCram.ToArray();
            for (var entry = 1; entry < spriteColors.Length; entry++)
            {
                if (explicitColors[BorderEntry + entry] || hudReservedSpriteEntries.Contains(entry))
                {
                    spriteColors[entry] = cram[BorderEntry + entry];
                }
            }
        }
        else
        {
            spriteColors = cram.Skip(BorderEntry).Take(world.Tiled.SpritePaletteColors.Keys.DefaultIfEmpty(0).Max() + 1).ToArray();
        }

        spriteColors[0] = BorderColor(colors, world.Tiled.BorderSource);
        foreach (var (entry, color) in world.Tiled.SpritePaletteColors)
        {
            spriteColors[entry] = color;
        }

        var sceneTiles = objectPatterns.SetOf(world.Symbol);
        return world with
        {
            NameTable = cells.Select(entry => (ushort)(entry | PaletteAttribute(entry))).SelectMany(entry => new[] { (byte)entry, (byte)(entry >> 8) }).ToArray(),
            Colors = profile.CramBytes([.. colors, .. spriteColors]),
            SpriteSetIndex = sceneTiles?.Index ?? -1,
            SpriteTiles = sceneTiles?.Data ?? [],
            SpriteFirstTile = sceneTiles?.FirstTile ?? 0,
        };
    }

    /// <summary>
    /// Draws the one world into the boot name table through <paramref name="draw"/>, then writes again over it the cells
    /// the setup set after it was loaded.
    /// </summary>
    internal void DrawWorld(Action<Action<int, int, int>> draw)
    {
        draw(SetTile);
        foreach (var (x, y, tile) in cellsOverWorld)
        {
            SetTile(x, y, tile);
        }
    }

    /// <summary>Draws each activated world through <paramref name="draw"/> into the name table its activation copies.</summary>
    internal void DrawActivatedWorlds(Action<MasterSystemWorld, Action<int, int, int>> draw) =>
        ActivatedWorlds = [.. ActivatedWorlds.Select(world => Activated(world, setTile => draw(world.Tiled.World, setTile)))];

    /// <summary>A static Tilemap.Set or Tilemap.Fill cell: once the boot scene is held it is written again over the drawn map.</summary>
    internal void SetSetupTile(int x, int y, int tile)
    {
        if (World is not null)
        {
            cellsOverWorld.Add((x, y, tile));
        }

        SetTile(x, y, tile);
    }

    internal void SetTile(int x, int y, int tile)
    {
        nameTable[(y * NameTableColumns) + x] = (ushort)tile;
        NeedsUpload = true;
    }

    /// <summary>A palette declaration's color: it wins like Palette.Set, and planned sprite colors keep off it.</summary>
    internal void DeclareColor(int index, ushort color)
    {
        SetColor(index, color);
        declaredColors[index] = true;
    }

    internal void SetColor(int index, ushort color)
    {
        cram[index] = color;
        explicitColors[index] = true;
        NeedsUpload = true;
    }

    // The sprite palette's entries the glyphs of a HUD drawn with sprites take, their colors and their tiles, once painted.
    private IReadOnlySet<int> hudReservedSpriteEntries = new HashSet<int>();

    private SdkGlyphTiles? reservedHudGlyphs;

    private IReadOnlyDictionary<int, TargetHardwareColor>? reservedHudGlyphColors;

    /// <summary>
    /// Offers the sprite patterns' tenant the sprite pattern table and the sprite palette, as the program's palette writes
    /// leave it, before the scenes, whose tiles may show the sprite palette's free entries (#4157). The colors the tenant
    /// chooses fill CRAM 16-31, but an entry a palette write sets keeps its color.
    /// </summary>
    internal void PlaceObjectPatterns()
    {
        var entries = Enumerable.Range(1, SpriteEntries - 1);
        objectPatterns.Place(new MasterSystemSpritePlacement(
            cram.Skip(BorderEntry).Take(SpriteEntries).ToArray(),
            entries.Where(entry => declaredColors[BorderEntry + entry]).ToHashSet(),
            entries.Where(entry => explicitColors[BorderEntry + entry]).ToHashSet(),
            HudGlyphCount,
            StaticSetupPlan.Hud.Sprites ? PaintHudGlyphs : null,
            MasterSystemBackgroundImage.FirstTile));
        var spritePalette = objectPatterns.Cram;
        for (var entry = 0; entry < spritePalette.Count; entry++)
        {
            var index = BorderEntry + entry;
            if (!explicitColors[index])
            {
                cram[index] = spritePalette[entry];
            }
        }

        NeedsUpload |= !objectPatterns.IsEmpty || objectPatterns.BackgroundPatterns.Length != 0;
    }

    // Paints the glyphs of a HUD drawn with sprites once in CRAM 17-31, after the colors the patterns every scene shows
    // take, so every scene keeps identical HUD glyph indices and #4157 scenes can reuse them (#4570).
    private MasterSystemObjectGlyphs PaintHudGlyphs(ushort[] residentCram, IReadOnlySet<int> residentTaken)
    {
        var merged = residentCram.ToArray();
        for (var entry = 1; entry < SpriteEntries; entry++)
        {
            if (explicitColors[BorderEntry + entry])
            {
                merged[entry] = cram[BorderEntry + entry];
            }
        }

        var fixedEntries = Enumerable.Range(1, SpriteEntries - 1)
            .Where(entry => residentTaken.Contains(entry) || explicitColors[BorderEntry + entry])
            .ToHashSet();
        var palette = new SdkGlyphPalette(
            [.. merged.Take(SpriteEntries).Select(profile.CramRgb)],
            fixedEntries,
            profile.ColorPalette,
            EncodeGlyph,
            profile.Id)
        {
            Sprites = true,
        };
        var glyphs = new SdkGlyphTiles(HudFonts, 0, profile.DisplayName, MasterSystemObjectPatternWindow.Tiles, "sprite");
        var writtenColors = glyphs.Paint(palette);
        var hudEntries = new HashSet<int>();
        foreach (var (entry, color) in writtenColors)
        {
            merged[entry] = profile.CramFromIdentity(color.Id);
            hudEntries.Add(entry);
        }

        hudReservedSpriteEntries = hudEntries;
        reservedHudGlyphs = glyphs;
        reservedHudGlyphColors = writtenColors;
        return new MasterSystemObjectGlyphs(merged, hudEntries, first => glyphs.PlacedAt(first, MasterSystemObjectPatternWindow.Tiles, "sprite"));
    }

    /// <summary>
    /// The glyphs as sprite tiles, in a program whose HUD is drawn with sprites (#3241): those the HUD can show, the first
    /// of <see cref="Glyphs"/> in their order (#4248), so such a glyph's sprite tile is its background tile plus one
    /// constant, from the first sprite tile after the resident sprite assets; none otherwise.
    /// </summary>
    internal SdkGlyphTiles HudGlyphs { get; private set; } = SdkGlyphTiles.None;

    /// <summary>
    /// Draws the HUD with sprites (#3241) where the frontend decides it is (<see cref="SdkHud.Sprites"/>, #3375), once the
    /// sprites are planned with their flips: the glyphs take sprite tiles
    /// (<see cref="HudGlyphs"/>) and the sprite palette, CRAM 16-31, where entry 0 is transparent, the entries the sprite
    /// assets' colors take and those the program set keep their colors, and the glyphs' colors take the others.
    /// </summary>
    internal void DrawHudWithSprites()
    {
        var hud = StaticSetupPlan.Hud;
        var perRow = Portable2DMasterSystemHudSprites.PerRow(profile);
        if (objectPatterns.SpriteTarget.Reserved.Count > MasterSystemLoweringMemory.Sprites.HardwareSpriteCount)
        {
            throw Diagnostics.Error(
                hud.At,
                DiagnosticCodes.ResourceLimitExceeded,
                $"'Hud.Print' at row {hud.Rows - 1} makes a HUD of {hud.Rows} rows, and under a camera that scrolls the map the {profile.DisplayName} draws the HUD with sprites, "
                + $"{perRow} a row, of which its {MasterSystemLoweringMemory.Sprites.HardwareSpriteCount} hold {MasterSystemLoweringMemory.Sprites.HardwareSpriteCount / perRow} rows; print in fewer HUD rows.");
        }

        var (first, end) = objectPatterns.FreeTiles;
        var painted = reservedHudGlyphs
            ?? throw new InternalCompilerError("Sprite-HUD glyphs must be painted by PlaceObjectPatterns before DrawHudWithSprites.");
        var hudEnd = first + painted.Count;
        if (hudEnd > end)
        {
            throw new InternalCompilerError(
                $"Sprite-HUD glyphs [{first}..{hudEnd}) overlap planned scene/paged sprite tiles, which start at {end}.");
        }

        HudGlyphs = painted.PlacedAt(first, MasterSystemObjectPatternWindow.Tiles, "sprite");
        foreach (var (entry, color) in reservedHudGlyphColors!)
        {
            cram[MasterSystemObjectPatternWindow.CramBase + entry] = profile.CramFromIdentity(color.Id);
        }

        Warnings.AddRange(HudGlyphs.Warnings);
    }

    // Tiles 6-255 of the background pattern table, the ones a name table cell reaches without its
    // high tile bit.
    private const int MaxSpriteBackgroundTiles = SdkStaticSetupPlan.SpriteBackgroundTilesEnd - MasterSystemBackgroundImage.FirstTile;

    /// <summary>
    /// The background the boot loads, as plain data, once the scenes are placed: whether the background shows the
    /// sprite assets' tiles is decided here, before any cell is written out with its palette attribute.
    /// </summary>
    internal MasterSystemBackgroundImage BackgroundImage()
    {
        SpriteTilesShowAsBackground = ShowsSpriteTiles();
        var spritePalette = SpritePalettePatterns;
        return new MasterSystemBackgroundImage
        {
            ActivatesMaps = ActivatesWorlds,
            Fonts = Glyphs.Fonts,
            Warnings = [.. Warnings],
            Uploads = NeedsUpload,
            NameTableRows = DrawnNameTableRows(),
            SpritePaletteTiles = SpritePaletteTiles,
            Patterns = BackgroundPatterns,
            SpritePaletteFirstTile = spritePalette.FirstTile,
            SpritePalettePatterns = spritePalette.Patterns,
            SpriteTilePatterns = SpriteTilesShowAsBackground ? objectPatterns.BackgroundPatterns : [],
            GlyphFirstTile = Glyphs.FirstTile,
            GlyphPatterns = Glyphs.TileData,
            ExtraSprites = HudGlyphs.TileData.Length == 0 ? null : new("hud_glyph_tiles", HudGlyphs.FirstTile, HudGlyphs.TileData),
            Cram = CramBytes,
        };
    }

    // A setup cell showing a sprite tile was already checked in PlanSprites via
    // SdkStaticSetupPlan.RequireSpriteBackgroundTilesFit; a runtime write that only may show one
    // goes without the copy, with a warning, when it does not fit.
    private bool ShowsSpriteTiles()
    {
        if (objectPatterns.BackgroundPatterns.Length == 0
            || !StaticSetupPlan.UsesSpriteTilesAsBackground(MasterSystemBackgroundImage.FirstTile))
        {
            return false;
        }

        if (!StaticSetupPlan.SetupWritesSpriteTilesAsBackground(MasterSystemBackgroundImage.FirstTile)
            && objectPatterns.BackgroundPatterns.Length / MasterSystemVram.TileBytes > MaxSpriteBackgroundTiles)
        {
            Warnings.Add(Diagnostics.Warning(
                DiagnosticCodes.AssetLimitation,
                $"Target 'sms' does not show sprite asset tiles as background: its sprite assets have {objectPatterns.BackgroundPatterns.Length / MasterSystemVram.TileBytes} tiles and the background pattern table holds {MaxSpriteBackgroundTiles} from tile {MasterSystemBackgroundImage.FirstTile}, so a runtime Tilemap.Set of a tile from {MasterSystemBackgroundImage.FirstTile} shows nothing."));
            return false;
        }

        foreach (var assetName in objectPatterns.BackgroundArtWithLayout)
        {
            Warnings.Add(Diagnostics.ResourceWarning(
                assetName,
                DiagnosticCodes.AssetLimitation,
                $"Target 'sms' numbers the background tiles of sprite asset '{assetName}' by the cells of its source frame; NES numbers an explicit layout frame by its own cells, so a tile number written for NES may show another tile."));
        }

        return true;
    }
}

/// <summary>
/// Portable2D's static setup on the Master System and Game Gear (ADR 0019): the program's scenes, worlds, fonts and
/// logical palettes, which <see cref="SdkStaticSetupWalk"/> drives, laid out as the background the boot loads
/// (<see cref="MasterSystemBackgroundImage"/>) beside the object patterns of the same build. The library's extension keeps
/// the setup it ran, and its later hooks read here what only they understand of the same maps.
/// </summary>
internal sealed class Portable2DMasterSystemBackgroundSetup
{
    private readonly MasterSystemVideoImage video;
    private IReadOnlyList<MasterSystemCompiledMapData>? maps;
    private IReadOnlyList<SdkCollisionWorld>? flagMaps;

    private Portable2DMasterSystemBackgroundSetup(
        MasterSystemVideoImage video,
        MasterSystemBackgroundImage image,
        MasterSystemAudioAssets audio,
        bool playsAudio)
    {
        this.video = video;
        var sprites = video.ObjectPatterns;
        TilemapSets = sprites.TilemapSets;
        KeptCells = sprites.KeptCells;
        Image = image with
        {
            ReservedSpriteCount = sprites.SpriteTarget.Reserved.Count,
            CellWrites = TilemapSets.Queue,
        };
        Audio = audio;
        PlaysAudio = playsAudio;
    }

    /// <summary>The background the boot loads, once the scenes are placed.</summary>
    internal MasterSystemBackgroundImage Image { get; }

    internal MasterSystemVideoImage Video => video;

    internal int PlayfieldRows => StaticSetup.Hud.PlayfieldRows(Profile.Capabilities.ScreenTiles);

    // The source requests one row per frame in animation order. The patterns follow the rows,
    // with padding only where a single OTIR would cross the mapper window.
    internal byte[]? TileUploads(ImportedRomTable table)
    {
        if (!video.AnimatedTiles.TryGetValue(table.Resource, out var tiles)) return null;

        const int bankSize = MasterSystemTileUploads.BankSize;
        var rows = new byte[tiles.Sum(tile => tile.Frames.Count) * MasterSystemTileUploads.RowBytes];
        var patterns = new List<byte>();
        var row = 0;
        foreach (var tile in tiles)
        {
            foreach (var frame in tile.Frames)
            {
                var offset = rows.Length + patterns.Count;
                var room = bankSize - offset % bankSize;
                if (room < frame.Patterns.Length)
                {
                    patterns.AddRange(new byte[room]);
                    offset += room;
                }

                if (offset + frame.Patterns.Length > CompilerGeneratedRomTable.MaxBankedBytes)
                {
                    throw Diagnostics.Error(table.Declaration, DiagnosticCodes.ResourceLimitExceeded,
                        $"The animated tiles of '{table.ResourceName}' need more than 64 KiB of upload data. Use fewer frames.");
                }

                rows[row] = (byte)tile.StableTile;
                rows[row + 1] = (byte)tile.Cells;
                rows[row + 2] = (byte)offset;
                rows[row + 3] = (byte)(offset >> 8);
                row += MasterSystemTileUploads.RowBytes;
                patterns.AddRange(frame.Patterns);
            }
        }

        return [.. rows, .. patterns];
    }

    /// <summary>The music and sound effects the setup declares, compiled for the PSG.</summary>
    internal MasterSystemAudioAssets Audio { get; }

    /// <summary>Whether the program plays music or sound effects, so the PSG player, its RAM and its streams exist.</summary>
    internal bool PlaysAudio { get; }

    /// <summary>The program's static setup, which the run-time prints read beside the glyphs.</summary>
    internal SdkStaticSetupPlan StaticSetup => video.StaticSetupPlan;
    internal MasterSystemProfile Profile => video.Profile;
    internal SdkRuntimeTilemapSets TilemapSets { get; }
    internal SdkKeptCells KeptCells { get; }

    /// <summary>The glyphs of the program's prints (#3232), which the run-time prints read.</summary>
    internal SdkGlyphTiles Glyphs => video.Glyphs;

    /// <summary>
    /// The map the camera and the collision code are built for: the program's one map, or the first it activates; null
    /// when it has none.
    /// </summary>
    internal MasterSystemWorld? World => video.World;

    /// <summary>The sizes of the maps the program activates, when they differ (#2271); null otherwise.</summary>
    internal MasterSystemWorldSizesSummary? WorldSizes => video.WorldSizes;

    /// <summary>The map the code shared by every map is planned for: the largest when their sizes differ, else <see cref="World"/>.</summary>
    internal MasterSystemWorld? PlannedWorld => WorldSizes?.Largest ?? World;

    /// <summary>The maps the program activates, in the order of their ids; empty when it activates none.</summary>
    internal IReadOnlyList<MasterSystemWorld> ActivatedWorlds => [.. video.ActivatedWorlds.Select(activated => activated.Tiled.World)];

    /// <summary>The map the program activates as <paramref name="id"/>.</summary>
    internal MasterSystemWorld ActivatedWorld(int id) => video.ActivatedWorlds.Single(activated => activated.Id == id).Tiled.World;

    /// <summary>
    /// The program's maps as the library reads them, with their runtime ids, names, symbols, tile changes and items: every
    /// activated map, or the one map with id 0 and neither name nor symbol.
    /// </summary>
    internal IReadOnlyList<MasterSystemCompiledMapData> Maps => maps ??= video.CompiledMaps;

    /// <summary>The flags of every map of <see cref="Maps"/>, as a box query reads them, with the tiles SetTile may draw into it.</summary>
    internal IReadOnlyList<SdkCollisionWorld> FlagMaps => flagMaps ??= [.. Maps.Select(map => SdkCollisionWorld.Of(
        map.Symbol,
        map.Map.Width,
        map.Map.Height,
        SdkCollisionWorld.FlagsOf(map.Map.ColumnMajorFlags.Select(tile => (WorldTileFlags)tile)),
        map.TileChanges))];

    /// <summary>The tables of the maps that number Tilemap.Set's tiles by their tilesets (#2368), with the ids of <see cref="Maps"/>.</summary>
    internal IReadOnlyList<(int Id, SceneTileTable Table)> TileTables => video.SceneTileTables;

    /// <summary>The names of the tiles the program draws with Scene.SetTile (#1502), in its numbering; empty when it draws none.</summary>
    internal IReadOnlyList<WorldSetTileName> SetTileNames => video.SetTileNames;

    /// <summary>
    /// The walk over the program's static setup, then the HUD drawn with sprites and the worlds drawn around the camera's
    /// start, in that order.
    /// </summary>
    internal static Portable2DMasterSystemBackgroundSetup Run(MasterSystemBackgroundSetup setup)
    {
        var sprites = Portable2DMasterSystemSpritePatterns.Of(setup.ObjectPatterns);
        var plan = sprites.StaticSetup;
        var image = new MasterSystemVideoImage(setup.Profile, plan, sprites)
        {
            CollectibleCodes = plan.WorldCollectibleKinds.Select(kind => plan.WorldTileKinds.ToList().IndexOf(kind)).ToArray(),
            SetTileNames = plan.WorldSetTileNames,
            PlacedTiles = plan.PlacedTiles,
        };
        var audio = new MasterSystemAudioAssets();
        var target = new MasterSystemStaticSetupTarget(image, setup, plan, sprites.WorldActivation, audio);
        plan.ApplyTo(target);
        target.Complete();
        image.Warnings.AddRange(audio.Warnings);

        // The VDP scrolls the background whole, so under a camera that scrolls the map no background row stays still,
        // and the HUD is drawn with sprites (#3241), whose tiles follow the sprite assets', as the frontend decides (#3375).
        if (plan.Hud.Sprites)
        {
            image.DrawHudWithSprites();
        }

        Portable2DMasterSystemCamera.PlaceWorld(image, plan.Camera);

        // The boot loads the background the setup leaves, once the scenes are placed.
        return new(image, image.BackgroundImage(), audio, sprites.PlaysAudio());
    }
}

/// <summary>
/// The Master System's and Game Gear's hardware actions for <see cref="SdkStaticSetupWalk"/>, over the
/// <see cref="MasterSystemVideoImage"/>. Its palette writes come before its sprites and scenes, which place around the
/// entries the program writes (#3291, #4157): a written entry wins over a scene's color whichever comes first.
/// </summary>
internal sealed class MasterSystemStaticSetupTarget(
    MasterSystemVideoImage image,
    MasterSystemBackgroundSetup setup,
    SdkStaticSetupPlan plan,
    SdkWorldActivationProgram activation,
    MasterSystemAudioAssets audio) : ISdkStaticSetupTarget
{
    private const int MaxRgb222Color = 0x3F;

    // RGB222 grays for the logical tones, lightest first, as NES projects them onto its grays.
    private static readonly byte[] LogicalToneGrays = [0x3F, 0x2A, 0x15, 0x00];

    private readonly List<WorldAssetDeclaration> worlds = [];
    private readonly List<MasterSystemCompiledWorld> activatedWorlds = [];

    private bool repeatsVertically;

    private MasterSystemProfile Profile => image.Profile;

    public Target2DCapabilities Capabilities => Profile.Capabilities;

    // The range checks name the machine the image is for, the Master System or the Game Gear.
    public string TargetName => Profile.DisplayName;

    public Size2D Tilemap { get; } = new(MasterSystemVram.NameTableColumns, MasterSystemVram.NameTableRows);

    public bool PalettesFirst => true;

    public void ApplyMusicAsset(SdkPluginMusicAssetResourceDeclaration music) => audio.AddMusic(music, TargetName, setup.PathOf);

    public void ApplySoundEffectAsset(SoundEffectAssetDeclaration soundEffect) => audio.AddSoundEffect(soundEffect, TargetName, setup.PathOf);

    // The scenes import once the sprites are placed (CompleteTypedResources).
    public void ApplyWorldAsset(WorldAssetDeclaration world) => worlds.Add(world);

    // The sprites are placed before the scenes, whose tiles may show the sprite palette's free entries (#4157).
    public void CompleteTypedResources()
    {
        image.PlaceObjectPatterns();
        foreach (var world in worlds)
        {
            var path = setup.PathOf(world.DeclaredPath);
            if (activation.RequiresTargetAdapter)
            {
                Activate(world, path, activation);
            }
            else
            {
                LoadWorld(path, world.Handle.Name, world.Handle.Symbol);
            }
        }
    }

    // A logical palette's four tones, lightest first, as a gray ramp: a background slot takes the four entries from
    // 4 x slot of the background palette, a sprite slot the three opaque ones after 4 x slot of the sprite palette, whose
    // entry 0 stays transparent.
    public void ApplyLogicalPalette(int slot, IReadOnlyList<int> tones, PaletteKind kind)
    {
        var first = SdkLogicalPalette.ToneCount * slot;
        var (entry, firstTone) = kind == PaletteKind.Background ? (first, 0) : (MasterSystemObjectPatternWindow.CramBase + first, 1);
        for (var tone = firstTone; tone < tones.Count; tone++)
        {
            image.DeclareColor(entry + tone, Profile.CramFromSmsColor(LogicalToneGrays[tones[tone]]));
        }
    }

    // A raw palette write names a CRAM entry (background 0-15, sprites 16-31) and an RGB222 color.
    public void SetRawPaletteColor(SdkStaticSetupStep.PluginRawPalette step)
    {
        var descriptor = step.Descriptor;
        var index = Range(descriptor.Values[0], MasterSystemVram.CramEntries - 1, $"{descriptor.InvocationName} argument 1", step.Span, "a CRAM entry from 0 to 31");
        var color = Range(descriptor.Values[1], MaxRgb222Color, $"{descriptor.InvocationName} argument 2", step.Span, "an RGB222 color from 0 to 63");
        image.SetColor(index, Profile.CramFromSmsColor(color));
    }

    public SceneTileTable? SetupTiles => image.SetupTiles;

    public void SetTile(int x, int y, int tile) => image.SetSetupTile(x, y, tile);

    // The image places the fonts the plan's prints use, or under a HUD drawn with sprites the HUD's glyphs first (#4248).
    // The glyphs follow the sprite assets' copies in the background's numbering, which take every cell of their frames.
    public SdkGlyphTiles LoadFonts(IReadOnlyList<SdkLoadedFont> fonts) =>
        image.LoadFonts(MasterSystemBackgroundImage.FirstTile + (image.ObjectPatterns.BackgroundPatterns.Length / MasterSystemVram.TileBytes));

    public void PaintGlyphs() => image.PaintGlyphs();

    // The scene is stored column by column (MasterSystemWorld).
    public void UseWorldMap(WorldMap2D map, WorldTileGrid tiles, int streamY)
    {
        var columnMajorTiles = new byte[map.TileCount];
        var columnMajorFlags = new byte[map.TileCount];
        for (var x = 0; x < map.Width; x++)
        {
            for (var y = 0; y < map.Height; y++)
            {
                columnMajorTiles[(x * map.Height) + y] = (byte)tiles.TileIdAt(x, y);
                columnMajorFlags[(x * map.Height) + y] = (byte)map.FlagsAt(x, y);
            }
        }

        image.World = new MasterSystemWorld(map.Width, streamY, map.Height, columnMajorTiles, columnMajorFlags);
    }

    public void RepeatWorldVertically() => repeatsVertically = true;

    public void LoadWorld(SdkStaticSetupStep.WorldLoad step) => LoadWorld(step.ResolvedPath, null, step.Scene.Handle.Symbol);

    // Scene.Strip composes a world the screen's width from the image and lowers it as Scene.Load does.
    public void LoadWorldStrip(SdkStaticSetupStep.WorldStrip step)
    {
        var capabilities = Profile.Capabilities;
        var path = setup.PathOf(step.ResolvedPath);
        var imagePath = PlatformAssetPathResolver.ResolvePngVariant(path, Profile.Id);
        var source = PngImage.Read(imagePath);
        var logical = SdkWorldStrip.Compose(
            Profile.Id,
            imagePath,
            source.Width,
            source.Height,
            step.Border,
            step.Fill,
            step.End,
            capabilities.ScreenTiles.Width,
            capabilities.ScrollingLeftInset / 8,
            step.Span);
        image.SetTiledWorld(MasterSystemTiledWorldImporter.Import(Profile, logical, Path.GetFileName(path), room: image.SceneRoom), null);
        repeatsVertically = true;
    }

    /// <summary>Once the walk is done: the one scene's repeats, or the activated scenes by id, and the display holds.</summary>
    internal void Complete()
    {
        if (repeatsVertically && activatedWorlds.Count != 0)
        {
            throw SdkVerticalRepeat.Unsupported(Profile.Id, "it activates scenes");
        }

        if (image.World is { } singleWorld)
        {
            // The one scene declared without activation repeats as its symbol says; a scene of the setup's calls has none.
            var symbol = activation.RequiresTargetAdapter ? null : worlds.LastOrDefault()?.Handle.Symbol;
            var repeatsHorizontally = plan.Camera.RepeatsHorizontally(symbol);
            if (repeatsVertically || repeatsHorizontally)
            {
                image.World = singleWorld with
                {
                    RepeatsVertically = repeatsVertically,
                    RepeatsHorizontally = repeatsHorizontally,
                };
            }
        }

        if (activatedWorlds.Count != 0)
        {
            image.SetActivatedWorlds(activatedWorlds.OrderBy(world => world.Id).ToArray(), activation.Catalog.StartupWorld is not null);
        }

        image.SetDisplayHold(activation);
    }

    // Scene.Load lowers a Tiled map through the raw route.
    private void LoadWorld(string path, string? worldName, string symbol) =>
        image.SetTiledWorld(MasterSystemTiledWorldImporter.Import(Profile, path, plan.WorldTileKinds, image.CollectibleCodes, image.SetTileNames, image.PlacedTiles, image.SceneRoom, worldName), worldName, symbol);

    private void Activate(WorldAssetDeclaration world, string path, SdkWorldActivationProgram activation)
    {
        var tiled = MasterSystemTiledWorldImporter.Import(Profile, path, plan.WorldTileKinds, image.CollectibleCodes, image.SetTileNames, image.PlacedTiles, image.SceneRoomFor(world.Handle.Symbol), world.Handle.Name);
        if (plan.Camera.RepeatsHorizontally(world.Handle.Symbol))
        {
            tiled = tiled with { World = tiled.World with { RepeatsHorizontally = true } };
        }

        activatedWorlds.Add(new MasterSystemCompiledWorld(activation.Catalog.OrdinalOf(world.Handle), world.Handle.Symbol, world.Handle.Name, tiled));
        if (activation.Catalog.StartupWorld?.Handle == world.Handle)
        {
            image.SetupTiles = tiled.Tiles;
        }
    }

    private int Range(int value, int max, string context, SourceSpan at, string meaning) =>
        SdkArgumentRange.Checked(value, 0, max, context, at, Profile.DisplayName, meaning);
}

/// <summary>
/// A map whose tiles show in the sprite palette (#4157), as the build report shows it: its tiles that do, by tileset
/// and id, and the CRAM entries (17-31) it gives colors.
/// </summary>
internal sealed record MasterSystemSpritePaletteScene(string Scene, IReadOnlyList<string> Tiles, IReadOnlyList<int> Entries)
{
    internal static BuildReportSection? Section(IReadOnlyList<MasterSystemSpritePaletteScene> scenes) =>
        scenes.Count == 0 ? null : new("spritePaletteTiles", scenes);
}
