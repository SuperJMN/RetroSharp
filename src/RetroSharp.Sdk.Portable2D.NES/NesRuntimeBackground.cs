namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D.Tiled;

/// <summary>
/// The scene data Portable2D keeps for lowering after static setup. The target receives
/// the physical background through <see cref="NesBackgroundImage"/>.
/// </summary>
internal sealed record NesRuntimeBackground
{
    /// <summary>
    /// The size in 8x8 cells of the map the camera, the collision code and the ROM's world data are built for: the one
    /// scene's, or the first activated scene's; null without a scene.
    /// </summary>
    public required Size2D? MapSize { get; init; }

    /// <summary>The attribute rows a camera streams with the map's columns, or null when it streams none.</summary>
    public required NesColumnAttributeStream? MapColumnAttributes { get; init; }

    /// <summary>The stream row the program gives its map: Scene.Map's, or that of the scene loaded last.</summary>
    public required int MapStreamY { get; init; }

    /// <summary>The name-table row the map's first row shows at.</summary>
    public required int MapBandRow { get; init; }

    /// <summary>The row the camera's scroll shows at its start over the map; 0 without one.</summary>
    public required int MapStartScrollRow { get; init; }

    /// <summary>Scene.RepeatVertically: the one scene repeats every height rows, so the camera Y runs past it.</summary>
    public required bool RepeatsVertically { get; init; }

    /// <summary>Scene.RepeatHorizontally: the one scene repeats every width columns (#3902).</summary>
    public required bool RepeatsHorizontally { get; init; }

    /// <summary>The one map of a program that activates none, when it is a Tiled scene the run time reads; else null.</summary>
    public required NesRuntimeMap? PackedMap { get; init; }

    /// <summary>The maps the program activates, or null when it activates none.</summary>
    public required NesActivatedMaps? ActivatedMaps { get; init; }

    /// <summary>The codes of the tile kinds the program collects with Scene.Collect (#1444); empty when it collects none.</summary>
    public required IReadOnlyCollection<int> CollectedKinds { get; init; }

    /// <summary>
    /// The physical sprite palettes each placed use of a sprite shows in, by its sprite and the slot it asks for: the
    /// first slot and how many follow it (#2404).
    /// </summary>
    public required IReadOnlyDictionary<(string SpriteId, int RequestedBaseSlot), (int BaseSlot, int Span)> SpritePaletteSlots { get; init; }

    /// <summary>The opaque sprite palette entries each map with its own sprite palettes uses, by its symbol (#4570).</summary>
    public required IReadOnlyDictionary<string, int> MapOpaqueSpriteEntries { get; init; }

    /// <summary>
    /// The physical sprite palettes the pieces of a sprite drawn at <paramref name="requestedBaseSlot"/> show in, its
    /// base palette first: the slots its PNG's layers were placed in (#2404). A use no placement covers (a sprite without
    /// a compiled asset) answers the requested slot itself.
    /// </summary>
    public IReadOnlyList<int> SpritePalettes(string spriteId, int requestedBaseSlot) =>
        SpritePaletteSlots.TryGetValue((spriteId, requestedBaseSlot), out var placed)
            ? Enumerable.Range(placed.BaseSlot, placed.Span).ToArray()
            : [requestedBaseSlot];

    /// <summary>Whether the program collects tiles with Scene.Collect (#1444).</summary>
    public bool CollectsTiles => CollectedKinds.Count != 0;

    /// <summary>Whether the program changes tiles with SetTile (#1502).</summary>
    public required bool SetsTiles { get; init; }

    /// <summary>The map the code shared by every map is first linked for: the one map, or the first activated.</summary>
    public NesRuntimeMap? FirstMap => ActivatedMaps?.Worlds[0].PackedWorld ?? PackedMap;

    /// <summary>
    /// The maps whose tiles the program may change, each by its index in the activation plan, or -1 for the only
    /// map of a program that activates none.
    /// </summary>
    public IReadOnlyList<(int Index, NesRuntimeMap Map)> ChangedMaps =>
        ActivatedMaps is { } scenes
            ? scenes.Worlds.Select(world => ((int)world.Index, world.PackedWorld)).ToArray()
            : PackedMap is { } map ? [(-1, map)] : [];

    /// <summary>The tile animations of the scenes: each activated scene's, or the one scene's.</summary>
    public IEnumerable<NesTiledAnimationPlan> Animations =>
        ActivatedMaps is { } scenes
            ? scenes.Animations.Select(world => world.Plan)
            : PackedMap is { } map ? [map.Animations] : [];

    internal bool NeedsVisibleTileColumnHigh => Animations.Any(plan => plan.WrapsAcrossStream && plan.MapWidth > byte.MaxValue);
}

/// <summary>
/// What the run time reads of one Tiled scene: the WorldPack bytes the ROM stages and the width and height in 8x8 cells
/// they hold (the scene's own, or the one shape of the scenes a program packs), the scene's own width and height and
/// the stream row it starts at, its tile animation, and the name-table row its first row shows at.
/// </summary>
internal sealed record NesRuntimeMap(
    byte[] SerializedBytes,
    int Width,
    int Height,
    int StreamY,
    int PackedWidth,
    int PackedHeight,
    NesTiledAnimationPlan Animations,
    int BandRow)
{
    /// <summary>Whether a cell SetTile changes may show another palette than before (#3709).</summary>
    public bool ChangesCellPalettes { get; init; }

    /// <summary>Whether a collected cell may show another palette than before (#4002).</summary>
    public bool CollectsCellPalettes { get; init; }

    /// <summary>Who moves each of the scene's rows: the scene, or a band of its layers.</summary>
    public IReadOnlyList<LayerStrip> Strips { get; init; } = [];

    /// <summary>
    /// The collectibles among the cells the scene's tile animation rewrites (#1444), which its commit keeps collected,
    /// or null when none of them is one or the program collects no tile.
    /// </summary>
    public NesAnimatedCollectibles? AnimatedCollectibles { get; init; }
}

internal sealed record NesColumnAttributeStream(IReadOnlyList<NesColumnAttributeRow> Rows);

// One visible attribute row for runtime column streaming. LowOffset/HighOffset are the compile-time
// offsets added to the runtime-computed base PPU attribute address to reach this row (LowOffset =
// intra-nametable attribute-row offset, HighOffset = nametable-Y offset). BytesByColumnBlock is indexed
// by the streamed source column divided by four (one entry per 4-column attribute block).
internal sealed record NesColumnAttributeRow(int LowOffset, int HighOffset, byte[] BytesByColumnBlock);

/// <summary>
/// An activated scene as the run time reads it: its index, its resource, its scene, the images its activation uploads,
/// and its 8x8 tiles and collision flags row by row.
/// </summary>
internal sealed record NesActivatedMap(
    byte Index,
    SdkResourceHandle Handle,
    NesRuntimeMap PackedWorld,
    int ChrPageBase,
    byte[] BackgroundPalette,
    byte[] NameTables,
    int[][] TileRows,
    byte[][] FlagRows,
    NesColumnAttributeStream? ColumnAttributes,
    bool RepeatsHorizontally)
{
    /// <summary>
    /// The smallest camera X a 64-column still ring shows this scene from without wrapping its right edge onto the left
    /// of the screen (#3902): 0 when the scene repeats horizontally, else <c>(width - 64) * 8</c>.
    /// </summary>
    public int SmallestStillRingX => RepeatsHorizontally
        ? 0
        : (PackedWorld.Width - NesHardwareGeometry.RingColumns) * NesTarget.Capabilities.TileSize.Width;

    /// <summary>The column the camera starts at over this scene (#3602).</summary>
    public int StartColumn { get; init; }

    /// <summary>
    /// The row the camera's scroll shows at its start over this scene: above a scene shorter than the playfield under a
    /// camera a call moves vertically (#3637), else 0. The row its image starts at is the streamed shape's (#3670).
    /// </summary>
    public int StartScrollRow { get; init; }

    /// <summary>
    /// The highest scroll row a HUD split in the scenes' columns lets a camera stand at without showing its rows
    /// (<see cref="NesScrollSplit.TopScrollRow"/>, #3701), or null without one.
    /// </summary>
    public int? SplitTop { get; init; }

    /// <summary>
    /// The camera Y whose top is the four-screen ring's first row below this scene (<see cref="NesHardwareGeometry.TopY"/>,
    /// #3637): from it down the screen shows the scene once, the blank tile above it. Under a HUD split in the scenes'
    /// columns, the split's top row, or the start above it, where the picture hides the lines above row 0 (#4096).
    /// </summary>
    public int TopY => SplitTop is { } top
        ? Math.Min(top, StartScrollRow) * NesTarget.Capabilities.TileSize.Height
        : NesHardwareGeometry.TopY(PackedWorld.StreamY + PackedWorld.Height);

    /// <summary>Per-scene 16-byte sprite palette ($3F10..$3F1F) uploaded alongside <see cref="BackgroundPalette"/> at commit (#4570).</summary>
    public byte[] SpritePalette { get; init; } = [];

    /// <summary>Even-aligned 1 KiB CHR page loaded into MMC3 R1 ($1800..$1FFF) for this scene's sprite set (#4570).</summary>
    public int SpriteChrPage { get; init; } = 2;

    /// <summary>Full 32-byte PPU palette ($3F00..$3F1F) emitted in this scene's descriptor.</summary>
    public byte[] FullPalette => SpritePalette.Length == 16
        ? [.. BackgroundPalette, .. SpritePalette]
        : throw new InternalCompilerError($"NES scene '{Handle.Name}' is missing its 16-byte sprite palette (length {SpritePalette.Length}).");

    /// <summary>
    /// The background palettes the scene's attributes give the cells each font's run-time prints reach (#3324), which
    /// their glyphs show in over this scene, by font, each font's in the order its prints first reach them; none without
    /// such prints.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<int>> PrintPalettes { get; init; } = new Dictionary<string, IReadOnlyList<int>>();

    /// <summary>The scene's own width in 8x8 columns.</summary>
    public int Width => PackedWorld.Width;

    internal NesCompiledSceneDescriptor Describe(bool includeWorldRows)
    {
        byte[][]? tileRows = null;
        byte[][]? flagRows = null;
        byte[][]? columnAttributeRows = null;
        if (includeWorldRows)
        {
            tileRows = [.. TileRows.Select(row => row.Select(tile => checked((byte)tile)).ToArray())];
            flagRows = FlagRows;
            if (ColumnAttributes is { } attributes)
            {
                columnAttributeRows = attributes.Rows.Select(row => row.BytesByColumnBlock).ToArray();
            }
        }

        return new NesCompiledSceneDescriptor(
            Index,
            Handle.Symbol,
            Handle.Name,
            PackedWorld.Width,
            ChrPageBase,
            PackedWorld.Animations.UsesChrBanks ? PackedWorld.Animations.BankedChrPageBase : ChrPageBase + 3,
            SpriteChrPage,
            RepeatsHorizontally,
            SmallestStillRingX,
            StartColumn,
            StartScrollRow,
            TopY,
            NameTables,
            FullPalette,
            tileRows,
            flagRows,
            columnAttributeRows);
    }
}

/// <summary>An activated scene's scene-local tile animation plan and the collectibles among its animated cells (#1444).</summary>
internal sealed record NesActivatedMapAnimation(byte WorldIndex, NesTiledAnimationPlan Plan, NesAnimatedCollectibles? Collectibles = null);

/// <summary>The scenes a program activates, as the run time reads them, and the answers its camera, collision and activation code are built from.</summary>
internal sealed record NesActivatedMaps
{
    public required IReadOnlyList<NesActivatedMap> Worlds { get; init; }

    public required IReadOnlyList<NesActivatedMapAnimation> Animations { get; init; }

    /// <summary>Whether the scenes' images fill the four-screen nametables, which repeat their rows.</summary>
    public required bool UsesFourScreenNametables { get; init; }

    /// <summary>
    /// Whether the camera scrolls scenes the two nametables cannot hold whole (#2267): each scene is then a WorldPack
    /// of one shape, the widest and tallest scene's, which the packed camera and collision runtimes read in the active
    /// scene's banks, and its nametable image holds only the columns the camera starts on.
    /// </summary>
    public required bool PacksWorlds { get; init; }

    /// <summary>Whether the program shows each activated scene itself once its camera is in place (#1507).</summary>
    public required bool HoldsDisplay { get; init; }

    /// <summary>A call moves the program's camera vertically, over the four-screen ring (#3601).</summary>
    public required bool CameraMovesVertically { get; init; }

    /// <summary>
    /// Whether the camera moves horizontally and may reach negative X over a still ring (either via a free placement or
    /// a centred narrow-scene start), so the active scene's left bound in RAM can be consulted (#3902).
    /// </summary>
    public required bool CameraUsesSignedStillRingX { get; init; }

    /// <summary>
    /// The axes on which the active scene's start is kept in RAM: those the program's scenes give the camera different
    /// starts on, as its description says, the columns' whatever
    /// shows the start (#3602) and the rows' where the scroll shows it (#3637).
    /// </summary>
    public required ScrollAxes KeepsStartOn { get; init; }

    public bool HasAnimations => Animations.Any(world => !world.Plan.IsEmpty);

    /// <summary>
    /// Whether the scenes a program packs differ in width, so that the camera and its boxes count columns round at the
    /// active scene's own width, which runtime RAM keeps (#2267).
    /// </summary>
    public bool VariableWidth => PacksWorlds && Worlds.Any(world => world.Width != Worlds[0].Width);

    /// <summary>
    /// Whether the program mixes scenes that declare horizontal repeat (<c>Scene.RepeatHorizontally</c>) with scenes
    /// that show once: runtime RAM then keeps whether the active scene shows once (#3522, #3902).
    /// </summary>
    public bool ShowsOnceVaries =>
        Worlds.Any(world => !world.RepeatsHorizontally) && Worlds.Any(world => world.RepeatsHorizontally);

    /// <summary>
    /// Whether the scenes fit a 64-column still ring, the camera uses a signed still-ring X, and the scenes have
    /// different horizontal left bounds (<see cref="NesActivatedMap.SmallestStillRingX"/>), so runtime RAM keeps
    /// the active scene's smallest X (#3902).
    /// </summary>
    public bool SmallestStillRingXVaries =>
        CameraUsesSignedStillRingX
        && (!PacksWorlds || PackedWidth <= NesHardwareGeometry.RingColumns)
        && Worlds.Any(world => !world.RepeatsHorizontally)
        && Worlds.Select(world => world.SmallestStillRingX).Distinct().Count() > 1;

    /// <summary>Whether the scenes give the camera different start columns, so runtime RAM keeps the active scene's (#3602).</summary>
    public bool StartVaries => KeepsStartOn.HasFlag(ScrollAxes.Horizontal);

    /// <summary>Whether the scenes give the camera different start rows its scroll shows, so runtime RAM keeps the active scene's (#3637).</summary>
    public bool StartRowVaries => KeepsStartOn.HasFlag(ScrollAxes.Vertical);

    /// <summary>Whether the camera's scroll starts above one of the scenes, shorter than the playfield (<see cref="NesActivatedMap.StartScrollRow"/>).</summary>
    public bool StartsAboveAWorld => Worlds.Any(world => world.StartScrollRow < 0);

    /// <summary>
    /// Whether the scenes a program packs, under a camera a call moves vertically (<see cref="CameraMovesVertically"/>)
    /// that starts above one of them, give it different top Ys (<see cref="NesActivatedMap.TopY"/>): runtime RAM then
    /// keeps the active scene's, which bounds the camera's targets (#3637). A program none of whose scenes is shorter than
    /// the playfield keeps the one top of the shape they stream as, whose rows past a shorter scene are empty.
    /// </summary>
    public bool TopVaries =>
        PacksWorlds && CameraMovesVertically && StartsAboveAWorld && Worlds.Select(world => world.TopY).Distinct().Count() > 1;

    /// <summary>Whether runtime RAM keeps the active scene's shape or horizontal repeat state (#2267, #3602, #3637, #3902).</summary>
    public bool KeepsActiveShape => VariableWidth || ShowsOnceVaries || StartVaries || StartRowVaries || TopVaries || SmallestStillRingXVaries;

    /// <summary>The scenes' common width in 8x8 columns, in a program that packs them.</summary>
    public int PackedWidth => Worlds[0].PackedWorld.PackedWidth;

    /// <summary>The scenes' common height in 8x8 rows, in a program that packs them.</summary>
    public int PackedHeight => Worlds[0].PackedWorld.PackedHeight;

    public bool HasStartupWorld => Worlds.Count == 1;

    /// <summary>Whether any scene switches MMC3 R1 away from boot's default CHR page 2 (#4570).</summary>
    public bool UsesBankedSpriteChr => Worlds.Any(world => world.SpriteChrPage != 2);

    /// <summary>
    /// The scenes under <paramref name="split"/>: where it shares the scenes' columns, each scene's start keeps its rows,
    /// and its top is <paramref name="split"/>'s or that start (<see cref="NesActivatedMap.TopY"/>, #4096).
    /// </summary>
    internal NesActivatedMaps UnderSplit(NesScrollSplit split) =>
        split.TopScrollRow is { } top ? this with { Worlds = [.. Worlds.Select(world => world with { SplitTop = top })] } : this;

    /// <summary>The scenes with the MMC3 R1 CHR page each scene's sprite set shows from, by its symbol (#4570): page 2 for those without one.</summary>
    internal NesActivatedMaps WithSpriteChrPages(IReadOnlyDictionary<string, int> spriteChrPages) =>
        this with
        {
            Worlds = [.. Worlds.Select(world => world with
            {
                SpriteChrPage = spriteChrPages.TryGetValue(world.Handle.Symbol, out var page) ? page : 2,
            })],
        };

}
