extern alias targetMasterSystem;

namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.Core;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.Sdk.Portable2D.Tiled;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;
using Zafiro.MasterSystem.Debug.Core;
using static RetroSharp.TestSupport.LayeredMap;
using Compiler = targetMasterSystem::RetroSharp.MasterSystem.MasterSystemRomCompiler;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

/// <summary>
/// The layers of a map as bands of the Master System's one background, and the Game Gear's, that move across at speeds of
/// their own by line interrupts (#399): each frame against the picture Tiled's rule gives of the map.
/// </summary>
[LongRunning]
public sealed class MasterSystemBandTests
{
    private const int Columns = 160;

    private readonly string folder = TestTemp.NewDirectory("bands").FullName;

    private static MasterSystemProfile Profile(bool gameGear) => gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;

    private static (int Width, int Height) ScreenOf(bool gameGear) => gameGear ? (160, 144) : (256, 192);

    private string PathOf(string name) => Path.Combine(folder, name);

    private void Map(string file, bool gameGear, params MapLayer[] layers) => Write(PathOf(file), Columns, ScreenOf(gameGear), layers);

    private MasterSystemCompileResult Compile(string source, bool gameGear, ITargetFrontend? frontend = null) => Compiler.CompileSourceWithReport(
        frontend ?? Portable2DMasterSystemExtension.Frontend,
        "import RetroSharp.Portable2D;\n" + source,
        folder,
        Portable2DTestLibrary.Registry,
        sdkPluginRegistry: Portable2DTestLibrary.WithPortable2D(null),
        profile: Profile(gameGear),
        machineExtensions: Portable2DMasterSystemLowering.ForPlugins(Portable2DTestLibrary.WithPortable2D(null)));

    private static Diagnostic[] Limits(MasterSystemCompileResult build) =>
        [.. build.Warnings.Where(warning => warning.Code == DiagnosticCodes.AssetLimitation)];

    private Screen Play(string source, bool gameGear)
    {
        var build = Compile(source, gameGear);
        Assert.Empty(Limits(build));
        return new Screen(build, gameGear);
    }

    [Theory]
    // The camera stays at a row, so the boundaries lie on cells.
    [InlineData(false, 4, 0)]
    [InlineData(true, 4, 0)]
    // They cross every scanline, upwards and downwards, and bands come into view and leave it.
    [InlineData(false, 4, 3)]
    [InlineData(true, 4, 3)]
    // The nearest band uncovers two columns in a frame, and a row comes in with them.
    [InlineData(false, 8, 5)]
    [InlineData(true, 8, 5)]
    public void Each_band_moves_at_its_own_speed_and_its_boundaries_follow_the_camera(bool gameGear, int stepX, int stepY)
    {
        var layers = Landscape(Columns, 1.4);
        Map("room.tmx", gameGear, layers);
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
            """, gameGear);
        int[] steps = [.. Enumerable.Range(0, 36), .. Enumerable.Range(0, 72).Select(i => 35 - i), .. Enumerable.Range(0, 36).Select(i => i - 36)];

        screen.Follows([.. steps.Select(i => (i * stepX, i * stepY))], Columns, layers, late: 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_step_that_misses_its_frame_leaves_the_last_one_whole_from_its_first_line(bool gameGear)
    {
        var layers = Landscape(Columns, 1.4);
        Map("room.tmx", gameGear, layers);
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
            """, gameGear);

        var late = screen.Follows([.. Enumerable.Range(0, 30).Select(i => (i * 5, i * 3))], Columns, layers, late: 100);

        Assert.InRange(late, 10, 100);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_page_covers_the_bands_whole_and_gives_them_back_where_they_were(bool gameGear)
    {
        var layers = Landscape(Columns, 1.4);
        Map("room.tmx", gameGear, layers);
        var screen = Play("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Walk(i16 first) { for (i16 i in 0..20) { Camera.SetPosition((first + i) * 3, (first + i) * 2); Camera.Apply(); Video.WaitVBlank(); } }
            void Main()
            {
                Video.Init();
                Walk(0);
                Scene.Cover();
                for (u8 i in 0..20) { Video.WaitVBlank(); }
                Scene.Uncover();
                for (u8 i in 0..20) { Video.WaitVBlank(); }
                Walk(20);
                while (true) { Video.WaitVBlank(); }
            }
            """, gameGear);
        screen.Follows([.. Enumerable.Range(0, 20).Select(i => (i * 3, i * 2))], Columns, layers, late: 0);

        var page = new byte[ScreenOf(gameGear).Width * ScreenOf(gameGear).Height * 3];
        var covered = 0;
        for (var frame = 0; frame < 20; frame++)
        {
            screen.Frame();
            covered += screen.Shows(page) ? 1 : 0;
        }

        Assert.InRange(covered, 14, 20);
        screen.Follows([.. Enumerable.Range(19, 21).Select(i => (i * 3, i * 2))], Columns, layers, late: 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Scenes_with_bands_and_without_them_follow_each_other(bool gameGear)
    {
        MapLayer[][] scenes =
        [
            Landscape(Columns, 1.4),
            [new("scene", 1, 1, Mixed(Columns * 40, 7, Red, Green))],
            [new("top", -1.5, 1, Strip(Columns, 8, 0, 10)), new("scene", 1, 1, Strip(Columns, 9, 10, 30))],
        ];
        foreach (var (layers, index) in scenes.Select((layers, index) => (layers, index)))
        {
            Map($"room{index}.tmx", gameGear, layers);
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
            """, gameGear);

        foreach (var layers in scenes.Concat(scenes))
        {
            screen.Follows([.. Enumerable.Range(0, 30).Select(i => (i * 4, i))], Columns, layers, late: 0);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Bands_share_the_fullest_blank_with_sprites_palette_animation_edits_and_the_HUD(bool gameGear)
    {
        var (width, height) = ScreenOf(gameGear);
        var layers = Landscape(Columns, 1.4);
        var scene = layers[3] with { Gids = [.. layers[3].Gids.Select((gid, i) => gid == Red && i % 2 == 0 ? Blinking : gid)] };
        layers[3] = scene;
        Map("room.tmx", gameGear, layers);
        TestPng.Write(PathOf("dot.png"), 8, 8, (_, _) => (255, 255, 255));
        TestPng.Write(PathOf("font.png"), 16, 8, (x, y) => x / 8 == y % 2 ? (255, 255, 255) : null);
        var screen = Play($$"""
            [intrinsic("vblank_palette_write")] extern void Color(u8 entry, u8 color);
            SceneAsset Stage = Scene.Load("room.tmx");
            FontAsset Ui = Font.Asset("font.png", "AB");
            SpriteAsset Dot = Sprite.Asset("dot.png");
            void Main()
            {
                Video.Init();
                i16 step = 0;
                while (true)
                {
                    Color(0, 0);
                    Camera.SetPosition(step * 8, step * 3);
                    Camera.Apply();
                    for (u8 i in 0..16) { Sprite.Draw(Dot, 120, i * 8, 0); }
                    if ((step & 3) == 0) { Scene.SetTile(step * 8 + 40, 136, "hole"); }
                    if ((step & 1) != 0) { Hud.Print(Ui, 0, 0, "ABAB"); } else { Hud.Print(Ui, 0, 0, "BABA"); }
                    Video.WaitVBlank();
                    if (step < 40) { step++; }
                }
            }
            """, gameGear);
        bool Beside(int x, int y) => x is < 120 or >= 128 && (x >= 40 || y < height - 8);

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

        // The blank that takes a column and a row leaves an edit for the next one.
        bool Shows(int step) => new[] { (step, false), (step, true), (step - 1, false), (step - 1, true) }.Any(shown =>
        {
            var (edited, second) = shown;
            var changed = scene.Gids.ToArray();
            for (var edit = 0; edit <= edited; edit += 4)
            {
                changed[17 * Columns + 5 + edit] = Hole;
            }

            layers[3] = scene with { Gids = changed };
            return screen.Shows(Shown((width, height), Columns, step * 8, step * 3, second, layers), Beside);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_scene_whose_layers_move_together_builds_as_on_a_console_without_bands(bool gameGear)
    {
        Map("room.tmx", gameGear, [.. Landscape(Columns, 1).Select(layer => layer with { X = 1 })]);
        const string source = """
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                for (i16 i in 0..40) { Camera.SetPosition(i, i); Camera.Apply(); Video.WaitVBlank(); }
            }
            """;

        Assert.Equal(Compile(source, gameGear, Portable2DFrontend.Instance).Rom, Compile(source, gameGear).Rom);
    }

    [Theory]
    [InlineData(0.5, 0.5, "", "Camera.SetPosition(4, 0);", "this console scrolls the whole screen down at once, so a band of scanlines moves only across")]
    [InlineData(-2.5, 1, "", "Camera.SetPosition(4, 0);", "it moves more than twice as fast as the scene, and this console draws two columns of a band a frame")]
    [InlineData(0.5, 1, "Scene.RepeatVertically();", "Camera.SetPosition(4, 0);", "the scene repeats vertically, and a band has its rows once")]
    [InlineData(0.5, 1, "Scene.Cover(rows: 2);", "Camera.SetPosition(4, 0);", "the text of Scene.Cover's box lies in the scene's background here")]
    [InlineData(0.5, 1, "", "Camera.SetPosition(0, 4);", "the camera never moves across")]
    public void A_layer_the_console_cannot_show_apart_is_drawn_with_the_scene_and_the_build_says_why(double factorX, double factorY, string call, string move, string reason)
    {
        Map("room.tmx", false, new("far", factorX, factorY, Strip(Columns, 1, 0, 6)), new("scene", 1, 1, Strip(Columns, 2, 30, 10)));

        var build = Compile($$"""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main() { Video.Init(); {{call}} {{move}} Camera.Apply(); Video.WaitVBlank(); }
            """, gameGear: false);

        var warning = Assert.Single(Limits(build));
        Assert.Contains("'far'", warning.Message);
        Assert.Contains(reason, warning.Message);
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
        MasterSystemCompileResult Build(Func<int, double> speed)
        {
            MapLayer[] layers =
            [
                .. Enumerable.Range(0, bands).Select(band => new MapLayer("band" + band, speed(band), 1, Strip(Columns, band, band * rows, rows))),
                new("scene", 1, 1, Strip(Columns, 9, bands * rows, 40 - (bands * rows))),
            ];
            Map("room.tmx", false, layers);
            var build = Compile($$"""
                SceneAsset Stage = Scene.Load("room.tmx");
                void Main()
                {
                    Video.Init();
                    for (u8 i in 0..60) { Camera.SetPosition(240, 100); Camera.Apply(); Video.WaitVBlank(); }
                    for (i16 i in 0..{{steps}}) { Camera.SetPosition(240 - i * 8, 100 - i * 8); Camera.Apply(); Video.WaitVBlank(); }
                    while (true) { Video.WaitVBlank(); }
                }
                """, gameGear: false);
            Assert.Empty(Limits(build));
            return build;
        }

        var apart = Build(band => band % 2 == 0 ? factor : -factor);
        var together = Build(_ => 1);
        var groups = ((BuildReportLayerScene[])apart.ExtensionSections.Single(section => section.Name == "layers").Content)[0].Groups;

        Assert.Equal(groups.Sum(group => group.RamBytes), LayerBytes(apart) - LayerBytes(together));
        var cycles = groups.Sum(group => group.FrameCycles);
        Assert.InRange(WorstFrame(apart) - WorstFrame(together), cycles * 17 / 20, cycles);

        static int LayerBytes(MasterSystemCompileResult build) => build.LibraryRam.Sum(block => block.Bytes);

        // The most cycles between the end of a frame wait and the start of the next one.
        static long WorstFrame(MasterSystemCompileResult build)
        {
            var machine = new MasterSystemTestMachine(build.Rom);
            machine.TraceWritesTo(Layout.Interrupts.FramePending);
            var (since, worst) = (0L, 0L);
            for (var frame = 0; frame < 60 + steps; frame++)
            {
                machine.RunFrame();
                foreach (var write in machine.LastFrameTracedWrites)
                {
                    since = write.Value == 1 ? write.Cycle : since;
                    worst = frame > 50 && write.Value == 0 ? Math.Max(worst, write.Cycle - since) : worst;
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
        Map("room.tmx", false, layers);
        var build = Compile("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                for (i16 i in 0..30) { Camera.SetPosition(i * 8, i * 4); Camera.Apply(); Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """, gameGear: false);

        var refused = Limits(build);
        Assert.Equal(["'band5'", "'band6'", "'band7'"], refused.Select(warning => warning.Message.Split(' ')[2]));
        Assert.All(refused, warning => Assert.Contains("this console's frame has no time left to move another band", warning.Message));
        new Screen(build, gameGear: false).Follows(
            [.. Enumerable.Range(0, 30).Select(i => (i * 8, i * 4))], Columns,
            [.. layers.Select((layer, index) => index < 5 ? layer : layer with { X = 1 })], late: 0);
    }

    [Theory]
    // Going down, the scene rises 24 pixels over the layer on the whole screen. A HUD of two rows takes the camera 16
    // pixels further, and the scene 8 over the layer's rows.
    [InlineData("", "this console scrolls the whole screen down at once")]
    [InlineData("""Hud.Print(Ui, 0, 0, "A"); Hud.Print(Ui, 0, 1, "A");""", "it shares scanlines with layer 'scene'")]
    public void The_rows_of_the_HUD_count_in_the_rows_a_layer_shares_with_the_scene(string hud, string reason)
    {
        static int[] Rows(int first, int end) => [.. Enumerable.Range(0, Columns * 30).Select(cell => cell / Columns >= first && cell / Columns < end ? Red : 0)];
        Map("room.tmx", false, new("far", 0.5, 0.5, Rows(0, 10)), new("scene", 1, 1, Rows(13, 30)));
        TestPng.Write(PathOf("font.png"), 8, 8, (x, y) => x == y ? (255, 255, 255) : null);

        var build = Compile($$"""
            SceneAsset Stage = Scene.Load("room.tmx");
            FontAsset Ui = Font.Asset("font.png", "A");
            struct Player : ICameraTarget { pure i16 X() => 16; pure i16 Y() => 200; }
            struct Walk : IGame
            {
                Player player;
                void Start() { Camera.Follow(player); {{hud}} }
                void Draw() { }
                void Update() { }
            }
            void Main() { Walk game; Game.Run(ref game); }
            """, gameGear: false);

        Assert.Contains(reason, Assert.Single(Limits(build)).Message);
    }

    [Theory]
    // The nearest band has taken the columns of its text again, and the scene not yet those.
    [InlineData(200)]
    // The scene has taken every column again, and the sky none.
    [InlineData(400)]
    public void Text_printed_on_a_band_goes_when_the_band_takes_its_column_again_and_else_comes_back_after_a_page(int walk)
    {
        var layers = Landscape(Columns, 1.4);
        Map("room.tmx", false, layers);
        TestPng.Write(PathOf("font.png"), 80, 8, (_, _) => ((byte)255, (byte)255, (byte)255));
        var screen = Play($$"""
            SceneAsset Stage = Scene.Load("room.tmx");
            FontAsset Ui = Font.Asset("font.png", "0123456789");
            void Rest() { for (u8 i in 0..20) { Video.WaitVBlank(); } }
            void Main()
            {
                Video.Init();
                u8 digit = 1;
                Text.Print(Ui, 2, 1, $"{digit}");
                Text.Print(Ui, 30, 21, $"{digit}");
                for (i16 x = 0; x <= {{walk}}; x += 8) { Camera.SetPosition(x, 0); Camera.Apply(); Video.WaitVBlank(); }
                Rest();
                Scene.Cover();
                Rest();
                Scene.Uncover();
                Rest();
                Camera.SetPosition({{walk}} + 8, 0);
                while (true) { Camera.Apply(); Video.WaitVBlank(); }
            }
            """, gameGear: false);

        // The sky holds its text, a white digit and the two blank cells of its number, and the nearest band its own tiles.
        byte[] At(int x)
        {
            var picture = Shown(ScreenOf(false), Columns, x, 0, false, layers);
            for (var y = 8; y < 16; y++)
            {
                picture.AsSpan(3 * ((y * 256) + 16), 24).Fill(255);
                picture.AsSpan(3 * ((y * 256) + 24), 48).Clear();
            }

            return picture;
        }

        for (var (frame, places) = (0, 0); places < 2; frame++)
        {
            Assert.True(frame < 250, $"The screen shows {places} of the two places.");
            screen.Frame();
            places += screen.Shows(At(walk + (places * 8))) ? 1 : 0;
            Assert.True(places > 0 || frame < 100, "The text does not show before the page.");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_camera_initialized_again_shows_the_bands_from_the_start(bool gameGear)
    {
        var layers = Landscape(Columns, 1.4);
        Map("room.tmx", gameGear, layers);
        var screen = Play("""
            void Walk() { for (i16 i in 0..20) { Camera.SetPosition(i * 3, i * 2); Camera.Apply(); Video.WaitVBlank(); } Video.WaitVBlank(); }
            void Main()
            {
                Video.Init();
                Scene.Load("room.tmx");
                Camera.Init(160, 0, 40);
                Walk();
                Camera.Init(160, 0, 40);
                for (u8 i in 0..20) { Camera.SetPosition(0, 0); Camera.Apply(); Video.WaitVBlank(); }
                Walk();
                while (true) { Video.WaitVBlank(); }
            }
            """, gameGear);
        (int, int)[] walk = [.. Enumerable.Range(0, 20).Select(i => (i * 3, i * 2))];

        screen.Follows(walk, Columns, layers, late: 0);
        screen.Follows(walk, Columns, layers, late: 0);
    }

    /// <summary>A console that runs a ROM, a picture a frame, and checks every write to its video memory.</summary>
    private sealed class Screen
    {
        private readonly MasterSystemTestMachine machine;
        private readonly (int Width, int Height) size;

        // The Master System hides the first eight pixels of a line it scrolls.
        private readonly int left;
        private bool displayOn;
        private uint[] picture = [];

        internal Screen(MasterSystemCompileResult build, bool gameGear)
        {
            machine = new MasterSystemTestMachine(build.Rom, gameGear);
            machine.WatchVideoRegisterWrites();
            (size, left) = (ScreenOf(gameGear), gameGear ? 0 : 8);
        }

        internal void Frame()
        {
            machine.RunFrame();
            foreach (var (write, on) in MasterSystemVideoWriteSafety.InOrder(machine.LastFrameVramWrites.Concat(machine.LastFrameVideoRegisterWrites), displayOn))
            {
                Assert.True(MasterSystemVideoWriteSafety.IsSafe(write, on), $"{write.Space} ${write.Address:X4} written on line {MasterSystemTestMachine.DisplayLine(write.Scanline)} at ${write.PC:X4}.");
            }

            displayOn = machine.DisplayEnabled;
            Assert.Equal(0, machine.ResetCount);
            picture = machine.ScreenPixels();
        }

        internal bool Shows(byte[] expected, Func<int, int, bool>? compares = null)
        {
            for (var y = 0; y < size.Height; y++)
            {
                for (var x = left; x < size.Width; x++)
                {
                    var at = (y * size.Width) + x;
                    if ((compares?.Invoke(x, y) ?? true) && picture[at] != (uint)(expected[at * 3] << 16 | expected[at * 3 + 1] << 8 | expected[at * 3 + 2]))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// The screen shows the map from each place in turn, a frame each but for those that show the one before again,
        /// which it counts after the first one, which also shows as the program starts.
        /// </summary>
        internal int Follows((int X, int Y)[] route, int columns, MapLayer[] layers, int late)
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

                Assert.True(place == 0 || ShowsPlace(place - 1), $"The frame after place {place - 1} shows neither it nor the next, {route[place]}.");
                if (place < 2)
                {
                    Assert.True(waited++ < 90, "The screen never leaves the first place.");
                    continue;
                }

                Assert.True(++repeated <= late, $"Place {place - 1}, {route[place - 1]}, shows again.");
            }

            return repeated;

            bool ShowsPlace(int place) => Shows(LayeredMap.Shown(size, columns, route[place].X, route[place].Y, false, layers));
        }
    }
}
