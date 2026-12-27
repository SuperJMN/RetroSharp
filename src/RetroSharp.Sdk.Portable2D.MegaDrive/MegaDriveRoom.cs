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
    public const int ChangeCapacity = 16;
    public WorldCollectibles? Items { get; }
    public WorldCollectiblePlan? Collectibles { get; private set; }
    public int ChangeSlots => Items == null ? 0 : ChangeCapacity;
    public List<(WorldCollectibles.Cell Cell, int Original)> Changes { get; } = [];
    private readonly SdkTileChangeProgram changes;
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
    private static string Id(uint gid) => $"$tile{gid}";

    public MegaDriveRoom(WorldAssetDeclaration scene, string path, SdkStaticSetupPlan setup, Sdk2DProgram operations,
        Target2DCapabilities target, int visibleRows, List<PaletteColorSet> sets)
    {
        this.scene = scene;
        var plane = target.BackgroundBufferTiles;
        (map, _, Items) = LogicalTiledMapImporter.Import(path, setup.WorldTileKinds, null, setup.CollectibleCodes, (logical, _) => logical);
        changes = operations.TileChangeProgram;
        var g = map.Geometry;
        var name = Path.GetFileName(path);
        if (g.StreamY != 0)
            throw Diagnostics.Error(scene.Span, DiagnosticCodes.SdkOperationTarget,
                $"Mega Drive streams from row zero. Set retrosharpStreamY to 0 in '{name}'.");
        var animation = map.Animations(name);
        animations = animation.Definitions;
        int parts = g.TileScaleX * g.TileScaleY;
        if (animations.Count != 0 && parts > Vdp.AnimatedPatterns)
            throw Overflow($"An animated tile needs {parts} patterns. Use at most {Vdp.AnimatedPatterns} cells per animated tile.");
        Timing = SdkTileAnimationPlan.Create(target.Name,
            animation.Definitions.Select(tile => tile.Frames.Select(frame => frame.DurationTicks)),
            Enumerable.Repeat(parts, animations.Count), Vdp.AnimatedPatterns);
        if (Timing.Warning(scene.Handle.Name) is { } warning)
            Warning = Diagnostics.ResourceWarning(scene.Handle.Name, DiagnosticCodes.TileAnimationTooShort, warning);
        World = new(scene.Handle.Name, g.Width, g.Height, SdkCollisionWorld.FlagsOf(map.WorldFlags));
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

        var gids = map.DrawnGids(animation, TilemapPlacedTiles.None, name, null);
        cells = map.Cells(target.Name, name, gids);
        group = animation.PaletteGroups(gids);
        var tiles = TiledTilesetCells.ColorSets(group, cells, map.PlacementWeights(animation), Id);
        sets.AddRange(tiles);
        backdrop = map.BackgroundColor is { } color ? new(color.R, color.G, color.B) : PalettePlan.MostUsedBackground(tiles);
    }

    public Exception PaletteOverflow(PalettePlanDiagnostic diagnostic)
    {
        var images = cells.Keys.Where(gid => diagnostic.SetId == null || Id(group[gid]) == diagnostic.SetId)
            .Select(gid => LogicalTileset.FindTileset(map.Tilesets, gid).ImageSource).Distinct();
        return Overflow($"Tileset art ({string.Join(", ", images)}) cannot fit. Use four shared palettes of 15 opaque colors, one per tile, or a .md.png tileset.");
    }

    private Exception Overflow(string reason) => Diagnostics.Error(scene.Span, DiagnosticCodes.ResourceLimitExceeded,
        $"Mega Drive scene '{scene.Handle.Name}' ({scene.DeclaredPath}): {reason}");

    public byte[] Pack(PalettePlan palette, List<byte> tiles, byte[] colors)
    {
        if (backdrop is { } color) WriteColor(colors, 0, TargetColorPalette.Rgb333.Identity(color));
        var numbers = new Dictionary<uint, ushort[]>();
        FirstPattern = tiles.Count / 32 + 1;
        var patterns = new GeneratedBackgroundTiles(FirstPattern, Vdp.PatternCount);
        foreach (var tile in animations)
        {
            // Reserve stable slots even for transparent parts of the first frame.
            numbers[tile.RootGid] = Allocate(tile.Frames[0].Gid, true);
            Frames.Add(tile.Frames.SelectMany(frame => cells[frame.Gid].SelectMany(cell => Encode(frame.Gid, cell))).ToArray());
        }
        foreach (var gid in map.ShownGids())
            if (!numbers.ContainsKey(gid)) numbers[gid] = Allocate(gid, false);

        tiles.AddRange(patterns.Data);
        if (tiles.Count == 0) tiles.AddRange(new byte[32]);
        var image = map.Compose(numbers);
        if (Items != null)
        {
            Collectibles = WorldCollectiblePlan.Create(
                [new(0, Items, (x, y) => image[y * World.Width + x])],
                new("Mega Drive", ChangeCapacity, null), changes.EachOnce());
            var world = Collectibles.Worlds.Single();
            // The plane uses no priority bit. Negative words point back from
            // the map to eight-byte records, at most 255 × 16 × 8 bytes.
            for (int i = 0; i < image.Length; i++)
            {
                if (Items.CellAt(world.Replacements, i % World.Width, i / World.Width) is not { } cell) continue;
                Changes.Add((cell, image[i]));
                image[i] = unchecked((ushort)(-8 * Changes.Count));
            }
        }
        var bytes = new byte[image.Length * 2];
        for (int i = 0; i < image.Length; i++)
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(i * 2), image[i]);
        return bytes;

        ushort[] Allocate(uint gid, bool animated)
        {
            int bank = palette.AssignmentFor(Id(group[gid])).Palettes.SingleOrDefault();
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
            var assignment = palette.AssignmentFor(Id(group[gid]));
            int Pixel(int key) => key == CanonicalTileGenerator.Transparent ? 0 : assignment.EntryFor(PaletteRgb.FromKey(key)).Entry;
            var bytes = new byte[32];
            for (int i = 0; i < cell.Length; i += 2)
                bytes[i / 2] = (byte)(Pixel(cell[i]) << 4 | Pixel(cell[i + 1]));
            return bytes;
        }
    }

    internal static void WriteColor(byte[] colors, int at, int rgb)
    {
        colors[at] = (byte)((rgb & 7) << 1);
        colors[at + 1] = (byte)(((rgb >> 3) & 7) << 5 | (rgb >> 6) << 1);
    }
}
