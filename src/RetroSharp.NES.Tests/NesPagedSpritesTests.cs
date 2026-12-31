namespace RetroSharp.NES.Tests;

using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// NES MMC3 CHR-ROM R0 paged sprite assets (#4571, roadmap #4565): automatic promotion of large single-owner actors,
/// 2 KiB R0 bank packing with resident tiles and R1 spill, mainline R0 shadow switch after OAM DMA (0 FixedVideoSafeCycles,
/// bank-neutral NMI, same-frame latency), and multi-instance overflow diagnostics.
/// </summary>
public sealed class NesPagedSpritesTests
{
    private static readonly (byte R, byte G, byte B) Color1 = (255, 255, 255);
    private static readonly (byte R, byte G, byte B) Color2 = (255, 85, 85);
    private static readonly (byte R, byte G, byte B) Color3 = (85, 85, 255);

    [Fact]
    public void Multi_scene_64_frame_paged_hero_switches_r0_same_frame_preserves_resident_and_scene_sprites_and_stays_video_safe_and_nmi_bank_neutral()
    {
        var directory = CreateTempDirectory();
        try
        {
            TestPng.Write(Path.Combine(directory, "tiles.png"), 8, 8, (_, _) => ((byte)40, (byte)120, (byte)60));
            WriteSignedHero(Path.Combine(directory, "hero.aseprite"), frameCount: 64);
            WriteDistinctFrames(Path.Combine(directory, "coin.aseprite"), frameCount: 5, seed: 500, Color2);   // 20 resident tiles
            WriteDistinctFrames(Path.Combine(directory, "foe_a.aseprite"), frameCount: 10, seed: 700, Color3); // 40 scene tiles in RoomA
            WriteDistinctFrames(Path.Combine(directory, "foe_b.aseprite"), frameCount: 10, seed: 900, Color1); // 40 scene tiles in RoomB
            File.WriteAllText(Path.Combine(directory, "room_a.tmj"), SingleLayerMapJson("tiles.png", ("FoeA", 112, 48)));
            File.WriteAllText(Path.Combine(directory, "room_b.tmj"), SingleLayerMapJson("tiles.png", ("FoeB", 112, 48)));

            // Hero cycles through frames 0..63 one per frame, crossing all R0 banks, while toggling scenes at frame 32.
            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset RoomA = Scene.Load("room_a.tmj");
                SceneAsset RoomB = Scene.Load("room_b.tmj");
                SpriteAsset HeroArt = Sprite.Asset("hero.aseprite");
                SpriteAsset CoinArt = Sprite.Asset("coin.aseprite");
                SpriteAsset FoeAArt = Sprite.Asset("foe_a.aseprite");
                SpriteAsset FoeBArt = Sprite.Asset("foe_b.aseprite");

                struct FoeA : IActor { i16 x; i16 y; bool live; u8 f; pure bool IsActive() => live; pure i16 X() => x; pure i16 Y() => y; void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; } void Draw(i16 sx, i16 sy) { Sprite.Draw(FoeAArt, sx, sy, f); } }
                struct FoeB : IActor { i16 x; i16 y; bool live; u8 f; pure bool IsActive() => live; pure i16 X() => x; pure i16 Y() => y; void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; } void Draw(i16 sx, i16 sy) { Sprite.Draw(FoeBArt, sx, sy, f); } }
                union Foe(FoeA, FoeB) : IActor;

                struct PagedAdventure : IGame
                {
                    ActorSlots<Foe, 2> foes;
                    u8 heroFrame;
                    u8 drawnFrame;
                    u8 publishedFrame;
                    u8 switched;

                    void Start()
                    {
                        Scene.Activate(RoomA);
                        heroFrame = 0;
                        drawnFrame = 255;
                        publishedFrame = 255;
                        switched = 0;
                    }

                    void Update()
                    {
                        foes.SpawnLayer(RoomA, "foes", 0, 0);
                        foes.SpawnLayer(RoomB, "foes", 0, 0);
                        if (!Scene.IsActive(RoomA) && !Scene.IsActive(RoomB))
                        {
                            return;
                        }

                        publishedFrame = drawnFrame;
                        drawnFrame = heroFrame;
                        if (heroFrame == 32 && switched == 0)
                        {
                            switched = 1;
                            Scene.Activate(RoomB);
                            return;
                        }
                        if (heroFrame < 63)
                        {
                            heroFrame = heroFrame + 1;
                        }
                        else
                        {
                            heroFrame = 0;
                        }
                    }

                    void Draw()
                    {
                        Sprite.Draw(HeroArt, 32, 48, drawnFrame);
                        Sprite.Draw(CoinArt, 72, 48, 0);
                        foes.Draw(0, 0);
                    }
                }

                void Main()
                {
                    PagedAdventure game;
                    Game.Run(ref game);
                }
                """;

            var result = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
            var sprites = result.Report.ExtensionSections.Sprites();
            Assert.Equal("paged", sprites.Assets.Single(a => a.Name == "HeroArt").Residency);
            // R1-first spilling puts all 20 resident tiles in each scene's R1 bank alongside the scene foes, leaving 122 R0 slots for 64 hero frames (3 banks -> 16 KiB CHR).
            Assert.True(result.Rom[5] <= 2, $"Expected compact <=16 KiB CHR (2 units) via R1-first resident spilling, got {result.Rom[5] * 8} KiB.");
            Assert.Equal("resident", sprites.Assets.Single(a => a.Name == "CoinArt").Residency);
            Assert.Equal(4, sprites.PagedBufferTiles);

            // Paged R0 switching adds zero cycles to the video-safe VBlank budget (runs right after OAM DMA).
            var baselinePlan = NesFramePlan.Create(
                "nes-mmc3-tvrom-v1",
                hasFrameBoundary: true,
                retainedOamByteCount: 256,
                usesPackedColumns: false,
                useSequentialOamPublication: false,
                useFourScreenNametables: false);
            var videoSafeWindow = Assert.Single(result.Report.CpuWork.Windows, w => w.Id == RetroSharp.Sdk.CompilerModel.SdkCpuWorkWindowIds.VideoSafe);
            Assert.Equal(baselinePlan.VideoSafeCycleCost(null), videoSafeWindow.KnownUpper);

            var build = NesUnderTest.Of(result);
            var run = NesUnderTest.Instance.Run(build);
            var cpu = NesUnderTest.Cpu(run);

            // Advance until the first gameplay frame (publishedFrame == 0) has been published and rendered.
            run.RunUntil("game.publishedFrame", 0);
            var observedFrames = new HashSet<int>();
            var observedR0Banks = new HashSet<int>();
            var sawFoeA = false;
            var sawFoeB = false;
            var lastDmaCount = 0;

            // Step frame by frame across all 64 hero frames (including RoomB activation at frame 32) and verify
            // same-frame pixel accuracy for HeroArt, CoinArt, and the active scene's enemy on every published frame.
            for (var step = 0; step < 260; step++)
            {
                if (cpu.OamDmaTransfers.Count > lastDmaCount)
                {
                    lastDmaCount = cpu.OamDmaTransfers.Count;
                    var frameShown = run.Byte("game.publishedFrame");
                    var cells = run.ShownSprites;
                    if (cells.Count > 0 && frameShown < 64 && cells.Any(cell => cell.X == 32 && cell.Y == 48))
                    {
                        AssertSignedHeroFramePixels(run, cells, 32, 48, frameShown);
                        observedFrames.Add(frameShown);
                        observedR0Banks.Add(cpu.ChrBanks[0]);

                        // Resident CoinArt must stay intact across every R0 bank switch.
                        var coinCell = Assert.Single(cells, cell => cell.X == 72 && cell.Y == 48);
                        Assert.NotEqual(-1, run.SpritePixelColor(coinCell, 0, 0));

                        // Active scene enemy must stay intact in R1 alongside paged R0 hero.
                        if (cells.Any(cell => cell.X == 112 && cell.Y == 48))
                        {
                            var foeCell = Assert.Single(cells, cell => cell.X == 112 && cell.Y == 48);
                            var foeColor = run.SpritePixelColor(foeCell, 0, 0);
                            Assert.NotEqual(-1, foeColor);
                            if (run.Byte("game.switched") == 0 && frameShown < 31)
                            {
                                Assert.Equal(NesUnderTest.Instance.ExpectedSpriteColor(Color3.R, Color3.G, Color3.B), foeColor);
                                sawFoeA = true;
                            }
                            else if (run.Byte("game.switched") == 1 && frameShown >= 34)
                            {
                                Assert.Equal(NesUnderTest.Instance.ExpectedSpriteColor(Color1.R, Color1.G, Color1.B), foeColor);
                                sawFoeB = true;
                            }
                        }
                    }
                }

                run.RunFrames(cpu.PhysicalFrames + 1);
            }

            // Proves multiple R0 banks were switched live and frames across the whole 0..63 range rendered same-frame.
            var r0Writes = cpu.ChrBankWrites.Where(w => w.Register == 0).Select(w => w.Bank).Distinct().ToArray();
            Assert.True(observedR0Banks.Count >= 3, $"Expected at least 3 distinct R0 banks for 64-frame hero, observed [{string.Join(",", observedR0Banks)}], frames={observedFrames.Count} (min={observedFrames.DefaultIfEmpty(-1).Min()}, max={observedFrames.DefaultIfEmpty(-1).Max()}), r0Writes=[{string.Join(",", r0Writes)}], totalDmas={cpu.OamDmaTransfers.Count}.");
            Assert.True(observedFrames.Count >= 55, $"Expected to verify >=55 distinct hero frames same-frame, observed {observedFrames.Count}.");
            Assert.Contains(0, observedFrames);
            Assert.Contains(30, observedFrames);
            Assert.Contains(33, observedFrames);
            Assert.Contains(63, observedFrames);
            Assert.True(sawFoeA, "Expected RoomA enemy FoeA to render in R1 alongside paged HeroArt.");
            Assert.True(sawFoeB, "Expected RoomB enemy FoeB to render in R1 alongside paged HeroArt.");
            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();

            // Verify 0 unsafe writes, 0 resets, and NMI bank neutrality on the whole run.
            var safety = NesVideoSafeObserver.Observe(build.Rom, []);
            Assert.Equal(0, safety.UnsafeOamWrites);
            Assert.Equal(0, safety.UnsafePpuWrites);
            Assert.Equal(0, safety.NewResets);
            Assert.True(cpu.ChrBankWrites.Any(write => write.Register == 0), "Expected mainline R0 writes.");
            Assert.NotEmpty(cpu.NmiObservations);
            Assert.All(cpu.NmiObservations, obs => Assert.Equal(obs.MapperBefore, obs.MapperAfter));
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public void Single_scene_paged_hero_with_over_118_resident_tiles_spills_resident_into_r1_and_handles_flips_and_out_of_range_frames()
    {
        var directory = CreateTempDirectory();
        try
        {
            WriteSignedHero(Path.Combine(directory, "hero.aseprite"), frameCount: 40);
            // 30 frames of 16x16 = 120 distinct resident tiles -> 118 fit in R0 (6..123), 2 spill into R1 (128..129).
            WriteDistinctFrames(Path.Combine(directory, "heavy.aseprite"), frameCount: 30, seed: 2000, Color2);

            const string source = """
                import RetroSharp.Portable2D;

                SpriteAsset HeavyArt = Sprite.Asset("heavy.aseprite");
                SpriteAsset HeroArt = Sprite.Asset("hero.aseprite");

                void Main()
                {
                    Video.Init();
                    u8 step = 0;
                    u8 drawn = 255;
                    u8 shown = 255;
                    while (true)
                    {
                        u8 frame = step;
                        bool flip = step == 35;
                        if (step == 40)
                        {
                            // Out-of-range frame: Hero hides cleanly without corrupting Mmc3R0Shadow or resident tiles.
                            frame = 99;
                        }
                        shown = drawn;
                        drawn = step;
                        Sprite.Draw(HeroArt, 40, 48, frame, flip, 0);
                        // Draw the last frame of HeavyArt (whose tiles spill into R1 >= 128).
                        Sprite.Draw(HeavyArt, 96, 48, 29);
                        Video.WaitVBlank();
                        if (step < 40)
                        {
                            step = step + 1;
                        }
                    }
                }
                """;

            var result = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
            var sprites = result.Report.ExtensionSections.Sprites();
            Assert.Equal("paged", sprites.Assets.Single(a => a.Name == "HeroArt").Residency);
            // R1-first spilling puts all 120 resident tiles in static R1 (128..247), leaving 122 R0 slots for 40 frames (2 banks -> 16 KiB CHR).
            Assert.True(result.Rom[5] <= 2, $"Expected compact <=16 KiB CHR (2 units) via R1-first resident spilling, got {result.Rom[5] * 8} KiB.");

            var build = NesUnderTest.Of(result);
            var run = NesUnderTest.Instance.Run(build);
            var cpu = NesUnderTest.Cpu(run);

            run.RunUntil("shown", 0);
            var verifiedFrames = new HashSet<int>();
            var sawSpilledR1Tile = false;
            var sawHiddenOutOfRange = false;

            for (var i = 0; i < 48; i++)
            {
                if (cpu.OamDmaTransfers.Count > 0)
                {
                    var s = run.Byte("shown");
                    var cells = run.ShownSprites;
                    if (cells.Count > 0)
                    {
                        var heavyCells = cells.Where(c => c.X >= 96 && c.X < 112 && c.Y >= 48 && c.Y < 64).ToArray();
                        Assert.NotEmpty(heavyCells);
                        if (heavyCells.Any(c => (c.Tile & 0xFF) >= 128))
                        {
                            sawSpilledR1Tile = true;
                        }

                        Assert.NotEqual(-1, run.SpritePixelColor(heavyCells[0], 0, 0));

                        if (s < 40)
                        {
                            AssertSignedHeroFramePixels(run, cells, 40, 48, s, flippedX: s == 35);
                            verifiedFrames.Add(s);
                        }
                        else if (s == 40)
                        {
                            Assert.DoesNotContain(cells, c => c.X >= 40 && c.X < 56 && c.Y >= 48 && c.Y < 64);
                            sawHiddenOutOfRange = true;
                        }
                    }
                }

                run.RunFrames(cpu.PhysicalFrames + 1);
            }

            Assert.True(sawSpilledR1Tile, "Expected HeavyArt frame 29 to place spilled resident tiles into R1 (>= 128).");
            Assert.True(sawHiddenOutOfRange, "Expected out-of-range frame 99 to hide HeroArt while keeping HeavyArt intact.");
            Assert.Contains(0, verifiedFrames);
            Assert.Contains(20, verifiedFrames);
            Assert.Contains(35, verifiedFrames);
            Assert.Contains(39, verifiedFrames);
            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    // The frame both draws ask for, and the one that shows by the next value of f: 0, 35 and 63.
    [Theory]
    [InlineData("f", new[] { 63, 0, 35 })]
    [InlineData("63", new[] { 63, 63, 63 })]
    public void Paged_draws_through_a_shared_subroutine_switch_r0_same_frame(string frame, int[] shownBefore)
    {
        var directory = CreateTempDirectory();
        try
        {
            WriteSignedHero(Path.Combine(directory, "hero.aseprite"), frameCount: 64);
            WriteDistinctFrames(Path.Combine(directory, "common.aseprite"), frameCount: 10, seed: 3000, Color2);

            // Two mutually exclusive arms calling Sprite.Draw on the same paged HeroArt.
            var sharedSource = """
                import RetroSharp.Portable2D;

                SpriteAsset CommonArt = Sprite.Asset("common.aseprite");
                SpriteAsset HeroArt = Sprite.Asset("hero.aseprite");

                void Main()
                {
                    Video.Init();
                    u8 f = 0;
                    u8 arm = 0;
                    while (true)
                    {
                        Sprite.Draw(CommonArt, 16, 48, 0);
                        if (arm == 0)
                        {
                            Sprite.Draw(HeroArt, 48, 48, FRAME);
                        }
                        else
                        {
                            Sprite.Draw(HeroArt, 64, 48, FRAME);
                        }
                        Video.WaitVBlank();
                        f = f == 0 ? 35 : (f == 35 ? 63 : 0);
                        arm = arm ^ 1;
                    }
                }
                """.Replace("FRAME", frame, StringComparison.Ordinal);

            var sharedCompiled = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(sharedSource, directory);
            // Assert setup precondition: the two exclusive draws actually lowered through a shared draw subroutine.
            Assert.Contains(
                sharedCompiled.Report.CodeOwners,
                range => range.Owner.StartsWith("nes_sdk_shared_draw_logical_sprite_", StringComparison.Ordinal));
            var sharedBuild = NesUnderTest.Of(sharedCompiled);
            var sharedRun = NesUnderTest.Instance.Run(sharedBuild);
            var sharedCpu = NesUnderTest.Cpu(sharedRun);
            var seenShared = new HashSet<int>();
            for (var i = 0; i < 16; i++)
            {
                sharedRun.RunFrames(sharedCpu.PhysicalFrames + 1);
                if (sharedCpu.OamDmaTransfers.Count == 0)
                {
                    continue;
                }

                var cells = sharedRun.ShownSprites;
                if (cells.Any(c => (c.X == 48 || c.X == 64) && c.Y == 48))
                {
                    // f moved on after WaitVBlank.
                    var renderedF = shownBefore[Array.IndexOf([0, 35, 63], sharedRun.Byte("f"))];
                    var expectedX = sharedRun.Byte("arm") == 1 ? 48 : 64;
                    AssertSignedHeroFramePixels(sharedRun, cells, expectedX, 48, renderedF);
                    seenShared.Add(renderedF);
                }
            }

            Assert.Equal(shownBefore.Distinct().Order(), seenShared.Order());
            sharedRun.AssertVideoSafe();
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public void Paged_draws_of_a_sprite_that_lists_each_frame_switch_r0_same_frame()
    {
        var directory = CreateTempDirectory();
        try
        {
            WriteSignedHero(Path.Combine(directory, "shifting.aseprite"), frameCount: 64, oddFrameShift: 8);
            WriteDistinctFrames(Path.Combine(directory, "common.aseprite"), frameCount: 10, seed: 3000, Color2);

            // Its odd frames lie a cell to the right, and it switches across R0 banks.
            const string listedSource = """
                import RetroSharp.Portable2D;

                SpriteAsset CommonArt = Sprite.Asset("common.aseprite");
                SpriteAsset HeroArt = Sprite.Asset("shifting.aseprite", 1);

                void Main()
                {
                    Video.Init();
                    u8 f = 0;
                    while (true)
                    {
                        Sprite.Draw(CommonArt, 16, 48, 0);
                        Sprite.Draw(HeroArt, 48, 48, f);
                        Video.WaitVBlank();
                        f = f == 0 ? 45 : 0;
                    }
                }
                """;

            var listedProgram = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(listedSource, directory, null, null, null);
            Assert.True(
                Portable2DNesSpritePatterns.Of(listedProgram.VideoProgram.ObjectPatterns).AssetsByDisplayName["HeroArt"].ListsEachFrame,
                "Setup precondition: HeroArt must list each frame.");
            var listedBuild = NesUnderTest.Instance.Build(listedSource, directory);
            var listedRun = NesUnderTest.Instance.Run(listedBuild);
            var listedCpu = NesUnderTest.Cpu(listedRun);
            var seenListed = new HashSet<int>();
            for (var i = 0; i < 12; i++)
            {
                listedRun.RunFrames(listedCpu.PhysicalFrames + 1);
                if (listedCpu.OamDmaTransfers.Count == 0)
                {
                    continue;
                }

                var cells = listedRun.ShownSprites;
                if (cells.Any(c => c.X is 48 or 56 && c.Y == 48))
                {
                    var renderedF = listedRun.Byte("f") == 45 ? 0 : 45;
                    AssertSignedHeroFramePixels(listedRun, cells, renderedF == 0 ? 48 : 56, 48, renderedF);
                    seenListed.Add(renderedF);
                }
            }

            Assert.Equal(new[] { 0, 45 }, seenListed.Order().ToArray());
            listedRun.AssertVideoSafe();
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [Fact]
    public void Multi_instance_overflowing_asset_fails_with_clear_single_owner_paging_diagnostic()
    {
        var directory = CreateTempDirectory();
        try
        {
            WriteSignedHero(Path.Combine(directory, "enemy.aseprite"), frameCount: 64);

            const string source = """
                import RetroSharp.Portable2D;

                SpriteAsset EnemyArt = Sprite.Asset("enemy.aseprite");

                void Main()
                {
                    Video.Init();
                    while (true)
                    {
                        for (u8 i in 0..3)
                        {
                            Sprite.Draw(EnemyArt, 16 + i * 24, 48, i);
                        }
                        Video.WaitVBlank();
                    }
                }
                """;

            var ex = DiagnosticAssert.ThrowsCode(
                () => ExplicitPortable2DTestHost.Nes.CompileSource(source, directory),
                DiagnosticCodes.ResourceLimitExceeded);
            Assert.Contains("Cannot page 'EnemyArt'", ex.Message, StringComparison.Ordinal);
            Assert.Contains("3 times per frame", ex.Message, StringComparison.Ordinal);
            Assert.Contains("single-owner", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    // Writes a 16x16 strip where each frame f encodes its 6-bit frame id across row 0 of its top-left 8x8 tile
    // (pixels 1..6 = Color2 for bit=1, Color1 for bit=0; pixel 0 = Color3 anchor; pixel 7 = Color1), plus distinct
    // patterns in all 4 quadrants so no two tiles deduplicate across frames or flips. Odd frames lie oddFrameShift pixels to
    // the right.
    private static void WriteSignedHero(string path, int frameCount, int oddFrameShift = 0)
    {
        var width = 16 + oddFrameShift;
        TestSprite.Write(path, width, 16, frameCount, (x, y) =>
        {
            var f = x / width;
            var lx = (x % width) - (f % 2 * oddFrameShift);
            if (lx is < 0 or > 15)
            {
                return null;
            }

            var ly = y;
            var qx = lx % 8;
            var qy = ly % 8;
            var q = (ly / 8) * 2 + (lx / 8);

            if (q == 0 && qy == 0)
            {
                if (qx == 0)
                {
                    return Color3;
                }

                if (qx == 7)
                {
                    return Color1;
                }

                var bit = (f >> (qx - 1)) & 1;
                return bit != 0 ? Color2 : Color1;
            }

            if (qy == 1)
            {
                // Anchor pixel at (0,1) = Color3 breaks X/Y flip symmetry; bits 0..5 encode (f ^ (q * 13)).
                if (qx == 0)
                {
                    return Color3;
                }

                var tag = (f + 1) * 5 + q;
                return ((tag >> (qx - 1)) & 1) != 0 ? Color2 : Color1;
            }

            if (qy == 2)
            {
                return qx < 2 + q ? Color3 : Color1;
            }

            return (qx + qy + q) % 3 == 0 ? Color1 : null;
        });
    }

    private static void AssertSignedHeroFramePixels(
        ProgramRun run,
        IReadOnlyList<ShownCell> cells,
        int originX,
        int originY,
        int expectedFrame,
        bool flippedX = false)
    {
        var color1 = NesUnderTest.Instance.ExpectedSpriteColor(Color1.R, Color1.G, Color1.B);
        var color2 = NesUnderTest.Instance.ExpectedSpriteColor(Color2.R, Color2.G, Color2.B);
        var color3 = NesUnderTest.Instance.ExpectedSpriteColor(Color3.R, Color3.G, Color3.B);

        // When flippedX, the top-left authored quadrant moves to originX + 8 with FlipX toggled.
        var cellX = flippedX ? originX + 8 : originX;
        var topLeftCell = Assert.Single(cells, c => c.X == cellX && c.Y == originY);

        int SampleAuthored(int ax, int ay)
        {
            var localX = flippedX ? 7 - ax : ax;
            return run.SpritePixelColor(topLeftCell, localX, ay);
        }

        Assert.Equal(color3, SampleAuthored(0, 0));
        Assert.Equal(color1, SampleAuthored(7, 0));
        var decoded = 0;
        for (var bit = 0; bit < 6; bit++)
        {
            var px = SampleAuthored(bit + 1, 0);
            Assert.True(px == color1 || px == color2, $"Unexpected hero pixel color {px} at bit {bit} for frame {expectedFrame}.");
            if (px == color2)
            {
                decoded |= 1 << bit;
            }
        }

        Assert.Equal(expectedFrame, decoded);
    }

    private static void WriteDistinctFrames(string path, int frameCount, int seed, (byte R, byte G, byte B) accent)
    {
        TestSprite.Write(path, 16, 16, frameCount, (x, y) =>
        {
            var f = x / 16;
            var lx = x % 16;
            var qx = lx % 8;
            var qy = y % 8;
            var q = (y / 8) * 2 + (lx / 8);
            var id = seed + (f * 4) + q + 1;
            if (qy == 0)
            {
                return qx == 0 ? accent : (((id >> (qx - 1)) & 1) != 0 ? Color1 : accent);
            }

            if (qy == 1)
            {
                return qx == 0 ? Color3 : (((id >> (qx + 6)) & 1) != 0 ? Color3 : Color1);
            }

            return qy == 2 && qx < 3 ? accent : null;
        });
    }

    private static string SingleLayerMapJson(string tilesetImage, params (string Type, int X, int Y)[] spawns)
    {
        var data = string.Join(",", Enumerable.Repeat(1, 32 * 30));
        var objects = string.Join(",", spawns.Select((s, index) =>
            $$"""{"id":{{index + 1}},"name":"{{s.Type.ToLowerInvariant()}}","type":"{{s.Type}}","x":{{s.X}},"y":{{s.Y}},"width":16,"height":16,"rotation":0,"visible":true}"""));
        return $$"""
            {
              "compressionlevel": -1,
              "height": 30,
              "infinite": false,
              "layers": [
                { "data": [{{data}}], "height": 30, "id": 1, "name": "scene", "opacity": 1, "type": "tilelayer", "visible": true, "width": 32, "x": 0, "y": 0 },
                { "draworder": "topdown", "id": 2, "name": "foes", "objects": [{{objects}}], "opacity": 1, "type": "objectgroup", "visible": true, "x": 0, "y": 0 }
              ],
              "nextlayerid": 3,
              "nextobjectid": {{spawns.Length + 1}},
              "orientation": "orthogonal",
              "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
              "renderorder": "right-down",
              "tiledversion": "1.10.2",
              "tileheight": 8,
              "tilesets": [
                { "columns": 1, "firstgid": 1, "image": "{{tilesetImage}}", "imageheight": 8, "imagewidth": 8, "margin": 0, "name": "tiles", "spacing": 0, "tilecount": 1, "tileheight": 8, "tilewidth": 8 }
              ],
              "tilewidth": 8,
              "type": "map",
              "version": "1.10",
              "width": 32
            }
            """;
    }

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-nes-paged-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
