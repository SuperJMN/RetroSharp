namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Core;
using RetroSharp.GameBoy.Testing;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.Sdk.Portable2D.Tiled;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;
using static RetroSharp.TestSupport.LayeredMap;

/// <summary>
/// The layers of a map as bands of the Game Boy's one background that move across at speeds of their own by STAT's
/// interrupt (#401), in one list with the page that covers the scene: each frame against the picture Tiled's rule gives of
/// the map, and every write to video memory and to the scroll against the lines being drawn.
/// </summary>
[LongRunning]
public sealed class GameBoyBandTests
{
    private const int Columns = 160;
    private const string NoTime = "this console's frame has no time left to move another band";

    private static readonly (int Width, int Height) Size = (160, 144);

    private readonly string folder = TestTemp.NewDirectory("bands").FullName;

    private string PathOf(string name) => Path.Combine(folder, name);

    private void Map(string file, params MapLayer[] layers) => Write(PathOf(file), Columns, Size, layers);

    private GameBoyRomBuildResult Compile(string source, ITargetFrontend? frontend = null) => RetroSharp.GameBoy.GameBoyRomCompiler.CompileSourceWithReport(
        frontend ?? Portable2DGameBoyExtension.Frontend,
        "import RetroSharp.Portable2D;\n" + source,
        folder,
        Portable2DTestLibrary.Registry,
        sdkPluginRegistry: Portable2DTestLibrary.WithPortable2D(null),
        machineExtensions: Portable2DGameBoyLowering.ForPlugins(Portable2DTestLibrary.WithPortable2D(null)));

    private static string[] Limits(GameBoyRomBuildResult build) =>
        [.. build.Report.Warnings.Where(warning => warning.Code == DiagnosticCodes.AssetLimitation).Select(warning => warning.Message)];

    private Screen Play(string source)
    {
        var build = Compile(source);
        Assert.True(Limits(build).Length == 0, string.Join("\n", Limits(build)));
        return new Screen(build);
    }

    [Theory]
    // The camera stays at a row, so the boundaries lie on cells.
    [InlineData(4, 0)]
    [InlineData(8, 0)]
    // They cross every scanline, upwards and downwards, and bands come into view and leave it.
    [InlineData(4, 3)]
    // The nearest band uncovers two columns in a frame, and a row comes in with them.
    [InlineData(8, 5)]
    public void Each_band_moves_at_its_own_speed_and_its_boundaries_follow_the_camera(int stepX, int stepY)
    {
        var layers = Landscape(Columns, 1.4);
        Map("room.tmx", layers);
        var down = stepY == 0 ? "0" : "y";
        var screen = Play($$"""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Go(i16 x, i16 y) { Camera.SetPosition(x, {{down}}); Camera.Apply(); Video.WaitVBlank(); }
            void Main()
            {
                Video.Init();
                for (i16 i in 0..36) { Go(i * {{stepX}}, i * {{stepY}}); }
                for (i16 i in 0..72) { Go({{35 * stepX}} - i * {{stepX}}, {{35 * stepY}} - i * {{stepY}}); }
                for (i16 i in 0..36) { Go({{-36 * stepX}} + i * {{stepX}}, {{-36 * stepY}} + i * {{stepY}}); }
                while (true) { Video.WaitVBlank(); }
            }
            """);
        int[] steps = [.. Enumerable.Range(0, 36), .. Enumerable.Range(0, 72).Select(i => 35 - i), .. Enumerable.Range(0, 36).Select(i => i - 36)];

        screen.Follows([.. steps.Select(i => (i * stepX, i * stepY))], Columns, layers, late: 0);
    }

    [Theory]
    // The camera rises above the scene while it moves across, with the layers apart and as one.
    [InlineData(true)]
    [InlineData(false)]
    public void The_rows_above_the_scene_come_into_view_while_the_camera_moves_across(bool apart)
    {
        var layers = Landscape(Columns * 2, 1.4);
        layers = apart ? layers : [.. layers.Select(layer => layer with { X = 1 })];
        Write(PathOf("room.tmx"), Columns * 2, Size, layers);
        var screen = Play("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                for (u8 i in 0..60) { Camera.SetPosition(480, 104); Camera.Apply(); Video.WaitVBlank(); }
                for (i16 i in 0..26) { Camera.SetPosition(480 - i * 4, 104 - i * 8); Camera.Apply(); Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """);

        screen.Follows([.. Enumerable.Range(0, 26).Select(i => (480 - (i * 4), 104 - (i * 8)))], Columns * 2, layers, late: 0);
    }

    [Fact]
    public void A_band_that_uncovers_more_columns_than_a_blank_takes_shows_the_rest_in_the_next_ones()
    {
        // The camera moves 15 pixels before a frame, and the band, over the whole screen, 30.
        MapLayer[] layers = [new("scene", 1, 1, Strip(Columns, 1, 0, 4)), new("near", 2, 1, Strip(Columns, 2, 4, 36))];
        Map("room.tmx", layers);
        var screen = Play("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Go(i16 x) { Camera.SetPosition(x, 64); Camera.Apply(); }
            void Wait() { for (u8 i in 0..4) { Video.WaitVBlank(); } }
            void Main()
            {
                Video.Init();
                for (u8 i in 0..20) { Go(0); Video.WaitVBlank(); }
                while (true) { Go(7); Go(15); Wait(); Go(8); Wait(); Go(0); Wait(); }
            }
            """);

        var place = 0;
        for (var frame = 0; frame < 150 && place < 30; frame++)
        {
            screen.Frame();
            place += screen.ShowsMap(Columns, (new[] { 15, 8, 0 }[place % 3], 64), layers) ? 1 : 0;
        }

        Assert.Equal(30, place);
    }

    [Fact]
    public void A_step_that_misses_its_frame_leaves_the_last_one_whole_from_its_first_line()
    {
        var layers = Landscape(Columns, 1.4);
        Map("room.tmx", layers);
        var screen = Play("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                u16 sum = 0;
                for (i16 i in 0..30)
                {
                    Camera.SetPosition(i * 5, i * 3);
                    Camera.Apply();
                    if (i % 3 == 2) { for (u16 wait in 0..i * 40) { sum += wait; } }
                    Video.WaitVBlank();
                }
                while (true) { Video.WaitVBlank(); }
            }
            """);

        var late = screen.Follows([.. Enumerable.Range(0, 30).Select(i => (i * 5, i * 3))], Columns, layers, late: 100);

        Assert.InRange(late, 10, 100);
    }

    [Theory]
    // The page's own text, over the whole screen and from a row in the middle of a band, whose split above it stays.
    [InlineData(0)]
    [InlineData(9)]
    public void A_page_covers_the_bands_and_gives_them_back_where_they_were(int top)
    {
        var layers = Landscape(Columns, 1.4);
        Map("room.tmx", layers);
        TestPng.Write(PathOf("font.png"), 8, 8, (_, _) => (255, 255, 255));
        var screen = Play($$"""
            SceneAsset Stage = Scene.Load("room.tmx");
            FontAsset Ui = Font.Asset("font.png", "A");
            void Walk(i16 first) { for (i16 i in 0..20) { Camera.SetPosition((first + i) * 3, (first + i) * 2); Camera.Apply(); Video.WaitVBlank(); } }
            void Main()
            {
                Video.Init();
                Walk(0);
                Scene.Cover({{(top == 0 ? "" : $"rows: {18 - top}")}});
                for (u8 i in {{top}}..18) { Text.Print(Ui, 4, i, "AA"); }
                for (u8 i in 0..20) { Video.WaitVBlank(); }
                Scene.Uncover();
                for (u8 i in 0..20) { Video.WaitVBlank(); }
                Walk(20);
                while (true) { Video.WaitVBlank(); }
            }
            """);
        screen.Follows([.. Enumerable.Range(0, 20).Select(i => (i * 3, i * 2))], Columns, layers, late: 0);

        // Above the page the scene; the page's text stands in two columns down its rows, which the bands moved.
        var page = Shown(Size, Columns, 19 * 3, 19 * 2, false, layers);
        page.AsSpan(3 * 160 * 8 * top).Clear();
        for (var y = top * 8; y < 144; y++)
        {
            page.AsSpan(3 * ((y * 160) + 32), 3 * 16).Fill(255);
        }

        var covered = 0;
        for (var frame = 0; frame < 20; frame++)
        {
            screen.Frame();
            covered += screen.Shows(page) ? 1 : 0;
        }

        Assert.InRange(covered, 12, 20);
        screen.Follows([.. Enumerable.Range(19, 21).Select(i => (i * 3, i * 2))], Columns, layers, late: 0);
    }

    [Fact]
    public void Scenes_with_bands_and_without_them_follow_each_other()
    {
        // One bank holds the columns of all three.
        const int columns = 128;
        MapLayer[][] scenes =
        [
            Landscape(columns, 1.4),
            [new("scene", 1, 1, Mixed(columns * 40, 7, Red, Green, Blue))],
            [new("top", -1.5, 1, Strip(columns, 8, 0, 10)), new("scene", 1, 1, Strip(columns, 9, 10, 30))],
        ];
        foreach (var (layers, index) in scenes.Select((layers, index) => (layers, index)))
        {
            Write(PathOf($"room{index}.tmx"), columns, Size, layers);
        }

        var screen = Play("""
            SceneAsset First = Scene.Load("room0.tmx");
            SceneAsset Plain = Scene.Load("room1.tmx");
            SceneAsset Last = Scene.Load("room2.tmx");
            void Walk()
            {
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                for (i16 i in 0..30) { Camera.SetPosition(i * 4, i); Camera.Apply(); Video.WaitVBlank(); }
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
            screen.Follows([.. Enumerable.Range(0, 30).Select(i => (i * 4, i))], columns, layers, late: 0);
            Assert.Equal(layers.Length > 1, screen.Cpu.InterruptEnable != 0);
        }
    }

    [Fact]
    public void Bands_share_the_fullest_blank_with_sprites_animation_edits_and_the_HUD()
    {
        var layers = Landscape(Columns, 1.4);
        var scene = layers[3] with { Gids = [.. layers[3].Gids.Select((gid, i) => gid == Red && i % 2 == 0 ? Blinking : gid)] };
        layers[3] = scene;
        Map("room.tmx", layers);
        TestPng.Write(PathOf("dot.png"), 8, 8, (_, _) => (255, 255, 255));
        TestPng.Write(PathOf("font.png"), 16, 8, (x, y) => x / 8 == y % 2 ? (255, 255, 255) : null);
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
                    Camera.SetPosition(step * 8, step * 3 + 2);
                    Camera.Apply();
                    for (u8 i in 0..10) { Sprite.Draw(Dot, i * 16, 48, 0); }
                    if ((step & 3) == 0) { Scene.SetTile(step * 8 + 40, 136, "hole"); }
                    if ((step & 1) != 0) { Hud.Print(Ui, 0, 0, "ABAB"); } else { Hud.Print(Ui, 0, 0, "BABA"); }
                    Video.WaitVBlank();
                    if (step < 40) { step++; }
                }
            }
            """);

        // A step whose work passes a frame shows in the next one, whole.
        var late = 0;
        for (var (step, waited) = (0, 0); step <= 40; waited++)
        {
            screen.Frame();
            if (Shows(step))
            {
                step++;
                continue;
            }

            Assert.True((step == 0 && waited < 60) || (step > 0 && Shows(step - 1)), $"The frame after step {step - 1} shows neither it nor the next.");
            late += step == 0 ? 0 : 1;
        }

        Assert.InRange(late, 0, 20);

        // The last edit may wait for a blank that takes no more than a column.
        bool Shows(int step) => new[] { (step, false), (step, true), (step - 4, false), (step - 4, true) }.Any(shown =>
        {
            var (edited, second) = shown;
            var changed = scene.Gids.ToArray();
            for (var edit = 0; edit <= edited; edit += 4)
            {
                changed[17 * Columns + 5 + edit] = Hole;
            }

            layers[3] = scene with { Gids = changed };
            return screen.ShowsMap(Columns, (step * 8, (step * 3) + 2), layers, second, rows: 17);
        });
    }

    [Theory]
    [InlineData(1.4, 3)]
    [InlineData(-2, 3)]
    [InlineData(-2, -3)]
    public void A_band_on_the_first_rows_moves_all_above_the_scene(double factor, int stepY)
    {
        MapLayer[] layers = [new("top", factor, 1, Strip(Columns, 1, 0, 4)), new("scene", 1, 1, Strip(Columns, 2, 4, 36))];
        Map("room.tmx", layers);
        var screen = Play($$"""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                for (i16 i in 0..60) { Camera.SetPosition(0, -60); Camera.Apply(); Video.WaitVBlank(); }
                for (i16 i in 0..50) { Camera.SetPosition(i * 8, i * {{stepY}} - 60); Camera.Apply(); Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """);

        screen.Follows([.. Enumerable.Range(0, 50).Select(i => (i * 8, (i * stepY) - 60))], Columns, layers, late: 0);
    }

    [Fact]
    public void A_scene_smaller_than_the_screen_starts_with_its_bands_where_the_centered_camera_shows_them()
    {
        // The band starts so far from the scene that the image cannot hold the columns of both alike.
        const int columns = 12, rows = 14;
        MapLayer[] layers = [new("top", -2, 1, Strip(columns, 1, 0, 6)[..(columns * rows)]), new("scene", 1, 1, Strip(columns, 2, 6, 14)[..(columns * rows)])];
        Write(PathOf("room.tmx"), columns, Size, layers);
        var (x, y) = (((columns * 8) - Size.Width) / 2, ((rows * 8) - Size.Height) / 2);
        var screen = Play($$"""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                Video.WaitVBlank();
                for (i16 i in 0..30) { Camera.SetPosition(i * 4 - {{-x}}, i - {{-y}}); Camera.Apply(); Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """);

        screen.Follows([.. Enumerable.Range(0, 30).Select(i => (x + (i * 4), y + i))], columns, layers, late: 0);
    }

    [Fact]
    public void A_scene_starts_with_its_bands_where_the_origin_of_the_map_puts_them()
    {
        // With the origin at the map's corner the camera starts half a screen past it, where the band lies 5 columns
        // further right than the map draws it.
        int[] sky = Strip(Columns, 1, 0, 6), moved = [.. Enumerable.Range(0, sky.Length).Select(i => i % Columns < 5 ? 0 : sky[i - 5])];
        var scene = new MapLayer("scene", 1, 1, Strip(Columns, 2, 6, 34));
        Map("room.tmx", new("sky", 0.5, 1, sky), scene);
        File.WriteAllText(PathOf("room.tmx"), File.ReadAllText(PathOf("room.tmx")).Replace("parallaxoriginx=\"80\"", "parallaxoriginx=\"0\""));
        var screen = Play("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                for (i16 i in 0..30) { Camera.SetPosition(i * 4, i); Camera.Apply(); Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """);

        screen.Follows([.. Enumerable.Range(0, 30).Select(i => (i * 4, i))], Columns, [new("sky", 0.5, 1, moved), scene], late: 0);
    }

    [Theory]
    // A scene lower than the screen that follows a taller one, both from the tile map's first row or from another, with its
    // layers apart and as one.
    [InlineData(true, 0)]
    [InlineData(false, 0)]
    [InlineData(true, 3)]
    [InlineData(false, 3)]
    [InlineData(true, 8)]
    [InlineData(false, 8)]
    public void A_scene_lower_than_the_screen_shows_nothing_over_or_under_its_rows(bool apart, int streamY)
    {
        const int columns = 136, rows = 15;
        int[] Rows(int seed, int first, int count) => Strip(columns, seed, streamY + first, count)[..(columns * rows)];
        MapLayer[] low = [new("sky", apart ? 0.5 : 1, 1, Rows(1, 0, 5)), new("scene", 1, 1, Rows(2, 5, rows - streamY - 5))];
        Write(PathOf("low.tmx"), columns, Size, low, streamY: streamY);
        MapLayer[] tall = [new("scene", 1, 1, Strip(columns, 3, streamY, 24)[..(columns * (streamY + 24))])];
        Write(PathOf("tall.tmx"), columns, Size, tall, streamY: streamY);
        var screen = Play("""
            SceneAsset Tall = Scene.Load("tall.tmx");
            SceneAsset Low = Scene.Load("low.tmx");
            void Walk()
            {
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                for (u8 i in 0..10) { Camera.SetPosition(0, 0); Camera.Apply(); Video.WaitVBlank(); } // down from the centered scene
                for (i16 i in 0..60) { Camera.SetPosition(i * 4, 0); Camera.Apply(); Video.WaitVBlank(); }
                Video.WaitVBlank();
            }
            void Main()
            {
                Video.Init();
                Scene.BeginActivate(Tall); Walk();
                Scene.BeginActivate(Low); Walk();
                while (true) { Video.WaitVBlank(); }
            }
            """);

        foreach (var layers in new[] { tall, low })
        {
            screen.Follows([.. Enumerable.Range(0, 60).Select(i => (i * 4, 0))], columns, layers, late: 0);
        }
    }

    [Theory]
    // No call moves the camera down, so the image itself shows the scene in the middle, its bands from a row of their own,
    // or from the row it names.
    [InlineData("", 0, 3)]
    [InlineData("Scene.BeginActivate(Low); Wait();", 0, 3)]
    [InlineData("Scene.BeginActivate(Low); Wait(); Camera.Init(160, 0, 12);", 0, 3)]
    [InlineData("", 4, 4)]
    [InlineData("Scene.BeginActivate(Low); Wait();", 4, 4)]
    [InlineData("Scene.BeginActivate(Low); Wait(); Camera.Init(160, 4, 12);", 4, 4)]
    public void A_scene_that_only_moves_across_keeps_its_bands_over_its_rows(string start, int streamY, int top)
    {
        const int rows = 12;
        int[] Rows(int seed, int first, int count, int from) => Strip(Columns, seed, from + first, count)[..(Columns * (from + rows))];
        MapLayer[] Low(int from) => [new("sky", 0.5, 1, Rows(1, 0, 2, from)), new("scene", 1, 1, Rows(2, 2, 10, from))];
        Write(PathOf("low.tmx"), Columns, Size, Low(streamY), streamY: streamY);
        var screen = Play($$"""
            SceneAsset Low = Scene.Load("low.tmx");
            void Wait() { while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } }
            void Main()
            {
                Video.Init();
                {{start}}
                for (i16 i in 0..60) { Camera.SetX(i * 4); Camera.Apply(); Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """);

        screen.Follows([.. Enumerable.Range(0, 60).Select(i => (i * 4, 0))], Columns, Low(top), late: 0);
    }

    [Theory]
    // Its rows go on past the tile map's last, whose next is the screen's first, after a scene whose columns are longer.
    [InlineData(true)]
    [InlineData(false)]
    public void A_scene_that_only_moves_across_shows_no_row_under_the_tile_map_at_the_top(bool apart)
    {
        MapLayer[] Scene(int streamY) =>
        [
            new("sky", apart ? 0.5 : 1, 1, Strip(Columns, 1, streamY, 3)[..(Columns * (streamY + 24))]),
            new("scene", 1, 1, Strip(Columns, 2, streamY + 3, 21)[..(Columns * (streamY + 24))]),
        ];
        Write(PathOf("high.tmx"), Columns, Size, Scene(0));
        Write(PathOf("low.tmx"), Columns, Size, Scene(16), streamY: 16);
        var screen = Play("""
            SceneAsset High = Scene.Load("high.tmx");
            SceneAsset Low = Scene.Load("low.tmx");
            void Walk()
            {
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                for (i16 i in 0..60) { Camera.SetPosition(i * 4, 0); Camera.Apply(); Video.WaitVBlank(); }
                Video.WaitVBlank();
            }
            void Main()
            {
                Video.Init();
                Scene.BeginActivate(High); Walk();
                Scene.BeginActivate(Low); Walk();
                while (true) { Video.WaitVBlank(); }
            }
            """);

        foreach (var streamY in new[] { 0, 16 })
        {
            screen.Follows([.. Enumerable.Range(0, 60).Select(i => (i * 4, 0))], Columns, Scene(streamY), late: 0);
        }
    }

    [Fact]
    public void A_scene_of_one_layer_that_only_moves_across_shows_no_row_under_the_tile_map_at_the_top()
    {
        // The camera of a map that is not packed: its column ends where the packed camera's does (#491).
        const int columns = 40, streamY = 16;
        MapLayer[] layers = [new("scene", 1, 1, Strip(columns, 2, streamY, 24)[..(columns * 40)])];
        Write(PathOf("low.tmx"), columns, Size, layers, streamY: streamY);
        var build = Compile("""
            SceneAsset Low = Scene.Load("low.tmx");
            void Main()
            {
                Video.Init();
                Scene.BeginActivate(Low);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                for (i16 i in 0..70) { Camera.SetX(i * 2); Camera.Apply(); Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """);

        Assert.True(Limits(build).Length == 0, string.Join("\n", Limits(build)));
        Assert.False(build.Report.CodeSymbols.Any(symbol => symbol.Name == "packed_camera_commit"), "The map is packed, so its camera is not the one this covers.");
        new Screen(build).Follows([.. Enumerable.Range(0, 70).Select(i => (i * 2, 0))], columns, layers, late: 0);
    }

    [Theory]
    // Past the tile map's height and back, where its first rows must show again over the scene's.
    [InlineData(true, 3, 65, "")]
    [InlineData(false, 3, 65, "")]
    // From a row under the screen's last.
    [InlineData(true, 20, 41, "")]
    [InlineData(false, 20, 41, "")]
    // The camera starts again over the scene.
    [InlineData(true, 3, 65, "Camera.Init(160, 3, 29);")]
    [InlineData(true, 20, 41, "Camera.Init(160, 20, 12);")]
    public void An_activated_scene_that_starts_under_the_first_row_scrolls_down_and_back(bool apart, int streamY, int up, string init)
    {
        int[] under = new int[Columns * 22]; // the rows under the forty of a strip, so that the packed camera moves every scene
        MapLayer[] layers =
        [
            new("sky", apart ? 0.5 : 1, 1, [.. Strip(Columns, 1, streamY, 5), .. under]),
            new("scene", 1, 1, [.. Strip(Columns, 2, streamY + 5, 10), .. under]),
            new("near", apart ? 1.5 : 1, 1, [.. Strip(Columns, 3, streamY + 15, 25 - streamY), .. Mixed(under.Length, 4, Red, Green, Blue)]),
        ];
        Write(PathOf("room.tmx"), Columns, Size, layers, streamY: streamY);
        var screen = Play($$"""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                Scene.BeginActivate(Stage);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                {{init}}
                for (i16 i in 0..50) { Camera.SetPosition(i * 4, i * 4); Camera.Apply(); Video.WaitVBlank(); }
                for (i16 i in 0..{{up}}) { Camera.SetPosition(196 - i * 2, 196 - i * 4); Camera.Apply(); Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """);

        // From the first step that shows some rows.
        screen.Follows(
            [.. Enumerable.Range(8, 42).Select(i => (i * 4, i * 4)), .. Enumerable.Range(0, up).Select(i => (196 - (i * 2), 196 - (i * 4)))], Columns, layers, late: 0);
    }

    [Theory]
    // The slice starts inside the first band, or under it.
    [InlineData(2)]
    [InlineData(5)]
    public void A_slice_of_the_map_shows_the_bands_from_its_own_first_row(int first) => ShowsSlice(first, 1, Landscape(Columns, 1.4));

    [Fact]
    public void A_slice_under_the_only_band_shows_the_scene_alone() =>
        ShowsSlice(4, 0, [new("far", 0.5, 1, Strip(Columns, 1, 0, 4)), new("scene", 1, 1, Strip(Columns, 2, 4, 36))]);

    private void ShowsSlice(int first, int stepY, MapLayer[] layers)
    {
        const int rows = 32;
        Write(PathOf("room.tmx"), Columns, Size, layers, slice:
            $"""<property name="retrosharpSceneY" type="int" value="{first}"/><property name="retrosharpSceneHeight" type="int" value="{rows}"/>""");
        var screen = Play($$"""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                for (i16 i in 0..50) { Camera.SetPosition(i * 2, i * {{stepY}}); Camera.Apply(); Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """);

        screen.Follows(
            [.. Enumerable.Range(0, 50).Select(i => (i * 2, i * stepY))], Columns,
            [.. layers.Select(layer => layer with { Gids = layer.Gids[(Columns * first)..(Columns * (first + rows))] })], late: 0);
    }

    [Fact]
    public void The_columns_of_a_band_leave_what_the_program_shows_outside_the_rows_of_the_scene()
    {
        const int streamY = 3, rows = 13;
        MapLayer[] layers =
        [
            new("sky", 0.5, 1, Strip(Columns, 1, streamY, 3)[..(Columns * rows)]),
            new("scene", 1, 1, Strip(Columns, 2, streamY + 3, rows - streamY - 3)[..(Columns * rows)]),
        ];
        Write(PathOf("room.tmx"), Columns, Size, layers, streamY: streamY);
        TestPng.Write(PathOf("font.png"), 8, 8, (_, _) => (255, 255, 255));
        var screen = Play("""
            SceneAsset Stage = Scene.Load("room.tmx");
            FontAsset Ui = Font.Asset("font.png", "A");
            void Main()
            {
                Video.Init();
                for (u8 i in 0..20) { Text.Print(Ui, i, 1, "A"); Text.Print(Ui, i, 15, "A"); Video.WaitVBlank(); }
                for (i16 i in 0..100) { Camera.SetPosition(i * 4, 0); Camera.Apply(); Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """);
        for (var frame = 0; frame < 300; frame++)
        {
            screen.Frame();
        }

        // Text in the first 20 columns of the tile map, over the scene and under it, which moves with the band its row is in.
        var picture = Shown(Size, Columns, 99 * 4, 0, false, layers);
        foreach (var (row, moved) in new[] { (1, 99 * 2), (15, 99 * 4) })
        {
            for (var y = 8 * row; y < 8 * (row + 1); y++)
            {
                for (var x = 0; x < Size.Width; x++)
                {
                    picture.AsSpan(3 * ((y * Size.Width) + x), 3).Fill((byte)((x + moved) % 256 < 8 * 20 ? 255 : 0));
                }
            }
        }

        Assert.True(screen.Shows(picture));
    }

    [Fact]
    public void A_scene_whose_layers_move_together_builds_as_on_a_console_without_bands_and_takes_no_interrupt()
    {
        Map("room.tmx", [.. Landscape(Columns, 1).Select(layer => layer with { X = 1 })]);
        const string source = """
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                for (i16 i in 0..40) { Camera.SetPosition(i, i); Camera.Apply(); Video.WaitVBlank(); }
            }
            """;
        var build = Compile(source);

        Assert.Equal(Compile(source, Portable2DFrontend.Instance).Rom, build.Rom);
        var screen = new Screen(build);
        for (var frame = 0; frame < 30; frame++)
        {
            screen.Frame();
            Assert.Equal(0, screen.Cpu.InterruptEnable);
        }
    }

    [Theory]
    [InlineData(0.5, 0.5, "", "Camera.SetPosition(4, 0);", "a band of scanlines moves only across, and down with the scene")]
    [InlineData(-2.5, 1, "", "Camera.SetPosition(4, 0);", "it moves more than twice as fast as the scene, and this console draws two columns of a band a frame")]
    [InlineData(0.5, 1, "Scene.RepeatVertically();", "Camera.SetPosition(4, 0);", "the scene repeats vertically, and a band has its rows once")]
    [InlineData(0.5, 1, "", "Camera.SetPosition(0, 4);", "the camera never moves across")]
    public void A_layer_the_console_cannot_show_apart_is_drawn_with_the_scene_and_the_build_says_why(double factorX, double factorY, string call, string move, string reason)
    {
        // 32 rows, the most a scene that repeats can have.
        Map("room.tmx", new("far", factorX, factorY, Strip(Columns, 1, 0, 6)[..(Columns * 32)]), new("scene", 1, 1, Strip(Columns, 2, 28, 12)[..(Columns * 32)]));

        var build = Compile($$"""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main() { Video.Init(); {{call}} {{move}} Camera.Apply(); Video.WaitVBlank(); }
            """);

        var warning = Assert.Single(Limits(build));
        Assert.Contains("'far'", warning);
        Assert.Contains(reason, warning);
    }

    [Theory]
    // Layers of some rows each, from the map's first row on, and the scene under them; each step of 8 pixels takes every
    // one of them to its next column, or to two.
    [InlineData(1, 1, 0.999)]
    [InlineData(1, 12, 1.999)]
    [InlineData(2, 4, 0.999)]
    [InlineData(4, 1, 0.999)]
    [InlineData(5, 4, 0.999)]
    public void The_build_report_gives_the_bytes_and_the_worst_frame_of_the_bands(int bands, int rows, double factor)
    {
        const int steps = 30;
        GameBoyRomBuildResult Build(Func<int, double> speed)
        {
            MapLayer[] layers =
            [
                .. Enumerable.Range(0, bands).Select(band => new MapLayer("band" + band, speed(band), 1, Strip(Columns, band, band * rows, rows))),
                new("scene", 1, 1, Strip(Columns, 9, bands * rows, 40 - (bands * rows))),
            ];
            Map("room.tmx", layers);
            var build = Compile($$"""
                SceneAsset Stage = Scene.Load("room.tmx");
                void Main()
                {
                    Video.Init();
                    for (u8 i in 0..60) { Camera.SetPosition(240, 100); Camera.Apply(); Video.WaitVBlank(); }
                    for (i16 i in 0..{{steps}}) { Camera.SetPosition(240 - i * 8, 100 - i * 8); Camera.Apply(); Video.WaitVBlank(); }
                    while (true) { Video.WaitVBlank(); }
                }
                """);
            Assert.Empty(Limits(build));
            return build;
        }

        var apart = Build(band => band % 2 == 0 ? factor : -factor);
        var together = Build(_ => 1);
        var groups = ((BuildReportLayerScene[])apart.Report.ExtensionSections.Single(section => section.Name == "layers").Content)[0].Groups;

        Assert.Equal(groups.Sum(group => group.RamBytes), LayerBytes(apart) - LayerBytes(together));
        var cycles = groups.Sum(group => group.FrameCycles);
        Assert.InRange(WorstFrame(apart) - WorstFrame(together), cycles * 17 / 20, cycles);

        static int LayerBytes(GameBoyRomBuildResult build) => build.Report.LibraryRam.Sum(block => block.Bytes);

        // The most cycles between the publication of a frame and the next wait for the vertical blank.
        static long WorstFrame(GameBoyRomBuildResult build)
        {
            var cpu = new Screen(build).Cpu;
            var (since, idle, worst) = (0L, 0L, 0L);
            while (cpu.VBlankWaitCompletions < 60 + steps)
            {
                var start = cpu.Cycles;
                cpu.StepInstruction();
                if (cpu.LastFrameSignal == GameBoyTestCpu.FrameSignal.Poll)
                {
                    idle = idle == 0 ? start : idle;
                }
                else if (cpu.LastFrameSignal is GameBoyTestCpu.FrameSignal.Ready or GameBoyTestCpu.FrameSignal.Admitted)
                {
                    worst = cpu.VBlankWaitCompletions > 50 ? Math.Max(worst, idle - since) : worst;
                    (since, idle) = (start, 0);
                }
            }

            return worst;
        }
    }

    [Fact]
    public void A_band_the_frame_has_no_time_left_to_move_is_drawn_with_the_scene_and_the_others_keep_the_pace()
    {
        MapLayer[] layers =
        [
            .. Enumerable.Range(0, 8).Select(band => new MapLayer("band" + band, band % 2 == 0 ? 0.999 : -0.999, 1, Strip(Columns, band, band * 2, 2))),
            new("scene", 1, 1, Strip(Columns, 9, 16, 24)),
        ];
        Map("room.tmx", layers);
        var build = Compile("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                for (i16 i in 0..30) { Camera.SetPosition(i * 8, i * 4); Camera.Apply(); Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """);

        var refused = Limits(build);
        Assert.Equal(["'band5'", "'band6'", "'band7'"], refused.Select(warning => warning.Split(' ')[2]));
        Assert.All(refused, warning => Assert.Contains(NoTime, warning));
        new Screen(build).Follows(
            [.. Enumerable.Range(0, 30).Select(i => (i * 8, i * 4))], Columns,
            [.. layers.Select((layer, index) => index < 5 ? layer : layer with { X = 1 })], late: 0);
    }

    [Theory]
    // No bank holds the cells of these scenes, whose columns the camera then decodes: a band that stays still fits beside
    // that, and one that moves takes more columns than a frame can decode.
    [InlineData(3, "0", 32, 0, 0)]
    [InlineData(3, "0", 32, 0.5, 1)]
    // Down as well, the camera alone decodes more than a frame holds.
    [InlineData(2, "i", 40, 0, 1)]
    [InlineData(1, "i", 40, 0.5, 0)]
    public void Scenes_too_large_for_their_columns_to_be_ready_leave_the_time_for_a_band_that_stays_still(int scenes, string down, int rows, double factor, int refused)
    {
        for (var scene = 0; scene < scenes; scene++)
        {
            Write(PathOf($"room{scene}.tmx"), 240, Size, [new("far", factor, 1, Strip(240, 1, 0, 6)[..(240 * rows)]), new("scene", 1, 1, Strip(240, 2, 6, 34)[..(240 * rows)])]);
        }

        var build = Compile($$"""
            {{string.Join('\n', Enumerable.Range(0, scenes).Select(scene => $"SceneAsset Stage{scene} = Scene.Load(\"room{scene}.tmx\");"))}}
            void Main()
            {
                Video.Init();
                Scene.BeginActivate(Stage0);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                for (i16 i in 0..50) { Camera.SetPosition(i * 4, {{down}}); Camera.Apply(); Video.WaitVBlank(); }
            }
            """);

        Assert.Equal(refused * scenes, Limits(build).Count(warning => warning.Contains(NoTime)));
    }

    [Theory]
    // Going down, the scene rises 24 pixels over the layer on the whole screen. A HUD of two rows takes the camera 16
    // pixels further, and the scene 8 over the layer's rows.
    [InlineData("", "a band of scanlines moves only across, and down with the scene")]
    [InlineData("""Hud.Print(Ui, 0, 0, "A"); Hud.Print(Ui, 0, 1, "A");""", "it shares scanlines with layer 'scene'")]
    public void The_rows_of_the_HUD_count_in_the_rows_a_layer_shares_with_the_scene(string hud, string reason)
    {
        static int[] Rows(int first, int end) => [.. Enumerable.Range(0, Columns * 24).Select(cell => cell / Columns >= first && cell / Columns < end ? Red : 0)];
        Map("room.tmx", new("far", 0.5, 0.5, Rows(0, 10)), new("scene", 1, 1, Rows(13, 24)));
        TestPng.Write(PathOf("font.png"), 8, 8, (x, y) => x == y ? (255, 255, 255) : null);

        var build = Compile($$"""
            SceneAsset Stage = Scene.Load("room.tmx");
            FontAsset Ui = Font.Asset("font.png", "A");
            struct Player : ICameraTarget { pure i16 X() => 16; pure i16 Y() => 180; }
            struct Walk : IGame
            {
                Player player;
                void Start() { Camera.Follow(player); {{hud}} }
                void Draw() { }
                void Update() { }
            }
            void Main() { Walk game; Game.Run(ref game); }
            """);

        Assert.Contains(reason, Assert.Single(Limits(build)));
    }

    [Fact]
    public void A_camera_initialized_again_shows_the_bands_from_the_start()
    {
        var layers = Landscape(Columns, 1.4);
        Map("room.tmx", layers);
        var screen = Play("""
            void Walk() { for (i16 i in 0..20) { Camera.SetPosition(i * 3, i * 2); Camera.Apply(); Video.WaitVBlank(); } Video.WaitVBlank(); }
            void Main()
            {
                Video.Init();
                Scene.Load("room.tmx");
                Camera.Init(160, 0, 32);
                Walk();
                Video.WaitVBlank();
                Camera.Init(160, 0, 32);
                for (u8 i in 0..20) { Camera.SetPosition(0, 0); Camera.Apply(); Video.WaitVBlank(); }
                Walk();
                while (true) { Video.WaitVBlank(); }
            }
            """);
        (int, int)[] walk = [.. Enumerable.Range(0, 20).Select(i => (i * 3, i * 2))];

        screen.Follows(walk, Columns, layers, late: 0);
        screen.Follows(walk, Columns, layers, late: 0);
    }

    [Fact]
    public void A_program_that_never_waits_for_a_frame_shows_its_bands_where_it_applies_the_camera()
    {
        var layers = Landscape(Columns, 1.4);
        Map("room.tmx", layers);
        var screen = Play("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                for (i16 i in 0..60) { Camera.SetPosition(i * 4, i * 2); Camera.Apply(); }
                while (true) { Camera.Apply(); }
            }
            """);

        screen.Follows([.. Enumerable.Range(0, 60).Select(i => (i * 4, i * 2))], Columns, layers, late: 0);
    }

    [Fact]
    public void A_follow_that_starts_far_from_the_first_column_shows_every_band_in_its_first_picture()
    {
        var layers = Landscape(Columns, 1.4);
        Map("far.tmx", layers);
        Map("near.tmx", layers);
        var screen = Play("""
            SceneAsset First = Scene.Load("near.tmx");
            SceneAsset Stage = Scene.Load("far.tmx");
            struct Player : ICameraTarget { i16 x; pure i16 X() => x; pure i16 Y() => 72; }
            struct Walk : IGame
            {
                Player player;
                u8 frame;
                void Start() { player.x = 80; Camera.Follow(player); Scene.Activate(First); }
                void Draw() { }
                void Update()
                {
                    frame += 1;
                    if (frame == 20) { player.x = 880; Scene.Activate(Stage); }
                }
            }
            void Main() { Walk game; Game.Run(ref game); }
            """);

        var (pictures, arrived, dark) = (0, 0, 0);
        for (var frame = 0; frame < 160 && arrived < 10; frame++)
        {
            screen.Frame();
            if (!screen.Displays)
            {
                dark++;
                continue;
            }

            pictures++;
            if (screen.Shows(Shown(Size, Columns, 800, 0, false, layers)))
            {
                arrived++;
                continue;
            }

            Assert.True(arrived == 0 && (pictures < 5 || screen.Shows(Shown(Size, Columns, 0, 0, false, layers))), $"Picture {pictures} shows neither place whole.");
        }

        Assert.Equal(10, arrived);
        Assert.InRange(dark, 1, 40); // both scenes' loads, and 11 more where a band streams each column of the jump
    }

    /// <summary>A console that runs a ROM, a picture a frame, and checks every write to what the display reads.</summary>
    private sealed class Screen
    {
        private readonly GameBoyTestCpu cpu;
        private int checkedWrites, checkedIo;

        // The shade of each color of the map, which the build chooses: one for each as long as a scene shows.
        private Dictionary<int, uint> shades = [];

        internal Screen(GameBoyRomBuildResult build)
        {
            cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true, LyReadsZeroWhileLcdOff = true, Marks = build.Report.CodeMarks };
            cpu.SetIoRegister(0xFF40, 0x91); // the display on, as the boot ROM leaves it
        }

        internal GameBoyTestCpu Cpu => cpu;

        /// <summary>Whether the display is on and has drawn a whole frame: off, video memory holds what no frame shows.</summary>
        internal bool Displays => cpu.ShownLines is not null && (cpu.Peek(0xFF40) & 0x80) != 0;

        // To the line after the picture, before the program writes the next one.
        internal void Frame()
        {
            cpu.RunPhysicalFrame();
            cpu.RunUntilLy(144);
            cpu.StepInstruction(); // the display shows the frame at the next one
            Assert.Equal(0, cpu.ResetCount);
            foreach (var write in cpu.VramWrites.Skip(checkedWrites))
            {
                Assert.False(write.Unsafe, $"{write}");
            }

            checkedWrites = cpu.VramWrites.Count;

            // The scroll and the LCDC change in no line being drawn.
            foreach (var write in cpu.IoWrites.Skip(checkedIo).Where(write => write is { Register: 0xFF40 or 0xFF42 or 0xFF43, LcdEnabled: true, Ly: < 144 }))
            {
                Assert.False(write.Cycles % 456 is >= 80 and < 252, $"{write}");
            }

            // The interrupt of an entry that line 0 starts comes on line 153, and would hold the writes to video memory there.
            Assert.DoesNotContain(cpu.IoWrites.Skip(checkedIo), write => write is { Register: 0xFF43, LcdEnabled: true, Ly: 0 });

            checkedIo = cpu.IoWrites.Count;
        }

        /// <summary>Whether the last frame shows a picture, each color of it in one shade.</summary>
        internal bool Shows(byte[] expected, Func<int, int, bool>? compares = null)
        {
            if (!Displays)
            {
                return false;
            }

            var found = new Dictionary<int, uint>(shades);
            for (var y = 0; y < Size.Height; y++)
            {
                for (var x = 0; x < Size.Width; x++)
                {
                    if (!(compares?.Invoke(x, y) ?? true))
                    {
                        continue;
                    }

                    var at = ((y * Size.Width) + x) * 3;
                    var shade = cpu.ShownBackgroundShade(x, y);
                    if (!found.TryAdd(expected[at] << 16 | expected[at + 1] << 8 | expected[at + 2], shade)
                        && found[expected[at] << 16 | expected[at + 1] << 8 | expected[at + 2]] != shade)
                    {
                        return false;
                    }
                }
            }

            if (found.Values.Distinct().Count() < 3)
            {
                return false;
            }

            shades = found;
            return true;
        }

        // A band that would take over on line 1 takes over on line 2.
        internal bool ShowsMap(int columns, (int X, int Y) at, MapLayer[] layers, bool second = false, int rows = 18) =>
            Shows(Shown(Size, columns, at.X, at.Y, second, layers), (_, y) => y < rows * 8 && (y != 1 || (at.Y & 7) != 7));

        /// <summary>
        /// The screen shows the map from each place in turn, a frame each but for those that show the one before again,
        /// which it counts after the first one, which also shows as the program starts.
        /// </summary>
        internal int Follows((int X, int Y)[] route, int columns, MapLayer[] layers, int late)
        {
            shades = [];
            var (repeated, waited) = (0, 0);
            for (var place = 0; place < route.Length;)
            {
                Frame();
                if (ShowsPlace(place))
                {
                    place++;
                    continue;
                }

                Assert.True(place == 0 || ShowsPlace(place - 1), $"The frame after place {place - 1} shows neither it nor the next, {route[place]}.");
                if (place < 2)
                {
                    Assert.True(waited++ < 90, "The screen never leaves the first place.");
                    continue;
                }

                Assert.True(++repeated <= late, $"Place {place - 1}, {route[place - 1]}, shows again.");
            }

            return repeated;

            bool ShowsPlace(int place) => ShowsMap(columns, route[place], layers);
        }
    }
}
