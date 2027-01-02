extern alias targetNes;

namespace RetroSharp.NES.Tests;

using RetroSharp.Core;
using RetroSharp.NES.Testing;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.Sdk.Portable2D.Tiled;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.TestSupport.LayeredMap;
using Layout = RetroSharp.NES.NesRuntimeMemoryLayout;
using Compiler = targetNes::RetroSharp.NES.NesRomCompiler;

/// <summary>
/// The layers of a map as bands of the NES's one background that move across at speeds of their own by the MMC3's
/// interrupt (#400): each frame against the picture Tiled's rule gives of the map, and each interrupt's writes against the
/// horizontal blank they must fall in.
/// </summary>
[LongRunning]
public sealed class NesBandTests
{
    private const int Columns = 48;

    // The HUD's row, the last a television shows whole.
    private const int HudLine = 224;

    // A scene of as many rows as the screen moves its picture up a row, so that a television shows its last one.
    private const int ScreenfulY = 8;

    private static readonly (int Width, int Height) Size = (256, 240);

    private readonly string folder = TestTemp.NewDirectory("bands").FullName;

    private string PathOf(string name) => Path.Combine(folder, name);

    // The rows of the name tables, which scenes under a camera that never moves down take at most.
    private static MapLayer[] Screenful(params MapLayer[] layers) => [.. layers.Select(layer => layer with { Gids = layer.Gids[..(Columns * 30)] })];

    private void Map(string file, params MapLayer[] layers) => Write(PathOf(file), Columns, Size, layers);

    private sealed record Built(NesRomBuildResult Result, string[] Limits)
    {
        internal byte[] Rom => Result.Rom;
    }

    private Built Compile(string source, ITargetFrontend? frontend = null)
    {
        List<Diagnostic> warnings = [];
        var result = Compiler.CompileSourceWithReport(
            frontend ?? Portable2DNesExtension.Frontend,
            "import RetroSharp.Portable2D;\n" + source,
            folder,
            Portable2DTestLibrary.Registry,
            sdkPluginRegistry: Portable2DTestLibrary.WithPortable2D(null),
            onFrontendWarnings: warnings.AddRange,
            machineExtensions: Portable2DNesLowering.ForPlugins(Portable2DTestLibrary.WithPortable2D(null)));
        return new(result, [.. warnings.Where(warning => warning.Code == DiagnosticCodes.AssetLimitation).Select(warning => warning.Message)]);
    }

    private Screen Play(string source, bool countsLines = false)
    {
        var build = Compile(source);
        Assert.True(build.Limits.Length == 0, string.Join("\n", build.Limits));
        return new Screen(build.Rom, countsLines);
    }

    [Theory]
    // By the counter that clocks on A12 and the one that clocks every line, and with the camera moved before the frame's
    // wait or after it.
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Each_band_moves_at_its_own_speed_over_every_name_table_boundary_both_ways(bool countsLines, bool waitsFirst)
    {
        var layers = Landscape(Columns, 0.25);
        Map("room.tmx", layers);
        var (before, after) = waitsFirst ? ("Video.WaitVBlank();", "") : ("", "Video.WaitVBlank();");
        var screen = Play($$"""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Go(i16 x) { {{before}} Camera.SetPosition(x, 0); Camera.Apply(); {{after}} }
            void Main()
            {
                Video.Init();
                for (i16 i in 0..52) { Go(i * 5); }
                for (i16 i in 0..76) { Go(255 - i * 5); }
                for (i16 i in 0..26) { Go(-125 + i * 5); }
                while (true) { Video.WaitVBlank(); }
            }
            """, countsLines);
        int[] steps = [.. Enumerable.Range(0, 52), .. Enumerable.Range(0, 76).Select(i => 51 - i), .. Enumerable.Range(0, 26).Select(i => i - 25)];

        screen.Follows([.. steps.Select(i => i * 5)], layers, late: 1);
    }

    [Fact]
    public void A_followed_camera_moves_a_band_faster_than_the_scene_to_both_ends_of_it()
    {
        var layers = Screenful(Landscape(Columns, 1.4));
        Map("room.tmx", layers);
        var screen = Play("""
            SceneAsset Stage = Scene.Load("room.tmx");
            struct Player : ICameraTarget { i16 x; pure i16 X() => x; pure i16 Y() => 100; }
            struct Walk : IGame
            {
                Player player;
                i16 step;
                void Start() { step = 3; player.x = 120; Camera.Follow(player); }
                void Draw() { }
                void Update() { if (player.x > 370) { step = -3; } player.x += step; }
            }
            void Main() { Walk game; Game.Run(ref game); }
            """);

        List<int> shown = [];
        for (var frame = 0; frame < 240; frame++)
        {
            screen.Frame();
            shown.Add(screen.SceneX);
            Assert.True(frame < 30 || screen.Shows(Shown(Size, Columns, screen.SceneX, ScreenfulY, false, layers)), $"Frame {frame}, with the scene at {screen.SceneX}.");
        }

        Assert.Equal((0, 128), (shown.Min(), shown.Max()));
        Assert.True(shown.LastIndexOf(0) > shown.IndexOf(128), "The camera never comes back.");
    }

    [Fact]
    public void A_step_that_misses_its_frame_leaves_the_last_one_whole_from_its_first_line()
    {
        var layers = Landscape(Columns, 0.25);
        layers[0] = layers[0] with { X = 0.5 };
        Map("room.tmx", layers);
        var screen = Play("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                u16 sum = 0;
                for (i16 i in 0..30)
                {
                    Camera.SetPosition(i * 5, 0);
                    Camera.Apply();
                    if (i % 3 == 2) { for (u16 wait in 0..i * 40) { sum += wait; } }
                    Video.WaitVBlank();
                }
                while (true) { Video.WaitVBlank(); }
            }
            """);

        var late = screen.Follows([.. Enumerable.Range(0, 30).Select(i => i * 5)], layers, late: 100);

        Assert.InRange(late, 10, 100);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_page_covers_the_bands_whole_and_gives_them_back_where_they_were(bool hud, bool coversHud)
    {
        var layers = Landscape(Columns, 0.25);
        Map("room.tmx", layers);
        TestPng.Write(PathOf("font.png"), 8, 8, (_, _) => (255, 0, 0));
        var screen = Play($$"""
            SceneAsset Stage = Scene.Load("room.tmx");
            FontAsset Ui = Font.Asset("font.png", "A");
            void Walk(i16 first) { for (i16 i in 0..20) { Camera.SetPosition((first + i) * 3, 0); Camera.Apply(); Video.WaitVBlank(); } }
            void Main()
            {
                Video.Init();
                {{(hud ? "Hud.Print(Ui, 0, 0, \"A\");" : "")}}
                Walk(0);
                Scene.Cover({{(coversHud ? "hud: true" : "")}});
                for (u8 i in 0..18) { Text.Print(Ui, 4, i, "AA"); }
                for (u8 i in 0..20) { Video.WaitVBlank(); }
                Scene.Uncover();
                for (u8 i in 0..20) { Video.WaitVBlank(); }
                Walk(20);
                while (true) { Video.WaitVBlank(); }
            }
            """);
        screen.Follows([.. Enumerable.Range(0, 20).Select(i => i * 3)], layers, late: 0, over: WithHud);

        // The page's text stands in one column down the rows that the bands moved.
        var page = new byte[Size.Width * Size.Height * 3];
        Paint(page, 32, 0, 16, 18 * 8);
        Paint(page, 0, HudLine, hud && !coversHud ? 8 : 0, 8);

        var covered = 0;
        for (var frame = 0; frame < 30; frame++)
        {
            screen.Frame();
            covered += screen.Shows(page) ? 1 : 0;
        }

        Assert.InRange(covered, 14, 24);
        screen.Follows([.. Enumerable.Range(19, 21).Select(i => i * 3)], layers, late: 0, over: WithHud);

        // The HUD's first cell alone, over the rows it takes.
        void WithHud(byte[] picture)
        {
            picture.AsSpan(3 * (hud ? HudLine : Size.Height) * Size.Width).Clear();
            Paint(picture, 0, HudLine, hud ? 8 : 0, 8);
        }
    }

    // Text in red.
    private static void Paint(byte[] picture, int left, int top, int width, int height)
    {
        for (var pixel = 0; pixel < width * height; pixel++)
        {
            var at = 3 * (((top + (pixel / width)) * Size.Width) + left + (pixel % width));
            picture[at] = 255;
            picture.AsSpan(at + 1, 2).Clear();
        }
    }

    [Fact]
    public void Scenes_with_bands_and_without_them_follow_each_other()
    {
        MapLayer[][] scenes =
        [
            Screenful(Landscape(Columns, 0.25)),
            Screenful(new MapLayer("scene", 1, 1, Mixed(Columns * 40, 7, Red, Green))),
            Screenful(new("top", -0.5, 1, Strip(Columns, 8, 0, 10)), new("scene", 1, 1, Strip(Columns, 9, 10, 30))),
        ];
        foreach (var (layers, index) in scenes.Select((layers, index) => (layers, index)))
        {
            Map($"room{index}.tmx", layers);
        }

        var screen = Play("""
            SceneAsset First = Scene.Load("room0.tmx");
            SceneAsset Plain = Scene.Load("room1.tmx");
            SceneAsset Last = Scene.Load("room2.tmx");
            void Walk()
            {
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                for (i16 i in 0..30) { Camera.SetPosition(i * 4, 0); Camera.Apply(); Video.WaitVBlank(); }
                Video.WaitVBlank();
            }
            void Main()
            {
                Video.Init();
                while (true)
                {
                    Scene.BeginActivate(First); Walk();
                    Scene.BeginActivate(Plain); Walk();
                    Scene.BeginActivate(Last); Walk();
                }
            }
            """);

        foreach (var layers in scenes.Concat(scenes))
        {
            screen.RunToFirstPicture();
            Assert.Null(screen.Different(Shown(Size, Columns, 0, ScreenfulY, false, layers)));
            screen.Follows([.. Enumerable.Range(1, 29).Select(i => i * 4)], layers, late: 0, cameraY: ScreenfulY);
        }

        // The vertical blanks that turn a scene on, of as many cycles as the build allows them.
        Assert.InRange(
            screen.LongestSceneCommit,
            1,
            Portable2DNesWorldActivationCommitBudget.Calculate(scenes.Length, packsWorlds: true, NesFramePlan.OamDmaCycles));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Bands_with_palettes_of_their_own_share_the_frame_with_sprites_animation_and_the_HUD(bool countsLines)
    {
        // The console gives each 16x16 pixels a palette.
        static int[] Blocks(int seed, int first, int rows, params int[] gids) =>
            Mixed(Columns / 2 * 15, seed, gids) is var blocks
                ? [.. Enumerable.Range(0, Columns * 30).Select(cell => cell / Columns >= first && cell / Columns < first + rows ? blocks[(cell / Columns / 2 * (Columns / 2)) + (cell % Columns / 2)] : 0)]
                : [];
        MapLayer[] layers =
        [
            new("sky", 0.2, 1, Blocks(1, 0, 8, Blinking, 0)),
            new("trees", 0.6, 1, Blocks(2, 8, 8, Green, Blue, Red)),
            new("scene", 1, 1, Blocks(3, 16, 8, Red, Blinking, Blue)),
            new("near", 0.9, 1, Blocks(4, 24, 6, Red, Green, Blinking)),
        ];
        Map("room.tmx", layers);
        TestPng.Write(PathOf("dot.png"), 8, 8, (_, _) => (255, 255, 255));
        TestPng.Write(PathOf("font.png"), 16, 8, (x, y) => x / 8 == y % 2 ? (255, 0, 0) : null);
        var screen = Play("""
            SceneAsset Stage = Scene.Load("room.tmx");
            FontAsset Ui = Font.Asset("font.png", "AB");
            SpriteAsset Dot = Sprite.Asset("dot.png");
            void Main()
            {
                Video.Init();
                i16 step = 0;
                while (true)
                {
                    Camera.SetPosition(step * 6, 0);
                    Camera.Apply();
                    for (u8 i in 0..16) { Sprite.Draw(Dot, 120, i * 8, 0); }
                    if ((step & 1) != 0) { Hud.Print(Ui, 0, 0, "ABAB"); } else { Hud.Print(Ui, 0, 0, "BABA"); }
                    Video.WaitVBlank();
                    if (step < 32) { step++; }
                }
            }
            """, countsLines);

        screen.Follows([.. Enumerable.Range(0, 33).Select(step => step * 6)], layers, late: 0, (x, y) => y < HudLine && x is < 120 or >= 128, animated: true);
    }

    [Fact]
    public void An_animated_cell_of_a_band_changes_wherever_the_camera_is()
    {
        // So few cells that the console writes them again instead of switching pages of patterns.
        MapLayer[] layers = [new("sky", 0.2, 1, new int[Columns * 40]), new("scene", 1, 1, [.. new int[Columns * 10], .. Enumerable.Repeat(Red, Columns * 30)])];
        layers[0].Gids[(4 * Columns) + 12] = Blinking;
        Map("room.tmx", layers);
        var screen = Play("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                for (i16 i in 0..50) { Camera.SetPosition(i * 4, 0); Camera.Apply(); Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """);
        screen.Follows([.. Enumerable.Range(0, 50).Select(i => i * 4)], layers, late: 0, animated: true);

        var drawings = new HashSet<bool>();
        for (var frame = 0; frame < 8; frame++)
        {
            screen.Frame();
            drawings.Add(screen.Shows(Shown(Size, Columns, 49 * 4, 0, true, layers)));
        }

        Assert.Equal(2, drawings.Count);
    }

    [Fact]
    public void A_tile_the_program_changes_shows_in_the_band_it_lies_in()
    {
        var layers = Landscape(Columns, 0.25);
        Map("room.tmx", layers);
        var screen = Play("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                for (i16 i in 0..30)
                {
                    Camera.SetPosition(i * 4, 0);
                    Camera.Apply();
                    if (i < 20) { Scene.SetTile(i * 16, 136, "hole"); }
                    Video.WaitVBlank();
                }
                while (true) { Video.WaitVBlank(); }
            }
            """);
        for (var frame = 0; frame < 80; frame++)
        {
            screen.Frame();
        }

        var changed = layers[3].Gids.ToArray();
        for (var column = 0; column < 40; column += 2)
        {
            changed[(17 * Columns) + column] = Hole;
        }

        layers[3] = layers[3] with { Gids = changed };
        Assert.True(screen.Shows(Shown(Size, Columns, 29 * 4, 0, false, layers)));
    }

    [Theory]
    [InlineData(false)]
    // The HUD's rows show under it, and the lines above it stay blank.
    [InlineData(true)]
    public void A_scene_smaller_than_the_screen_starts_with_its_bands_where_the_centered_camera_shows_them(bool hud)
    {
        const int columns = 16, rows = 20;
        MapLayer[] layers =
        [
            new("top", -0.5, 1, Strip(columns, 1, 0, 6)[..(columns * rows)]),
            new("scene", 1, 1, Strip(columns, 2, 6, 14)[..(columns * rows)]),
        ];
        Write(PathOf("room.tmx"), columns, Size, layers);
        TestPng.Write(PathOf("font.png"), 8, 8, (_, _) => (255, 0, 0));
        var screen = Play($$"""
            SceneAsset Stage = Scene.Load("room.tmx");
            FontAsset Ui = Font.Asset("font.png", "A");
            void Main()
            {
                Video.Init();
                {{(hud ? "Hud.Print(Ui, 0, 0, \"A\");" : "")}}
                Video.WaitVBlank();
                for (i16 i in 0..30) { Camera.SetX(i * 4 - 64); Camera.Apply(); Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """);

        screen.Follows([.. Enumerable.Range(0, 30).Select(i => (i * 4) - 64)], layers, late: 0, cameraY: -32, columns: columns, over: picture => Paint(picture, 0, HudLine, hud ? 8 : 0, 8));
    }

    [Theory]
    // The slice starts inside the first band, or the second, or the third.
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(10)]
    public void A_slice_of_the_map_shows_the_bands_from_its_own_first_row(int first)
    {
        const int rows = 30;
        var layers = Landscape(Columns, 0.25);
        Write(PathOf("room.tmx"), Columns, Size, layers, slice:
            $"""<property name="retrosharpSceneY" type="int" value="{first}"/><property name="retrosharpSceneHeight" type="int" value="{rows}"/>""");
        var screen = Play("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                for (i16 i in 0..50) { Camera.SetX(i * 3); Camera.Apply(); Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """);

        screen.Follows(
            [.. Enumerable.Range(0, 50).Select(i => i * 3)],
            [.. layers.Select(layer => layer with { Gids = layer.Gids[(Columns * first)..(Columns * (first + rows))] })], late: 0, cameraY: ScreenfulY);
    }

    [Theory]
    // The sky from the first row that streams, and from the screen's first.
    [InlineData(3, 1)]
    [InlineData(0, 25)]
    public void What_the_program_shows_outside_the_rows_of_the_scene_moves_with_it(int sky, int textRow)
    {
        const int streamY = 3, rows = 17;
        MapLayer[] layers =
        [
            new("sky", 0.5, 1, Strip(Columns, 1, sky, 6 - sky)[..(Columns * rows)]),
            new("scene", 1, 1, Strip(Columns, 2, 6, rows - 6)[..(Columns * rows)]),
        ];
        Write(PathOf("room.tmx"), Columns, Size, layers, streamY: streamY);
        TestPng.Write(PathOf("font.png"), 8, 8, (_, _) => (255, 0, 0));
        var screen = Play($$"""
            SceneAsset Stage = Scene.Load("room.tmx");
            FontAsset Ui = Font.Asset("font.png", "A");
            void Main()
            {
                Video.Init();
                Text.Print(Ui, 0, 20, "AAAAAAAA");
                Text.Print(Ui, 0, {{textRow}}, "AAAAAAAA");
                for (i16 i in 0..50) { Camera.SetX(i * 4); Camera.Apply(); Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """);
        int[] text = [.. Enumerable.Range(0, Columns * 30).Select(cell => cell % Columns < 8 && (cell / Columns == 20 || cell / Columns == textRow) ? Red : 0)];

        screen.Follows([.. Enumerable.Range(0, 50).Select(i => i * 4)], [.. layers, new("text", 1, 1, text)], late: 0);
    }

    [Fact]
    public void A_camera_initialized_again_shows_the_bands_from_the_start()
    {
        var layers = Landscape(Columns, 0.25);
        Map("room.tmx", layers);
        var screen = Play("""
            void Walk() { for (i16 i in 0..20) { Camera.SetPosition(i * 3, 0); Camera.Apply(); Video.WaitVBlank(); } Video.WaitVBlank(); }
            void Main()
            {
                Video.Init();
                Scene.Load("room.tmx");
                Camera.Init(48, 0, 30);
                Walk();
                Camera.Init(48, 0, 30);
                for (u8 i in 0..20) { Camera.SetPosition(0, 0); Camera.Apply(); Video.WaitVBlank(); }
                Walk();
                while (true) { Video.WaitVBlank(); }
            }
            """);
        int[] walk = [.. Enumerable.Range(0, 20).Select(i => i * 3)];

        // The last row the screen shows lies outside the camera's 30, and the camera draws it once it starts again.
        static bool AboveOverscan(int x, int y) => y < Size.Height - ScreenfulY;

        screen.Follows(walk, layers, late: 0, AboveOverscan, ScreenfulY);
        screen.Follows(walk, layers, late: 0, AboveOverscan, ScreenfulY);
    }

    [Fact]
    public void A_scene_whose_layers_move_together_builds_as_on_a_console_without_bands()
    {
        Map("room.tmx", [.. Landscape(Columns, 1).Select(layer => layer with { X = 1 })]);
        const string source = """
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                for (i16 i in 0..40) { Camera.SetPosition(i, 0); Camera.Apply(); Video.WaitVBlank(); }
            }
            """;

        Assert.Equal(Compile(source, Portable2DFrontend.Instance).Rom, Compile(source).Rom);
    }

    [Theory]
    [InlineData(0.5, 0.5, "", "Camera.SetPosition(4, 0);", "a band of scanlines moves only across, and down with the scene")]
    [InlineData(-4.5, 1, "", "Camera.SetPosition(4, 0);", "it goes past the 64 columns of the name tables somewhere in the camera's range")]
    [InlineData(0.5, 1, "Scene.RepeatVertically();", "Camera.SetPosition(4, 0);", "the scene repeats vertically, and a band has its rows once")]
    [InlineData(0.5, 1, "Scene.Cover(rows: 2);", "Camera.SetPosition(4, 0);", "the text of Scene.Cover's box lies in the scene's background here")]
    [InlineData(0.5, 1, "", "Camera.SetPosition(0, 4);", "the camera never moves across")]
    [InlineData(0.5, 1, "", "Camera.SetPosition(4, 4);", "the camera moves vertically, and the bands of this console keep their scanlines")]
    public void A_layer_the_console_cannot_show_apart_is_drawn_with_the_scene_and_the_build_says_why(double factorX, double factorY, string call, string move, string reason)
    {
        const int columns = 32, cells = columns * 30;
        Write(PathOf("room.tmx"), columns, Size, [new("far", factorX, factorY, Strip(columns, 1, 0, 6)[..cells]), new("scene", 1, 1, Strip(columns, 2, 20, 20)[..cells])]);

        var build = Compile($$"""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main() { Video.Init(); {{call}} {{move}} Camera.Apply(); Video.WaitVBlank(); }
            """);

        var warning = Assert.Single(build.Limits);
        Assert.Contains("'far'", warning);
        Assert.Contains(reason, warning);
    }

    [Fact]
    public void A_scene_wider_than_the_name_tables_is_drawn_whole_and_the_build_says_why()
    {
        Write(PathOf("room.tmx"), 80, Size, Landscape(80, 0.5));

        var build = Compile("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main() { Video.Init(); Camera.SetPosition(4, 0); Camera.Apply(); Video.WaitVBlank(); }
            """);

        Assert.Equal(4, build.Limits.Length);
        Assert.All(build.Limits, warning => Assert.Contains("the name tables hold 64 columns, and a scene of the program has 80", warning));
    }

    [Theory]
    // The factors that take longest to place and least, bands that move both ways, and rows of the scene between bands,
    // alone and over a HUD.
    [InlineData(1, 6, 0, 0.99998, false)]
    [InlineData(1, 6, 0, 0, false)]
    [InlineData(2, 4, 0, 0.999, false)]
    [InlineData(8, 2, 0, 0.999, false)]
    [InlineData(2, 4, 3, 0.999, false)]
    [InlineData(2, 4, 3, 0.999, true)]
    public void The_build_report_gives_the_bytes_and_the_worst_frame_of_the_bands(int bands, int rows, int gap, double factor, bool hud)
    {
        TestPng.Write(PathOf("font.png"), 8, 8, (_, _) => (255, 0, 0));
        Built Build(Func<int, double> speed)
        {
            MapLayer[] layers =
            [
                .. Enumerable.Range(0, bands).Select(band => new MapLayer("band" + band, speed(band), 1, Strip(Columns, band, band * (rows + gap), rows))),
                new("scene", 1, 1, Strip(Columns, 9, bands * (rows + gap), 40 - (bands * (rows + gap)))),
            ];
            Map("room.tmx", layers);
            var build = Compile($$"""
                SceneAsset Stage = Scene.Load("room.tmx");
                FontAsset Ui = Font.Asset("font.png", "A");
                void Main()
                {
                    Video.Init();
                    {{(hud ? "Hud.Print(Ui, 0, 0, \"A\");" : "")}}
                    for (i16 i in 0..76) { Camera.SetPosition(255 - i * 5, 0); Camera.Apply(); Video.WaitVBlank(); }
                    while (true) { Video.WaitVBlank(); }
                }
                """);
            Assert.True(build.Limits.Length == 0, string.Join("\n", build.Limits));
            return build;
        }

        var apart = Build(band => band % 2 == 0 ? factor : -factor / 2);
        var together = Build(_ => 1);
        var groups = ((BuildReportLayerScene[])apart.Result.Report.ExtensionSections.Single(section => section.Name == "layers").Content)[0].Groups;

        var cycles = groups.Sum(group => group.FrameCycles);
        Assert.Equal(groups.Sum(group => group.RamBytes), LayerBytes(apart) - LayerBytes(together));
        Assert.InRange(WorstFrame(apart) - WorstFrame(together), cycles * 17 / 20, cycles);

        static int LayerBytes(Built build) => build.Result.Report.Libraries.Ram.Sum(block => block.Bytes);

        // The most cycles of a frame that are not the wait's: those from the vertical blank to the start of the wait, and
        // the interrupts'.
        static long WorstFrame(Built build)
        {
            var cpu = new NesTestCpu(build.Rom);
            cpu.RunFrames(20);
            var (taken, worst, works, inIrq, last) = (0L, 0L, false, false, cpu.Cycles);
            cpu.OnStep = step =>
            {
                taken += (works || inIrq ? step.Cycle - last : 0) + (cpu.InIrqHandler && !inIrq ? 7 : 0);
                (works, inIrq, last) = (cpu.InNmi || cpu.Ram(Layout.Interrupts.FramePending) != 0, cpu.InIrqHandler, step.Cycle);
            };
            for (var frame = 0; frame < 90; frame++)
            {
                cpu.RunFrames(cpu.PhysicalFrames + 1);
                (worst, taken) = (Math.Max(worst, taken), 0);
            }

            return worst;
        }
    }

    [Fact]
    public void A_band_the_frame_has_no_time_left_to_move_is_drawn_with_the_scene_and_the_others_keep_the_pace()
    {
        const int bands = 19;
        var layers = Screenful(
        [
            .. Enumerable.Range(0, bands).Select(band => new MapLayer("band" + band, band % 2 == 0 ? 0.999 : -0.499, 1, Strip(Columns, band, band, 1))),
            new("scene", 1, 1, Strip(Columns, 99, bands, 40 - bands)),
        ]);
        Map("room.tmx", layers);
        var build = Compile("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                for (i16 i in 0..30) { Camera.SetPosition(i * 4, 0); Camera.Apply(); Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """);

        Assert.All(build.Limits, warning => Assert.Contains("this console's frame has no time left to move another band", warning));
        var shown = bands - build.Limits.Length;
        Assert.InRange(shown, 1, bands - 1);
        new Screen(build.Rom).Follows(
            [.. Enumerable.Range(0, 30).Select(i => i * 4)],
            [.. layers.Select((layer, index) => index < shown ? layer : layer with { X = 1 })], late: 0, cameraY: ScreenfulY);
    }

    /// <summary>A console that runs a ROM, a picture a frame, and checks every write to its video memory.</summary>
    private sealed class Screen
    {
        private readonly NesTestCpu cpu;
        private byte[] picture = [];

        internal Screen(byte[] rom, bool countsLines = false)
        {
            cpu = new NesTestCpu(rom) { Mmc3CountsLines = countsLines };
            cpu.OnVBlank = () => picture = cpu.ScreenColors();
        }

        /// <summary>Where the scene's rows of a <see cref="Landscape"/> start.</summary>
        internal int SceneX { get; private set; }

        /// <summary>The cycles of the longest interrupt of the vertical blank that turned the display on.</summary>
        internal long LongestSceneCommit => cpu.PpuWrites
            .Where(write => write.Register == 0x2001 && (write.Value & 0x18) != 0 && !write.RenderingEnabled)
            .Max(shown => cpu.NmiObservations.Where(nmi => shown.Cycle >= nmi.StartCycle && shown.Cycle <= nmi.Cycle).Select(nmi => nmi.DurationCycles).FirstOrDefault());

        /// <summary>Runs until the screen shows a picture again after a dark frame.</summary>
        internal void RunToFirstPicture()
        {
            foreach (var dark in new[] { true, false })
            {
                for (var frame = 0; picture.Distinct().Count() > 1 == dark; frame++)
                {
                    Assert.True(frame < 90, "The screen shows no first picture.");
                    Frame();
                }
            }
        }

        internal void Frame()
        {
            var before = cpu.PpuWrites.Count;
            cpu.RunUntilScanline(240);
            SceneX = cpu.ShownScroll(100).X;
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            Assert.Equal(1, cpu.ResetCount);
            var writes = cpu.PpuWrites.Skip(before).ToArray();
            Assert.DoesNotContain(writes, cpu.IsUnsafe);

            // Each interrupt's last two writes, the position across and the address, in one line's horizontal blank.
            foreach (var shown in writes.Where(write => write.InIrqHandler).Chunk(4))
            {
                Assert.Equal([0x2006, 0x2005, 0x2005, 0x2006], shown.Select(write => (int)write.Register));
                var (across, address) = (cpu.PpuTiming(shown[2].Cycle, true), cpu.PpuTiming(shown[3].Cycle, true));
                Assert.Equal(across.Scanline, address.Scanline);
                Assert.InRange(across.Dot, 257, 320);
                Assert.InRange(address.Dot, 257, 320);
            }
        }

        // A color of the console stands for the one of the map whose channels it has in its brighter half.
        internal bool Shows(byte[] expected, Func<int, int, bool>? compares = null) => Different(expected, compares) is null;

        /// <summary>The first line that does not show what is expected, or null.</summary>
        internal int? Different(byte[] expected, Func<int, int, bool>? compares = null)
        {
            for (var at = 0; at < picture.Length; at++)
            {
                if ((compares?.Invoke(at % Size.Width, at / Size.Width) ?? true)
                    && (NesPalette.Rgb(picture[at]).Key & 0x808080) != ((expected[at * 3] << 16 | expected[(at * 3) + 1] << 8 | expected[(at * 3) + 2]) & 0x808080))
                {
                    return at / Size.Width;
                }
            }

            return null;
        }

        /// <summary>
        /// The screen shows the map from each place in turn, a frame each but for those that show the one before again,
        /// which it counts after the first one, which also shows as the program starts.
        /// </summary>
        internal int Follows(int[] route, MapLayer[] layers, int late, Func<int, int, bool>? compares = null, int cameraY = 0, int columns = Columns, bool animated = false, Action<byte[]>? over = null)
        {
            var (repeated, waited) = (0, 0);
            for (var place = 0; place < route.Length;)
            {
                Frame();
                if (ShowsPlace(place))
                {
                    place++;
                    continue;
                }

                if (place > 0 && !ShowsPlace(place - 1))
                {
                    Assert.Fail($"The frame after place {place - 1} shows neither it, from line {Different(Picture(place - 1), compares)}, nor the next, {route[place]}, from line {Different(Picture(place), compares)}.");
                }

                if (place < 2)
                {
                    Assert.True(waited++ < 90, "The screen never leaves the first place.");
                    continue;
                }

                Assert.True(++repeated <= late, $"Place {place - 1}, {route[place - 1]}, shows again.");
            }

            return repeated;

            bool ShowsPlace(int place) => Shows(Picture(place), compares) || (animated && Shows(Picture(place, second: true), compares));

            byte[] Picture(int place, bool second = false)
            {
                var shown = Shown(Size, columns, route[place], cameraY, second, layers);
                over?.Invoke(shown);
                return shown;
            }
        }
    }
}
