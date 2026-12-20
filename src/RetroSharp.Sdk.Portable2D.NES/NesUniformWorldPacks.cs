namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Sdk.Portable2D;

/// <summary>
/// The WorldPacks of worlds a camera scrolls that the nametables cannot hold whole, rebuilt to one shape (#2267): each
/// world is padded to the widest and tallest world's size, right and below with empty cells (tile 0, palette 0, no
/// flags), and every world's tiles and collision shapes are interned in tables they all share. Their headers, tables
/// and chunk directories are then the same bytes, so the packed camera and collision runtimes, linked for the first
/// world, read any of them once the active world's banks are selected; only the chunk data differs.
/// </summary>
internal static class NesUniformWorldPacks
{
    internal static IReadOnlyList<SerializedWorldPack> Build(IReadOnlyList<WorldPack> worlds)
    {
        var first = worlds[0].Descriptor;
        var metatileWidth = first.MetatileWidth;
        var metatileHeight = first.MetatileHeight;
        var metatileCells = metatileWidth * metatileHeight;
        var expansionBytes = metatileCells * 2;
        var sourceWidth = worlds.Max(pack => pack.SourceWidth);
        var sourceHeight = worlds.Max(pack => pack.SourceHeight);

        var expansions = new List<byte[]>();
        var expansionIds = new Dictionary<string, int>(StringComparer.Ordinal);
        // A WorldPack keeps its collision profiles in strict byte order, the empty one first.
        var emptyProfile = new WorldTileFlags[metatileCells];
        var profiles = new List<WorldPackCollisionProfile> { new(emptyProfile) };
        var profileIds = new Dictionary<string, int>(StringComparer.Ordinal) { [ProfileKey(emptyProfile)] = 0 };
        var cells = new List<(int[] Visual, int[] Collision)>(worlds.Count);
        foreach (var original in worlds)
        {
            var visualIds = new int[sourceWidth * sourceHeight];
            var collisionIds = new int[visualIds.Length];
            Array.Fill(visualIds, -1);
            for (var y = 0; y < original.SourceHeight; y++)
            {
                // The camera and its boxes count columns round at the world's own width, so the padding to the right
                // is never read: it stays empty.
                for (var x = 0; x < original.SourceWidth; x++)
                {
                    var hardwareX = x * metatileWidth;
                    var hardwareY = y * metatileHeight;
                    var visual = original.VisualIdAt(hardwareX, hardwareY);
                    var expansion = original.TargetExpansions.Slice(visual * expansionBytes, expansionBytes).ToArray();
                    var profile = original.CollisionProfiles[original.CollisionProfileIdAt(hardwareX, hardwareY)].Flags;
                    var cell = y * sourceWidth + x;
                    visualIds[cell] = Intern(expansions, expansionIds, expansion, Convert.ToHexString(expansion));
                    collisionIds[cell] = Intern(profiles, profileIds, new WorldPackCollisionProfile(profile), ProfileKey(profile));
                }
            }

            cells.Add((visualIds, collisionIds));
        }

        // Padding below: an empty cell, tile 0 with palette 0 and the empty profile.
        if (worlds.Any(pack => pack.SourceWidth < sourceWidth || pack.SourceHeight < sourceHeight))
        {
            var emptyExpansion = new byte[expansionBytes];
            var emptyVisual = Intern(expansions, expansionIds, emptyExpansion, Convert.ToHexString(emptyExpansion));
            foreach (var (visualIds, _) in cells)
            {
                for (var cell = 0; cell < visualIds.Length; cell++)
                {
                    if (visualIds[cell] < 0)
                    {
                        visualIds[cell] = emptyVisual;
                    }
                }
            }
        }

        var profileOrder = profileIds
            .OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => entry.Value)
            .ToArray();
        var orderedProfileIds = new int[profileOrder.Length];
        for (var ordered = 0; ordered < profileOrder.Length; ordered++)
        {
            orderedProfileIds[profileOrder[ordered]] = ordered;
        }

        var orderedProfiles = profileOrder.Select(id => profiles[id]).ToList();
        var targetExpansions = expansions.SelectMany(bytes => bytes).ToArray();
        return cells
            .Select(world => WorldPackSerializer.Build(
                sourceWidth,
                sourceHeight,
                metatileWidth,
                metatileHeight,
                expansions.Count,
                world.Visual.Select(id => checked((ushort)id)).ToArray(),
                orderedProfiles,
                world.Collision.Select(id => checked((ushort)orderedProfileIds[id])).ToArray(),
                targetExpansions,
                first.TargetCellStride,
                WorldPackRawPlanes.All))
            .ToArray();
    }

    private static int Intern<T>(List<T> values, Dictionary<string, int> ids, T value, string key)
    {
        if (ids.TryGetValue(key, out var id))
        {
            return id;
        }

        id = values.Count;
        values.Add(value);
        ids.Add(key, id);
        return id;
    }

    private static string ProfileKey(IEnumerable<WorldTileFlags> flags) =>
        Convert.ToHexString(flags.Select(flag => (byte)flag).ToArray());
}
