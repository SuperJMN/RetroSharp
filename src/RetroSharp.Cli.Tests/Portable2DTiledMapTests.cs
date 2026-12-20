namespace RetroSharp.Cli.Tests;

using System.Text.Json;
using System.Text.Json.Nodes;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using Xunit;

// Portable2D's plugin reads a map as the JSON its compile-time assembly's reader writes (#3567). The reader and the
// plugin agree in every real build, so only a reading edited here shows that a field one side names and the other does
// not fails the reading instead of leaving a default.
public sealed class Portable2DTiledMapTests : IDisposable
{
    private static readonly SdkPluginSymbol Room = new(SdkPluginSymbolKind.Global, "Room", "", () => throw new NotSupportedException());

    private readonly DirectoryInfo workspace = Directory.CreateTempSubdirectory("retrosharp-tiled-reading-");

    public void Dispose() => workspace.Delete(recursive: true);

    [Fact]
    public void A_field_the_reader_leaves_out_fails_the_reading()
    {
        var reading = Reading("samples/actor-framework/assets/maps/actors.tmj");

        Assert.True(reading.Remove("StreamRow"));
        Assert.Throws<JsonException>(() => Read(reading));
    }

    [Fact]
    public void A_field_the_plugin_does_not_name_fails_the_reading()
    {
        var reading = Reading("samples/actor-framework/assets/maps/actors.tmj");
        reading["StreamY"] = 0;

        Assert.Throws<JsonException>(() => Read(reading));
    }

    // A .tmx map may write a rotation JSON has no number for, which reaches the plugin as the importer read it.
    [Fact]
    public void A_rotation_that_is_not_a_number_reaches_the_plugin()
    {
        foreach (var file in new[] { "room.tmx", "tiles.tsx", "tiles.png" })
            File.Copy(TestRepository.File($"samples/shared/managed-world/{file}"), Path.Combine(workspace.FullName, file));
        var room = Path.Combine(workspace.FullName, "room.tmx");
        File.WriteAllText(room, File.ReadAllText(room).Replace("</map>",
            """<objectgroup name="decor"><object id="90" type="Decor" x="16" y="16" width="8" height="8" rotation="NaN"/></objectgroup></map>""",
            StringComparison.Ordinal));

        var map = Read(JsonNode.Parse(new SdkPluginTiledMapReader("gb", []).Read(Portable2DIds.WorldAssetResourceId, "room.tmx", room, text: null).GetRawText())!.AsObject());

        Assert.True(double.IsNaN(Assert.Single(map.ObjectLayers["decor"]).Rotation));
    }

    // The host places a scene's tile changes on its map by what the importer read (#4280): the layer it draws the scene
    // from, as the map spells it, the row its slice starts at, and each named tile's global id, by its trimmed name.
    [Fact]
    public void The_reading_places_the_scene_on_its_map_as_the_importer_read_it()
    {
        foreach (var file in new[] { "room.tmx", "tiles.tsx", "tiles.png" })
            File.Copy(TestRepository.File($"samples/shared/managed-world/{file}"), Path.Combine(workspace.FullName, file));
        var room = Path.Combine(workspace.FullName, "room.tmx");
        File.WriteAllText(room, File.ReadAllText(room)
            .Replace("""<layer name="scene" """, """<layer name="Scene" """, StringComparison.Ordinal)
            .Replace("</properties>", """<property name="retrosharpSceneY" type="int" value="3" /></properties>""", StringComparison.Ordinal));
        var tiles = Path.Combine(workspace.FullName, "tiles.tsx");
        File.WriteAllText(tiles, File.ReadAllText(tiles)
            .Replace("""<tile id="1"><properties>""", """<tile id="0"><properties><property name="name" value=" floor "/></properties></tile><tile id="1"><properties><property name="name" value="wall"/>""", StringComparison.Ordinal));

        var map = Read(JsonNode.Parse(new SdkPluginTiledMapReader("gb", []).Read(Portable2DIds.WorldAssetResourceId, "room.tmx", room, text: null).GetRawText())!.AsObject());

        Assert.Equal(("Scene", 3), (map.SceneLayer, map.FirstRow));
        Assert.Equal(new Dictionary<string, int> { ["floor"] = 1, ["wall"] = 2 }, map.NamedTiles);
    }

    // A game's AI bundle draws its scenes with the art the target's build reads (#4464): each image a tileset names, by
    // that name, and the file the target reads for it, its variant when it has one, the Game Gear's by its family's.
    [Theory]
    [InlineData("gb", "world.png")]
    [InlineData("sms", "world.sms.png")]
    [InlineData("gg", "world.sms.png")]
    public void The_reading_gives_each_tileset_image_as_the_target_reads_it(string target, string read)
    {
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "maps"));
        Directory.CreateDirectory(Path.Combine(workspace.FullName, "tilesets"));
        File.Copy(TestRepository.File("samples/shared/emberwick/assets/maps/world.tmj"), Path.Combine(workspace.FullName, "maps", "world.tmj"));
        foreach (var file in new[] { "world.tsj", "world.png", "world.sms.png" })
            File.Copy(TestRepository.File($"samples/shared/emberwick/assets/tilesets/{file}"), Path.Combine(workspace.FullName, "tilesets", file));
        var world = Path.Combine(workspace.FullName, "maps", "world.tmj");

        var map = Read(JsonNode.Parse(new SdkPluginTiledMapReader(target, []).Read(Portable2DIds.WorldAssetResourceId, "world.tmj", world, text: null).GetRawText())!.AsObject());

        var tilesets = Path.Combine(workspace.FullName, "tilesets");
        Assert.Equal([new Portable2DTilesetImage("world.png", Path.Combine(tilesets, "world.png"), Path.Combine(tilesets, read))], map.Images);
    }

    private static JsonObject Reading(string map) =>
        JsonNode.Parse(new SdkPluginTiledMapReader("gb", []).Read(Portable2DIds.WorldAssetResourceId, Path.GetFileName(map), TestRepository.File(map), text: null).GetRawText())!.AsObject();

    private static Portable2DTiledMap Read(JsonObject reading) =>
        Portable2DTiledMap.Read(Analysis(JsonSerializer.SerializeToElement(reading)), Room);

    private static SdkPluginProgramAnalysis Analysis(JsonElement reading) => new(
        () => throw new NotSupportedException(),
        (_, _) => { },
        (_, _) => { },
        (_, _, _, _) => { },
        (_, _) => 0,
        (_, _, _, _) => { },
        (_, _) => { },
        resource => resource == Room ? reading : throw new NotSupportedException(),
        _ => 0,
        (_, _) => { },
        (_, _) => { },
        (_, _) => { },
        _ => throw new NotSupportedException(),
        (_, _) => { },
        (_, _, _) => { },
        _ => throw new NotSupportedException());
}
