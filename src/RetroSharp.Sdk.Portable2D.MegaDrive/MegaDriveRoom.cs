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
    private readonly Size2D plane;
    public SdkCollisionWorld World { get; }
    public int X { get; }
    public int Y { get; }
    public int Rows { get; }
    public int Limit { get; }
    public int FollowLimit => SdkCameraInit.FixedFollowY(Y / 8) ?? Limit;
    public byte[] Flags => map.WorldFlags.Select(flag => (byte)flag).ToArray();
    public IReadOnlyCollection<PaletteContact> Contacts => TiledPaletteContacts.Of(map, cells, backdrop);
    private static string Id(uint gid) => $"$tile{gid}";

    public MegaDriveRoom(WorldAssetDeclaration scene, string path, SdkStaticSetupPlan setup, Sdk2DProgram operations,
        Target2DCapabilities target, int visibleRows, List<PaletteColorSet> sets)
    {
        this.scene = scene;
        plane = target.BackgroundBufferTiles;
        map = LogicalTiledMapImporter.Load(path, setup.WorldTileKinds);
        var g = map.Geometry;
        var name = Path.GetFileName(path);
        if (g.Width > plane.Width || g.Height > plane.Height || g.StreamY != 0)
            throw Diagnostics.Error(scene.Span, DiagnosticCodes.SdkOperationTarget,
                $"Mega Drive needs a room up to {plane.Width}×{plane.Height} cells from row 0. '{name}' is {g.Width}×{g.Height} from row {g.StreamY}.");
        var animation = map.Animations(name);
        if (animation.Definitions.Count != 0)
            throw Diagnostics.Error(scene.Span, DiagnosticCodes.SdkOperationTarget,
                $"Mega Drive needs static tiles. Remove the animations from '{name}'.");
        World = new(scene.Handle.Name, g.Width, g.Height, SdkCollisionWorld.FlagsOf(map.WorldFlags));
        var rules = new SdkCameraInitRules(target.Name, g.Width, g.Height) { CoversWorldWidth = true };
        var init = SdkCameraInit.Setup(operations.CameraProgram, operations.CollisionProgram, () => rules);
        if (init != null) SdkCameraInit.Require(rules, init);
        Rows = init?.Height ?? g.Height;
        var start = setup.Camera.StartOver(new(g.Width, g.Height));
        X = start.Column * 8;
        Y = start.Row * 8;
        Limit = SdkCameraInit.LargestY(Rows, visibleRows);

        var gids = map.ShownGids();
        cells = map.Cells(target.Name, name, gids);
        var weights = map.PlacementWeights(animation);
        foreach (var gid in gids)
            sets.Add(new(Id(gid), PaletteKind.Background, TiledTilesetCells.ColorCounts(cells[gid]), weights.GetValueOrDefault(gid, 1)));
        if (map.BackgroundColor is { } color) backdrop = new(color.R, color.G, color.B);
    }

    public Exception PaletteOverflow(PalettePlanDiagnostic diagnostic)
    {
        var images = cells.Keys.Where(gid => diagnostic.SetId == null || Id(gid) == diagnostic.SetId)
            .Select(gid => LogicalTileset.FindTileset(map.Tilesets, gid).ImageSource).Distinct();
        return Overflow($"Tileset art ({string.Join(", ", images)}) cannot fit. Use four shared palettes of 15 opaque colors, one per tile, or a .md.png tileset.");
    }

    private Exception Overflow(string reason) => Diagnostics.Error(scene.Span, DiagnosticCodes.ResourceLimitExceeded,
        $"Mega Drive scene '{scene.Handle.Name}' ({scene.DeclaredPath}): {reason}");

    public byte[] Pack(PalettePlan palette, List<byte> tiles, byte[] colors)
    {
        if (backdrop is { } color) WriteColor(colors, 0, TargetColorPalette.Rgb333.Identity(color));
        var numbers = new Dictionary<uint, ushort[]>();
        foreach (var (gid, parts) in cells)
        {
            var assignment = palette.AssignmentFor(Id(gid));
            numbers[gid] = parts.Select(Encode).ToArray();

            ushort Encode(int[] cell)
            {
                if (cell.All(pixel => pixel == CanonicalTileGenerator.Transparent)) return 0;
                int tile = tiles.Count / 32 + 1;
                if (tile >= Vdp.PatternCount)
                    throw Overflow($"Tile gid {gid} exceeds the {Vdp.PatternCount - 1} patterns shared with sprites and the HUD. Use fewer tiles or sprite frames.");
                int Pixel(int key) => key == CanonicalTileGenerator.Transparent ? 0 : assignment.EntryFor(PaletteRgb.FromKey(key)).Entry;
                for (int i = 0; i < cell.Length; i += 2)
                    tiles.Add((byte)(Pixel(cell[i]) << 4 | Pixel(cell[i + 1])));
                return (ushort)(tile | assignment.Palettes.Single() << 13);
            }
        }

        // Even a completely empty room needs a display.
        if (tiles.Count == 0) tiles.AddRange(new byte[32]);
        var image = map.Compose(numbers);
        var bytes = new byte[plane.Width * plane.Height * 2];
        for (int row = 0; row < World.Height; row++)
        for (int col = 0; col < World.Width; col++)
        {
            int at = (row - Y / 8) * plane.Width + col - X / 8;
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(at * 2), image[row * World.Width + col]);
        }
        return bytes;
    }

    internal static void WriteColor(byte[] colors, int at, int rgb)
    {
        colors[at] = (byte)((rgb & 7) << 1);
        colors[at + 1] = (byte)(((rgb >> 3) & 7) << 5 | (rgb >> 6) << 1);
    }
}
