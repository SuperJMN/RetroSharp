namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.Core;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// A setup Text.Print over a Master System or Game Gear scene (#3291): the glyphs take background tiles 6 on, before
/// every scene's own tiles, and the last entries of the background palette, after every scene's own colors, so an
/// activation keeps them; a scene with no room beside them fails the build, naming the font, its glyphs and the scene.
/// </summary>
public sealed class MasterSystemSceneGlyphTests : IDisposable
{
    private const uint White = 0xFFFFFF;
    private const uint Black = 0x000000;

    private readonly string directory = Directory.CreateTempSubdirectory("retrosharp-sms-scene-glyphs-").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    // The scene draws in blue and red over a green backdrop: the glyph's white and black columns show white and black,
    // and its transparent ones the scene's backdrop.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_glyph_over_a_loaded_scene_shows_the_font_colors(bool gameGear)
    {
        WriteScene("room.tmj", tiles: 4, ink: (0, 0, 255), paper: (255, 0, 0), backdrop: "#00FF00");
        WriteFont(glyphs: 1);
        var machine = Run(
            """
            FontAsset Ui = Font.Asset("font.png", "A");

            void Main()
            {
                Scene.Load("room.tmj");
                Video.Init();
                Text.Print(Ui, 2, 6, "A");
                while (true) { Video.WaitVBlank(); }
            }
            """,
            gameGear);

        Assert.Equal(GlyphPixels(backdrop: 0x00FF00), CellPixels(machine, column: 2, row: 6));
        Assert.Equal(0x00FF00u, Rgb(machine, 16, gameGear)); // the border shows the declared backdrop
    }

    // A strip numbers its tiles after the glyphs as a loaded scene does: every cell but the printed one shows as it does
    // without the print.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_strip_shows_its_own_tiles_beside_a_print(bool gameGear)
    {
        File.Copy(TestRepository.File("samples/world-strip/assets/backgrounds/corridor.png"), Path.Combine(directory, "corridor.png"));
        WriteFont(glyphs: 1);
        string Program(string print) => $$"""
            FontAsset Ui = Font.Asset("font.png", "A");

            void Main() { Video.Init(); Scene.Strip("corridor.png", border: 16, fill: 8); {{print}} while (true) { Video.WaitVBlank(); } }
            """;

        var without = Run(Program(string.Empty), gameGear).ScreenPixels();
        var with = Run(Program("Text.Print(Ui, 2, 6, \"A\");"), gameGear);

        var pixels = with.ScreenPixels();
        var width = with.Vdp.Width;
        Assert.True(without.Distinct().Count() > 1, "the strip shows");
        bool Printed(int pixel) => pixel % width / 8 == 2 && pixel / width / 8 == 6;
        Assert.Equal(
            Enumerable.Range(0, pixels.Length).Where(pixel => !Printed(pixel)).Select(pixel => without[pixel]),
            Enumerable.Range(0, pixels.Length).Where(pixel => !Printed(pixel)).Select(pixel => pixels[pixel]));
        Assert.Equal(GlyphPixels(backdrop: CellPixels(with, column: 2, row: 6)[7]), CellPixels(with, column: 2, row: 6));
    }

    // The scene's art is mostly black, then blue (#3992). A font all black leaves the scene's entry 0, which the glyph's
    // transparent column shows, the blue, so its print shows; a font of white ink with a wider black shadow shows its
    // white over black, and leaves the scene its black, as without the print.
    [Theory]
    [InlineData(false, Black, null, 0x0000FFu)]
    [InlineData(true, Black, null, 0x0000FFu)]
    [InlineData(false, White, Black, Black)]
    [InlineData(true, White, Black, Black)]
    public void A_scene_whose_most_used_color_is_a_font_ink_shows_its_next_color_where_nothing_is_drawn(bool gameGear, uint ink, uint? shadow, uint backdrop)
    {
        WriteScene("room.tmj", tiles: 4, ink: (0, 0, 255), paper: (0, 0, 0));
        WriteInkFont(ink, shadow);
        var compiled = Compile(InkProgram, gameGear);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear);
        machine.RunFrames(120);

        Assert.DoesNotContain(compiled.Warnings, warning => warning.Subject == "Room");
        Assert.Equal(
            Enumerable.Range(0, 64).Select(pixel => InkFontPixel(pixel % 8, ink, shadow) ?? backdrop).ToArray(),
            CellPixels(machine, column: 2, row: 6));
    }

    // A scene whose declared backdrop is the black of an all-black font keeps it, and the build warns, naming the scene
    // and the font.
    [Theory]
    [InlineData(false, "Master System")]
    [InlineData(true, "Game Gear")]
    public void A_scene_whose_declared_backdrop_is_the_ink_warns_naming_the_scene_and_the_font(bool gameGear, string machine)
    {
        WriteScene("room.tmj", tiles: 4, ink: (0, 0, 255), paper: (255, 0, 0), backdrop: "#000000");
        WriteInkFont(ink: Black, shadow: null);

        var warning = Assert.Single(Compile(InkProgram, gameGear).Warnings, warning => warning.Subject == "Room");

        Assert.Equal(
            $"Scene 'Room' shows #000000 where nothing is drawn, which on the {machine} is the color of font 'Ui''s ink, #000000, so that font's text over the scene does not show in it; give the map another backgroundcolor, or draw the font in another color.",
            warning.Message);
    }

    // Glyph A of a font of ink and an optional shadow: ink columns 0 to 2, shadow columns 3 to 6, or ink without one,
    // and a transparent column 7.
    private static uint? InkFontPixel(int column, uint ink, uint? shadow) =>
        column < 3 ? ink : column < 7 ? shadow ?? ink : null;

    private void WriteInkFont(uint ink, uint? shadow) =>
        TestPng.Write(Path.Combine(directory, "font.png"), 8, 8, (x, _) =>
            InkFontPixel(x, ink, shadow) is { } color ? ((byte R, byte G, byte B)?)((byte)(color >> 16), (byte)(color >> 8), (byte)color) : null);

    private const string InkProgram =
        """
        FontAsset Ui = Font.Asset("font.png", "A");
        SceneAsset Room = Scene.Load("room.tmj");

        struct Probe : IGame
        {
            u8 frame;

            void Start() { }

            void Update()
            {
                frame += 1;
                if (frame == 2) { Scene.Activate(Room); Text.Print(Ui, 2, 6, "A"); }
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    // Two scenes of their own colors, each activated in turn: after each, the glyph's tile in VRAM still shows white and
    // black through the colors CRAM holds, and the build report gives the glyphs tile 6 on, before the scenes' tiles,
    // whatever sprite tiles the program has.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_activation_of_each_scene_keeps_the_glyph_tiles_and_colors(bool gameGear)
    {
        WriteScene("one.tmj", tiles: 3, ink: (0, 0, 255), paper: (255, 0, 0));
        WriteScene("two.tmj", tiles: 3, ink: (255, 255, 0), paper: (0, 255, 255), firstPattern: 3);
        WriteFont(glyphs: 2);
        TestPng.Write(Path.Combine(directory, "hero.png"), 16, 16, (_, _) => ((byte R, byte G, byte B)?)(255, 0, 255));
        var compiled = Compile(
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
            """,
            gameGear);
        var machine = new MasterSystemTestMachine(compiled.Rom, gameGear);

        machine.RunFrames(30);
        var first = (Scene: ScenePixel(machine), Glyphs: GlyphTiles(machine, gameGear));
        machine.RunFrames(90);
        var second = (Scene: ScenePixel(machine), Glyphs: GlyphTiles(machine, gameGear));

        var font = Assert.Single(compiled.Fonts);
        Assert.Equal(("AB", 6), (font.Glyphs, font.FirstTile));
        Assert.Equal((0xFF0000u, 0x00FFFFu), (first.Scene, second.Scene));
        Assert.Equal(GlyphTileColors(glyphs: 2), first.Glyphs);
        Assert.Equal(GlyphTileColors(glyphs: 2), second.Glyphs);
    }

    // Each scene would fit without the glyphs, and with them it does not: a declared scene's 250 tiles, the second of two
    // activated scenes and a scene loaded in setup each pass the 250 tile numbers after 8 glyphs. Each error stands at the
    // print and names the scene that has no room.
    [Theory]
    [InlineData(
        false,
        "SceneAsset One = Scene.Load(\"one.tmj\");\nvoid Main() { Video.Init(); Text.Print(Ui, 0, 0, \"ABCDEFGH\"); while (true) { Video.WaitVBlank(); } }",
        "scene 'One'",
        "Master System")]
    [InlineData(
        true,
        "SceneAsset One = Scene.Load(\"two.tmj\");\nSceneAsset Two = Scene.Load(\"one.tmj\");\nvoid Main() { Video.Init(); Text.Print(Ui, 0, 0, \"ABCDEFGH\"); Scene.BeginActivate(One); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } while (true) { Video.WaitVBlank(); } }",
        "scene 'Two'",
        "Game Gear")]
    [InlineData(
        false,
        "void Main() { Video.Init(); Scene.Load(\"one.tmj\"); Text.Print(Ui, 0, 0, \"ABCDEFGH\"); while (true) { Video.WaitVBlank(); } }",
        "scene 'one.tmj'",
        "Master System")]
    public void A_scene_with_no_room_beside_the_glyphs_fails_naming_the_font_and_the_scene(bool gameGear, string main, string scene, string machine)
    {
        WriteScene("one.tmj", tiles: 250);
        WriteScene("two.tmj", tiles: 3, firstPattern: 256);
        WriteFont(glyphs: 8);
        var source = $"FontAsset Ui = Font.Asset(\"font.png\", \"ABCDEFGH\");\n{main}";

        var fits = Compile(source.Replace("Text.Print(Ui, 0, 0, \"ABCDEFGH\");", string.Empty, StringComparison.Ordinal), gameGear);
        var failure = Assert.Single(Assert.ThrowsAny<CompilerDiagnosticException>(() => Compile(source, gameGear)).Diagnostics);

        Assert.NotNull(fits);
        Assert.Equal(
            ($"'Text.Print' loads 8 glyphs from 'Ui', which take background tiles 6 to 13 in every scene, and {scene} has no room beside them for its own tiles: together they pass the 250 background tiles the {machine} numbers for a scene; print fewer different characters, or draw the scene with fewer tiles.",
                Prefix.Length + source.IndexOf("Text.Print", StringComparison.Ordinal)),
            (failure.Message, failure.Location.Start));
    }

    // Palette.Set fixes entry 15 to black, which the font's black shares, and entry 14 to a green it lacks, in setup: the
    // font's white takes entry 13, the one entry the glyphs need, and the scene's backdrop and 12 colors the 13 before it.
    // The glyph shows white and black over the backdrop and the green stays, with no color lost or quantized.
    [Fact]
    public void A_glyph_keeps_the_font_colors_beside_the_entries_the_program_sets()
    {
        WriteScene("room.tmj", tiles: 12, backdrop: "#00FF00", solids: TwelveColors);
        WriteFont(glyphs: 1);
        var compiled = Compile(
            """
            FontAsset Ui = Font.Asset("font.png", "A");
            SceneAsset Room = Scene.Load("room.tmj");

            void Main()
            {
                Palette.Set(15, 0x00);
                Palette.Set(14, 0x08);
                Video.Init();
                Text.Print(Ui, 2, 6, "A");
                while (true) { Video.WaitVBlank(); }
            }
            """,
            gameGear: false);
        var machine = new MasterSystemTestMachine(compiled.Rom);
        machine.RunFrames(10);

        Assert.Empty(compiled.Warnings.Where(warning => warning.Message.StartsWith("Font 'Ui'", StringComparison.Ordinal) || warning.Message.StartsWith("Tiled map", StringComparison.Ordinal)));
        Assert.Equal(GlyphPixels(backdrop: 0x00FF00), CellPixels(machine, column: 2, row: 6));
        Assert.Equal(0x00AA00u, Rgb(machine, 14, gameGear: false));
    }

    // Twelve colors of distinct Master System levels, none white, black or green.
    private static readonly (byte R, byte G, byte B)[] TwelveColors =
    [
        (255, 0, 0), (0, 0, 255), (255, 255, 0), (0, 255, 255), (255, 0, 255), (85, 0, 0),
        (0, 85, 0), (0, 0, 85), (170, 0, 0), (0, 0, 170), (85, 85, 0), (0, 85, 85),
    ];

    // The border shows the color a scene's cells show most, the blue of its first tile, which its colors' plan does not
    // put in entry 0, read from that scene's own first tile after the glyph.
    [Fact]
    public void The_border_shows_the_color_a_scene_beside_glyphs_shows_most()
    {
        WriteScene("room.tmj", tiles: 3, ink: (0, 0, 255), paper: (255, 0, 0), solids: [(0, 0, 255)]);
        WriteFont(glyphs: 1);

        var machine = Run(
            """
            FontAsset Ui = Font.Asset("font.png", "A");

            void Main() { Scene.Load("room.tmj"); Video.Init(); Text.Print(Ui, 2, 6, "A"); while (true) { Video.WaitVBlank(); } }
            """,
            gameGear: false);

        Assert.Equal(0x0000FFu, Rgb(machine, 16, gameGear: false));
    }

    // A font of 15 colors leaves a scene its entry 0 and one more color: the scene's third color takes an entry of the
    // sprite palette, which no sprite uses (#4157), so its art shows whole, and one of the font's finds no entry left,
    // with its warning.
    [Fact]
    public void A_font_of_more_colors_than_a_scene_spares_leaves_it_two_entries_and_the_sprite_palette()
    {
        WriteScene("room.tmj", tiles: 4, ink: (0, 0, 255), paper: (255, 0, 0), backdrop: "#00FF00");
        // Fifteen levels of %BBGGRR from 1, one a pixel in turn: the last of them shows on fewer pixels than the others.
        TestPng.Write(Path.Combine(directory, "font.png"), 8, 8, (x, y) =>
        {
            var level = 1 + (((y * 8) + x) % 15);
            return ((byte R, byte G, byte B)?)((byte)((level & 3) * 0x55), (byte)(((level >> 2) & 3) * 0x55), (byte)(((level >> 4) & 3) * 0x55));
        });

        var warnings = Compile(
            """
            FontAsset Ui = Font.Asset("font.png", "A");

            void Main() { Scene.Load("room.tmj"); Video.Init(); Text.Print(Ui, 2, 6, "A"); while (true) { Video.WaitVBlank(); } }
            """,
            gameGear: false).Warnings.Select(warning => warning.Message).ToArray();

        Assert.DoesNotContain(warnings, warning => warning.StartsWith("Tiled map 'room.tmj'", StringComparison.Ordinal));
        Assert.Contains(warnings, warning => warning.StartsWith("Font 'Ui' has 1 color the Master System background palette has no room for", StringComparison.Ordinal));
    }

    private const string Prefix = "import RetroSharp.Portable2D;\n";

    private MasterSystemTestMachine Run(string source, bool gameGear)
    {
        var machine = new MasterSystemTestMachine(Compile(source, gameGear).Rom, gameGear);
        machine.RunFrames(12);
        return machine;
    }

    private MasterSystemCompileResult Compile(string source, bool gameGear) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            Prefix + source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem);

    // The screen pixels of the cell, row by row.
    private static uint[] CellPixels(MasterSystemTestMachine machine, int column, int row)
    {
        var pixels = machine.ScreenPixels();
        var width = machine.Vdp.Width;
        return [.. Enumerable.Range(0, 64).Select(pixel => pixels[(((row * 8) + (pixel / 8)) * width) + (column * 8) + (pixel % 8)])];
    }

    // The bottom-right pixel of the screen's first cell, which the active scene's paper shows.
    private static uint ScenePixel(MasterSystemTestMachine machine) => CellPixels(machine, column: 0, row: 0)[63];

    // Each glyph tile's pixels from tile 6, as VRAM holds them and CRAM colors them, its entry-0 pixels as null.
    private static uint?[] GlyphTiles(MasterSystemTestMachine machine, bool gameGear) =>
        [.. Enumerable.Range(0, 2).SelectMany(glyph =>
        {
            var tile = machine.Vram((6 + glyph) * 32, 32);
            return Enumerable.Range(0, 64).Select(pixel =>
            {
                var (x, y) = (pixel % 8, pixel / 8);
                var entry = Enumerable.Range(0, 4).Sum(plane => ((tile[(y * 4) + plane] >> (7 - x)) & 1) << plane);
                return entry == 0 ? (uint?)null : Rgb(machine, entry, gameGear);
            });
        })];

    // A background entry's color as 0xRRGGBB: two bits a channel on the Master System, four on the Game Gear.
    private static uint Rgb(MasterSystemTestMachine machine, int entry, bool gameGear)
    {
        if (gameGear)
        {
            var bytes = machine.Cram(entry * 2, 2);
            var word = bytes[0] | (bytes[1] << 8);
            return (uint)(((word & 0xF) * 0x11) << 16 | (((word >> 4) & 0xF) * 0x11) << 8 | ((word >> 8) & 0xF) * 0x11);
        }

        var color = machine.Cram(entry, 1)[0];
        return (uint)(((color & 3) * 0x55) << 16 | (((color >> 2) & 3) * 0x55) << 8 | ((color >> 4) & 3) * 0x55);
    }

    // The colors of glyphs 0 to n - 1 as WriteFont draws them, null where transparent.
    private static uint?[] GlyphTileColors(int glyphs) =>
        [.. Enumerable.Range(0, glyphs).SelectMany(glyph => Enumerable.Range(0, 64).Select(pixel => FontPixel(glyph, pixel % 8, pixel / 8)))];

    // The font's glyph A, as WriteFont draws it, over a backdrop of that color: white, black, then transparent columns.
    private static uint[] GlyphPixels(uint backdrop) =>
        [.. Enumerable.Range(0, 64).Select(pixel => FontPixel(0, pixel % 8, pixel / 8) ?? backdrop)];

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

    // A scene of 32x24 cells over its own tileset of that many 8x8 patterns, each the bits of its number from firstPattern
    // on in ink over paper, the first ones all of the colors of solids when given, which its first cells draw in order, the
    // rest drawing the first; with a backdrop when given.
    private void WriteScene(
        string file,
        int tiles,
        (byte R, byte G, byte B)? ink = null,
        (byte R, byte G, byte B)? paper = null,
        int firstPattern = 0,
        string? backdrop = null,
        (byte R, byte G, byte B)[]? solids = null)
    {
        var art = Path.GetFileNameWithoutExtension(file) + ".png";
        TestPng.Write(Path.Combine(directory, art), tiles * 8, 8, (x, y) =>
            x / 8 < (solids?.Length ?? 0) ? solids![x / 8]
            : Bit(firstPattern + (x / 8) + 1, x % 8, y) ? ink ?? (0, 0, 0) : paper ?? (255, 255, 255));
        var data = Enumerable.Range(0, 32 * 24).Select(cell => cell < tiles ? cell + 1 : 1);
        File.WriteAllText(
            Path.Combine(directory, file),
            $$"""
              {
                "type": "map", "orientation": "orthogonal", "infinite": false,
                "width": 32, "height": 24, "tilewidth": 8, "tileheight": 8,
                {{(backdrop is null ? "" : $"\"backgroundcolor\": \"{backdrop}\",")}}
                "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
                "tilesets": [ { "firstgid": 1, "name": "tiles", "tilewidth": 8, "tileheight": 8, "tilecount": {{tiles}}, "columns": {{tiles}},
                                "image": "{{art}}", "imagewidth": {{tiles * 8}}, "imageheight": 8 } ],
                "layers": [ { "type": "tilelayer", "name": "scene", "width": 32, "height": 24, "data": [{{string.Join(',', data)}}] } ]
              }
              """);
    }

    // Pixel x, y of the pattern of number n: its top row the low bits of n, its second row the high ones.
    private static bool Bit(int n, int x, int y) => y switch { 0 => (n >> x & 1) != 0, 1 => (n >> (8 + x) & 1) != 0, _ => false };
}
