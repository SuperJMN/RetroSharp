namespace RetroSharp.CrossTarget.Tests;

using System.Text.Json;
using RetroSharp.Core.Imaging;
using Xunit;

/// <summary>
/// The picture a map of samples/parallax must show, worked out from the Tiled map and its tileset alone, independently
/// of how the compiler imports, packs or scrolls it. Each console shows its own colors, so a screen matches when one
/// fixed one-to-one mapping takes every color of the art to the color the console shows for it.
/// </summary>
internal sealed class ParallaxPicture
{
    private const int Cell = 8;

    private readonly PngImage tiles;
    private readonly int columns;
    private readonly int width;
    private readonly int height;
    private readonly uint backdrop;
    private readonly int[][] layers;
    private readonly int[] scene;
    private readonly HashSet<int> solidTiles;
    private readonly Dictionary<uint, uint> shown = [];
    private readonly Dictionary<uint, uint> source = [];

    internal ParallaxPicture(string mapPath)
    {
        using var map = JsonDocument.Parse(File.ReadAllText(mapPath));
        var root = map.RootElement;
        width = root.GetProperty("width").GetInt32();
        height = root.GetProperty("height").GetInt32();
        backdrop = Convert.ToUInt32(root.GetProperty("backgroundcolor").GetString()![1..], 16);

        // Every tile layer is drawn, from the back to the front in the map's order, and they all move with the scene.
        var tileLayers = root.GetProperty("layers").EnumerateArray()
            .Where(layer => layer.GetProperty("type").GetString() == "tilelayer")
            .Select(layer => (
                Name: layer.GetProperty("name").GetString()!,
                Cells: layer.GetProperty("data").EnumerateArray().Select(gid => gid.GetInt32()).ToArray()))
            .ToArray();
        layers = [.. tileLayers.Select(layer => layer.Cells)];
        scene = tileLayers.Single(layer => layer.Name == "scene").Cells;

        var tilesetPath = Path.Combine(Path.GetDirectoryName(mapPath)!, root.GetProperty("tilesets")[0].GetProperty("source").GetString()!);
        using var tileset = JsonDocument.Parse(File.ReadAllText(tilesetPath));
        columns = tileset.RootElement.GetProperty("columns").GetInt32();
        tiles = PngImage.Read(Path.Combine(Path.GetDirectoryName(tilesetPath)!, tileset.RootElement.GetProperty("image").GetString()!));
        solidTiles =
        [
            .. tileset.RootElement.GetProperty("tiles").EnumerateArray()
                .Where(tile => tile.TryGetProperty("properties", out var properties)
                    && properties.EnumerateArray().Any(property => property.GetProperty("value").GetString() == "Solid"))
                .Select(tile => tile.GetProperty("id").GetInt32() + 1),
        ];
    }

    /// <summary>Whether a box of the scene, in map pixels, covers a solid tile.</summary>
    internal bool TouchesSolid(int x, int y, int size) =>
        Enumerable.Range(y / Cell, ((y + size - 1) / Cell) - (y / Cell) + 1).Any(row =>
            Enumerable.Range(x / Cell, ((x + size - 1) / Cell) - (x / Cell) + 1).Any(column => solidTiles.Contains(scene[(row * width) + column])));

    /// <summary>
    /// Plays until the screen has shown every camera position of <paramref name="route"/>, or for
    /// <paramref name="maximumFrames"/> once it shows the first. Each displayed frame must show the position of the frame
    /// before it or the route's next one, and <paramref name="shownAt"/> sees it with that position's place in the route.
    /// Returns the frames played and the positions shown, both from the first.
    /// </summary>
    internal (int Frames, int Positions) Follow(
        ConsoleScreen screen,
        IReadOnlyList<(int X, int Y)> route,
        int maximumFrames,
        Func<int, int, bool> compares,
        Action<uint[], int>? shownAt = null)
    {
        const int framesToStart = 300;
        uint[] picture;
        var waited = 0;
        do
        {
            Assert.True(waited++ < framesToStart, $"The screen never showed the route's start, {route[0]}.");
            screen.RunFrame();
            picture = screen.Picture();
        }
        while (Mismatch(screen, picture, route[0], compares) is not null);

        shownAt?.Invoke(picture, 0);
        var (frames, position) = (1, 0);
        while (position < route.Count - 1 && frames < maximumFrames)
        {
            screen.RunFrame();
            frames++;
            picture = screen.Picture();
            if (Mismatch(screen, picture, route[position + 1], compares) is not { } missedNext)
            {
                position++;
            }
            else if (Mismatch(screen, picture, route[position], compares) is { } missedSame)
            {
                Assert.Fail($"Frame {frames} shows neither camera {route[position]} ({missedSame}) nor the next one, {route[position + 1]} ({missedNext}).");
            }

            shownAt?.Invoke(picture, position);
        }

        return (frames, position + 1);
    }

    /// <summary>Whether the last frame shows the map at a camera position.</summary>
    internal bool Shows(ConsoleScreen screen, (int X, int Y) camera, Func<int, int, bool> compares) =>
        Mismatch(screen, screen.Picture(), camera, compares) is null;

    // The first pixel that does not show the map at a camera position, or null when they all do.
    private string? Mismatch(ConsoleScreen screen, uint[] picture, (int X, int Y) camera, Func<int, int, bool> compares)
    {
        var newlyShown = new Dictionary<uint, uint>(shown);
        var newlySource = new Dictionary<uint, uint>(source);
        for (var y = 0; y < screen.Height; y++)
        {
            for (var x = screen.Left; x < screen.Width; x++)
            {
                if (!compares(x, y))
                {
                    continue;
                }

                var expected = ColorAt(camera.X + x, camera.Y + y);
                var actual = picture[(y * screen.Width) + x];
                if (newlyShown.TryAdd(expected, actual) ? !newlySource.TryAdd(actual, expected) : newlyShown[expected] != actual)
                {
                    return $"pixel ({x}, {y}) shows {actual:X} where the map has {expected:X6}";
                }
            }
        }

        foreach (var (expected, actual) in newlyShown)
        {
            (shown[expected], source[actual]) = (actual, expected);
        }

        return null;
    }

    // The color of the front layer that has a tile there.
    private uint ColorAt(int x, int y)
    {
        if (x < 0 || x >= width * Cell || y < 0 || y >= height * Cell)
        {
            throw new InvalidOperationException($"The route shows ({x}, {y}), outside the map.");
        }

        var cell = ((y / Cell) * width) + (x / Cell);
        var tile = layers.Select(layer => layer[cell]).LastOrDefault(gid => gid != 0) - 1;
        if (tile < 0)
        {
            return backdrop;
        }

        var at = tiles.PixelOffset(((tile % columns) * Cell) + (x % Cell), ((tile / columns) * Cell) + (y % Cell));
        return (uint)(tiles.RgbaPixels[at] << 16 | tiles.RgbaPixels[at + 1] << 8 | tiles.RgbaPixels[at + 2]);
    }
}
