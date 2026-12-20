namespace RetroSharp.Sdk.Portable2D.Tiled;

using System.Text.Json;
using System.Xml.Linq;
using RetroSharp.Core;

// Reads which tileset tiles a scene remembers (#3329): a bool custom property named 'remembered', true on a tile whose
// cells keep, when their scene is activated again, the tile SetTile last drew there, or stay taken once Collect took
// them (#3480). A value that is not a bool stops the build; false marks nothing.
internal static class TiledRememberedTiles
{
    internal const string PropertyName = "remembered";

    public static IReadOnlySet<int> ReadJson(JsonAt root, string tilesetName)
    {
        var result = new HashSet<int>();
        if (!root.TryGetProperty("tiles", out var tiles) || tiles.Kind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var tile in tiles.Items())
        {
            if (!tile.TryGetProperty("properties", out var properties) || properties.Kind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var property in properties.Items())
            {
                if (!property.TryGetProperty("name", out var name) || name.Kind != JsonValueKind.String
                    || name.Element.GetString() != PropertyName || !property.TryGetProperty("value", out var value))
                {
                    continue;
                }

                var id = tile.TryGetProperty("id", out var idValue) && idValue.Element.TryGetInt32(out var parsed) ? parsed : -1;
                if (value.Kind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    throw NotABool(value.File, value.Span, tilesetName, id);
                }

                if (value.Kind == JsonValueKind.True)
                {
                    result.Add(id);
                }
            }
        }

        return result;
    }

    public static IReadOnlySet<int> ReadXml(XElement root, TiledFile file, string tilesetName)
    {
        var result = new HashSet<int>();
        foreach (var tile in root.Elements("tile"))
        {
            foreach (var property in tile.Element("properties")?.Elements("property") ?? [])
            {
                if (property.Attribute("name")?.Value != PropertyName)
                {
                    continue;
                }

                var id = int.TryParse(tile.Attribute("id")?.Value, out var parsed) ? parsed : -1;
                var value = property.Attribute("value")?.Value ?? property.Value;
                if (property.Attribute("type")?.Value != "bool" || value is not ("true" or "false"))
                {
                    throw NotABool(file, file.At(property), tilesetName, id);
                }

                if (value == "true")
                {
                    result.Add(id);
                }
            }
        }

        return result;
    }

    private static CompilerDiagnosticException NotABool(TiledFile file, SourceSpan at, string tilesetName, int id) =>
        file.Error(at, $"{file.Subject} tileset '{tilesetName}' tile {id} has a '{PropertyName}' property that is not a bool; make it a bool property, true on a tile whose cells keep what {WorldTileChanges.Call} draws there, or stay taken once Scene.Collect takes them, when their scene is activated again.");
}
