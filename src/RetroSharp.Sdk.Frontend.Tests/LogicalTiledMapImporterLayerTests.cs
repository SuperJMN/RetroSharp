namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;
using RetroSharp.TestSupport;
using Xunit;

// The visual tile layers of a Tiled map: which the import reads, what each inherits from its groups, what the world
// refuses of them, and which of them a cell shows. Each map is written once and read as TMJ and as TMX.
public sealed class LogicalTiledMapImporterLayerTests : IDisposable
{
    private readonly string directory = TestTemp.NewDirectory("logical-tiled-layers").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Load_reads_every_tile_layer_in_order_with_what_its_groups_add(bool json)
    {
        var path = WriteMap(json, "parallaxoriginx=128 parallaxoriginy=64.5",
            Tiles(json, "sky", "1,1,1,1", "id=2"),
            Group(json, "far", "id=3 parallaxx=0.5 parallaxy=0.25 offsetx=8 offsety=16",
                Group(json, "unseen", "id=4 visible=false parallaxx=0.5 offsety=-8.5",
                    Tiles(json, "hills", "2,0,0,99", "id=5 parallaxx=0.5 offsetx=8")),
                Tiles(json, "clouds", "0,3,0,0", "id=6")),
            Tiles(json, "scene", "0,0,4,4", "id=7"),
            Tiles(json, "collision", "0,0,1,1", "id=8 visible=false"),
            Tiles(json, "front", "5,0,0,0", "id=9 visible=false parallaxx=1.5 parallaxy=2"));

        var map = LogicalTiledMapImporter.Load(path);

        Assert.Equal(
            new[]
            {
                (2, "sky", true, 0d, 0d, 1d, 1d),
                (5, "hills", false, 16d, 7.5, 0.125, 0.25),
                (6, "clouds", true, 8d, 16d, 0.5, 0.25),
                (7, "scene", true, 0d, 0d, 1d, 1d),
                (9, "front", false, 0d, 0d, 1.5, 2d),
            },
            map.Layers.Select(layer => (layer.Id, layer.Name, layer.Visible, layer.OffsetX, layer.OffsetY, layer.ParallaxX, layer.ParallaxY)));
        Assert.Same(map.Layers[3], map.Scene);
        // A hidden layer is not drawn, so it may lie off the map's grid and hold a tile no tileset has.
        Assert.Equal(new uint[] { 2, 0, 0, 99 }, map.Layers[1].Gids);
        Assert.Equal((128d, 64.5), map.ParallaxOrigin);
        Assert.All(map.Layers, layer => Assert.Equal(LineOf(path, json, layer.Name), layer.At.Document!.PositionOf(layer.At.Start).Line));

        // The hidden collision layer is no picture, and still says where the world is solid.
        Assert.Equal(new[] { WorldTileFlags.Empty, WorldTileFlags.Empty, WorldTileFlags.Solid, WorldTileFlags.Solid }, map.WorldFlags);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Load_numbers_the_tile_layers_of_a_file_without_ids_from_one(bool json)
    {
        var path = WriteMap(json, "", Tiles(json, "sky", "1,1,1,1"), Group(json, "world", "", Tiles(json, "scene", "0,0,4,4")));

        var map = LogicalTiledMapImporter.Load(path);

        Assert.Equal(new[] { (1, "sky"), (2, "scene") }, map.Layers.Select(layer => (layer.Id, layer.Name)));
    }

    public static TheoryData<string, string, string, string> MovedWorldLayers => new()
    {
        { "scene", "parallaxx=0.5", "", "layer 'scene' has parallax factor (0.5, 1), its groups' included, and the world's collisions, spawns and triggers lie on it" },
        { "scene", "", "parallaxy=2", "layer 'scene' has parallax factor (1, 2)" },
        { "scene", "offsety=8", "", "layer 'scene' has offset (0, 8), its groups' included, and the world's collisions, spawns and triggers lie on it" },
        { "scene", "", "offsetx=-16", "layer 'scene' has offset (-16, 0)" },
        { "scene", "visible=false", "", "layer 'scene' is hidden, and it is the scene the world is drawn from; show it and its groups." },
        { "scene", "", "visible=false", "layer 'scene' is hidden" },
        { "collision", "parallaxx=0", "", "layer 'collision' has parallax factor (0, 1)" },
        { "collision", "offsetx=8", "", "layer 'collision' has offset (8, 0)" },
        { "hills", "offsetx=4", "", "layer 'hills' has offset (4, 0), its groups' included; a layer is drawn on the map's grid of 8x8-pixel tiles, so give it an offset of whole tiles." },
        { "hills", "offsety=-12", "", "layer 'hills' has offset (0, -12)" },
    };

    [Theory]
    [MemberData(nameof(MovedWorldLayers))]
    public void Load_refuses_a_layer_of_the_world_that_moves_or_hides_at_that_layer(string name, string own, string ofGroup, string expected)
    {
        foreach (var json in new[] { true, false })
        {
            string Layer(string layer) => Tiles(json, layer, "1,1,1,1", layer == name ? own : "");
            var path = WriteMap(json, "", Group(json, "all", ofGroup, Layer("hills"), Layer("scene"), Layer("collision")));

            var error = DiagnosticAssert.ThrowsInDocument(() => LogicalTiledMapImporter.Load(path), DiagnosticCodes.ResourceContentInvalid, path);

            Assert.Contains(expected, error.Message, StringComparison.Ordinal);
            var at = error.Diagnostics[0].Location;
            Assert.Equal(LineOf(path, json, name), at.Document!.PositionOf(at.Start).Line);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Load_refuses_an_object_layer_with_a_parallax_factor_and_adds_its_offset_to_its_objects(bool json)
    {
        string Map(string name, string ofLayer) => WriteMap(json, "",
            Tiles(json, "scene", "0,0,0,0"),
            Group(json, "things", "offsetx=16 parallaxy=1", Objects(json, name, ofLayer, 8, 4)), name);

        var moved = Map("actors", "offsety=-2.5");
        var spawn = Assert.Single(LogicalTiledMapImporter.Load(moved).ActorSpawnLayers["actors"]);
        Assert.Equal((24, 2), (spawn.X, spawn.Y));

        var path = Map("far", "parallaxx=0.5");
        var error = DiagnosticAssert.ThrowsInDocument(() => LogicalTiledMapImporter.Load(path), DiagnosticCodes.ResourceContentInvalid, path);
        Assert.Contains("object layer 'far' has parallax factor (0.5, 1), its groups' included, and its objects are places of the world; leave its factor at 1.", error.Message, StringComparison.Ordinal);
        var at = error.Diagnostics[0].Location;
        Assert.Equal(LineOf(path, json, "far"), at.Document!.PositionOf(at.Start).Line);
    }

    // A map of 2x3 tiles of 8 pixels whose world is its rows 1 and 2, with a layer behind the scene, a hidden one, and
    // one in front, which 'front' places.
    private static LogicalTiledMap Layered(LogicalTileLayer? front = null)
    {
        var geometry = new LogicalTiledMapGeometry(2, 3, 1, 1, worldY: 1, worldHeight: 2, streamY: 1, width: 2, height: 2, expandedWorldY: 1);
        var tileset = new LogicalTileset(1, "tiles", 8, 8, 16, 4, null, new Dictionary<int, WorldTileFlags>());
        return new LogicalTiledMap(
            [tileset],
            [
                new LogicalTileLayer(1, "back", [1, 1, 1, 1, 4, 0]),
                new LogicalTileLayer(2, "unseen", [9, 9, 9, 9, 9, 9]) { Visible = false },
                new LogicalTileLayer(3, "scene", [7, 7, 2, 0, 0, 0]),
                front ?? new LogicalTileLayer(4, "front", [0, 0, 0, 0, 3, 0]),
            ],
            scene: 2,
            new WorldTileFlags[4],
            geometry);
    }

    private static Dictionary<uint, int[]> Numbers(params uint[] blank) =>
        Enumerable.Range(1, 9).ToDictionary(gid => (uint)gid, gid => new[] { blank.Contains((uint)gid) ? 0 : gid });

    [Fact]
    public void A_cell_shows_the_front_visible_layer_that_has_a_tile_there_and_the_scene_only_in_the_world()
    {
        var map = Layered();

        Assert.Equal(new[] { 2, 1, 3, 0 }, map.Compose(Numbers()));
        Assert.Equal(new[] { 1, 1, 1, 1, 3, 0 }, map.Compose(Numbers(), around: true));
        Assert.True(map.HasOtherLayers);
        Assert.Equal(
            new (string?, uint?)[] { ("scene", 2), ("back", 1), ("front", 3), (null, null) },
            map.Shown().Select(shown => (shown?.Layer.Name, shown?.Gid)));
    }

    [Fact]
    public void A_blank_tile_shows_the_layer_behind_it()
    {
        Assert.Equal(new[] { 1, 1, 4, 0 }, Layered().Compose(Numbers(blank: [2, 3])));
    }

    [Fact]
    public void A_layers_offset_moves_its_tiles_by_whole_tiles()
    {
        var right = Layered(new LogicalTileLayer(4, "front", [0, 0, 0, 0, 3, 0]) { OffsetX = 8 });
        var up = Layered(new LogicalTileLayer(4, "front", [0, 0, 0, 0, 3, 0]) { OffsetY = -8 });

        Assert.Equal(new[] { 2, 1, 4, 3 }, right.Compose(Numbers()));
        Assert.Equal(new[] { 3, 1, 4, 0 }, up.Compose(Numbers()));
        Assert.Equal(new[] { 1, 1, 3, 1, 4, 0 }, up.Compose(Numbers(), around: true));
    }

    [Fact]
    public void The_tiles_a_map_draws_and_weighs_are_those_of_its_visible_layers()
    {
        var map = Layered();

        Assert.Equal(new uint[] { 1, 2, 3, 4 }, map.ShownGids());
        Assert.Equal(
            new[] { ("back", 0, 0, 1u), ("back", 1, 0, 1u), ("back", 0, 1, 1u), ("back", 1, 1, 1u), ("back", 0, 2, 4u), ("scene", 0, 1, 2u), ("front", 0, 2, 3u) },
            map.DrawnTiles().Select(tile => (tile.Layer.Name, tile.X, tile.Y, tile.Gid)));
        Assert.Equal(
            new Dictionary<uint, int> { [1] = 5, [4] = 1, [3] = 2, [2] = 1 },
            map.PlacementWeights(TiledBackgroundAnimationPlan.Create(map)));
    }

    [Fact]
    public void A_world_pack_metatile_is_the_tiles_of_the_visible_layers_from_the_back()
    {
        var geometry = new LogicalTiledMapGeometry(3, 1, 1, 1, worldY: 0, worldHeight: 1, streamY: 0, width: 3, height: 1, expandedWorldY: 0);
        var tileset = new LogicalTileset(1, "tiles", 8, 8, 16, 4, null, new Dictionary<int, WorldTileFlags>());
        var map = new LogicalTiledMap(
            [tileset],
            [
                new LogicalTileLayer(1, "back", [1, 1, 1]),
                new LogicalTileLayer(2, "scene", [2, 2, 2]),
                new LogicalTileLayer(3, "unseen", [5, 0, 0]) { Visible = false },
                new LogicalTileLayer(4, "front", [3, 0, 0]),
            ],
            scene: 1,
            new WorldTileFlags[3],
            geometry);

        var plan = TiledWorldPackPlan.Create(map);

        Assert.Equal(new ushort[] { 1, 0, 0 }, plan.VisualIds);
        Assert.Equal(
            new[] { new[] { 0, 1, -1 }, [0, 1, 2] },
            plan.VisualMetatiles.Select(metatile => metatile.Tiles.Select(tile => tile.LocalTileId).ToArray()));
        Assert.Equal(new[] { 1, 2 }, plan.VisualMetatiles.Select(metatile => metatile.Front.LocalTileId));
    }

    [Fact]
    public void An_animated_tile_in_front_of_the_scene_is_a_placement_of_another_layer()
    {
        File.WriteAllText(Path.Combine(directory, "animated.tsj"), """
            {
              "type": "tileset", "name": "animated", "tilewidth": 8, "tileheight": 8, "tilecount": 3, "columns": 3,
              "tiles": [ { "id": 0, "animation": [ { "tileid": 1, "duration": 100 }, { "tileid": 2, "duration": 100 } ] } ]
            }
            """);
        var path = Path.Combine(directory, "front.tmj");
        File.WriteAllText(path, """
            {
              "type": "map", "orientation": "orthogonal", "infinite": false,
              "width": 3, "height": 1, "tilewidth": 8, "tileheight": 8,
              "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
              "tilesets": [ { "firstgid": 1, "source": "animated.tsj" } ],
              "layers": [
                { "type": "tilelayer", "name": "scene", "width": 3, "height": 1, "data": [2, 1, 1] },
                { "type": "tilelayer", "name": "front", "width": 3, "height": 1, "data": [1, 0, 3] },
                { "type": "tilelayer", "name": "unseen", "visible": false, "width": 3, "height": 1, "data": [0, 2, 1] }
              ]
            }
            """);

        var animations = TiledBackgroundAnimationPlan.Create(LogicalTiledMapImporter.Load(path));

        Assert.Equal(
            new[] { new TiledAnimationPlacement(0, 0, 0, OfOtherLayer: true), new TiledAnimationPlacement(0, 1, 0, OfOtherLayer: false) },
            animations.Placements);
    }

    // The line of the layer called name, from 0: each layer of a written map starts a line.
    private static int LineOf(string path, bool json, string name) =>
        Array.FindIndex(File.ReadAllLines(path), line => line.TrimStart().StartsWith(json ? $$"""{ "name": "{{name}}",""" : $"<{(name is "actors" or "far" ? "objectgroup" : "layer")} name=\"{name}\"", StringComparison.Ordinal));

    // A map of 2x2 tiles of 8 pixels with the given layers, as a TMJ or a TMX file; settings are 'name=value' pairs.
    private string WriteMap(bool json, string settings, params string[] layers) => WriteMapNamed(json, settings, "level", layers);

    private string WriteMap(bool json, string settings, string first, string second, string name) => WriteMapNamed(json, settings, name, first, second);

    private string WriteMapNamed(bool json, string settings, string name, params string[] layers)
    {
        var path = Path.Combine(directory, name + (json ? ".tmj" : ".tmx"));
        File.WriteAllText(path, json
            ? $$"""
              { "type": "map", "orientation": "orthogonal", "infinite": false, "width": 2, "height": 2, "tilewidth": 8, "tileheight": 8,{{Settings(true, settings)}}
                "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
                "tilesets": [ { "firstgid": 1, "name": "tiles", "tilewidth": 8, "tileheight": 8, "tilecount": 16, "columns": 4 } ],
                "layers": [
              {{string.Join(",\n", layers)}}
                ]
              }
              """
            : $"""
              <map orientation="orthogonal" width="2" height="2" tilewidth="8" tileheight="8" infinite="0"{Settings(false, settings)}>
                <properties><property name="retrosharpStreamY" type="int" value="0"/></properties>
                <tileset firstgid="1" name="tiles" tilewidth="8" tileheight="8" tilecount="16" columns="4"/>
              {string.Join("\n", layers)}
              </map>
              """);
        return path;
    }

    private static string Settings(bool json, string settings) =>
        string.Concat(settings.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(setting => setting.Split('=')).Select(pair =>
            json ? $""" "{pair[0]}": {pair[1]},""" : $" {pair[0]}=\"{(pair[1] == "false" ? "0" : pair[1])}\""));

    private static string Tiles(bool json, string name, string gids, string settings = "") => json
        ? $$"""{ "name": "{{name}}",{{Settings(true, settings)}} "type": "tilelayer", "width": 2, "height": 2, "data": [{{gids}}] }"""
        : $"""<layer name="{name}"{Settings(false, settings)} width="2" height="2"><data encoding="csv">{gids}</data></layer>""";

    private static string Group(bool json, string name, string settings, params string[] layers) => json
        ? $$"""{ "name": "{{name}} group",{{Settings(true, settings)}} "type": "group", "layers": [{{"\n" + string.Join(",\n", layers) + "\n"}}] }"""
        : $"<group name=\"{name} group\"{Settings(false, settings)}>\n{string.Join("\n", layers)}\n</group>";

    private static string Objects(bool json, string name, string settings, int x, int y) => json
        ? $$"""{ "name": "{{name}}",{{Settings(true, settings)}} "type": "objectgroup", "objects": [ { "id": 1, "type": "Crawler", "x": {{x}}, "y": {{y}} } ] }"""
        : $"""<objectgroup name="{name}"{Settings(false, settings)}><object id="1" type="Crawler" x="{x}" y="{y}"/></objectgroup>""";
}
