namespace RetroSharp.Sdk.Portable2D.Tiled;

using System.Text.Json;
using System.Xml.Linq;
using RetroSharp.Core;

// Reads the string custom properties that name tileset tiles and the tile a collectible shows once
// collected (#1444): 'name' gives a tile a name the game's Tiled data can refer to, and 'collected', on a
// tile of a kind the game collects with Scene.Collect, names the tile of the same tileset its cell shows
// afterwards. The importer resolves the names; this only collects them by local tile id. A value that is
// not a string, or is blank, names nothing and is left out: a game that never collects may use these
// property names for its own data, and a game that collects is told by WorldCollectibles when a
// collectible's 'collected' names no tile of its tileset.
internal static class TiledTileNames
{
    internal const string NameProperty = "name";
    internal const string CollectedProperty = "collected";

    public static IReadOnlyDictionary<int, string> ReadJson(JsonAt root, string propertyName, out IReadOnlyDictionary<int, SourceSpan> locations)
    {
        var result = new Dictionary<int, string>();
        var at = new Dictionary<int, SourceSpan>();
        locations = at;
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
                    || name.Element.GetString() != propertyName || !property.TryGetProperty("value", out var value))
                {
                    continue;
                }

                if (tile.TryGetProperty("id", out var idValue) && idValue.Element.TryGetInt32(out var id))
                {
                    if (value.Kind == JsonValueKind.String && Named(value.Element.GetString()) is { } text)
                    {
                        result[id] = text;
                    }

                    at[id] = value.Span;
                }
            }
        }

        return result;
    }

    public static IReadOnlyDictionary<int, string> ReadXml(XElement root, TiledFile file, string propertyName, out IReadOnlyDictionary<int, SourceSpan> locations)
    {
        var result = new Dictionary<int, string>();
        var at = new Dictionary<int, SourceSpan>();
        locations = at;
        foreach (var tile in root.Elements("tile"))
        {
            foreach (var property in tile.Element("properties")?.Elements("property") ?? [])
            {
                if (property.Attribute("name")?.Value != propertyName)
                {
                    continue;
                }

                if (int.TryParse(tile.Attribute("id")?.Value, out var id))
                {
                    if (property.Attribute("type")?.Value is null or "string"
                        && Named(property.Attribute("value")?.Value ?? property.Value) is { } text)
                    {
                        result[id] = text;
                    }

                    at[id] = file.At(property);
                }
            }
        }

        return result;
    }

    private static string? Named(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
