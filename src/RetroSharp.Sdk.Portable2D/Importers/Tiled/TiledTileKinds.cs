namespace RetroSharp.Sdk.Portable2D.Tiled;

using System.Text.Json;
using System.Xml.Linq;
using RetroSharp.Core;

// Reads the game-defined tile kind of each tileset tile (#1442): a string custom property named
// 'kind' that names a member of the game's enum TileKind. The importer resolves the names; this
// only collects them by local tile id.
internal static class TiledTileKinds
{
    internal const string PropertyName = "kind";

    public static IReadOnlyDictionary<int, string> ReadJson(JsonAt root, string tilesetName, out IReadOnlyDictionary<int, SourceSpan> locations)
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
                    || name.Element.GetString() != PropertyName || !property.TryGetProperty("value", out var value))
                {
                    continue;
                }

                var id = tile.TryGetProperty("id", out var idValue) && idValue.Element.TryGetInt32(out var parsed) ? parsed : -1;
                result[id] = value.Kind == JsonValueKind.String
                    ? Checked(value.Element.GetString(), value.File, value.Span, tilesetName, id)
                    : throw NotAName(value.File, value.Span, tilesetName, id);
                at[id] = value.Span;
            }
        }

        return result;
    }

    public static IReadOnlyDictionary<int, string> ReadXml(XElement root, TiledFile file, string tilesetName, out IReadOnlyDictionary<int, SourceSpan> locations)
    {
        var result = new Dictionary<int, string>();
        var at = new Dictionary<int, SourceSpan>();
        locations = at;
        foreach (var tile in root.Elements("tile"))
        {
            foreach (var property in tile.Element("properties")?.Elements("property") ?? [])
            {
                if (property.Attribute("name")?.Value != PropertyName)
                {
                    continue;
                }

                var id = int.TryParse(tile.Attribute("id")?.Value, out var parsed) ? parsed : -1;
                var type = property.Attribute("type")?.Value;
                if (type is not null and not "string")
                {
                    throw NotAName(file, file.At(property), tilesetName, id);
                }

                result[id] = Checked(property.Attribute("value")?.Value ?? property.Value, file, file.At(property), tilesetName, id);
                at[id] = file.At(property);
            }
        }

        return result;
    }

    private static string Checked(string? name, TiledFile file, SourceSpan at, string tilesetName, int id) =>
        string.IsNullOrWhiteSpace(name) ? throw NotAName(file, at, tilesetName, id) : name.Trim();

    private static CompilerDiagnosticException NotAName(TiledFile file, SourceSpan at, string tilesetName, int id) =>
        file.Error(at, $"{file.Subject} tileset '{tilesetName}' tile {id} has a '{PropertyName}' property that is not the name of a tile kind; give it a string naming a member of the game's enum TileKind.");
}
