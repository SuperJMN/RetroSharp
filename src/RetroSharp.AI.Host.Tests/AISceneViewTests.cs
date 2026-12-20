namespace RetroSharp.AI.Host.Tests;

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Xunit;

/// <summary>
/// The scene view (#4464): a scene drawn from its map's scene layer with the images its tilesets name, as the bundle
/// carries them. The sample's scenes (<c>EmberwickAISceneViewTests</c>) draw opaque tiles of the map's size from images of
/// a few colours; these draw what they do not.
/// </summary>
public sealed class AISceneViewTests : IDisposable
{
    private readonly DirectoryInfo work = Directory.CreateTempSubdirectory("retrosharp-ai-scene-view-");

    public void Dispose() => work.Delete(recursive: true);

    // A tileset of 16x16 tiles on a map of 8x8 ones: each cell shows its tile at half its size, each pixel the average of
    // the 2x2 opaque image pixels it covers, as the build brings a tile to the map's size; one that covers none shows the
    // map's background colour. The image's rows use each of PNG's five filters.
    [Fact]
    public void A_cell_shows_its_tile_averaged_to_the_map_and_the_background_colour_where_it_is_transparent()
    {
        static uint Source(int x, int y) => (x, y) == (6, 4) || (x / 2, y / 2) == (10, 5)
            ? 0x40FF0000u
            : 0xFF000000u | ((uint)(x * 7) << 16) | ((uint)(y * 13) << 8) | (uint)(x ^ y);
        WritePng("art.png", 32, 16, Source);
        var scene = Scene("""{ "backgroundcolor": "#123456", "width": 2, "height": 1, "tilewidth": 8, "tileheight": 8, "tilesets": [{ "firstgid": 1, "tilewidth": 16, "tileheight": 16, "columns": 2, "image": "art.png" }], "layers": [{ "type": "tilelayer", "name": "scene", "data": [2, 1] }] }""");

        var picture = AISceneView.Draw(scene).View!;

        // Cell 0 shows tile 2, the image's right half; cell 1 tile 1, its left half.
        uint Expected(int x, int y)
        {
            var (left, top) = (((1 - (x / 8)) * 16) + ((x % 8) * 2), y * 2);
            var opaque = (from dy in new[] { 0, 1 } from dx in new[] { 0, 1 } select Source(left + dx, top + dy)).Where(color => color >> 24 >= 0x80).ToList();
            return opaque.Count == 0
                ? 0x123456u
                : (uint)((opaque.Sum(color => (color >> 16) & 0xFF) / opaque.Count) << 16)
                    | (uint)((opaque.Sum(color => (color >> 8) & 0xFF) / opaque.Count) << 8)
                    | (uint)(opaque.Sum(color => color & 0xFF) / opaque.Count);
        }

        Assert.Equal((16, 8), (picture.Width, picture.Height));
        Assert.Equal(
            (from y in Enumerable.Range(0, 8) from x in Enumerable.Range(0, 16) select Expected(x, y)).ToArray(),
            picture.Pixels.Select(index => picture.Palette[index]).ToArray());
        Assert.Contains(0x123456u, picture.Palette);
    }

    // An image the build quantizes may hold more colours than an indexed picture: each channel keeps the most high bits
    // with which the colours are 256 at most.
    [Fact]
    public void A_scene_of_more_than_256_colours_keeps_the_high_bits_of_each_channel()
    {
        static uint Source(int x, int y) => 0xFF000000u | ((uint)(x * 8) << 16) | ((uint)(y * 8) << 8) | (uint)((x ^ y) & 1);
        WritePng("art.png", 32, 32, Source);
        var scene = Scene("""{ "width": 1, "height": 1, "tilewidth": 32, "tileheight": 32, "tilesets": [{ "firstgid": 1, "tilewidth": 32, "tileheight": 32, "columns": 1, "image": "art.png" }], "layers": [{ "type": "tilelayer", "name": "scene", "data": [1] }] }""");

        var picture = AISceneView.Draw(scene).View!;

        Assert.Equal(256, picture.Palette.Count);
        Assert.Equal(
            (from y in Enumerable.Range(0, 32) from x in Enumerable.Range(0, 32) select Source(x, y) & 0xF0F0F0).ToArray(),
            picture.Pixels.Select(index => picture.Palette[index]).ToArray());
    }

    // Indexed art, as an editor exports it: each index its palette's colour, with the alpha its tRNS entry gives (opaque
    // past the entries).
    [Fact]
    public void An_indexed_image_draws_its_palettes_colours_with_their_transparency()
    {
        uint[] palette = [0x00FF0000, 0xFF00FF00, 0x7F0000FF, 0xFF102030];
        WriteIndexedPng("art.png", 4, 1, palette, alphas: 3, (x, _) => (byte)x);
        var scene = Scene("""{ "backgroundcolor": "#ABCDEF", "width": 4, "height": 1, "tilewidth": 1, "tileheight": 1, "tilesets": [{ "firstgid": 1, "tilewidth": 1, "tileheight": 1, "columns": 4, "image": "art.png" }], "layers": [{ "type": "tilelayer", "name": "scene", "data": [1, 2, 3, 4] }] }""");

        var picture = AISceneView.Draw(scene).View!;

        Assert.Equal(new[] { 0xABCDEFu, 0x00FF00u, 0xABCDEFu, 0x102030u }, picture.Pixels.Select(index => picture.Palette[index]).ToArray());
    }

    // An index its palette does not hold is no colour: the image is refused, naming it.
    [Fact]
    public void An_indexed_image_whose_pixel_is_past_its_palette_is_refused_naming_it()
    {
        WriteIndexedPng("art.png", 2, 1, [0xFF00FF00], alphas: 0, (x, _) => (byte)x);
        var scene = Scene("""{ "width": 1, "height": 1, "tilewidth": 1, "tileheight": 1, "tilesets": [{ "firstgid": 1, "tilewidth": 1, "tileheight": 1, "columns": 2, "image": "art.png" }], "layers": [{ "type": "tilelayer", "name": "scene", "data": [1] }] }""");

        var error = Assert.Throws<AIManifestException>(() => AISceneView.Draw(scene));

        Assert.Contains($"'{Path.Combine(work.FullName, "art.png")}' uses colour 1, which its palette does not hold", error.Message, StringComparison.Ordinal);
    }

    // A tile of a tileset that names no image cannot be drawn: the look says why.
    [Fact]
    public void A_scene_whose_tileset_has_no_image_is_not_drawn_and_says_why()
    {
        var scene = Scene("""{ "width": 1, "height": 1, "tilewidth": 8, "tileheight": 8, "tilesets": [{ "firstgid": 1, "tilewidth": 8, "tileheight": 8, "columns": 1 }], "layers": [{ "type": "tilelayer", "name": "scene", "data": [1] }] }""");

        var drawn = AISceneView.Draw(scene);

        Assert.Null(drawn.View);
        Assert.Equal("Tile 1 of scene 'room' is of a tileset with no image to draw it from.", drawn.Reason);
    }

    private TiledSceneSummary Scene(string map)
    {
        var path = Path.Combine(work.FullName, "room.tmj");
        File.WriteAllText(path, map);
        return TiledWorldSummarizer.SummarizeFile("room", path, tiles: new AISceneTiles("scene", 0, new Dictionary<string, int>()));
    }

    // An RGBA PNG whose row y uses filter y % 5, so a reading shows each filter undone.
    private void WritePng(string name, int width, int height, Func<int, int, uint> color)
    {
        var raw = new byte[height][];
        for (var y = 0; y < height; y++)
        {
            raw[y] = new byte[width * 4];
            for (var x = 0; x < width; x++)
            {
                var argb = color(x, y);
                raw[y][(x * 4) + 0] = (byte)(argb >> 16);
                raw[y][(x * 4) + 1] = (byte)(argb >> 8);
                raw[y][(x * 4) + 2] = (byte)argb;
                raw[y][(x * 4) + 3] = (byte)(argb >> 24);
            }
        }

        using var rows = new MemoryStream();
        for (var y = 0; y < height; y++)
        {
            var filter = y % 5;
            rows.WriteByte((byte)filter);
            for (var i = 0; i < width * 4; i++)
            {
                int left = i >= 4 ? raw[y][i - 4] : 0;
                int up = y > 0 ? raw[y - 1][i] : 0;
                int upLeft = y > 0 && i >= 4 ? raw[y - 1][i - 4] : 0;
                var estimate = left + up - upLeft;
                var paeth = Math.Abs(estimate - left) <= Math.Abs(estimate - up) && Math.Abs(estimate - left) <= Math.Abs(estimate - upLeft) ? left
                    : Math.Abs(estimate - up) <= Math.Abs(estimate - upLeft) ? up : upLeft;
                var predicted = filter switch { 1 => left, 2 => up, 3 => (left + up) / 2, 4 => paeth, _ => 0 };
                rows.WriteByte((byte)(raw[y][i] - predicted));
            }
        }

        WriteFile(name, width, height, colorType: 6, rows.ToArray(), []);
    }

    // An indexed PNG, unfiltered, of 'palette' (ARGB), whose first 'alphas' entries the tRNS chunk gives an alpha.
    private void WriteIndexedPng(string name, int width, int height, uint[] palette, int alphas, Func<int, int, byte> index)
    {
        var rows = Enumerable.Range(0, height).SelectMany(y => Enumerable.Range(0, width).Select(x => index(x, y)).Prepend((byte)0)).ToArray();
        var plte = palette.SelectMany(color => new[] { (byte)(color >> 16), (byte)(color >> 8), (byte)color }).ToArray();
        var trns = palette.Take(alphas).Select(color => (byte)(color >> 24)).ToArray();
        WriteFile(name, width, height, colorType: 3, rows, alphas == 0 ? [("PLTE", plte)] : [("PLTE", plte), ("tRNS", trns)]);
    }

    // A PNG of 8-bit 'colorType' whose filtered rows are 'rows', with 'chunks' before its data.
    private void WriteFile(string name, int width, int height, byte colorType, byte[] rows, (string Type, byte[] Data)[] chunks)
    {
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(rows);
        }

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = colorType;
        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        foreach (var (type, data) in new[] { ("IHDR", header) }.Concat(chunks).Concat([("IDAT", compressed.ToArray()), ("IEND", Array.Empty<byte>())]))
        {
            var length = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
            png.Write(length);
            png.Write(Encoding.ASCII.GetBytes(type));
            png.Write(data);
            png.Write(new byte[4]); // The reader does not check the CRC.
        }

        File.WriteAllBytes(Path.Combine(work.FullName, name), png.ToArray());
    }
}
