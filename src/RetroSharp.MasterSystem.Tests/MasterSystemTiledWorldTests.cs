namespace RetroSharp.MasterSystem.Tests;

using System.IO.Compression;
using System.Text;
using System.Text.Json;
using RetroSharp.Core;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.TestSupport;
using Xunit;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

public sealed class MasterSystemTiledWorldTests
{
    private const int BootFrames = 12;
    private const ushort NameTable = 0x3800;

    internal static readonly (byte R, byte G, byte B) Red = (0xFF, 0x00, 0x00);
    internal static readonly (byte R, byte G, byte B) Green = (0x00, 0xFF, 0x00);
    internal static readonly (byte R, byte G, byte B) Blue = (0x00, 0x00, 0xFF);
    internal static readonly (byte R, byte G, byte B) Yellow = (0xFF, 0xFF, 0x00);

    // CRAM %00BBGGRR.
    internal static readonly Dictionary<(byte R, byte G, byte B), byte> Cram = new()
    {
        [Red] = 0x03,
        [Green] = 0x0C,
        [Blue] = 0x30,
        [Yellow] = 0x0F,
    };

    [Fact]
    public void A_tiled_world_boots_with_its_tiles_patterns_and_planned_background_palette()
    {
        // Tile 1: red on its left half, green on its right, its top-left pixel transparent. Tile 2:
        // blue, solid. The map's background color shows through the transparent pixel.
        var directory = TempDirectory();
        TestPng.Write(Path.Combine(directory, "tiles.png"), 16, 8, (x, y) => (x, y) switch
        {
            (0, 0) => null,
            (< 4, _) => Red,
            (< 8, _) => Green,
            _ => Blue,
        });

        // As wide and as tall as the screen, so that it shows from column 0 and row 0 (#3604, #3635).
        int[] Row(params int[] cells) => [.. cells, .. Enumerable.Repeat(0, 32 - cells.Length)];
        WriteMap(Path.Combine(directory, "map.tmj"), width: 32, height: 24, [.. Row(1, 2, 0, 1), .. Row(2, 2, 1, 0), .. Enumerable.Repeat(0, 32 * 22)], backgroundColor: "#ffff00");

        var machine = Boot(directory, """
            u8 hit = 0;
            Video.Init();
            Scene.Load("map.tmj");
            while (true)
            {
                Video.WaitVBlank();
                hit = Scene.AabbTiles(8, 0, 8, 8, 1);
            }
            """);

        // The name table holds the map from row 0: tile 1 and tile 2 got the first generated tiles.
        var cells = Enumerable.Range(0, 8).Select(cell => machine.Vram((ushort)(NameTable + ((((cell / 4) * 32) + (cell % 4)) * 2)), 1)[0]).ToArray();
        var first = cells[0];
        var second = cells[1];
        Assert.Equal([first, second, 0, first, second, second, first, 0], cells);
        Assert.NotEqual(first, second);
        Assert.True(first >= MasterSystemBuiltinTiles.Count && second >= MasterSystemBuiltinTiles.Count);

        // Every pixel of the uploaded patterns shows its tileset color through the planned CRAM.
        var cram = machine.Cram(0, 16);
        var firstTile = machine.Vram((ushort)(first * 32), 32);
        var secondTile = machine.Vram((ushort)(second * 32), 32);
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var expected = (x, y) switch { (0, 0) => (byte)0x0F, (< 4, _) => Cram[Red], _ => Cram[Green] };
                Assert.Equal(expected, cram[PixelEntry(firstTile, x, y)]);
                Assert.Equal(Cram[Blue], cram[PixelEntry(secondTile, x, y)]);
            }
        }

        // Tile 2 is solid in the tileset, so the world flags make column 1 solid.
        Assert.Equal(1, machine.Peek(Layout.UserLocals.Start));
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void A_world_with_more_tiles_than_the_name_table_addresses_fails_with_a_diagnostic()
    {
        // Over 250 distinct tiles: each has one pixel set at its own position and color. A black
        // background color keeps every tile's color off the common entry 0.
        var directory = TempDirectory();
        TestPng.Write(Path.Combine(directory, "tiles.png"), 8 * 260, 8, (x, y) => (x % 8) + (y * 8) == (x / 8) % 64 ? ((x / 8) < 64 ? Red : (x / 8) < 128 ? Green : (x / 8) < 192 ? Blue : Yellow) : null);
        WriteMap(Path.Combine(directory, "map.tmj"), width: 260, height: 1, Enumerable.Range(1, 260).ToArray(), backgroundColor: "#000000", tileCount: 260);

        var exception = DiagnosticAssert.ThrowsInDocument(() => Boot(directory, """
            Video.Init();
            Scene.Load("map.tmj");
            while (true) { Video.WaitVBlank(); }
            """), DiagnosticCodes.ResourceLimitExceeded, Path.Combine(directory, "map.tmj"));

        Assert.Contains("needs more than the 250 background tiles", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_world_larger_than_one_bank_streams_and_collides_across_its_banks()
    {
        // 600x28 tiles: its columns and its flag rows each take more than one bank. Column 520 and
        // row 27 start the second banks. Three tiles cycle along the diagonals; tile 2 is solid.
        var directory = TempDirectory();
        TestPng.Write(Path.Combine(directory, "tiles.png"), 24, 8, (x, _) => x < 8 ? Red : x < 16 ? Blue : Green);
        WriteMap(
            Path.Combine(directory, "map.tmj"),
            width: 600,
            height: 28,
            Enumerable.Range(0, 600 * 28).Select(cell => 1 + (((cell % 600) + (2 * (cell / 600))) % 3)).ToArray(),
            backgroundColor: null,
            tileCount: 3);
        var tiled = MasterSystemTiledWorldImporter.Import(MasterSystemProfile.MasterSystem, Path.Combine(directory, "map.tmj")).World;
        Assert.True(Portable2DMasterSystemCamera.WorldTable(tiled).IsSplit);
        Assert.True(Portable2DMasterSystemCollision.FlagTable(tiled).IsSplit);

        var compiled = CompileWorld(directory, """
            u8 farHit = 0;
            u8 farMiss = 0;
            u8 nearHit = 0;
            u8 nearMiss = 0;
            i16 cameraX = 4120;
            i16 cameraY = 0;
            i16 ticks = 0;
            Video.Init();
            Scene.Load("map.tmj");
            Camera.Init(600, 0, 28);
            while (true)
            {
                ticks += 1;
                if (ticks > 540)
                {
                    cameraY = 32;
                }

                Camera.SetPosition(cameraX, cameraY);
                Video.WaitVBlank();
                Camera.Apply();
                farHit = Scene.AabbTiles(4400, 216, 8, 8, 1);
                farMiss = Scene.AabbTiles(4408, 216, 8, 8, 1);
                nearHit = Scene.AabbTiles(4416, 208, 8, 8, 1);
                nearMiss = Scene.AabbTiles(4408, 208, 8, 8, 1);
            }
            """);
        var machine = Boot(compiled.Rom);

        // The camera reaches column 515 eight pixels per frame, so the screen straddles the bank
        // boundary at column 520 while columns stream from both banks; then it moves down, so its
        // rows stream across the boundary too.
        var previous = MasterSystemCameraTests.ShownCamera(machine, compiled);
        for (var frame = 0; frame < 560; frame++)
        {
            machine.RunFrame();
            var camera = MasterSystemCameraTests.ShownCamera(machine, compiled, $"frame {frame}");
            Assert.InRange(camera.X - previous.X, 0, 8);
            if (frame % 16 == 0 || camera.X > 3900)
            {
                MasterSystemCameraTests.AssertScreenShowsWorld(machine, compiled, (x, y) => tiled.TileAt(x % 600, y % 28), $"frame {frame}");
            }

            previous = camera;
        }

        Assert.Equal((4120, 32), previous);
        Assert.Equal(new byte[] { 1, 0, 1, 0 }, Enumerable.Range(0, 4).Select(offset => machine.Peek((ushort)(Layout.UserLocals.Start + offset))).ToArray());
        Assert.Equal(0, machine.ResetCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Tiles_past_the_background_palette_take_the_free_sprite_entries_with_their_colors_exact(bool flipped, bool declared)
    {
        // 21 tiles of one distinct RGB222 color each over a black background: 22 colors, more than the 16 entries of
        // palette 0. A sprite of white and red, red being tile 3's color, takes two entries of the sprite palette; drawn
        // mirrored, which the VDP cannot do, it takes a mirrored copy as well. A scene declared as an asset leaves the
        // sprite its entries as one the program loads does.
        var directory = TempDirectory();
        TestPng.Write(Path.Combine(directory, "tiles.png"), 8 * 21, 8, (x, _) => Distinct((x / 8) + 1));
        TestPng.Write(Path.Combine(directory, "box.png"), 8, 8, (x, _) => x < 4 ? ((byte)0xFF, (byte)0xFF, (byte)0xFF) : Red);
        int[] row = [.. Enumerable.Range(1, 21), .. Enumerable.Repeat(0, 11)];
        WriteMap(Path.Combine(directory, "map.tmj"), width: 32, height: 24, [.. row, .. Enumerable.Repeat(0, 32 * 23)], backgroundColor: "#000000", tileCount: 21);

        var build = MasterSystemRomCompiler.CompileSourceWithReport(
            $$"""
            import RetroSharp.Portable2D;
            SpriteAsset Box = Sprite.Asset("box.png", 8, 8);
            {{(declared ? "SceneAsset Room = Scene.Load(\"map.tmj\");" : "")}}
            void Main()
            {
                Video.Init();
                {{(declared ? "" : "Scene.Load(\"map.tmj\");")}}
                while (true)
                {
                    Video.WaitVBlank();
                    Sprite.Draw(Box, 128, 96, 0, {{(flipped ? "true" : "false")}});
                }
            }
            """,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        var machine = Boot(build.Rom);

        // Some cell of the row selects the sprite palette (name table attribute bit 3), and the build report names the
        // tiles that do and the sprite entries the scene fills.
        var attributes = Enumerable.Range(0, 21).Select(cell => machine.Vram((ushort)(NameTable + (cell * 2) + 1), 1)[0]).ToArray();
        Assert.Contains(attributes, attribute => (attribute & 0x08) != 0);
        using var report = JsonDocument.Parse(MasterSystemBuildReportProjection.Serialize(build, MasterSystemProfile.MasterSystem));
        var scene = Assert.Single(report.RootElement.GetProperty("spritePaletteTiles").EnumerateArray());
        Assert.Equal(
            Enumerable.Range(0, 21).Where(cell => (attributes[cell] & 0x08) != 0).Select(cell => $"tiles:{cell}"),
            scene.GetProperty("tiles").EnumerateArray().Select(tile => tile.GetString()));
        Assert.All(scene.GetProperty("entries").EnumerateArray(), entry => Assert.InRange(entry.GetInt32(), 17, 31));

        // Every tile and the sprite show their art's colors exactly.
        var pixels = machine.ScreenPixels();
        var width = machine.Vdp.Width;
        for (var x = 0; x < 21 * 8; x++)
        {
            Assert.True(Pixel(Distinct((x / 8) + 1)) == pixels[(4 * width) + x], $"tile {(x / 8) + 1} at x {x}");
        }

        for (var x = 0; x < 8; x++)
        {
            Assert.Equal(Pixel((x < 4) != flipped ? ((byte)0xFF, (byte)0xFF, (byte)0xFF) : Red), pixels[(100 * width) + 128 + x]);
        }

        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void A_tile_in_the_sprite_palette_leaves_the_color_every_scene_tile_shares_at_its_nearest()
    {
        // Emberwick's grass, tree and bush beside 21 tiles of a distinct color each, more than palette 0 holds. Grass
        // covers the map; the bush holds grass and a gray green whose nearest color is the grass's, #55AA55. The grass,
        // which every palette shows at entry 0, keeps that nearest color, which the bush's tile alone would move, and
        // the tree's two ring greens stay apart.
        (byte R, byte G, byte B) grass = (0x48, 0x98, 0x48), darkRing = (0x28, 0x58, 0x30), lightRing = (0x28, 0x68, 0x40), trunk = (0x28, 0x28, 0x28), bush = (0x50, 0x80, 0x70);
        var directory = TempDirectory();
        TestPng.Write(Path.Combine(directory, "tiles.png"), 8 * 24, 8, (x, y) => (x / 8) switch
        {
            21 => grass,
            22 => ((y * 8) + (x % 8)) switch { < 28 => darkRing, < 48 => lightRing, < 59 => grass, _ => trunk },
            23 => ((y * 8) + (x % 8)) switch { < 15 => bush, < 30 => (0x78, 0xB8, 0x90), < 44 => grass, < 54 => trunk, < 61 => (0xB0, 0xE8, 0xB8), _ => (0x28, 0x58, 0x28) },
            var tile => Distinct(tile + 1),
        });
        int[] row = [.. Enumerable.Range(1, 24), .. Enumerable.Repeat(24, 8)];
        WriteMap(Path.Combine(directory, "map.tmj"), width: 32, height: 24, [.. row, .. Enumerable.Repeat(22, 32 * 23)], backgroundColor: null, tileCount: 24);

        var machine = Boot(directory, "Video.Init();\nScene.Load(\"map.tmj\");\nwhile (true) { Video.WaitVBlank(); }");

        var pixels = machine.ScreenPixels();
        var width = machine.Vdp.Width;
        Assert.Equal(Pixel((0x55, 0xAA, 0x55)), pixels[(4 * width) + (21 * 8) + 4]);
        Assert.Equal(Pixel((0x55, 0xAA, 0x55)), pixels[(100 * width) + 128]);
        Assert.NotEqual(pixels[22 * 8], pixels[(3 * width) + (22 * 8) + 4]);
        Assert.Equal(0, machine.ResetCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Activated_scenes_each_bring_their_tiles_and_colors_of_the_sprite_palette(bool gameGear)
    {
        // Two scenes of 21 tile colors over black in their fifth row, more than palette 0 holds, which differ in all but
        // black: each fills the sprite palette's free entries with its own colors, and switching back and forth shows
        // each exactly, on the Game Gear in its window, which shows the scene from its corner.
        var directory = TempDirectory();
        foreach (var (scene, offset) in new[] { ("one", 1), ("two", 22) })
        {
            Directory.CreateDirectory(Path.Combine(directory, scene));
            TestPng.Write(Path.Combine(directory, scene, "tiles.png"), 8 * 21, 8, (x, _) => Distinct((x / 8) + offset));
            int[] row = [.. Enumerable.Range(1, 21), .. Enumerable.Repeat(0, 11)];
            WriteMap(Path.Combine(directory, scene, "map.tmj"), width: 32, height: 24, [.. Enumerable.Repeat(0, 32 * 4), .. row, .. Enumerable.Repeat(0, 32 * 19)], backgroundColor: "#000000", tileCount: 21);
        }

        var machine = new MasterSystemTestMachine(
            MasterSystemRomCompiler.CompileSource(
                """
                import RetroSharp.Portable2D;
                SceneAsset One = Scene.Load("one/map.tmj");
                SceneAsset Two = Scene.Load("two/map.tmj");
                void Main()
                {
                    u8 ticks = 0;
                    Video.Init();
                    Scene.BeginActivate(One);
                    while (true)
                    {
                        Video.WaitVBlank();
                        ticks += 1;
                        if (ticks == 60) { Scene.BeginActivate(Two); }
                        if (ticks == 120) { Scene.BeginActivate(One); }
                        Scene.AdvanceActivation();
                    }
                }
                """,
                directory,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
                profile: gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem),
            gameGear);

        void AssertShows(int offset, string context)
        {
            var nameTable = machine.Vram(NameTable, 32 * 28 * 2);
            Assert.Contains(Enumerable.Range(0, 32 * 28), cell => (nameTable[(cell * 2) + 1] & 0x08) != 0);
            var pixels = machine.ScreenPixels();
            var width = machine.Vdp.Width;
            for (var x = 0; x < Math.Min(width, 21 * 8); x++)
            {
                Assert.True(Pixel(Distinct((x / 8) + offset)) == pixels[(36 * width) + x], $"{context}: tile {(x / 8) + 1} at x {x}");
            }
        }

        machine.RunFrames(40);
        AssertShows(1, "scene one");
        machine.RunFrames(60);
        AssertShows(22, "scene two");
        machine.RunFrames(60);
        AssertShows(1, "scene one again");
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Streamed_columns_and_rows_and_set_tiles_keep_each_tile_in_its_palette()
    {
        // A 64x48 scene of 21 colors over black: its fifth and 41st rows run the tiles in turn. The camera scrolls right a
        // screen, which streams every column it shows, then down, which streams every row; Scene.SetTile then draws the
        // first 24 shown columns' tiles (the changes a scene holds, 25 at most) into the 43rd row alike, one a frame. Every tile shows its own color wherever it was written.
        var directory = TempDirectory();
        TestPng.Write(Path.Combine(directory, "tiles.png"), 8 * 21, 8, (x, _) => Distinct((x / 8) + 1));
        int[] Row(int y) => [.. Enumerable.Range(0, 64).Select(x => y is 4 or 40 ? (x % 21) + 1 : 0)];
        WriteMap(Path.Combine(directory, "map.tmj"), width: 64, height: 48, [.. Enumerable.Range(0, 48).SelectMany(Row)], backgroundColor: "#000000", tileCount: 21, namesTiles: true);
        var setTiles = string.Concat(Enumerable.Range(32, 24).Select(column => $"if (step == {column - 31}) {{ Scene.SetTile({column * 8}, {42 * 8}, \"t{(column % 21) + 1}\"); }} "));

        var machine = Boot(MasterSystemRomCompiler.CompileSource(
            $$"""
            import RetroSharp.Portable2D;
            void Main()
            {
                i16 x = 0;
                i16 y = 0;
                u8 step = 0;
                u8 ticks = 0;
                Video.Init();
                Scene.Load("map.tmj");
                Camera.Init(64, 0, 48);
                while (true)
                {
                    if (ticks < 255) { ticks += 1; }
                    if (x < 256) { x += 4; }
                    else if (ticks > 120 && y < 192) { y += 4; }
                    else if (y == 192 && step < 24) { step += 1; {{setTiles}} }
                    Camera.SetPosition(x, y);
                    Video.WaitVBlank();
                    Camera.Apply();
                }
            }
            """,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create())));

        void AssertRow(int mapRow, int cameraY, string context, int columns = 32)
        {
            var pixels = machine.ScreenPixels();
            var width = machine.Vdp.Width;
            var screenY = (mapRow * 8) + 4 - cameraY;
            // The camera blanks the screen's leftmost column.
            for (var x = 8; x < columns * 8; x++)
            {
                Assert.True(Pixel(Distinct((((256 + x) / 8) % 21) + 1)) == pixels[(screenY * width) + x], $"{context}: x {x}");
            }
        }

        machine.RunFrames(90);
        AssertRow(4, 0, "streamed columns");
        machine.RunFrames(100);
        AssertRow(40, 192, "streamed rows");
        machine.RunFrames(60);
        AssertRow(42, 192, "set tiles", columns: 24);
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Animated_tiles_show_each_frame_in_one_palette_with_their_cells_in_place()
    {
        // Eleven 16x16 animated tiles over black, each of two frames, tiles i and i + 11, which hold 22 colors between
        // them, more than palette 0 holds: each 8x8 cell is its tile's color with a black dot where the cell lies. Both
        // frames of a tile show their art exactly, whichever palette their tile takes.
        var directory = TempDirectory();
        TestPng.Write(Path.Combine(directory, "tiles.png"), 16 * 22, 16, (x, y) =>
            (x % 8, y % 8) == (1 + (x % 16 / 8) + (2 * (y / 8)), 1) ? ((byte)0, (byte)0, (byte)0) : Distinct((x / 16) + 1));
        var animations = string.Join(", ", Enumerable.Range(0, 11).Select(id =>
            $$"""{ "id": {{id}}, "animation": [{ "tileid": {{id}}, "duration": 1000 }, { "tileid": {{id + 11}}, "duration": 1000 }] }"""));
        int[] row = [.. Enumerable.Range(1, 11), .. Enumerable.Repeat(0, 5)];
        File.WriteAllText(Path.Combine(directory, "map.tmj"), $$"""
            { "type": "map", "orientation": "orthogonal", "infinite": false, "width": 16, "height": 12, "tilewidth": 16, "tileheight": 16,
              "backgroundcolor": "#000000",
              "properties": [{ "name": "retrosharpStreamY", "type": "int", "value": 0 }],
              "tilesets": [{ "firstgid": 1, "name": "tiles", "tilewidth": 16, "tileheight": 16, "tilecount": 22, "columns": 22,
                "image": "tiles.png", "imagewidth": 352, "imageheight": 16, "tiles": [{{animations}}] }],
              "layers": [{ "type": "tilelayer", "name": "scene", "width": 16, "height": 12,
                "data": [{{string.Join(", ", [.. Enumerable.Repeat(0, 16), .. row, .. Enumerable.Repeat(0, 16 * 10)])}}] }] }
            """);

        var machine = Boot(directory, """
            Video.Init();
            Scene.Load("map.tmj");
            while (true) { Video.WaitVBlank(); }
            """);

        void AssertFrame(int frame)
        {
            var pixels = machine.ScreenPixels();
            var width = machine.Vdp.Width;
            for (var y = 0; y < 16; y++)
            {
                for (var x = 0; x < 11 * 16; x++)
                {
                    var dot = (x % 8, y % 8) == (1 + (x % 16 / 8) + (2 * (y / 8)), 1);
                    var expected = dot ? Pixel((0, 0, 0)) : Pixel(Distinct((x / 16) + 1 + (11 * frame)));
                    Assert.True(expected == pixels[((16 + y) * width) + x], $"frame {frame}: pixel ({x}, {y})");
                }
            }
        }

        AssertFrame(0);
        machine.RunFrames(75);
        AssertFrame(1);
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void A_hud_drawn_with_sprites_keeps_entries_for_its_glyphs_beside_a_scene_in_the_sprite_palette()
    {
        // A scene of 40 colors, more than both palettes hold, under a camera that scrolls down, so the HUD is drawn with
        // sprites: its font's two colors keep two entries of the sprite palette, which the scene's tiles leave them.
        var directory = TempDirectory();
        TestPng.Write(Path.Combine(directory, "tiles.png"), 8 * 40, 8, (x, _) => Distinct(x / 8));
        TestPng.Write(Path.Combine(directory, "font.png"), 8, 8, (x, _) => x < 4 ? ((byte)0xFF, (byte)0xFF, (byte)0xFF) : ((byte)0xFF, (byte)0x55, (byte)0xFF));
        WriteMap(Path.Combine(directory, "map.tmj"), width: 40, height: 48, [.. Enumerable.Range(1, 40), .. Enumerable.Repeat(0, 40 * 47)], backgroundColor: null, tileCount: 40);

        var build = MasterSystemRomCompiler.CompileSourceWithReport(
            """
            import RetroSharp.Portable2D;
            FontAsset Ui = Font.Asset("font.png", "A");
            void Main()
            {
                i16 y = 0;
                Video.Init();
                Scene.Load("map.tmj");
                Camera.Init(40, 0, 48);
                while (true)
                {
                    Hud.Print(Ui, 0, 0, "A");
                    if (y < 100) { y += 1; }
                    Camera.SetPosition(0, y);
                    Video.WaitVBlank();
                    Camera.Apply();
                }
            }
            """,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));

        using var report = JsonDocument.Parse(MasterSystemBuildReportProjection.Serialize(build, MasterSystemProfile.MasterSystem));
        Assert.StartsWith("sprites", report.RootElement.GetProperty("hud").GetProperty("shown").GetString(), StringComparison.Ordinal);
        Assert.NotEmpty(report.RootElement.GetProperty("spritePaletteTiles").EnumerateArray());
        Assert.DoesNotContain(build.Warnings, warning => warning.Message.StartsWith("Font 'Ui'", StringComparison.Ordinal));
    }

    [Fact]
    public void A_scene_whose_background_tiles_reach_another_scenes_sprite_palette_tiles_fails_naming_both()
    {
        // Scene "many" has 248 distinct two-color tiles, 6 to 253 in palette 0; scene "rich" shows some of its 21 colors'
        // tiles in the sprite palette from 255 down, past 253.
        var directory = TempDirectory();
        Directory.CreateDirectory(Path.Combine(directory, "many"));
        Directory.CreateDirectory(Path.Combine(directory, "rich"));
        TestPng.Write(Path.Combine(directory, "many", "tiles.png"), 8 * 248, 8, (x, y) => (((x / 8) >> (y % 8)) & 1) == 1 && x % 8 == 0 ? Red : Blue);
        WriteMap(Path.Combine(directory, "many", "map.tmj"), width: 248, height: 1, Enumerable.Range(1, 248).ToArray(), backgroundColor: "#000000", tileCount: 248);
        TestPng.Write(Path.Combine(directory, "rich", "tiles.png"), 8 * 21, 8, (x, _) => Distinct((x / 8) + 1));
        WriteMap(Path.Combine(directory, "rich", "map.tmj"), width: 21, height: 1, Enumerable.Range(1, 21).ToArray(), backgroundColor: "#000000", tileCount: 21);

        var exception = Assert.ThrowsAny<Exception>(() => MasterSystemRomCompiler.CompileSource(
            """
            import RetroSharp.Portable2D;
            SceneAsset Many = Scene.Load("many/map.tmj");
            SceneAsset Rich = Scene.Load("rich/map.tmj");
            void Main()
            {
                Video.Init();
                Scene.BeginActivate(Many);
                while (true) { Video.WaitVBlank(); Scene.AdvanceActivation(); }
            }
            """,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create())));

        Assert.Contains("Scene 'Many' needs tiles 6 to 253 in the Master System background palette, but scene 'Rich' shows tiles from", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Art_with_more_colors_than_the_background_palette_is_quantized_with_a_warning()
    {
        // 40 tiles of one distinct RGB222 color each, more than the 16 entries of palette 0 and the 15 the sprite
        // palette has free.
        var directory = TempDirectory();
        TestPng.Write(Path.Combine(directory, "tiles.png"), 8 * 40, 8, (x, _) => Distinct(x / 8));
        WriteMap(Path.Combine(directory, "map.tmj"), width: 40, height: 1, Enumerable.Range(1, 40).ToArray(), backgroundColor: null, tileCount: 40);

        var result = MasterSystemRomCompiler.CompileSourceWithReport(
            "import RetroSharp.Portable2D;\nvoid Main()\n{\nVideo.Init();\nScene.Load(\"map.tmj\");\nwhile (true) { Video.WaitVBlank(); }\n}\n",
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));

        Assert.Contains(result.Warnings, warning => warning.Message.Contains("colors are quantized", StringComparison.Ordinal));
    }

    [Fact]
    public void Tones_of_one_tile_that_only_a_far_shade_would_separate_merge_with_a_warning_naming_them()
    {
        // Two grays 4 apart both nearest #555555; black and #AAAAAA lie further from each than their contrast is worth.
        var directory = TempDirectory();
        TestPng.Write(Path.Combine(directory, "tiles.png"), 8, 8, (x, _) => x < 4 ? ((byte)0x50, (byte)0x50, (byte)0x50) : ((byte)0x5C, (byte)0x5C, (byte)0x5C));
        WriteMap(Path.Combine(directory, "map.tmj"), width: 1, height: 1, [1], backgroundColor: null, tileCount: 1);

        var result = MasterSystemRomCompiler.CompileSourceWithReport(
            "import RetroSharp.Portable2D;\nvoid Main()\n{\nVideo.Init();\nScene.Load(\"map.tmj\");\nwhile (true) { Video.WaitVBlank(); }\n}\n",
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));

        Assert.Equal(
            ["Tiled map 'map.tmj' shows tones of one tile, or of tiles side by side, as one Master System color: #505050 and #5C5C5C as #555555. Draw them further apart in a .sms.png tileset variant."],
            result.Warnings.Select(warning => warning.Message));
    }

    [Fact]
    public void Tones_of_tiles_side_by_side_that_only_a_far_shade_would_separate_merge_with_a_warning_naming_them()
    {
        // The grays of the case above, each a tile of its own, placed side by side (#4160).
        var directory = TempDirectory();
        TestPng.Write(Path.Combine(directory, "tiles.png"), 16, 8, (x, _) => x < 8 ? ((byte)0x50, (byte)0x50, (byte)0x50) : ((byte)0x5C, (byte)0x5C, (byte)0x5C));
        WriteMap(Path.Combine(directory, "map.tmj"), width: 2, height: 1, [1, 2], backgroundColor: null, tileCount: 2);

        var result = MasterSystemRomCompiler.CompileSourceWithReport(
            "import RetroSharp.Portable2D;\nvoid Main()\n{\nVideo.Init();\nScene.Load(\"map.tmj\");\nwhile (true) { Video.WaitVBlank(); }\n}\n",
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));

        Assert.Equal(
            ["Tiled map 'map.tmj' shows tones of one tile, or of tiles side by side, as one Master System color: #505050 and #5C5C5C as #555555. Draw them further apart in a .sms.png tileset variant."],
            result.Warnings.Select(warning => warning.Message));
    }

    [Fact]
    public void A_tone_beside_the_maps_background_color_that_merges_with_it_warns_naming_both()
    {
        // The lighter gray of the case above, beside an empty cell that shows the darker one as the map's background.
        var directory = TempDirectory();
        TestPng.Write(Path.Combine(directory, "tiles.png"), 8, 8, (_, _) => ((byte)0x5C, (byte)0x5C, (byte)0x5C));
        WriteMap(Path.Combine(directory, "map.tmj"), width: 2, height: 1, [1, 0], backgroundColor: "#505050", tileCount: 1);

        var result = MasterSystemRomCompiler.CompileSourceWithReport(
            "import RetroSharp.Portable2D;\nvoid Main()\n{\nVideo.Init();\nScene.Load(\"map.tmj\");\nwhile (true) { Video.WaitVBlank(); }\n}\n",
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));

        Assert.Equal(
            ["Tiled map 'map.tmj' shows tones of one tile, or of tiles side by side, as one Master System color: #505050 and #5C5C5C as #555555. Draw them further apart in a .sms.png tileset variant."],
            result.Warnings.Select(warning => warning.Message));
    }

    [Fact]
    public void Quantized_tiled_world_weights_colors_by_tile_placement_count()
    {
        // 17 distinct RGB222 tiles (exceeding 16 background entries): tile 17 carries only 1 pixel of its own
        // color (#555500, close to neighbors) on top of tile 1's black, so with equal tile weight it is dropped;
        // placed 100 times on the map (100 weighted pixels vs 64 for each 1-off tile), it is kept in CRAM.
        var directory = TempDirectory();
        var colors = new (byte R, byte G, byte B)[]
        {
            (0x00, 0x00, 0x00), (0xFF, 0x00, 0x00), (0x00, 0xFF, 0x00), (0x00, 0x00, 0xFF),
            (0xFF, 0xFF, 0x00), (0xFF, 0x00, 0xFF), (0x00, 0xFF, 0xFF), (0xFF, 0xFF, 0xFF),
            (0xAA, 0x00, 0x00), (0x00, 0xAA, 0x00), (0x00, 0x00, 0xAA), (0xAA, 0xAA, 0x00),
            (0xAA, 0x00, 0xAA), (0x00, 0xAA, 0xAA), (0xAA, 0xAA, 0xAA), (0x55, 0xAA, 0xFF),
            (0x55, 0x55, 0x00),
        };
        TestPng.Write(Path.Combine(directory, "tiles.png"), 8 * colors.Length, 8, (x, y) =>
        {
            var tile = x / 8;
            if (tile == 16)
            {
                return x % 8 == 0 && y == 0 ? colors[16] : colors[0];
            }

            return colors[tile];
        });
        var gids = Enumerable.Range(1, 16).Concat(Enumerable.Repeat(17, 100)).ToArray();
        WriteMap(Path.Combine(directory, "map.tmj"), width: gids.Length, height: 1, gids, backgroundColor: null, tileCount: colors.Length);

        var imported = MasterSystemTiledWorldImporter.Import(MasterSystemProfile.MasterSystem, Path.Combine(directory, "map.tmj"));

        var expectedCram = MasterSystemProfile.MasterSystem.CramFromIdentity(TargetColorPalette.Rgb222.Identity(new PaletteRgb(0x55, 0x55, 0x00)));
        Assert.Contains(expectedCram, imported.BackgroundColors.OfType<ushort>());
    }

    [Fact]
    public void A_tiled_world_in_a_banked_program_boots_like_a_flat_one()
    {
        var directory = TempDirectory();
        TestPng.Write(Path.Combine(directory, "tiles.png"), 16, 8, (x, y) => x < 8 ? (x + y) % 2 == 0 ? Red : Green : Blue);
        WriteMap(Path.Combine(directory, "map.tmj"), width: 4, height: 2, [1, 2, 0, 1, 2, 2, 1, 0], backgroundColor: "#ffff00");
        const string body = "Video.Init();\nScene.Load(\"map.tmj\");\nwhile (true) { Video.WaitVBlank(); }";

        var flat = Boot(directory, body);
        var bankedBuild = MasterSystemBankCrossing.Compile(Source(body), directory);
        MasterSystemBankCrossing.AssertMainInCodeBank(bankedBuild);
        var banked = Boot(bankedBuild.Rom);

        Assert.True(banked.Peek(Layout.ProgramBank.Current) >= 2, "the program is not banked");
        Assert.Equal(flat.Vram(0, 16 * 32), banked.Vram(0, 16 * 32));
        Assert.Equal(flat.Vram(NameTable, 2 * 32 * 2), banked.Vram(NameTable, 2 * 32 * 2));
        Assert.Equal(flat.Cram(0, 16), banked.Cram(0, 16));
        Assert.Equal(0, banked.ResetCount);
    }

    // The RGB222 color number n names, each channel two bits of it.
    private static (byte R, byte G, byte B) Distinct(int n) => ((byte)(n % 4 * 85), (byte)(n / 4 % 4 * 85), (byte)(n / 16 % 4 * 85));

    // The test machine reports pixels as 0xRRGGBB.
    private static uint Pixel((byte R, byte G, byte B) color) => (uint)((color.R << 16) | (color.G << 8) | color.B);

    // The palette entry of a 4bpp pixel: one bit from each of the row's four plane bytes.
    private static int PixelEntry(byte[] tile, int x, int y) =>
        Enumerable.Range(0, 4).Sum(plane => ((tile[(y * 4) + plane] >> (7 - x)) & 1) << plane);

    private static string Source(string body) => "import RetroSharp.Portable2D;\nvoid Main()\n{\n" + body + "\n}\n";

    private static MasterSystemTestMachine Boot(string directory, string body) => Boot(CompileWorld(directory, body).Rom);

    private static MasterSystemCompileResult CompileWorld(string directory, string body) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            Source(body),
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));

    private static MasterSystemTestMachine Boot(byte[] rom)
    {
        var machine = new MasterSystemTestMachine(rom);
        machine.RunFrames(BootFrames);
        return machine;
    }

    // A map of 8x8 tiles from tiles.png, its world layer the given gids; tile 2 is solid. With namesTiles, the tile of gid
    // n is named "t{n}" for Scene.SetTile.
    internal static void WriteMap(string path, int width, int height, int[] gids, string? backgroundColor, int tileCount = 2, int streamY = 0, string? solidTileName = null, bool namesTiles = false)
    {
        var solidName = solidTileName is null ? "" : $", {{ \"name\": \"name\", \"type\": \"string\", \"value\": \"{solidTileName}\" }}";
        static string Named(int id) => $"{{ \"name\": \"name\", \"type\": \"string\", \"value\": \"t{id + 1}\" }}";
        var named = namesTiles ? string.Concat(Enumerable.Range(0, tileCount).Where(id => id != 1).Select(id => $", {{ \"id\": {id}, \"properties\": [ {Named(id)} ] }}")) : "";
        if (namesTiles)
        {
            solidName = ", " + Named(1);
        }

        var background = backgroundColor is null ? "" : $"\"backgroundcolor\": \"{backgroundColor}\",";
        File.WriteAllText(path, $$"""
            {
              "type": "map",
              "orientation": "orthogonal",
              "infinite": false,
              "width": {{width}},
              "height": {{height}},
              "tilewidth": 8,
              "tileheight": 8,
              {{background}}
              "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": {{streamY}} } ],
              "tilesets": [
                {
                  "firstgid": 1,
                  "name": "tiles",
                  "tilewidth": 8,
                  "tileheight": 8,
                  "tilecount": {{tileCount}},
                  "columns": {{tileCount}},
                  "image": "tiles.png",
                  "imagewidth": {{tileCount * 8}},
                  "imageheight": 8,
                  "tiles": [ { "id": 1, "properties": [ { "name": "retrosharpCollision", "type": "string", "value": "solid" }{{solidName}} ] }{{named}} ]
                }
              ],
              "layers": [
                { "type": "tilelayer", "name": "scene", "width": {{width}}, "height": {{height}}, "data": [{{string.Join(", ", gids)}}] }
              ]
            }
            """);
    }

    internal static string TempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-sms-tiled-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }
}
