namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.Portable2D.GameBoy;
using System.Text.Json;
using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.GameBoy;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Game Boy double-buffered VBlank paged sprite assets (#4586, roadmap #4565): automatic promotion of large
/// single-owner and bounded multi-instance actors (including under split-VRAM background headroom), double-buffered VBlank copy at the end of
/// ADR 0017's order (MBC1 banked and ROM-only inline), &lt;= 2 displayed-frame latency stationary and during diagonal
/// scrolling, ping-pong buffer reuse, frame-local sheets, multiple paged assets, out-of-range hiding, and
/// multi-instance overflow diagnostics.
/// </summary>
public sealed class GameBoyPagedSpritesTests
{
    private static readonly (byte R, byte G, byte B) ShadeLight = (255, 255, 255);
    private static readonly (byte R, byte G, byte B) ShadeMid = (170, 170, 170);
    private static readonly (byte R, byte G, byte B) ShadeDark = (0, 0, 0);

    [Fact]
    public void When_only_inline_map_data_spills_the_draw_stays_in_bank_zero_with_its_lists()
    {
        var directory = TestRepository.Directory("samples/audio-mixed-load");
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            File.ReadAllText(Path.Combine(directory, "src/main.rcs")), directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);

        GameBoyBankCrossing.AssertProgramBanks(build, switchableBanks: 1);
        Assert.Contains(build.Report.Segments, segment => segment.Bank == 1 && segment.Owner == "read-only:tilemap");
        Assert.DoesNotContain(build.Report.Segments, segment => segment.Bank > 0 && segment.Owner == "program");
    }

    private static (string Source, string Directory) BankedDraws()
    {
        var directory = TestTemp.NewDirectory("banked-draws").FullName;
        WriteSignedHeroFrames(Path.Combine(directory, "hero.aseprite"), 64);
        TestSprite.Write(Path.Combine(directory, "badge.aseprite"), 16, 16, 1,
            (x, _) => x < 8 ? ShadeDark : ShadeLight, box: (8, 8, 8, 8));
        return ("""
            import RetroSharp.Portable2D;

            SpriteAsset Hero = Sprite.Asset("hero.aseprite");
            SpriteAsset Badge = Sprite.Asset("badge.aseprite");

            void Main()
            {
                Video.Init();
                u8 frame = 0;
                while (true)
                {
                    Sprite.Draw(Badge, 24, 24, 0);
                    Sprite.Draw(Hero, 48, 48, frame, flipX: frame != 0, paletteSlot: 0);
                    Sprite.Draw(Badge, 100, 96, 0, flipX: true, paletteSlot: 0);
                    Video.WaitVBlank();
                    frame = 37;
                }
            }
            """, directory);
    }

    [Fact]
    public void Banked_tiles_alone_do_not_move_the_sprite_lists_out_of_bank_zero()
    {
        var (source, directory) = BankedDraws();
        var build = GameBoyBankCrossing.Compile(source, GameBoyBankCrossing.Mbc1, directory);
        GameBoyBankCrossing.AssertDataBankedApartFromProgram(build, "read-only:paged_sprite_0_chunk_0");
        Assert.Equal(0, build.Report.ProgramPlacement!.SwitchableProgramBanks);
    }

    [Fact]
    public void Draws_from_different_banks_show_flipped_paged_and_signed_pieces_without_room_in_bank_zero()
    {
        var (source, directory) = BankedDraws();
        var capacity = GameBoyBankCrossing.MainInBank1 with { SwitchableBankProgramBytes = 112 };
        var first = GameBoyBankCrossing.Compile(source, capacity, directory);
        var resident = first.Report.ProgramPlacement!.FixedResidentBytes!.Value;
        var build = GameBoyBankCrossing.Compile(source, capacity with { MainStartsInSwitchableBank = false, FixedBankProgramBytes = resident + 6 }, directory);
        var lists = Assert.Single(build.Report.CodeOwners, owner => owner.Owner == "sprite piece lists");
        Assert.True(lists.Bank > 0 && lists.Length > 6, "The lists must exceed the space left in bank 0.");
        var draws = build.Report.CodeOwners.Where(owner => owner.Owner is "sprite_draw" or "sprite_draw_signed").ToArray();
        Assert.All(draws, owner => Assert.Null(owner.Bank));
        Assert.Equal("paged", build.Report.ExtensionSections.Sprites().Assets.Single(a => a.Name == "Hero").Residency);

        var run = GameBoyUnderTest.Instance.Run(GameBoyUnderTest.Of(build));
        var cpu = GameBoyUnderTest.Cpu(run);
        cpu.EnforceProgramBankCoherence = true;
        var callers = new HashSet<byte>();
        cpu.OnStep = step =>
        {
            if (draws.Any(draw => draw.Address == step.ProgramCounter)) callers.Add(step.RomBank);
        };
        run.RunFrames(20);
        Assert.True(callers.Count >= 2, "The draws no longer run from different banks.");

        var cells = run.ShownSprites.ToArray();
        Assert.Equal(37, DecodeSignedHeroFrame(run, cells, 48, 48));
        Assert.Equal(new[]
        {
            (16, 16, false), (16, 24, false), (24, 16, false), (24, 24, false),
            (48, 48, true), (48, 56, true), (56, 48, true), (56, 56, true),
            (100, 88, true), (100, 96, true), (108, 88, true), (108, 96, true),
        },
            cells.Select(c => (c.X, c.Y, c.FlipX)).Order().ToArray());
        Assert.Equal(0, run.Resets);
        run.AssertVideoSafe();
    }

    [Fact]
    public void Sprite_lists_larger_than_one_bank_report_their_size_and_remedy()
    {
        var (source, directory) = BankedDraws();
        var capacity = GameBoyBankCrossing.MainInBank1 with { SwitchableBankProgramBytes = 64 };
        var error = Assert.Throws<CapacityExceededException>(
            () => GameBoyBankCrossing.Compile(source, capacity, directory));
        Assert.Equal("sprite piece lists", error.Resource);
        Assert.True(error.Requested > error.Capacity);
        Assert.Contains("frames", error.Message);
    }

    [Fact]
    public void Multi_scene_64_frame_paged_hero_pages_cleanly_within_2_frames_reuses_ping_pong_buffer_and_keeps_resident_and_scene_sprites_intact()
    {
        var directory = CreateTempDirectory();
        try
        {
            // 200 distinct background tiles (forcing split VRAM with MaxSplitPeakTiles = 183),
            // 64-frame 16x16 Hero (256 tiles), 20 resident Coin tiles, 40 scene tiles per room.
            WriteDistinctBackgroundTileset(Path.Combine(directory, "bg.png"), tileCount: 200);
            WriteSignedHeroFrames(Path.Combine(directory, "hero.aseprite"), frameCount: 64);
            WriteDistinctFrames(Path.Combine(directory, "coin.aseprite"), frameCount: 5, seed: 500);
            WriteDistinctFrames(Path.Combine(directory, "foe_a.aseprite"), frameCount: 10, seed: 700);
            WriteDistinctFrames(Path.Combine(directory, "foe_b.aseprite"), frameCount: 10, seed: 900);
            File.WriteAllText(Path.Combine(directory, "room_a.tmj"), SingleLayerMapJson("bg.png", 200, 20, 18, ("FoeA", 112, 48)));
            File.WriteAllText(Path.Combine(directory, "room_b.tmj"), SingleLayerMapJson("bg.png", 200, 20, 18, ("FoeB", 112, 48)));

            // Holds each selected hero frame for 4 ticks so we can observe exact latency, coherence,
            // ping-pong reuse (between frames 10 and 11), and scene switch across RoomA -> RoomB.
            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset RoomA = Scene.Load("room_a.tmj");
                SceneAsset RoomB = Scene.Load("room_b.tmj");
                SpriteAsset HeroArt = Sprite.Asset("hero.aseprite");
                SpriteAsset CoinArt = Sprite.Asset("coin.aseprite");
                SpriteAsset FoeAArt = Sprite.Asset("foe_a.aseprite");
                SpriteAsset FoeBArt = Sprite.Asset("foe_b.aseprite");

                struct FoeA : IActor { i16 x; i16 y; bool live; u8 f; pure bool IsActive() => live; pure i16 X() => x; pure i16 Y() => y; void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; } void Draw(i16 sx, i16 sy) { Sprite.Draw(FoeAArt, sx, sy, f, paletteSlot: 1); } }
                struct FoeB : IActor { i16 x; i16 y; bool live; u8 f; pure bool IsActive() => live; pure i16 X() => x; pure i16 Y() => y; void Spawn(i16 sx, i16 sy) { x = sx; y = sy; live = true; } void Draw(i16 sx, i16 sy) { Sprite.Draw(FoeBArt, sx, sy, f, paletteSlot: 1); } }
                union Foe(FoeA, FoeB) : IActor;

                struct PagedAdventure : IGame
                {
                    ActorSlots<Foe, 2> foes;
                    u8 step;
                    u8 hold;
                    u8 heroFrame;
                    u8 switched;

                    void Start()
                    {
                        Scene.Activate(RoomA);
                        step = 0;
                        hold = 0;
                        heroFrame = 0;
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

                        hold = hold + 1;
                        if (hold >= 4)
                        {
                            hold = 0;
                            step = step + 1;
                            if (step == 1) { heroFrame = 1; }
                            else if (step == 2) { heroFrame = 10; }
                            else if (step == 3) { heroFrame = 11; }
                            else if (step == 4) { heroFrame = 10; } // ping-pong back to 10 (in other buffer!)
                            else if (step == 5) { heroFrame = 11; } // ping-pong back to 11 (in other buffer!)
                            else if (step == 6) { heroFrame = 31; }
                            else if (step == 7 && switched == 0)
                            {
                                switched = 1;
                                heroFrame = 32;
                                Scene.Activate(RoomB);
                            }
                            else if (step == 8) { heroFrame = 63; }
                            else if (step == 9) { heroFrame = 64; } // out-of-range -> hidden
                            else if (step == 10) { heroFrame = 63; } // still resident after out-of-range
                        }
                    }

                    void Draw()
                    {
                        Sprite.Draw(HeroArt, 32, 48, heroFrame, paletteSlot: 0);
                        Sprite.Draw(CoinArt, 72, 48, 0, paletteSlot: 0);
                        foes.Draw(0, 0);
                    }
                }

                void Main()
                {
                    PagedAdventure game;
                    Game.Run(ref game);
                }
                """;

            var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(source, directory, null, null, null);
            Assert.True(Portable2DGameBoySpritePatterns.Of(program.ObjectPatterns).TilePlan.HasPagedAssets);
            Assert.Equal(0, program.BackgroundTiles.Skip);
            var pagedHero = Assert.Single(Portable2DGameBoySpritePatterns.Of(program.ObjectPatterns).TilePlan.PagedAssets);
            Assert.Equal(4, pagedHero.SlotTiles);
            Assert.Equal(256, pagedHero.StoredTileCount);

            var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
            var sprites = result.Report.ExtensionSections.Sprites();
            Assert.Equal("paged", sprites.Assets.Single(a => a.Name == "HeroArt").Residency);
            Assert.Equal("resident", sprites.Assets.Single(a => a.Name == "CoinArt").Residency);
            Assert.Equal(8, sprites.PagedBufferTiles);
            Assert.Contains(
                result.Report.ReadOnlyDataPlan.Entries,
                e => e.Label.StartsWith("paged_sprite_0_chunk_", StringComparison.Ordinal));

            var build = GameBoyUnderTest.Of(result);
            var run = GameBoyUnderTest.Instance.Run(build);
            var cpu = GameBoyUnderTest.Cpu(run);

            var observed = new HashSet<int>();
            var maxLatency = 0;
            var requestedFrame = -1;
            var requestedStep = -1;
            var framesSinceRequest = 0;
            var pendingRequest = false;
            var sawPingPongZeroWriteSwap = false;
            var sawOutOfRangeHidden = false;
            var sawCoin = false;
            var sawFoeA = false;
            var sawFoeB = false;
            var prevVramWriteCount = cpu.VramWrites.Count;

            for (var frame = 1; frame <= 120; frame++)
            {
                cpu.RunPhysicalFrame();
                if (cpu.OamDmaTransfers.Count == 0 || !run.DisplayOn)
                {
                    continue;
                }

                var currentStep = run.Byte("game.step");
                var currentHeroFrame = run.Byte("game.heroFrame");
                var currentSwitched = run.Byte("game.switched");
                var vramDelta = cpu.VramWrites.Skip(prevVramWriteCount)
                    .Count(write => write.LcdEnabled && write.Address >= 0x8000 && write.Address < 0x9000);
                prevVramWriteCount = cpu.VramWrites.Count;

                if (currentHeroFrame != requestedFrame)
                {
                    if (pendingRequest && framesSinceRequest > 2 && requestedStep != 7)
                    {
                        Assert.Fail($"Requested hero frame {requestedFrame} (step {requestedStep}) was never shown within 2 displayed frames (waited {framesSinceRequest}).");
                    }

                    requestedFrame = currentHeroFrame;
                    requestedStep = currentStep;
                    framesSinceRequest = 0;
                    pendingRequest = currentHeroFrame < 64 && currentStep > 0;
                }
                else
                {
                    framesSinceRequest++;
                }

                var cells = run.ShownSprites;
                var heroCells = cells.Where(c => c.X is >= 32 and < 48 && c.Y is >= 48 and < 64).ToArray();
                if (currentHeroFrame >= 64)
                {
                    if (heroCells.Length == 0)
                    {
                        sawOutOfRangeHidden = true;
                    }

                    continue;
                }

                if (heroCells.Length > 0)
                {
                    // Every displayed hero frame must decode cleanly to ONE coherent frame (0 tearing).
                    var decoded = DecodeSignedHeroFrame(run, heroCells, 32, 48);
                    Assert.True(decoded >= 0, $"Frame {frame}: hero sprite showed torn or corrupted pixels.");
                    observed.Add(decoded);

                    if (pendingRequest && decoded == requestedFrame)
                    {
                        // Do not penalize the scene-activation display-off transition frame itself.
                        if (currentStep != 7)
                        {
                            maxLatency = Math.Max(maxLatency, framesSinceRequest);
                        }

                        if (currentStep is 4 or 5 && framesSinceRequest <= 1 && vramDelta == 0)
                        {
                            sawPingPongZeroWriteSwap = true;
                        }

                        pendingRequest = false;
                    }
                }

                // Resident coin and active scene enemy stay intact with non-blank tile data.
                var coinCells = cells.Where(c => c.X is >= 72 and < 88 && c.Y is >= 48 and < 64).ToArray();
                if (coinCells.Length > 0)
                {
                    Assert.All(coinCells, cell => Assert.Contains(run.SpritePatternBytes(cell.Tile), b => b != 0));
                    sawCoin = true;
                }

                if (cells.Any(c => c.X == 112 && c.Y == 48))
                {
                    if (currentSwitched == 0) sawFoeA = true;
                    else sawFoeB = true;
                }
            }

            if (pendingRequest && framesSinceRequest > 2 && requestedStep != 7)
            {
                Assert.Fail($"Final requested hero frame {requestedFrame} (step {requestedStep}) was never shown within 2 displayed frames (waited {framesSinceRequest}).");
            }

            Assert.True(maxLatency <= 2, $"Stationary paged hero frame latency was {maxLatency} displayed frames (expected <= 2).");
            Assert.True(sawPingPongZeroWriteSwap, "Expected ping-pong between frames 10 and 11 to swap immediately from other buffer with 0 VRAM writes.");
            Assert.True(sawOutOfRangeHidden, "Expected out-of-range frame 64 to hide the paged hero sprite.");
            Assert.True(sawCoin, "Expected resident CoinArt to remain rendered alongside paged HeroArt.");
            foreach (var expected in new[] { 0, 1, 10, 11, 31, 32, 63 })
            {
                Assert.Contains(expected, observed);
            }

            Assert.True(sawFoeA && sawFoeB, "Expected both RoomA and RoomB scene enemies to render alongside paged HeroArt.");
            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void One_sheet_in_a_counted_loop_keeps_independent_frames_and_leaves_resident_tiles_intact()
    {
        var directory = CreateTempDirectory();
        try
        {
            WriteSignedHeroFrames(Path.Combine(directory, "swarm.aseprite"), 64);
            WriteSignedHeroFrames(Path.Combine(directory, "badge.aseprite"), 1, assetTag: 1);
            const string source = """
                import RetroSharp.Portable2D;

                SpriteAsset Swarm = Sprite.Asset("swarm.aseprite");
                SpriteAsset Badge = Sprite.Asset("badge.aseprite");

                void Main()
                {
                    Video.Init();
                    u8 tick = 0;
                    u8 pose = 5;
                    while (true)
                    {
                        if (tick == 12) { pose = 20; }
                        for (u8 i in 0..3)
                        {
                            if (tick < 12 || i != 1)
                            {
                                Sprite.Draw(Swarm, 16 + i * 32, 32, i + pose);
                            }
                        }
                        Sprite.Draw(Badge, 112, 32, 0);
                        tick += 1;
                        Video.WaitVBlank();
                    }
                }
                """;

            var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
            Assert.Equal(24, result.Report.ExtensionSections.Sprites().PagedBufferTiles);
            var run = GameBoyUnderTest.Instance.Run(GameBoyUnderTest.Of(result));
            var cpu = GameBoyUnderTest.Cpu(run);
            int Frame(int x, int tag = 0) => DecodeSignedHeroFrame(run, run.ShownSprites.ToArray(), x, 32, tag);

            for (var i = 0; i < 10; i++) cpu.RunPhysicalFrame();
            Assert.Equal(5, Frame(16));
            Assert.Equal(6, Frame(48));
            Assert.Equal(7, Frame(80));
            Assert.Equal(0, Frame(112, 1));
            for (var i = 0; i < 14; i++) cpu.RunPhysicalFrame();
            Assert.Equal(20, Frame(16));
            Assert.Equal(22, Frame(80));
            Assert.Equal(0, Frame(112, 1));
            run.AssertVideoSafe();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Continuous_frame_requests_keep_every_paged_instance_animating()
    {
        var directory = CreateTempDirectory();
        try
        {
            WriteSignedHeroFrames(Path.Combine(directory, "swarm.aseprite"), 64);
            // The swarm fills all 256 tiles on its own. Leave room for a resident sprite.
            WriteSignedHeroFrames(Path.Combine(directory, "badge.aseprite"), 1, assetTag: 1);
            const string source = """
                import RetroSharp.Portable2D;

                SpriteAsset Swarm = Sprite.Asset("swarm.aseprite");
                SpriteAsset Badge = Sprite.Asset("badge.aseprite");

                void Main()
                {
                    Video.Init();
                    u8 tick = 0;
                    while (true)
                    {
                        for (u8 i in 0..4)
                        {
                            Sprite.Draw(Swarm, 32, 16 + i * 28, tick + i);
                        }
                        Sprite.Draw(Badge, 112, 32, 0);
                        tick = (tick + 1) & 63;
                        Video.WaitVBlank();
                    }
                }
                """;

            var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
            Assert.Equal(32, result.Report.ExtensionSections.Sprites().PagedBufferTiles);
            var run = GameBoyUnderTest.Instance.Run(GameBoyUnderTest.Of(result));
            var cpu = GameBoyUnderTest.Cpu(run);
            for (var i = 0; i < 16; i++) cpu.RunPhysicalFrame();
            var frames = Enumerable.Range(0, 4).Select(_ => new HashSet<int>()).ToArray();
            for (var i = 0; i < 24; i++)
            {
                cpu.RunPhysicalFrame();
                var cells = run.ShownSprites.ToArray();
                for (var slot = 0; slot < frames.Length; slot++)
                {
                    var frame = DecodeSignedHeroFrame(run, cells, 32, 16 + slot * 28);
                    Assert.InRange(frame, 0, 63);
                    frames[slot].Add(frame);
                }
            }

            Assert.All(frames, seen => Assert.True(seen.Count > 1));
            run.AssertVideoSafe();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Loop_exceeding_six_paged_slots_reports_the_instance_limit()
    {
        var directory = CreateTempDirectory();
        try
        {
            TestPng.Write(Path.Combine(directory, "bg.png"), 8, 8, (_, _) => ((byte)240, (byte)240, (byte)240));
            WriteDistinctFrames(Path.Combine(directory, "swarm.aseprite"), frameCount: 65, seed: 1); // 260 tiles > 256
            File.WriteAllText(Path.Combine(directory, "room.tmj"), SingleLayerMapJson("bg.png", 1, 20, 18));

            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset Room = Scene.Load("room.tmj");
                SpriteAsset Swarm = Sprite.Asset("swarm.aseprite");

                struct SwarmGame : IGame
                {
                    u8 f;
                    void Start() { }
                    void Update() { f = (f + 1) & 63; }
                    void Draw()
                    {
                        for (u8 i in 0..7)
                        {
                            Sprite.Draw(Swarm, 32, i * 18, f);
                        }
                    }
                }

                void Main()
                {
                    SwarmGame game;
                    Game.Run(ref game);
                }
                """;

            var ex = Assert.Throws<CompilerDiagnosticException>(() => GameBoyUnderTest.Instance.Build(source, directory));
            Assert.Contains("Cannot page 'Swarm'", ex.Message, StringComparison.Ordinal);
            Assert.Contains("up to 7 times per frame", ex.Message, StringComparison.Ordinal);
            Assert.Contains("at most 6 concurrent instances", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Diagonal_4px_packed_camera_scroll_shows_paged_hero_frame_changes_within_2_displayed_frames_and_stays_video_safe()
    {
        var directory = CreateTempDirectory();
        try
        {
            // Wide + tall 48x40 map forces the packed camera runtime (exceeds 32-row byte-map limit) so diagonal
            // (4, 4) scrolling alternates C and R VBlanks exactly as in ADR 0017.
            WriteDistinctBackgroundTileset(Path.Combine(directory, "bg.png"), tileCount: 40);
            WriteSignedHeroFrames(Path.Combine(directory, "hero.aseprite"), frameCount: 64); // 256 tiles -> paged
            WriteDistinctFrames(Path.Combine(directory, "coin.aseprite"), frameCount: 4, seed: 500); // 16 tiles resident (>256 total)
            File.WriteAllText(Path.Combine(directory, "world.tmj"), SingleLayerMapJson("bg.png", 40, 48, 40));

            const string source = """
                import RetroSharp.Portable2D;

                SpriteAsset HeroArt = Sprite.Asset("hero.aseprite");
                SpriteAsset CoinArt = Sprite.Asset("coin.aseprite");

                void Main()
                {
                    Video.Init();
                    Scene.Load("world.tmj");
                    Camera.Init(48, 0, 40);
                    i16 camX = 0;
                    i16 camY = 0;
                    u8 heroFrame = 0;
                    u8 hold = 0;
                    while (true)
                    {
                        if (camX < 200) { camX = camX + 4; }
                        if (camY < 160) { camY = camY + 4; }
                        Camera.SetPosition(camX, camY);
                        Camera.Apply();
                        hold = hold + 1;
                        if (hold >= 5)
                        {
                            hold = 0;
                            if (heroFrame < 63) { heroFrame = heroFrame + 1; }
                        }
                        Sprite.Draw(HeroArt, 48, 48, heroFrame, paletteSlot: 0);
                        Sprite.Draw(CoinArt, 112, 48, 0, paletteSlot: 0);
                        Video.WaitVBlank();
                    }
                }
                """;

            var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
            Assert.Contains(result.Report.ExtensionSections.Sprites().Assets, a => a.Name == "HeroArt" && a.Residency == "paged");
            Assert.Contains(result.Report.CodeSymbols, s => s.Name == "packed_camera_commit");

            var build = GameBoyUnderTest.Of(result);
            var run = GameBoyUnderTest.Instance.Run(build);
            var cpu = GameBoyUnderTest.Cpu(run);

            var observed = new HashSet<int>();
            var maxLatency = 0;
            var requestedFrame = -1;
            var framesSinceRequest = 0;
            var pendingRequest = false;
            var distinctScrollX = new HashSet<int>();
            var distinctScrollY = new HashSet<int>();

            for (var frame = 1; frame <= 80; frame++)
            {
                cpu.RunPhysicalFrame();
                if (cpu.OamDmaTransfers.Count == 0 || !run.DisplayOn)
                {
                    continue;
                }

                distinctScrollX.Add(run.ShownScrollX);
                distinctScrollY.Add(run.ShownScrollY);
                var currentHeroFrame = run.Byte("heroFrame");
                if (currentHeroFrame != requestedFrame)
                {
                    if (pendingRequest && framesSinceRequest > 2)
                    {
                        Assert.Fail($"Diagonal scroll: requested hero frame {requestedFrame} was never shown within 2 displayed frames (waited {framesSinceRequest}).");
                    }

                    requestedFrame = currentHeroFrame;
                    framesSinceRequest = 0;
                    pendingRequest = currentHeroFrame > 0;
                }
                else
                {
                    framesSinceRequest++;
                }

                var heroCells = run.ShownSprites.Where(c => c.X is >= 48 and < 64 && c.Y is >= 48 and < 64).ToArray();
                if (heroCells.Length > 0)
                {
                    var decoded = DecodeSignedHeroFrame(run, heroCells, 48, 48);
                    Assert.True(decoded >= 0, $"Frame {frame}: hero sprite tore during diagonal scroll.");
                    observed.Add(decoded);
                    if (pendingRequest && decoded == requestedFrame)
                    {
                        maxLatency = Math.Max(maxLatency, framesSinceRequest);
                        pendingRequest = false;
                    }
                }
            }

            if (pendingRequest && framesSinceRequest > 2)
            {
                Assert.Fail($"Diagonal scroll: final requested hero frame {requestedFrame} was never shown within 2 displayed frames (waited {framesSinceRequest}).");
            }

            Assert.True(distinctScrollX.Count >= 20 && distinctScrollY.Count >= 20, "Diagonal scroll did not advance both camera axes.");
            Assert.True(observed.Count >= 8, $"Expected >= 8 distinct paged hero frames during diagonal scroll, saw {observed.Count}.");
            Assert.True(maxLatency <= 2, $"Diagonal-scroll paged hero latency was {maxLatency} displayed frames (expected <= 2).");
            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Rom_only_inline_paged_hero_supports_runtime_flip_and_keeps_in_flight_loads_tear_free()
    {
        var directory = CreateTempDirectory();
        try
        {
            // Small single-scene program fits in 32 KiB ROM-only (inline paged sprite data, no MBC1 bank switch).
            TestPng.Write(Path.Combine(directory, "bg.png"), 8, 8, (_, _) => ((byte)240, (byte)240, (byte)240));
            WriteSignedHeroFrames(Path.Combine(directory, "hero.aseprite"), frameCount: 64); // 256 tiles (4 KiB)
            WriteDistinctFrames(Path.Combine(directory, "coin.aseprite"), frameCount: 4, seed: 500); // 16 tiles (>256 total)
            File.WriteAllText(Path.Combine(directory, "room.tmj"), SingleLayerMapJson("bg.png", 1, 20, 18));

            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset Room = Scene.Load("room.tmj");
                SpriteAsset HeroArt = Sprite.Asset("hero.aseprite");
                SpriteAsset CoinArt = Sprite.Asset("coin.aseprite");

                struct InlineGame : IGame
                {
                    u8 heroFrame;
                    u8 flipX;
                    u8 tick;
                    void Start() { heroFrame = 0; flipX = 0; tick = 0; }
                    void Update()
                    {
                        tick = tick + 1;
                        if (tick == 4) { heroFrame = 5; flipX = 1; }
                        else if (tick == 8) { heroFrame = 12; flipX = 0; }
                        else if (tick == 12) { heroFrame = 63; flipX = 1; }
                    }
                    void Draw()
                    {
                        Sprite.Draw(HeroArt, 32, 48, heroFrame, flipX: flipX != 0, paletteSlot: 0);
                        Sprite.Draw(CoinArt, 80, 48, 0, paletteSlot: 0);
                    }
                }

                void Main()
                {
                    InlineGame game;
                    Game.Run(ref game);
                }
                """;

            var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
            Assert.Equal("gb-rom-only-current", result.Report.SelectedProfile);
            Assert.Equal("paged", result.Report.ExtensionSections.Sprites().Assets.Single(a => a.Name == "HeroArt").Residency);
            Assert.Contains(result.Report.Segments, segment => segment.Owner == "paged-sprite:HeroArt"); // the report names the asset its frames fill

            var build = GameBoyUnderTest.Of(result);
            var run = GameBoyUnderTest.Instance.Run(build);
            var cpu = GameBoyUnderTest.Cpu(run);

            var observed = new HashSet<(int Frame, bool Flipped)>();
            for (var frame = 1; frame <= 24; frame++)
            {
                cpu.RunPhysicalFrame();
                if (cpu.OamDmaTransfers.Count == 0) continue;
                var heroCells = run.ShownSprites.Where(c => c.X is >= 32 and < 48 && c.Y is >= 48 and < 64).ToArray();
                if (heroCells.Length == 0) continue;

                var flipped = heroCells.All(c => c.FlipX);
                Assert.True(flipped || heroCells.All(c => !c.FlipX), "FlipX disagreed across hero pieces.");
                var decoded = DecodeSignedHeroFrame(run, heroCells, 32, 48);
                Assert.True(decoded >= 0, $"Frame {frame}: inline paged hero tore.");
                observed.Add((decoded, flipped));
            }

            Assert.Contains((0, false), observed);
            Assert.Contains((5, true), observed);
            Assert.Contains((12, false), observed);
            Assert.Contains((63, true), observed);
            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Multiple_paged_assets_including_frame_local_with_empty_frame_handoff_cursor_and_render_coherently()
    {
        var directory = CreateTempDirectory();
        try
        {
            TestPng.Write(Path.Combine(directory, "bg.png"), 8, 8, (_, _) => ((byte)240, (byte)240, (byte)240));
            WriteSignedHeroFrames(Path.Combine(directory, "hero.aseprite"), frameCount: 64, assetTag: 0); // 256 tiles -> paged #0
            // Frame-local boss sheet (assetTag: 1, 65 frames -> 254 tiles -> paged #1): frame 0 has 1 occupied 8x16 column,
            // frame 1 has 0 opaque pixels (empty frame!), frames 2..64 have both 8x16 columns.
            WriteFrameLocalBossSheet(Path.Combine(directory, "boss.aseprite"), frameCount: 65, assetTag: 1);
            // Third paged asset (assetTag: 2, 62 frames -> 248 tiles -> paged #2) sits after Boss in promotion order,
            // proving multi-asset cursor handoff skips past Boss's 0-tile immediate commit (CursorRemain == 0) to arm Ally.
            WriteSignedHeroFrames(Path.Combine(directory, "ally.aseprite"), frameCount: 62, assetTag: 2); // 248 tiles -> paged #2
            File.WriteAllText(Path.Combine(directory, "room.tmj"), SingleLayerMapJson("bg.png", 1, 20, 18));

            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset Room = Scene.Load("room.tmj");
                SpriteAsset HeroArt = Sprite.Asset("hero.aseprite");
                SpriteAsset BossArt = Sprite.Asset("boss.aseprite");
                SpriteAsset AllyArt = Sprite.Asset("ally.aseprite");

                struct MultiPagedGame : IGame
                {
                    u8 heroFrame;
                    u8 bossFrame;
                    u8 allyFrame;
                    u8 tick;
                    void Start() { heroFrame = 0; bossFrame = 0; allyFrame = 0; tick = 0; }
                    void Update()
                    {
                        tick = tick + 1;
                        if (tick == 6) { heroFrame = 10; bossFrame = 2; allyFrame = 5; }       // all 3 miss -> cursor handoff!
                        else if (tick == 14) { heroFrame = 20; bossFrame = 63; allyFrame = 12; }
                        else if (tick == 22) { heroFrame = 63; bossFrame = 1; allyFrame = 61; } // boss queues 0-tile empty frame while hero owns cursor -> scan must continue past boss to arm ally without deadlocking!
                    }
                    void Draw()
                    {
                        Sprite.Draw(HeroArt, 16, 48, heroFrame, paletteSlot: 0);
                        Sprite.Draw(BossArt, 64, 48, bossFrame, paletteSlot: 0);
                        Sprite.Draw(AllyArt, 112, 48, allyFrame, paletteSlot: 0);
                    }
                }

                void Main()
                {
                    MultiPagedGame game;
                    Game.Run(ref game);
                }
                """;

            var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
            var sprites = result.Report.ExtensionSections.Sprites();
            Assert.Equal("paged", sprites.Assets.Single(a => a.Name == "HeroArt").Residency);
            Assert.Equal("paged", sprites.Assets.Single(a => a.Name == "BossArt").Residency);
            Assert.Equal("paged", sprites.Assets.Single(a => a.Name == "AllyArt").Residency);
            Assert.Equal(24, sprites.PagedBufferTiles);

            var build = GameBoyUnderTest.Of(result);
            var run = GameBoyUnderTest.Instance.Run(build);
            var cpu = GameBoyUnderTest.Cpu(run);

            var heroFrames = new HashSet<int>();
            var bossFrames = new HashSet<int>();
            var allyFrames = new HashSet<int>();
            var sawBossEmpty = false;
            var sawBossOnePiece = false;
            var sawBossTwoPieces = false;

            for (var frame = 1; frame <= 44; frame++)
            {
                cpu.RunPhysicalFrame();
                if (cpu.OamDmaTransfers.Count == 0) continue;

                var heroCells = run.ShownSprites.Where(c => c.X is >= 16 and < 32 && c.Y is >= 48 and < 64).ToArray();
                if (heroCells.Length > 0)
                {
                    var decoded = DecodeSignedHeroFrame(run, heroCells, 16, 48, expectedTag: 0);
                    Assert.True(decoded >= 0, $"Frame {frame}: hero tore or overlapped another paged buffer.");
                    heroFrames.Add(decoded);
                }

                var bossCells = run.ShownSprites.Where(c => c.X is >= 64 and < 80 && c.Y is >= 48 and < 64).ToArray();
                var bossCols = bossCells.Select(c => c.X).Distinct().Count();
                var currentBoss = run.Byte("game.bossFrame");
                if (bossCols == 0)
                {
                    if (currentBoss == 1) sawBossEmpty = true;
                }
                else
                {
                    var decodedBoss = DecodeSignedHeroFrame(run, bossCells, 64, 48, expectedTag: 1, requireRightColumn: bossCols == 2);
                    Assert.True(decodedBoss >= 0, $"Frame {frame}: boss tore or showed wrong asset buffer (cols={bossCols}).");
                    bossFrames.Add(decodedBoss);
                    if (decodedBoss == 0 && bossCols == 1) sawBossOnePiece = true;
                    if (decodedBoss is 2 or 63 && bossCols == 2) sawBossTwoPieces = true;
                }

                var allyCells = run.ShownSprites.Where(c => c.X is >= 112 and < 128 && c.Y is >= 48 and < 64).ToArray();
                if (allyCells.Length > 0)
                {
                    var decodedAlly = DecodeSignedHeroFrame(run, allyCells, 112, 48, expectedTag: 2);
                    Assert.True(decodedAlly >= 0, $"Frame {frame}: ally tore or overlapped another paged buffer.");
                    allyFrames.Add(decodedAlly);
                }
            }

            foreach (var f in new[] { 0, 10, 20, 63 })
            {
                Assert.Contains(f, heroFrames);
            }

            foreach (var f in new[] { 0, 2, 63 })
            {
                Assert.Contains(f, bossFrames);
            }

            foreach (var f in new[] { 0, 5, 12, 61 })
            {
                Assert.Contains(f, allyFrames);
            }

            Assert.True(sawBossOnePiece, "Expected frame-local Boss frame 0 to render with 1 8x16 piece.");
            Assert.True(sawBossEmpty, "Expected frame-local Boss empty frame 1 to hide cleanly with 0 pieces.");
            Assert.True(sawBossTwoPieces, "Expected frame-local Boss 2-piece frames to render with 2 8x16 pieces.");
            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Legacy_scene_load_statement_promotes_single_owner_hero_under_split_vram_without_glyphs_and_renders_cleanly()
    {
        var directory = CreateTempDirectory();
        try
        {
            // 170 background tiles + 50-frame 16x16 hero (200 sprite tiles) + 4-frame coin (16 tiles):
            // 216 sprite tiles leaves only 168 BG tiles in split mode, so Scene.Load("stage.tmj") triggers re-planning
            // after LoadFonts (0 fonts). After paging Hero to 8 buffer tiles (24 sprite tiles total), 171 + 24 <= 256
            // so UsesSplitVideoTileRegions becomes false and BuildTileData takes the non-split path.
            WriteDistinctBackgroundTileset(Path.Combine(directory, "bg.png"), tileCount: 170);
            WriteSignedHeroFrames(Path.Combine(directory, "hero.aseprite"), frameCount: 50);
            WriteDistinctFrames(Path.Combine(directory, "coin.aseprite"), frameCount: 4, seed: 500);
            File.WriteAllText(Path.Combine(directory, "stage.tmj"), SingleLayerMapJson("bg.png", 170, 20, 18));

            const string source = """
                import RetroSharp.Portable2D;

                SpriteAsset HeroArt = Sprite.Asset("hero.aseprite");
                SpriteAsset CoinArt = Sprite.Asset("coin.aseprite");

                void Main()
                {
                    Video.Init();
                    Scene.Load("stage.tmj");
                    u8 heroFrame = 0;
                    u8 tick = 0;
                    while (true)
                    {
                        Sprite.Draw(HeroArt, 32, 48, heroFrame, paletteSlot: 0);
                        Sprite.Draw(CoinArt, 80, 48, 0, paletteSlot: 0);
                        Video.WaitVBlank();
                        tick = tick + 1;
                        if (tick == 4) { heroFrame = 12; }
                        else if (tick == 8) { heroFrame = 49; }
                    }
                }
                """;

            var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(source, directory, null, null, null);
            Assert.False(program.UsesSplitVideoTileRegions, "Expected paging to bring total tiles below 256 and exercise non-split BuildTileData.");

            var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
            Assert.Equal("paged", result.Report.ExtensionSections.Sprites().Assets.Single(a => a.Name == "HeroArt").Residency);
            var build = GameBoyUnderTest.Of(result);
            var run = GameBoyUnderTest.Instance.Run(build);
            var cpu = GameBoyUnderTest.Cpu(run);

            var observed = new HashSet<int>();
            for (var frame = 1; frame <= 20; frame++)
            {
                cpu.RunPhysicalFrame();
                if (cpu.OamDmaTransfers.Count == 0) continue;
                var heroCells = run.ShownSprites.Where(c => c.X is >= 32 and < 48 && c.Y is >= 48 and < 64).ToArray();
                if (heroCells.Length == 0) continue;
                var decoded = DecodeSignedHeroFrame(run, heroCells, 32, 48);
                Assert.True(decoded >= 0, $"Frame {frame}: legacy Scene.Load paged hero tore.");
                observed.Add(decoded);
            }

            foreach (var f in new[] { 0, 12, 49 })
            {
                Assert.Contains(f, observed);
            }

            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Rapid_frame_changes_every_tick_stationary_and_every_2_ticks_during_diagonal_scroll_show_within_2_frames_without_tearing()
    {
        var directory = CreateTempDirectory();
        try
        {
            // 1) Stationary: heroFrame advances EVERY tick from boot (0, 1, 2, ..., 31).
            WriteDistinctBackgroundTileset(Path.Combine(directory, "bg.png"), tileCount: 40);
            WriteSignedHeroFrames(Path.Combine(directory, "hero.aseprite"), frameCount: 64);
            WriteDistinctFrames(Path.Combine(directory, "coin.aseprite"), frameCount: 4, seed: 500);
            File.WriteAllText(Path.Combine(directory, "world.tmj"), SingleLayerMapJson("bg.png", 40, 48, 40));

            const string everyTickSource = """
                import RetroSharp.Portable2D;

                SpriteAsset HeroArt = Sprite.Asset("hero.aseprite");
                SpriteAsset CoinArt = Sprite.Asset("coin.aseprite");

                void Main()
                {
                    Video.Init();
                    Scene.Load("world.tmj");
                    u8 heroFrame = 0;
                    u8 started = 0;
                    while (true)
                    {
                        if (started != 0 && heroFrame < 31) { heroFrame = heroFrame + 1; }
                        started = 1;
                        Sprite.Draw(HeroArt, 48, 48, heroFrame, paletteSlot: 0);
                        Sprite.Draw(CoinArt, 112, 48, 0, paletteSlot: 0);
                        Video.WaitVBlank();
                    }
                }
                """;

            var stationaryRun = GameBoyUnderTest.Instance.Run(GameBoyUnderTest.Instance.Build(everyTickSource, directory));
            var stationaryCpu = GameBoyUnderTest.Cpu(stationaryRun);
            var stationaryObserved = new HashSet<int>();
            var stationaryMaxLag = 0;
            var firstVisibleFrame = -1;
            var publishedCount = 0;

            for (var frame = 1; frame <= 36; frame++)
            {
                stationaryCpu.RunPhysicalFrame();
                if (stationaryCpu.OamDmaTransfers.Count == 0 || !stationaryRun.DisplayOn) continue;
                publishedCount++;
                var requested = stationaryRun.Byte("heroFrame");
                var heroCells = stationaryRun.ShownSprites.Where(c => c.X is >= 48 and < 64 && c.Y is >= 48 and < 64).ToArray();
                if (heroCells.Length == 0) continue;

                if (firstVisibleFrame < 0) firstVisibleFrame = publishedCount;
                var decoded = DecodeSignedHeroFrame(stationaryRun, heroCells, 48, 48);
                Assert.True(decoded >= 0, $"Stationary rapid frame {frame}: hero tore.");
                stationaryObserved.Add(decoded);
                var lag = requested - decoded;
                Assert.True(lag >= 0, $"Stationary rapid frame {frame}: shown frame {decoded} ahead of request {requested}.");
                stationaryMaxLag = Math.Max(stationaryMaxLag, lag);
            }

            Assert.True(firstVisibleFrame is > 0 and <= 3, $"Every-tick paged hero stayed hidden until published frame {firstVisibleFrame}.");
            Assert.True(stationaryObserved.Count >= 24, $"Expected >= 24 distinct frames during every-tick updates, saw {stationaryObserved.Count}.");
            Assert.True(stationaryMaxLag <= 2, $"Every-tick stationary lag was {stationaryMaxLag} frames (expected <= 2).");
            Assert.Equal(0, stationaryRun.Resets);
            stationaryRun.AssertVideoSafe();

            // 2) Diagonal (4, 4) packed camera scroll: heroFrame advances every 2 ticks while 4-tile loads span C+R VBlanks.
            const string diagonalRapidSource = """
                import RetroSharp.Portable2D;

                SpriteAsset HeroArt = Sprite.Asset("hero.aseprite");
                SpriteAsset CoinArt = Sprite.Asset("coin.aseprite");

                void Main()
                {
                    Video.Init();
                    Scene.Load("world.tmj");
                    Camera.Init(48, 0, 40);
                    i16 camX = 0;
                    i16 camY = 0;
                    u8 heroFrame = 0;
                    u8 hold = 0;
                    while (true)
                    {
                        if (camX < 200) { camX = camX + 4; }
                        if (camY < 160) { camY = camY + 4; }
                        Camera.SetPosition(camX, camY);
                        Camera.Apply();
                        hold = hold + 1;
                        if (hold >= 2)
                        {
                            hold = 0;
                            if (heroFrame < 31) { heroFrame = heroFrame + 1; }
                        }
                        Sprite.Draw(HeroArt, 48, 48, heroFrame, paletteSlot: 0);
                        Sprite.Draw(CoinArt, 112, 48, 0, paletteSlot: 0);
                        Video.WaitVBlank();
                    }
                }
                """;

            var diagRun = GameBoyUnderTest.Instance.Run(GameBoyUnderTest.Instance.Build(diagonalRapidSource, directory));
            var diagCpu = GameBoyUnderTest.Cpu(diagRun);
            var diagObserved = new HashSet<int>();
            var diagMaxDisplayedLag = 0;
            var requestFrameByValue = new Dictionary<int, int>();
            var diagPublished = 0;

            for (var frame = 1; frame <= 60; frame++)
            {
                diagCpu.RunPhysicalFrame();
                if (diagCpu.OamDmaTransfers.Count == 0 || !diagRun.DisplayOn) continue;
                diagPublished++;
                var requested = diagRun.Byte("heroFrame");
                requestFrameByValue.TryAdd(requested, diagPublished);

                var heroCells = diagRun.ShownSprites.Where(c => c.X is >= 48 and < 64 && c.Y is >= 48 and < 64).ToArray();
                if (heroCells.Length == 0) continue;
                var decoded = DecodeSignedHeroFrame(diagRun, heroCells, 48, 48);
                Assert.True(decoded >= 0, $"Diagonal rapid frame {frame}: hero tore while load was in flight.");
                if (diagObserved.Add(decoded) && requestFrameByValue.TryGetValue(decoded, out var reqAt))
                {
                    diagMaxDisplayedLag = Math.Max(diagMaxDisplayedLag, diagPublished - reqAt);
                }
            }

            Assert.True(diagObserved.Count >= 12, $"Expected >= 12 distinct frames during rapid diagonal scroll, saw {diagObserved.Count}.");
            Assert.True(diagMaxDisplayedLag <= 2, $"Diagonal rapid-change displayed latency was {diagMaxDisplayedLag} frames (expected <= 2).");
            Assert.Equal(0, diagRun.Resets);
            diagRun.AssertVideoSafe();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Banked_main_in_switchable_bank_restores_visible_bank_after_paged_sprite_uploads()
    {
        var directory = CreateTempDirectory();
        try
        {
            TestPng.Write(Path.Combine(directory, "bg.png"), 8, 8, (_, _) => ((byte)240, (byte)240, (byte)240));
            WriteSignedHeroFrames(Path.Combine(directory, "hero.aseprite"), frameCount: 64);
            WriteDistinctFrames(Path.Combine(directory, "coin.aseprite"), frameCount: 4, seed: 500);
            File.WriteAllText(Path.Combine(directory, "room.tmj"), SingleLayerMapJson("bg.png", 1, 20, 18));

            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset Room = Scene.Load("room.tmj");
                SpriteAsset HeroArt = Sprite.Asset("hero.aseprite");
                SpriteAsset CoinArt = Sprite.Asset("coin.aseprite");

                void Main()
                {
                    Video.Init();
                    u8 heroFrame = 0;
                    u8 tick = 0;
                    while (true)
                    {
                        Sprite.Draw(HeroArt, 32, 48, heroFrame, paletteSlot: 0);
                        Sprite.Draw(CoinArt, 80, 48, 0, paletteSlot: 0);
                        Video.WaitVBlank();
                        tick = tick + 1;
                        if (tick == 4) { heroFrame = 15; }
                        else if (tick == 8) { heroFrame = 63; }
                    }
                }
                """;

            var result = GameBoyBankCrossing.Compile(source, GameBoyBankCrossing.DataBanks, directory);
            GameBoyBankCrossing.AssertMbc1(result);
            GameBoyBankCrossing.AssertDataBankedApartFromProgram(result, "read-only:paged_sprite_0_chunk_0");
            Assert.Contains(
                result.Report.ReadOnlyDataPlan.Entries,
                e => e.Label.StartsWith("paged_sprite_0_chunk_", StringComparison.Ordinal)
                     && e.PhysicalRange?.Kind == GameBoyReadOnlyDataPlacementKind.Banked);
            Assert.Equal("paged", result.Report.ExtensionSections.Sprites().Assets.Single(a => a.Name == "HeroArt").Residency);

            var build = GameBoyUnderTest.Of(result);
            var run = GameBoyUnderTest.Instance.Run(build);
            var cpu = GameBoyUnderTest.Cpu(run);

            var observed = new HashSet<int>();
            for (var frame = 1; frame <= 20; frame++)
            {
                cpu.RunPhysicalFrame();
                if (cpu.OamDmaTransfers.Count == 0) continue;
                var heroCells = run.ShownSprites.Where(c => c.X is >= 32 and < 48 && c.Y is >= 48 and < 64).ToArray();
                if (heroCells.Length == 0) continue;
                var decoded = DecodeSignedHeroFrame(run, heroCells, 32, 48);
                Assert.True(decoded >= 0, $"Frame {frame}: banked-code paged hero tore.");
                observed.Add(decoded);
            }

            GameBoyBankCrossing.AssertRunsInSwitchableBank(cpu);
            GameBoyBankCrossing.AssertSelectedDataBanks(cpu, result, fromWrite: 0);
            foreach (var f in new[] { 0, 15, 63 })
            {
                Assert.Contains(f, observed);
            }

            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Program_using_sprite_tiles_as_background_does_not_page_sprite_assets_and_reports_overflow()
    {
        var directory = CreateTempDirectory();
        try
        {
            // ADR 0012: a program with no tileset scene that writes tilemap cells >= 6 reads sprite tiles directly
            // from fixed VRAM positions. Paging must stay off so those tile numbers are never moved.
            WriteSignedHeroFrames(Path.Combine(directory, "hero.aseprite"), frameCount: 64); // 256 tiles
            WriteDistinctFrames(Path.Combine(directory, "coin.aseprite"), frameCount: 4, seed: 500); // 16 tiles -> 272 > 256

            const string source = """
                import RetroSharp.Portable2D;

                SpriteAsset HeroArt = Sprite.Asset("hero.aseprite");
                SpriteAsset CoinArt = Sprite.Asset("coin.aseprite");

                void Main()
                {
                    Video.Init();
                    Tilemap.Set(2, 2, 40);
                    while (true)
                    {
                        Sprite.Draw(HeroArt, 32, 48, 0, paletteSlot: 0);
                        Sprite.Draw(CoinArt, 80, 48, 0, paletteSlot: 0);
                        Video.WaitVBlank();
                    }
                }
                """;

            var ex = Assert.Throws<CompilerDiagnosticException>(() => GameBoyUnderTest.Instance.Build(source, directory));
            Assert.Contains(ex.Diagnostics, d => d.Code == DiagnosticCodes.ResourceLimitExceeded);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Unpacked_camera_apply_after_draw_never_overwrites_displayed_paged_buffer()
    {
        var directory = CreateTempDirectory();
        try
        {
            // 32x18 single-row-band map uses the unpacked camera path where Camera.Apply invokes EmitVBlankJobs
            // without publishing OAM. Drawing a rapid every-tick paged hero BEFORE Camera.Apply tests that
            // CursorArmMark prevents Camera.Apply in the arming period from overwriting the buffer hardware OAM still shows.
            WriteDistinctBackgroundTileset(Path.Combine(directory, "bg.png"), tileCount: 20);
            WriteSignedHeroFrames(Path.Combine(directory, "hero.aseprite"), frameCount: 64);
            WriteDistinctFrames(Path.Combine(directory, "coin.aseprite"), frameCount: 4, seed: 500);
            File.WriteAllText(Path.Combine(directory, "strip.tmj"), SingleLayerMapJson("bg.png", 20, 32, 18));

            const string source = """
                import RetroSharp.Portable2D;

                SpriteAsset HeroArt = Sprite.Asset("hero.aseprite");
                SpriteAsset CoinArt = Sprite.Asset("coin.aseprite");

                void Main()
                {
                    Video.Init();
                    Scene.Load("strip.tmj");
                    Camera.Init(32, 0, 18);
                    i16 camX = 0;
                    u8 heroFrame = 0;
                    u8 started = 0;
                    while (true)
                    {
                        if (started != 0 && heroFrame < 31) { heroFrame = heroFrame + 1; }
                        started = 1;
                        Sprite.Draw(HeroArt, 48, 48, heroFrame, paletteSlot: 0);
                        Sprite.Draw(CoinArt, 112, 48, 0, paletteSlot: 0);
                        if (camX < 96) { camX = camX + 2; }
                        Camera.SetPosition(camX, 0);
                        Camera.Apply();
                        Video.WaitVBlank();
                    }
                }
                """;

            var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
            Assert.Equal("paged", result.Report.ExtensionSections.Sprites().Assets.Single(a => a.Name == "HeroArt").Residency);
            Assert.DoesNotContain(result.Report.CodeSymbols, s => s.Name == "packed_camera_commit");

            var build = GameBoyUnderTest.Of(result);
            var run = GameBoyUnderTest.Instance.Run(build);
            var cpu = GameBoyUnderTest.Cpu(run);

            var observed = new HashSet<int>();
            for (var frame = 1; frame <= 36; frame++)
            {
                cpu.RunPhysicalFrame();
                if (cpu.OamDmaTransfers.Count == 0 || !run.DisplayOn) continue;
                var heroCells = run.ShownSprites.Where(c => c.X is >= 48 and < 64 && c.Y is >= 48 and < 64).ToArray();
                if (heroCells.Length == 0) continue;
                var decoded = DecodeSignedHeroFrame(run, heroCells, 48, 48);
                Assert.True(decoded >= 0, $"Frame {frame}: unpacked Camera.Apply after Sprite.Draw tore displayed hero buffer.");
                observed.Add(decoded);
            }

            Assert.True(observed.Count >= 20, $"Expected >= 20 coherent frames with unpacked Camera.Apply after draw, saw {observed.Count}.");
            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static void WriteFrameLocalBossSheet(string path, int frameCount, int assetTag)
    {
        TestSprite.Write(path, 16, 16, frameCount, (x, y) =>
        {
            var f = x / 16;
            var lx = x % 16;
            if (f == 1)
            {
                return ((byte)0, (byte)0, (byte)0, (byte)0); // empty 0-piece frame
            }

            if (f == 0 && lx >= 8)
            {
                return ((byte)0, (byte)0, (byte)0, (byte)0); // 1-piece frame (left column only)
            }

            var tx = lx % 8;
            var ty = y % 8;
            if (ty == 0)
            {
                var bit = tx < 6 ? ((f >> tx) & 1) : ((assetTag >> (tx - 6)) & 1);
                var shade = bit != 0 ? ShadeDark : ShadeLight;
                return (shade.R, shade.G, shade.B, (byte)255);
            }

            if (ty == 1)
            {
                return (ShadeMid.R, ShadeMid.G, ShadeMid.B, (byte)255);
            }

            var alt = ((tx + ty + f + (lx / 8)) & 1) != 0 ? ShadeLight : ShadeMid;
            return (alt.R, alt.G, alt.B, (byte)255);
        });
    }

    // Encodes each frame index f (0..63) in bits 0..5 and a 2-bit assetTag (0..3) in bits 6..7 of row 0 across
    // every 8x8 quadrant of the 16x16 frame so any tearing or buffer overlap fails signature decoding. The two columns'
    // checks differ, so no frame shares a tile pair with itself or another.
    private static void WriteSignedHeroFrames(string path, int frameCount, int assetTag = 0)
    {
        TestSprite.Write(path, 16, 16, frameCount, (x, y) =>
        {
            var f = x / 16;
            var lx = x % 16;
            var tx = lx % 8;
            var ty = y % 8;
            if (ty == 0)
            {
                var bit = tx < 6 ? ((f >> tx) & 1) : ((assetTag >> (tx - 6)) & 1);
                return bit != 0 ? ShadeDark : ShadeLight;
            }

            if (ty == 1)
            {
                return ShadeMid;
            }

            return ((tx + ty + f + (lx / 8)) & 1) != 0 ? ShadeLight : ShadeMid;
        });
    }

    // Returns the coherent frame number 0..63 if all occupied 8x8 quadrants agree on expectedTag and frame signature, else -1.
    private static int DecodeSignedHeroFrame(
        ProgramRun run,
        IReadOnlyList<ShownCell> cells,
        int originX,
        int originY,
        int expectedTag = 0,
        bool requireRightColumn = true)
    {
        var left = cells.Cast<ShownCell?>().SingleOrDefault(c => c!.Value.X == originX && c.Value.Y == originY);
        var right = cells.Cast<ShownCell?>().SingleOrDefault(c => c!.Value.X == originX + 8 && c.Value.Y == originY);
        if (left is null || (requireRightColumn && right is null))
        {
            return -1;
        }

        var obp0 = run.ShownSpritePalette[0];
        var dark = GameBoyUnderTest.Instance.ExpectedSpriteColor(ShadeDark.R, ShadeDark.G, ShadeDark.B);
        var light = GameBoyUnderTest.Instance.ExpectedSpriteColor(ShadeLight.R, ShadeLight.G, ShadeLight.B);

        int ReadTileRow0Signature(int tileIndex)
        {
            var tile = run.SpritePatternBytes(tileIndex);
            var value = 0;
            for (var bit = 0; bit < 8; bit++)
            {
                var lo = (tile[0] >> (7 - bit)) & 1;
                var hi = (tile[1] >> (7 - bit)) & 1;
                var entry = lo | (hi << 1);
                if (entry == 0) return -1;
                var shade = (obp0 >> (entry * 2)) & 3;
                if (shade == dark) value |= 1 << bit;
                else if (shade != light) return -1;
            }

            var tag = (value >> 6) & 3;
            return tag == expectedTag ? (value & 0x3F) : -1;
        }

        var tl = ReadTileRow0Signature(left.Value.Tile);
        var bl = ReadTileRow0Signature(left.Value.Tile + 1);
        if (tl < 0 || tl != bl)
        {
            return -1;
        }

        if (!requireRightColumn)
        {
            return tl;
        }

        var tr = ReadTileRow0Signature(right!.Value.Tile);
        var br = ReadTileRow0Signature(right.Value.Tile + 1);
        return tl == tr && tl == br ? tl : -1;
    }

    private static void WriteDistinctFrames(string path, int frameCount, int seed)
    {
        TestSprite.Write(path, 16, 16, frameCount, (x, y) =>
        {
            var f = x / 16;
            var lx = x % 16;
            var tileId = seed + f * 4 + (lx / 8) * 2 + (y / 8);
            var bit = ((tileId >> ((lx % 8) + (y % 8)) % 12) & 1) != 0;
            return bit ? ShadeDark : ShadeLight;
        });
    }

    private static void WriteDistinctBackgroundTileset(string path, int tileCount)
    {
        TestPng.Write(path, tileCount * 8, 8, (x, y) =>
        {
            var id = x / 8 + 1;
            var lx = x % 8;
            var bitIndex = y * 8 + lx;
            if (bitIndex < 16)
            {
                return ((id >> bitIndex) & 1) != 0 ? ShadeDark : ShadeLight;
            }

            return ShadeMid;
        });
    }

    private static string SingleLayerMapJson(string tilesetImage, int tileCount, int width, int height, params (string Name, int X, int Y)[] spawns)
    {
        var data = new int[width * height];
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = (i % tileCount) + 1;
        }

        var objects = spawns.Select((spawn, index) => new
        {
            id = index + 1,
            name = spawn.Name,
            type = spawn.Name,
            x = spawn.X,
            y = spawn.Y,
            width = 16,
            height = 16,
        }).ToArray();

        var layers = new List<object>
        {
            new { id = 1, name = "scene", type = "tilelayer", width, height, visible = true, data },
        };
        if (objects.Length > 0)
        {
            layers.Add(new { id = 2, name = "foes", type = "objectgroup", visible = true, objects });
        }

        return JsonSerializer.Serialize(new
        {
            compressionlevel = -1,
            width,
            height,
            tilewidth = 8,
            tileheight = 8,
            orientation = "orthogonal",
            renderorder = "right-down",
            tiledversion = "1.10.2",
            type = "map",
            version = "1.10",
            properties = new[]
            {
                new { name = "retrosharpStreamY", type = "int", value = 0 },
            },
            tilesets = new[]
            {
                new
                {
                    firstgid = 1,
                    name = "bg",
                    tilewidth = 8,
                    tileheight = 8,
                    tilecount = tileCount,
                    columns = tileCount,
                    image = tilesetImage,
                    imagewidth = tileCount * 8,
                    imageheight = 8,
                },
            },
            layers,
        });
    }

    private static string CreateTempDirectory()
    {
        var path = TestTemp.NewDirectory("gb-paged-sprites").FullName;
        return path;
    }
}
