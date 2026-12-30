namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.Sdk.Portable2D;
using Xunit;
using RetroSharp.Sdk.Portable2D.GameBoy;

public sealed class GameBoyPalettePlanTests
{
    [Theory]
    [InlineData(0xC0C0C0, 1)]
    [InlineData(0xBFBFBF, 2)]
    [InlineData(0x606060, 2)]
    [InlineData(0x5F5F5F, 3)]
    public void One_color_sprite_frames_use_the_192_and_96_thresholds(int rgb, int tone)
    {
        var plan = PalettePlan.Create(
            GameBoyPalettePlan.Profile,
            [GameBoyPalettePlan.ColorSet("frame", PaletteKind.Sprite, [rgb])]);

        Assert.Equal(tone, plan.AssignmentFor("frame").Colors[PaletteRgb.FromKey(rgb)].Entry);
    }

    [Fact]
    public void Sprite_frames_ramp_lightest_to_tone_1_and_darkest_to_tone_3()
    {
        var plan = PalettePlan.Create(
            GameBoyPalettePlan.Profile,
            [GameBoyPalettePlan.ColorSet("frame", PaletteKind.Sprite, [0xF8D8B0, 0xF8D8B0, 0xC04020, 0x305080, 0x101010])]);

        var colors = plan.AssignmentFor("frame").Colors;
        Assert.Equal(1, colors[PaletteRgb.FromKey(0xF8D8B0)].Entry);
        Assert.Equal(2, colors[PaletteRgb.FromKey(0xC04020)].Entry);
        Assert.Equal(2, colors[PaletteRgb.FromKey(0x305080)].Entry);
        Assert.Equal(3, colors[PaletteRgb.FromKey(0x101010)].Entry);
    }

    [Theory]
    [InlineData(0xFFFFFF, 0)]
    [InlineData(0x9A9A9A, 1)]
    [InlineData(0x404040, 2)]
    [InlineData(0x000000, 3)]
    public void Background_pixels_take_their_luminance_band(int rgb, int tone)
    {
        var plan = PalettePlan.Create(
            GameBoyPalettePlan.Profile,
            [GameBoyPalettePlan.ColorSet("tile", PaletteKind.Background, [rgb])]);

        Assert.Equal(new PaletteEntryRef(0, tone), plan.AssignmentFor("tile").Colors[PaletteRgb.FromKey(rgb)]);
    }

    private static PaletteColorSet Tile(string id, params (PaletteRgb Color, int Count)[] colors) =>
        GameBoyPalettePlan.ColorSet(id, PaletteKind.Background, colors.SelectMany(color => Enumerable.Repeat(color.Color.Key, color.Count)));

    [Fact]
    public void Background_map_separates_colliding_tileset_ramp_tones_when_shades_are_free()
    {
        var mapPath = TestRepository.File("samples/shared/managed-world/room.tmx");
        var imported = GameBoyTiledMapImporter.CompileWorldPack(mapPath, firstGeneratedTileId: 1);

        // managed-world/tiles.png has three distinct colors (#305088, #4270AE, #91BE84): #305088 and
        // #4270AE both naturally fall in shade 2, so ramp preservation separates them into shades 3 and 2.
        var tones = new HashSet<int>();
        for (var tile = 0; tile < imported.GeneratedTileData.Length; tile += 16)
        {
            for (var row = 0; row < 8; row++)
            {
                var lo = imported.GeneratedTileData[tile + (row * 2)];
                var hi = imported.GeneratedTileData[tile + (row * 2) + 1];
                for (var bit = 0; bit < 8; bit++)
                {
                    tones.Add((((hi >> bit) & 1) << 1) | ((lo >> bit) & 1));
                }
            }
        }

        Assert.True(tones.Count >= 3, $"Expected at least 3 distinct Game Boy background shades, got {tones.Count}.");
    }

    [Fact]
    public void Background_map_keeps_the_stripes_of_one_tile_apart_when_it_uses_every_shade()
    {
        // A tile of runner-lift's hill greens in stripes (#4106), both nearest shade 1, beside tiles that use the other
        // three shades, with empty cells between them so that only the stripes' own pixels touch.
        var rows = StripedRows(
            [(0x80, 0xD0, 0x10, 0xFF), (0x00, 0xA8, 0x00, 0xFF), (0xD8, 0x28, 0x00, 0xFF), (0x00, 0x00, 0x00, 0xFF), (0x20, 0x38, 0xEC, 0xFF), (0xFC, 0xFC, 0xFC, 0xFF)],
            [Rows((_, y) => y % 2 == 0 ? '0' : '1'), Rows((x, _) => x < 4 ? '2' : '3'), Rows((x, _) => x < 4 ? '4' : '5')],
            "[1, 0, 2, 0, 3]",
            backgroundColor: null);

        Assert.Contains(rows, IsStriped);
    }

    [Fact]
    public void Background_map_keeps_a_tone_apart_from_the_backdrop_it_touches()
    {
        // runner-lift's hill green and sky (#4106), both nearest shade 1: the green's stripes alternate with transparent
        // rows, which show the sky.
        var rows = StripedRows(
            [(0x80, 0xD0, 0x10, 0xFF), (0x00, 0x00, 0x00, 0x00)],
            [Rows((_, y) => y % 2 == 0 ? '0' : '1')],
            "[1]",
            backgroundColor: "#46bcfc");

        Assert.Contains(rows, IsStriped);
    }

    [Fact]
    public void Background_map_keeps_a_scene_tile_apart_from_the_background_layer_tile_beside_it()
    {
        // runner-lift's hill green and sky (#4106), both nearest shade 1, as two tiles under a black top row that touch
        // only where the scene cell is empty and shows the background layer's tile.
        var rows = StripedRows(
            [(0x80, 0xD0, 0x10, 0xFF), (0x46, 0xBC, 0xFC, 0xFF), (0x00, 0x00, 0x00, 0xFF)],
            [Rows((_, y) => y == 0 ? '2' : '0'), Rows((_, y) => y == 0 ? '2' : '1')],
            "[2, 0]",
            backgroundColor: null,
            backgroundData: "[1, 1]");

        Assert.Equal(2, rows.Where(tile => tile.All(tones => tones.Length == 1)).Select(tile => tile[1][0]).Distinct().Count());
    }

    [Fact]
    public void Background_map_leaves_background_tiles_the_scene_hides_on_their_nearest_shade()
    {
        // runner-lift's hill green and sky (#4106), both nearest shade 1, side by side in a background layer row that
        // the scene slice covers whole, so they never show and keep their nearest shade.
        var rows = StripedRows(
            [(0x80, 0xD0, 0x10, 0xFF), (0x46, 0xBC, 0xFC, 0xFF), (0x00, 0x00, 0x00, 0xFF)],
            [Rows((_, y) => y == 0 ? '2' : '0'), Rows((_, y) => y == 0 ? '2' : '1'), Rows((x, _) => x % 2 == 0 ? '2' : '0')],
            "[3, 3]",
            backgroundColor: null,
            backgroundData: "[1, 2]");

        Assert.Single(rows.Where(tile => tile.All(tones => tones.Length == 1) && tile[0][0] != tile[1][0]).Select(tile => tile[1][0]).Distinct());
    }

    [Fact]
    public void Background_map_keeps_an_animation_frame_apart_from_the_tile_beside_its_cell()
    {
        // runner-lift's hill green and sky (#4106), both nearest shade 1, under a black top row: the green is only a
        // frame of the black tile's animation, whose cell is beside the sky tile.
        var rows = StripedRows(
            [(0x80, 0xD0, 0x10, 0xFF), (0x46, 0xBC, 0xFC, 0xFF), (0x00, 0x00, 0x00, 0xFF)],
            [Rows((_, _) => '2'), Rows((_, y) => y == 0 ? '2' : '1'), Rows((_, y) => y == 0 ? '2' : '0')],
            "[1, 2]",
            backgroundColor: null,
            tiles: """[ { "id": 0, "animation": [ { "tileid": 0, "duration": 100 }, { "tileid": 2, "duration": 100 } ] } ]""");

        Assert.Equal(2, rows.Where(tile => tile.All(tones => tones.Length == 1) && tile[0][0] != tile[1][0]).Select(tile => tile[1][0]).Distinct().Count());
    }

    [Fact]
    public void Background_backdrop_keeps_its_nearest_shade_while_a_touching_tone_shares_it()
    {
        // The backdrop's tone is its nearest shade (GameBoyPalettes.WithBackdropTone exchanges it with index 0), so the
        // plan keeps it there, though moving it to shade 2 would keep it apart from the lighter gray it touches.
        var backdrop = PaletteRgb.FromKey(0x828282);
        var lighter = PaletteRgb.FromKey(0xA0A0A0);
        var plan = PalettePlan.Create(
            GameBoyPalettePlan.Profile,
            [Tile("tile", (backdrop, 32), (lighter, 32))],
            forcedSharedBackgroundColor: backdrop,
            contacts: [new PaletteContact(backdrop, lighter)]);

        Assert.Equal(1, TargetColorPalette.Grayscale4.Identity(backdrop));
        Assert.Equal(1, plan.AssignmentFor("tile").Colors[backdrop].Entry);
    }

    private static string[] Rows(Func<int, int, char> pixel) =>
        Enumerable.Range(0, 8).Select(y => new string(Enumerable.Range(0, 8).Select(x => pixel(x, y)).ToArray())).ToArray();

    // A tile whose rows each show one tone, alternating between two.
    private static bool IsStriped(int[][] rows) =>
        rows.All(tones => tones.Length == 1) && rows[0][0] != rows[1][0] && rows[0][0] == rows[2][0];

    // Imports a one-row map of the given 8x8 tiles (with the tileset's tile properties, such as animations), with a
    // background layer under the scene when given, and returns, for each generated tile, the tones of each of its rows.
    private static int[][][] StripedRows(
        IReadOnlyList<(byte R, byte G, byte B, byte A)> palette,
        string[][] pictures,
        string data,
        string? backgroundColor,
        string? backgroundData = null,
        string tiles = "[]")
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            TestPng.Write(Path.Combine(directory, "tiles.png"), pictures.Length * 8, 8, (x, y) => palette[pictures[x / 8][y][x % 8] - '0']);
            File.WriteAllText(
                Path.Combine(directory, "tiles.tsj"),
                $$"""
                { "type": "tileset", "name": "tiles", "tilewidth": 8, "tileheight": 8, "tilecount": {{pictures.Length}},
                  "columns": {{pictures.Length}}, "image": "tiles.png", "imagewidth": {{pictures.Length * 8}}, "imageheight": 8,
                  "tiles": {{tiles}} }
                """);
            var width = data.Split(',').Length;
            var background = backgroundColor is null ? "" : $"\"backgroundcolor\": \"{backgroundColor}\",";
            var backgroundLayer = backgroundData is null
                ? ""
                : $"{{ \"type\": \"tilelayer\", \"name\": \"background\", \"width\": {width}, \"height\": 1, \"data\": {backgroundData} }},";
            var mapPath = Path.Combine(directory, "stripes.tmj");
            File.WriteAllText(
                mapPath,
                $$"""
                { "type": "map", "orientation": "orthogonal", "infinite": false, "width": {{width}}, "height": 1,
                  "tilewidth": 8, "tileheight": 8, {{background}}
                  "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
                  "tilesets": [ { "firstgid": 1, "source": "tiles.tsj" } ],
                  "layers": [ {{backgroundLayer}}
                    { "type": "tilelayer", "name": "scene", "width": {{width}}, "height": 1, "data": {{data}} } ] }
                """);

            var imported = GameBoyTiledMapImporter.CompileWorldPack(mapPath, firstGeneratedTileId: 1);

            return Enumerable.Range(0, imported.GeneratedTileData.Length / 16)
                .Select(tile => Enumerable.Range(0, 8)
                    .Select(row => Enumerable.Range(0, 8)
                        .Select(bit => (((imported.GeneratedTileData[(tile * 16) + (row * 2) + 1] >> bit) & 1) << 1)
                            | ((imported.GeneratedTileData[(tile * 16) + (row * 2)] >> bit) & 1))
                        .Distinct()
                        .ToArray())
                    .ToArray())
                .ToArray();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
