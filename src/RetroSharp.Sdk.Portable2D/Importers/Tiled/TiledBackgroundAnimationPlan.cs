namespace RetroSharp.Sdk.Portable2D.Tiled;

using System.Collections.ObjectModel;
using RetroSharp.Core;

public readonly record struct TiledAnimationFramePlan(int LocalTileId, ushort DurationTicks);

public sealed record TiledAnimationDefinitionPlan(
    int Id,
    int TilesetIndex,
    int RootLocalTileId,
    IReadOnlyList<TiledAnimationFramePlan> Frames);

/// <summary>
/// An animated cell: its animation, its source cell and whether its tile is the background layer's, above the scene
/// or under an empty scene cell, rather than the scene's own (#3522).
/// </summary>
public readonly record struct TiledAnimationPlacement(int AnimationId, int SourceX, int SourceY, bool OfBackgroundLayer);

public sealed class TiledBackgroundAnimationPlan
{
    public const int MaximumAnimationCount = 32;
    private const int TicksPerSecond = 60;

    private readonly TiledAnimationDefinitionPlan[] definitions;
    private readonly TiledAnimationPlacement[] placements;
    private readonly ReadOnlyCollection<TiledAnimationDefinitionPlan> readOnlyDefinitions;
    private readonly ReadOnlyCollection<TiledAnimationPlacement> readOnlyPlacements;
    private readonly Dictionary<(int TilesetIndex, int RootLocalTileId), int> definitionIds;

    private TiledBackgroundAnimationPlan(
        TiledAnimationDefinitionPlan[] definitions,
        TiledAnimationPlacement[] placements,
        Dictionary<(int TilesetIndex, int RootLocalTileId), int> definitionIds)
    {
        this.definitions = definitions;
        this.placements = placements;
        this.definitionIds = definitionIds;
        readOnlyDefinitions = Array.AsReadOnly(this.definitions);
        readOnlyPlacements = Array.AsReadOnly(this.placements);
    }

    public IReadOnlyList<TiledAnimationDefinitionPlan> Definitions => readOnlyDefinitions;

    public (uint Root, uint[] Frames)[] Gids(LogicalTiledMap map) =>
        Definitions.Select(definition =>
        {
            uint Gid(int local) => checked((uint)(map.Tilesets[definition.TilesetIndex].FirstGid + local));
            return (Gid(definition.RootLocalTileId), definition.Frames.Select(frame => Gid(frame.LocalTileId)).ToArray());
        }).ToArray();

    // A placement keeps one palette across frames. Animations sharing a frame join the same group.
    public static Dictionary<uint, uint> PaletteGroups(IEnumerable<uint> gids, IReadOnlyList<(uint Root, uint[] Frames)> animations)
    {
        var group = gids.ToDictionary(gid => gid);
        foreach (var (_, frames) in animations)
        {
            var joined = frames.Where(group.ContainsKey).Select(frame => group[frame]).ToHashSet();
            if (joined.Count < 2) continue;
            var into = joined.Min();
            foreach (var gid in group.Keys.Where(gid => joined.Contains(group[gid])).ToArray())
                group[gid] = into;
        }
        return group;
    }

    public IReadOnlyList<TiledAnimationPlacement> Placements => readOnlyPlacements;

    /// <summary>
    /// The animations of the tiles <paramref name="logical"/>'s cells show and of the animated tiles among
    /// <paramref name="drawnGids"/>, which the program draws in cells at run time, so that they animate as a placed
    /// tile does; a drawn tile no cell shows has no placement (#3332).
    /// </summary>
    public static TiledBackgroundAnimationPlan Create(LogicalTiledMap logical, IEnumerable<uint>? drawnGids = null)
    {
        ArgumentNullException.ThrowIfNull(logical);

        var used = new HashSet<(int TilesetIndex, int RootLocalTileId)>();
        foreach (var gid in drawnGids ?? [])
        {
            var tileset = LogicalTileset.FindTileset(logical.Tilesets, gid);
            var rootLocalTileId = checked((int)gid - tileset.FirstGid);
            if (tileset.AnimationForTile(rootLocalTileId) is not null)
            {
                used.Add((TilesetIndex(logical.Tilesets, tileset), rootLocalTileId));
            }
        }

        var pendingPlacements = new List<((int TilesetIndex, int RootLocalTileId) Key, int X, int Y, bool OfBackgroundLayer)>();
        var geometry = logical.Geometry;
        var firstVisualSourceY = FirstVisualSourceY(logical);
        var lastVisualSourceY = checked(geometry.WorldY + geometry.WorldHeight);
        for (var sourceY = firstVisualSourceY; sourceY < lastVisualSourceY; sourceY++)
        {
            for (var sourceX = 0; sourceX < geometry.SourceWidth; sourceX++)
            {
                var sourceIndex = sourceY * geometry.SourceWidth + sourceX;
                var worldGid = sourceY < geometry.WorldY ? 0 : LogicalTileset.CleanTiledGid(logical.WorldGids[sourceIndex]);
                var ofBackgroundLayer = worldGid == 0;
                var effectiveGid = ofBackgroundLayer
                    ? LogicalTileset.CleanTiledGid(logical.BackgroundGids?[sourceIndex] ?? 0)
                    : worldGid;

                if (effectiveGid == 0)
                {
                    continue;
                }

                var tileset = LogicalTileset.FindTileset(logical.Tilesets, effectiveGid);
                var tilesetIndex = TilesetIndex(logical.Tilesets, tileset);
                var rootLocalTileId = checked((int)effectiveGid - tileset.FirstGid);
                if (tileset.AnimationForTile(rootLocalTileId) is null)
                {
                    continue;
                }

                var key = (tilesetIndex, rootLocalTileId);
                used.Add(key);
                pendingPlacements.Add((key, sourceX, checked(sourceY - geometry.WorldY), ofBackgroundLayer));
            }
        }

        var ordered = used.OrderBy(item => item.TilesetIndex).ThenBy(item => item.RootLocalTileId).ToArray();
        if (ordered.Length > MaximumAnimationCount)
        {
            throw Diagnostics.Error(
                logical.WorldLayerAt,
                DiagnosticCodes.ResourceLimitExceeded,
                $"Tiled scene uses {ordered.Length} animated tile roots, exceeding the v1 limit of {MaximumAnimationCount}.");
        }

        var definitionIds = ordered
            .Select((key, id) => (key, id))
            .ToDictionary(item => item.key, item => item.id);
        var definitions = ordered.Select(key =>
        {
            var source = logical.Tilesets[key.TilesetIndex].TileAnimations[key.RootLocalTileId];
            return new TiledAnimationDefinitionPlan(
                definitionIds[key],
                key.TilesetIndex,
                key.RootLocalTileId,
                source.Frames.Select(frame => new TiledAnimationFramePlan(
                    frame.LocalTileId,
                    QuantizeDuration(frame.DurationMilliseconds, logical.Tilesets[key.TilesetIndex]))).ToArray());
        }).ToArray();
        var placements = pendingPlacements
            .Select(placement => new TiledAnimationPlacement(
                definitionIds[placement.Key],
                placement.X,
                placement.Y,
                placement.OfBackgroundLayer))
            .OrderBy(placement => placement.AnimationId)
            .ThenBy(placement => placement.SourceY)
            .ThenBy(placement => placement.SourceX)
            .ToArray();

        return new TiledBackgroundAnimationPlan(definitions, placements, definitionIds);
    }

    public int? AnimationIdFor(TiledVisualMetatile metatile)
    {
        ArgumentNullException.ThrowIfNull(metatile);
        var effective = metatile.World.IsEmpty ? metatile.Background : metatile.World;
        if (effective.IsEmpty)
        {
            return null;
        }

        return definitionIds.TryGetValue((effective.TilesetIndex, effective.LocalTileId), out var id)
            ? id
            : null;
    }

    public uint InitialVisualGid(LogicalTiledMap logical, uint gid)
    {
        var cleanGid = LogicalTileset.CleanTiledGid(gid);
        if (AnimationIdOf(logical, gid) is not { } animationId)
        {
            return cleanGid;
        }

        var tileset = LogicalTileset.FindTileset(logical.Tilesets, cleanGid);
        var firstFrame = definitions[animationId].Frames[0];
        return checked((uint)(tileset.FirstGid + firstFrame.LocalTileId));
    }

    /// <summary>The animation of the tile <paramref name="gid"/> of <paramref name="logical"/>, or null when it has none.</summary>
    public int? AnimationIdOf(LogicalTiledMap logical, uint gid)
    {
        ArgumentNullException.ThrowIfNull(logical);
        var cleanGid = LogicalTileset.CleanTiledGid(gid);
        if (cleanGid == 0)
        {
            return null;
        }

        var tileset = LogicalTileset.FindTileset(logical.Tilesets, cleanGid);
        return definitionIds.TryGetValue((TilesetIndex(logical.Tilesets, tileset), checked((int)cleanGid - tileset.FirstGid)), out var animationId)
            ? animationId
            : null;
    }

    private static int FirstVisualSourceY(LogicalTiledMap logical)
    {
        var geometry = logical.Geometry;
        if (logical.BackgroundGids is null || geometry.StreamY <= 0)
        {
            return geometry.WorldY;
        }

        var firstBackgroundHardwareY = Math.Max(0, geometry.BackgroundOffsetY);
        var firstBackgroundSourceY = firstBackgroundHardwareY / geometry.TileScaleY;
        return Math.Min(geometry.WorldY, firstBackgroundSourceY);
    }

    private static int TilesetIndex(IReadOnlyList<LogicalTileset> tilesets, LogicalTileset selected)
    {
        for (var index = 0; index < tilesets.Count; index++)
        {
            if (ReferenceEquals(tilesets[index], selected))
            {
                return index;
            }
        }

        throw new InternalCompilerError("Animated Tiled tile resolved to a tileset outside importer order.");
    }

    private static ushort QuantizeDuration(int milliseconds, LogicalTileset tileset)
    {
        var ticks = Math.Max(1L, (checked((long)milliseconds * TicksPerSecond) + 500) / 1000);
        if (ticks > ushort.MaxValue)
        {
            throw tileset.Error(
                tileset.Location,
                DiagnosticCodes.ResourceLimitExceeded,
                $"Tiled animation frame duration {milliseconds} ms exceeds the v1 limit of {ushort.MaxValue} ticks at 60 Hz.");
        }

        return checked((ushort)ticks);
    }
}
