namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.Core;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>Per-scene sprite tile sets and per-scene sprite palettes on the Master System (<see cref="PerSceneSpritesTests"/>).</summary>
public sealed class MasterSystemPerSceneSpritesTests : PerSceneSpritesTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.MasterSystem;

    // A hero every scene shows takes all the sprite palette, or all but one entry. A scene's foe that needs more colors
    // shows each in the nearest color its scene has, the hero's included, and the other scene keeps its own.
    [Theory]
    [InlineData(15)]
    [InlineData(14)]
    public void A_scene_without_room_for_its_sprite_colors_shows_the_nearest_ones(int heroColors)
    {
        (byte, byte, byte)[] colors =
        [
            (255, 255, 255), (255, 0, 0), (0, 255, 0), (255, 255, 0), (255, 0, 255), (0, 255, 255), (170, 170, 170),
            (85, 85, 85), (170, 85, 0), (0, 85, 170), (85, 170, 85), (170, 0, 85), (255, 170, 170), (0, 0, 0), (0, 0, 255),
        ];
        TwoRooms(
            (x, y) => colors[(y * 16 + x) % heroColors],
            directory => WriteSpriteFrames(Path.Combine(directory, "foe_a.png"), frames: 1, seed: 100, new ThreeColors((255, 85, 0), (0, 0, 255), (255, 255, 255))),
            (build, run) =>
            {
                run.RunUntil("game.phase", 1);
                AssertSpriteColorsAt(run, 48, 48, new ThreeColors((255, 0, 0), (0, 0, 255), (255, 255, 255)));
                run.RunUntil("game.phase", 2);
                AssertSpriteColorsAt(run, 48, 48, new ThreeColors((255, 0, 0), (0, 0, 0), (255, 255, 255)));
                Assert.Contains("in scene 'RoomA'", Assert.Single(build.Warnings, warning => warning.Contains("'FoeA' shows #FF5500 as #FF0000.", StringComparison.Ordinal)), StringComparison.Ordinal);
                Assert.DoesNotContain(build.Warnings, warning => warning.Contains("RoomB", StringComparison.Ordinal));
            });
    }

    // Close tones that fit in the entries the hero leaves keep apart what those entries can: the hero's colors are not
    // room for them.
    [Fact]
    public void A_scene_keeps_its_close_tones_apart_in_the_entries_left()
    {
        (byte, byte, byte)[] hero =
        [
            (255, 255, 255), (255, 0, 0), (0, 255, 0), (255, 255, 0), (255, 0, 255), (0, 255, 255), (170, 170, 170), (85, 85, 85), (170, 85, 0), (0, 85, 170),
        ];
        (byte, byte, byte)[] foe = [(0x68, 0x01, 0x55), (0x59, 0x39, 0x8E), (0x70, 0x45, 0x6B), (0x5A, 0x19, 0x6A), (0x8D, 0x17, 0x4B), (0x33, 0x38, 0x99), (0x54, 0x00, 0x6D)];
        TwoRooms(
            (x, y) => hero[(y * 16 + x) % hero.Length],
            directory => TestPng.Write(Path.Combine(directory, "foe_a.png"), 16, 16, (x, y) => foe[(y * 16 + x) % foe.Length]),
            (build, run) =>
            {
                run.RunUntil("game.phase", 1);
                var cell = Assert.Single(run.ShownSprites, sprite => sprite.X == 48 && sprite.Y == 48);
                Assert.NotEqual(run.SpritePixelColor(cell, 0, 0), run.SpritePixelColor(cell, 2, 0));
                Assert.NotEqual(run.SpritePixelColor(cell, 3, 0), run.SpritePixelColor(cell, 2, 0));
                Assert.DoesNotContain(build.Warnings, warning => warning.Contains("RoomA", StringComparison.Ordinal));
            });
    }

    // The hero in both rooms, with a foe of its own in each.
    private void TwoRooms(Func<int, int, (byte R, byte G, byte B)?> hero, Action<string> writeFoeA, Action<TargetBuild, ProgramRun> check)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-sms-scene-colors-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            TestPng.Write(Path.Combine(directory, "tiles.png"), 8, 8, (_, _) => ((byte)0, (byte)85, (byte)0));
            TestPng.Write(Path.Combine(directory, "hero.png"), 16, 16, hero);
            writeFoeA(directory);
            WriteSpriteFrames(Path.Combine(directory, "foe_b.png"), frames: 1, seed: 200, new ThreeColors((255, 0, 0), (0, 0, 0), (255, 255, 255)));
            File.WriteAllText(Path.Combine(directory, "room_a.tmj"), SingleLayerMapJson("tiles.png", 1, 32, 24));
            File.WriteAllText(Path.Combine(directory, "room_b.tmj"), SingleLayerMapJson("tiles.png", 1, 32, 24));

            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset RoomA = Scene.Load("room_a.tmj");
                SceneAsset RoomB = Scene.Load("room_b.tmj");
                SpriteAsset HeroArt = Sprite.Asset("hero.png");
                SpriteAsset FoeA = Sprite.Asset("foe_a.png");
                SpriteAsset FoeB = Sprite.Asset("foe_b.png");

                struct TwoRooms : IGame
                {
                    u8 ticks;
                    u8 phase;

                    void Start() { Scene.Activate(RoomA); }
                    void Update()
                    {
                        ticks += 1;
                        if (phase == 0 && Scene.IsActive(RoomA) && ticks >= 8) { phase = 1; Scene.Activate(RoomB); ticks = 0; }
                        else if (phase == 1 && Scene.IsActive(RoomB) && ticks >= 8) { phase = 2; }
                    }
                    void Draw()
                    {
                        Sprite.Draw(HeroArt, 16, 16, 0);
                        if (Scene.IsActive(RoomA)) { Sprite.Draw(FoeA, 48, 48, 0); }
                        if (Scene.IsActive(RoomB)) { Sprite.Draw(FoeB, 48, 48, 0); }
                    }
                }

                void Main() { TwoRooms game; Game.Run(ref game); }
                """;

            var build = Target.Build(source, directory);
            var run = Target.Run(build);
            check(build, run);
            run.AssertVideoSafe();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Multi_scene_program_exceeding_512_total_sprite_tiles_compiles_statically_across_multiple_rom_banks(bool gameGear)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-sms-multibank-sprites-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            // 16 resident + 5 scenes x 120 unique scene tiles = 616 total sprite tiles (> 512 single-bank cap, #4567),
            // peak 136 <= 192: each scene gets its own ROM blob spanning multiple 16 KiB banks with 0 RS2010 and 0 RS3302.
            var heroColors = new ThreeColors((255, 255, 255), (170, 170, 170), (85, 85, 85));
            var f1Colors = new ThreeColors((255, 0, 0), (255, 170, 170), (170, 0, 0));
            var f5Colors = new ThreeColors((255, 0, 255), (0, 255, 255), (170, 0, 170));

            TestPng.Write(Path.Combine(directory, "tiles.png"), 8, 8, (_, _) => ((byte)0, (byte)85, (byte)0));
            WriteSpriteFrames(Path.Combine(directory, "hero.aseprite"), frames: 4, seed: 1, heroColors);
            WriteSpriteFrames(Path.Combine(directory, "f1.aseprite"), frames: 30, seed: 100, f1Colors);
            WriteSpriteFrames(Path.Combine(directory, "f2.aseprite"), frames: 30, seed: 300, new ThreeColors((0, 255, 0), (170, 255, 170), (0, 170, 0)));
            WriteSpriteFrames(Path.Combine(directory, "f3.aseprite"), frames: 30, seed: 500, new ThreeColors((0, 0, 255), (170, 170, 255), (0, 85, 170)));
            WriteSpriteFrames(Path.Combine(directory, "f4.aseprite"), frames: 30, seed: 700, new ThreeColors((255, 255, 0), (255, 170, 0), (170, 85, 0)));
            WriteSpriteFrames(Path.Combine(directory, "f5.aseprite"), frames: 30, seed: 900, f5Colors);
            for (var i = 1; i <= 5; i++)
            {
                File.WriteAllText(Path.Combine(directory, $"r{i}.tmj"), SingleLayerMapJson("tiles.png", 1, 32, 24, ($"F{i}", 48, 48)));
            }

            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset R1 = Scene.Load("r1.tmj");
                SceneAsset R2 = Scene.Load("r2.tmj");
                SceneAsset R3 = Scene.Load("r3.tmj");
                SceneAsset R4 = Scene.Load("r4.tmj");
                SceneAsset R5 = Scene.Load("r5.tmj");
                SpriteAsset HeroArt = Sprite.Asset("hero.aseprite");
                SpriteAsset F1Art = Sprite.Asset("f1.aseprite");
                SpriteAsset F2Art = Sprite.Asset("f2.aseprite");
                SpriteAsset F3Art = Sprite.Asset("f3.aseprite");
                SpriteAsset F4Art = Sprite.Asset("f4.aseprite");
                SpriteAsset F5Art = Sprite.Asset("f5.aseprite");

                struct F1 : IActor { i16 x; i16 y; bool live; u8 f; pure bool IsActive() => live; pure i16 X() => x; pure i16 Y() => y; void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; } void Draw(i16 sx, i16 sy) { Sprite.Draw(F1Art, sx, sy, f); } }
                struct F2 : IActor { i16 x; i16 y; bool live; u8 f; pure bool IsActive() => live; pure i16 X() => x; pure i16 Y() => y; void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; } void Draw(i16 sx, i16 sy) { Sprite.Draw(F2Art, sx, sy, f); } }
                struct F3 : IActor { i16 x; i16 y; bool live; u8 f; pure bool IsActive() => live; pure i16 X() => x; pure i16 Y() => y; void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; } void Draw(i16 sx, i16 sy) { Sprite.Draw(F3Art, sx, sy, f); } }
                struct F4 : IActor { i16 x; i16 y; bool live; u8 f; pure bool IsActive() => live; pure i16 X() => x; pure i16 Y() => y; void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; } void Draw(i16 sx, i16 sy) { Sprite.Draw(F4Art, sx, sy, f); } }
                struct F5 : IActor { i16 x; i16 y; bool live; u8 f; pure bool IsActive() => live; pure i16 X() => x; pure i16 Y() => y; void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; } void Draw(i16 sx, i16 sy) { Sprite.Draw(F5Art, sx, sy, f); } }
                union Foe(F1, F2, F3, F4, F5) : IActor;

                struct MultiBankGame : IGame
                {
                    ActorSlots<Foe, 1> foes;
                    u8 ticks;
                    u8 phase;
                    u8 hf;

                    void Start() { Scene.Activate(R1); }
                    void Update()
                    {
                        foes.SpawnLayer(R1, "foes", 0, 0);
                        foes.SpawnLayer(R2, "foes", 0, 0);
                        foes.SpawnLayer(R3, "foes", 0, 0);
                        foes.SpawnLayer(R4, "foes", 0, 0);
                        foes.SpawnLayer(R5, "foes", 0, 0);
                        ticks += 1;
                        if (phase == 0 && Scene.IsActive(R1) && ticks >= 4) { phase = 1; Scene.Activate(R5); ticks = 0; }
                        else if (phase == 1 && Scene.IsActive(R5) && ticks >= 4) { phase = 2; }
                    }
                    void Draw() { Sprite.Draw(HeroArt, 16, 16, hf); foes.Draw(0, 0); }
                }

                void Main() { MultiBankGame game; Game.Run(ref game); }
                """;

            var target = gameGear ? MasterSystemUnderTest.GameGear : MasterSystemUnderTest.MasterSystem;
            var build = target.Build(source, directory);
            Assert.DoesNotContain(build.Warnings, warning => warning.Contains("streams the sprite tiles", StringComparison.Ordinal));

            var run = target.Run(build);
            run.RunUntil("game.phase", 1);
            var r1Cell = Assert.Single(run.ShownSprites, cell => cell.X == 48 && cell.Y == 48);
            Assert.Equal(target.ExpectedSpriteColor(f1Colors.C1.R, f1Colors.C1.G, f1Colors.C1.B), run.SpritePixelColor(r1Cell, 0, 0));
            var r1Tile = run.SpritePatternBytes(r1Cell.Tile);
            var r1Cram = run.ShownSpritePalette.ToArray();

            run.RunUntil("game.phase", 2);
            var r5Cell = Assert.Single(run.ShownSprites, cell => cell.X == 48 && cell.Y == 48);
            Assert.Equal(target.ExpectedSpriteColor(f5Colors.C1.R, f5Colors.C1.G, f5Colors.C1.B), run.SpritePixelColor(r5Cell, 0, 0));
            var r5Tile = run.SpritePatternBytes(r5Cell.Tile);
            var r5Cram = run.ShownSpritePalette.ToArray();
            Assert.NotEqual(r1Tile, r5Tile);
            Assert.NotEqual(r1Cram, r5Cram);
            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Constant_frame_flipped_draw_mirrors_only_that_frame_and_renders_mirrored_pixels()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-sms-flipped-frame-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            // 3 asymmetric frames of 16x16 = 12 authored tiles; mirroring only frame 0 adds 4 tiles (= 16),
            // whereas mirroring all 3 frames would cost 24 tiles.
            var colors = new ThreeColors((255, 255, 255), (170, 170, 170), (85, 85, 85));
            WriteSpriteFrames(Path.Combine(directory, "sword.aseprite"), frames: 3, seed: 1, colors);
            const string source = """
                import RetroSharp.Portable2D;

                SpriteAsset Sword = Sprite.Asset("sword.aseprite");

                struct FlippedFrameGame : IGame
                {
                    u8 frame;
                    u8 ticks;
                    void Start() { frame = 1; }
                    void Update() { ticks += 1; frame = frame == 2 ? 1 : 2; }
                    void Draw()
                    {
                        Sprite.Draw(Sword, 16, 16, 0, true);
                        Sprite.Draw(Sword, 48, 16, frame);
                    }
                }

                void Main() { FlippedFrameGame game; Game.Run(ref game); }
                """;

            var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
                source,
                directory,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
                profile: MasterSystemProfile.MasterSystem);
            Assert.Equal(16, compiled.ExtensionSections.Sprites().ResidentTiles);

            // Verify mirrored frame 0 renders its horizontally mirrored pixels on screen:
            // authored top-left pixel (0,0)=C1 moves to top-right pixel (7,0) of the right-hand 8x8 cell at (24,16).
            var run = MasterSystemUnderTest.MasterSystem.Run(MasterSystemUnderTest.MasterSystem.Build(source, directory));
            run.RunUntil("game.ticks", 4);
            var rightTopCell = Assert.Single(run.ShownSprites, cell => cell.X == 24 && cell.Y == 16);
            Assert.Equal(Target.ExpectedSpriteColor(colors.C1.R, colors.C1.G, colors.C1.B), run.SpritePixelColor(rightTopCell, 7, 0));
            Assert.Equal(Target.ExpectedSpriteColor(colors.C2.R, colors.C2.G, colors.C2.B), run.SpritePixelColor(rightTopCell, 6, 0));
            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Runtime_frame_flipped_draw_mirrors_all_frames_and_renders_each_mirrored_frame()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-sms-runtime-flip-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            // 3 asymmetric frames of 16x16 = 12 authored tiles; a runtime-frame flipped draw must mirror all 3 frames (= 24 tiles).
            var colors = new ThreeColors((255, 255, 255), (170, 170, 170), (85, 85, 85));
            WriteSpriteFrames(Path.Combine(directory, "sword.aseprite"), frames: 3, seed: 1, colors);
            const string source = """
                import RetroSharp.Portable2D;

                SpriteAsset Sword = Sprite.Asset("sword.aseprite");

                struct RuntimeFlipGame : IGame
                {
                    u8 frame;
                    u8 ticks;
                    void Start() { frame = 2; }
                    void Update() { ticks += 1; }
                    void Draw()
                    {
                        Sprite.Draw(Sword, 16, 16, 0, true);
                        Sprite.Draw(Sword, 48, 16, frame, true);
                    }
                }

                void Main() { RuntimeFlipGame game; Game.Run(ref game); }
                """;

            var compiled = MasterSystemRomCompiler.CompileSourceWithReport(
                source,
                directory,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
                profile: MasterSystemProfile.MasterSystem);
            Assert.Equal(24, compiled.ExtensionSections.Sprites().ResidentTiles);

            var run = MasterSystemUnderTest.MasterSystem.Run(MasterSystemUnderTest.MasterSystem.Build(source, directory));
            run.RunUntil("game.ticks", 4);
            // Frame 2 drawn flipped at (48,16): right-hand 8x8 cell at (56,16) shows mirrored C1 at (7,0).
            var rightTopCell = Assert.Single(run.ShownSprites, cell => cell.X == 56 && cell.Y == 16);
            Assert.Equal(Target.ExpectedSpriteColor(colors.C1.R, colors.C1.G, colors.C1.B), run.SpritePixelColor(rightTopCell, 7, 0));
            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Per_scene_sprite_palettes_update_under_screen_effects()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-sms-screen-effect-pal-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var heroColors = new ThreeColors((255, 255, 255), (170, 170, 170), (85, 85, 85));
            var redColors = new ThreeColors((255, 0, 0), (255, 170, 170), (170, 0, 0));
            var blueColors = new ThreeColors((0, 0, 255), (170, 170, 255), (0, 85, 170));

            TestPng.Write(Path.Combine(directory, "tiles.png"), 8, 8, (_, _) => ((byte)0, (byte)85, (byte)0));
            WriteSpriteFrames(Path.Combine(directory, "hero.png"), frames: 1, seed: 1, heroColors);
            WriteSpriteFrames(Path.Combine(directory, "red.png"), frames: 1, seed: 10, redColors);
            WriteSpriteFrames(Path.Combine(directory, "blue.png"), frames: 1, seed: 20, blueColors);
            File.WriteAllText(Path.Combine(directory, "room_a.tmj"), SingleLayerMapJson("tiles.png", 1, 32, 24));
            File.WriteAllText(Path.Combine(directory, "room_b.tmj"), SingleLayerMapJson("tiles.png", 1, 32, 24));

            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset RoomA = Scene.Load("room_a.tmj");
                SceneAsset RoomB = Scene.Load("room_b.tmj");
                SpriteAsset HeroArt = Sprite.Asset("hero.png");
                SpriteAsset RedArt = Sprite.Asset("red.png");
                SpriteAsset BlueArt = Sprite.Asset("blue.png");

                struct EffectGame : IGame
                {
                    u8 ticks;
                    u8 phase;

                    void Start()
                    {
                        Screen.Play(Effect.FadeIn, 4);
                        Scene.Activate(RoomA);
                    }
                    void Update()
                    {
                        ticks += 1;
                        if (phase == 0 && Scene.IsActive(RoomA) && ticks >= 12) { phase = 1; Scene.Activate(RoomB); ticks = 0; }
                        else if (phase == 1 && Scene.IsActive(RoomB) && ticks >= 8) { phase = 2; }
                    }
                    void Draw()
                    {
                        Sprite.Draw(HeroArt, 16, 16, 0);
                        if (Scene.IsActive(RoomA)) { Sprite.Draw(RedArt, 48, 48, 0); }
                        if (Scene.IsActive(RoomB)) { Sprite.Draw(BlueArt, 48, 48, 0); }
                    }
                }

                void Main() { EffectGame game; Game.Run(ref game); }
                """;

            var run = MasterSystemUnderTest.MasterSystem.Run(MasterSystemUnderTest.MasterSystem.Build(source, directory));
            run.RunUntil("game.phase", 1);
            AssertSpriteColorsAt(run, 48, 48, redColors);
            var roomAPalette = run.ShownSpritePalette.ToArray();
            run.RunUntil("game.phase", 2);
            AssertSpriteColorsAt(run, 48, 48, blueColors);
            Assert.NotEqual(roomAPalette, run.ShownSpritePalette.ToArray());
            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Multi_scene_program_with_busiest_scene_over_192_tiles_pages_hero_keeping_scene_sets_and_overflow_hint()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-sms-paged-scene-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var heroColors = new ThreeColors((255, 255, 255), (170, 170, 170), (85, 85, 85));
            var foeColors = new ThreeColors((255, 0, 0), (255, 170, 170), (170, 0, 0));

            TestPng.Write(Path.Combine(directory, "tiles.png"), 8, 8, (_, _) => ((byte)0, (byte)85, (byte)0));
            WriteSpriteFrames(Path.Combine(directory, "hero.aseprite"), frames: 30, seed: 1, heroColors);  // 120 tiles -> promoted to paged (8-tile buffer)
            WriteSpriteFrames(Path.Combine(directory, "foe_a.aseprite"), frames: 20, seed: 200, foeColors); // 80 tiles -> RoomA static scene set
            WriteSpriteFrames(Path.Combine(directory, "foe_b.aseprite"), frames: 4, seed: 400, foeColors);  // 16 tiles -> RoomB static scene set
            File.WriteAllText(Path.Combine(directory, "room_a.tmj"), SingleLayerMapJson("tiles.png", 1, 32, 24));
            File.WriteAllText(Path.Combine(directory, "room_b.tmj"), SingleLayerMapJson("tiles.png", 1, 32, 24));

            const string pagedSource = """
                import RetroSharp.Portable2D;

                SceneAsset RoomA = Scene.Load("room_a.tmj");
                SceneAsset RoomB = Scene.Load("room_b.tmj");
                SpriteAsset HeroArt = Sprite.Asset("hero.aseprite");
                SpriteAsset FoeAArt = Sprite.Asset("foe_a.aseprite");
                SpriteAsset FoeBArt = Sprite.Asset("foe_b.aseprite");

                struct PagedSceneGame : IGame
                {
                    u8 ticks;
                    u8 phase;
                    u8 f;
                    void Start() { Scene.Activate(RoomA); }
                    void Update()
                    {
                        ticks += 1;
                        if (phase == 0 && Scene.IsActive(RoomA) && ticks >= 4) { phase = 1; Scene.Activate(RoomB); ticks = 0; }
                        else if (phase == 1 && Scene.IsActive(RoomB) && ticks >= 4) { phase = 2; }
                    }
                    void Draw()
                    {
                        Sprite.Draw(HeroArt, 16, 16, f);
                        if (Scene.IsActive(RoomA)) { Sprite.Draw(FoeAArt, 48, 48, f); }
                        if (Scene.IsActive(RoomB)) { Sprite.Draw(FoeBArt, 48, 48, f); }
                    }
                }

                void Main() { PagedSceneGame game; Game.Run(ref game); }
                """;

            var build = MasterSystemUnderTest.MasterSystem.Build(pagedSource, directory);
            Assert.Empty(build.Warnings);
            var run = MasterSystemUnderTest.MasterSystem.Run(build);
            run.RunUntil("game.phase", 1);
            AssertSpriteColorsAt(run, 16, 16, heroColors);
            AssertSpriteColorsAt(run, 48, 48, foeColors);
            run.RunUntil("game.phase", 2);
            AssertSpriteColorsAt(run, 16, 16, heroColors);
            AssertSpriteColorsAt(run, 48, 48, foeColors);
            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();

            // When an unpageable resident asset overflows 192 tiles (drawn in an uncounted loop), the #4569
            // multi-scene residency hint and the unbounded-loop paging refusal hint are both preserved.
            WriteSpriteFrames(Path.Combine(directory, "huge.aseprite"), frames: 50, seed: 600, heroColors); // 200 resident tiles > 192
            var overflowSource = pagedSource
                .Replace("\"hero.aseprite\"", "\"huge.aseprite\"", StringComparison.Ordinal)
                .Replace("Sprite.Draw(HeroArt, 16, 16, f);", "u8 n = 0; while (n < 1) { Sprite.Draw(HeroArt, 16, 16, f); n += 1; }", StringComparison.Ordinal);
            var ex = Assert.Throws<CompilerDiagnosticException>(() => MasterSystemUnderTest.MasterSystem.Build(overflowSource, directory));
            Assert.Contains("if (Scene.IsActive(...))", ex.Message, StringComparison.Ordinal);
            Assert.Contains("Cannot page 'HeroArt'", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}

/// <summary>Per-scene sprite tile sets and per-scene sprite palettes on the Game Gear (<see cref="PerSceneSpritesTests"/>).</summary>
public sealed class GameGearPerSceneSpritesTests : PerSceneSpritesTests
{
    internal override ITargetUnderTest Target => MasterSystemUnderTest.GameGear;
}
