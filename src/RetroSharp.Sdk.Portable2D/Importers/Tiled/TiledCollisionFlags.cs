namespace RetroSharp.Sdk.Portable2D.Tiled;

using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using RetroSharp.Core;

// Target-neutral interpretation of Tiled collision data into portable
// WorldTileFlags. This is shared asset-import logic: it reads Tiled JSON/XML
// objectgroups, custom collision properties, and collision-layer GIDs without
// any Game Boy or NES specifics, so collision modeling does not live inside a
// single target backend.
internal static class TiledCollisionFlags
{
    private static CompilerDiagnosticException Error(SourceSpan at, string message) =>
        Diagnostics.Error(at, DiagnosticCodes.ResourceContentInvalid, message);

    public static WorldTileFlags FlagsFromCollisionGid(uint gid, SourceSpan at, string context)
    {
        if ((gid & LogicalTileset.TiledFlipFlagsMask) != 0)
        {
            throw Error(at, $"{context} uses flipped or rotated Tiled tiles, which are not supported yet.");
        }

        var cleanGid = LogicalTileset.CleanTiledGid(gid);
        var allowedFlags = (uint)(WorldTileFlags.Solid | WorldTileFlags.Hazard | WorldTileFlags.Platform);
        if ((cleanGid & ~allowedFlags) != 0)
        {
            throw Error(at, $"{context} contains unsupported collision flag bits.");
        }

        return (WorldTileFlags)cleanGid;
    }

    public static Dictionary<int, WorldTileFlags> ReadJsonTileFlags(JsonAt root)
    {
        var result = new Dictionary<int, WorldTileFlags>();
        if (!root.TryGetProperty("tiles", out var tiles) || tiles.Kind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var tile in tiles.Items())
        {
            var id = IntProperty(tile, "id");
            var flags = FlagsFromJsonProperties(tile);
            if (flags == WorldTileFlags.Empty)
            {
                flags = FlagsFromJsonObjectGroup(tile);
            }

            if (flags != WorldTileFlags.Empty)
            {
                result[id] = flags;
            }
        }

        return result;
    }

    public static Dictionary<int, WorldTileFlags> ReadXmlTileFlags(XElement root, TiledFile file)
    {
        var result = new Dictionary<int, WorldTileFlags>();
        foreach (var tile in root.Elements("tile"))
        {
            var id = PositiveIntAttribute(tile, "id", file);
            var flags = FlagsFromXmlProperties(tile, file);
            if (flags == WorldTileFlags.Empty)
            {
                flags = FlagsFromXmlObjectGroup(tile, file);
            }

            if (flags != WorldTileFlags.Empty)
            {
                result[id] = flags;
            }
        }

        return result;
    }

    private static WorldTileFlags FlagsFromJsonObjectGroup(JsonAt tile)
    {
        if (!tile.TryGetProperty("objectgroup", out var objectGroup) ||
            !objectGroup.TryGetProperty("objects", out var objects) ||
            objects.Kind != JsonValueKind.Array)
        {
            return WorldTileFlags.Empty;
        }

        var hasCollisionObject = false;
        foreach (var obj in objects.Items())
        {
            var explicitFlags = FlagsFromJsonProperties(obj);
            if (explicitFlags != WorldTileFlags.Empty)
            {
                return explicitFlags;
            }

            var width = NumberPropertyOrDefault(obj, "width", 0);
            var height = NumberPropertyOrDefault(obj, "height", 0);
            hasCollisionObject |= width > 0 && height > 0;
        }

        return hasCollisionObject ? WorldTileFlags.Solid : WorldTileFlags.Empty;
    }

    private static WorldTileFlags FlagsFromXmlObjectGroup(XElement tile, TiledFile file)
    {
        var objectGroup = tile.Element("objectgroup");
        if (objectGroup is null)
        {
            return WorldTileFlags.Empty;
        }

        var hasCollisionObject = false;
        foreach (var obj in objectGroup.Elements("object"))
        {
            var explicitFlags = FlagsFromXmlProperties(obj, file);
            if (explicitFlags != WorldTileFlags.Empty)
            {
                return explicitFlags;
            }

            var width = NumberAttributeOrDefault(obj, "width", 0);
            var height = NumberAttributeOrDefault(obj, "height", 0);
            hasCollisionObject |= width > 0 && height > 0;
        }

        return hasCollisionObject ? WorldTileFlags.Solid : WorldTileFlags.Empty;
    }

    private static WorldTileFlags FlagsFromJsonProperties(JsonAt element)
    {
        if (!element.TryGetProperty("properties", out var properties) || properties.Kind != JsonValueKind.Array)
        {
            return WorldTileFlags.Empty;
        }

        foreach (var property in properties.Items())
        {
            var name = StringPropertyOrDefault(property, "name", "");
            if (!IsCollisionFlagProperty(name) || !property.TryGetProperty("value", out var value))
            {
                continue;
            }

            return value.Kind switch
            {
                JsonValueKind.Number when value.Element.TryGetInt32(out var number) => CheckedWorldFlags(number, value.Span, $"Tiled custom property '{name}'"),
                JsonValueKind.String => ParseWorldFlags(value.Element.GetString() ?? "", value.Span, $"Tiled custom property '{name}'"),
                _ => throw value.Error($"Tiled custom property '{name}' must be a collision flag value."),
            };
        }

        return WorldTileFlags.Empty;
    }

    private static WorldTileFlags FlagsFromXmlProperties(XElement element, TiledFile file)
    {
        var properties = element.Element("properties");
        if (properties is null)
        {
            return WorldTileFlags.Empty;
        }

        foreach (var property in properties.Elements("property"))
        {
            var name = AttributeOrDefault(property, "name", "");
            if (!IsCollisionFlagProperty(name))
            {
                continue;
            }

            var value = AttributeOrDefault(property, "value", property.Value);
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
                ? CheckedWorldFlags(number, file.At(property), $"Tiled custom property '{name}'")
                : ParseWorldFlags(value, file.At(property), $"Tiled custom property '{name}'");
        }

        return WorldTileFlags.Empty;
    }

    private static bool IsCollisionFlagProperty(string name)
    {
        return name.Equals("retrosharpCollision", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("retrosharpFlags", StringComparison.OrdinalIgnoreCase);
    }

    private static WorldTileFlags ParseWorldFlags(string value, SourceSpan at, string context)
    {
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric))
        {
            return CheckedWorldFlags(numeric, at, context);
        }

        var result = WorldTileFlags.Empty;
        foreach (var part in value.Split([',', '|', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            result |= part.ToLowerInvariant() switch
            {
                "none" or "empty" => WorldTileFlags.Empty,
                "solid" => WorldTileFlags.Solid,
                "hazard" => WorldTileFlags.Hazard,
                "platform" => WorldTileFlags.Platform,
                _ => throw Error(at, $"{context} contains unsupported collision flag '{part}'."),
            };
        }

        return result;
    }

    private static WorldTileFlags CheckedWorldFlags(int value, SourceSpan at, string context)
    {
        var allowedFlags = (int)(WorldTileFlags.Solid | WorldTileFlags.Hazard | WorldTileFlags.Platform);
        if (value < 0 || (value & ~allowedFlags) != 0)
        {
            throw Error(at, $"{context} contains unsupported collision flag bits.");
        }

        return (WorldTileFlags)value;
    }

    private static int IntProperty(JsonAt element, string name)
    {
        if (!element.TryGetProperty(name, out var property) || property.Kind != JsonValueKind.Number || !property.Element.TryGetInt32(out var value))
        {
            throw (element.TryGetProperty(name, out var found) ? found : element)
                .Error($"Tiled map '{element.File.DisplayName}' property '{name}' must be an integer.");
        }

        return value;
    }

    private static int PositiveIntAttribute(XElement element, string name, TiledFile file)
    {
        var value = IntAttribute(element, name, file);
        if (value < 0)
        {
            throw Error(file.At(element), $"Tiled map '{file.DisplayName}' attribute '{name}' must be non-negative.");
        }

        return value;
    }

    private static int IntAttribute(XElement element, string name, TiledFile file)
    {
        var text = element.Attribute(name)?.Value;
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            throw Error(file.At(element), $"Tiled map '{file.DisplayName}' attribute '{name}' must be an integer.");
        }

        return value;
    }

    private static string AttributeOrDefault(XElement element, string name, string fallback)
    {
        return element.Attribute(name)?.Value ?? fallback;
    }

    private static string StringPropertyOrDefault(JsonAt element, string name, string fallback)
    {
        return element.TryGetProperty(name, out var property) && property.Kind == JsonValueKind.String
            ? property.Element.GetString() ?? fallback
            : fallback;
    }

    private static double NumberPropertyOrDefault(JsonAt element, string name, double fallback)
    {
        return element.TryGetProperty(name, out var property) && property.Kind == JsonValueKind.Number && property.Element.TryGetDouble(out var value)
            ? value
            : fallback;
    }

    private static double NumberAttributeOrDefault(XElement element, string name, double fallback)
    {
        return double.TryParse(element.Attribute(name)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;
    }
}
