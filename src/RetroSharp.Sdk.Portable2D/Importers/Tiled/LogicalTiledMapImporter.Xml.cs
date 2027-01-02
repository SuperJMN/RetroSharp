using System.Globalization;
using System.Xml.Linq;

namespace RetroSharp.Sdk.Portable2D.Tiled;

public static partial class LogicalTiledMapImporter
{
    private static TiledMapSource ReadXmlMap(TiledFile file)
    {
        var root = file.ParseXml();

        var tileLayers = new List<TiledTileLayer>();
        var objectLayers = new List<TiledObjectLayer>();
        foreach (var (layer, place) in EnumerateXmlLayers(root, TiledLayerPlace.OfMap, file))
        {
            var name = XmlAttributeOrDefault(layer, "name", "<unnamed>");
            if (layer.Name.LocalName == "layer")
            {
                tileLayers.Add(ReadXmlTileLayer(layer, file, tileLayers.Count + 1, place));
            }
            else
            {
                objectLayers.Add(ReadXmlObjectLayer(layer, name, file, place));
            }
        }

        return new TiledMapSource(
            file,
            file.At(root),
            root.Name.LocalName,
            XmlAttributeOrDefault(root, "orientation", ""),
            XmlBoolAttributeOrDefault(root, "infinite", false, file),
            XmlPositiveIntAttribute(root, "width", file),
            XmlPositiveIntAttribute(root, "height", file),
            XmlIntAttribute(root, "tilewidth", file),
            XmlIntAttribute(root, "tileheight", file),
            root.Attribute("backgroundcolor")?.Value,
            file.At(root.Attribute("backgroundcolor") ?? (XObject)root),
            ReadXmlProperties(root),
            ReadXmlTilesets(root, file),
            tileLayers,
            objectLayers,
            (XmlNumberAttributeOrDefault(root, "parallaxoriginx", 0, file), XmlNumberAttributeOrDefault(root, "parallaxoriginy", 0, file)));
    }

    private static IReadOnlyList<LogicalTileset> ReadXmlTilesets(XElement root, TiledFile mapFile)
    {
        var result = new List<LogicalTileset>();
        var mapDirectory = Path.GetDirectoryName(mapFile.Source.Path) ?? Directory.GetCurrentDirectory();
        foreach (var tileset in XmlElements(root, "tileset"))
        {
            var firstGid = XmlPositiveIntAttribute(tileset, "firstgid", mapFile);
            var source = XmlAttributeOrDefault(tileset, "source", "");
            result.Add(string.IsNullOrWhiteSpace(source)
                ? TilesetFromXml(tileset, mapFile, mapDirectory, firstGid)
                : LoadTilesetFile(Path.GetFullPath(Path.Combine(mapDirectory, source)), source, firstGid, mapFile, mapFile.At(tileset)));
        }

        return result.OrderBy(tileset => tileset.FirstGid).ToArray();
    }

    // Every tile and object layer, in Tiled's order, with what it and the groups around it say of its place.
    private static IEnumerable<(XElement Layer, TiledLayerPlace Place)> EnumerateXmlLayers(XElement parent, TiledLayerPlace group, TiledFile file)
    {
        foreach (var element in parent.Elements().Where(element => element.Name.LocalName is "group" or "layer" or "objectgroup"))
        {
            var place = new TiledLayerPlace(
                XmlBoolAttributeOrDefault(element, "visible", true, file),
                XmlNumberAttributeOrDefault(element, "offsetx", 0, file),
                XmlNumberAttributeOrDefault(element, "offsety", 0, file),
                XmlNumberAttributeOrDefault(element, "parallaxx", 1, file),
                XmlNumberAttributeOrDefault(element, "parallaxy", 1, file)).Within(group);
            if (element.Name.LocalName == "group")
            {
                foreach (var child in EnumerateXmlLayers(element, place, file))
                {
                    yield return child;
                }
            }
            else
            {
                yield return (element, place);
            }
        }
    }

    private static TiledTileLayer ReadXmlTileLayer(XElement layer, TiledFile file, int position, TiledLayerPlace place)
    {
        var layerName = XmlAttributeOrDefault(layer, "name", "<unnamed>");
        var width = XmlIntAttribute(layer, "width", file);
        var height = XmlIntAttribute(layer, "height", file);
        var data = XmlElement(layer, "data")
            ?? throw file.Error(file.At(layer), $"Tiled map '{file.DisplayName}' layer '{layerName}' requires tile data.");
        var encoding = XmlAttributeOrDefault(data, "encoding", "");
        var compression = XmlAttributeOrDefault(data, "compression", "");
        if (encoding != "csv" || !string.IsNullOrWhiteSpace(compression))
        {
            throw file.Error(file.At(data), $"Tiled map '{file.DisplayName}' layer '{layerName}' must use CSV-encoded TMX tile data without compression.");
        }

        var values = new List<uint>();
        foreach (var text in data.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            {
                throw file.Error(file.At(data), $"Tiled map '{file.DisplayName}' layer '{layerName}' contains a non-GID tile value.");
            }

            values.Add(value);
        }

        return new TiledTileLayer(XmlIntAttributeOrDefault(layer, "id", position, file), layerName, width, height, values.ToArray(), file.At(layer), place);
    }

    private static TiledObjectLayer ReadXmlObjectLayer(XElement layer, string layerName, TiledFile file, TiledLayerPlace place)
    {
        var result = new List<TiledObject>();
        foreach (var obj in XmlElements(layer, "object"))
        {
            var objectId = XmlIntAttributeOrDefault(obj, "id", result.Count + 1, file);
            result.Add(new TiledObject(
                objectId,
                XmlAttributeOrDefault(obj, "type", ""),
                XmlAttributeOrDefault(obj, "class", ""),
                XmlAttributeOrDefault(obj, "name", ""),
                XmlNumberAttribute(obj, "x", file, layerName, objectId),
                XmlNumberAttribute(obj, "y", file, layerName, objectId),
                XmlSizeAttribute(obj, "width", file, layerName, objectId),
                XmlSizeAttribute(obj, "height", file, layerName, objectId),
                obj.Attribute("gid") is not null,
                XmlSizeAttribute(obj, "rotation", file, layerName, objectId),
                ReadXmlProperties(obj),
                file.At(obj)));
        }

        return new TiledObjectLayer(layerName, result, file.At(layer), place);
    }

    private static IReadOnlyDictionary<string, string> ReadXmlProperties(XElement element)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var properties = XmlElement(element, "properties");
        if (properties is null)
        {
            return result;
        }

        foreach (var property in XmlElements(properties, "property"))
        {
            var name = XmlAttributeOrDefault(property, "name", "");
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            result[name] = XmlAttributeOrDefault(property, "value", property.Value);
        }

        return result;
    }

    private static bool XmlBoolAttributeOrDefault(XElement element, string name, bool fallback, TiledFile file)
    {
        var value = element.Attribute(name)?.Value;
        if (value is null)
        {
            return fallback;
        }

        return value switch
        {
            "0" => false,
            "1" => true,
            _ when bool.TryParse(value, out var boolean) => boolean,
            _ => throw file.Error(file.At(element), $"Tiled map '{file.DisplayName}' attribute '{name}' must be a boolean."),
        };
    }

    private static double XmlNumberAttributeOrDefault(XElement element, string name, double fallback, TiledFile file)
    {
        var text = element.Attribute(name)?.Value;
        if (text is null)
        {
            return fallback;
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw file.Error(file.At(element), $"Tiled map '{file.DisplayName}' attribute '{name}' must be a number.");
    }

    private static double XmlNumberAttribute(XElement element, string name, TiledFile file, string layerName, int objectId)
    {
        var text = element.Attribute(name)?.Value;
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            throw file.Error(file.At(element), $"Tiled map '{file.DisplayName}' object layer '{layerName}' object {objectId} property '{name}' must be a number.");
        }

        return value;
    }

    // An object's width, height or rotation, 0 when Tiled writes none, as for a point.
    private static double XmlSizeAttribute(XElement element, string name, TiledFile file, string layerName, int objectId) =>
        element.Attribute(name) is null ? 0 : XmlNumberAttribute(element, name, file, layerName, objectId);

    private static string XmlAttributeOrDefault(XElement element, string name, string fallback)
    {
        return element.Attribute(name)?.Value ?? fallback;
    }

    private static int XmlPositiveIntAttribute(XElement element, string name, TiledFile file)
    {
        var value = XmlIntAttribute(element, name, file);
        if (value <= 0)
        {
            throw file.Error(file.At(element), $"Tiled map '{file.DisplayName}' attribute '{name}' must be positive.");
        }

        return value;
    }

    private static int XmlIntAttribute(XElement element, string name, TiledFile file)
    {
        var text = element.Attribute(name)?.Value;
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            throw file.Error(file.At(element), $"Tiled map '{file.DisplayName}' attribute '{name}' must be an integer.");
        }

        return value;
    }

    private static int XmlIntAttributeOrDefault(XElement element, string name, int fallback, TiledFile file)
    {
        var text = element.Attribute(name)?.Value;
        if (text is null)
        {
            return fallback;
        }

        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            throw file.Error(file.At(element), $"Tiled map '{file.DisplayName}' attribute '{name}' must be an integer.");
        }

        return value;
    }

    private static XElement? XmlElement(XElement parent, string name)
    {
        return parent.Elements().FirstOrDefault(element => element.Name.LocalName == name);
    }

    private static IEnumerable<XElement> XmlElements(XElement parent, string name)
    {
        return parent.Elements().Where(element => element.Name.LocalName == name);
    }
}
