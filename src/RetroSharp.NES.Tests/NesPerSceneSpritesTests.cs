namespace RetroSharp.NES.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>Per-scene sprite tile sets (MMC3 R1) and per-scene sprite palettes on the NES (<see cref="PerSceneSpritesTests"/>).</summary>
public sealed class NesPerSceneSpritesTests : PerSceneSpritesTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    [Fact]
    public void Identical_scene_sprite_sets_share_one_mmc3_r1_chr_bank()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-nes-r1-share-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            // 6 scenes sharing 1 identical background tileset (pages 4..7):
            // 5 scenes share identical enemy FoeA; 1 scene has FoeB.
            // With R1 bank sharing: 2 distinct R1 banks (page 2 + page 8 -> 10 pages -> 16 KiB CHR-ROM).
            // Without sharing: 6 R1 banks (page 2 + 5 extra * 2 = 18 pages -> 32 KiB CHR-ROM).
            var heroColors = new ThreeColors((255, 255, 255), (170, 170, 170), (85, 85, 85));
            var foeAColors = new ThreeColors((255, 85, 85), (255, 170, 170), (170, 0, 0));
            var foeBColors = new ThreeColors((85, 85, 255), (170, 170, 255), (0, 0, 170));

            TestPng.Write(Path.Combine(directory, "tiles.png"), 8, 8, (_, _) => ((byte)40, (byte)120, (byte)60));
            WriteSpriteStrip(Path.Combine(directory, "hero.png"), frames: 1, seed: 1, heroColors);
            WriteSpriteStrip(Path.Combine(directory, "foe_a.png"), frames: 4, seed: 100, foeAColors);
            WriteSpriteStrip(Path.Combine(directory, "foe_b.png"), frames: 4, seed: 300, foeBColors);
            foreach (var name in new[] { "s1", "s2", "s3", "s4", "s5" })
            {
                File.WriteAllText(Path.Combine(directory, $"{name}.tmj"), SingleLayerMapJson("tiles.png", 1, 32, 30, ("FoeA", 48, 48)));
            }

            File.WriteAllText(Path.Combine(directory, "s6.tmj"), SingleLayerMapJson("tiles.png", 1, 32, 30, ("FoeB", 48, 48)));

            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset S1 = Scene.Load("s1.tmj");
                SceneAsset S2 = Scene.Load("s2.tmj");
                SceneAsset S3 = Scene.Load("s3.tmj");
                SceneAsset S4 = Scene.Load("s4.tmj");
                SceneAsset S5 = Scene.Load("s5.tmj");
                SceneAsset S6 = Scene.Load("s6.tmj");
                SpriteAsset HeroArt = Sprite.Asset("hero.png", 16, 16);
                SpriteAsset FoeAArt = Sprite.Asset("foe_a.png", 16, 16);
                SpriteAsset FoeBArt = Sprite.Asset("foe_b.png", 16, 16);

                struct FoeA : IActor { i16 x; i16 y; bool live; u8 f; pure bool IsActive() => live; pure i16 X() => x; pure i16 Y() => y; void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; } void Draw(i16 sx, i16 sy) { Sprite.Draw(FoeAArt, sx, sy, f); } }
                struct FoeB : IActor { i16 x; i16 y; bool live; u8 f; pure bool IsActive() => live; pure i16 X() => x; pure i16 Y() => y; void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; } void Draw(i16 sx, i16 sy) { Sprite.Draw(FoeBArt, sx, sy, f); } }
                union Foe(FoeA, FoeB) : IActor;

                struct SharedBankGame : IGame
                {
                    ActorSlots<Foe, 1> foes;
                    u8 ticks;
                    u8 phase;

                    void Start() { Scene.Activate(S1); }
                    void Update()
                    {
                        foes.SpawnLayer(S1, "foes", 0, 0);
                        foes.SpawnLayer(S2, "foes", 0, 0);
                        foes.SpawnLayer(S3, "foes", 0, 0);
                        foes.SpawnLayer(S4, "foes", 0, 0);
                        foes.SpawnLayer(S5, "foes", 0, 0);
                        foes.SpawnLayer(S6, "foes", 0, 0);
                        ticks += 1;
                        if (phase == 0 && Scene.IsActive(S1) && ticks >= 4) { phase = 1; Scene.Activate(S2); ticks = 0; }
                        else if (phase == 1 && Scene.IsActive(S2) && ticks >= 4) { phase = 2; Scene.Activate(S6); ticks = 0; }
                        else if (phase == 2 && Scene.IsActive(S6) && ticks >= 4) { phase = 3; }
                    }
                    void Draw() { Sprite.Draw(HeroArt, 16, 16, 0); foes.Draw(0, 0); }
                }

                void Main() { SharedBankGame game; Game.Run(ref game); }
                """;

            var build = NesUnderTest.Instance.Build(source, directory);
            // iNES header byte 5 is CHR-ROM size in 8 KiB units: 2 units = 16 KiB (2 deduplicated R1 banks).
            Assert.Equal(2, build.Rom[5]);

            var run = NesUnderTest.Instance.Run(build);
            run.RunUntil("game.phase", 1);
            var s1Tile = AssertSpriteColorsAt(run, 48, 48, foeAColors);
            run.RunUntil("game.phase", 2);
            var s2Tile = AssertSpriteColorsAt(run, 48, 48, foeAColors);
            run.RunUntil("game.phase", 3);
            var s6Tile = AssertSpriteColorsAt(run, 48, 48, foeBColors);
            Assert.Equal(s1Tile, s2Tile);
            Assert.NotEqual(s1Tile, s6Tile);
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
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-nes-screen-effect-pal-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var heroColors = new ThreeColors((255, 255, 255), (170, 170, 170), (85, 85, 85));
            var redColors = new ThreeColors((255, 0, 0), (255, 170, 170), (170, 0, 0));
            var blueColors = new ThreeColors((0, 0, 255), (170, 170, 255), (0, 85, 170));

            TestPng.Write(Path.Combine(directory, "tiles.png"), 8, 8, (_, _) => ((byte)40, (byte)120, (byte)60));
            WriteSpriteStrip(Path.Combine(directory, "hero.png"), frames: 1, seed: 1, heroColors);
            WriteSpriteStrip(Path.Combine(directory, "red.png"), frames: 1, seed: 10, redColors);
            WriteSpriteStrip(Path.Combine(directory, "blue.png"), frames: 1, seed: 20, blueColors);
            File.WriteAllText(Path.Combine(directory, "room_a.tmj"), SingleLayerMapJson("tiles.png", 1, 32, 30));
            File.WriteAllText(Path.Combine(directory, "room_b.tmj"), SingleLayerMapJson("tiles.png", 1, 32, 30));

            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset RoomA = Scene.Load("room_a.tmj");
                SceneAsset RoomB = Scene.Load("room_b.tmj");
                SpriteAsset HeroArt = Sprite.Asset("hero.png", 16, 16);
                SpriteAsset RedArt = Sprite.Asset("red.png", 16, 16);
                SpriteAsset BlueArt = Sprite.Asset("blue.png", 16, 16);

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

            var run = NesUnderTest.Instance.Run(NesUnderTest.Instance.Build(source, directory));
            run.RunUntil("game.phase", 1);
            AssertSpriteColorsAt(run, 48, 48, redColors);
            var roomASpriteColors = run.ShownSpritePalette.ToArray();
            run.RunUntil("game.phase", 2);
            AssertSpriteColorsAt(run, 48, 48, blueColors);
            var roomBSpriteColors = run.ShownSpritePalette.ToArray();
            Assert.NotEqual(roomASpriteColors, roomBSpriteColors);
            Assert.Equal(0, run.Resets);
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
    public void Per_scene_glow_updates_free_palette_to_active_scenes_colors(bool withScreenEffect)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-nes-per-scene-glow-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var heroColors = new ThreeColors((255, 255, 255), (170, 170, 170), (85, 85, 85));
            var redColors = new ThreeColors((255, 0, 0), (170, 0, 0), (255, 85, 85));
            var blueColors = new ThreeColors((0, 0, 255), (0, 0, 170), (85, 85, 255));

            TestPng.Write(Path.Combine(directory, "tiles.png"), 8, 8, (_, _) => ((byte)40, (byte)120, (byte)60));
            WriteSpriteStrip(Path.Combine(directory, "hero.png"), frames: 1, seed: 1, heroColors);
            WriteSpriteStrip(Path.Combine(directory, "red.png"), frames: 1, seed: 10, redColors);
            WriteSpriteStrip(Path.Combine(directory, "blue.png"), frames: 1, seed: 20, blueColors);
            File.WriteAllText(Path.Combine(directory, "room_a.tmj"), SingleLayerMapJson("tiles.png", 1, 32, 30));
            File.WriteAllText(Path.Combine(directory, "room_b.tmj"), SingleLayerMapJson("tiles.png", 1, 32, 30));
            File.WriteAllText(Path.Combine(directory, "room_c.tmj"), SingleLayerMapJson("tiles.png", 1, 32, 30));

            var fadeCall = withScreenEffect ? "Screen.Play(Effect.FadeIn, 4);" : string.Empty;
            var source = $$"""
                import RetroSharp.Portable2D;

                SceneAsset RoomA = Scene.Load("room_a.tmj");
                SceneAsset RoomB = Scene.Load("room_b.tmj");
                SceneAsset RoomC = Scene.Load("room_c.tmj");
                SpriteAsset HeroArt = Sprite.Asset("hero.png", 16, 16);
                SpriteAsset RedArt = Sprite.Asset("red.png", 16, 16);
                SpriteAsset BlueArt = Sprite.Asset("blue.png", 16, 16);

                struct GlowSceneGame : IGame
                {
                    u8 ticks;
                    u8 phase;

                    void Start()
                    {
                        {{fadeCall}}
                    }
                    void Update()
                    {
                        if (Scene.IsActivating()) { return; }
                        ticks += 1;
                        if (phase == 0 && ticks >= 10) { phase = 1; Scene.Activate(RoomA); ticks = 0; }
                        else if (phase == 1 && Scene.IsActive(RoomA) && ticks >= 12) { phase = 2; Scene.Activate(RoomB); ticks = 0; }
                        else if (phase == 2 && Scene.IsActive(RoomB) && ticks >= 12) { phase = 3; Scene.Activate(RoomA); ticks = 0; }
                        else if (phase == 3 && Scene.IsActive(RoomA) && ticks >= 12) { phase = 4; Scene.Activate(RoomC); ticks = 0; }
                        else if (phase == 4 && Scene.IsActive(RoomC) && ticks >= 2) { phase = 5; }
                    }
                    void Draw()
                    {
                        Sprite.Draw(HeroArt, 16, 16, 0, paletteSlot: 0);
                        if (phase == 0) { Sprite.Draw(HeroArt, 16, 32, 0, paletteSlot: 2, effect: Effect.Glow); }
                        if (Scene.IsActive(RoomA) || Scene.IsActive(RoomC))
                        {
                            Sprite.Draw(RedArt, 32, 48, 0, paletteSlot: 1);
                            Sprite.Draw(RedArt, 64, 48, 0, paletteSlot: 1, effect: Effect.Glow);
                        }
                        if (Scene.IsActive(RoomB))
                        {
                            Sprite.Draw(BlueArt, 32, 48, 0, paletteSlot: 1);
                            Sprite.Draw(BlueArt, 64, 48, 0, paletteSlot: 1, effect: Effect.Glow);
                        }
                    }
                }

                void Main() { GlowSceneGame game; Game.Run(ref game); }
                """;

            var (program, _) = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(source, directory, null, null, null);
            var effects = NesLibraryStaticSetup.Of(program).ObjectPatterns.Effects;
            var freeSlot = Assert.IsType<int>(effects.Free);
            var baseSlot = effects.BaseSlot;
            Assert.NotEqual(baseSlot, freeSlot);
            var bootBase = program.BackgroundImage.PaletteRam.Skip(16 + (baseSlot * 4) + 1).Take(3).Select(b => (int)b).ToArray();

            var run = NesUnderTest.Instance.Run(NesUnderTest.Instance.Build(source, directory));
            // Phase 1: a Glow drawn before the first Scene.Activate commits (ActiveWorld == $FF) shows a lightened row
            // of the boot block rather than one read past the per-world offset table, or another world's. Nothing asks
            // for a step before a draw does (#4636), so the Glow is drawn then, from palette 2: it glows in the base
            // palette's colors and leaves that palette each scene's own.
            run.RunUntil("game.phase", 1);
            AssertIsLightenedGlowOf(bootBase, SlotEntries(run.ShownSpritePalette, freeSlot));

            run.RunUntil("game.phase", 2);
            var roomABase = SlotEntries(run.ShownSpritePalette, baseSlot);
            var roomAFree = SlotEntries(run.ShownSpritePalette, freeSlot);
            AssertIsLightenedGlowOf(roomABase, roomAFree);

            run.RunUntil("game.phase", 3);
            var roomBBase = SlotEntries(run.ShownSpritePalette, baseSlot);
            var roomBFree = SlotEntries(run.ShownSpritePalette, freeSlot);
            Assert.NotEqual(roomABase, roomBBase);
            Assert.NotEqual(roomAFree, roomBFree);
            AssertIsLightenedGlowOf(roomBBase, roomBFree);

            // Returning to RoomA restores RoomA's Glow palette.
            run.RunUntil("game.phase", 4);
            Assert.Equal(roomABase, SlotEntries(run.ShownSpritePalette, baseSlot));
            AssertIsLightenedGlowOf(roomABase, SlotEntries(run.ShownSpritePalette, freeSlot));

            // Switching RoomA -> RoomC (identical Glow base palette, checked immediately on the first active frame):
            // commit's reset of SpriteEffect.Shown forces the free palette to re-upload instead of staying overwritten.
            run.RunUntil("game.phase", 5);
            Assert.Equal(roomABase, SlotEntries(run.ShownSpritePalette, baseSlot));
            AssertIsLightenedGlowOf(roomABase, SlotEntries(run.ShownSpritePalette, freeSlot));
            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Multi_scene_program_with_more_than_122_resident_tiles_spills_resident_tiles_into_r1()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-nes-resident-spill-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            // 132 unique resident Hero tiles (> 122 R0 capacity: 122 in R0 + 10 spilled into opening R1 slots)
            // plus two scenes with 16-tile enemies each (148 peak <= 250).
            var heroColors = new ThreeColors((255, 255, 255), (170, 170, 170), (85, 85, 85));
            var foeAColors = new ThreeColors((255, 0, 0), (255, 170, 170), (170, 0, 0));
            var foeBColors = new ThreeColors((0, 0, 255), (170, 170, 255), (0, 85, 170));

            TestPng.Write(Path.Combine(directory, "tiles.png"), 8, 8, (_, _) => ((byte)40, (byte)120, (byte)60));
            WriteSpriteStrip(Path.Combine(directory, "hero.png"), frames: 33, seed: 1, heroColors);   // 132 unique tiles
            WriteSpriteStrip(Path.Combine(directory, "foe_a.png"), frames: 4, seed: 500, foeAColors); // 16 tiles
            WriteSpriteStrip(Path.Combine(directory, "foe_b.png"), frames: 4, seed: 700, foeBColors); // 16 tiles
            File.WriteAllText(Path.Combine(directory, "room_a.tmj"), SingleLayerMapJson("tiles.png", 1, 32, 30));
            File.WriteAllText(Path.Combine(directory, "room_b.tmj"), SingleLayerMapJson("tiles.png", 1, 32, 30));

            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset RoomA = Scene.Load("room_a.tmj");
                SceneAsset RoomB = Scene.Load("room_b.tmj");
                SpriteAsset HeroArt = Sprite.Asset("hero.png", 16, 16);
                SpriteAsset FoeAArt = Sprite.Asset("foe_a.png", 16, 16);
                SpriteAsset FoeBArt = Sprite.Asset("foe_b.png", 16, 16);

                struct SpillGame : IGame
                {
                    u8 ticks;
                    u8 phase;
                    u8 hf;

                    void Start()
                    {
                        hf = 32; // Last frame of HeroArt: its tiles spilled into R1 (>= 128)!
                        Scene.Activate(RoomA);
                    }
                    void Update()
                    {
                        ticks += 1;
                        if (phase == 0 && Scene.IsActive(RoomA) && ticks >= 4) { phase = 1; Scene.Activate(RoomB); ticks = 0; }
                        else if (phase == 1 && Scene.IsActive(RoomB) && ticks >= 4) { phase = 2; }
                    }
                    void Draw()
                    {
                        Sprite.Draw(HeroArt, 16, 16, hf, paletteSlot: 0);
                        if (Scene.IsActive(RoomA)) { Sprite.Draw(FoeAArt, 48, 48, 0, paletteSlot: 1); }
                        if (Scene.IsActive(RoomB)) { Sprite.Draw(FoeBArt, 48, 48, 0, paletteSlot: 1); }
                    }
                }

                void Main() { SpillGame game; Game.Run(ref game); }
                """;

            var run = NesUnderTest.Instance.Run(NesUnderTest.Instance.Build(source, directory));
            run.RunUntil("game.phase", 1);
            var heroCellA = Assert.Single(run.ShownSprites, cell => cell.X == 16 && cell.Y == 16);
            Assert.True((heroCellA.Tile & 0xFF) >= 128, $"Expected spilled hero tile in R1 (>=128), got {heroCellA.Tile & 0xFF}.");
            var heroPatternA = AssertSpriteColorsAt(run, 16, 16, heroColors);
            var foeAPattern = AssertSpriteColorsAt(run, 48, 48, foeAColors);

            run.RunUntil("game.phase", 2);
            // Spilled hero tiles remain byte-identical after switching to RoomB's R1 bank.
            Assert.Equal(heroPatternA, AssertSpriteColorsAt(run, 16, 16, heroColors));
            var foeBPattern = AssertSpriteColorsAt(run, 48, 48, foeBColors);
            Assert.NotEqual(foeAPattern, foeBPattern);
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
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-nes-scene-overflow-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var colors = new ThreeColors((255, 255, 255), (170, 170, 170), (85, 85, 85));
            TestPng.Write(Path.Combine(directory, "tiles.png"), 8, 8, (_, _) => ((byte)40, (byte)120, (byte)60));
            WriteSpriteStrip(Path.Combine(directory, "hero.png"), frames: 4, seed: 1, colors);
            WriteSpriteStrip(Path.Combine(directory, "foe_a.png"), frames: 33, seed: 100, colors); // 132 tiles > 128 R1
            WriteSpriteStrip(Path.Combine(directory, "foe_b.png"), frames: 2, seed: 500, colors);
            File.WriteAllText(Path.Combine(directory, "room_a.tmj"), SingleLayerMapJson("tiles.png", 1, 32, 30));
            File.WriteAllText(Path.Combine(directory, "room_b.tmj"), SingleLayerMapJson("tiles.png", 1, 32, 30));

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
                        // Drawn in a 2-pass loop so multi-instance FoeAArt cannot be promoted to NES R0 paging.
                        if (Scene.IsActive(RoomA))
                        {
                            for (u8 i in 0..2) { Sprite.Draw(FoeAArt, 48 + i * 16, 48, f); }
                        }
                        if (Scene.IsActive(RoomB)) { Sprite.Draw(FoeBArt, 48, 48, f); }
                    }
                }

                void Main() { OverflowGame game; Game.Run(ref game); }
                """;

            var ex = Assert.Throws<CompilerDiagnosticException>(() => NesUnderTest.Instance.Build(source, directory));
            Assert.Contains("in scene 'RoomA'", ex.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("__rs_resource_", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Build_report_counts_the_sprite_palette_entries_of_reachable_draws_only()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-nes-report-reachable-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var colors = new ThreeColors((255, 255, 255), (170, 170, 170), (85, 85, 85));
            TestPng.Write(Path.Combine(directory, "tiles.png"), 8, 8, (_, _) => ((byte)40, (byte)120, (byte)60));
            WriteSpriteStrip(Path.Combine(directory, "hero.png"), frames: 1, seed: 1, colors);
            File.WriteAllText(Path.Combine(directory, "room_a.tmj"), SingleLayerMapJson("tiles.png", 1, 32, 30));
            File.WriteAllText(Path.Combine(directory, "room_b.tmj"), SingleLayerMapJson("tiles.png", 1, 32, 30));

            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset RoomA = Scene.Load("room_a.tmj");
                SceneAsset RoomB = Scene.Load("room_b.tmj");
                SpriteAsset HeroArt = Sprite.Asset("hero.png", 16, 16);

                void Unreached()
                {
                    return;
                    Sprite.Draw(HeroArt, 10, 10, 0, paletteSlot: 2);
                }

                struct ReachGame : IGame
                {
                    void Start() { Scene.Activate(RoomA); }
                    void Update() { if (Scene.IsActive(RoomA)) { Scene.Activate(RoomB); } }
                    void Draw()
                    {
                        Sprite.Draw(HeroArt, 40, 80, 0, paletteSlot: 0);
                        Unreached();
                    }
                }

                void Main() { ReachGame game; Game.Run(ref game); }
                """;

            var result = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
            var sprites = result.Report.ExtensionSections.Sprites();
            Assert.All(sprites.Scenes, scene => Assert.Equal(3, scene.PaletteEntries));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Build_report_counts_the_sprite_palette_entries_each_scene_with_its_own_palettes_uses()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-nes-report-scene-palettes-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            TestPng.Write(Path.Combine(directory, "tiles.png"), 8, 8, (_, _) => ((byte)40, (byte)120, (byte)60));
            WriteSpriteStrip(Path.Combine(directory, "hero.png"), frames: 1, seed: 1, new ThreeColors((255, 255, 255), (170, 170, 170), (85, 85, 85)));
            WriteSpriteStrip(Path.Combine(directory, "red.png"), frames: 1, seed: 10, new ThreeColors((255, 0, 0), (255, 170, 170), (170, 0, 0)));
            WriteSpriteStrip(Path.Combine(directory, "blue.png"), frames: 1, seed: 20, new ThreeColors((0, 0, 255), (170, 170, 255), (0, 85, 170)));
            File.WriteAllText(Path.Combine(directory, "room_a.tmj"), SingleLayerMapJson("tiles.png", 1, 32, 30));
            File.WriteAllText(Path.Combine(directory, "room_b.tmj"), SingleLayerMapJson("tiles.png", 1, 32, 30));

            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset RoomA = Scene.Load("room_a.tmj");
                SceneAsset RoomB = Scene.Load("room_b.tmj");
                SpriteAsset HeroArt = Sprite.Asset("hero.png", 16, 16);
                SpriteAsset RedArt = Sprite.Asset("red.png", 16, 16);
                SpriteAsset BlueArt = Sprite.Asset("blue.png", 16, 16);

                struct RoomsGame : IGame
                {
                    void Start() { Scene.Activate(RoomA); }
                    void Update() { if (Scene.IsActive(RoomA)) { Scene.Activate(RoomB); } }
                    void Draw()
                    {
                        Sprite.Draw(HeroArt, 16, 16, 0);
                        if (Scene.IsActive(RoomA)) { Sprite.Draw(RedArt, 48, 48, 0); }
                        if (Scene.IsActive(RoomB)) { Sprite.Draw(BlueArt, 48, 48, 0); }
                    }
                }

                void Main() { RoomsGame game; Game.Run(ref game); }
                """;

            var result = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
            var sprites = result.Report.ExtensionSections.Sprites();
            Assert.Equal(
                [("RoomA", 6), ("RoomB", 6)],
                sprites.Scenes.Select(scene => (scene.Scene, scene.PaletteEntries)).OrderBy(scene => scene.Scene, StringComparer.Ordinal));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static int[] SlotEntries(IReadOnlyList<int> spritePalette, int slot) =>
        [spritePalette[(slot * 4) + 1], spritePalette[(slot * 4) + 2], spritePalette[(slot * 4) + 3]];

    private static void AssertIsLightenedGlowOf(int[] baseColors, int[] shownFreeColors)
    {
        // Glow steps 0, 1, or 2 lighten each NES color by 0, +$10, or +$20 (clamping past row 3 to white $30).
        var validRows = Enumerable.Range(0, 3)
            .Select(step => baseColors.Select(c => LightenNes(c, step)).ToArray())
            .ToArray();
        Assert.True(
            validRows.Any(row => row.SequenceEqual(shownFreeColors)),
            $"Shown free palette [{string.Join(", ", shownFreeColors)}] is not a Glow row of base [{string.Join(", ", baseColors)}]; expected one of {string.Join(" | ", validRows.Select(r => $"[{string.Join(", ", r)}]"))}");
    }

    private static int LightenNes(int color, int steps)
    {
        var hue = color & 0x0F;
        var row = hue >= 0x0D ? -1 : color >> 4;
        if (hue >= 0x0D) hue = 0;
        row += steps;
        return row < 0 ? color : row > 3 ? 0x30 : (row << 4) | hue;
    }
}
