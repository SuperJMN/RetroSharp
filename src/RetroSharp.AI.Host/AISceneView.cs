namespace RetroSharp.AI.Host;

/// <summary>
/// The scene view (#4464): a scene drawn from its Tiled map and the art its tilesets name, which the bundle carries as the
/// target's build reads it, where the console's video memory gives no picture (<see cref="AIScreen"/>) or the point of a
/// look is off the player's screen. It draws the layer the scene is drawn from (<see cref="AISceneTiles.Layer"/>) as the
/// game shows it now (<see cref="TiledSceneSummary.WithChanges"/>: tile changes, remembered cells and taken
/// collectibles); sprites are not in it.
/// </summary>
public static class AISceneView
{
    /// <summary>
    /// The whole scene as a picture whose world origin is the map's top-left pixel, at scale 1: each cell of its scene
    /// layer the picture of its tile in its tileset's image brought to the map's tile as the build brings it, each pixel
    /// the average of the opaque image pixels it covers (alpha 128 or more), or, with none, the map's background colour
    /// (black without one); or why there is none. The palette is the colours drawn, each
    /// channel with fewer bits until they are 256 at most.
    /// </summary>
    public static AIScreenLook Draw(TiledSceneSummary scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        if (scene.SceneGids.Count == 0)
        {
            return new AIScreenLook(null, $"The map of scene '{scene.Name}' has no layer the manifest names as the one its scene is drawn from.");
        }

        var (width, height) = (scene.WidthPixels, scene.HeightPixels);
        var background = scene.Background ?? 0;
        var colors = new uint[width * height];
        var images = new Dictionary<string, AIPng>(StringComparer.Ordinal);
        for (var cell = 0; cell < scene.SceneGids.Count; cell++)
        {
            var (row, column) = Math.DivRem(cell, scene.WidthTiles);
            var gid = scene.SceneGids[cell];
            var art = gid == 0 ? null : scene.Art.LastOrDefault(tileset => tileset.FirstGid <= gid);
            if (gid != 0 && art?.Image is null)
            {
                return new AIScreenLook(null, $"Tile {gid} of scene '{scene.Name}' is of a tileset with no image to draw it from.");
            }

            AIPng? image = null;
            if (art?.Image is { } path && !images.TryGetValue(path, out image))
            {
                images[path] = image = AIPng.Read(path);
            }

            // The build's importer refuses a tileset of no columns and a tile its image does not hold.
            var local = gid - (art?.FirstGid ?? 0);
            var (left, top) = art is null ? (0, 0) : (local % art.Columns * art.TileWidth, local / art.Columns * art.TileHeight);

            for (var y = 0; y < scene.TileHeight; y++)
            {
                for (var x = 0; x < scene.TileWidth; x++)
                {
                    colors[((((row * scene.TileHeight) + y) * width) + (column * scene.TileWidth)) + x] = image is null
                        ? background
                        : Average(image, Span(left, x, art!.TileWidth, scene.TileWidth), Span(top, y, art.TileHeight, scene.TileHeight)) ?? background;
                }
            }
        }

        return new AIScreenLook(AIScreenView.OfColors(width, height, colors, 0, 0), null);
    }

    // The image pixels that map pixel 'at' of a tile 'size' pixels wide covers, from a tileset tile 'source' pixels wide
    // whose first is 'origin': at least one, as the build's importer brings a tile to the map's size
    // (CanonicalTileGenerator).
    private static Range Span(int origin, int at, int source, int size) =>
        new(origin + (at * source / size), origin + Math.Min(source, Math.Max((at + 1) * source / size, (at * source / size) + 1)));

    // The average of the opaque pixels of the image in the columns 'xs' and rows 'ys', each channel rounded down as the
    // build's importer averages them; none when no pixel there is opaque (alpha 128 or more).
    private static uint? Average(AIPng image, Range xs, Range ys)
    {
        var (red, green, blue, count) = (0u, 0u, 0u, 0u);
        for (var y = ys.Start.Value; y < ys.End.Value; y++)
        {
            for (var x = xs.Start.Value; x < xs.End.Value; x++)
            {
                var color = image.Pixels[(y * image.Width) + x];
                if (color >> 24 >= 0x80)
                {
                    (red, green, blue, count) = (red + ((color >> 16) & 0xFF), green + ((color >> 8) & 0xFF), blue + (color & 0xFF), count + 1);
                }
            }
        }

        return count == 0 ? null : ((red / count) << 16) | ((green / count) << 8) | (blue / count);
    }
}
