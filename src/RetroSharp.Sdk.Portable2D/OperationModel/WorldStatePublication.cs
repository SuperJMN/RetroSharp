namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Sdk.Plugin;

/// <summary>
/// The world state a target's lowering of Portable2D keeps in RAM, as a tool reads it
/// (<see cref="SdkPluginLinkedOutput.LibraryStorage"/>): the active scene (#4308), the change list
/// (<see cref="WorldTileChanges.Published"/>, #4280) and the collectible bits (<see cref="WorldCollectibles.Published"/>,
/// #4308). Each target passes where its runtime keeps them and its scenes; the shapes are Portable2D's.
/// </summary>
public static class WorldStatePublication
{
    /// <summary>The name under which a program that activates scenes publishes its active scene.</summary>
    public const string ActiveSceneName = "Scene.Activate";

    /// <summary>
    /// What a program publishes over <paramref name="scenes"/>, each its id, its <c>SceneAsset</c>'s name (null for the only
    /// scene of a program that activates none) and its collectibles: under <see cref="ActiveSceneName"/>, in a program
    /// that activates scenes, the byte at <paramref name="activeScene"/> that holds the active scene's id, whose enum
    /// members name each scene by its id; the change list of the tiles <paramref name="setTileNames"/> name, at
    /// <paramref name="tileChanges"/>; and the collectible bits at <paramref name="collectibleBits"/>. Each is the active
    /// scene's, and each is left out for a program that keeps none of it.
    /// </summary>
    public static IReadOnlyDictionary<string, SdkPluginLinkedStorage> Published(
        SdkPluginMemoryRegion region,
        ushort? activeScene,
        IReadOnlyList<(int Id, string? Name, WorldCollectibles? Collectibles)> scenes,
        ushort? tileChanges,
        IReadOnlyList<WorldSetTileName> setTileNames,
        ushort? collectibleBits)
    {
        var published = new Dictionary<string, SdkPluginLinkedStorage>(StringComparer.Ordinal);
        if (activeScene is { } address)
        {
            // A program that activates scenes names each of them by its SceneAsset.
            published[ActiveSceneName] = new SdkPluginLinkedStorage(
                SdkPluginLinkedStorageKind.Scalar,
                "SceneId",
                region,
                address,
                1,
                wireType: "u8",
                enumMembers: [.. scenes.OrderBy(scene => scene.Id).Select(scene => new SdkPluginLinkedEnumMember(scene.Id, scene.Name!))]);
        }

        foreach (var (name, storage) in WorldTileChanges.Published(region, tileChanges, setTileNames).Concat(WorldCollectibles.Published(region, collectibleBits, scenes)))
        {
            published.Add(name, storage);
        }

        return published;
    }
}
