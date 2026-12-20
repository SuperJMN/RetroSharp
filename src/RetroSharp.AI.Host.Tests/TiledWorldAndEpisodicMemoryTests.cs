namespace RetroSharp.AI.Host.Tests;

using Xunit;

public sealed class TiledWorldAndEpisodicMemoryTests
{
    [Fact]
    public void TiledWorldSummarizer_parses_real_emberwick_tmj_maps_with_explicit_asset_base_directory()
    {
        var emberwickDir = TestRepository.Directory("benchmarks/emberwick");
        var manifest = AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson(includeUi: false));

        // Relative scene paths require an explicit assetBaseDirectory (never guessed from manifest location)
        Assert.Throws<ArgumentException>(() => TiledWorldSummarizer.Summarize(manifest, string.Empty));

        var summary = TiledWorldSummarizer.Summarize(manifest, emberwickDir);

        Assert.Equal(2, summary.Scenes.Count);
        var world = summary.Scenes.Single(s => s.Name == "World");
        Assert.Equal(40, world.WidthTiles);
        Assert.Equal(29, world.HeightTiles);
        Assert.Equal(16, world.TileWidth);
        Assert.Equal(16, world.TileHeight);
        Assert.Equal(640, world.WidthPixels);
        Assert.Equal(464, world.HeightPixels);
        Assert.Equal(0L, world.Properties["retrosharpStreamY"]);

        var triggers = world.ObjectLayers.Single(l => l.Name == "triggers");
        var door = triggers.Objects.Single(o => o.Type == "Door");
        Assert.Equal(320, door.X);
        Assert.Equal(16, door.Y);
        Assert.Equal("entry/from-world", door.Properties["target"]);

        var places = world.ObjectLayers.Single(l => l.Name == "places");
        var start = places.Objects.Single(o => o.Name == "start");
        Assert.True(start.IsPoint);
        Assert.Equal(288, start.X);
        Assert.Equal(256, start.Y);

        var entry = summary.Scenes.Single(s => s.Name == "Entry");
        Assert.Equal(160, entry.WidthPixels);
        Assert.Equal(144, entry.HeightPixels);
        var foes = entry.ObjectLayers.Single(l => l.Name == "foes");
        var slime = Assert.Single(foes.Objects);
        Assert.Equal("Slime", slime.Type);
        Assert.Equal(1L, slime.Properties["speed"]);
    }

    [Fact]
    public void TiledWorldSummarizer_supports_nested_group_layers_and_tiled_class_attribute()
    {
        const string json = """
        {
          "width": 10,
          "height": 8,
          "tilewidth": 8,
          "tileheight": 8,
          "layers": [
            {
              "type": "group",
              "name": "outer",
              "layers": [
                {
                  "type": "objectgroup",
                  "name": "spawns",
                  "objects": [
                    { "id": 7, "name": "hero", "class": "SpawnPoint", "x": 24, "y": 32, "point": true, "properties": [{ "name": "room", "value": "intro" }] }
                  ]
                }
              ]
            }
          ]
        }
        """;

        var scene = TiledWorldSummarizer.SummarizeJson("Intro", json);
        Assert.Equal(80, scene.WidthPixels);
        Assert.Equal(64, scene.HeightPixels);
        var layer = Assert.Single(scene.ObjectLayers);
        Assert.Equal("spawns", layer.Name);
        var obj = Assert.Single(layer.Objects);
        Assert.Equal("SpawnPoint", obj.Type);
        Assert.Equal("intro", obj.Properties["room"]);
    }

    // The terrain of a map is the Tiled class each tileset gives its tiles: a tile without one, such as grass, is no terrain.
    [Fact]
    public void TiledWorldSummarizer_reads_the_terrain_tileset_classes_give_the_tiles_of_a_map()
    {
        const uint FlippedHorizontally = 0x80000000;
        var json = $$"""
        {
          "width": 4,
          "height": 3,
          "tilewidth": 8,
          "tileheight": 8,
          "tilesets": [
            {
              "firstgid": 1,
              "name": "outdoors",
              "tiles": [
                { "id": 1, "type": "water" },
                { "id": 2, "class": "tree" },
                { "id": 3, "type": "house" }
              ]
            }
          ],
          "layers": [
            { "type": "tilelayer", "name": "ground", "width": 4, "height": 3, "data": [2, 2, 1, 1, 2, 1, 1, 1, 1, 1, 1, {{3 | FlippedHorizontally}}] },
            { "type": "group", "name": "over", "layers": [
              { "type": "tilelayer", "name": "canopy", "width": 4, "height": 3, "data": [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3, 0] }
            ] }
          ]
        }
        """;

        var scene = TiledWorldSummarizer.SummarizeJson("Lakeside", json);

        Assert.Equal([("water", 3), ("tree", 2)], scene.Terrain.Select(entry => (entry.Key, entry.Value)));
        Assert.Equal(["house", "tree", "water"], scene.DeclaredTerrain.Order());
        Assert.Equal(["water"], scene.TerrainNear(4, 4, distance: 2));
        Assert.Equal(["water", "tree"], scene.TerrainNear(12, 4, distance: 14));
        Assert.Empty(scene.TerrainNear(28, 4, distance: 2));
        Assert.Equal(["tree"], scene.TerrainNear(24, 16, distance: 10));

        // Where each class lies in an area (#4460): the box of each group of its cells that touch, clipped to the area, and
        // only the cells in it: the tree at (3, 2) is outside the second area, so its group there is the one at (2, 2). On the
        // shore, the water at (1, 0) and at (3, 0) touches only through (2, 1), outside the top row: two groups there.
        Assert.Equal(
            [new TiledTerrainBox("tree", 16, 16, 16, 8), new TiledTerrainBox("water", 0, 0, 16, 16)],
            scene.TerrainIn(0, 0, 32, 24));
        Assert.Equal(
            [new TiledTerrainBox("tree", 16, 16, 4, 4), new TiledTerrainBox("water", 4, 4, 12, 12)],
            scene.TerrainIn(4, 4, 16, 16));
        var shore = TiledWorldSummarizer.SummarizeJson("Shore", json.Replace("[2, 2, 1, 1, 2, 1, 1, 1, 1, 1, 1,", "[2, 2, 1, 2, 1, 1, 2, 1, 1, 1, 1,", StringComparison.Ordinal));
        Assert.Equal(
            [new TiledTerrainBox("water", 0, 0, 16, 8), new TiledTerrainBox("water", 24, 0, 8, 8)],
            shore.TerrainIn(0, 0, 32, 8));
    }

    // A 6x2 map of 8-pixel cells: a cave mouth two cells wide at (0..1, 0), a signpost at (4, 0), a tree beside the mouth at
    // (2, 1) and a chest at (5, 1); the tileset marks the mouth, the signpost and the closed chest notable, not the tree nor
    // the open chest.
    [Fact]
    public void TiledWorldSummarizer_finds_the_notable_things_near_a_point_each_touching_group_once()
    {
        const string map = """
            {
              "width": 6, "height": 2, "tilewidth": 8, "tileheight": 8,
              "tilesets": [{ "firstgid": 1, "tiles": [
                { "id": 1, "type": "cave mouth", "properties": [{ "name": "notable", "type": "bool", "value": true }] },
                { "id": 2, "type": "signpost", "properties": [{ "name": "notable", "type": "bool", "value": true }] },
                { "id": 3, "type": "tree", "properties": [{ "name": "notable", "type": "bool", "value": false }] },
                { "id": 4, "type": "chest", "properties": [{ "name": "notable", "type": "bool", "value": true }] },
                { "id": 5, "type": "chest" }
              ] }],
              "layers": [{ "type": "tilelayer", "name": "scene", "data": [2,2,0,0,3,0, 0,0,4,0,0,5] }]
            }
            """;
        var designed = TiledWorldSummarizer.SummarizeJson("Hills", map, tiles: new AISceneTiles("scene", FirstRow: 0, new Dictionary<string, int> { ["open"] = 6 }));

        var nearTheMouth = designed.ThingsNear(12, 12, distance: 8);
        var nearAll = designed.ThingsNear(30, 8, distance: 32);
        var opened = designed.WithChanges([new AITileChange(5, 1, "open")]).ThingsNear(30, 8, distance: 32);

        Assert.Equal([new TiledThing("cave mouth", 0, 0)], nearTheMouth);
        Assert.Equal([new TiledThing("signpost", 4, 0), new TiledThing("chest", 5, 1), new TiledThing("cave mouth", 0, 0)], nearAll);
        Assert.Equal([new TiledThing("signpost", 4, 0), new TiledThing("cave mouth", 0, 0)], opened);
        Assert.Equal(["cave mouth", "tree"], designed.TerrainNear(12, 12, distance: 8));
    }

    [Fact]
    public void TiledWorldSummarizer_refuses_a_notable_property_that_is_not_a_bool()
    {
        const string map = """
            {
              "width": 1, "height": 1, "tilewidth": 8, "tileheight": 8,
              "tilesets": [{ "firstgid": 1, "tiles": [{ "id": 0, "type": "well", "properties": [{ "name": "notable", "type": "string", "value": "yes" }] }] }],
              "layers": [{ "type": "tilelayer", "name": "scene", "data": [1] }]
            }
            """;

        var error = Assert.Throws<AIManifestException>(() => TiledWorldSummarizer.SummarizeJson("Yard", map));

        Assert.Contains("'notable'", error.Message, StringComparison.Ordinal);
        Assert.Contains("bool", error.Message, StringComparison.Ordinal);
    }

    // A map may name an external tileset in Tiled's XML (.tsx), as the compiler's importer accepts.
    [Fact]
    public void TiledWorldSummarizer_reads_the_tile_classes_of_an_external_tsx_tileset()
    {
        var dir = Directory.CreateTempSubdirectory("retrosharp-ai-host-tsx-");
        try
        {
            File.WriteAllText(System.IO.Path.Combine(dir.FullName, "tiles.tsx"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <tileset name="tiles" tilewidth="8" tileheight="8" tilecount="3" columns="3">
                 <image source="tiles.png" width="24" height="8"/>
                 <tile id="1" class="water"><properties><property name="notable" type="bool" value="true"/></properties></tile>
                 <tile id="2" type="tree"><properties><property name="solid" type="bool" value="true"/></properties></tile>
                </tileset>
                """);
            File.WriteAllText(System.IO.Path.Combine(dir.FullName, "pond.tmj"), """
                {
                  "width": 3, "height": 1, "tilewidth": 8, "tileheight": 8,
                  "tilesets": [{ "firstgid": 1, "source": "tiles.tsx" }],
                  "layers": [{ "type": "tilelayer", "name": "ground", "width": 3, "height": 1, "data": [1, 2, 3] }]
                }
                """);

            var scene = TiledWorldSummarizer.SummarizeFile("Pond", System.IO.Path.Combine(dir.FullName, "pond.tmj"));

            Assert.Equal([("tree", 1), ("water", 1)], scene.Terrain.Select(entry => (entry.Key, entry.Value)));
            Assert.Equal([new TiledThing("water", 1, 0)], scene.ThingsNear(12, 4, distance: 16));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Emberwick_tilesets_class_the_terrain_a_companion_comments_on()
    {
        var emberwickDir = TestRepository.Directory("samples/shared/emberwick");
        string Path(string map) => System.IO.Path.Combine(emberwickDir, "assets", "maps", map);

        var world = TiledWorldSummarizer.SummarizeFile("World", Path("world.tmj"));
        var entry = TiledWorldSummarizer.SummarizeFile("Entry", Path("entry.tmj"));
        var hall = TiledWorldSummarizer.SummarizeFile("Hall", Path("hall.tmj"));

        Assert.Subset(world.Terrain.Keys.ToHashSet(), new HashSet<string> { "water", "tree", "cave mouth", "chest", "signpost" });
        Assert.Subset(entry.Terrain.Keys.ToHashSet(), new HashSet<string> { "doorway", "locked door", "stone block", "pot" });
        Assert.Subset(hall.Terrain.Keys.ToHashSet(), new HashSet<string> { "doorway", "gate", "pit", "stone block", "pot" });
        Assert.DoesNotContain("water", hall.Terrain.Keys);
        // What the hero comes upon: the cave mouth, the signpost and the closed chest outside, the locked door in the dungeon hub.
        Assert.Equal(["cave mouth", "chest", "signpost"], world.ThingsNear(0, 0, int.MaxValue / 2).Select(thing => thing.Class).Order());
        Assert.Equal(["locked door"], entry.ThingsNear(0, 0, int.MaxValue / 2).Select(thing => thing.Class).Distinct());
    }

    // #4466: a new sight is of tiles, each a tile of a tileset, classed or not: Emberwick AI's overworld draws a few tiles of
    // its two tilesets over its many cells, its house among them, which no class names; the West Hall draws only tiles of the cave's tileset
    // the entry draws too.
    [Fact]
    public void The_tiles_near_a_point_are_the_tiles_of_its_tilesets_classed_or_not_one_in_every_map_that_draws_it()
    {
        string Path(string sample, string map) => System.IO.Path.Combine(TestRepository.Directory(sample), "assets", "maps", map);
        var world = TiledWorldSummarizer.SummarizeFile("World", Path("samples/emberwick-ai", "world.tmj"));
        var entry = TiledWorldSummarizer.SummarizeFile("Entry", Path("samples/shared/emberwick", "entry.tmj"));
        var westHall = TiledWorldSummarizer.SummarizeFile("WestHall", Path("samples/shared/emberwick", "west_hall.tmj"));
        const int Everywhere = int.MaxValue / 2;

        // The house's middle row, pixels (80..128, 288..304).
        Assert.Empty(world.TerrainNear(104, 296, 0));
        Assert.Single(world.TilesNear(104, 296, 0));
        Assert.True(world.TilesNear(0, 0, Everywhere).Count * 10 < world.WidthTiles * world.HeightTiles, "A tile drawn in many cells is no longer one tile.");
        Assert.Subset(entry.TilesNear(0, 0, Everywhere).ToHashSet(), westHall.TilesNear(0, 0, Everywhere).ToHashSet());
    }

    [Fact]
    public void EpisodicMemoryStore_persists_bounds_history_and_archives_a_game_as_the_next_begins()
    {
        var dir = Directory.CreateTempSubdirectory("retrosharp-ai-host-mem-");
        try
        {
            var path = Path.Combine(dir.FullName, "memory.json");
            var clock = new FakeAIHostClock();
            var options = new EpisodicMemoryStoreOptions { MaxEntries = 3 };

            var store = new EpisodicMemoryStore(path, options, clock);
            Assert.Equal(1, store.Game);
            store.Add("Met the hero in the overworld", game: 1);
            clock.Advance(TimeSpan.FromSeconds(10));
            store.Add("Found wand chest behind bushes", game: 1);
            clock.Advance(TimeSpan.FromSeconds(10));
            store.Add("Entered the cave", game: 1);
            clock.Advance(TimeSpan.FromSeconds(10));
            store.Add("Defeated first slime", game: 1); // drops oldest due to MaxEntries=3

            Assert.Equal(3, store.List().Count);
            Assert.Equal("Found wand chest behind bushes", store.List()[0].Note);
            Assert.Equal("Defeated first slime", store.List()[2].Note);

            // Reload from disk and verify persistence
            var reloaded = new EpisodicMemoryStore(path, options, clock);
            Assert.Equal(3, reloaded.List().Count);
            Assert.Equal("Entered the cave", reloaded.List()[1].Note);

            // A new game archives the game before, with its number, and resets the active list.
            clock.Advance(TimeSpan.FromSeconds(30));
            reloaded.BeginGame("StartOver");
            Assert.Empty(reloaded.List());
            var archive = Assert.Single(reloaded.GetArchives());
            Assert.Equal((1, "StartOver"), (archive.Game, archive.Reason));
            Assert.Equal(3, archive.Entries.Count);
            Assert.Equal("Found wand chest behind bushes", archive.Entries[0].Note);

            // Reload again: the game's number, the archive and the empty active list persisted cleanly
            var afterNewGame = new EpisodicMemoryStore(path, options, clock);
            Assert.Equal(2, afterNewGame.Game);
            Assert.Empty(afterNewGame.List());
            Assert.Single(afterNewGame.GetArchives());

            // Clear resets active entries without dropping archives unless requested
            afterNewGame.Add("Fresh run note", game: 2);
            Assert.Single(afterNewGame.List());
            afterNewGame.Clear();
            Assert.Empty(afterNewGame.List());
            Assert.Single(afterNewGame.GetArchives());

            // Malformed memory JSON throws AIMemoryStoreException (not AIManifestException)
            var badPath = Path.Combine(dir.FullName, "bad-memory.json");
            File.WriteAllText(badPath, "{ broken");
            Assert.Throws<AIMemoryStoreException>(() => new EpisodicMemoryStore(badPath, options, clock));

            // So is memory with no game number: a game is numbered from 1.
            File.WriteAllText(badPath, """{ "entries": [] }""");
            Assert.Contains("game", Assert.Throws<AIMemoryStoreException>(() => new EpisodicMemoryStore(badPath, options, clock)).Message, StringComparison.Ordinal);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    // #4739: a game's lasting memories and opinion of the player persist with its notes, and a new game archives them; an
    // id names one lasting memory for good, even after a note replaced it and the store was loaded again.
    [Fact]
    public void Lasting_memories_and_the_opinion_persist_and_a_lasting_memory_id_is_never_given_again()
    {
        var dir = Directory.CreateTempSubdirectory("retrosharp-ai-host-mem-");
        try
        {
            var path = Path.Combine(dir.FullName, "memory.json");
            var clock = new FakeAIHostClock();
            var store = new EpisodicMemoryStore(path, clock: clock);
            var insult = store.Add("The hero called me TONTA", game: 1, lasting: true);
            var rescue = store.Add("He saved me from the slime", game: 1, lasting: true);
            store.Add("He wandered into the pond", game: 1, replaces: [rescue.Id!.Value]);
            store.SetOpinion("Rude, but brave", game: 1);

            var reloaded = new EpisodicMemoryStore(path, clock: clock);
            Assert.Equal(["The hero called me TONTA"], reloaded.ListLasting().Select(entry => entry.Note));
            Assert.Equal(["He wandered into the pond"], reloaded.List().Select(entry => entry.Note));
            Assert.Equal("Rude, but brave", reloaded.Opinion);
            var kindness = reloaded.Add("He gave me a flower", game: 1, lasting: true);
            Assert.DoesNotContain(kindness.Id, new[] { insult.Id, rescue.Id });

            reloaded.BeginGame("NewGame");
            var afterNewGame = new EpisodicMemoryStore(path, clock: clock);
            Assert.Equal((2, null), (afterNewGame.Game, afterNewGame.Opinion));
            Assert.Empty(afterNewGame.ListLasting());
            var archive = Assert.Single(afterNewGame.GetArchives());
            Assert.Equal(["The hero called me TONTA", "He gave me a flower"], archive.Lasting.Select(entry => entry.Note));
            Assert.Equal("Rude, but brave", archive.Opinion);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_note_joins_the_game_it_is_about_while_the_store_keeps_that_game()
    {
        var store = new EpisodicMemoryStore(options: new EpisodicMemoryStoreOptions { MaxEntries = 2, MaxArchives = 2 }, clock: new FakeAIHostClock());
        store.BeginGame("NewGame"); // game 1 ends with no note
        store.Add("The hero fell twice", game: 2);
        store.BeginGame("NewGame");
        store.BeginGame("NewGame"); // game 4: games 2 and 3 are kept

        store.Add("The second hero swam the moat", game: 2);
        store.Add("The third hero never spoke", game: 3);
        store.Add("Lyra tripped on a root", game: 2);
        store.Add("A fourth hero", game: 4);

        Assert.Equal([2, 3], store.GetArchives().Select(archive => archive.Game));
        Assert.Equal(["The second hero swam the moat", "Lyra tripped on a root"], store.GetArchives()[0].Entries.Select(entry => entry.Note));
        Assert.Equal("The third hero never spoke", Assert.Single(store.GetArchives()[1].Entries).Note);
        Assert.Equal(4, Assert.Single(store.List()).Game);

        var dropped = Assert.Throws<ArgumentException>(() => store.Add("The first hero", game: 1));
        Assert.Contains("games 2, 3, 4", dropped.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => store.Add("A fifth hero", game: 5));
    }

    [Fact]
    public void A_game_with_an_empty_memory_keeps_its_archive_only_until_the_next_game_ends()
    {
        var store = new EpisodicMemoryStore(options: new EpisodicMemoryStoreOptions { MaxArchives = 2 }, clock: new FakeAIHostClock());
        store.SetOpinion("The first hero was shy", game: 1);
        foreach (var _ in Enumerable.Range(0, 5))
        {
            store.BeginGame("NewGame");
        }

        // Games 2 to 5 had an empty memory: only the last, still open to a late note, keeps an archive, and game 1's, with
        // its opinion alone, stays.
        Assert.Equal([1, 5], store.GetArchives().Select(archive => archive.Game));
        store.Add("The fifth hero never spoke", game: 5);
        Assert.Throws<ArgumentException>(() => store.Add("The fourth hero", game: 4));
    }

    [Fact]
    public async Task Each_event_belongs_to_the_game_it_happens_in_and_a_new_game_to_the_one_it_starts()
    {
        var memory = new EpisodicMemoryStore();
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram);
        await using var runtime = new AIHostRuntime(
            TestFixtures.LoadEmberManifest(includeDialogue: false, includeBark: false),
            ram,
            memory,
            Path.GetTempPath(),
            clock: new FakeAIHostClock());
        await runtime.ConnectAsync();
        var cursor = runtime.CreateEventCursor();

        // The manifest's newGameEvents, not an event's name, say which events start a game: here NewGame and Restart.
        TestFixtures.EmitRomEvent(ram, eventId: 2); // HeroDied
        TestFixtures.EmitRomEvent(ram, eventId: 5); // Restart
        TestFixtures.EmitRomEvent(ram, eventId: 2); // HeroDied
        var woke = await runtime.WaitForEventsAsync(cursor, TimeSpan.Zero, onlyDialogue: false);

        Assert.Equal([("HeroDied", 1), ("Restart", 2), ("HeroDied", 2)], woke.Events.Select(recorded => (recorded.Event.Name, recorded.Game)));
        Assert.Equal(2, woke.Game);
        Assert.Equal("Restart", Assert.Single(memory.GetArchives()).Reason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_new_game_the_rom_started_at_power_on_before_the_host_attached_archives_the_memory(bool attachedOnFirstUse)
    {
        var memory = new EpisodicMemoryStore();
        memory.Add("The hero took the wand last session", game: 1);
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram);
        TestFixtures.EmitRomEvent(ram, eventId: 2); // HeroDied
        TestFixtures.EmitRomEvent(ram, eventId: 3); // NewGame
        await using var runtime = new AIHostRuntime(
            AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson()),
            ram,
            memory,
            Path.GetTempPath(),
            clock: new FakeAIHostClock());

        await (attachedOnFirstUse ? runtime.EnsureInitialConnectAsync() : (Task)runtime.ConnectAsync());

        Assert.Empty(memory.List());
        Assert.Equal("NewGame", Assert.Single(memory.GetArchives()).Reason);
    }

    [Fact]
    public async Task A_new_game_the_rom_started_after_a_reset_under_the_host_archives_the_memory_and_reaches_the_poll()
    {
        var memory = new EpisodicMemoryStore();
        await using var ram = new InMemoryEmulatorTransport();
        var powerOn = ram.SaveSnapshot();
        TestFixtures.InitializeValidMailbox(ram, tick: 900, eventHead: 40);
        await using var runtime = new AIHostRuntime(
            AIManifestLoader.LoadFromJson(TestFixtures.FullManifestJson()),
            ram,
            memory,
            Path.GetTempPath(),
            clock: new FakeAIHostClock());
        await runtime.ConnectAsync();
        memory.Add("The hero cut the hedge", game: 1);

        // The console resets: its RAM starts again, and the game, finding no save, starts a new one at once, where the
        // hero falls at once.
        ram.RestoreSnapshot(powerOn);
        TestFixtures.InitializeValidMailbox(ram, tick: 3);
        TestFixtures.EmitRomEvent(ram, eventId: 3); // NewGame
        TestFixtures.EmitRomEvent(ram, eventId: 2); // HeroDied
        var poll = await runtime.PollAndRecordAsync();

        Assert.True(poll.Resynced);
        Assert.Equal("NewGame", Assert.Single(poll.Events).Name);
        Assert.Empty(memory.List());
        Assert.Single(memory.GetArchives());
    }

    [Fact]
    public async Task A_new_game_a_command_finds_after_a_reset_reaches_the_next_poll()
    {
        var memory = new EpisodicMemoryStore();
        await using var ram = new InMemoryEmulatorTransport();
        var powerOn = ram.SaveSnapshot();
        TestFixtures.InitializeValidMailbox(ram, tick: 900, eventHead: 40);
        await using var runtime = new AIHostRuntime(
            TestFixtures.LoadEmberManifest(includeDialogue: false, includeBark: false),
            ram,
            memory,
            Path.GetTempPath(),
            clock: new FakeAIHostClock());
        await runtime.ConnectAsync();
        memory.Add("The hero cut the hedge", game: 1);

        ram.RestoreSnapshot(powerOn);
        TestFixtures.InitializeValidMailbox(ram, tick: 3);
        TestFixtures.EmitRomEvent(ram, eventId: 3); // NewGame
        Assert.Equal(AICommandStatus.AbortedByResync, (await runtime.Session.ExecuteActionAsync("CompanionActions", "Follow")).Status);
        var poll = await runtime.PollAndRecordAsync();

        Assert.Equal("NewGame", Assert.Single(poll.Events).Name);
        Assert.Empty(memory.List());
    }

    [Fact]
    public async Task A_new_game_a_command_finds_before_the_host_connects_is_reported_once()
    {
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram);
        TestFixtures.EmitRomEvent(ram, eventId: 3); // NewGame
        await using var runtime = new AIHostRuntime(
            TestFixtures.LoadEmberManifest(includeDialogue: false, includeBark: false),
            ram,
            new EpisodicMemoryStore(),
            Path.GetTempPath(),
            clock: new FakeAIHostClock());
        var cursor = runtime.CreateEventCursor();

        await runtime.Session.ExecuteActionAsync("CompanionActions", "Follow");
        await runtime.EnsureInitialConnectAsync();
        var woke = await runtime.WaitForEventsAsync(cursor, TimeSpan.Zero, onlyDialogue: false);

        Assert.Equal("NewGame", Assert.Single(woke.Events).Event.Name);
    }

    [Fact]
    public async Task A_state_of_the_same_run_reloaded_keeps_the_companions_memory()
    {
        var memory = new EpisodicMemoryStore();
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram, tick: 3);
        await using var runtime = CreateRuntime(ram, memory);
        await runtime.ConnectAsync();
        TestFixtures.EmitRomEvent(ram, eventId: 3); // NewGame, from the title screen, under the host
        await runtime.PollAndRecordAsync();
        var early = ram.SaveSnapshot();
        memory.Add("Lyra showed the hero the mill", game: 2);
        ram.WriteUInt16(TestFixtures.TickAddress, 400);
        TestFixtures.EmitRomEvent(ram, eventId: 1); // HeroHurt
        await runtime.PollAndRecordAsync();

        ram.RestoreSnapshot(early);
        var poll = await runtime.PollAndRecordAsync();

        Assert.True(poll.Resynced);
        Assert.Empty(poll.Events);
        Assert.Equal(2, memory.Game);
        Assert.Equal("Lyra showed the hero the mill", Assert.Single(memory.List()).Note);
    }

    [Fact]
    public async Task A_host_started_again_on_the_same_run_keeps_the_companions_memory()
    {
        var memory = new EpisodicMemoryStore();
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram, tick: 3);
        TestFixtures.EmitRomEvent(ram, eventId: 3); // NewGame, at power on
        await using (var first = CreateRuntime(ram, memory))
        {
            await first.EnsureInitialConnectAsync();
        }

        memory.Add("Lyra showed the hero the mill", game: 2);
        TestFixtures.EmitRomEvent(ram, eventId: 1); // HeroHurt, while no host runs
        await using var again = CreateRuntime(ram, memory);
        await again.ConnectAsync();

        Assert.Equal(2, memory.Game);
        Assert.Equal("Lyra showed the hero the mill", Assert.Single(memory.List()).Note);
    }

    [Fact]
    public async Task A_new_game_the_rom_began_after_the_host_recorded_the_run_archives_the_memory_once()
    {
        var memory = new EpisodicMemoryStore();
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram, tick: 3);
        TestFixtures.EmitRomEvent(ram, eventId: 3); // NewGame, at power on
        await using (var first = CreateRuntime(ram, memory))
        {
            await first.ConnectAsync();
        }

        memory.Add("Lyra showed the hero the mill", game: 2);
        TestFixtures.EmitRomEvent(ram, eventId: 2); // HeroDied, while no host runs
        TestFixtures.EmitRomEvent(ram, eventId: 3); // NewGame
        await using var again = CreateRuntime(ram, memory);
        await again.ConnectAsync();

        Assert.Equal(3, memory.Game);
        Assert.Empty(memory.List());
        Assert.Equal("Lyra showed the hero the mill", Assert.Single(memory.GetArchives(), archive => archive.Game == 2).Entries.Single().Note);
    }

    [Fact]
    public async Task A_state_of_an_earlier_game_reloaded_archives_the_game_being_played()
    {
        var memory = new EpisodicMemoryStore();
        await using var ram = new InMemoryEmulatorTransport();
        TestFixtures.InitializeValidMailbox(ram, tick: 3);
        TestFixtures.EmitRomEvent(ram, eventId: 3); // NewGame, at power on
        await using var runtime = CreateRuntime(ram, memory);
        await runtime.ConnectAsync();
        var inGame2 = ram.SaveSnapshot();
        ram.WriteUInt16(TestFixtures.TickAddress, 400);
        TestFixtures.EmitRomEvent(ram, eventId: 2); // HeroDied
        TestFixtures.EmitRomEvent(ram, eventId: 3); // NewGame
        await runtime.PollAndRecordAsync();
        memory.Add("Lyra met the hero again", game: 3);

        ram.RestoreSnapshot(inGame2);
        var poll = await runtime.PollAndRecordAsync();

        Assert.Equal("NewGame", Assert.Single(poll.Events).Name);
        Assert.Equal(4, memory.Game);
        Assert.Equal("Lyra met the hero again", Assert.Single(memory.GetArchives(), archive => archive.Game == 3).Entries.Single().Note);
    }

    private static AIHostRuntime CreateRuntime(InMemoryEmulatorTransport ram, EpisodicMemoryStore memory) =>
        new(
            TestFixtures.LoadEmberManifest(includeDialogue: false, includeBark: false),
            ram,
            memory,
            Path.GetTempPath(),
            clock: new FakeAIHostClock());
}
