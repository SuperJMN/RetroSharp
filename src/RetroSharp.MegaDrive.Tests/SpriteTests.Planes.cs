namespace RetroSharp.MegaDrive.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugin;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.MegaDrive;
using RetroSharp.Sdk.Portable2D.Tiled;
using RetroSharp.TestSupport;
using Xunit;
using Zafiro.MegaDrive.Debug.Emulator;

// A map's layers on the two planes of the Mega Drive.
public sealed partial class SpriteTests
{
    // The tiles of Layered: three that do not change, one that turns from white to magenta, its second drawing and one
    // without a pixel.
    private const int Red = 1, Green = 2, Blue = 3, Blinking = 4, Hole = 6;

    private static readonly byte[][] Tones = [[0, 0, 0], [255, 0, 0], [0, 255, 0], [0, 0, 255], [255, 255, 255], [255, 0, 255], [0, 0, 0]];

    // Tiles without a pattern, so a cell that stays from another place shows.
    private static int[] Mixed(int count, int seed, params int[] gids)
    {
        var random = new Random(seed);
        return [.. Enumerable.Range(0, count).Select(_ => gids[random.Next(gids.Length)])];
    }

    private sealed record MapLayer(string Name, double X, double Y, int[] Gids);

    // A map of 8x8 tiles whose layers meet where the camera starts: a layer of factor f lies f times the camera further.
    private void Layered(string file, int columns, MapLayer[] layers, string coin = "", string slice = "")
    {
        int rows = layers[0].Gids.Length / columns;
        File.WriteAllText(PathOf(file), FormattableString.Invariant($$"""
            <map backgroundcolor="#000000" orientation="orthogonal" width="{{columns}}" height="{{rows}}" tilewidth="8" tileheight="8" parallaxoriginx="128" parallaxoriginy="112">
             <properties><property name="retrosharpStreamY" type="int" value="0"/>{{slice}}</properties>
             <tileset firstgid="1" name="tones" tilewidth="8" tileheight="8" tilecount="6" columns="6">
              <image source="tones.png" width="48" height="8"/>
              <tile id="0"><properties>{{coin}}</properties></tile>
              <tile id="3"><animation><frame tileid="3" duration="17"/><frame tileid="4" duration="17"/></animation></tile>
              <tile id="5"><properties><property name="name" value="hole"/></properties></tile>
             </tileset>
             {{string.Join('\n', layers.Select(layer => FormattableString.Invariant($"""
             <layer name="{layer.Name}" parallaxx="{layer.X}" parallaxy="{layer.Y}" width="{columns}" height="{rows}"><data encoding="csv">{string.Join(',', layer.Gids)}</data></layer>
             """)))}}
            </map>
            """));
        TestPng.Write(PathOf("tones.png"), 48, 8, (x, _) => x / 8 + 1 is var tile && tile == Hole ? null : (Tones[tile][0], Tones[tile][1], Tones[tile][2]));
    }

    // What the screen shows of a map with the camera at a place, from Tiled's rule alone: the front layer with a tile.
    private static byte[] Shown(int columns, int cameraX, int cameraY, bool second, params MapLayer[] layers)
    {
        var picture = new byte[256 * 224 * 3];
        for (int y = 0; y < 224; y++)
        for (int x = 0; x < 256; x++)
        {
            int tile = layers.Reverse().Select(layer =>
            {
                int column = ((int)Math.Floor(layer.X * cameraX + 0.5) + x) >> 3, row = ((int)Math.Floor(layer.Y * cameraY + 0.5) + y) >> 3;
                int gid = column >= 0 && column < columns && row >= 0 && row < layer.Gids.Length / columns ? layer.Gids[row * columns + column] : 0;
                return gid == Hole ? 0 : gid;
            }).FirstOrDefault(gid => gid != 0);
            Tones[tile == Blinking && second ? Blinking + 1 : tile].CopyTo(picture, (y * 256 + x) * 3);
        }
        return picture;
    }

    // The screen shows each place in turn, a frame each, and only before one the program draws the planes again for may
    // the display be off (Screen.Dark).
    private static void Plays(Screen screen, IEnumerable<(byte[] Picture, bool Redrawn)> route)
    {
        var places = route.ToArray();
        for (int place = 0, dark = 0; place < places.Length;)
        {
            var picture = screen.Frame();
            bool leaves = place + 1 < places.Length && places[place + 1].Redrawn;
            if (screen.Dark ? leaves : places[place].Picture.AsSpan().SequenceEqual(picture))
            {
                place++;
                dark = 0;
                continue;
            }
            Assert.True(places[place].Redrawn && screen.Dark && dark++ < 60, $"The frame after place {place - 1} does not show place {place}.");
        }
    }

    [Theory]
    // The first layer streams at each speed. One that stands still is drawn once.
    [InlineData(0.5, 0.25)]
    [InlineData(1, 0.5)]
    [InlineData(0.3, 0)]
    [InlineData(0, 0)]
    [InlineData(-0.5, 0.75)]
    public void A_jump_draws_both_planes_in_the_dark_and_each_step_after_it_shows_both_in_their_place(double factorX, double factorY)
    {
        MapLayer[] layers =
        [
            new("far", factorX, factorY, Mixed(96 * 72, 1, Red, Green, Blue)),
            new("scene", 1, 1, Mixed(96 * 72, 2, 0, 0, Red, Green)),
        ];
        Layered("room.tmx", 96, layers);
        var screen = new Screen(Build("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Go(i16 x, i16 y) { Camera.SetPosition(x, y); Camera.Apply(); Video.WaitVBlank(); }
            void Main()
            {
                Video.Init();
                for (i16 i in 0..40) { Go(i * 4, i * 4); }
                Go(500, 340);
                for (i16 i in 0..120) { Go(500 - i * 4, 340 - i * 2); }
                Go(512, 0);
                for (i16 i in 0..30) { Go(512, i * 4); }
            }
            """));
        (int X, int Y)[] route =
        [
            .. Enumerable.Range(0, 40).Select(i => (i * 4, i * 4)),
            (500, 340), .. Enumerable.Range(0, 120).Select(i => (500 - i * 4, 340 - i * 2)),
            (512, 0), .. Enumerable.Range(0, 30).Select(i => (512, i * 4)),
        ];

        Plays(screen, route.Select((camera, step) => (Shown(96, camera.X, camera.Y, false, layers), step is 0 or 40 or 161)));
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(-0.5)]
    public void A_layer_plane_B_holds_whole_follows_the_camera_from_end_to_end_without_writing_a_cell_of_it(double factorX)
    {
        // Over the 512 pixels of the camera's range the layer moves 256, which with the screen's are the plane's 64 cells.
        MapLayer[] layers = [new("far", factorX, 1, Mixed(96 * 28, 1, Red, Green, Blue)), new("scene", 1, 1, Mixed(96 * 28, 2, 0, Red, Green))];
        Layered("room.tmx", 96, layers);
        var screen = new Screen(Build("""
            SceneAsset Stage = Scene.Load("room.tmx");
            struct Player : ICameraTarget
            {
                i16 x;
                pure i16 X() => x;
                pure i16 Y() => 100;
            }
            struct Walk : IGame
            {
                Player player;
                void Start() { Camera.Follow(player); }
                void Draw() { }
                void Update() { player.x += Input.IsDown(Button.Left) ? -3 : 3; }
            }
            void Main() { Walk game; Game.Run(ref game); }
            """));
        int camera = 0;
        Assert.Equal(Shown(96, 0, 0, false, layers), screen.FirstPicture());

        Follow("", 512);
        Follow("left", 0);
        Assert.Equal(29, screen.PeakPlaneWrites); // a column of the scene

        void Follow(string buttons, int end)
        {
            for (int frame = 0; camera != end; frame++)
            {
                Assert.True(frame < 400, $"The camera stayed at {camera}.");
                var picture = screen.Frame(buttons);
                int step = Enumerable.Range(0, 5).FirstOrDefault(step => Shown(96, At(step), 0, false, layers).AsSpan().SequenceEqual(picture), -1);
                Assert.True(step >= 0, $"The frame after camera {camera} shows no place the camera can reach.");
                camera = At(step);
            }

            int At(int step) => camera < end ? Math.Min(camera + step, end) : Math.Max(camera - step, end);
        }
    }

    [Fact]
    public void Each_activated_scene_shows_its_own_layers_behind_it_and_nothing_of_the_last_one()
    {
        MapLayer[] moving = [new("far", 0.5, 0.5, Mixed(96 * 40, 1, Red, Green, Blue)), new("scene", 1, 1, Mixed(96 * 40, 2, 0, Red, Green))];
        MapLayer[] plain = [new("scene", 1, 1, Mixed(80 * 40, 3, 0, Green, Blue))];
        MapLayer[] still = [new("sky", 0, 0, Mixed(72 * 36, 4, Red, Green, Blue)), new("scene", 1, 1, Mixed(72 * 36, 5, 0, Red, Blue))];
        Layered("moving.tmx", 96, moving);
        Layered("plain.tmx", 80, plain);
        Layered("still.tmx", 72, still);
        // Two layers of one speed side by side, which the map draws one behind the scene and one in front.
        MapLayer[] bands =
        [
            new("high", 0.5, 1, Strip(88, 6, 0, 4)), new("scene", 1, 1, Strip(88, 7, 10, 20)),
            new("low", 0.5, 1, Strip(88, 8, 4, 6)), new("near", 0.75, 1, Strip(88, 9, 30, 10)),
        ];
        Layered("bands.tmx", 88, bands);
        var screen = new Screen(Build("""
            SceneAsset Moving = Scene.Load("moving.tmx");
            SceneAsset Plain = Scene.Load("plain.tmx");
            SceneAsset Still = Scene.Load("still.tmx");
            SceneAsset Bands = Scene.Load("bands.tmx");
            void Finish() { while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } }
            void Walk() { for (i16 i in 1..32) { Camera.SetPosition(i * 4, i * 2); Camera.Apply(); Video.WaitVBlank(); } }
            void Main()
            {
                Video.Init();
                while (true)
                {
                    Scene.BeginActivate(Moving); Finish(); Walk();
                    Scene.BeginActivate(Plain); Finish(); Walk();
                    Scene.BeginActivate(Bands); Finish(); Walk();
                    Scene.BeginActivate(Still); Finish(); Walk();
                }
            }
            """));
        IEnumerable<(byte[], bool)> Walk(int columns, MapLayer[] layers) =>
            Enumerable.Range(0, 32).Select(i => (Shown(columns, i * 4, i * 2, false, layers), i == 0));
        (byte[], bool)[] round = [.. Walk(96, moving), .. Walk(80, plain), .. Walk(88, bands), .. Walk(72, still)];

        Plays(screen, [.. round, .. round.SkipLast(1)]);
    }

    [Fact]
    public void A_cell_edited_or_collected_to_a_hole_shows_the_layer_behind_and_keeps_it_when_the_map_wraps_round()
    {
        MapLayer far = new("far", 0.5, 0.5, Mixed(128 * 40, 1, Green, Blue));
        var scene = Enumerable.Repeat(Green, 128 * 40).ToArray();
        scene[2 * 128 + 3] = scene[2 * 128 + 4] = Red;
        scene[30] = Hole;
        Layered("room.tmx", 128, [far, new("scene", 1, 1, scene)], """<property name="kind" value="Coin"/><property name="collected" value="hole"/>""");
        var screen = new Screen(Build("""
            enum TileKind { None, Coin }
            SceneAsset Stage = Scene.Load("room.tmx");
            void Go(i16 x) { Camera.SetPosition(x, 0); Camera.Apply(); Video.WaitVBlank(); }
            void Main()
            {
                Video.Init();
                Go(0);
                Scene.SetTile(16, 16, "hole");
                Scene.Collect(24, 16, 16, 8, TileKind.Coin);
                Go(0);
                for (i16 i in 1..181) { Go(i * 4); }
                for (i16 i in 1..181) { Go(720 - i * 4); }
            }
            """));
        int[] changed = [.. scene];
        changed[2 * 128 + 2] = changed[2 * 128 + 3] = changed[2 * 128 + 4] = Hole;

        Assert.Equal(Shown(128, 0, 0, false, far, new("scene", 1, 1, scene)), screen.FirstPicture());
        Plays(screen, Enumerable.Range(0, 181).Concat(Enumerable.Range(0, 180).Reverse())
            .Select(i => (Shown(128, i * 4, 0, false, far, new("scene", 1, 1, changed)), false)));
    }

    [Fact]
    public void An_animated_tile_behind_the_scene_moves_even_when_the_map_at_rest_hides_it()
    {
        // The only gap of the scene is over none of the layer's tiles until the camera has moved.
        var sky = Enumerable.Range(0, 64 * 28).Select(i => i % 64 < 4 ? Blinking : 0).ToArray();
        var scene = Enumerable.Range(0, 64 * 28).Select(i => i % 64 == 20 ? 0 : Green).ToArray();
        MapLayer[] layers = [new("sky", 0, 0, sky), new("scene", 1, 1, scene)];
        Layered("room.tmx", 64, layers);
        var screen = new Screen(Build("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                Camera.SetPosition(152, 0);
                Camera.Apply();
                while (true) { Video.WaitVBlank(); }
            }
            """));
        var pictures = new[] { false, true }.Select(second => Shown(64, 152, 0, second, layers)).ToArray();

        screen.FirstPicture();
        var turns = Enumerable.Range(0, 8).Select(_ => screen.Frame()).Select(picture => Array.FindIndex(pictures, picture.SequenceEqual)).ToArray();
        Assert.Contains(0, turns);
        Assert.Contains(1, turns);
        Assert.DoesNotContain(-1, turns);
    }

    [Theory]
    [InlineData(0, 1)]
    // Plane B takes no layer faster than the scene: it is drawn with it, which hides its animated tiles wherever the camera goes.
    [InlineData(2, 0)]
    public void An_analysis_reads_the_animated_tiles_the_map_at_rest_hides_only_of_a_layer_at_its_own_speed(double factor, int animations)
    {
        Layered("room.tmx", 64,
        [
            new("sky", factor, 1, [.. Enumerable.Repeat(Blinking, 64 * 28)]),
            new("scene", 1, 1, [.. Enumerable.Repeat(Green, 64 * 28)]),
        ]);
        int read = -1;
        var plugins = SdkPluginRegistry.Empty.Register(new SdkPluginDescriptor(
            "Tests.Reader", "1", SdkPluginDescriptor.StaticCompilerAbi, new("Tests.Reader", ""),
            [], [], [], [], [], SdkPluginCompatibilityDescriptor.Unspecified,
            ProgramAnalyzers: [new SdkPluginProgramAnalyzer("Tests.Reader.Animations", analysis => read = analysis
                .ReadResource(analysis.View.Declarations.Single(symbol => symbol.Name == "Stage")).GetProperty("Animations").GetArrayLength())]));

        Prepare("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                for (i16 i in 0..100) { Camera.SetPosition(i, 0); Camera.Apply(); Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """, plugins: plugins);

        Assert.Equal(animations, read);
    }

    [Fact]
    public void A_still_layer_shows_its_rows_outside_the_ones_the_scene_takes_of_the_map()
    {
        // The scene is the map's rows from 4 to 35. Only the rows of the sky above them hold blue tiles.
        MapLayer[] layers =
        [
            new("sky", 0.5, 0, [.. Mixed(96 * 4, 1, Blue, Green), .. Mixed(96 * 36, 2, Red, Green)]),
            new("scene", 1, 1, Mixed(96 * 40, 3, 0, Red)),
        ];
        Layered("room.tmx", 96, layers, slice: """<property name="retrosharpSceneY" type="int" value="4"/><property name="retrosharpSceneHeight" type="int" value="32"/>""");
        var screen = new Screen(Build("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                for (i16 i in 0..32) { Camera.SetPosition(i * 4, i); Camera.Apply(); Video.WaitVBlank(); }
            }
            """));

        Plays(screen, Enumerable.Range(0, 32).Select(i => (Shown(96, i * 4, 32 + i, false, layers), i == 0)));
    }

    [Fact]
    public void A_scene_loaded_without_a_name_shows_its_layer_at_its_speed()
    {
        MapLayer[] layers = [new("far", 0.5, 0.5, Mixed(64 * 32, 1, Red, Green, Blue)), new("scene", 1, 1, Mixed(64 * 32, 2, 0, Red))];
        Layered("room.tmx", 64, layers);
        var screen = new Screen(Build("""
            void Main()
            {
                Scene.Load("room.tmx");
                for (i16 i in 0..64) { Camera.SetPosition(i * 4, i / 2); Camera.Apply(); Video.WaitVBlank(); }
            }
            """));

        Plays(screen, Enumerable.Range(0, 64).Select(i => (Shown(64, i * 4, i / 2, false, layers), i == 0)));
    }

    // Four layers on rows of their own above and below the scene, the last one at a given speed.
    private static MapLayer[] Landscape(int columns, double near) =>
    [
        new("sky", 0, 1, Strip(columns, 1, 0, 3)),
        new("ridge", -0.5, 1, Strip(columns, 2, 3, 4)),
        new("trees", 0.6, 1, Strip(columns, 3, 7, 5)),
        new("scene", 1, 1, Strip(columns, 4, 12, 9)),
        new("near", near, 1, Strip(columns, 5, 21, 19)),
    ];

    private static int[] Strip(int columns, int seed, int first, int rows) =>
        [.. new int[columns * first], .. Mixed(columns * rows, seed, Red, Green, Blue), .. new int[columns * (40 - first - rows)]];

    [Theory]
    // The camera stays at a row, so the boundaries lie on cells.
    [InlineData(4, 0, 1.4, "")]
    // They cross every scanline, upwards and downwards.
    [InlineData(4, 3, 1.4, "")]
    // The nearest band uncovers two columns in a frame.
    [InlineData(8, 5, 1.4, "")]
    // Plane B moves by itself behind all of them.
    [InlineData(4, 3, 1.4, "far")]
    public void Each_band_moves_at_its_own_speed_and_its_boundaries_follow_the_camera(int stepX, int stepY, double near, string behind)
    {
        var bands = Landscape(160, near);
        MapLayer[] layers = behind == "" ? bands : [new(behind, 0.25, 0.5, Mixed(160 * 40, 9, Red, Green, Blue)), .. bands.Select(Holed)];
        Layered("room.tmx", 160, layers);
        string down = stepY == 0 ? "0" : "y";
        var program = Prepare($$"""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Go(i16 x, i16 y) { Camera.SetPosition(x, {{down}}); Camera.Apply(); Video.WaitVBlank(); }
            void Main()
            {
                Video.Init();
                for (i16 i in 0..30) { Go(i * {{stepX}}, i * {{stepY}}); }
                for (i16 i in 0..30) { Go({{29 * stepX}} - i * {{stepX}}, {{29 * stepY}} - i * {{stepY}}); }
                Go(600, {{stepY * 20}});
                for (i16 i in 1..30) { Go(600 - i * {{stepX}}, {{stepY * 20}}); }
                Go(-200, {{stepY * -8}});
                for (i16 i in 1..50) { Go(-200 + i * {{stepX}}, {{(stepY == 0 ? "0" : $"{stepY * -8} + i * {stepY}")}}); }
            }
            """);
        Assert.DoesNotContain(program.Warnings, warning => warning.Code == DiagnosticCodes.AssetLimitation);
        var screen = new Screen(MegaDriveRomCompiler.Compile(program, new Portable2DMegaDriveLowering()));
        (int X, int Y)[] away = [.. Enumerable.Range(0, 30).Select(i => (i * stepX, i * stepY))];

        Plays(screen,
        [
            .. away.Concat(away.Reverse()).Select((camera, step) => (Shown(160, camera.X, camera.Y, false, layers), step == 0)),
            .. Enumerable.Range(0, 30).Select(i => (Shown(160, 600 - i * stepX, stepY * 20, false, layers), i == 0)),
            .. Enumerable.Range(0, 50).Select(i => (Shown(160, -200 + i * stepX, (i - 8) * stepY, false, layers), i == 0)),
        ]);

        static MapLayer Holed(MapLayer layer, int seed) =>
            layer with { Gids = [.. layer.Gids.Zip(Mixed(layer.Gids.Length, 20 + seed, 0, 1), (gid, keeps) => gid * keeps)] };
    }

    [Theory]
    [InlineData(1.4, -200, 3)]
    [InlineData(-2, -200, 3)]
    [InlineData(2, -60, -3)]
    public void A_band_on_the_first_rows_moves_all_that_a_camera_above_the_scene_shows_over_it(double factor, int startY, int stepY)
    {
        MapLayer[] layers = [new("top", factor, 1, Strip(160, 1, 0, 4)), new("scene", 1, 1, Strip(160, 2, 4, 36))];
        Layered("room.tmx", 160, layers);
        var screen = new Screen(Build($$"""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                for (i16 i in 0..50) { Camera.SetPosition(i * 8, {{startY}} + i * {{stepY}}); Camera.Apply(); Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """));

        Plays(screen, Enumerable.Range(0, 50).Select(i => (Shown(160, i * 8, startY + i * stepY, false, layers), i == 0)));
    }

    [Fact]
    public void A_scene_smaller_than_the_screen_starts_with_its_bands_where_the_centred_camera_puts_them()
    {
        MapLayer[] layers = [new("near", 0.5, 1, Strip(16, 1, 0, 6)[..(16 * 20)]), new("scene", 1, 1, Strip(16, 2, 6, 14)[..(16 * 20)])];
        Layered("room.tmx", 16, layers);
        var screen = new Screen(Build("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                Video.WaitVBlank();
                for (i16 i in 0..30) { Camera.SetPosition(-64 + i * 4, -32 + i); Camera.Apply(); Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """));

        Assert.Equal(Shown(16, -64, -32, false, layers), screen.FirstPicture());
        Plays(screen, Enumerable.Range(0, 30).Select(i => (Shown(16, -64 + i * 4, -32 + i, false, layers), false)));
    }

    [Theory]
    // Bands alone, one of which takes in two columns a frame, and bands over a layer on plane B.
    [InlineData(1.4, false)]
    [InlineData(0.8, true)]
    public void Bands_share_the_fullest_blank_with_sprites_palette_animation_edits_and_the_HUD(double near, bool back)
    {
        var layers = Landscape(160, near);
        var scene = layers[3] with { Gids = [.. layers[3].Gids.Select((gid, i) => gid == Red && i % 2 == 0 ? Blinking : gid)] };
        layers[3] = scene;
        if (back)
        {
            layers = [new("far", 0.25, 0.5, Mixed(160 * 40, 9, Green, Blue)), .. layers.Where(layer => layer.Name != "ridge")];
        }
        Layered("room.tmx", 160, layers);
        Font();
        TestPng.Write(PathOf("dot.png"), 8, 8, (_, _) => (255, 255, 255));
        var program = Prepare("""
            [intrinsic("vblank_palette_write")] extern void Color(u8 entry, u8 color);
            SceneAsset Stage = Scene.Load("room.tmx");
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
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
                    for (u8 i in 0..64) { Sprite.Draw(Dot, 120, i * 3, 0); }
                    for (i16 i in 0..3) { Scene.SetTile(step * 8 + 40 + i * 8, 136, "hole"); }
                    if ((step & 1) != 0)
                    {
                        Hud.Print(Ui, 0, 0, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
                        Hud.Print(Ui, 0, 1, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");
                    }
                    else
                    {
                        Hud.Print(Ui, 0, 0, "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB");
                        Hud.Print(Ui, 0, 1, "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB");
                    }
                    Video.WaitVBlank();
                    if (step < 30) { step++; }
                }
            }
            """);
        Assert.DoesNotContain(program.Warnings, warning => warning.Code == DiagnosticCodes.AssetLimitation);
        var screen = new Screen(MegaDriveRomCompiler.Compile(program, new Portable2DMegaDriveLowering()));
        // Screen.Frame checks that no write leaves the blank. A step whose work passes a frame shows in the next one, whole.
        var picture = screen.FirstPicture();
        Assert.True(Shows(0));
        for (int step = 1, late = 0; step <= 30; picture = screen.Frame())
        {
            if (Shows(step)) step++;
            else Assert.True(Shows(step - 1) && late++ < 30, $"The frame after step {step - 1} shows neither it nor the next.");
        }

        for (int i = 0; i < 64; i++) picture = screen.Frame();
        var row = new string('B', 32);
        Assert.Equal(WithWindow([.. picture], row, row), picture);
        Assert.True(screen.UploadFrames > 1, "No tile was animated.");

        bool Shows(int step) => new[] { false, true }.Any(second => Expected(step, second).AsSpan().SequenceEqual(picture.AsSpan(0, 208 * 256 * 3)));

        byte[] Expected(int step, bool second)
        {
            // Each step edits one more tile of the row, up to the capacity of the list.
            var changed = scene.Gids.ToArray();
            for (int i = 0; i < Math.Min(step + 3, WorldTileChanges.Capacity); i++) changed[17 * 160 + 5 + i] = Hole;
            layers[Array.FindIndex(layers, layer => layer.Name == "scene")] = scene with { Gids = changed };
            var shown = Shown(160, step * 8, step * 3, second, layers);
            for (int y = 0; y < 197; y++) Array.Fill(shown, (byte)255, 3 * (y * 256 + 120), 24);
            return shown[..(208 * 256 * 3)];
        }
    }

    [Theory]
    [InlineData("0", 28)]
    [InlineData("i * 2", 224)]
    public void A_scene_with_bands_writes_the_entries_its_camera_needs_and_one_without_them_writes_one(string down, int entries)
    {
        Layered("bands.tmx", 96, Landscape(96, 0.8));
        Layered("plain.tmx", 96, [new("scene", 1, 1, Mixed(96 * 40, 3, 0, Green, Blue))]);
        var screen = new Screen(Build($$"""
            SceneAsset Bands = Scene.Load("bands.tmx");
            SceneAsset Plain = Scene.Load("plain.tmx");
            void Walk() { while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } for (i16 i in 0..40) { Camera.SetPosition(i * 4, {{down}}); Camera.Apply(); Video.WaitVBlank(); } }
            void Main()
            {
                Video.Init();
                Scene.BeginActivate(Bands); Walk();
                Scene.BeginActivate(Plain); Walk();
                while (true) { Video.WaitVBlank(); }
            }
            """));

        screen.FirstPicture();
        Assert.Equal(entries, InAFrame());
        for (int i = 0; i < 100; i++) screen.Frame();
        Assert.Equal(1, InAFrame());

        int InAFrame()
        {
            int before = screen.ScrollWrites;
            screen.Frame();
            return screen.ScrollWrites - before;
        }
    }

    [Fact]
    public void Text_printed_over_a_band_starts_at_the_first_whole_cell_of_the_band()
    {
        Font();
        var layers = Landscape(96, 0.8).Select(layer => layer with { Gids = [.. layer.Gids.Select(gid => gid == 0 ? 0 : Green)] }).ToArray();
        Layered("room.tmx", 96, layers);
        var screen = new Screen(Build("""
            SceneAsset Stage = Scene.Load("room.tmx");
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            void Main()
            {
                Video.Init();
                u8 digit = 1;
                Camera.SetPosition(100, 10);
                Camera.Apply();
                Video.WaitVBlank();
                while (true) { Text.Print(Ui, 2, 3, $"{digit}"); Text.Print(Ui, 2, 16, $"{digit}"); Video.WaitVBlank(); }
            }
            """));
        screen.FirstPicture();
        for (int i = 0; i < 4; i++) screen.Frame();
        var picture = screen.Frame();

        // Ten lines down, a cell starts 6 lines lower. The ridge is at -50, and the scene at 100.
        foreach (var (x, y) in new[] { (16 + 2, 24 + 6), (16 + 4, 128 + 6) })
            Assert.Equal([255, 0, 0], Pixel(picture, x + 1, y));
    }

    [Theory]
    [InlineData(0.5, 1, 0.25, 0, "Scene.Cover(rows: 2);", "'far'", "Scene.Cover's page would show the Mega Drive's plane B through its blank cells")]
    [InlineData(0.5, 1, 0.25, 0, "", "'near'", "the Mega Drive's plane B already shows layer 'far'")]
    [InlineData(1.5, 1, 0.25, 0, "", "'far'", "it moves faster than the scene and does not fit the Mega Drive's plane B, which takes one column and one row a frame")]
    // The scene's first tile lies under both, so either could be a band.
    [InlineData(0.5, 0.5, 0.25, 12, "Scene.Cover(rows: 2);", "'far'", "the Mega Drive moves a band of scanlines only across, and down with the scene")]
    [InlineData(-2.5, 1, 0.25, 12, "", "'far'", "it moves more than twice as fast as the scene, and the Mega Drive draws two columns of a band a frame")]
    public void A_layer_the_console_cannot_show_apart_is_drawn_with_the_scene_and_the_build_says_why(
        double factorX, double factorY, double nearFactorX, int sceneFrom, string cover, string layer, string reason)
    {
        Layered("room.tmx", 96,
        [
            new("far", factorX, factorY, [.. Enumerable.Range(0, 96 * 28).Select(i => i / 96 < 6 ? Red : 0)]),
            new("near", nearFactorX, 1, [.. Enumerable.Range(0, 96 * 28).Select(i => i / 96 is >= 6 and < 12 ? Blue : 0)]),
            new("scene", 1, 1, [.. Enumerable.Range(0, 96 * 28).Select(i => i / 96 >= sceneFrom && i % 96 == 0 ? Green : 0)]),
        ]);

        var program = Prepare($$"""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main() { Video.Init(); {{cover}} Camera.SetPosition(4, 0); Camera.Apply(); Video.WaitVBlank(); }
            """);

        var warning = Assert.Single(program.Warnings, warning => warning.Code == DiagnosticCodes.AssetLimitation && warning.Message.Contains($"Tiled layer {layer}"));
        Assert.Contains(reason, warning.Message);
    }

    [Fact]
    public void A_layer_the_blank_has_no_room_for_is_drawn_with_the_scene()
    {
        // Rows of the scene between the bands make each of them a strip more.
        Layered("room.tmx", 96,
        [
            new("far", 0.25, 0.5, Mixed(96 * 40, 9, Red, Green)),
            .. Enumerable.Range(0, 5).Select(band => new MapLayer("band" + band, 1.5 + band * 0.1, 1, Strip(96, band, band * 8, 4))),
            new("scene", 1, 1, Strip(96, 9, 36, 4)),
        ]);

        var program = Prepare("""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main() { Video.Init(); Camera.SetPosition(4, 4); Camera.Apply(); Video.WaitVBlank(); }
            """);

        var warnings = program.Warnings.Where(warning => warning.Code == DiagnosticCodes.AssetLimitation).ToArray();
        Assert.DoesNotContain(warnings, warning => warning.Message.Contains("'band0'"));
        var warning = Assert.Single(warnings, warning => warning.Message.Contains("'band4'"));
        Assert.Contains("the Mega Drive's vertical blank has no room left for another layer at a speed of its own", warning.Message);
    }

    [Fact]
    public void The_most_strips_the_plan_takes_stay_in_the_blank_with_every_other_upload()
    {
        // Eight bands and the rows below them over plane B: a ninth band would not fit.
        MapLayer[] layers =
        [
            new("far", 0.25, 0.5, Mixed(160 * 40, 9, Green, Blue)),
            .. Enumerable.Range(0, 9).Select(band => new MapLayer("band" + band, 0.91 + band * 0.01, 1, Strip(160, band, band * 4, 4))),
            new("scene", 1, 1, [.. new int[160 * 36], .. Mixed(160 * 4, 3, Red, Green, Blinking)]),
        ];
        Layered("room.tmx", 160, layers);
        Font();
        TestPng.Write(PathOf("dot.png"), 8, 8, (_, _) => (255, 255, 255));
        var program = Prepare("""
            SceneAsset Stage = Scene.Load("room.tmx");
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            SpriteAsset Dot = Sprite.Asset("dot.png");
            struct Play : IGame
            {
                u8 step;
                void Start() { Scene.Activate(Stage); }
                void Update()
                {
                    if ((step & 31) == 0) { Screen.Play(Effect.FadeIn, 16); }
                    if ((step & 31) == 16) { Screen.Play(Effect.FadeOut, 16); }
                    Camera.SetPosition(step * 4, step);
                    for (i16 i in 0..3) { Scene.SetTile(step * 4 + 40 + i * 8, 136, "hole"); }
                    if (step < 120) { step++; }
                }
                void Draw()
                {
                    for (u8 i in 0..64) { Sprite.Draw(Dot, 120, i * 3, 0, effect: Effect.Flash); }
                    if ((step & 1) != 0) { Hud.Print(Ui, 0, 0, "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"); }
                    else { Hud.Print(Ui, 0, 0, "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB"); }
                }
            }
            void Main() { Play game; Game.Run(ref game); }
            """);
        var refused = Assert.Single(program.Warnings, warning => warning.Code == DiagnosticCodes.AssetLimitation);
        Assert.Contains("vertical blank has no room left", refused.Message);
        var screen = new Screen(MegaDriveRomCompiler.Compile(program, new Portable2DMegaDriveLowering()));

        // Screen.Frame checks that no write leaves the blank.
        screen.FirstPicture();
        int before = screen.ScrollWrites;
        for (int i = 0; i < 240; i++)
        {
            int cells = screen.WindowWrites;
            screen.Frame();
            Assert.InRange(screen.WindowWrites - cells, 0, 1); // what is left for the HUD
        }
        Assert.True(screen.ScrollWrites - before >= 120 * 448);
    }

    [Theory]
    // The camera goes 16 pixels down over the whole screen, where the layer moves 24 and plane B holds it. Two rows of HUD
    // take it 16 further and the layer 24: past the end of the plane, and too fast for it to follow.
    [InlineData("", 0)]
    [InlineData("""Hud.Print(Ui, 0, 0, "A"); Hud.Print(Ui, 0, 1, "A");""", 1)]
    public void The_rows_of_the_HUD_count_in_how_far_a_layer_moves(string hud, int warnings)
    {
        Font();
        Layered("room.tmx", 32, [new("far", 1, 1.5, Mixed(32 * 30, 1, Red, Green)), new("scene", 1, 1, Mixed(32 * 30, 2, 0, Blue))]);

        var program = Prepare($$"""
            SceneAsset Stage = Scene.Load("room.tmx");
            FontAsset Ui = Font.Asset("font.png", "0123456789AB-");
            struct Player : ICameraTarget { pure i16 X() => 16; pure i16 Y() => 200; }
            struct Walk : IGame
            {
                Player player;
                void Start() { Camera.Follow(player); {{hud}} }
                void Draw() { }
                void Update() { }
            }
            void Main() { Walk game; Game.Run(ref game); }
            """);

        Assert.Equal(warnings, program.Warnings.Count(warning => warning.Code == DiagnosticCodes.AssetLimitation));
    }

    [Theory]
    [InlineData(0.5, 0.5, false)]
    [InlineData(1, 0.999, false)]
    [InlineData(0.333, 0, false)]
    [InlineData(0, 0.5, false)]
    [InlineData(0, 0, true)]
    public void The_build_report_gives_the_bytes_and_the_worst_frame_of_plane_B(double factorX, double factorY, bool resident)
    {
        const int steps = 100;
        Layered("room.tmx", 96, [new("far", factorX, factorY, Mixed(96 * 72, 1, Red, Green, Blue)), new("scene", 1, 1, Mixed(96 * 72, 2, 0, Red, Green))]);
        var (plane, merged) = ApartAndMerged("Camera.SetPosition(400 - i * 4, 320 - i * 3);", steps);
        var group = ((BuildReportLayerScene[])plane.Sections.Single(section => section.Name == "layers").Content)[0].Groups[0];

        int cycles = WorstFrame(plane, steps) - WorstFrame(merged, steps);
        Assert.Equal(("plane", resident), (group.Shown, group.Resident));
        Assert.InRange(LayerBytes(plane) - LayerBytes(merged), group.RamBytes, group.RamBytes + 1); // a byte may align the block
        Assert.InRange(cycles, group.FrameCycles * 9 / 10, group.FrameCycles);
    }

    [Theory]
    [InlineData("0", 0.999, -1)]
    [InlineData("0", 1.999, -1)]
    [InlineData("96 - i", 0.999, -1)]
    [InlineData("96 - i", 1.999, -1)]
    // With a layer on plane B, which the plan takes before the bands or after the first one.
    [InlineData("96 - i", 0.999, 0)]
    [InlineData("96 - i", 0.999, 1)]
    public void The_build_report_gives_the_bytes_and_the_worst_frame_of_the_bands(string down, double near, int plane)
    {
        // Almost every step of 8 pixels takes each layer that moves to its next column.
        const int steps = 60;
        var layers = Landscape(160, near).ToList();
        layers[1] = layers[1] with { X = -0.999 };
        layers[2] = layers[2] with { X = 0.999 };
        // Without a camera that moves down only the rows at the top of the map come on screen.
        if (down == "0") layers[4] = layers[4] with { Gids = Strip(160, 5, 21, 7) };
        if (plane >= 0) layers.Insert(plane, new("far", 0.999, 0.999, Strip(160, 9, 12, 9)));
        Layered("room.tmx", 160, [.. layers]);
        var (apart, merged) = ApartAndMerged($"Camera.SetPosition(640 - i * 8, {down});", steps);
        var groups = ((BuildReportLayerScene[])apart.Sections.Single(section => section.Name == "layers").Content)[0].Groups;

        Assert.Equal(layers.Select(layer => layer.Name switch { "scene" => "merged", "far" => "plane", _ => "band" }), groups.Select(group => group.Shown));
        int cycles = groups.Sum(group => group.FrameCycles), ram = groups.Sum(group => group.RamBytes);
        Assert.InRange(LayerBytes(apart) - LayerBytes(merged), ram, ram + 1);
        Assert.InRange(WorstFrame(apart, steps) - WorstFrame(merged, steps), cycles * 9 / 10, cycles);
    }

    private (MegaDriveImage Apart, MegaDriveImage Merged) ApartAndMerged(string move, int steps)
    {
        string source = $$"""
            SceneAsset Stage = Scene.Load("room.tmx");
            void Main()
            {
                Video.Init();
                Scene.BeginActivate(Stage);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                for (i16 i in 0..{{steps}}) { {{move}} Camera.Apply(); Video.WaitVBlank(); }
                while (true) { Video.WaitVBlank(); }
            }
            """;
        MegaDriveImage Compile(Portable2DFrontend frontend) => MegaDriveRomCompiler.Compile(Prepare(source, frontend: frontend), new Portable2DMegaDriveLowering());
        return (Compile(Portable2DMegaDriveLowering.Frontend), Compile(Portable2DFrontend.Instance));
    }

    private static int LayerBytes(MegaDriveImage image) => image.Storage.Single(slot => slot.Construct == "VDP").Bytes;

    // The most cycles the program works for between two waits for a vertical blank, in the steps after the scene shows.
    private static int WorstFrame(MegaDriveImage image, int steps)
    {
        int Mark(string kind) => image.Marks.Single(mark => mark.Kind == kind).Address;
        var (entry, end) = (Mark(BuildReportMark.FrameWaitEntry), Mark(BuildReportMark.FrameWaitEnd));
        var machine = new MegaDriveMachine(image.Rom, "ntsc");
        var vdp = machine.Core.Vdp;
        var work = new List<int>();
        for (long since = 0; work.Count < steps;)
        {
            machine.StepInstruction(out _);
            Assert.True(machine.Frames < 10 * steps, "The program does not reach its last step.");
            if ((vdp.Registers[1] & 64) == 0) { work.Clear(); since = 0; continue; }
            int at = (int)(machine.Core.MainCpu.PC & 0xFFFFFF);
            if (at == end) since = machine.Cycles;
            if (at == entry && since != 0) { work.Add((int)(machine.Cycles - since)); since = 0; }
        }
        return work.Max();
    }
}
