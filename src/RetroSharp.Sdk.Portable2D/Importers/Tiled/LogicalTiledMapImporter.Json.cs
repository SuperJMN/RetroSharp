using System.Text.Json;
using RetroSharp.Core;

namespace RetroSharp.Sdk.Portable2D.Tiled;

public static partial class LogicalTiledMapImporter
{
    private static TiledMapSource ReadJsonMap(TiledFile file)
    {
        var root = file.ParseJson();

        var tileLayers = new List<TiledTileLayer>();
        var objectLayers = new List<TiledObjectLayer>();
        if (root.TryGetProperty("layers", out var layers) && layers.Kind == JsonValueKind.Array)
        {
            foreach (var (layer, place) in EnumerateJsonLayers(layers, TiledLayerPlace.OfMap))
            {
                var type = JsonStringPropertyOrDefault(layer, "type", "");
                var name = JsonStringPropertyOrDefault(layer, "name", "<unnamed>");
                if (type == "tilelayer")
                {
                    tileLayers.Add(ReadJsonTileLayer(layer, tileLayers.Count + 1, place));
                }
                else if (type == "objectgroup")
                {
                    objectLayers.Add(ReadJsonObjectLayer(layer, name, place));
                }
            }
        }

        return new TiledMapSource(
            file,
            root.Span,
            JsonStringPropertyOrDefault(root, "type", "map"),
            JsonStringPropertyOrDefault(root, "orientation", ""),
            JsonBoolPropertyOrDefault(root, "infinite", false),
            JsonPositiveIntProperty(root, "width"),
            JsonPositiveIntProperty(root, "height"),
            JsonIntProperty(root, "tilewidth"),
            JsonIntProperty(root, "tileheight"),
            JsonStringPropertyOrDefault(root, "backgroundcolor", ""),
            root.TryGetProperty("backgroundcolor", out var backgroundColor) ? backgroundColor.Span : root.Span,
            ReadJsonProperties(root),
            ReadJsonTilesets(root, file),
            tileLayers,
            objectLayers,
            (JsonNumberPropertyOrDefault(root, "parallaxoriginx", 0), JsonNumberPropertyOrDefault(root, "parallaxoriginy", 0)));
    }

    private static IReadOnlyList<LogicalTileset> ReadJsonTilesets(JsonAt root, TiledFile mapFile)
    {
        if (!root.TryGetProperty("tilesets", out var tilesets) || tilesets.Kind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new List<LogicalTileset>();
        var mapDirectory = Path.GetDirectoryName(mapFile.Source.Path) ?? Directory.GetCurrentDirectory();
        foreach (var tileset in tilesets.Items())
        {
            var firstGid = JsonPositiveIntProperty(tileset, "firstgid");
            var source = JsonStringPropertyOrDefault(tileset, "source", "");
            result.Add(string.IsNullOrWhiteSpace(source)
                ? TilesetFromJson(tileset, mapDirectory, firstGid)
                : LoadTilesetFile(Path.GetFullPath(Path.Combine(mapDirectory, source)), source, firstGid, mapFile, tileset.Span));
        }

        return result.OrderBy(tileset => tileset.FirstGid).ToArray();
    }

    // Every layer that is not a group, in Tiled's order, with what it and the groups around it say of its place.
    private static IEnumerable<(JsonAt Layer, TiledLayerPlace Place)> EnumerateJsonLayers(JsonAt layers, TiledLayerPlace group)
    {
        foreach (var layer in layers.Items())
        {
            var place = new TiledLayerPlace(
                JsonBoolPropertyOrDefault(layer, "visible", true),
                JsonNumberPropertyOrDefault(layer, "offsetx", 0),
                JsonNumberPropertyOrDefault(layer, "offsety", 0),
                JsonNumberPropertyOrDefault(layer, "parallaxx", 1),
                JsonNumberPropertyOrDefault(layer, "parallaxy", 1)).Within(group);
            if (JsonStringPropertyOrDefault(layer, "type", "") == "group" &&
                layer.TryGetProperty("layers", out var childLayers) &&
                childLayers.Kind == JsonValueKind.Array)
            {
                foreach (var child in EnumerateJsonLayers(childLayers, place))
                {
                    yield return child;
                }
            }
            else
            {
                yield return (layer, place);
            }
        }
    }

    private static TiledTileLayer ReadJsonTileLayer(JsonAt layer, int position, TiledLayerPlace place)
    {
        var layerName = JsonStringPropertyOrDefault(layer, "name", "<unnamed>");
        var width = JsonIntProperty(layer, "width");
        var height = JsonIntProperty(layer, "height");
        if (!layer.TryGetProperty("data", out var data) || data.Kind != JsonValueKind.Array)
        {
            throw layer.Error($"Tiled map '{layer.File.DisplayName}' layer '{layerName}' must use unencoded JSON array data.");
        }

        var values = new List<uint>();
        foreach (var element in data.Items())
        {
            if (!element.Element.TryGetUInt32(out var value))
            {
                throw element.Error($"Tiled map '{layer.File.DisplayName}' layer '{layerName}' contains a non-GID tile value.");
            }

            values.Add(value);
        }

        return new TiledTileLayer(JsonIntPropertyOrDefault(layer, "id", position), layerName, width, height, values.ToArray(), layer.Span, place);
    }

    private static TiledObjectLayer ReadJsonObjectLayer(JsonAt layer, string layerName, TiledLayerPlace place)
    {
        if (!layer.TryGetProperty("objects", out var objects) || objects.Kind != JsonValueKind.Array)
        {
            return new TiledObjectLayer(layerName, [], layer.Span, place);
        }

        var result = new List<TiledObject>();
        foreach (var obj in objects.Items())
        {
            var objectId = JsonIntPropertyOrDefault(obj, "id", result.Count + 1);
            result.Add(new TiledObject(
                objectId,
                JsonStringPropertyOrDefault(obj, "type", ""),
                JsonStringPropertyOrDefault(obj, "class", ""),
                JsonStringPropertyOrDefault(obj, "name", ""),
                JsonCoordinateProperty(obj, "x", layerName, objectId),
                JsonCoordinateProperty(obj, "y", layerName, objectId),
                JsonSizeProperty(obj, "width", layerName, objectId),
                JsonSizeProperty(obj, "height", layerName, objectId),
                obj.TryGetProperty("gid", out _),
                JsonSizeProperty(obj, "rotation", layerName, objectId),
                ReadJsonProperties(obj),
                obj.Span));
        }

        return new TiledObjectLayer(layerName, result, layer.Span, place);
    }

    private static IReadOnlyDictionary<string, string> ReadJsonProperties(JsonAt element)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!element.TryGetProperty("properties", out var properties) || properties.Kind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var property in properties.Items())
        {
            var name = JsonStringPropertyOrDefault(property, "name", "");
            if (string.IsNullOrEmpty(name) || !property.TryGetProperty("value", out var value))
            {
                continue;
            }

            result[name] = value.Kind switch
            {
                JsonValueKind.String => value.Element.GetString() ?? "",
                JsonValueKind.Number => value.Element.GetRawText(),
                JsonValueKind.True => bool.TrueString,
                JsonValueKind.False => bool.FalseString,
                _ => value.Element.GetRawText(),
            };
        }

        return result;
    }

    private static int JsonPositiveIntProperty(JsonAt element, string name)
    {
        var value = JsonIntProperty(element, name);
        if (value <= 0)
        {
            throw PropertyError(element, name, $"Tiled map '{element.File.DisplayName}' property '{name}' must be positive.");
        }

        return value;
    }

    private static int JsonIntProperty(JsonAt element, string name)
    {
        if (!element.TryGetProperty(name, out var property) || property.Kind != JsonValueKind.Number || !property.Element.TryGetInt32(out var value))
        {
            throw PropertyError(element, name, $"Tiled map '{element.File.DisplayName}' property '{name}' must be an integer.");
        }

        return value;
    }

    // The property when the file has it, otherwise the object that should have it.
    private static CompilerDiagnosticException PropertyError(JsonAt element, string name, string message) =>
        (element.TryGetProperty(name, out var property) ? property : element).Error(message);

    private static int JsonIntPropertyOrDefault(JsonAt element, string name, int fallback)
    {
        return element.TryGetProperty(name, out var property) && property.Kind == JsonValueKind.Number && property.Element.TryGetInt32(out var value)
            ? value
            : fallback;
    }

    private static double JsonNumberPropertyOrDefault(JsonAt element, string name, double fallback)
    {
        return element.TryGetProperty(name, out var property) && property.Kind == JsonValueKind.Number && property.Element.TryGetDouble(out var value)
            ? value
            : fallback;
    }

    private static double JsonCoordinateProperty(JsonAt element, string name, string layerName, int objectId)
    {
        if (!element.TryGetProperty(name, out var property) || property.Kind != JsonValueKind.Number || !property.Element.TryGetDouble(out var value))
        {
            throw PropertyError(element, name, $"Tiled map '{element.File.DisplayName}' object layer '{layerName}' object {objectId} property '{name}' must be a number.");
        }

        return value;
    }

    // An object's width, height or rotation, 0 when Tiled writes none, as for a point.
    private static double JsonSizeProperty(JsonAt element, string name, string layerName, int objectId) =>
        element.TryGetProperty(name, out _) ? JsonCoordinateProperty(element, name, layerName, objectId) : 0;

    private static bool JsonBoolPropertyOrDefault(JsonAt element, string name, bool fallback)
    {
        return element.TryGetProperty(name, out var property) && property.Kind is JsonValueKind.True or JsonValueKind.False
            ? property.Element.GetBoolean()
            : fallback;
    }

    private static string JsonStringPropertyOrDefault(JsonAt element, string name, string fallback)
    {
        return element.TryGetProperty(name, out var property) && property.Kind == JsonValueKind.String
            ? property.Element.GetString() ?? fallback
            : fallback;
    }
}
