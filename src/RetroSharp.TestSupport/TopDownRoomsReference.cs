namespace RetroSharp.TestSupport;

using System.Text.Json.Nodes;

/// <summary>
/// samples/top-down-rooms as the tests that check where a changed cell shows see it: their oracle for the open chest
/// Scene.SetTile draws is a cell of the same scene that places it, which the sample's own maps do not (#3332), so each
/// copy places the open chest at its cell (1, 1), inside the walls, the cell those tests read it from.
/// </summary>
internal static class TopDownRoomsReference
{
    /// <summary>The open chest's gid in the sample's maps: tile 3 of rooms.tsj, named 'chest-open'.</summary>
    public const int OpenChestGid = 4;

    /// <summary>Copies the sample's assets flat into <paramref name="directory"/>, each map with the open chest at its cell (1, 1).</summary>
    public static void CopyTo(string directory)
    {
        var source = TestRepository.Path("samples/top-down-rooms/assets");
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(directory, Path.GetFileName(file));
            if (Path.GetExtension(file) == ".tmj")
            {
                var map = JsonNode.Parse(File.ReadAllText(file))!;
                foreach (var tileset in map["tilesets"]?.AsArray() ?? [])
                {
                    if (tileset?["source"]?.GetValue<string>() is string tilesetSource)
                    {
                        tileset["source"] = Path.GetFileName(tilesetSource);
                    }
                }

                PlaceOpenChest(map);
                File.WriteAllText(target, map.ToJsonString());
            }
            else
            {
                File.Copy(file, target, overwrite: true);
            }
        }
    }

    /// <summary>Places the open chest at cell (1, 1) of the scene layer of <paramref name="map"/>, one of the sample's maps.</summary>
    public static void PlaceOpenChest(JsonNode map)
    {
        var scene = map["layers"]!.AsArray().Single(layer => (string?)layer!["name"] == "scene")!;
        scene["data"]![(int)scene["width"]! + 1] = OpenChestGid;
    }
}
