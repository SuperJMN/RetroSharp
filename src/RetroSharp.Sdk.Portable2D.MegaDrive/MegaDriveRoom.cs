namespace RetroSharp.Sdk.Portable2D.MegaDrive;

using System.Buffers.Binary;
using RetroSharp.Core;
using RetroSharp.Core.Imaging;
using RetroSharp.MegaDrive;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D.Tiled;

internal sealed class MegaDriveRoom
{
    private readonly WorldAssetDeclaration scene;
    private readonly LogicalTiledMap map;
    private readonly Dictionary<uint, IReadOnlyList<int[]>> cells;
    private readonly PaletteRgb? backdrop;
    private readonly Dictionary<uint, uint> group;
    private readonly IReadOnlyList<TiledAnimationDefinitionPlan> animations;
    private readonly LayerPlan? layers;
    public const int ChangeCapacity = 16;
    public WorldTileChanges? Edits { get; }
    public WorldTileChangeSource? Source { get; private set; }
    private readonly IReadOnlyList<WorldSetTileName> names;
    public WorldCollectibles? Items { get; }
    public int Id { get; }
    public string Symbol => scene.Handle.Symbol;
    public string Label(string name) => $"${name}.{Id}";
    public IReadOnlyList<PaletteColorSet> Sets { get; }
    public byte[] Patterns { get; private set; } = [];
    public byte[] Colors { get; private set; } = [];
    public MegaDrivePicture Front { get; }
    /// <summary>The layers plane B shows at a speed of their own, or null.</summary>
    public MegaDrivePicture? Back { get; }
    public LayerGroup? BackLayers { get; }
    /// <summary>The groups that move across plane A at a speed of their own, each on its rows.</summary>
    public IReadOnlyList<LayerGroup> Bands { get; }
    private ushort[] image = [];
    public int TileAt(int x, int y) => image[y * World.Width + x];
    public List<(WorldCollectibles.Cell Cell, int Original)> Changes { get; } = [];
    public bool Resident { get; }
    public SdkCameraStreamPlan Stream { get; }
    public SdkCameraStepPlan Step { get; }
    public SdkTileAnimationPlan Timing { get; }
    public List<byte[]> Frames { get; } = [];
    public int FirstPattern { get; private set; }
    public Diagnostic? Warning { get; }
    public SdkCollisionWorld World { get; }
    public int X { get; }
    public int Y { get; }
    public int Rows { get; }
    public int FollowLimit => SdkCameraInit.FixedFollowY(Y / 8) ?? Stream.LargestY(Rows);
    public byte[] Flags => map.WorldFlags.Select(flag => (byte)flag).ToArray();
    public IReadOnlyCollection<PaletteContact> Contacts => TiledPaletteContacts.Of(map, cells, backdrop);
    private static string TileId(uint gid) => $"$tile{gid}";

    public MegaDriveRoom(WorldAssetDeclaration scene, int id, string path, SdkStaticSetupPlan setup, Sdk2DProgram operations,
        Target2DCapabilities target, int visibleRows, LayerPlan? layers)
    {
        this.scene = scene;
        this.layers = layers;
        var plane = target.BackgroundBufferTiles;
        names = setup.WorldSetTileNames;
        (map, Edits, Items) = LogicalTiledMapImporter.Import(path, setup.WorldTileKinds, names, setup.CollectCalls, (logical, _) => logical);
        Id = id;
        var g = map.Geometry;
        var name = Path.GetFileName(path);
        if (g.StreamY != 0)
            throw Diagnostics.Error(scene.Span, DiagnosticCodes.SdkOperationTarget,
                $"Mega Drive streams from row zero. Set retrosharpStreamY to 0 in '{name}'.");
        var animation = map.Animations(name, names, GidsApart);
        animations = animation.Definitions;
        int parts = g.TileScaleX * g.TileScaleY;
        if (animations.Count != 0 && parts > Vdp.AnimatedPatterns)
            throw Overflow($"An animated tile needs {parts} patterns. Use at most {Vdp.AnimatedPatterns} cells per animated tile.");
        Timing = SdkTileAnimationPlan.Create(target.Name,
            animation.Definitions.Select(tile => tile.Frames.Select(frame => frame.DurationTicks)),
            Enumerable.Repeat(parts, animations.Count), Vdp.AnimatedPatterns);
        if (Timing.Warning(scene.Handle.Name) is { } warning)
            Warning = Diagnostics.ResourceWarning(scene.Handle.Name, DiagnosticCodes.TileAnimationTooShort, warning);
        World = SdkCollisionWorld.Of(scene.Handle.Name, g.Width, g.Height, SdkCollisionWorld.FlagsOf(map.WorldFlags), Edits);
        BackLayers = layers?.Groups.SingleOrDefault(layer => layer.Show == LayerShow.Plane);
        Bands = [.. layers?.Bands ?? []];
        Front = new(Label("room"), g.Width, g.Height);
        Back = BackLayers == null ? null : new(Label("back"), g.Width, g.MapHeight);
        var rules = new SdkCameraInitRules(target.Name, g.Width, g.Height) { CoversWorldWidth = true };
        var init = SdkCameraInit.Setup(operations.CameraProgram, operations.CollisionProgram, () => rules);
        if (init != null) SdkCameraInit.Require(rules, init);
        Rows = init?.Height ?? g.Height;
        var start = setup.Camera.StartOver(new(g.Width, g.Height));
        X = start.Column * 8;
        Y = start.Row * 8;
        Stream = SdkCameraStreamPlan.Create(g.Width, g.Height, Math.Min(Rows, plane.Height), target.ScreenTiles,
            plane, bufferStreamsRows: true, playfieldRows: visibleRows, cameraLeavesWorld: true);
        Resident = !Stream.CanStreamColumns && !Stream.CanStreamRows
            && !setup.Camera.MovesFreely(ScrollAxes.Horizontal) && !setup.Camera.MovesFreely(ScrollAxes.Vertical);
        Step = SdkCameraStepPlan.Create(Stream, 0, setup.Camera, new()
        {
            HorizontalEdgesPerFrame = 1, VerticalEdgesPerFrame = 1,
            ColumnAndRowWaitTogether = true, CommitsColumnAndRowTogether = true
        });

        var gids = map.DrawnGids(animation, TilemapPlacedTiles.None, name, names).Union(GidsApart).ToArray();
        cells = map.Cells(target.Name, name, gids);
        group = animation.PaletteGroups(gids);
        var tiles = TiledTilesetCells.ColorSets(group, cells, map.PlacementWeights(animation), TileId);
        Sets = [.. tiles];
        backdrop = map.BackgroundColor is { } color ? new(color.R, color.G, color.B) : PalettePlan.MostUsedBackground(tiles);
    }

    // Layers shown apart can show tiles that lie outside the scene's slice, or under it where the map is at rest.
    private IReadOnlyList<uint> GidsApart => layers?.GidsApart ?? [];

    public Exception PaletteOverflow(PalettePlanDiagnostic diagnostic)
    {
        var images = cells.Keys.Where(gid => diagnostic.SetId == null || TileId(group[gid]) == diagnostic.SetId)
            .Select(gid => LogicalTileset.FindTileset(map.Tilesets, gid).ImageSource).Distinct();
        return Overflow($"Tileset art ({string.Join(", ", images)}) cannot fit. Use four shared palettes of 15 opaque colors, one per tile, or a .md.png tileset.");
    }

    private Exception Overflow(string reason) => Diagnostics.Error(scene.Span, DiagnosticCodes.ResourceLimitExceeded,
        $"Mega Drive scene '{scene.Handle.Name}' ({scene.DeclaredPath}): {reason}");

    public void Pack(PalettePlan palette, int firstPattern, byte[] colors)
    {
        Colors = colors;
        if (backdrop is { } color)
        {
            var shade = Sets.Where(set => set.Colors.ContainsKey(color))
                .GroupBy(set =>
                {
                    var entry = palette.AssignmentFor(set.Id).EntryFor(color);
                    return palette.Palettes[entry.Palette].HardwareColors[entry.Entry];
                })
                .MaxBy(group => group.Sum(set => (long)set.Weight * set.Colors[color]))?.Key;
            WriteColor(colors, 0, shade?.Id ?? TargetColorPalette.Rgb333.Identity(color));
        }
        var numbers = new Dictionary<uint, ushort[]>();
        Frames.Clear();
        FirstPattern = firstPattern;
        var patterns = new GeneratedBackgroundTiles(FirstPattern, Vdp.PatternCount);
        foreach (var tile in animations)
        {
            // Reserve stable slots even for transparent parts of the first frame.
            numbers[tile.RootGid] = Allocate(tile.Frames[0].Gid, true);
            Frames.Add(tile.Frames.SelectMany(frame => cells[frame.Gid].SelectMany(cell => Encode(frame.Gid, cell))).ToArray());
        }
        foreach (var gid in map.ShownGids().Union(GidsApart))
            if (!numbers.ContainsKey(gid)) numbers[gid] = Allocate(gid, false);

        if (Edits != null)
        {
            var pictures = WorldTileChanges.Pictures(map, Path.GetFileName(scene.DeclaredPath), names,
                "Mega Drive pattern memory", gid => (numbers.TryGetValue(gid, out var drawn) ? drawn : Allocate(gid, false))
                    .Select(word => (int)word).ToArray());
            Source = new(Id, Edits, pictures) { WordCells = true };
        }
        Patterns = [.. patterns.Data];
        image = layers?.ScenePicture(numbers) ?? map.Compose(numbers);
        if (Back != null) Back.Cells = Words(layers!.Picture(BackLayers!, numbers));

        ushort[] Allocate(uint gid, bool animated)
        {
            int bank = palette.AssignmentFor(TileId(group[gid])).Palettes.SingleOrDefault();
            return cells[gid].Select(cell =>
            {
                var pattern = Encode(gid, cell);
                if ((animated ? patterns.Reserve(pattern) : patterns.TileFor(pattern)) is not { } tile)
                    throw Overflow($"Tile gid {gid} exceeds the {Vdp.PatternCount - 1} patterns shared with sprites and the HUD. Use fewer tiles or sprite frames.");
                return tile == 0 ? (ushort)0 : (ushort)(tile | bank << 13);
            }).ToArray();
        }

        byte[] Encode(uint gid, int[] cell)
        {
            var assignment = palette.AssignmentFor(TileId(group[gid]));
            int Pixel(int key) => key == CanonicalTileGenerator.Transparent ? 0 : assignment.EntryFor(PaletteRgb.FromKey(key)).Entry;
            var bytes = new byte[32];
            for (int i = 0; i < cell.Length; i += 2)
                bytes[i / 2] = (byte)(Pixel(cell[i]) << 4 | Pixel(cell[i + 1]));
            return bytes;
        }
    }

    public void EncodeMap(WorldCollectiblePlan collectibles)
    {
        if (Items != null)
        {
            var world = collectibles.Worlds.Single(item => item.Id == Id);
            // The plane uses no priority bit. Negative words point back from
            // the map to eight-byte records, at most 255 × 16 × 8 bytes.
            for (int i = 0; i < image.Length; i++)
            {
                if (Items.CellAt(world.Replacements, i % World.Width, i / World.Width) is not { } cell) continue;
                Changes.Add((cell, image[i]));
                image[i] = unchecked((ushort)(-8 * Changes.Count));
            }
        }
        Front.Cells = Words(image);
    }

    private static byte[] Words(ushort[] cells)
    {
        var bytes = new byte[cells.Length * 2];
        for (int i = 0; i < cells.Length; i++)
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(i * 2), cells[i]);
        return bytes;
    }

    internal static void WriteColor(byte[] colors, int at, int rgb)
    {
        colors[at] = (byte)((rgb & 7) << 1);
        colors[at + 1] = (byte)(((rgb >> 3) & 7) << 5 | (rgb >> 6) << 1);
    }
}

/// <summary>What a plane shows of a room: its size in cells, and the words of its map in the cartridge under a label.</summary>
internal sealed record MegaDrivePicture(string Label, int Width, int Height)
{
    public byte[] Cells { get; set; } = [];
}
