namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Core;
using RetroSharp.GameBoy.Testing;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// A setup Text.Print over a Game Boy scene (#3234): the glyphs take background tiles 1 on, before every scene's own
/// tiles, in the region the background reads whether sprites share it or not, in the shades the scene's backdrop
/// leaves; a scene with no room beside them fails the build, naming the font, its glyphs and the scene.
/// </summary>
public sealed class GameBoySceneGlyphTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("retrosharp-scene-glyphs-").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    // A dark backdrop exchanges BGP's indexes 0 and 3 (#2360): the glyph's white, black and transparent columns show
    // white, black and the backdrop's black, as the scene's own art keeps its shades.
    [Fact]
    public void A_glyph_keeps_its_shades_over_a_dark_backdrop()
    {
        WriteScene("room.tmj", tiles: 1, backdrop: "#000000");
        WriteFont(glyphs: 1);
        var cpu = Run("""
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("font.png", "A");

            void Main()
            {
                Scene.Load("room.tmj");
                Video.Init();
                Text.Print(Ui, 2, 6, "A");
                while (true) { Video.WaitVBlank(); }
            }
            """);

        Assert.Equal(GlyphShades(backdrop: 3), Shades(cpu, column: 2, row: 6));
    }

    // The build report's fonts give the range the glyphs take, tile 1 on, and its scenes' tiles count them before
    // their own 3 each.
    [Fact]
    public void The_build_report_gives_the_glyphs_tiles_before_the_scenes()
    {
        WriteScene("one.tmj", tiles: 3);
        WriteScene("two.tmj", tiles: 3, firstPattern: 3);
        WriteFont(glyphs: 2);

        var report = Compile("""
            FontAsset Ui = Font.Asset("font.png", "AB");
            SceneAsset One = Scene.Load("one.tmj");
            SceneAsset Two = Scene.Load("two.tmj");

            void Main()
            {
                Video.Init();
                Text.Print(Ui, 2, 6, "BA");
                Scene.BeginActivate(Two);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """).Report;

        var font = Assert.Single(report.Fonts);
        Assert.Equal(("AB", 1), (font.Glyphs, font.FirstTile));
    }

    // A run-time print shows over every scene the program activates (#3293), and the glyphs are painted once, for the
    // backdrop tone most scenes share, the first declared scene's on a tie: the build warns at the font a run-time print
    // uses, not at one only setup prints use, naming the scenes whose map's backdrop is another tone, where the glyphs
    // show that tone and white exchanged (#3324); scenes of one tone get no warning.
    [Theory]
    [InlineData("#000000", true, "Font 'Ui' shows #000000 and #FFFFFF in other colors at run time over scene 'Two', whose Game Boy background palette holds other colors where the glyphs take theirs; draw the font in colors every scene's palette holds at the same entries, or draw the text with tiles of each scene's tileset.", null)]
    [InlineData("#000000", false, "Font 'Ui' shows #000000 and #FFFFFF in other colors at run time over scene 'Two', whose Game Boy background palette holds other colors where the glyphs take theirs; draw the font in colors every scene's palette holds at the same entries, or draw the text with tiles of each scene's tileset.", null)]
    [InlineData(null, true, null, null)]
    [InlineData("#000000", true, "Font 'Ui' shows #000000 and #FFFFFF in other colors at run time over scene 'Two' and scene 'Three', whose Game Boy background palettes hold other colors where the glyphs take theirs; draw the font in colors every scene's palette holds at the same entries, or draw the text with tiles of each scene's tileset.", "#555555")]
    public void A_run_time_print_warns_at_its_font_naming_the_scenes_of_another_backdrop(string? backdrop, bool three, string? warning, string? threeBackdrop)
    {
        WriteScene("one.tmj", tiles: 3);
        WriteScene("two.tmj", tiles: 3, firstPattern: 3, backdrop: backdrop);
        WriteScene("three.tmj", tiles: 3, firstPattern: 6, backdrop: threeBackdrop);
        WriteFont(glyphs: 2);
        var (declare, activate) = three
            ? ("SceneAsset Three = Scene.Load(\"three.tmj\");", "Scene.BeginActivate(Three); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }")
            : ("", "");

        var warnings = Compile("""
            FontAsset Title = Font.Asset("font.png", "AB");
            FontAsset Ui = Font.Asset("font.png", "AB");
            SceneAsset One = Scene.Load("one.tmj");
            SceneAsset Two = Scene.Load("two.tmj");
            DECLARE

            void Main()
            {
                Video.Init();
                Text.Print(Title, 2, 6, "BA");
                Scene.BeginActivate(One);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                ACTIVATE
                Scene.BeginActivate(Two);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                while (true) { Text.Print(Ui, 2, 6, "AB"); Video.WaitVBlank(); }
            }
            """.Replace("DECLARE", declare, StringComparison.Ordinal).Replace("ACTIVATE", activate, StringComparison.Ordinal))
            .Report.Warnings.Where(diagnostic => diagnostic.Code == DiagnosticCodes.AssetLimitation).Select(diagnostic => diagnostic.Message);

        Assert.Equal(warning is null ? [] : [warning], warnings);
    }

    // A strip numbers its tiles after the glyphs as a loaded scene does: every cell but the printed one shows as it does
    // without the print.
    [Fact]
    public void A_strip_shows_its_own_tiles_beside_a_print()
    {
        File.Copy(TestRepository.File("samples/world-strip/assets/backgrounds/corridor.png"), Path.Combine(directory, "corridor.png"));
        WriteFont(glyphs: 1);
        string Program(string print) => $$"""
            FontAsset Ui = Font.Asset("font.png", "A");

            void Main() { Video.Init(); Scene.Strip("corridor.png", border: 16, fill: 8); {{print}} while (true) { Video.WaitVBlank(); } }
            """;

        var without = Run(Program(string.Empty));
        var with = Run(Program("Text.Print(Ui, 2, 6, \"A\");"));

        Assert.Equal(OtherCells(without), OtherCells(with));

        static uint[] OtherCells(GameBoyTestCpu cpu) =>
            [.. Enumerable.Range(0, 20 * 18).Where(cell => cell != (6 * 20) + 2).SelectMany(cell => Shades(cpu, cell % 20, cell / 20))];
    }

    // Scene tiles and glyphs that pass 256 with a sprite's 160 tiles split sprites and background (#2368): the glyphs
    // stay in the background's region, where its cells read them.
    [Fact]
    public void A_glyph_shows_when_sprites_and_background_split_their_tiles()
    {
        WriteScene("room.tmj", tiles: 120);
        WriteFont(glyphs: 1);
        WriteSprite(frames: 40);
        var cpu = Run("""
            import RetroSharp.Portable2D;

            SpriteAsset Big = Sprite.Asset("big.png", 16, 16);
            FontAsset Ui = Font.Asset("font.png", "A");

            void Main()
            {
                Scene.Load("room.tmj");
                Video.Init();
                Text.Print(Ui, 2, 6, "A");
                while (true) { Video.WaitVBlank(); Sprite.Draw(Big, 0, 0, 0); }
            }
            """);

        Assert.Equal(0, cpu.IoRegister(0xFF40) & 0x10); // the background reads tiles from $9000
        Assert.Equal(GlyphShades(backdrop: 0), Shades(cpu, column: 2, row: 6));
    }

    // Each scene would fit without the glyphs, and with them it does not, at each place the Game Boy counts a scene's
    // tiles: a declared scene's 250 tiles after 8 glyphs pass its 256 tile numbers, and so do each of three scenes
    // the program activates, whose tiles an activation loads after the glyphs; a scene's 140 tiles and 8 glyphs, which a
    // sprite's 240 tiles split from the sprites, pass the 144 numbers the background keeps beside them, 256 less the
    // sprite tiles past 128 (#4485); and so do two activated scenes' 140 tiles each and 10 glyphs. Each error stands at
    // the print.
    [Theory]
    [InlineData(
        "SceneAsset One = Scene.Load(\"one.tmj\");\nvoid Main() { Video.Init(); Text.Print(Ui, 0, 0, \"ABCDEFGH\"); while (true) { Video.WaitVBlank(); } }",
        250, 0, 8,
        "'Text.Print' loads 8 glyphs from 'Ui', which take background tiles 1 to 8 in every scene, and scene 'One' has no room beside them for its own tiles: together they pass the 256 background tiles the Game Boy numbers; print fewer different characters, or draw the scene with fewer tiles.")]
    [InlineData(
        "SceneAsset One = Scene.Load(\"one.tmj\");\nSceneAsset Two = Scene.Load(\"two.tmj\");\nSceneAsset Three = Scene.Load(\"three.tmj\");\nvoid Main() { Video.Init(); Text.Print(Ui, 0, 0, \"ABCDEFGH\"); Scene.BeginActivate(One); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } while (true) { Video.WaitVBlank(); } }",
        250, 0, 8,
        "'Text.Print' loads 8 glyphs from 'Ui', which take background tiles 1 to 8 in every scene, and scenes 'One', 'Two' and 'Three' have no room beside them for their own tiles: together they pass the 256 background tiles the Game Boy numbers; print fewer different characters, or draw the scenes with fewer tiles.")]
    [InlineData(
        "SpriteAsset Big = Sprite.Asset(\"big.png\", 16, 16);\nvoid Main() { Video.Init(); Scene.Load(\"one.tmj\"); Text.Print(Ui, 0, 0, \"ABCDEFGH\"); while (true) { Video.WaitVBlank(); Sprite.Draw(Big, 0, 0, 0); Sprite.Draw(Big, 24, 0, 0); } }",
        140, 60, 8,
        "'Text.Print' loads 8 glyphs from 'Ui', which take background tiles 1 to 8 in every scene, and scene 'one.tmj' has no room beside them for its own tiles: together they pass the 144 background tiles the Game Boy numbers beside 240 sprite tiles; print fewer different characters, or draw the scene with fewer tiles.")]
    [InlineData(
        "SpriteAsset Big = Sprite.Asset(\"big.png\", 16, 16);\nSceneAsset One = Scene.Load(\"one.tmj\");\nSceneAsset Two = Scene.Load(\"two.tmj\");\nvoid Main() { Video.Init(); Text.Print(Ui, 0, 0, \"ABCDEFGHIJ\"); Scene.BeginActivate(One); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } while (true) { Video.WaitVBlank(); Sprite.Draw(Big, 0, 0, 0); Sprite.Draw(Big, 24, 0, 0); } }",
        140, 60, 10,
        "'Text.Print' loads 10 glyphs from 'Ui', which take background tiles 1 to 10 in every scene, and scenes 'One' and 'Two' have no room beside them for their own tiles: together they pass the 144 background tiles the Game Boy numbers beside 240 sprite tiles; print fewer different characters, or draw the scenes with fewer tiles.")]
    public void A_scene_with_no_room_beside_the_glyphs_fails_naming_the_font_and_the_scene(string main, int sceneTiles, int spriteFrames, int glyphs, string error)
    {
        WriteScene("one.tmj", sceneTiles);
        WriteScene("two.tmj", sceneTiles, firstPattern: 256);
        WriteScene("three.tmj", sceneTiles, firstPattern: 512);
        WriteFont(glyphs);
        if (spriteFrames != 0)
        {
            WriteSprite(spriteFrames);
        }

        var characters = "ABCDEFGHIJKLMNOPQRST"[..glyphs];
        var source = $"import RetroSharp.Portable2D;\nFontAsset Ui = Font.Asset(\"font.png\", \"{characters}\");\n{main}";
        var fits = Compile(source.Replace($"Text.Print(Ui, 0, 0, \"{characters}\");", string.Empty, StringComparison.Ordinal));
        var failure = Assert.Single(Assert.ThrowsAny<CompilerDiagnosticException>(() => Compile(source)).Diagnostics);

        Assert.NotNull(fits);
        Assert.Equal((error, source.IndexOf("Text.Print", StringComparison.Ordinal)), (failure.Message, failure.Location.Start));
    }

    // A dynamic u8[N] print loads every ASCII glyph of its font (#4211, #4223): beside a scene they leave no room, the
    // build fails naming the scene, and the advice trims each font a dynamic print loads, whose characters are known
    // only at run time, and asks for fewer constant characters where a print loads others, in that font too (#4244).
    [Theory]
    [InlineData(
        "",
        "7 glyphs from 'Ui', which take background tiles 1 to 7",
        "trim font 'Ui' to the characters its dynamic text prints need")]
    [InlineData(
        "Text.Print(Ui, 0, 1, \"É\");",
        "8 glyphs from 'Ui', which take background tiles 1 to 8",
        "print fewer different characters, trim font 'Ui' to the characters its dynamic text prints need")]
    [InlineData(
        "Text.Print(Big, 0, 1, \"AB\");",
        "9 glyphs from 'Ui' and 'Big', which take background tiles 1 to 9",
        "print fewer different characters, trim font 'Ui' to the characters its dynamic text prints need")]
    [InlineData(
        "Text.Print(Big, 0, 1, $\"{buffer}\");",
        "14 glyphs from 'Ui' and 'Big', which take background tiles 1 to 14",
        "trim fonts 'Ui' and 'Big' to the characters their dynamic text prints need")]
    public void A_dynamic_text_print_whose_font_leaves_a_scene_no_room_fails_naming_the_scene(string other, string glyphs, string advice)
    {
        WriteScene("one.tmj", tiles: 250);
        WriteFont(glyphs: 8);
        var source = DynamicTextOverScene.Replace("OTHER", other, StringComparison.Ordinal);

        var failure = Assert.Single(Assert.ThrowsAny<CompilerDiagnosticException>(() => Compile(source)).Diagnostics);

        Assert.Equal(
            $"'Text.Print' loads {glyphs} in every scene, and scene 'One' has no room beside them for its own tiles: together they pass the 256 background tiles the Game Boy numbers; {advice}, or draw the scene with fewer tiles.",
            failure.Message);
    }

    private const string DynamicTextOverScene = """
        FontAsset Ui = Font.Asset("font.png", "ABCDEFGÉ");
        FontAsset Big = Font.Asset("font.png", "ABCDEFGÉ");
        SceneAsset One = Scene.Load("one.tmj");
        void Main() { Video.Init(); u8 buffer[4]; buffer[0] = 65; Text.Print(Ui, 0, 0, $"{buffer}"); OTHER while (true) { Video.WaitVBlank(); } }
        """;

    // Without a print, a scene past the tile numbers fails as it always has, naming its tiles and no glyphs.
    [Fact]
    public void A_scene_past_the_tile_numbers_without_a_print_fails_naming_its_tiles()
    {
        WriteScene("one.tmj", tiles: 256);

        var failure = Assert.ThrowsAny<Exception>(() => Compile("void Main() { Video.Init(); Scene.Load(\"one.tmj\"); while (true) { Video.WaitVBlank(); } }"));

        Assert.Contains("exceeds the Game Boy 256 tile index range.", failure.Message, StringComparison.Ordinal);
    }

    // A map's tile numbers are the source's, so the glyphs find none of their own beside it; a print at run time no more
    // than one in setup (#3293).
    [Theory]
    [InlineData("SETUP")]
    [InlineData("LOOP")]
    public void A_print_over_a_map_fails_at_the_print(string place)
    {
        WriteFont(glyphs: 1);
        var main = "void Main() { Video.Init(); Scene.Column(0, 1, 1); Scene.Map(1, 4, 2); SETUP while (true) { LOOP Video.WaitVBlank(); } }";
        string Printing(string at) => main.Replace(at, "Text.Print(Ui, 0, 0, \"A\");", StringComparison.Ordinal).Replace("SETUP", string.Empty, StringComparison.Ordinal).Replace("LOOP", string.Empty, StringComparison.Ordinal);

        var fits = Compile($"FontAsset Ui = Font.Asset(\"font.png\", \"A\");\n{Printing("NOWHERE")}");
        var failure = Assert.ThrowsAny<Exception>(() => Compile($"FontAsset Ui = Font.Asset(\"font.png\", \"A\");\n{Printing(place)}"));

        Assert.NotNull(fits);
        Assert.Contains(
            "'Text.Print' does not draw yet in a program that builds a scene from columns and a map, whose tile numbers leave its glyphs no place; draw the text with tiles of the scene's tileset instead.",
            failure.Message,
            StringComparison.Ordinal);
    }

    // A text that gets a part on some paths only, or after a print of it, leaves its prints no fixed cells, and one whose
    // sink's start writes no start leaves them no place: each an error at the call that passes the text, where the same
    // sink writing its start and its parts on every path, before the print, builds (#3404).
    [Theory]
    [InlineData(
        "void Begin(i16 font, i16 x, i16 y) { line.Begin(font, x, y); if (on == 1) { line.Text(\"A\"); } }",
        "[text_sink_args(\"font\", \"x\", \"y\")] ",
        "Text.Print(font, x, y, text.line);",
        "This text gets a part in an if or a loop, so its prints cannot know their cells; write each part of it on every path, and choose between texts at the call instead.")]
    [InlineData(
        "void Begin(i16 font, i16 x, i16 y) { line.Begin(font, x, y); }",
        "[text_sink_args(\"font\", \"x\", \"y\")] ",
        "Text.Print(font, x, y, text.line); text.Text(\"A\");",
        "This text gets a part after a print of it, which that print cannot show; write every part of the text before printing it.")]
    [InlineData(
        "void Begin() { line.Text(\"A\"); }",
        "",
        "Text.Print(font, x, y, text.line);",
        "The Begin of the sink this text is passed to writes no start of it, which a print needs; start the text there, as HudLine's Begin calls TextLine's.")]
    public void A_text_whose_prints_have_no_fixed_cells_fails_at_the_call_that_passes_it(string begin, string arguments, string show, string error)
    {
        WriteFont(glyphs: 1);
        var source = """
            import RetroSharp.Portable2D;
            FontAsset Ui = Font.Asset("font.png", "A");
            [text_sink] struct Maybe
            {
                TextLine line;
                u8 on;
                BEGIN
                void Text(string text) { line.Text(text); }
            }
            void Show(i16 font, i16 x, i16 y, ARGUMENTSMaybe text) { SHOW }
            void Main() { Video.Init(); Show(Ui, 2, 3, "A"); while (true) { Video.WaitVBlank(); } }
            """;

        var fits = Compile(source
            .Replace("BEGIN", "void Begin(i16 font, i16 x, i16 y) { line.Begin(font, x, y); line.Text(\"A\"); }", StringComparison.Ordinal)
            .Replace("ARGUMENTS", "[text_sink_args(\"font\", \"x\", \"y\")] ", StringComparison.Ordinal)
            .Replace("SHOW", "text.Text(\"A\"); Text.Print(font, x, y, text.line);", StringComparison.Ordinal));
        var failing = source.Replace("BEGIN", begin, StringComparison.Ordinal).Replace("ARGUMENTS", arguments, StringComparison.Ordinal).Replace("SHOW", show, StringComparison.Ordinal);
        var failure = Assert.Single(Assert.ThrowsAny<CompilerDiagnosticException>(() => Compile(failing)).Diagnostics);

        Assert.NotNull(fits);
        Assert.Equal(("RS1148", failing.IndexOf("Show(Ui", StringComparison.Ordinal), error), (failure.Code, failure.Location.Start, failure.Message));
    }

    private GameBoyTestCpu Run(string source)
    {
        var cpu = new GameBoyTestCpu(Compile(source).Rom) { CycleAccurateLy = true };
        cpu.RunFrames(10);
        return cpu;
    }

    private GameBoyRomBuildResult Compile(string source) =>
        ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source.StartsWith("import", StringComparison.Ordinal) ? source : $"import RetroSharp.Portable2D;\n{source}",
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);

    // The shades of the cell's 8x8 pixels, row by row.
    private static uint[] Shades(GameBoyTestCpu cpu, int column, int row) =>
        [.. Enumerable.Range(0, 64).Select(pixel => cpu.BackgroundShade((column * 8) + (pixel % 8), (row * 8) + (pixel / 8)))];

    // The font's glyph A, as WriteFont draws it, over a backdrop of that shade: white, black, then transparent columns.
    private static uint[] GlyphShades(uint backdrop) =>
        [.. Enumerable.Range(0, 64).Select(pixel => (pixel % 8) switch { < 3 => 0u, < 6 => 3u, _ => backdrop })];

    // A font of that many glyphs side by side, each its own: glyph n has white columns 0 to 2, black columns 3 to 5 and
    // transparent columns 6 and 7, but for a black pixel in its last row at column n % 8 of the white or transparent.
    private void WriteFont(int glyphs) =>
        TestPng.Write(Path.Combine(directory, "font.png"), glyphs * 8, 8, (x, y) =>
        {
            var (glyph, column) = (x / 8, x % 8);
            return y == 7 && glyph != 0 && column == glyph % 8 ? (0, 0, 0)
                : column < 3 ? ((byte R, byte G, byte B)?)(255, 255, 255)
                : column < 6 ? (0, 0, 0)
                : null;
        });

    // A scene of 32x8 cells over its own tileset of that many 8x8 patterns, each the bits of its number from
    // firstPattern on, which its first cells draw in order, the rest drawing the first; with a backdrop when given.
    private void WriteScene(string file, int tiles, int firstPattern = 0, string? backdrop = null)
    {
        var art = Path.GetFileNameWithoutExtension(file) + ".png";
        TestPng.Write(Path.Combine(directory, art), tiles * 8, 8, (x, y) => Bit(firstPattern + (x / 8) + 1, x % 8, y) ? ((byte R, byte G, byte B)?)(0, 0, 0) : (255, 255, 255));
        var data = Enumerable.Range(0, 32 * 8).Select(cell => cell < tiles ? cell + 1 : 1);
        File.WriteAllText(
            Path.Combine(directory, file),
            $$"""
              {
                "type": "map", "orientation": "orthogonal", "infinite": false,
                "width": 32, "height": 8, "tilewidth": 8, "tileheight": 8,
                {{(backdrop is null ? "" : $"\"backgroundcolor\": \"{backdrop}\",")}}
                "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
                "tilesets": [ { "firstgid": 1, "name": "tiles", "tilewidth": 8, "tileheight": 8, "tilecount": {{tiles}}, "columns": {{tiles}},
                                "image": "{{art}}", "imagewidth": {{tiles * 8}}, "imageheight": 8 } ],
                "layers": [ { "type": "tilelayer", "name": "scene", "width": 32, "height": 8, "data": [{{string.Join(',', data)}}] } ]
              }
              """);
    }

    // A sprite of that many 16x16 frames side by side, each of its four 8x8 tiles the bits of its own number.
    private void WriteSprite(int frames) =>
        TestPng.Write(Path.Combine(directory, "big.png"), frames * 16, 16, (x, y) =>
            Bit(1 + (x / 8) + (2 * frames * (y / 8)), x % 8, y % 8) ? ((byte R, byte G, byte B)?)(0, 0, 0) : null);

    // Pixel x, y of the pattern of number n: its top row the low bits of n, its second row the high ones.
    private static bool Bit(int n, int x, int y) => y switch { 0 => (n >> x & 1) != 0, 1 => (n >> (8 + x) & 1) != 0, _ => false };
}
