using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using RetroSharp.Core;

namespace RetroSharp.Sdk.Portable2D.Tiled;

// Target-neutral importer for orthogonal, finite Tiled maps. Format adapters
// normalize TMJ and TMX into one private source model; the shared implementation
// then resolves geometry, playable layers, actor spawns, and collision flags.
// Pixel generation and target tile encoding stay in each target backend.
// Every error is placed in the Tiled file: on its line for TMX, at its JSON path for TMJ.
public static partial class LogicalTiledMapImporter
{
    public static (T Image, WorldTileChanges? Changes, WorldCollectibles? Collectibles) Import<T>(
        string path, IReadOnlyList<string>? tileKinds, IReadOnlyList<WorldSetTileName>? setTileNames,
        IReadOnlyDictionary<int, SourceSpan>? collectCalls, Func<LogicalTiledMap, string, T> encode)
    {
        var logical = Load(path, tileKinds);
        var name = Path.GetFileName(path);
        var image = encode(logical, name);
        var changes = setTileNames is { Count: > 0 }
            ? WorldTileChanges.Create(logical, name, setTileNames, tileKinds, collectCalls) : null;
        var collectibles = tileKinds is null || collectCalls is null
            ? null : WorldCollectibles.Create(logical, name, tileKinds, collectCalls);
        return (image, changes, collectibles);
    }

    public static LogicalTiledMap Load(string path) => Load(path, null);

    /// <summary>
    /// Imports a map and gives each world cell the code of the tile kind its world-layer tile names
    /// (#1442): the position of that name in <paramref name="tileKinds"/>, the members of the game's
    /// <c>enum TileKind</c> in order with <c>None</c> first, in bits 3..7 of its flags. A name the list
    /// does not hold stops the import; so does any kind when the list is empty, as the game then
    /// declares no kinds. Null leaves the kinds out of the flags.
    /// </summary>
    public static LogicalTiledMap Load(string path, IReadOnlyList<string>? tileKinds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".tmx" or ".tmj" or ".json"))
        {
            throw ResourceFiles.Error(
                path,
                DiagnosticCodes.ResourceContentInvalid,
                $"Tiled map '{Path.GetFileName(path)}' must use the .tmj, .json, or .tmx format.");
        }

        var file = TiledFile.Open(path);
        var source = extension == ".tmx" ? ReadXmlMap(file) : ReadJsonMap(file);

        return BuildLogicalMap(source, tileKinds);
    }

    private static LogicalTiledMap BuildLogicalMap(TiledMapSource source, IReadOnlyList<string>? tileKinds)
    {
        var file = source.File;
        var displayName = file.DisplayName;
        if (source.Type != "map")
        {
            throw file.Error(source.At, $"Tiled map '{displayName}' must have type 'map'.");
        }

        if (source.Orientation != "orthogonal")
        {
            throw file.Error(source.At, $"Tiled map '{displayName}' must be orthogonal.");
        }

        if (source.Infinite)
        {
            throw file.Error(source.At, $"Tiled map '{displayName}' must be finite; infinite maps are not supported yet.");
        }

        if (source.TileWidth < 8 || source.TileHeight < 8 || source.TileWidth % 8 != 0 || source.TileHeight % 8 != 0)
        {
            throw file.Error(source.At, $"Tiled map '{displayName}' must use tile sizes that are positive multiples of 8.");
        }

        var tileScaleX = source.TileWidth / 8;
        var tileScaleY = source.TileHeight / 8;
        var streamY = CustomIntProperty(source, "retrosharpStreamY")
            ?? throw file.Error(source.At, $"Tiled map '{displayName}' requires an integer custom property named 'retrosharpStreamY'.");
        var worldY = CustomIntProperty(source, "retrosharpSceneY") ?? streamY;
        var height = CustomIntProperty(source, "retrosharpSceneHeight") ?? source.Height - worldY;

        var expandedWidth = checked(source.Width * tileScaleX);
        var expandedWorldY = checked(worldY * tileScaleY);
        var expandedStreamY = streamY;
        var expandedHeight = checked(height * tileScaleY);

        if (worldY < 0 || height <= 0 || worldY + height > source.Height)
        {
            throw file.Error(source.At, $"Tiled map '{displayName}' scene slice must fit inside the map height.");
        }

        var worldLayer = FindTileLayer(source.TileLayers, "scene")
            ?? throw file.Error(source.At, $"Tiled map '{displayName}' requires a tile layer named 'scene'.");
        foreach (var layer in source.TileLayers)
        {
            ValidateTileLayer(layer, source.Width, source.Height, file);
        }

        // The world is the scene's: it stays where the map puts it, and the collision layer lies on it.
        var collisionLayer = FindTileLayer(source.TileLayers, "collision");
        RequireWorldPlace(worldLayer, file);
        if (!worldLayer.Place.Visible)
        {
            throw file.Error(worldLayer.At, $"Tiled map '{displayName}' layer '{worldLayer.Name}' is hidden, and it is the scene the world is drawn from; show it and its groups.");
        }

        if (collisionLayer is not null)
        {
            RequireWorldPlace(collisionLayer, file);
        }

        // Every other tile layer is drawn, from the back to the front as Tiled orders them, unless Tiled hides it.
        var visualLayers = source.TileLayers.Where(layer => layer != collisionLayer).ToArray();
        foreach (var layer in visualLayers.Where(layer => layer != worldLayer && layer.Place.Visible))
        {
            RequireWholeTileOffset(layer, source, file);
            for (var index = 0; index < layer.Gids.Length; index++)
            {
                FlagsFromTiledGid(source.Tilesets, layer, index, $"{displayName} {layer.Name} layer tile ({index % source.Width}, {index / source.Width})");
            }
        }

        var worldFlags = new WorldTileFlags[expandedWidth * expandedHeight];
        var namesKinds = tileKinds is not null && source.Tilesets.Any(tileset => tileset.TileKinds.Count != 0);
        for (var y = 0; y < height; y++)
        {
            var sourceY = worldY + y;
            for (var x = 0; x < source.Width; x++)
            {
                var sourceIndex = sourceY * source.Width + x;
                var sceneFlags = FlagsFromTiledGid(source.Tilesets, worldLayer, sourceIndex, $"{displayName} scene layer tile ({x}, {sourceY})");
                var flags = collisionLayer is null
                    ? sceneFlags
                    : TiledCollisionFlags.FlagsFromCollisionGid(collisionLayer.Gids[sourceIndex], collisionLayer.At, $"{displayName} collision layer tile ({x}, {sourceY})");

                // The kind always comes from the world layer's tile, also when a collision layer gives the flags.
                if (namesKinds && KindFromTiledGid(source.Tilesets, worldLayer.Gids[sourceIndex]) is var (kind, tileset, localId))
                {
                    flags = WorldTileKinds.With(flags, KindCode(tileKinds!, kind, file, tileset, localId));
                }

                for (var tileY = 0; tileY < tileScaleY; tileY++)
                {
                    for (var tileX = 0; tileX < tileScaleX; tileX++)
                    {
                        var targetX = x * tileScaleX + tileX;
                        var targetY = y * tileScaleY + tileY;
                        worldFlags[targetY * expandedWidth + targetX] = flags;
                    }
                }
            }
        }

        var geometry = new LogicalTiledMapGeometry(
            sourceWidth: source.Width,
            sourceHeight: source.Height,
            tileScaleX: tileScaleX,
            tileScaleY: tileScaleY,
            worldY: worldY,
            worldHeight: height,
            streamY: expandedStreamY,
            width: expandedWidth,
            height: expandedHeight,
            expandedWorldY: expandedWorldY);

        return new LogicalTiledMap(
            source.Tilesets,
            [.. visualLayers.Select(LogicalLayer)],
            Array.IndexOf(visualLayers, worldLayer),
            worldFlags,
            geometry,
            BuildActorSpawnLayers(source.ObjectLayers, file),
            ParseBackgroundColor(source))
        {
            WorldLayerAt = worldLayer.At,
            WorldLayerName = worldLayer.Name,
            MapAt = source.At,
            ParallaxOrigin = source.ParallaxOrigin,
        };
    }

    // A layer the world reads moves with the camera and lies where the map does, whatever its groups say.
    private static void RequireWorldPlace(TiledTileLayer layer, TiledFile file)
    {
        var place = layer.Place;
        if (place.ParallaxX != 1 || place.ParallaxY != 1)
        {
            throw file.Error(layer.At, $"Tiled map '{file.DisplayName}' layer '{layer.Name}' has parallax factor ({Number(place.ParallaxX)}, {Number(place.ParallaxY)}), its groups' included, and the world's collisions, spawns and triggers lie on it; leave its factor at 1 and move the layers around it.");
        }

        if (place.OffsetX != 0 || place.OffsetY != 0)
        {
            throw file.Error(layer.At, $"Tiled map '{file.DisplayName}' layer '{layer.Name}' has offset ({Number(place.OffsetX)}, {Number(place.OffsetY)}), its groups' included, and the world's collisions, spawns and triggers lie on it; leave its offset at 0 and move its tiles.");
        }
    }

    // A drawn layer shares the scene's tile grid with the layers that move with it, so its offset is whole tiles.
    private static void RequireWholeTileOffset(TiledTileLayer layer, TiledMapSource source, TiledFile file)
    {
        var place = layer.Place;
        if (place.OffsetX % source.TileWidth != 0 || place.OffsetY % source.TileHeight != 0)
        {
            throw file.Error(layer.At, $"Tiled map '{file.DisplayName}' layer '{layer.Name}' has offset ({Number(place.OffsetX)}, {Number(place.OffsetY)}), its groups' included; a layer is drawn on the map's grid of {source.TileWidth}x{source.TileHeight}-pixel tiles, so give it an offset of whole tiles.");
        }
    }

    private static LogicalTileLayer LogicalLayer(TiledTileLayer layer) =>
        new(layer.Id, layer.Name, layer.Gids)
        {
            Visible = layer.Place.Visible,
            OffsetX = layer.Place.OffsetX,
            OffsetY = layer.Place.OffsetY,
            ParallaxX = layer.Place.ParallaxX,
            ParallaxY = layer.Place.ParallaxY,
            At = layer.At,
        };

    private static string Number(double value) => value.ToString(CultureInfo.InvariantCulture);

    // The tile kind a world-layer tile names, with the tileset and local id that name it, or null. A tile no
    // tileset holds names none: the import reports it where it reads the tile, not here.
    internal static (string Kind, LogicalTileset Tileset, int LocalId)? KindFromTiledGid(IReadOnlyList<LogicalTileset> tilesets, uint gid)
    {
        var cleanGid = LogicalTileset.CleanTiledGid(gid);
        if (cleanGid == 0 || LogicalTileset.TryFindTileset(tilesets, cleanGid) is not { } tileset)
        {
            return null;
        }

        var localId = checked((int)cleanGid - tileset.FirstGid);
        return tileset.KindForTile(localId) is { } kind ? (kind, tileset, localId) : null;
    }

    // A kind's code: its position among the game's TileKind members, None first at 0.
    private static int KindCode(IReadOnlyList<string> tileKinds, string kind, TiledFile file, LogicalTileset tileset, int localId)
    {
        var where = $"Tiled map '{file.DisplayName}' tileset '{tileset.Name}' tile {localId} names tile kind '{kind}'";
        if (tileKinds.Count == 0)
        {
            throw tileset.Error(
                tileset.KindLocation(localId),
                DiagnosticCodes.ResourceContentInvalid,
                $"{where}, but the game declares no tile kinds; declare them as 'enum TileKind {{ {WorldTileKinds.NoKind}, {kind} }}', or remove the tile's '{TiledTileKinds.PropertyName}' property.");
        }

        for (var code = 0; code < tileKinds.Count; code++)
        {
            if (string.Equals(tileKinds[code], kind, StringComparison.Ordinal))
            {
                return code;
            }
        }

        throw tileset.Error(
            tileset.KindLocation(localId),
            DiagnosticCodes.ResourceContentInvalid,
            $"{where}, which enum TileKind does not declare; its kinds are {string.Join(", ", tileKinds.Skip(1))}.");
    }

    // The flags of a layer's tile, which is also where the import rejects a tile the targets could not place: one that
    // is flipped or rotated, or that no tileset holds.
    private static WorldTileFlags FlagsFromTiledGid(IReadOnlyList<LogicalTileset> tilesets, TiledTileLayer layer, int index, string context)
    {
        var gid = layer.Gids[index];
        if ((gid & LogicalTileset.TiledFlipFlagsMask) != 0)
        {
            throw Diagnostics.Error(layer.At, DiagnosticCodes.ResourceContentInvalid, $"{context} uses flipped or rotated Tiled tiles, which are not supported yet.");
        }

        var cleanGid = LogicalTileset.CleanTiledGid(gid);
        if (cleanGid == 0)
        {
            return WorldTileFlags.Empty;
        }

        var tileset = LogicalTileset.TryFindTileset(tilesets, cleanGid)
            ?? throw Diagnostics.Error(layer.At, DiagnosticCodes.ResourceContentInvalid, $"{context} references tile gid {cleanGid}, which is outside every tileset.");
        var localId = checked((int)cleanGid - tileset.FirstGid);
        return tileset.FlagsForTile(localId);
    }

    private static TiledTileLayer? FindTileLayer(IReadOnlyList<TiledTileLayer> layers, string name)
    {
        return layers.FirstOrDefault(layer => string.Equals(layer.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private static void ValidateTileLayer(TiledTileLayer layer, int width, int height, TiledFile file)
    {
        if (layer.Width != width || layer.Height != height)
        {
            throw file.Error(layer.At, $"Tiled map '{file.DisplayName}' layer '{layer.Name}' must match the fixed map size.");
        }

        var expectedLength = checked(width * height);
        if (layer.Gids.Length != expectedLength)
        {
            throw file.Error(layer.At, $"Tiled map '{file.DisplayName}' layer '{layer.Name}' must contain exactly {expectedLength} tiles.");
        }
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<LogicalActorSpawn>> BuildActorSpawnLayers(
        IReadOnlyList<TiledObjectLayer> layers,
        TiledFile file)
    {
        var displayName = file.DisplayName;
        var result = new Dictionary<string, IReadOnlyList<LogicalActorSpawn>>(StringComparer.Ordinal);
        foreach (var layer in layers)
        {
            if (result.ContainsKey(layer.Name))
            {
                throw file.Error(layer.At, $"Tiled map '{displayName}' has two object layers named '{layer.Name}'; give each a name of its own.");
            }

            if (layer.Place.ParallaxX != 1 || layer.Place.ParallaxY != 1)
            {
                throw file.Error(layer.At, $"Tiled map '{displayName}' object layer '{layer.Name}' has parallax factor ({Number(layer.Place.ParallaxX)}, {Number(layer.Place.ParallaxY)}), its groups' included, and its objects are places of the world; leave its factor at 1.");
            }

            var spawns = new List<LogicalActorSpawn>();
            foreach (var obj in layer.Objects)
            {
                obj.Properties.TryGetValue("kind", out var propertyKind);
                var kind = FirstNonEmpty(propertyKind, obj.Type, obj.Class, obj.Name);
                if (string.IsNullOrWhiteSpace(kind))
                {
                    throw file.Error(obj.At, $"Tiled map '{displayName}' object layer '{layer.Name}' object {obj.Id} requires a kind, the game type it stands for, via a 'kind' property, type/class, or name.");
                }

                var x = CheckedUInt16(RoundedCoordinate(obj.X + layer.Place.OffsetX, file, obj, layer.Name, "x"), file, obj, $"Tiled map '{displayName}' object layer '{layer.Name}' object {obj.Id} x");
                var y = CheckedUInt16(RoundedCoordinate(obj.Y + layer.Place.OffsetY, file, obj, layer.Name, "y"), file, obj, $"Tiled map '{displayName}' object layer '{layer.Name}' object {obj.Id} y");
                var width = CheckedUInt16(RoundedCoordinate(obj.Width, file, obj, layer.Name, "width"), file, obj, $"Tiled map '{displayName}' object layer '{layer.Name}' object {obj.Id} width");
                var height = CheckedUInt16(RoundedCoordinate(obj.Height, file, obj, layer.Name, "height"), file, obj, $"Tiled map '{displayName}' object layer '{layer.Name}' object {obj.Id} height");
                spawns.Add(new LogicalActorSpawn(kind, x, y)
                {
                    ObjectId = obj.Id,
                    Width = width,
                    Height = height,
                    IsTile = obj.IsTile,
                    Rotation = obj.Rotation,
                    Name = obj.Name ?? "",
                    Class = FirstNonEmpty(obj.Type, obj.Class),
                    Properties = obj.Properties
                        .Where(property => property.Key != "kind")
                        .ToDictionary(property => property.Key, property => property.Value, StringComparer.Ordinal),
                });
            }

            result[layer.Name] = spawns;
        }

        return result;
    }

    private static int RoundedCoordinate(double value, TiledFile file, TiledObject obj, string layerName, string name)
    {
        if (value < int.MinValue || value > int.MaxValue)
        {
            throw file.Error(obj.At, $"Tiled map '{file.DisplayName}' object layer '{layerName}' object {obj.Id} property '{name}' is out of range.");
        }

        return (int)Math.Round(value, MidpointRounding.AwayFromZero);
    }

    private static int CheckedUInt16(int value, TiledFile file, TiledObject obj, string context)
    {
        if (value is < 0 or > 65535)
        {
            throw file.Error(obj.At, $"{context} must be between 0 and 65535.");
        }

        return value;
    }

    private static int? CustomIntProperty(TiledMapSource source, string name)
    {
        if (!source.Properties.TryGetValue(name, out var value))
        {
            return null;
        }

        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            ? number
            : throw source.File.Error(source.At, $"Tiled custom property '{name}' must be an integer.");
    }

    private static TiledMapColor? ParseBackgroundColor(TiledMapSource source)
    {
        var value = source.BackgroundColor;
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var hex = value.AsSpan();
        if (hex.Length is not (7 or 9) || hex[0] != '#' ||
            !uint.TryParse(hex[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var packed))
        {
            throw source.File.Error(
                source.BackgroundColorAt,
                $"Tiled map '{source.File.DisplayName}' backgroundcolor must use #RRGGBB or #AARRGGBB hexadecimal notation.");
        }

        if (hex.Length == 9)
        {
            var alpha = (byte)(packed >> 24);
            if (alpha != byte.MaxValue)
            {
                throw source.File.Error(
                    source.BackgroundColorAt,
                    $"Tiled map '{source.File.DisplayName}' backgroundcolor must be opaque; alpha 0x{alpha:X2} is not supported.");
            }
        }

        return new TiledMapColor(
            (byte)(packed >> 16),
            (byte)(packed >> 8),
            (byte)packed);
    }

    private static string FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return "";
    }

    // A tileset file, at the full path <paramref name="path"/>, the map names by <paramref name="source"/> at
    // <paramref name="declaration"/>; its own errors lie in it.
    private static LogicalTileset LoadTilesetFile(string path, string source, int firstGid, TiledFile mapFile, SourceSpan declaration)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".tsx" or ".tsj" or ".json"))
        {
            throw mapFile.Error(declaration, $"Tiled map '{mapFile.DisplayName}' references unsupported tileset file '{Path.GetFileName(path)}'.");
        }

        if (!File.Exists(path))
        {
            throw mapFile.Error(declaration, $"Tiled map '{mapFile.DisplayName}' references tileset file '{Path.GetFileName(path)}', which does not exist.");
        }

        var file = TiledFile.Open(path);
        var baseDirectory = Path.GetDirectoryName(file.Source.Path) ?? Directory.GetCurrentDirectory();
        var reference = new DiagnosticNote(declaration, $"tileset file '{file.DisplayName}' referenced here");
        try
        {
            return extension == ".tsx"
                ? TilesetFromXml(file.ParseXml(), file, baseDirectory, firstGid, declaration, new LogicalTilesetFile(source, path))
                : TilesetFromJson(file.ParseJson(), baseDirectory, firstGid, declaration, new LogicalTilesetFile(source, path));
        }
        catch (CompilerDiagnosticException error) when (error.Diagnostics[0].Location.Document == file.Source)
        {
            throw error.WithNotes([reference]);
        }
    }

    private static LogicalTileset TilesetFromJson(JsonAt root, string baseDirectory, int firstGid, SourceSpan referencedAt = default, LogicalTilesetFile? external = null)
    {
        var file = root.File;
        var name = JsonStringPropertyOrDefault(root, "name", "<inline>");
        var tileWidth = JsonPositiveIntProperty(root, "tilewidth");
        var tileHeight = JsonPositiveIntProperty(root, "tileheight");
        var tileCount = JsonPositiveIntProperty(root, "tilecount");
        var columns = JsonPositiveIntProperty(root, "columns");
        ValidateTileSize(tileWidth, tileHeight, file, root.Span, name);

        var imageSource = JsonStringPropertyOrDefault(root, "image", "");
        var imagePath = ResolveImagePath(imageSource, baseDirectory);
        return new LogicalTileset(
            firstGid,
            name,
            tileWidth,
            tileHeight,
            tileCount,
            columns,
            imagePath,
            TiledCollisionFlags.ReadJsonTileFlags(root),
            ReadJsonTileAnimations(root, tileCount, name),
            tileKinds: TiledTileKinds.ReadJson(root, name, out var kindLocations),
            tileNames: TiledTileNames.ReadJson(root, TiledTileNames.NameProperty, out var nameLocations),
            collectedTiles: TiledTileNames.ReadJson(root, TiledTileNames.CollectedProperty, out var collectedLocations),
            rememberedTiles: TiledRememberedTiles.ReadJson(root, name))
        {
            Location = root.Span,
            TileKindLocations = kindLocations,
            NameLocations = nameLocations,
            CollectedLocations = collectedLocations,
            ImageLocation = root.TryGetProperty("image", out var image) ? image.Span : root.Span,
            ImageSource = imageSource,
            ReferencedAt = referencedAt,
            External = external,
        };
    }

    private static LogicalTileset TilesetFromXml(XElement root, TiledFile file, string baseDirectory, int firstGid, SourceSpan referencedAt = default, LogicalTilesetFile? external = null)
    {
        var name = XmlAttributeOrDefault(root, "name", "<inline>");
        var tileWidth = XmlPositiveIntAttribute(root, "tilewidth", file);
        var tileHeight = XmlPositiveIntAttribute(root, "tileheight", file);
        var tileCount = XmlPositiveIntAttribute(root, "tilecount", file);
        var columns = XmlPositiveIntAttribute(root, "columns", file);
        ValidateTileSize(tileWidth, tileHeight, file, file.At(root), name);

        var imageSource = XmlElement(root, "image")?.Attribute("source")?.Value ?? "";
        var imagePath = ResolveImagePath(imageSource, baseDirectory);
        return new LogicalTileset(
            firstGid,
            name,
            tileWidth,
            tileHeight,
            tileCount,
            columns,
            imagePath,
            TiledCollisionFlags.ReadXmlTileFlags(root, file),
            ReadXmlTileAnimations(root, tileCount, file, name),
            tileKinds: TiledTileKinds.ReadXml(root, file, name, out var kindLocations),
            tileNames: TiledTileNames.ReadXml(root, file, TiledTileNames.NameProperty, out var nameLocations),
            collectedTiles: TiledTileNames.ReadXml(root, file, TiledTileNames.CollectedProperty, out var collectedLocations),
            rememberedTiles: TiledRememberedTiles.ReadXml(root, file, name))
        {
            Location = file.At(root),
            TileKindLocations = kindLocations,
            NameLocations = nameLocations,
            CollectedLocations = collectedLocations,
            ImageLocation = file.At((XObject?)XmlElement(root, "image") ?? root),
            ImageSource = imageSource,
            ReferencedAt = referencedAt,
            External = external,
        };
    }

    private static IReadOnlyDictionary<int, LogicalTileAnimation> ReadJsonTileAnimations(
        JsonAt root,
        int tileCount,
        string tilesetName)
    {
        var result = new Dictionary<int, LogicalTileAnimation>();
        if (!root.TryGetProperty("tiles", out var tiles) || tiles.Kind != JsonValueKind.Array)
        {
            return result;
        }

        var file = root.File;
        foreach (var tile in tiles.Items())
        {
            if (!tile.TryGetProperty("animation", out var animation) || animation.Kind != JsonValueKind.Array)
            {
                continue;
            }

            var rootLocalId = JsonIntProperty(tile, "id");
            ValidateAnimationLocalId(rootLocalId, tileCount, file, tile.Span, tilesetName, "tile id");
            var frames = animation.Items()
                .Select(frame => new LogicalTileAnimationFrame(
                    JsonIntProperty(frame, "tileid"),
                    JsonIntProperty(frame, "duration")))
                .ToArray();
            ValidateAnimationFrames(frames, tileCount, file, animation.Span, tilesetName, rootLocalId);
            if (!result.TryAdd(rootLocalId, new LogicalTileAnimation(rootLocalId, frames)))
            {
                throw file.Error(tile.Span, $"{file.Subject} tileset '{tilesetName}' declares tile animation {rootLocalId} more than once.");
            }
        }

        return result;
    }

    private static IReadOnlyDictionary<int, LogicalTileAnimation> ReadXmlTileAnimations(
        XElement root,
        int tileCount,
        TiledFile file,
        string tilesetName)
    {
        var result = new Dictionary<int, LogicalTileAnimation>();
        foreach (var tile in XmlElements(root, "tile"))
        {
            var animation = XmlElement(tile, "animation");
            if (animation is null)
            {
                continue;
            }

            var rootLocalId = XmlIntAttribute(tile, "id", file);
            ValidateAnimationLocalId(rootLocalId, tileCount, file, file.At(tile), tilesetName, "tile id");
            var frames = XmlElements(animation, "frame")
                .Select(frame => new LogicalTileAnimationFrame(
                    XmlIntAttribute(frame, "tileid", file),
                    XmlIntAttribute(frame, "duration", file)))
                .ToArray();
            ValidateAnimationFrames(frames, tileCount, file, file.At(animation), tilesetName, rootLocalId);
            if (!result.TryAdd(rootLocalId, new LogicalTileAnimation(rootLocalId, frames)))
            {
                throw file.Error(file.At(tile), $"{file.Subject} tileset '{tilesetName}' declares tile animation {rootLocalId} more than once.");
            }
        }

        return result;
    }

    private static void ValidateAnimationFrames(
        IReadOnlyList<LogicalTileAnimationFrame> frames,
        int tileCount,
        TiledFile file,
        SourceSpan at,
        string tilesetName,
        int rootLocalId)
    {
        if (frames.Count == 0)
        {
            throw file.Error(at, $"{file.Subject} tileset '{tilesetName}' tile {rootLocalId} animation requires at least one frame.");
        }

        if (frames.Count > SdkTileAnimationPlan.MaximumFrames)
        {
            throw Diagnostics.Error(
                at,
                DiagnosticCodes.ResourceLimitExceeded,
                $"{file.Subject} tileset '{tilesetName}' tile {rootLocalId} animation has {frames.Count} frames, exceeding the limit of {SdkTileAnimationPlan.MaximumFrames}.");
        }

        foreach (var frame in frames)
        {
            ValidateAnimationLocalId(frame.LocalTileId, tileCount, file, at, tilesetName, "frame tileid");
            if (frame.DurationMilliseconds <= 0)
            {
                throw file.Error(at, $"{file.Subject} tileset '{tilesetName}' tile {rootLocalId} animation frame duration must be positive.");
            }
        }
    }

    private static void ValidateAnimationLocalId(
        int localId,
        int tileCount,
        TiledFile file,
        SourceSpan at,
        string tilesetName,
        string field)
    {
        if (localId < 0 || localId >= tileCount)
        {
            throw file.Error(at, $"{file.Subject} tileset '{tilesetName}' animation {field} {localId} must be between 0 and {tileCount - 1}.");
        }
    }

    private static string? ResolveImagePath(string imageSource, string baseDirectory)
    {
        return string.IsNullOrWhiteSpace(imageSource)
            ? null
            : Path.GetFullPath(Path.Combine(baseDirectory, imageSource));
    }

    private static void ValidateTileSize(int tileWidth, int tileHeight, TiledFile file, SourceSpan at, string tilesetName)
    {
        if (tileWidth < 8 || tileHeight < 8 || tileWidth % 8 != 0 || tileHeight % 8 != 0)
        {
            throw file.Error(at, $"{file.Subject} tileset '{tilesetName}' must use tile sizes that are positive multiples of 8.");
        }
    }

    private sealed record TiledMapSource(
        TiledFile File,
        SourceSpan At,
        string Type,
        string Orientation,
        bool Infinite,
        int Width,
        int Height,
        int TileWidth,
        int TileHeight,
        string? BackgroundColor,
        SourceSpan BackgroundColorAt,
        IReadOnlyDictionary<string, string> Properties,
        IReadOnlyList<LogicalTileset> Tilesets,
        IReadOnlyList<TiledTileLayer> TileLayers,
        IReadOnlyList<TiledObjectLayer> ObjectLayers,
        (double X, double Y) ParallaxOrigin);

    // What a layer has of its own and from the groups around it: a group hides its layers, adds its offset to
    // theirs and multiplies its parallax factor into theirs.
    private readonly record struct TiledLayerPlace(bool Visible, double OffsetX, double OffsetY, double ParallaxX, double ParallaxY)
    {
        public static TiledLayerPlace OfMap { get; } = new(true, 0, 0, 1, 1);

        public TiledLayerPlace Within(TiledLayerPlace group) => new(
            group.Visible && Visible,
            group.OffsetX + OffsetX,
            group.OffsetY + OffsetY,
            group.ParallaxX * ParallaxX,
            group.ParallaxY * ParallaxY);
    }

    // Id is Tiled's layer id, or the layer's position among the map's tile layers, from 1, in a file without ids.
    private sealed record TiledTileLayer(int Id, string Name, int Width, int Height, uint[] Gids, SourceSpan At, TiledLayerPlace Place);

    private sealed record TiledObjectLayer(string Name, IReadOnlyList<TiledObject> Objects, SourceSpan At, TiledLayerPlace Place);

    private sealed record TiledObject(
        int Id,
        string Type,
        string Class,
        string Name,
        double X,
        double Y,
        double Width,
        double Height,
        bool IsTile,
        double Rotation,
        IReadOnlyDictionary<string, string> Properties,
        SourceSpan At);
}
