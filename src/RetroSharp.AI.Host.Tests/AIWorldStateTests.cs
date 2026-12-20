namespace RetroSharp.AI.Host.Tests;

using Xunit;

/// <summary>
/// The world as it is now (#4280): the host lays the tiles the game's Scene.SetTile changed, read from the change list the
/// manifest describes, over the active scene's map, and leaves every other scene, and the map's other cells, as designed.
/// </summary>
public sealed class AIWorldStateTests : IDisposable
{
    private readonly string assetsDir = TestFixtures.CreateTempEmberAssetsDir();

    public void Dispose() => Directory.Delete(assetsDir, recursive: true);

    [Fact]
    public async Task The_active_scene_shows_the_tiles_the_game_changed_and_the_rest_as_designed()
    {
        var ram = TestFixtures.CreateInitializedRam();
        // A house at column 12 of row 10, over grass, and a change of a tile number the manifest names no tile for.
        ram.WriteBytes(TestFixtures.TileChangesAddress, [2, 12, 10, 0, 3, 3, 7]);
        await using var runtime = new AIHostRuntime(TestFixtures.LoadEmberManifest(includeWorld: true), ram, new EpisodicMemoryStore(), assetsDir);

        var designed = Assert.Single(runtime.GetWorldSummary().Scenes);
        var village = Assert.Single((await runtime.ReadWorldAsync()).Scenes);

        var change = Assert.Single(village.Changes);
        Assert.Equal((12, 10, "house"), (change.Column, change.Row, change.Tile));
        Assert.Equal(["house"], change.Terrain);
        Assert.Equal(1, village.Terrain["house"]);
        Assert.Equal(designed.Terrain.Where(entry => entry.Key != "house"), village.Terrain.Where(entry => entry.Key != "house"));
        Assert.Equal(["house"], village.TerrainNear(100, 84, 4));
        Assert.Empty(designed.TerrainNear(100, 84, 4));
    }

    [Fact]
    public void A_change_falls_on_the_scene_layer_of_the_row_the_scene_counts_from_and_keeps_the_other_layers()
    {
        // A 4x4 map whose scene starts at row 2: a bush on the scene layer over water on the layer under it, at (1, 3).
        const string map = """
            {
              "width": 4, "height": 4, "tilewidth": 8, "tileheight": 8,
              "tilesets": [{ "firstgid": 1, "tiles": [{ "id": 1, "type": "bush" }, { "id": 2, "type": "water" }, { "id": 3, "type": "flower" }] }],
              "layers": [
                { "type": "tilelayer", "name": "under", "data": [0,0,0,0, 0,0,0,0, 0,0,0,0, 0,3,0,0] },
                { "type": "tilelayer", "name": "scene", "data": [1,1,1,1, 1,1,1,1, 1,1,1,1, 1,2,1,1] }
              ]
            }
            """;
        var designed = TiledWorldSummarizer.SummarizeJson("Pond", map, tiles: new AISceneTiles("scene", FirstRow: 2, new Dictionary<string, int> { ["flower"] = 4 }));

        // The scene's row 1 is the map's row 3.
        var now = designed.WithChanges([new AITileChange(1, 1, "flower")]);

        Assert.Equal((1, 3), (Assert.Single(now.Changes).Column, now.Changes[0].Row));
        Assert.Equal(["flower", "water"], now.TerrainNear(12, 28, 0));
        Assert.Equal(new Dictionary<string, int> { ["flower"] = 1, ["water"] = 1 }, now.Terrain);
        Assert.Equal(["bush", "water"], designed.TerrainNear(12, 28, 0));
    }

    // The scenes' memory (#4307) holds what each scene showed when the game last left it: a scene the hero is not in
    // shows its remembered cells from it, and the active scene its change list, since its memory is written only when it
    // is left. A byte of no tile, 0 or one marked Forgotten, leaves the cell as Tiled drew it.
    [Fact]
    public async Task A_scene_the_hero_left_shows_the_cells_its_memory_keeps_and_the_active_scene_its_changes()
    {
        const ushort activeScene = 0xD100;
        var manifest = TestFixtures.LoadEmberManifest(includeWorld: true, activeScene: (activeScene, 0), includeMemory: true);
        var ram = TestFixtures.CreateInitializedRam();
        ram.WriteByte(activeScene, 0);
        // Both cells remember the house: the village's byte is stale, its change list empty.
        ram.WriteBytes(TestFixtures.MemoryAddress, [1, 1]);
        await using var runtime = new AIHostRuntime(manifest, ram, new EpisodicMemoryStore(), assetsDir);

        var world = await runtime.ReadWorldAsync();

        Assert.Empty(world.Scenes.Single(scene => scene.Name == "Village").Changes);
        var mill = world.Scenes.Single(scene => scene.Name == "Mill");
        Assert.Equal((12, 10, "house"), (Assert.Single(mill.Changes).Column, mill.Changes[0].Row, mill.Changes[0].Tile));
        Assert.Equal(1, mill.Terrain["house"]);

        // In the mill, the village shows what its memory keeps.
        ram.WriteByte(activeScene, 1);
        world = await runtime.ReadWorldAsync();
        Assert.Single(world.Scenes.Single(scene => scene.Name == "Village").Changes);
        Assert.Empty(world.Scenes.Single(scene => scene.Name == "Mill").Changes);

        ram.WriteBytes(TestFixtures.MemoryAddress, [0, 64 | 1]);
        ram.WriteByte(activeScene, 0);
        Assert.All((await runtime.ReadWorldAsync()).Scenes, scene => Assert.Empty(scene.Changes));
    }

    [Fact]
    public async Task A_taken_collectible_shows_its_collected_tile_and_a_later_change_of_its_cell_shows_over_it()
    {
        var ram = TestFixtures.CreateInitializedRam();
        // The village's second Coin, at column 5 of row 5, is taken (bit 1); its first, at column 12 of row 10, is not.
        ram.WriteByte(TestFixtures.CollectiblesAddress, 0b10);
        await using var runtime = new AIHostRuntime(TestFixtures.LoadEmberManifest(includeWorld: true, includeCollectibles: true), ram, new EpisodicMemoryStore(), assetsDir);

        var taken = Assert.Single(Assert.Single((await runtime.ReadWorldAsync()).Scenes).Changes);
        Assert.Equal((5, 5, "pond"), (taken.Column, taken.Row, taken.Tile));
        Assert.Equal(["water"], taken.Terrain);

        // Scene.SetTile then draws a house on the taken cell: the change list's later tile shows.
        ram.WriteBytes(TestFixtures.TileChangesAddress, [1, 5, 5, 0]);
        var village = Assert.Single((await runtime.ReadWorldAsync()).Scenes);
        Assert.Equal(["house"], village.TerrainNear(44, 44, 0));
        Assert.Equal(["pond", "house"], village.Changes.Select(change => change.Tile));
    }

    [Fact]
    public async Task A_collectible_bit_is_the_active_scenes_and_shows_on_no_other_scene()
    {
        const ushort activeScene = 0xD100;
        // The village (id 1) and the mill (id 2) each hold a Coin of the first bit, which is set.
        var manifest = TestFixtures.LoadEmberManifest(includeWorld: true, activeScene: (activeScene, 1), includeMemory: true, includeCollectibles: true);
        var ram = TestFixtures.CreateInitializedRam();
        ram.WriteByte(TestFixtures.CollectiblesAddress, 0b01);
        ram.WriteByte(activeScene, 1);
        await using var runtime = new AIHostRuntime(manifest, ram, new EpisodicMemoryStore(), assetsDir);

        var world = await runtime.ReadWorldAsync();
        var taken = Assert.Single(world.Scenes.Single(scene => scene.Name == "Village").Changes);
        Assert.Equal((12, 10, "pond"), (taken.Column, taken.Row, taken.Tile));
        Assert.Empty(world.Scenes.Single(scene => scene.Name == "Mill").Changes);

        // In the mill, the bit is the mill's Coin, and the village shows no taken Coin.
        ram.WriteByte(activeScene, 2);
        world = await runtime.ReadWorldAsync();
        Assert.Empty(world.Scenes.Single(scene => scene.Name == "Village").Changes);
        taken = Assert.Single(world.Scenes.Single(scene => scene.Name == "Mill").Changes);
        Assert.Equal((3, 3, "pond"), (taken.Column, taken.Row, taken.Tile));
    }

    [Fact]
    public async Task No_change_shows_while_the_active_scene_byte_names_no_scene_of_the_manifest()
    {
        const ushort activeScene = 0xD100;
        var manifest = TestFixtures.LoadEmberManifest(includeWorld: true, activeScene: (activeScene, 1));
        var ram = TestFixtures.CreateInitializedRam();
        ram.WriteBytes(TestFixtures.TileChangesAddress, [1, 12, 10, 0]);
        await using var runtime = new AIHostRuntime(manifest, ram, new EpisodicMemoryStore(), assetsDir);

        Assert.Empty(Assert.Single((await runtime.ReadWorldAsync()).Scenes).Changes);
        ram.WriteByte(activeScene, 1);
        Assert.Single(Assert.Single((await runtime.ReadWorldAsync()).Scenes).Changes);
    }
}
