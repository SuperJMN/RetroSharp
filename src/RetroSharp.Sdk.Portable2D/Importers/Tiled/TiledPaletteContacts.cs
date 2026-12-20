using RetroSharp.Core.Imaging;

namespace RetroSharp.Sdk.Portable2D.Tiled;

// The pairs of colors a map shows side by side, which a palette plan keeps apart (PalettePlan.Create's contacts).
public static class TiledPaletteContacts
{
    // The colors the map can put side by side, each pixel with the one right of it and the one below it, on the 8x8 cells
    // as Lower composes them: inside each tile the map can show or draw, and across each two cells side by side in the
    // scene slice (a scene cell shows its tile, an empty one the background layer's tile under it, else the backdrop),
    // every frame of a tile that animates included. The slice is what the map shows (LogicalTiledMap.ShownGids). A
    // transparent pixel shows the backdrop, and touches nothing on a map with no backdrop color.
    public static IReadOnlyCollection<PaletteContact> Of(
        LogicalTiledMap logical,
        IReadOnlyDictionary<uint, IReadOnlyList<int[]>> cellsByGid,
        PaletteRgb? backdropColor)
    {
        var geometry = logical.Geometry;
        var scaleX = geometry.TileScaleX;
        var scaleY = geometry.TileScaleY;
        var contacts = new HashSet<PaletteContact>();
        var backdrop = backdropColor?.Key ?? CanonicalTileGenerator.Transparent;

        // A cell's picture: a tile's 8x8 subcell, or gid 0 for the backdrop.
        int Pixel((uint Gid, int Subcell) picture, int x, int y) =>
            picture.Gid != 0
            && cellsByGid.TryGetValue(picture.Gid, out var cells)
            && cells[picture.Subcell][(y * 8) + x] is var pixel
            && pixel != CanonicalTileGenerator.Transparent
                ? pixel
                : backdrop;

        void Touch(int first, int second)
        {
            if (first != second && first != CanonicalTileGenerator.Transparent && second != CanonicalTileGenerator.Transparent)
            {
                contacts.Add(new PaletteContact(PaletteRgb.FromKey(Math.Min(first, second)), PaletteRgb.FromKey(Math.Max(first, second))));
            }
        }

        foreach (var gid in cellsByGid.Keys)
        {
            for (var y = 0; y < scaleY * 8; y++)
            {
                for (var x = 0; x < scaleX * 8; x++)
                {
                    var here = Pixel((gid, ((y / 8) * scaleX) + (x / 8)), x % 8, y % 8);
                    if (x + 1 < scaleX * 8)
                    {
                        Touch(here, Pixel((gid, ((y / 8) * scaleX) + ((x + 1) / 8)), (x + 1) % 8, y % 8));
                    }

                    if (y + 1 < scaleY * 8)
                    {
                        Touch(here, Pixel((gid, (((y + 1) / 8) * scaleX) + (x / 8)), x % 8, (y + 1) % 8));
                    }
                }
            }
        }

        // The pictures a source cell's subcell can show: its tile and each frame of the tile's animation.
        (uint Gid, int Subcell)[] Pictures(uint rawGid, int subcell)
        {
            var gid = LogicalTileset.CleanTiledGid(rawGid);
            if (gid == 0 || LogicalTileset.TryFindTileset(logical.Tilesets, gid) is not { } tileset)
            {
                return [(0, 0)];
            }

            var frames = tileset.AnimationForTile(checked((int)gid - tileset.FirstGid))?.Frames
                .Select(frame => checked((uint)(tileset.FirstGid + frame.LocalTileId))) ?? [];
            return [.. frames.Prepend(gid).Distinct().Select(frame => (frame, subcell))];
        }

        bool IsEmpty((uint Gid, int Subcell) picture) =>
            picture.Gid == 0
            || !cellsByGid.TryGetValue(picture.Gid, out var cells)
            || cells[picture.Subcell].All(pixel => pixel == CanonicalTileGenerator.Transparent);

        (uint Gid, int Subcell)[] Background(int x, int y) =>
            logical.BackgroundGids is { } backgroundGids && y / scaleY < geometry.SourceHeight
                ? Pictures(backgroundGids[((y / scaleY) * geometry.SourceWidth) + (x / scaleX)], ((y % scaleY) * scaleX) + (x % scaleX))
                : [(0, 0)];

        (uint Gid, int Subcell)[] Scene(int x, int y)
        {
            var scene = Pictures(
                logical.WorldGids[((geometry.WorldY + (y / scaleY)) * geometry.SourceWidth) + (x / scaleX)],
                ((y % scaleY) * scaleX) + (x % scaleX));
            if (!IsEmpty(scene[0]) || logical.BackgroundGids is null)
            {
                return scene;
            }

            var under = geometry.BackgroundOverlayIndex(x, y);
            return under >= 0 ? Background(under % geometry.BackgroundWidth, under / geometry.BackgroundWidth) : [(0, 0)];
        }

        var edges = new HashSet<((uint Gid, int Subcell) First, (uint Gid, int Subcell) Second, bool Across)>();
        void Pair(IEnumerable<(uint Gid, int Subcell)> first, IEnumerable<(uint Gid, int Subcell)> second, bool across)
        {
            foreach (var left in first)
            {
                foreach (var right in second)
                {
                    edges.Add((left, right, across));
                }
            }
        }

        void Grid(int width, int height, Func<int, int, (uint Gid, int Subcell)[]> at)
        {
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    if (x + 1 < width)
                    {
                        Pair(at(x, y), at(x + 1, y), across: true);
                    }

                    if (y + 1 < height)
                    {
                        Pair(at(x, y), at(x, y + 1), across: false);
                    }
                }
            }
        }

        Grid(geometry.SourceWidth * scaleX, geometry.WorldHeight * scaleY, Scene);

        foreach (var (first, second, across) in edges)
        {
            for (var step = 0; step < 8; step++)
            {
                if (across)
                {
                    Touch(Pixel(first, 7, step), Pixel(second, 0, step));
                }
                else
                {
                    Touch(Pixel(first, step, 7), Pixel(second, step, 0));
                }
            }
        }

        return contacts;
    }
}
