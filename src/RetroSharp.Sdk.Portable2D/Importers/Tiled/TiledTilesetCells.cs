using RetroSharp.Core;
using RetroSharp.Core.Imaging;
using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.Sdk.Portable2D.Tiled;

// A tileset's image for one target, its .<platform>.png variant when there is one, mirrored as the tileset says, and the
// canonical 8x8 cells of each of its tiles at a map's scale (CanonicalTileGenerator), which every target's importer
// encodes and its palette plan reads (TiledPaletteContacts).
public sealed class TiledTilesetCells
{
    private readonly Dictionary<(uint Gid, int TilesWide, int TilesHigh), IReadOnlyList<int[]>> cells = [];

    public TiledTilesetCells(LogicalTileset logical, string platform)
    {
        Logical = logical;
        if (logical.ImagePath is not null)
        {
            var resolved = PlatformAssetPathResolver.ResolveImage(logical.ImagePath, platform);
            var image = logical.Explain(() => PngImage.Read(resolved.Path));
            Image = logical.MirrorsImageX ? image.MirroredX() : image;
            IsPlatformVariant = resolved.IsPlatformVariant;
        }
    }

    public static PaletteColorSet[] ColorSets(IReadOnlyDictionary<uint, uint> group,
        IReadOnlyDictionary<uint, IReadOnlyList<int[]>> cells, IReadOnlyDictionary<uint, int> placementWeights,
        Func<uint, string> setId) =>
        group.GroupBy(pair => pair.Value, pair => pair.Key)
            .Select(members => members.Count() == 1
                ? new PaletteColorSet(setId(members.Key), PaletteKind.Background, ColorCounts(cells[members.Key]), placementWeights.GetValueOrDefault(members.Key, 1))
                : new PaletteColorSet(
                    setId(members.Key),
                    PaletteKind.Background,
                    members.SelectMany(gid => ColorCounts(cells[gid]).Select(pair => (Color: pair.Key, Count: pair.Value * placementWeights.GetValueOrDefault(gid, 1))))
                        .GroupBy(pair => pair.Color)
                        .ToDictionary(colors => colors.Key, colors => colors.Sum(pair => pair.Count))))
            .ToArray();

    public static Dictionary<PaletteRgb, int> ColorCounts(IReadOnlyList<int[]> cells)
    {
        var counts = new Dictionary<PaletteRgb, int>();
        foreach (var color in cells.SelectMany(cell => cell).Where(color => color != CanonicalTileGenerator.Transparent))
        {
            var rgb = PaletteRgb.FromKey(color);
            counts[rgb] = counts.GetValueOrDefault(rgb) + 1;
        }

        return counts;
    }

    public LogicalTileset Logical { get; }

    /// <summary>The image, or null for a tileset with none.</summary>
    public PngImage? Image { get; }

    /// <summary>Whether the image is the tileset's variant for the platform.</summary>
    public bool IsPlatformVariant { get; }

    /// <summary>The tilesWide x tilesHigh cells of the tileset's tile gid, row by row; a tileset with no image is an error.</summary>
    public IReadOnlyList<int[]> Cells(uint gid, int tilesWide, int tilesHigh, string context)
    {
        var key = (gid, tilesWide, tilesHigh);
        if (!cells.TryGetValue(key, out var built))
        {
            built = Logical.Explain(() => CanonicalTileGenerator.BuildTiles(
                Image ?? throw Logical.Error(Logical.ImageLocation, DiagnosticCodes.ResourceContentInvalid, $"{context} references tileset '{Logical.Name}', but it has no image source."),
                checked((int)gid - Logical.FirstGid),
                Logical.TileCount,
                Logical.Columns,
                Logical.TileWidth,
                Logical.TileHeight,
                tilesWide,
                tilesHigh,
                Logical.Location));
            cells.Add(key, built);
        }

        return built;
    }
}
