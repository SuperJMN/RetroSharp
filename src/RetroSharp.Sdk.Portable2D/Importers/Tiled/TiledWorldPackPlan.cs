namespace RetroSharp.Sdk.Portable2D.Tiled;

using System.Collections.ObjectModel;
using RetroSharp.Core;

public readonly record struct TiledVisualTileReference(int TilesetIndex, int LocalTileId, uint CleanGid)
{
    public static TiledVisualTileReference Empty { get; } = new(-1, -1, 0);

    public bool IsEmpty => CleanGid == 0;
}

// What a source cell of the world slice shows: the tile of each layer the map draws, from the back to the front. Two
// cells with the same tiles are one metatile.
public sealed class TiledVisualMetatile(IReadOnlyList<TiledVisualTileReference> tiles) : IEquatable<TiledVisualMetatile>
{
    public IReadOnlyList<TiledVisualTileReference> Tiles { get; } = tiles;

    // The tile of the front layer that has one, or Empty.
    public TiledVisualTileReference Front => Tiles.LastOrDefault(tile => !tile.IsEmpty, TiledVisualTileReference.Empty);

    public bool Equals(TiledVisualMetatile? other) => other is not null && Tiles.SequenceEqual(other.Tiles);

    public override bool Equals(object? obj) => Equals(obj as TiledVisualMetatile);

    public override int GetHashCode() => Tiles.Aggregate(0, HashCode.Combine);
}

public sealed class TiledWorldPackPlan
{
    private readonly TiledVisualMetatile[] visualMetatiles;
    private readonly ushort[] visualIds;
    private readonly WorldPackCollisionProfile[] collisionProfiles;
    private readonly ushort[] collisionProfileIds;
    private readonly ReadOnlyCollection<TiledVisualMetatile> readOnlyVisualMetatiles;
    private readonly ReadOnlyCollection<ushort> readOnlyVisualIds;
    private readonly ReadOnlyCollection<WorldPackCollisionProfile> readOnlyCollisionProfiles;
    private readonly ReadOnlyCollection<ushort> readOnlyCollisionProfileIds;

    private TiledWorldPackPlan(
        int sourceWidth,
        int sourceHeight,
        int metatileWidth,
        int metatileHeight,
        TiledVisualMetatile[] visualMetatiles,
        ushort[] visualIds,
        WorldPackCollisionProfile[] collisionProfiles,
        ushort[] collisionProfileIds)
    {
        SourceWidth = sourceWidth;
        SourceHeight = sourceHeight;
        MetatileWidth = metatileWidth;
        MetatileHeight = metatileHeight;
        this.visualMetatiles = visualMetatiles;
        this.visualIds = visualIds;
        this.collisionProfiles = collisionProfiles;
        this.collisionProfileIds = collisionProfileIds;
        readOnlyVisualMetatiles = Array.AsReadOnly(this.visualMetatiles);
        readOnlyVisualIds = Array.AsReadOnly(this.visualIds);
        readOnlyCollisionProfiles = Array.AsReadOnly(this.collisionProfiles);
        readOnlyCollisionProfileIds = Array.AsReadOnly(this.collisionProfileIds);
    }

    public int SourceWidth { get; }

    public int SourceHeight { get; }

    public int MetatileWidth { get; }

    public int MetatileHeight { get; }

    public int HardwareWidth => checked(SourceWidth * MetatileWidth);

    public int HardwareHeight => checked(SourceHeight * MetatileHeight);

    public IReadOnlyList<TiledVisualMetatile> VisualMetatiles => readOnlyVisualMetatiles;

    public IReadOnlyList<ushort> VisualIds => readOnlyVisualIds;

    public IReadOnlyList<WorldPackCollisionProfile> CollisionProfiles => readOnlyCollisionProfiles;

    public IReadOnlyList<ushort> CollisionProfileIds => readOnlyCollisionProfileIds;

    public static TiledWorldPackPlan Create(LogicalTiledMap logical)
    {
        ArgumentNullException.ThrowIfNull(logical);

        var geometry = logical.Geometry;
        var sourceWidth = geometry.SourceWidth;
        var sourceHeight = geometry.WorldHeight;
        var sourceCellCount = checked(sourceWidth * sourceHeight);
        var visualCells = new TiledVisualMetatile[sourceCellCount];
        var profileCells = new WorldTileFlags[sourceCellCount][];

        for (var localY = 0; localY < sourceHeight; localY++)
        {
            var sourceY = checked(geometry.WorldY + localY);
            for (var sourceX = 0; sourceX < sourceWidth; sourceX++)
            {
                var packIndex = checked(localY * sourceWidth + sourceX);
                visualCells[packIndex] = new TiledVisualMetatile(
                    [.. logical.VisibleLayers.Select(layer => ResolveReference(logical, logical.GidAt(layer, sourceX, sourceY)))]);

                var flags = new WorldTileFlags[checked(geometry.TileScaleX * geometry.TileScaleY)];
                for (var subcellY = 0; subcellY < geometry.TileScaleY; subcellY++)
                {
                    for (var subcellX = 0; subcellX < geometry.TileScaleX; subcellX++)
                    {
                        var hardwareX = checked(sourceX * geometry.TileScaleX + subcellX);
                        var hardwareY = checked(localY * geometry.TileScaleY + subcellY);
                        flags[subcellY * geometry.TileScaleX + subcellX] =
                            logical.WorldFlags[hardwareY * geometry.Width + hardwareX];
                    }
                }

                profileCells[packIndex] = flags;
            }
        }

        var visualMetatiles = visualCells
            .Distinct()
            .Order(TiledVisualMetatileComparer.Instance)
            .ToArray();
        if (visualMetatiles.Length > ushort.MaxValue)
        {
            throw Diagnostics.Error(logical.WorldLayerAt, DiagnosticCodes.ResourceLimitExceeded, $"Tiled WorldPack has {visualMetatiles.Length} visual metatiles, exceeding the v1 limit of {ushort.MaxValue}.");
        }

        var visualIdsByMetatile = visualMetatiles
            .Select((metatile, id) => (metatile, id: checked((ushort)id)))
            .ToDictionary(item => item.metatile, item => item.id);
        var visualIds = visualCells.Select(metatile => visualIdsByMetatile[metatile]).ToArray();

        var emptyProfile = new WorldTileFlags[checked(geometry.TileScaleX * geometry.TileScaleY)];
        var profileBytes = profileCells
            .Append(emptyProfile)
            .GroupBy(ProfileKey, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var orderedProfileKeys = profileBytes.Keys.Order(StringComparer.Ordinal).ToArray();
        if (orderedProfileKeys.Length > ushort.MaxValue)
        {
            throw Diagnostics.Error(logical.WorldLayerAt, DiagnosticCodes.ResourceLimitExceeded, $"Tiled WorldPack has {orderedProfileKeys.Length} collision profiles, exceeding the v1 limit of {ushort.MaxValue}.");
        }

        var profileIdsByKey = orderedProfileKeys
            .Select((key, id) => (key, id: checked((ushort)id)))
            .ToDictionary(item => item.key, item => item.id, StringComparer.Ordinal);
        var collisionProfiles = orderedProfileKeys
            .Select(key => new WorldPackCollisionProfile(profileBytes[key]))
            .ToArray();
        var collisionProfileIds = profileCells.Select(flags => profileIdsByKey[ProfileKey(flags)]).ToArray();

        return new TiledWorldPackPlan(
            sourceWidth,
            sourceHeight,
            geometry.TileScaleX,
            geometry.TileScaleY,
            visualMetatiles,
            visualIds,
            collisionProfiles,
            collisionProfileIds);
    }

    public SerializedWorldPack Build(ReadOnlyMemory<byte> targetExpansions, int targetCellStride) =>
        WorldPackSerializer.Build(this, targetExpansions, targetCellStride);

    public SerializedWorldPack Build(
        ReadOnlyMemory<byte> targetExpansions,
        int targetCellStride,
        WorldPackRawPlanes rawPlanes) =>
        WorldPackSerializer.Build(this, targetExpansions, targetCellStride, rawPlanes);

    // For each visual metatile, finds one source cell that carries that visual
    // identity. Targets expand a visual metatile's hardware tiles from that single
    // representative source cell rather than re-deriving them for every occurrence.
    public int[] FindVisualRepresentatives()
    {
        var representatives = Enumerable.Repeat(-1, visualMetatiles.Length).ToArray();
        for (var sourceIndex = 0; sourceIndex < visualIds.Length; sourceIndex++)
        {
            var visualId = visualIds[sourceIndex];
            if (representatives[visualId] < 0)
            {
                representatives[visualId] = sourceIndex;
            }
        }

        if (representatives.Any(index => index < 0))
        {
            throw new InternalCompilerError("Tiled WorldPack visual identity has no source-cell representative.");
        }

        return representatives;
    }

    private static TiledVisualTileReference ResolveReference(LogicalTiledMap logical, uint cleanGid)
    {
        if (cleanGid == 0)
        {
            return TiledVisualTileReference.Empty;
        }

        var tileset = LogicalTileset.FindTileset(logical.Tilesets, cleanGid);
        var tilesetIndex = -1;
        for (var index = 0; index < logical.Tilesets.Count; index++)
        {
            if (ReferenceEquals(logical.Tilesets[index], tileset))
            {
                tilesetIndex = index;
                break;
            }
        }

        if (tilesetIndex < 0)
        {
            throw new InternalCompilerError($"Tile gid {cleanGid} resolved to a tileset outside importer order.");
        }

        return new TiledVisualTileReference(
            tilesetIndex,
            checked((int)cleanGid - tileset.FirstGid),
            cleanGid);
    }

    private static string ProfileKey(IEnumerable<WorldTileFlags> flags) =>
        Convert.ToHexString(flags.Select(flag => (byte)flag).ToArray());

    private sealed class TiledVisualMetatileComparer : IComparer<TiledVisualMetatile>
    {
        public static TiledVisualMetatileComparer Instance { get; } = new();

        public int Compare(TiledVisualMetatile? left, TiledVisualMetatile? right)
        {
            if (ReferenceEquals(left, right))
            {
                return 0;
            }

            if (left is null)
            {
                return -1;
            }

            if (right is null)
            {
                return 1;
            }

            // Layer by layer from the back, as every cell of a map has the same layers.
            return left.Tiles.Zip(right.Tiles, CompareReference).FirstOrDefault(order => order != 0);
        }

        private static int CompareReference(TiledVisualTileReference left, TiledVisualTileReference right)
        {
            var tileset = left.TilesetIndex.CompareTo(right.TilesetIndex);
            return tileset != 0 ? tileset : left.LocalTileId.CompareTo(right.LocalTileId);
        }
    }
}
