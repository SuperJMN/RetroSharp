namespace RetroSharp.NES.Tests;

using RetroSharp.AI.Host;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.AI;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// What the NES build publishes about the screen (#4537) across programs that <c>samples/emberwick-ai</c> does not
/// cover (<see cref="NesEmberwickAIFrameViewTests"/>): non-scrolling origin, centred narrow/short single scene,
/// multi-scene varying horizontal image starts, unpacked byte/word scrolling cameras with bottom overscan inset,
/// whole-screen <c>Scene.Cover()</c>, and band <c>Scene.Cover(rows)</c> with both <c>hud: false</c> and <c>hud: true</c>.
/// </summary>
public sealed class NesScreenPublicationTests
{
    private const int OverscanLines = 8;

    private static ITargetUnderTest Target => NesUnderTest.Instance;

    // No camera and no page: constant origin + NTSC overscan, no pageBand, and both 256x240 and 256x224 frames place.
    [Fact]
    public async Task A_program_with_no_camera_and_no_page_publishes_the_origin_and_places_both_240_and_224_frames()
    {
        var build = Build(MinimalProgram(string.Empty));
        var manifest = AIBuiltGame.Manifest(build);
        var run = Target.Run(build);
        run.RunFrames(40);

        var full = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run)));
        var cropped = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run, cropOverscan: true)));

        Assert.Equal(["x=0", "y=0", "overscanTop=8", "overscanBottom=8"], FieldSpecs(manifest.Screen!.Camera));
        Assert.Null(manifest.Screen.PageBand);
        Assert.Equal((256, 240, 0, 0), (full.View!.Width, full.View.Height, full.View.WorldX, full.View.WorldY));
        Assert.Equal((256, 224, 0, OverscanLines), (cropped.View!.Width, cropped.View.Height, cropped.View.WorldX, cropped.View.WorldY));
    }

    // A whole-screen cover only: pageBand has shown (no row), full frame before cover, and no view while covered.
    [Fact]
    public async Task A_program_that_covers_its_whole_screen_publishes_no_row_and_gives_no_view_while_covered()
    {
        var build = Build(MinimalProgram("if (frames == 40) { Scene.Cover(); }"));
        var manifest = AIBuiltGame.Manifest(build);
        var run = Target.Run(build);
        run.RunFrames(20);
        var before240 = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run)));
        var before224 = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run, cropOverscan: true)));
        run.RunFrames(80);
        var covered240 = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run)));
        var covered224 = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run, cropOverscan: true)));

        Assert.Equal(["shown"], manifest.Screen!.PageBand!.Fields.Select(field => field.Name));
        Assert.Equal(240, before240.View!.Height);
        Assert.Equal(224, before224.View!.Height);
        Assert.Null(covered240.View);
        Assert.Null(covered224.View);
        Assert.Equal("The game's page covers the whole screen, so the console's frame shows nothing of the scene.", covered240.Reason);
        Assert.Equal("The game's page covers the whole screen, so the console's frame shows nothing of the scene.", covered224.Reason);
    }

    // A band cover over a program with a 2-row HUD, both hud: false and hud: true: pageBand publishes shown and row,
    // and both 256x240 and 256x224 frames crop cleanly above the band when pageBand: false and keep the whole frame when pageBand: true.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_band_cover_publishes_shown_and_row_for_both_hud_modes_and_crops_240_and_224_frames(bool coversHud)
    {
        var hudArg = coversHud ? "true" : "false";
        var source = $$"""
            import RetroSharp.Portable2D;
            import RetroSharp.AI;

            FontAsset Ui = Font.Asset("assets/fonts/font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>abcdefghijklmnopqrstuvwxyz");

            struct GameContext
            {
                u8 frames;
            }

            static class Probe
            {
                static GameContext ctx;
            }

            void Main()
            {
                Video.Init();
                Video.Present();
                AI.Expose("ctx", Probe.ctx);
                u8 frames = 0;

                while (true)
                {
                    Hud.Print(Ui, 0, 0, "HP");
                    Hud.Print(Ui, 0, 1, "OK");
                    AI.Poll(ref Probe.ctx, busy: false);
                    if (frames < 200) { frames = (u8)(frames + 1); }
                    if (frames == 30) { Scene.Cover(rows: 4, hud: {{hudArg}}); }
                    Video.WaitVBlank();
                }
            }
            """;
        var build = Build(source, baseDirectory: TestRepository.Directory("samples/emberwick-ai"));
        var manifest = AIBuiltGame.Manifest(build);
        var run = Target.Run(build);
        run.RunFrames(15);
        var before = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run, cropOverscan: true)));
        run.RunFrames(90);
        var cropped = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run, cropOverscan: true)), pageBand: false);
        var croppedWhole = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run, cropOverscan: true)), pageBand: true);
        var full = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run)), pageBand: false);

        // Playfield is 30 - 1 (overscan) - 2 (HUD) = 27 rows, so rows: 4 covers from row 23 (scanline 184).
        Assert.Equal(["shown", "row"], manifest.Screen!.PageBand!.Fields.Select(field => field.Name));
        Assert.Equal(224, before.View!.Height);
        Assert.Equal((184, 0), (full.View!.Height, full.View.WorldY));
        Assert.Equal((176, OverscanLines), (cropped.View!.Height, cropped.View.WorldY));
        Assert.Equal((224, OverscanLines), (croppedWhole.View!.Height, croppedWhole.View.WorldY));
    }

    // A single smaller scene without a camera: the nametable image holds the centred start (ImageStartsLeft and
    // ImageStartRow < 0), published as negative constant x and y.
    [Fact]
    public async Task A_single_smaller_scene_without_a_camera_publishes_its_centred_image_start_as_constants()
    {
        var source = """
            import RetroSharp.Portable2D;
            import RetroSharp.AI;

            struct GameContext
            {
                u8 frames;
            }

            static class Probe
            {
                static GameContext ctx;
            }

            void Main()
            {
                Video.Init();
                Scene.Load("assets/maps/house.tmj");
                Video.Present();
                AI.Expose("ctx", Probe.ctx);

                while (true)
                {
                    AI.Poll(ref Probe.ctx, busy: false);
                    Video.WaitVBlank();
                }
            }
            """;
        var build = Build(source, baseDirectory: TestRepository.Directory("samples/emberwick-ai"));
        var manifest = AIBuiltGame.Manifest(build);
        var run = Target.Run(build);
        run.RunFrames(40);

        var full = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run)));
        var cropped = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run, cropOverscan: true)));

        // house.tmj is 20x16 tiles (8x8): centred horizontally in 32 cols -> startColumn = -6 (-48 px);
        // centred vertically in 30 rows -> startRow = -6 (-48 px) with 2-cell attribute alignment.
        Assert.Equal(["x=-48", "y=-48", "overscanTop=8", "overscanBottom=8"], FieldSpecs(manifest.Screen!.Camera));
        Assert.Equal((-48, -48), (full.View!.WorldX, full.View.WorldY));
        Assert.Equal((-48, -48 + OverscanLines), (cropped.View!.WorldX, cropped.View.WorldY));
    }

    // An unpacked horizontal-only follow camera over a 40x30 scene with no HUD: keeps X in a byte (u8 at Camera.X)
    // and applies the 8-pixel bottom overscan inset to Y (y=8).
    [Fact]
    public async Task An_unpacked_byte_horizontal_camera_with_bottom_overscan_inset_publishes_x_and_inset_y()
    {
        var source = """
            import RetroSharp.Portable2D;
            import RetroSharp.AI;

            SceneAsset Level = Scene.Load("assets/maps/level.tmj");
            enum TileKind { None, Vine, Spring, Spikes }

            struct Hero : ICameraTarget
            {
                i16 x;
                i16 y;
                pure i16 X() => x;
                pure i16 Y() => y;
                pure i16 Width() => 16;
                pure i16 Height() => 16;
            }

            struct FollowGame : IGame
            {
                Hero hero;
                void Start()
                {
                    hero.x = 160;
                    hero.y = 120;
                    Camera.Follow(hero);
                }

                void Update() { AI.Poll(ref hero, busy: false); }
                void Draw() { }
            }

            static class Probe
            {
                static FollowGame game;
            }

            void Main()
            {
                AI.Expose("hero", Probe.game.hero);
                Game.Run(ref Probe.game);
            }
            """;
        var build = Build(source, baseDirectory: TestRepository.Directory("samples/tile-pieces"));
        var manifest = AIBuiltGame.Manifest(build);
        var run = Target.Run(build);
        run.RunFrames(60);

        var full = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run)));
        var cropped = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run, cropOverscan: true)));

        Assert.Equal(["x", "y=8", "overscanTop=8", "overscanBottom=8"], FieldSpecs(manifest.Screen!.Camera));
        // Hero centre is 160 + 8 = 168; centred in 256px screen -> camera X = 168 - 128 = 40.
        Assert.Equal((40, 8), (full.View!.WorldX, full.View.WorldY));
        Assert.Equal((40, 16), (cropped.View!.WorldX, cropped.View.WorldY));
    }

    // An unpacked vertical-only camera over a 32x60 scene (top = 0, max Y = (60 - 29) * 8 = 248 <= 255):
    // keeps Y in a single u8 zero-page byte (Camera.Y).
    [Fact]
    public async Task An_unpacked_byte_vertical_camera_publishes_y_as_u8()
    {
        var sixtyOnes = string.Join(", ", Enumerable.Repeat("1", 60));
        var source = $$"""
            import RetroSharp.Portable2D;
            import RetroSharp.AI;

            struct GameContext
            {
                i16 camY;
            }

            static class Probe
            {
                static GameContext ctx;
            }

            void Main()
            {
                Video.Init();
                Scene.Column(0, {{sixtyOnes}});
                Scene.Map(32, 0, 60);
                Camera.Init(32, 0, 60);
                Video.Present();
                AI.Expose("ctx", Probe.ctx);
                Probe.ctx.camY = 96;

                while (true)
                {
                    AI.Poll(ref Probe.ctx, busy: false);
                    Camera.SetY(Probe.ctx.camY);
                    Camera.Apply();
                    Video.WaitVBlank();
                }
            }
            """;
        var build = Build(source);
        var manifest = AIBuiltGame.Manifest(build);
        var run = Target.Run(build);
        run.RunFrames(120);

        var full = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run)));

        Assert.Equal(["x=0", "y", "overscanTop=8", "overscanBottom=8"], FieldSpecs(manifest.Screen!.Camera));
        Assert.Equal((0, 96), (full.View!.WorldX, full.View.WorldY));
    }

    // A vertical-only camera over a 30-row scene without a HUD: Y lives in RAM and InsetRows == 1 emits offsetY=8.
    [Fact]
    public async Task A_vertical_camera_with_bottom_overscan_inset_publishes_offsetY()
    {
        var thirtyOnes = string.Join(", ", Enumerable.Repeat("1", 30));
        var source = $$"""
            import RetroSharp.Portable2D;
            import RetroSharp.AI;

            struct GameContext
            {
                i16 camY;
            }

            static class Probe
            {
                static GameContext ctx;
            }

            void Main()
            {
                Video.Init();
                Scene.Column(0, {{thirtyOnes}});
                Scene.Map(32, 0, 30);
                Camera.Init(32, 0, 30);
                Video.Present();
                AI.Expose("ctx", Probe.ctx);
                Probe.ctx.camY = -16;

                while (true)
                {
                    AI.Poll(ref Probe.ctx, busy: false);
                    Camera.SetY(Probe.ctx.camY);
                    Camera.Apply();
                    Video.WaitVBlank();
                }
            }
            """;
        var build = Build(source);
        var manifest = AIBuiltGame.Manifest(build);
        var run = Target.Run(build);
        run.RunFrames(60);

        var full = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run)));
        var cropped = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run, cropOverscan: true)));

        Assert.Equal(["x=0", "y", "yHigh", "offsetY=8", "overscanTop=8", "overscanBottom=8"], FieldSpecs(manifest.Screen!.Camera));
        Assert.Equal((0, -16 + 8), (full.View!.WorldX, full.View.WorldY));
        Assert.Equal((0, -16 + 8 + OverscanLines), (cropped.View!.WorldX, cropped.View.WorldY));
    }

    // An unpacked scrolling camera whose X exceeds one byte (free camera over a 64-col scene, plus vertical repeat):
    // publishes non-contiguous x + xHigh and y + yHigh so values past 255 and negative values decode accurately.
    [Fact]
    public async Task An_unpacked_16_bit_camera_publishes_split_high_bytes_and_decodes_positions_past_255()
    {
        var thirtyOnes = string.Join(", ", Enumerable.Repeat("1", 30));
        var source = $$"""
            import RetroSharp.Portable2D;
            import RetroSharp.AI;

            struct GameContext
            {
                i16 target;
            }

            static class Probe
            {
                static GameContext ctx;
            }

            void Main()
            {
                Video.Init();
                Scene.Column(0, {{thirtyOnes}});
                Scene.Map(64, 0, 30);
                Scene.RepeatHorizontally();
                Scene.RepeatVertically();
                Camera.Init(64, 0, 30);
                Video.Present();
                AI.Expose("ctx", Probe.ctx);
                Probe.ctx.target = 280;

                while (true)
                {
                    AI.Poll(ref Probe.ctx, busy: false);
                    Camera.SetPosition(Probe.ctx.target, Probe.ctx.target);
                    Camera.Apply();
                    Video.WaitVBlank();
                }
            }
            """;
        var build = Build(source);
        var manifest = AIBuiltGame.Manifest(build);
        var run = Target.Run(build);
        run.RunFrames(360);

        var full = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run)));

        Assert.Equal(["x", "xHigh", "y", "yHigh", "overscanTop=8", "overscanBottom=8"], FieldSpecs(manifest.Screen!.Camera));
        Assert.Equal((280, 280), (full.View!.WorldX, full.View.WorldY));
    }

    // Multi-scene program with varying narrow widths and a vertical-only camera (ImageStartsLeft + StartVaries):
    // publishes startColumn in RAM and tracks each active scene's horizontal centering.
    [Fact]
    public async Task Multiple_scenes_with_varying_narrow_widths_and_vertical_only_camera_publish_startColumn_for_the_active_scene()
    {
        var source = """
            import RetroSharp.Portable2D;
            import RetroSharp.AI;

            SceneAsset Beach = Scene.Load("assets/maps/beach.tmj");
            SceneAsset House = Scene.Load("assets/maps/house.tmj");

            struct GameContext
            {
                i16 camY;
                u8 switched;
            }

            static class Probe
            {
                static GameContext ctx;
            }

            void Main()
            {
                Video.Init();
                Camera.Init(40, 0, 16);
                Video.Present();
                AI.Expose("ctx", Probe.ctx);
                Scene.BeginActivate(Beach);
                u8 frames = 0;

                while (true)
                {
                    Scene.AdvanceActivation();
                    AI.Poll(ref Probe.ctx, busy: false);
                    Camera.SetY(Probe.ctx.camY);
                    Camera.Apply();
                    if (frames < 220) { frames = (u8)(frames + 1); }
                    if (frames == 160)
                    {
                        Scene.BeginActivate(House);
                        Probe.ctx.switched = 1;
                    }

                    Video.WaitVBlank();
                }
            }
            """;
        var build = Build(source, baseDirectory: TestRepository.Directory("samples/emberwick-ai"));
        var manifest = AIBuiltGame.Manifest(build);
        var run = Target.Run(build);
        run.RunFrames(150);
        var onBeach = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run)));
        run.RunFrames(400);
        var inHouse = await AIScreen.LookAsync(new AIGameSession(manifest, Console(run)));

        Assert.Contains("startColumn", manifest.Screen!.Camera.Fields.Select(f => f.Name));
        Assert.Equal(0, onBeach.View!.WorldX);
        Assert.Equal(-48, inHouse.View!.WorldX);
    }

    private static IEnumerable<string> FieldSpecs(AIStorageNode node) =>
        node.Fields.Select(field => field.Storage.Value is { } constant ? $"{field.Name}={constant}" : field.Name);

    private static HeadlessEmulatorTransport Console(ProgramRun run, bool cropOverscan = false) =>
        new(run.ByteAt, run.SetByteAt, readFrame: () =>
        {
            var full = EmberwickAIHeadlessGame.Frame(Target, run);
            return cropOverscan
                ? new AIFrame(full.Width, full.Height - (OverscanLines * 2), [.. full.Pixels.Skip(full.Width * OverscanLines).Take(full.Width * (full.Height - (OverscanLines * 2)))])
                : full;
        });

    private static TargetBuild Build(string source, string? baseDirectory = null)
    {
        var libraries = SdkLibraryRegistry.FromDirectories(
        [
            TestRepository.Directory("sdk/RetroSharp.Portable2D"),
            TestRepository.Directory("sdk/RetroSharp.AI"),
        ]);
        var plugins = Portable2DTestLibrary.WithPortable2D(new SdkPluginRegistry([AIPlugin.Create()]));
        return Target.Build(source, baseDirectory: baseDirectory, libraries: libraries, plugins: plugins);
    }

    private static string MinimalProgram(string step) => $$"""
        import RetroSharp.Portable2D;
        import RetroSharp.AI;

        struct GameContext
        {
            u8 frames;
        }

        static class Probe
        {
            static GameContext ctx;
        }

        void Main()
        {
            Video.Init();
            Video.Present();
            AI.Expose("ctx", Probe.ctx);
            u8 frames = 0;

            while (true)
            {
                AI.Poll(ref Probe.ctx, busy: false);
                if (frames < 200) { frames = (u8)(frames + 1); }
                {{step}}
                Video.WaitVBlank();
            }
        }
        """;
}
