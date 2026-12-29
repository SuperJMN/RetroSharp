namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.Core;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>Per-scene sprite tile sets and per-scene sprite palettes on the Game Boy (<see cref="PerSceneSpritesTests"/>).</summary>
public sealed class GameBoyPerSceneSpritesTests : PerSceneSpritesTests
{
    internal override ITargetUnderTest Target => GameBoyUnderTest.Instance;

    [Fact]
    public void Split_vram_background_headroom_tracks_peak_scene_sprite_tiles_not_whole_program_sum()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-gb-split-headroom-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            // 200 distinct 8x8 background tiles in a 20x18 map: only fits split VRAM when Skip <= 55 (<= 183 peak sprite tiles).
            // Sprite assets: 32 resident + 72 per scene across 3 scenes = 248 total (> 128; whole-program Skip = 120 -> only 135 BG tiles,
            // which would fail to compile 200 BG tiles), while peak concurrent = 32 + 72 = 104 (<= 128 -> Skip = 0 -> full 255 BG tiles).
            var heroColors = new ThreeColors((255, 255, 255), (170, 170, 170), (85, 85, 85));
            var foeAColors = new ThreeColors((255, 255, 170), (255, 170, 85), (170, 0, 0));
            var foeBColors = new ThreeColors((85, 170, 85), (0, 85, 0), (0, 0, 0));
            var foeCColors = new ThreeColors((255, 255, 85), (255, 170, 0), (170, 0, 170));

            WriteDistinctBackgroundTileset(Path.Combine(directory, "bg.png"), tileCount: 200);
            WriteSpriteStrip(Path.Combine(directory, "hero.png"), frames: 8, seed: 1, heroColors);    // 32 tiles
            WriteSpriteStrip(Path.Combine(directory, "foe_a.png"), frames: 18, seed: 100, foeAColors); // 72 tiles
            WriteSpriteStrip(Path.Combine(directory, "foe_b.png"), frames: 18, seed: 200, foeBColors); // 72 tiles
            WriteSpriteStrip(Path.Combine(directory, "foe_c.png"), frames: 18, seed: 300, foeCColors); // 72 tiles
            File.WriteAllText(Path.Combine(directory, "room_a.tmj"), SingleLayerMapJson("bg.png", 200, 20, 18, ("FoeA", 48, 48)));
            File.WriteAllText(Path.Combine(directory, "room_b.tmj"), SingleLayerMapJson("bg.png", 200, 20, 18, ("FoeB", 48, 48)));
            File.WriteAllText(Path.Combine(directory, "room_c.tmj"), SingleLayerMapJson("bg.png", 200, 20, 18, ("FoeC", 48, 48)));

            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset RoomA = Scene.Load("room_a.tmj");
                SceneAsset RoomB = Scene.Load("room_b.tmj");
                SceneAsset RoomC = Scene.Load("room_c.tmj");
                SpriteAsset HeroArt = Sprite.Asset("hero.png", 16, 16);
                SpriteAsset FoeAArt = Sprite.Asset("foe_a.png", 16, 16);
                SpriteAsset FoeBArt = Sprite.Asset("foe_b.png", 16, 16);
                SpriteAsset FoeCArt = Sprite.Asset("foe_c.png", 16, 16);

                struct FoeA : IActor { i16 x; i16 y; bool live; u8 f; pure bool IsActive() => live; pure i16 X() => x; pure i16 Y() => y; void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; } void Draw(i16 sx, i16 sy) { Sprite.Draw(FoeAArt, sx, sy, f, paletteSlot: 1); } }
                struct FoeB : IActor { i16 x; i16 y; bool live; u8 f; pure bool IsActive() => live; pure i16 X() => x; pure i16 Y() => y; void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; } void Draw(i16 sx, i16 sy) { Sprite.Draw(FoeBArt, sx, sy, f, paletteSlot: 1); } }
                struct FoeC : IActor { i16 x; i16 y; bool live; u8 f; pure bool IsActive() => live; pure i16 X() => x; pure i16 Y() => y; void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; } void Draw(i16 sx, i16 sy) { Sprite.Draw(FoeCArt, sx, sy, f, paletteSlot: 1); } }
                union Foe(FoeA, FoeB, FoeC) : IActor;

                struct HeadroomGame : IGame
                {
                    ActorSlots<Foe, 1> foes;
                    u8 ticks;
                    u8 phase;
                    u8 hf;

                    void Start() { Scene.Activate(RoomA); }
                    void Update()
                    {
                        foes.SpawnLayer(RoomA, "foes", 0, 0);
                        foes.SpawnLayer(RoomB, "foes", 0, 0);
                        foes.SpawnLayer(RoomC, "foes", 0, 0);
                        ticks += 1;
                        if (phase == 0 && Scene.IsActive(RoomA) && ticks >= 4) { phase = 1; Scene.Activate(RoomB); ticks = 0; }
                        else if (phase == 1 && Scene.IsActive(RoomB) && ticks >= 4) { phase = 2; }
                    }
                    void Draw() { Sprite.Draw(HeroArt, 16, 16, hf, paletteSlot: 0); foes.Draw(0, 0); }
                }

                void Main() { HeadroomGame game; Game.Run(ref game); }
                """;

            // Verify setup: peak sprite tiles = 104 (<= 128 -> BackgroundTiles.Skip == 0) while total stored = 248 (> 128).
            var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(source, directory, null, null, null);
            Assert.Equal(104, Portable2DGameBoySpritePatterns.Of(program.ObjectPatterns).TilePlan.PeakTileCount);
            Assert.Equal(248, Portable2DGameBoySpritePatterns.Of(program.ObjectPatterns).TilePlan.TotalStoredTiles);
            Assert.Equal(0, program.BackgroundTiles.Skip);

            var run = GameBoyUnderTest.Instance.Run(GameBoyUnderTest.Instance.Build(source, directory));
            run.RunUntil("game.phase", 1);
            var aTile = AssertSpriteColorsAt(run, 48, 48, foeAColors);
            run.RunUntil("game.phase", 2);
            var bTile = AssertSpriteColorsAt(run, 48, 48, foeBColors);
            Assert.NotEqual(aTile, bTile);
            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Per_scene_object_palettes_update_under_screen_effects()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-gb-screen-effect-obp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var brightColors = new ThreeColors((255, 255, 255), (170, 170, 170), (85, 85, 85));
            var darkColors = new ThreeColors((170, 170, 170), (85, 85, 85), (0, 0, 0));

            TestPng.Write(Path.Combine(directory, "bg.png"), 8, 8, (_, _) => ((byte)240, (byte)240, (byte)240));
            WriteSpriteStrip(Path.Combine(directory, "hero.png"), frames: 1, seed: 1, brightColors);
            WriteSpriteStrip(Path.Combine(directory, "bright.png"), frames: 1, seed: 10, brightColors);
            WriteSpriteStrip(Path.Combine(directory, "dark.png"), frames: 1, seed: 20, darkColors);
            File.WriteAllText(Path.Combine(directory, "room_a.tmj"), SingleLayerMapJson("bg.png", 1, 20, 18));
            File.WriteAllText(Path.Combine(directory, "room_b.tmj"), SingleLayerMapJson("bg.png", 1, 20, 18));

            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset RoomA = Scene.Load("room_a.tmj");
                SceneAsset RoomB = Scene.Load("room_b.tmj");
                SpriteAsset HeroArt = Sprite.Asset("hero.png", 16, 16);
                SpriteAsset BrightArt = Sprite.Asset("bright.png", 16, 16);
                SpriteAsset DarkArt = Sprite.Asset("dark.png", 16, 16);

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
                        if (phase == 0 && Scene.IsActive(RoomA) && ticks >= 12)
                        {
                            phase = 1;
                            Scene.Activate(RoomB);
                            ticks = 0;
                        }
                        else if (phase == 1 && Scene.IsActive(RoomB) && ticks >= 8)
                        {
                            phase = 2;
                        }
                    }
                    void Draw()
                    {
                        Sprite.Draw(HeroArt, 16, 16, 0, paletteSlot: 0);
                        if (Scene.IsActive(RoomA)) { Sprite.Draw(BrightArt, 48, 48, 0, paletteSlot: 1); }
                        if (Scene.IsActive(RoomB)) { Sprite.Draw(DarkArt, 48, 48, 0, paletteSlot: 1); }
                    }
                }

                void Main() { EffectGame game; Game.Run(ref game); }
                """;

            var run = GameBoyUnderTest.Instance.Run(GameBoyUnderTest.Instance.Build(source, directory));
            run.RunUntil("game.phase", 1);
            var roomAObp1 = run.ShownColors[2];
            AssertSpriteColorsAt(run, 48, 48, brightColors);
            run.RunUntil("game.phase", 2);
            var roomBObp1 = run.ShownColors[2];
            AssertSpriteColorsAt(run, 48, 48, darkColors);
            Assert.NotEqual(roomAObp1, roomBObp1);
            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    // Each scene plans its own object palettes, so one that never shows the sheet of four grays (#371) neither denies it
    // its fourth nor changes for it.
    [Fact]
    public void A_sheet_of_four_grays_shows_them_whatever_another_scene_shows()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-gb-four-grays-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var darkColors = new ThreeColors((170, 170, 170), (85, 85, 85), (0, 0, 0));
            TestPng.Write(Path.Combine(directory, "bg.png"), 8, 8, (_, _) => ((byte)240, (byte)240, (byte)240));
            TestPng.Write(Path.Combine(directory, "hero.png"), 8, 16, (x, _) =>
                ((byte)(255 - (85 * (x % 4))), (byte)(255 - (85 * (x % 4))), (byte)(255 - (85 * (x % 4)))));
            WriteSpriteStrip(Path.Combine(directory, "dark.png"), frames: 1, seed: 20, darkColors);
            File.WriteAllText(Path.Combine(directory, "room_a.tmj"), SingleLayerMapJson("bg.png", 1, 20, 18));
            File.WriteAllText(Path.Combine(directory, "room_b.tmj"), SingleLayerMapJson("bg.png", 1, 20, 18));

            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset RoomA = Scene.Load("room_a.tmj");
                SceneAsset RoomB = Scene.Load("room_b.tmj");
                SpriteAsset HeroArt = Sprite.Asset("hero.png", 8, 16);
                SpriteAsset DarkArt = Sprite.Asset("dark.png", 16, 16);

                struct TwoRooms : IGame
                {
                    u8 ticks;
                    u8 phase;

                    void Start() { Scene.Activate(RoomA); }
                    void Update()
                    {
                        ticks += 1;
                        if (phase == 0 && Scene.IsActive(RoomA) && ticks >= 12)
                        {
                            phase = 1;
                            Scene.Activate(RoomB);
                            ticks = 0;
                        }
                        else if (phase == 1 && Scene.IsActive(RoomB) && ticks >= 8)
                        {
                            phase = 2;
                        }
                    }
                    void Draw()
                    {
                        if (Scene.IsActive(RoomA)) { Sprite.Draw(HeroArt, 48, 48, 0); }
                        if (Scene.IsActive(RoomB)) { Sprite.Draw(DarkArt, 48, 48, 0); }
                    }
                }

                void Main() { TwoRooms game; Game.Run(ref game); }
                """;

            var run = GameBoyUnderTest.Instance.Run(GameBoyUnderTest.Instance.Build(source, directory));
            run.RunUntil("game.phase", 1);
            var cells = run.ShownSprites.Where(cell => cell.Y == 48).ToArray();
            Assert.Equal([0, 1, 2, 3], Enumerable.Range(0, 4).Select(x => cells.Max(cell => run.SpritePixelColor(cell, x, 0))));
            run.RunUntil("game.phase", 2);
            AssertSpriteColorsAt(run, 48, 48, darkColors);
            run.AssertVideoSafe();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private const string ManagedMain = "void Main() { GlowGame game; Game.Run(ref game); }";

    private const string OwnLoopMain = """
        void Main()
        {
            Video.Init();
            GlowGame game;
            Scene.BeginActivate(RoomA);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            for (u8 frame in 0..10) { game.Draw(); Video.WaitVBlank(); }
            game.phase = 1;
            Scene.BeginActivate(RoomB);
            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
            for (u8 frame in 0..10) { game.Draw(); Video.WaitVBlank(); }
            game.phase = 2;
            while (true) { game.Draw(); Video.WaitVBlank(); }
        }
        """;

    // A loop of the game's own activates its scenes with Scene.BeginActivate and AdvanceActivation: the colors follow
    // the scene all the same (#4954).
    [Theory]
    [InlineData(ManagedMain)]
    [InlineData(OwnLoopMain)]
    public void Per_scene_object_palettes_update_under_sprite_effect_glow(string main)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-gb-sprite-effect-obp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            // All draws use paletteSlot: 0, leaving OBP1 free for Effect.Glow (lightening OBP0's colors).
            // RoomA draws bright slot-0 sprite (OBP0 = [0,1,2] = 0x90); RoomB draws dark slot-0 sprite (OBP0 = [1,2,3] = 0xE4).
            // Switching scenes must show the scene's OBP0 and glow from it in OBP1.
            var brightColors = new ThreeColors((255, 255, 255), (170, 170, 170), (85, 85, 85));
            var darkColors = new ThreeColors((170, 170, 170), (85, 85, 85), (0, 0, 0));

            TestPng.Write(Path.Combine(directory, "bg.png"), 8, 8, (_, _) => ((byte)240, (byte)240, (byte)240));
            WriteSpriteStrip(Path.Combine(directory, "bright.png"), frames: 1, seed: 10, brightColors);
            WriteSpriteStrip(Path.Combine(directory, "dark.png"), frames: 1, seed: 20, darkColors);
            File.WriteAllText(Path.Combine(directory, "room_a.tmj"), SingleLayerMapJson("bg.png", 1, 20, 18));
            File.WriteAllText(Path.Combine(directory, "room_b.tmj"), SingleLayerMapJson("bg.png", 1, 20, 18));

            var source = $$"""
                import RetroSharp.Portable2D;

                SceneAsset RoomA = Scene.Load("room_a.tmj");
                SceneAsset RoomB = Scene.Load("room_b.tmj");
                SpriteAsset BrightArt = Sprite.Asset("bright.png", 16, 16);
                SpriteAsset DarkArt = Sprite.Asset("dark.png", 16, 16);

                struct GlowGame : IGame
                {
                    u8 ticks;
                    u8 phase;

                    void Start() { Scene.Activate(RoomA); }
                    void Update()
                    {
                        ticks += 1;
                        if (phase == 0 && Scene.IsActive(RoomA) && ticks >= 10)
                        {
                            phase = 1;
                            Scene.Activate(RoomB);
                            ticks = 0;
                        }
                        else if (phase == 1 && Scene.IsActive(RoomB) && ticks >= 10)
                        {
                            phase = 2;
                        }
                    }
                    void Draw()
                    {
                        if (Scene.IsActive(RoomA))
                        {
                            Sprite.Draw(BrightArt, 16, 16, 0, paletteSlot: 0);
                            Sprite.Draw(BrightArt, 48, 48, 0, paletteSlot: 0, effect: Effect.Glow);
                        }
                        if (Scene.IsActive(RoomB))
                        {
                            Sprite.Draw(DarkArt, 16, 16, 0, paletteSlot: 0);
                            Sprite.Draw(DarkArt, 48, 48, 0, paletteSlot: 0, effect: Effect.Glow);
                        }
                    }
                }

                {{main}}
                """;

            var run = GameBoyUnderTest.Instance.Run(GameBoyUnderTest.Instance.Build(source, directory));
            run.RunUntil("game.phase", 1);
            var roomAObp0 = run.ShownColors[1];
            var roomAObp1 = run.ShownColors[2];
            run.RunUntil("game.phase", 2);
            var roomBObp0 = run.ShownColors[1];
            var roomBObp1 = run.ShownColors[2];
            Assert.NotEqual(roomAObp0, roomBObp0);
            Assert.NotEqual(roomAObp1, roomBObp1);
            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Scene_sprite_overflow_diagnostic_names_readable_scene_display_name()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-gb-scene-overflow-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var colors = new ThreeColors((255, 255, 255), (170, 170, 170), (85, 85, 85));
            TestPng.Write(Path.Combine(directory, "bg.png"), 8, 8, (_, _) => ((byte)240, (byte)240, (byte)240));
            WriteSpriteStrip(Path.Combine(directory, "hero.png"), frames: 50, seed: 1, colors);   // 200 tiles resident
            WriteSpriteStrip(Path.Combine(directory, "foe_a.png"), frames: 20, seed: 300, colors); // 80 tiles -> 280 > 256
            WriteSpriteStrip(Path.Combine(directory, "foe_b.png"), frames: 2, seed: 600, colors);  // 8 tiles
            File.WriteAllText(Path.Combine(directory, "room_a.tmj"), SingleLayerMapJson("bg.png", 1, 20, 18));
            File.WriteAllText(Path.Combine(directory, "room_b.tmj"), SingleLayerMapJson("bg.png", 1, 20, 18));

            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset RoomA = Scene.Load("room_a.tmj");
                SceneAsset RoomB = Scene.Load("room_b.tmj");
                SpriteAsset HeroArt = Sprite.Asset("hero.png", 16, 16);
                SpriteAsset FoeAArt = Sprite.Asset("foe_a.png", 16, 16);
                SpriteAsset FoeBArt = Sprite.Asset("foe_b.png", 16, 16);

                struct OverflowGame : IGame
                {
                    u8 f;
                    void Start() { Scene.Activate(RoomA); }
                    void Update() { if (Scene.IsActive(RoomA)) { Scene.Activate(RoomB); } }
                    void Draw()
                    {
                        Sprite.Draw(HeroArt, 16, 16, f);
                        Sprite.Draw(HeroArt, 40, 16, f);
                        if (Scene.IsActive(RoomA)) { Sprite.Draw(FoeAArt, 48, 48, f); Sprite.Draw(FoeAArt, 72, 48, f); }
                        if (Scene.IsActive(RoomB)) { Sprite.Draw(FoeBArt, 48, 48, f); }
                    }
                }

                void Main() { OverflowGame game; Game.Run(ref game); }
                """;

            var ex = Assert.Throws<CompilerDiagnosticException>(() => GameBoyUnderTest.Instance.Build(source, directory));
            Assert.Contains("in scene 'RoomA'", ex.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("__rs_resource_", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }
}
