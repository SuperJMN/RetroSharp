namespace RetroSharp.NES.Tests;

using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// A setup Text.Print over a NES scene (#3292): the glyphs take background tiles 6 on, before every scene's own tiles,
/// copied into every scene's CHR set, and share the colors of the scene's palette 0; a scene with no room beside them
/// fails the build, naming the font, its glyphs and the scene. A run-time print's glyphs take the colors most scenes
/// show under its cells, and the build names the others (#3324); a split HUD's font keeps its colors in palette 0 (#3478).
/// </summary>
public sealed class NesSceneGlyphTests : IDisposable
{
    private const uint White = 0xFFFFFF;
    private const uint Black = 0x000000;
    private const string Prefix = "import RetroSharp.Portable2D;\n";

    private readonly string directory = Directory.CreateTempSubdirectory("retrosharp-nes-scene-glyphs-").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    // The scene draws in black and white over a green backdrop: every cell but the printed one shows as without the
    // print, so the scene's tiles and palette stay its own, and the glyph's white and black columns show the scene's
    // white and black, its transparent ones the backdrop.
    [Theory]
    [InlineData("", "Scene.Load(\"room.tmj\");")]
    [InlineData("SceneAsset Room = Scene.Load(\"room.tmj\");", "")]
    public void A_glyph_over_a_scene_shares_its_colors_and_leaves_its_cells(string declaration, string load)
    {
        WriteScene("room.tmj", tiles: 4, backdrop: "#00FF00");
        WriteFont(glyphs: 1);
        string Program(string print) => $$"""
            FontAsset Ui = Font.Asset("font.png", "A");
            {{declaration}}

            void Main() { Video.Init(); {{load}} {{print}} while (true) { Video.WaitVBlank(); } }
            """;

        var without = Screen(Run(Program(string.Empty)));
        var build = Compile(Program("Text.Print(Ui, 2, 6, \"A\");"));
        var with = Run(build);

        var shown = Screen(with);
        Assert.Equal(Outside(without, column: 2, row: 6), Outside(shown, column: 2, row: 6));
        var (ink, paper) = (with.BackgroundColor(0, 0), with.BackgroundColor(7, 7));
        Assert.Equal(
            Enumerable.Range(0, 64).Select(pixel => FontPixel(0, pixel % 8, pixel / 8) switch { White => paper, Black => ink, _ => with.PpuVram(0x3F00) }),
            CellPixels(with, column: 2, row: 6));
        Assert.DoesNotContain(build.Report.AssetWarnings, warning => warning.Message.StartsWith("Font 'Ui'", StringComparison.Ordinal));
    }

    // A strip numbers its tiles after the glyphs as a loaded scene does: every cell but the printed one shows as it does
    // without the print, and the printed one shows the glyph's tile: its white pixels one index the strip's palette 0
    // colors, its transparent ones the backdrop's (its black may share the strip's black backdrop).
    [Fact]
    public void A_strip_shows_its_own_tiles_beside_a_print()
    {
        File.Copy(TestRepository.File("samples/world-strip/assets/backgrounds/corridor.png"), Path.Combine(directory, "corridor.png"));
        WriteFont(glyphs: 1);
        string Program(string print) => $$"""
            FontAsset Ui = Font.Asset("font.png", "A");

            void Main() { Video.Init(); Scene.Strip("corridor.png", border: 16, fill: 8); {{print}} while (true) { Video.WaitVBlank(); } }
            """;

        var without = Screen(Run(Compile(Program(string.Empty))));
        var with = Run(Compile(Program("Text.Print(Ui, 2, 6, \"A\");")));

        Assert.True(without.Distinct().Count() > 1, "the strip shows");
        Assert.Equal(Outside(without, column: 2, row: 6), Outside(Screen(with), column: 2, row: 6));
        Assert.Equal(6, with.PpuVram(0x2000 + (6 * 32) + 2));
        var indexes = GlyphIndexes(with, glyph: 0);
        int[] Where(uint? color) => [.. indexes.Where((_, pixel) => FontPixel(0, pixel % 8, pixel / 8) == color).Distinct()];
        Assert.NotEqual(0, Assert.Single(Where(White)));
        Assert.Equal(0, Assert.Single(Where(null)));
    }

    // Two declared scenes, each activated in turn: after each, the PPU's background table holds the same glyphs from tile
    // 6, the font's black one index and its transparent pixels index 0, and the scene's first cell its own first tile
    // after them; the build report gives the glyphs tile 6 on, whatever sprite tiles the program has.
    [Fact]
    public void An_activation_of_each_scene_shows_the_glyph_tiles_in_its_chr_set()
    {
        WriteScene("one.tmj", tiles: 3);
        WriteScene("two.tmj", tiles: 3, firstPattern: 3);
        WriteFont(glyphs: 2);
        TestPng.Write(Path.Combine(directory, "hero.png"), 16, 16, (_, _) => ((byte R, byte G, byte B)?)(255, 0, 255));
        var build = Compile(
            """
            SpriteAsset Hero = Sprite.Asset("hero.png", 16, 16);
            FontAsset Ui = Font.Asset("font.png", "AB");
            SceneAsset One = Scene.Load("one.tmj");
            SceneAsset Two = Scene.Load("two.tmj");

            void Main()
            {
                Video.Init();
                Text.Print(Ui, 2, 6, "BA");
                Scene.BeginActivate(One);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                u8 frames = 0;
                while (frames < 60) { Video.WaitVBlank(); frames += 1; }
                Scene.BeginActivate(Two);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """);
        var cpu = new NesTestCpu(build.Rom);

        cpu.RunFrames(30);
        var first = (Tile: cpu.PpuVram(0x2000), Pattern: ScenePattern(cpu), Glyphs: GlyphTiles(cpu));
        cpu.RunFrames(200);
        var second = (Tile: cpu.PpuVram(0x2000), Pattern: ScenePattern(cpu), Glyphs: GlyphTiles(cpu));

        var font = Assert.Single(build.Report.Fonts);
        Assert.Equal(("AB", 6), (font.Glyphs, font.FirstTile));
        Assert.Equal((8, 8), (first.Tile, second.Tile));
        Assert.NotEqual(first.Pattern, second.Pattern);
        Assert.Equal(first.Glyphs, second.Glyphs);
        int[] Where(uint? color) => [.. first.Glyphs.Where((_, pixel) => FontPixel(pixel / 64, pixel % 8, pixel % 64 / 8) == color).Distinct()];
        Assert.NotEqual(0, Assert.Single(Where(Black)));
        Assert.Equal(0, Assert.Single(Where(null)));
    }

    // A run-time print shows over every scene the program activates (#3324), and its glyphs are painted once, for the
    // palette most scenes show under its cells, the first declared scene's on a tie: over One, activated last, the glyph
    // shows the font's white, black and transparent pixels as the scene's own white, black and backdrop, although its
    // white over black orders them otherwise than the palette the setup starts from, and Two, declared first, draws in
    // red over blue; the build warns at the font a run-time print uses, not at one only setup prints use, naming the
    // scenes whose palette shows the font's colors otherwise. Scenes of one palette get no warning.
    [Theory]
    [InlineData(true, "Font 'Ui' shows #000000 and #FFFFFF in other colors at run time over scene 'Two', whose NES background palette holds other colors where the glyphs take theirs; draw the font in colors every scene's palette holds at the same entries, or draw the text with tiles of each scene's tileset.")]
    [InlineData(false, null)]
    public void A_run_time_print_keeps_the_colors_most_scenes_show_and_warns_naming_the_others(bool redOverBlue, string? warning)
    {
        WriteScene("two.tmj", tiles: 3, firstPattern: 3, ink: redOverBlue ? 0xFF0000 : White, paper: redOverBlue ? 0x0000FF : Black);
        WriteScene("one.tmj", tiles: 3, ink: White, paper: Black);
        WriteScene("three.tmj", tiles: 3, firstPattern: 6, ink: White, paper: Black);
        WriteFont(glyphs: 2);
        var build = Compile(
            """
            FontAsset Title = Font.Asset("font.png", "AB");
            FontAsset Ui = Font.Asset("font.png", "AB");
            SceneAsset Two = Scene.Load("two.tmj");
            SceneAsset One = Scene.Load("one.tmj");
            SceneAsset Three = Scene.Load("three.tmj");

            void Main()
            {
                Video.Init();
                Text.Print(Title, 2, 6, "BA");
                Scene.BeginActivate(Two);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Scene.BeginActivate(Three);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Scene.BeginActivate(One);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                while (true) { Text.Print(Ui, 2, 6, "AB"); Video.WaitVBlank(); }
            }
            """);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(300);

        var (white, black) = (cpu.BackgroundColor(0, 0), cpu.BackgroundColor(7, 7));
        Assert.Equal(
            Enumerable.Range(0, 64).Select(pixel => FontPixel(0, pixel % 8, pixel / 8) switch { White => white, Black => black, _ => cpu.PpuVram(0x3F00) }),
            CellPixels(cpu, column: 2, row: 6));
        Assert.Equal(
            warning is null ? [] : [warning],
            build.Report.AssetWarnings.Where(diagnostic => diagnostic.Message.StartsWith("Font '", StringComparison.Ordinal)).Select(diagnostic => diagnostic.Message));
    }

    // A print's cell shows the palette the scene's attributes give its 16x16 area (#3324): Room draws red over blue with a
    // green last row, but for the areas of columns 0 to 3 and 28 to 31 of rows 6 and 7, which it draws white over black in
    // a palette of their own, so a print there shows the font's white, black and transparent pixels as that area's white,
    // black and the backdrop.
    [Fact]
    public void A_run_time_print_shows_the_colors_of_the_palette_under_its_cells()
    {
        var cpu = new NesTestCpu(CompileRoom("Text.Print(Ui, 2, 6, \"AB\");").Rom);
        cpu.RunFrames(120);

        Assert.True((cpu.PpuVram(0x23C0 + 8) >> 6 & 3) != 0, "Room's white over black area takes palette 0, which the glyphs would show without the attributes.");
        var (white, black) = (cpu.BackgroundColor(16, 56), cpu.BackgroundColor(23, 63));
        Assert.Equal(
            Enumerable.Range(0, 64).Select(pixel => FontPixel(0, pixel % 8, pixel / 8) switch { White => white, Black => black, _ => cpu.PpuVram(0x3F00) }),
            CellPixels(cpu, column: 2, row: 6));
    }

    // Each font is painted for, and judged against, the palettes under the cells its own prints reach (#3324): a print
    // within a white over black area gets no warning, nor do two at both ends of row 6, though the cells between them
    // are red over blue; one from column 3 lies in both palettes, and its glyphs, painted for the palette of its first
    // cell, show the font's colors otherwise in the other one, so the build names the scene; and of two fonts, the one
    // printed over the white over black area gets no warning while the one printed over red over blue, painted for it,
    // has no room there for the font's white (the palette's spare entry holds black).
    [Theory]
    [InlineData("Text.Print(Ui, 2, 6, \"AB\");", null)]
    [InlineData("Text.Print(Ui, 0, 6, \"AB\"); Text.Print(Ui, 30, 6, \"AB\");", null)]
    [InlineData("Text.Print(Ui, 3, 6, \"AB\");", "Font 'Ui' shows #000000 and #FFFFFF in other colors at run time over scene 'Room', whose NES background palette holds other colors where the glyphs take theirs; draw the font in colors every scene's palette holds at the same entries, or draw the text with tiles of each scene's tileset.")]
    [InlineData("Text.Print(Title, 0, 6, \"AB\"); Text.Print(Ui, 0, 20, \"AB\");", "Font 'Ui' has 1 color the NES background palette has no room for, #FFFFFF, which shows as the nearest color it holds; draw the font in fewer colors or in colors the palette already holds, or supply a .nes.png variant of it.")]
    public void Each_font_is_judged_against_the_palettes_under_its_own_prints(string prints, string? warning)
    {
        var build = CompileRoom(prints);

        Assert.Equal(
            warning is null ? [] : [warning],
            build.Report.AssetWarnings.Where(diagnostic => diagnostic.Message.StartsWith("Font '", StringComparison.Ordinal)).Select(diagnostic => diagnostic.Message));
    }

    // A HUD under a camera that scrolls shows, from line 224 (#3477), through a split whose cells show palette 0 (#1226),
    // which keeps the HUD font's colors before the scene's (#3478), so the glyph shows the font's white and black and the
    // build does not warn about the font. Four tiles of three colors each fill the four palettes alone, so the scene merges a shade for the
    // font, which the build names, whether a map or a strip of the same image draws them, and whether or not the font
    // also prints over the playfield; a tile of four colors merges one whatever the font, which the build leaves to the
    // scene's own warning.
    [Theory]
    [InlineData("06 16 26,09 19 29,02 12 22,07 17 27", "Scene.Load(\"stage.tmj\");", "Camera.SetPosition(x, 0); Camera.Apply();", "NES image-backed scene 'stage.tmj' keeps the colors of font 'Ui', which the HUD prints, in background palette 0, so its art shows #A70000 as #D82800; draw the scene in fewer colors, or supply a .nes.png variant of it.")]
    [InlineData("06 16 26,09 19 29,02 12 22,07 17 27", "Scene.Load(\"stage.tmj\");", "Camera.SetPosition(x, 0); Camera.Apply(); Text.Print(Ui, 1, 1, \"A\");", "NES image-backed scene 'stage.tmj' keeps the colors of font 'Ui', which the HUD prints, in background palette 0, so its art shows #A70000 as #D82800; draw the scene in fewer colors, or supply a .nes.png variant of it.")]
    [InlineData("06 16 26,09 19 29,02 12 22,07 17 27", "Scene.Strip(\"stage.png\", border: 0, fill: 64);", "Camera.SetPosition(0, x); Camera.Apply();", "NES image-backed scene 'stage.png' keeps the colors of font 'Ui', which the HUD prints, in background palette 0, so its art shows #A70000 as #D82800; draw the scene in fewer colors, or supply a .nes.png variant of it.")]
    [InlineData("06 16 26 36,", "Scene.Load(\"stage.tmj\");", "Camera.SetPosition(x, 0); Camera.Apply();", "NES image-backed scene 'stage.tmj' with tilesets 'tiles' has tiles exceeding four colors per background palette; colors are quantized to four slots. Supply a .nes.png variant for exact art.")]
    public void A_split_hud_keeps_its_font_colors_and_names_the_shades_the_scene_merges_for_them(string colors, string load, string step, string sceneWarning)
    {
        var build = CompileHudOverStage(colors, load, step);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(30);
        cpu.RunUntilScanline(240);

        uint Shown(uint color) => (uint)NesPalette.HardwarePalette.Identity(new PaletteRgb((byte)(color >> 16), (byte)(color >> 8), (byte)color));
        Assert.Equal(
            Enumerable.Range(0, 64).Select(pixel => FontPixel(0, pixel % 8, pixel / 8) is { } color ? Shown(color) : cpu.PpuVram(0x3F00)),
            Enumerable.Range(0, 64).Select(pixel => cpu.BackgroundColor(8 + (pixel % 8), 224 + (pixel / 8))));
        Assert.DoesNotContain(build.Report.AssetWarnings, warning => warning.Message.StartsWith("Font 'Ui'", StringComparison.Ordinal));
        Assert.Equal([sceneWarning], SceneWarnings(build));
    }

    // A HUD under a camera that does not scroll the map shows in the scene's own last rows, whose palettes the scene's tiles
    // choose (#3324): the scene's palettes keep no font's colors, so the scene that fills them merges nothing.
    [Fact]
    public void A_hud_under_a_still_camera_leaves_the_scene_its_palettes()
    {
        Assert.Empty(SceneWarnings(CompileHudOverStage("06 16 26,09 19 29,02 12 22,07 17 27", "Scene.Load(\"stage.tmj\");", string.Empty)));
    }

    // A program that loads a stage of tiles of the colors given, by NES color, tiles split by commas, and prints in the HUD
    // with font Ui, doing step every frame. Each tile, two columns of the image wide, draws its colors in columns two pixels
    // wide, then the backdrop, which a tile of none draws whole; the map, 48x20 cells, repeats the image's columns.
    private NesRomBuildResult CompileHudOverStage(string colors, string load, string step)
    {
        var tiles = colors.Split(',').Select(tile => tile.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(color => Convert.ToByte(color, 16)).ToArray()).ToArray();
        TestPng.Write(Path.Combine(directory, "stage.png"), tiles.Length * 16, 8, (x, _) =>
            Rgb(NesPalette.Rgb(x % 8 / 2 < tiles[x / 16].Length ? tiles[x / 16][x % 8 / 2] : (byte)0x2D)));
        var data = Enumerable.Range(0, 48 * 20).Select(cell => (cell % 48 % (tiles.Length * 2)) + 1);
        File.WriteAllText(
            Path.Combine(directory, "stage.tmj"),
            $$"""
              {
                "type": "map", "orientation": "orthogonal", "infinite": false,
                "width": 48, "height": 20, "tilewidth": 8, "tileheight": 8,
                "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
                "tilesets": [ { "firstgid": 1, "name": "tiles", "tilewidth": 8, "tileheight": 8, "tilecount": {{tiles.Length * 2}}, "columns": {{tiles.Length * 2}},
                                "image": "stage.png", "imagewidth": {{tiles.Length * 16}}, "imageheight": 8 } ],
                "layers": [ { "type": "tilelayer", "name": "scene", "width": 48, "height": 20, "data": [{{string.Join(',', data)}}] } ]
              }
              """);
        WriteFont(glyphs: 1);
        return Compile(
            $$"""
            FontAsset Ui = Font.Asset("font.png", "A");

            void Main()
            {
                Video.Init();
                {{load}}
                Hud.Print(Ui, 1, 0, "A");
                u8 x = 0;
                while (true) { Video.WaitVBlank(); x += 1; {{step}} }
            }
            """);
    }

    // The warnings of the scene's palettes.
    private static IEnumerable<string> SceneWarnings(NesRomBuildResult build) =>
        build.Report.AssetWarnings.Where(warning => warning.Message.StartsWith("NES image-backed scene", StringComparison.Ordinal)).Select(warning => warning.Message);

    private static (byte R, byte G, byte B)? Rgb(PaletteRgb color) => (color.R, color.G, color.B);

    // Room, as above, activated, and the prints, of fonts Title and Ui, on every frame.
    private NesRomBuildResult CompileRoom(string prints)
    {
        TestPng.Write(Path.Combine(directory, "room.png"), 16, 8, (x, y) =>
            (x / 8, y, Bit(1, x % 8, y)) switch
            {
                (0, _, true) => ((byte R, byte G, byte B)?)(255, 255, 255),
                (0, _, false) => (0, 0, 0),
                (_, _, true) => (255, 0, 0),
                (_, 7, _) => (0, 171, 0),
                _ => (0, 0, 255),
            });
        var data = Enumerable.Range(0, 32 * 30).Select(cell => cell % 32 is < 4 or >= 28 && cell / 32 is 6 or 7 ? 1 : 2);
        File.WriteAllText(
            Path.Combine(directory, "room.tmj"),
            $$"""
              {
                "type": "map", "orientation": "orthogonal", "infinite": false,
                "width": 32, "height": 30, "tilewidth": 8, "tileheight": 8,
                "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
                "tilesets": [ { "firstgid": 1, "name": "tiles", "tilewidth": 8, "tileheight": 8, "tilecount": 2, "columns": 2,
                                "image": "room.png", "imagewidth": 16, "imageheight": 8 } ],
                "layers": [ { "type": "tilelayer", "name": "scene", "width": 32, "height": 30, "data": [{{string.Join(',', data)}}] } ]
              }
              """);
        WriteFont(glyphs: 2);
        return Compile(
            $$"""
            FontAsset Title = Font.Asset("font.png", "AB");
            FontAsset Ui = Font.Asset("font.png", "AB");
            SceneAsset Room = Scene.Load("room.tmj");

            void Main()
            {
                Video.Init();
                Scene.BeginActivate(Room);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                while (true) { {{prints}} Video.WaitVBlank(); }
            }
            """);
    }

    // A scene whose own tiles fill what the glyphs leave builds: 242 tiles beside 8 glyphs reach tile 255, and a scene
    // that animates through CHR banks reaches tile 191 with 176 tiles and its animated tile's two frames.
    [Theory]
    [InlineData("one.tmj", 242)]
    [InlineData("falls.tmj", 176)]
    public void A_scene_that_fills_the_tiles_beside_the_glyphs_builds(string file, int tiles)
    {
        WriteScene(file, tiles, animated: file == "falls.tmj");
        WriteFont(glyphs: 8);

        var build = Compile($"FontAsset Ui = Font.Asset(\"font.png\", \"ABCDEFGH\");\nvoid Main() {{ Video.Init(); Scene.Load(\"{file}\"); Text.Print(Ui, 0, 0, \"ABCDEFGH\"); while (true) {{ Video.WaitVBlank(); }} }}");

        Assert.Equal(6, Assert.Single(build.Report.Fonts).FirstTile);
    }

    // Each scene would fit without the glyphs, and with them it does not, by one tile: a declared scene, the second of two
    // declared scenes, a scene loaded in setup, and a scene that animates through CHR banks, whose own tiles stay below
    // tile 192. Each error stands at the print and names the scene that has no room.
    [Theory]
    [InlineData(
        "SceneAsset One = Scene.Load(\"one.tmj\");\nvoid Main() { Video.Init(); Text.Print(Ui, 0, 0, \"ABCDEFGH\"); while (true) { Video.WaitVBlank(); } }",
        "scene 'One'",
        "250 background tiles the NES numbers for a scene")]
    [InlineData(
        "SceneAsset One = Scene.Load(\"two.tmj\");\nSceneAsset Two = Scene.Load(\"one.tmj\");\nvoid Main() { Video.Init(); Text.Print(Ui, 0, 0, \"ABCDEFGH\"); Scene.BeginActivate(One); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } while (true) { Video.WaitVBlank(); } }",
        "scene 'Two'",
        "250 background tiles the NES numbers for a scene")]
    [InlineData(
        "void Main() { Video.Init(); Scene.Load(\"one.tmj\"); Text.Print(Ui, 0, 0, \"ABCDEFGH\"); while (true) { Video.WaitVBlank(); } }",
        "scene 'one.tmj'",
        "250 background tiles the NES numbers for a scene")]
    [InlineData(
        "void Main() { Video.Init(); Scene.Load(\"falls.tmj\"); Text.Print(Ui, 0, 0, \"ABCDEFGH\"); while (true) { Video.WaitVBlank(); } }",
        "scene 'falls.tmj'",
        "186 background tiles the NES numbers for a scene that animates through CHR banks")]
    public void A_scene_with_no_room_beside_the_glyphs_fails_naming_the_font_and_the_scene(string main, string scene, string room)
    {
        WriteScene("one.tmj", tiles: 243);
        WriteScene("two.tmj", tiles: 3, firstPattern: 256);
        WriteScene("falls.tmj", tiles: 177, animated: true);
        WriteFont(glyphs: 8);
        var source = $"FontAsset Ui = Font.Asset(\"font.png\", \"ABCDEFGH\");\n{main}";

        var fits = Compile(source.Replace("Text.Print(Ui, 0, 0, \"ABCDEFGH\");", string.Empty, StringComparison.Ordinal));
        var failure = Assert.Single(Assert.ThrowsAny<CompilerDiagnosticException>(() => Compile(source)).Diagnostics);

        Assert.NotNull(fits);
        Assert.Equal(
            ($"'Text.Print' loads 8 glyphs from 'Ui', which take background tiles 6 to 13 in every scene, and {scene} has no room beside them for its own tiles: together they pass the {room}; print fewer different characters, or draw the scene with fewer tiles.",
                Prefix.Length + source.IndexOf("Text.Print", StringComparison.Ordinal)),
            (failure.Message, failure.Location.Start));
    }

    // Without a print, a scene past the tile numbers fails as it always has, naming its tiles and no glyphs.
    [Fact]
    public void A_scene_past_the_tile_numbers_without_a_print_fails_naming_its_tiles()
    {
        WriteScene("one.tmj", tiles: 251);

        var failure = Assert.Single(Assert.ThrowsAny<CompilerDiagnosticException>(() => Compile("void Main() { Video.Init(); Scene.Load(\"one.tmj\"); while (true) { Video.WaitVBlank(); } }")).Diagnostics);

        Assert.EndsWith("exceeds the NES 256 background tile index range.", failure.Message, StringComparison.Ordinal);
    }

    // A tile Tilemap.Set places loads beside the tiles the map draws, after the glyphs: 242 drawn tiles and 8 glyphs leave
    // it none, and the error names the tiles a scene has beside the glyphs.
    [Fact]
    public void A_placed_tile_past_the_tiles_beside_the_glyphs_names_them()
    {
        WriteScene("one.tmj", tiles: 243, drawn: 242);
        WriteFont(glyphs: 8);
        const string source = "FontAsset Ui = Font.Asset(\"font.png\", \"ABCDEFGH\");\nvoid Main() { Video.Init(); Scene.Load(\"one.tmj\"); Tilemap.Set(0, 0, 242); PRINT while (true) { Video.WaitVBlank(); } }";

        var fits = Compile(source.Replace("PRINT", string.Empty, StringComparison.Ordinal));
        var error = Assert.ThrowsAny<Exception>(() => Compile(source.Replace("PRINT", "Text.Print(Ui, 0, 1, \"ABCDEFGH\");", StringComparison.Ordinal)));

        Assert.NotNull(fits);
        Assert.Contains("with the tiles its map draws they pass the 242 background tiles of the NES.", error.Message, StringComparison.Ordinal);
    }

    private NesRomBuildResult Compile(string source) =>
        ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(Prefix + source, directory);

    private NesTestCpu Run(string source) => Run(Compile(source));

    private static NesTestCpu Run(NesRomBuildResult build)
    {
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(10);
        return cpu;
    }

    private static uint[] Screen(NesTestCpu cpu) =>
        [.. Enumerable.Range(0, 256 * 240).Select(pixel => cpu.BackgroundColor(pixel % 256, pixel / 256))];

    // The screen's pixels outside one cell.
    private static uint[] Outside(uint[] screen, int column, int row) =>
        [.. screen.Where((_, pixel) => pixel % 256 / 8 != column || pixel / 256 / 8 != row)];

    // The screen pixels of the cell, row by row.
    private static uint[] CellPixels(NesTestCpu cpu, int column, int row) =>
        [.. Enumerable.Range(0, 64).Select(pixel => cpu.BackgroundColor((column * 8) + (pixel % 8), (row * 8) + (pixel / 8)))];

    // The 2-bit index of each pixel of a background tile, as the PPU's background table holds it now.
    private static int[] TileIndexes(NesTestCpu cpu, int tile) =>
        [.. Enumerable.Range(0, 64).Select(pixel =>
        {
            var (x, y) = (pixel % 8, pixel / 8);
            var address = (ushort)(((cpu.PpuControl & 0x10) << 8) + (tile * 16) + y);
            return ((cpu.PpuVram((ushort)(address + 8)) >> (7 - x)) & 1) << 1 | ((cpu.PpuVram(address) >> (7 - x)) & 1);
        })];

    private static int[] GlyphIndexes(NesTestCpu cpu, int glyph) => TileIndexes(cpu, 6 + glyph);

    // The scene's own first tile, after two glyphs.
    private static int[] ScenePattern(NesTestCpu cpu) => TileIndexes(cpu, 8);

    // The indexes of the two glyph tiles from tile 6, one after the other.
    private static int[] GlyphTiles(NesTestCpu cpu) => [.. Enumerable.Range(0, 2).SelectMany(glyph => GlyphIndexes(cpu, glyph))];

    // Glyph n has white columns 0 to 2, black columns 3 to 5 and transparent columns 6 and 7, but for a black pixel in its
    // last row at column n % 8 of the white or transparent.
    private static uint? FontPixel(int glyph, int column, int row) =>
        row == 7 && glyph != 0 && column == glyph % 8 ? Black
        : column < 3 ? White
        : column < 6 ? Black
        : null;

    // A font of that many glyphs side by side, as FontPixel draws them.
    private void WriteFont(int glyphs) =>
        TestPng.Write(Path.Combine(directory, "font.png"), glyphs * 8, 8, (x, y) =>
            FontPixel(x / 8, x % 8, y) is { } color ? ((byte R, byte G, byte B)?)((byte)(color >> 16), (byte)(color >> 8), (byte)color) : null);

    // A scene of 32x30 cells over its own tileset of that many 8x8 patterns, each the bits of its number from firstPattern
    // on in ink over paper, black over white unless given, which its first cells draw in order (the first drawn of them
    // when given), the rest drawing the first; with a backdrop when given. An animated scene has two more patterns, the frames of a tile that its first
    // two rows draw, too many cells for a frame's writes, so that it animates through CHR banks.
    private void WriteScene(string file, int tiles, int firstPattern = 0, string? backdrop = null, bool animated = false, int? drawn = null, uint ink = Black, uint paper = White)
    {
        var art = Path.GetFileNameWithoutExtension(file) + ".png";
        var patterns = animated ? tiles + 2 : tiles;
        static (byte R, byte G, byte B)? Rgb(uint color) => ((byte)(color >> 16), (byte)(color >> 8), (byte)color);
        TestPng.Write(Path.Combine(directory, art), patterns * 8, 8, (x, y) =>
            Rgb(Bit(firstPattern + (x / 8) + 1, x % 8, y) ? ink : paper));
        var animatedCells = animated ? 64 : 0;
        var data = Enumerable.Range(0, 32 * 30).Select(cell =>
            cell < animatedCells ? tiles + 1
            : cell - animatedCells < (drawn ?? tiles) ? cell - animatedCells + 1
            : 1);
        var animation = animated
            ? $$""", "tiles": [ { "id": {{tiles}}, "animation": [ { "tileid": {{tiles}}, "duration": 100 }, { "tileid": {{tiles + 1}}, "duration": 100 } ] } ]"""
            : string.Empty;
        File.WriteAllText(
            Path.Combine(directory, file),
            $$"""
              {
                "type": "map", "orientation": "orthogonal", "infinite": false,
                "width": 32, "height": 30, "tilewidth": 8, "tileheight": 8,
                {{(backdrop is null ? "" : $"\"backgroundcolor\": \"{backdrop}\",")}}
                "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
                "tilesets": [ { "firstgid": 1, "name": "tiles", "tilewidth": 8, "tileheight": 8, "tilecount": {{patterns}}, "columns": {{patterns}},
                                "image": "{{art}}", "imagewidth": {{patterns * 8}}, "imageheight": 8{{animation}} } ],
                "layers": [ { "type": "tilelayer", "name": "scene", "width": 32, "height": 30, "data": [{{string.Join(',', data)}}] } ]
              }
              """);
    }

    // Pixel x, y of the pattern of number n: its top row the low bits of n, its second row the high ones.
    private static bool Bit(int n, int x, int y) => y switch { 0 => (n >> x & 1) != 0, 1 => (n >> (8 + x) & 1) != 0, _ => false };
}
