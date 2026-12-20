namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;
using Xunit;

/// <summary>
/// Game-defined tile kinds in Tiled (#1442): a tileset tile names its kind with a string property 'kind',
/// and the importer writes the kind's position in the game's TileKind members into bits 3..7 of each world
/// cell's flags, beside the collision flags. A name the game does not declare, or any kind in a game that
/// declares none, stops the import with a message that names the map, the tileset, the tile and the kinds.
/// </summary>
public sealed class TiledTileKindImportTests : IDisposable
{
    private static readonly string[] Kinds = ["None", "Mud", "Wind"];

    private readonly string directory = Path.Combine(Path.GetTempPath(), "retrosharp-tile-kinds-" + Guid.NewGuid().ToString("N"));

    public TiledTileKindImportTests() => Directory.CreateDirectory(directory);

    public void Dispose() => Directory.Delete(directory, recursive: true);

    [Fact]
    public void Each_world_cell_carries_its_tile_kind_beside_its_collision_flags()
    {
        // Tile 0 is Wind, tile 1 solid Mud, tile 2 solid ground with no kind.
        var map = LogicalTiledMapImporter.Load(WriteMap(JsonTileset(("Wind", false), ("Mud", true), (null, true)), [1, 2, 3, 0]), Kinds);

        Assert.Equal(
            new[]
            {
                (WorldTileFlags)(2 << WorldTileKinds.Shift),
                WorldTileFlags.Solid | (WorldTileFlags)(1 << WorldTileKinds.Shift),
                WorldTileFlags.Solid,
                WorldTileFlags.Empty,
            },
            map.WorldFlags);
    }

    [Fact]
    public void A_tsx_tileset_names_kinds_as_a_tsj_one_does()
    {
        var tsx = Path.Combine(directory, "kinds.tsx");
        File.WriteAllText(tsx, """
            <?xml version="1.0" encoding="UTF-8"?>
            <tileset name="kinds" tilewidth="8" tileheight="8" tilecount="3" columns="3">
             <tile id="0"><properties><property name="kind" value="Wind"/></properties></tile>
             <tile id="1"><properties><property name="kind" type="string" value="Mud"/><property name="retrosharpCollision" value="Solid"/></properties></tile>
             <tile id="2"><properties><property name="retrosharpCollision" value="Solid"/></properties></tile>
            </tileset>
            """);

        var fromTsx = LogicalTiledMapImporter.Load(WriteMap("""{ "firstgid": 1, "source": "kinds.tsx" }""", [1, 2, 3, 0]), Kinds);
        var fromTsj = LogicalTiledMapImporter.Load(WriteMap(JsonTileset(("Wind", false), ("Mud", true), (null, true)), [1, 2, 3, 0], "inline.tmj"), Kinds);

        Assert.Equal(fromTsj.WorldFlags, fromTsx.WorldFlags);
    }

    [Fact]
    public void A_collision_layer_gives_the_flags_and_the_world_layer_the_kind()
    {
        var path = WriteMap(JsonTileset(("Wind", false), ("Mud", true), (null, true)), [1, 2, 3, 0], collision: [1, 0, 0, 2]);

        var map = LogicalTiledMapImporter.Load(path, Kinds);

        Assert.Equal(
            new[]
            {
                WorldTileFlags.Solid | (WorldTileFlags)(2 << WorldTileKinds.Shift),
                (WorldTileFlags)(1 << WorldTileKinds.Shift),
                WorldTileFlags.Empty,
                WorldTileFlags.Hazard,
            },
            map.WorldFlags);
    }

    [Fact]
    public void Without_the_game_kinds_the_import_leaves_the_flags_alone()
    {
        var map = LogicalTiledMapImporter.Load(WriteMap(JsonTileset(("Wind", false), ("Mud", true), (null, true)), [1, 2, 3, 0]));

        Assert.Equal(new[] { WorldTileFlags.Empty, WorldTileFlags.Solid, WorldTileFlags.Solid, WorldTileFlags.Empty }, map.WorldFlags);
    }

    [Fact]
    public void A_kind_the_game_does_not_declare_stops_the_import()
    {
        var path = WriteMap(JsonTileset(("Wind", false), ("Lava", true)), [1, 2, 0, 0]);

        var error = Assert.Throws<CompilerDiagnosticException>(() => LogicalTiledMapImporter.Load(path, Kinds));

        Assert.Equal(
            "Tiled map 'level.tmj' tileset 'kinds' tile 1 names tile kind 'Lava', which enum TileKind does not declare; its kinds are Mud, Wind.",
            error.Message);
    }

    [Fact]
    public void A_kind_in_a_game_that_declares_none_stops_the_import()
    {
        var path = WriteMap(JsonTileset(("Mud", true)), [0, 1, 0, 0]);

        var error = Assert.Throws<CompilerDiagnosticException>(() => LogicalTiledMapImporter.Load(path, []));

        Assert.Equal(
            "Tiled map 'level.tmj' tileset 'kinds' tile 0 names tile kind 'Mud', but the game declares no tile kinds; declare them as 'enum TileKind { None, Mud }', or remove the tile's 'kind' property.",
            error.Message);
    }

    [Fact]
    public void A_kind_that_is_not_a_name_stops_the_import()
    {
        var path = WriteMap("""
            { "firstgid": 1, "name": "kinds", "tilewidth": 8, "tileheight": 8, "tilecount": 1, "columns": 1,
              "tiles": [ { "id": 0, "properties": [ { "name": "kind", "type": "int", "value": 3 } ] } ] }
            """, [1, 0, 0, 0]);

        var error = Assert.Throws<CompilerDiagnosticException>(() => LogicalTiledMapImporter.Load(path, Kinds));

        Assert.Contains("tileset 'kinds' tile 0 has a 'kind' property that is not the name of a tile kind", error.Message, StringComparison.Ordinal);
    }

    // A scene's remembered cells (#3329) are those whose tile carries the bool 'remembered', true, in a tsx tileset as
    // in a tsj one; a collectible's, whose kind names a 'collected' replacement, carry that kind (#3480) and the
    // name of that replacement (#4307), and another tile's kind is not a collectible's.
    [Fact]
    public void A_scene_remembers_the_cells_of_tiles_marked_remembered_in_a_tsx_or_a_tsj_tileset()
    {
        File.WriteAllText(Path.Combine(directory, "kept.tsx"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <tileset name="kept" tilewidth="8" tileheight="8" tilecount="3" columns="3">
             <tile id="0"><properties><property name="remembered" type="bool" value="true"/><property name="kind" value="Chest"/></properties></tile>
             <tile id="1"><properties><property name="remembered" type="bool" value="false"/><property name="name" value="floor"/></properties></tile>
             <tile id="2"><properties><property name="remembered" type="bool" value="true"/><property name="kind" value="Coin"/><property name="collected" value="floor"/></properties></tile>
            </tileset>
            """);
        const string tsj = """
            { "firstgid": 1, "name": "kept", "tilewidth": 8, "tileheight": 8, "tilecount": 3, "columns": 3,
              "tiles": [ { "id": 0, "properties": [ { "name": "remembered", "type": "bool", "value": true }, { "name": "kind", "type": "string", "value": "Chest" } ] },
                         { "id": 1, "properties": [ { "name": "remembered", "type": "bool", "value": false }, { "name": "name", "type": "string", "value": "floor" } ] },
                         { "id": 2, "properties": [ { "name": "remembered", "type": "bool", "value": true }, { "name": "kind", "type": "string", "value": "Coin" },
                                                    { "name": "collected", "type": "string", "value": "floor" } ] } ] }
            """;

        var fromTsx = LogicalTiledMapImporter.Load(WriteMap("""{ "firstgid": 1, "source": "kept.tsx" }""", [2, 1, 3, 1]));
        var fromTsj = LogicalTiledMapImporter.Load(WriteMap(tsj, [2, 1, 3, 1], "inline.tmj"));

        Assert.Equal([(1, 0, null, null), (0, 1, "Coin", "floor"), (1, 1, null, null)], fromTsx.RememberedCells);
        Assert.Equal(fromTsx.RememberedCells, fromTsj.RememberedCells);
    }

    [Fact]
    public void A_remembered_mark_that_is_not_a_bool_stops_the_import()
    {
        var path = WriteMap("""
            { "firstgid": 1, "name": "kept", "tilewidth": 8, "tileheight": 8, "tilecount": 1, "columns": 1,
              "tiles": [ { "id": 0, "properties": [ { "name": "remembered", "type": "string", "value": "yes" } ] } ] }
            """, [1, 0, 0, 0]);

        var error = Assert.Throws<CompilerDiagnosticException>(() => LogicalTiledMapImporter.Load(path));

        Assert.Contains("tileset 'kept' tile 0 has a 'remembered' property that is not a bool", error.Message, StringComparison.Ordinal);
    }

    // A tsx property's type, not its text, makes it a bool.
    [Fact]
    public void A_remembered_mark_of_a_tsx_tileset_that_is_a_string_stops_the_import()
    {
        File.WriteAllText(Path.Combine(directory, "text.tsx"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <tileset name="text" tilewidth="8" tileheight="8" tilecount="1" columns="1">
             <tile id="0"><properties><property name="remembered" type="string" value="true"/></properties></tile>
            </tileset>
            """);

        var error = Assert.Throws<CompilerDiagnosticException>(() => LogicalTiledMapImporter.Load(WriteMap("""{ "firstgid": 1, "source": "text.tsx" }""", [1, 0, 0, 0])));

        Assert.Contains("tileset 'text' tile 0 has a 'remembered' property that is not a bool", error.Message, StringComparison.Ordinal);
    }

    // A tileset of one tile per entry: its kind, or none, and whether it is solid.
    private static string JsonTileset(params (string? Kind, bool Solid)[] tiles)
    {
        var entries = tiles.Select((tile, id) =>
        {
            var properties = new List<string>();
            if (tile.Kind is not null)
            {
                properties.Add($$"""{ "name": "kind", "type": "string", "value": "{{tile.Kind}}" }""");
            }

            if (tile.Solid)
            {
                properties.Add("""{ "name": "retrosharpCollision", "type": "string", "value": "Solid" }""");
            }

            return $$"""{ "id": {{id}}, "properties": [{{string.Join(", ", properties)}}] }""";
        });
        return $$"""
            { "firstgid": 1, "name": "kinds", "tilewidth": 8, "tileheight": 8, "tilecount": {{tiles.Length}}, "columns": {{tiles.Length}},
              "tiles": [{{string.Join(", ", entries)}}] }
            """;
    }

    // A 2x2 map of 8 px tiles over one tileset, its world layer, and a collision layer when given.
    private string WriteMap(string tileset, int[] world, string name = "level.tmj", int[]? collision = null)
    {
        var path = Path.Combine(directory, name);
        var collisionLayer = collision is null
            ? ""
            : $$""", { "type": "tilelayer", "name": "collision", "width": 2, "height": 2, "data": [{{string.Join(", ", collision)}}] }""";
        File.WriteAllText(path, $$"""
            {
              "type": "map",
              "orientation": "orthogonal",
              "infinite": false,
              "width": 2,
              "height": 2,
              "tilewidth": 8,
              "tileheight": 8,
              "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
              "tilesets": [ {{tileset}} ],
              "layers": [
                { "type": "tilelayer", "name": "scene", "width": 2, "height": 2, "data": [{{string.Join(", ", world)}}] }{{collisionLayer}}
              ]
            }
            """);
        return path;
    }
}
