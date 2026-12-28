namespace RetroSharp.MasterSystem.Tests;

using System.Globalization;
using System.Text;
using RetroSharp.Core;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

/// <summary>
/// Master System and Game Gear per-actor double-buffered VBlank paged sprite assets (#4587, superseding ADR 0011):
/// multi-bank ROM blobs past 512 tiles, &lt;= 2 displayed-frame hero latency stationary and scrolling (yielding on
/// diagonal 2-edge VBlanks), ping-pong 0-write buffer reuse, zero VBlank tile uploads for static resident and
/// per-scene sprites, bounded multi-instance ActorSlots / fallback claim isolation, empty and out-of-range frames,
/// banked code flow restoration, frost-arena hero wait bounds, and unbounded-loop overflow diagnostics.
/// </summary>
[LongRunning]
public sealed class MasterSystemPagedSpritesTests
{
    private const string ArtDirectory = "samples/shared/sprite-streaming";
    private const string HeroArt = "hero.png";
    private const string EnemyArt = "enemy.png";
    private const int ArtWidth = 24;
    private const int ArtHeight = 32;
    private const int FrostArenaScriptFrames = 900;

    private static readonly (byte R, byte G, byte B) HeroLight = (255, 255, 255);
    private static readonly (byte R, byte G, byte B) HeroMid = (170, 170, 170);
    private static readonly (byte R, byte G, byte B) HeroDark = (85, 85, 85);
    private static readonly (byte R, byte G, byte B) FoeRed = (255, 0, 0);
    private static readonly (byte R, byte G, byte B) FoeGreen = (0, 255, 0);
    private static readonly (byte R, byte G, byte B) CoinBlue = (0, 85, 255);
    private static readonly (byte R, byte G, byte B) CoinCyan = (0, 255, 255);

    /// <summary>
    /// A 68-frame 16x16 hero sheet drawn with runtime horizontal flips (544 tiles across two 16 KiB ROM banks,
    /// exceeding ADR 0011's 512-tile single-bank cap) beside resident and per-scene sprites across two rooms:
    /// builds with zero warnings on both Master System and Game Gear, displays every requested hero frame and flip
    /// within &lt;= 2 displayed frames (stationary and during scrolling), reuses the ping-pong buffer with 0 VRAM
    /// writes, keeps static resident and per-scene sprites intact with zero VBlank tile uploads, and crosses rooms
    /// with 0 resets and 0 unsafe video writes.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Multi_scene_68_frame_mirrored_hero_pages_within_2_frames_across_rom_banks_while_static_sprites_incur_zero_uploads(bool gameGear)
    {
        var directory = CreateTempDirectory();
        try
        {
            const int heroFrames = 68; // 68 * 2 orientations * 4 tiles = 544 tiles > 512 single-bank cap
            TestPng.Write(Path.Combine(directory, "bg.png"), 8, 8, (_, _) => ((byte)0, (byte)85, (byte)0));
            WriteCodedHeroStrip(Path.Combine(directory, "hero.png"), heroFrames);
            WriteTwoColorStrip(Path.Combine(directory, "coin.png"), CoinBlue, CoinCyan);
            WriteSolidStrip(Path.Combine(directory, "foe_a.png"), frames: 4, FoeRed);
            WriteSolidStrip(Path.Combine(directory, "foe_b.png"), frames: 4, FoeGreen);
            File.WriteAllText(Path.Combine(directory, "room_a.tmj"), SingleLayerMapJson("bg.png", 1, 48, 36));
            File.WriteAllText(Path.Combine(directory, "room_b.tmj"), SingleLayerMapJson("bg.png", 1, 48, 36));

            // Sequence of hero poses held for 5 frames each:
            //   phase 0: frame 0, flipX=false (initial)
            //   phase 1: frame 5, flipX=false (bank 0)
            //   phase 2: frame 65, flipX=false (high frame index)
            //   phase 3: frame 65, flipX=true (mirrored copy in second 16 KiB ROM bank!)
            //   phase 4: frame 10, flipX=false (prep ping-pong A)
            //   phase 5: frame 11, flipX=false (prep ping-pong B)
            //   phase 6: frame 10, flipX=false (ping-pong hit -> 0 VBlank tile uploads!)
            //   phase 7: diagonal scroll + frame 30, flipX=true (verifies <= 2 frames even with diagonal edges!)
            //   phase 8: RoomB activation + frame 40, flipX=false
            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset RoomA = Scene.Load("room_a.tmj");
                SceneAsset RoomB = Scene.Load("room_b.tmj");
                SpriteAsset Hero = Sprite.Asset("hero.png", 16, 16);
                SpriteAsset Coin = Sprite.Asset("coin.png", 16, 16);
                SpriteAsset FoeA = Sprite.Asset("foe_a.png", 16, 16);
                SpriteAsset FoeB = Sprite.Asset("foe_b.png", 16, 16);

                struct PagedHeroGame : IGame
                {
                    u8 step;
                    u8 phase;
                    u8 heroFrame;
                    u8 heroFlip;
                    i16 camX;
                    i16 camY;

                    void Start()
                    {
                        Scene.Activate(RoomA);
                        heroFrame = 0;
                        heroFlip = 0;
                    }

                    void Update()
                    {
                        step += 1;
                        if (phase == 0 && step >= 6) { phase = 1; step = 0; heroFrame = 5; heroFlip = 0; }
                        else if (phase == 1 && step >= 6) { phase = 2; step = 0; heroFrame = 65; heroFlip = 0; }
                        else if (phase == 2 && step >= 6) { phase = 3; step = 0; heroFrame = 65; heroFlip = 1; }
                        else if (phase == 3 && step >= 6) { phase = 4; step = 0; heroFrame = 10; heroFlip = 0; }
                        else if (phase == 4 && step >= 6) { phase = 5; step = 0; heroFrame = 11; heroFlip = 0; }
                        else if (phase == 5 && step >= 6) { phase = 6; step = 0; heroFrame = 10; heroFlip = 0; }
                        else if (phase == 6 && step >= 6) { phase = 7; step = 0; heroFrame = 30; heroFlip = 1; camX += 8; Camera.SetPosition(camX, camY); }
                        else if (phase == 7)
                        {
                            // Fast single-axis scroll (1 pending column edge every frame, including the entry VBlank):
                            // hero still pages all 4 tiles in 1 VBlank (TilesWithOneEdge = 4) -> <= 2 displayed frames!
                            camX += 8;
                            Camera.SetPosition(camX, camY);
                            if (step >= 6) { phase = 8; step = 0; heroFrame = 31; heroFlip = 0; }
                        }
                        else if (phase == 8)
                        {
                            // Diagonal scroll (2 pending edges on tile crossings): yields 1 VBlank safely and finishes in <= 3 displayed frames.
                            camX += 4;
                            camY += 4;
                            Camera.SetPosition(camX, camY);
                            if (step >= 6) { phase = 9; step = 0; heroFrame = 40; heroFlip = 0; Scene.Activate(RoomB); }
                        }
                        else if (phase == 9 && Scene.IsActive(RoomB) && step >= 6)
                        {
                            phase = 10;
                        }
                    }

                    void Draw()
                    {
                        Sprite.Draw(Hero, 32, 32, heroFrame, heroFlip != 0, 0);
                        Sprite.Draw(Coin, 64, 32, phase & 1);
                        if (Scene.IsActive(RoomA)) { Sprite.Draw(FoeA, 96, 32, 0); }
                        if (Scene.IsActive(RoomB)) { Sprite.Draw(FoeB, 96, 32, 0); }
                    }
                }

                void Main() { PagedHeroGame game; Game.Run(ref game); }
                """;

            var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
            var compiled = Compile(source, directory, profile);
            Assert.Empty(compiled.Warnings);
            Assert.Equal("paged", compiled.ExtensionSections.Sprites().Assets.Single(asset => asset.Name == "Hero").Residency);
            Assert.Equal(544, compiled.ExtensionSections.Sprites().Assets.Single(asset => asset.Name == "Hero").Tiles);
            Assert.Equal(8, compiled.ExtensionSections.Sprites().PagedBufferTiles);
            Assert.Equal("resident", compiled.ExtensionSections.Sprites().Assets.Single(asset => asset.Name == "Coin").Residency);
            Assert.Equal("scene", compiled.ExtensionSections.Sprites().Assets.Single(asset => asset.Name == "FoeA").Residency);
            Assert.Equal("scene", compiled.ExtensionSections.Sprites().Assets.Single(asset => asset.Name == "FoeB").Residency);

            // Hero buffer occupies 8 tiles right after resident (1) + busiest scene (1) = tiles 2..9 => VRAM $2040..$213F.
            var heroBufferStartAddr = MasterSystemVram.SpritePatterns + ((compiled.ExtensionSections.Sprites().ResidentTiles + compiled.ExtensionSections.Sprites().Scenes.Max(s => s.SceneTiles)) * MasterSystemVram.TileBytes);
            var heroBufferEndAddr = heroBufferStartAddr + (compiled.ExtensionSections.Sprites().PagedBufferTiles * MasterSystemVram.TileBytes);

            var variables = Variables(compiled);
            var machine = MasterSystemManagedGame.NewMachine(compiled, gameGear);
            // Expected (frame, flip) per phase 0..8; Coin toggles Blue (even phase) / Cyan (odd phase)
            // on the exact first displayed frame that Update()'s Draw() reaches the screen (displayed frame 1).
            var expectedByPhase = new (int Frame, bool Flip)[]
            {
                (0, false),
                (5, false),
                (65, false),
                (65, true),
                (10, false),
                (11, false),
                (10, false),
                (30, true),
                (31, false),
                (40, false),
            };
            var displayedPhase = -1;
            var displayedFramesInPhase = 0;
            var poseMatched = false;
            var maxObservedLatency = 0;
            var pingPongLatency = -1;
            var checkedPoses = 0;
            var pingPongUploads = 0;
            var sawRoomAFoe = false;
            var sawRoomBFoe = false;
            var visibleSinceActivation = 0;
            var coinBlue = ExpectedRgb(profile, CoinBlue);
            var coinCyan = ExpectedRgb(profile, CoinCyan);
            var screenWidth = profile.Capabilities.ScreenPixels.Width;

            for (var frame = 0; frame < 260; frame++)
            {
                var wasDisplayOn = machine.DisplayEnabled;
                var phaseBefore = machine.Peek(variables["game.phase"]);
                var step = MasterSystemManagedGame.Step(machine, MasterSystemManagedGame.QuietLine);
                MasterSystemManagedGame.AssertSafe(step, $"frame {frame}");

                if (!wasDisplayOn || !machine.DisplayEnabled)
                {
                    visibleSinceActivation = 0;
                    continue;
                }

                visibleSinceActivation++;

                // Every VBlank write to the sprite pattern table during active display must land strictly inside Hero's
                // 8-tile double buffer: static resident (Coin) and scene (FoeA/FoeB) sprites incur ZERO VBlank uploads.
                var spritePatternWrites = step.VideoWrites
                    .Where(write => write.Space == "sms-vram" && write.Address is >= MasterSystemVram.SpritePatterns and < MasterSystemVram.NameTable)
                    .ToArray();
                foreach (var write in spritePatternWrites)
                {
                    Assert.True(
                        write.Address >= heroBufferStartAddr && write.Address < heroBufferEndAddr,
                        $"frame {frame}: unexpected VBlank sprite pattern write at ${write.Address:X4} outside Hero double buffer ${heroBufferStartAddr:X4}..${heroBufferEndAddr - 1:X4}.");
                }

                // Each upload writes whole tiles: every touched tile receives all 32 of its bytes.
                Assert.All(
                    spritePatternWrites.GroupBy(write => write.Address / MasterSystemVram.TileBytes),
                    tile => Assert.Equal(MasterSystemVram.TileBytes, tile.Select(write => write.Address).Distinct().Count()));

                var phaseNow = machine.Peek(variables["game.phase"]);
                if (phaseBefore == 6 && phaseNow == 6)
                {
                    pingPongUploads += spritePatternWrites.Length;
                }

                if (visibleSinceActivation >= 2)
                {
                    var coinPixel = machine.ScreenPixels()[((32 + 4) * screenWidth) + (64 + 4)];
                    Assert.True(
                        coinPixel == coinBlue || coinPixel == coinCyan,
                        $"frame {frame} phase {phaseNow}: static Coin pixel #{coinPixel:X6} is neither Blue nor Cyan.");

                    var coinOdd = coinPixel == coinCyan;
                    if (displayedPhase < 0)
                    {
                        displayedPhase = 0;
                        displayedFramesInPhase = 1;
                        poseMatched = false;
                    }
                    else if (displayedPhase < 9 && coinOdd == (((displayedPhase + 1) & 1) != 0))
                    {
                        Assert.True(poseMatched, $"Previous hero pose for phase {displayedPhase} never appeared before phase {displayedPhase + 1}.");
                        displayedPhase++;
                        displayedFramesInPhase = 1;
                        poseMatched = false;
                    }
                    else
                    {
                        displayedFramesInPhase++;
                    }

                    var (expectedFrame, expectedFlip) = expectedByPhase[displayedPhase];
                    if (!poseMatched && HeroCodeMatches(machine, profile, 32, 32, expectedFrame, expectedFlip))
                    {
                        poseMatched = true;
                        checkedPoses++;
                        if (displayedPhase is >= 1 and <= 7)
                        {
                            maxObservedLatency = Math.Max(maxObservedLatency, displayedFramesInPhase);
                            Assert.True(
                                displayedFramesInPhase <= 2,
                                $"phase {displayedPhase} pose ({expectedFrame}, flip={expectedFlip}) took {displayedFramesInPhase} displayed frames (> 2).");
                        }
                        else if (displayedPhase == 8)
                        {
                            Assert.True(
                                displayedFramesInPhase <= 3,
                                $"diagonal scroll phase 8 pose ({expectedFrame}, flip={expectedFlip}) took {displayedFramesInPhase} displayed frames (> 3).");
                        }

                        if (displayedPhase == 6)
                        {
                            pingPongLatency = displayedFramesInPhase;
                        }
                    }
                }

                if (displayedPhase == 1)
                {
                    AssertPixelRgb(machine, profile, 96 + 4, 32 + 4, FoeRed, $"frame {frame} RoomA FoeA");
                    sawRoomAFoe = true;
                }

                if (displayedPhase == 9 && visibleSinceActivation >= 2)
                {
                    AssertPixelRgb(machine, profile, 96 + 4, 32 + 4, FoeGreen, $"frame {frame} RoomB FoeB");
                    sawRoomBFoe = true;
                }

                if (phaseNow == 10 && displayedPhase == 9 && poseMatched && sawRoomBFoe)
                {
                    break;
                }
            }

            Assert.Equal(10, machine.Peek(variables["game.phase"]));
            Assert.True(checkedPoses >= 10, $"Expected all 10 verified hero poses, saw {checkedPoses}.");
            Assert.True(maxObservedLatency <= 2, $"Max observed hero frame latency was {maxObservedLatency} (> 2).");
            Assert.Equal(1, pingPongLatency);
            Assert.Equal(0, pingPongUploads);
            Assert.True(sawRoomAFoe, "RoomA scene-resident FoeA never rendered.");
            Assert.True(sawRoomBFoe, "RoomB scene-resident FoeB never rendered.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// The frozen frost-arena benchmark copy compiles with zero RS2010 warnings, promotes HeroSprite (1 instance)
    /// and EnemySprite (2 instances) to paged residency while keeping SnowballSprite, SnowShotSprite, and StatusSprite
    /// static in VRAM (zero VBlank uploads to static tiles), plays 900 frames with 0 resets and 0 unsafe video writes,
    /// and keeps the hero's median and longest frame waits at or better than ADR 0011's recorded bounds (4 and 18 on sms).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Frost_arena_pages_hero_and_enemies_within_wait_bounds_with_static_snowballs_and_safe_vblank(bool gameGear)
    {
        var compiled = MasterSystemManagedGame.CompileProject("benchmarks/frost-arena", profile: gameGear ? MasterSystemProfile.GameGear : null);
        Assert.DoesNotContain(compiled.Warnings, warning => warning.Message.Contains("ADR 0011", StringComparison.Ordinal));
        var pagedNames = compiled.ExtensionSections.Sprites().Assets.Where(asset => asset.Residency == "paged").Select(asset => asset.Name).ToArray();
        Assert.Equal<string>(["HeroSprite", "EnemySprite"], pagedNames);
        Assert.Equal("resident", compiled.ExtensionSections.Sprites().Assets.Single(asset => asset.Name == "SnowballSprite").Residency);
        Assert.Equal("resident", compiled.ExtensionSections.Sprites().Assets.Single(asset => asset.Name == "SnowShotSprite").Residency);
        Assert.Equal("resident", compiled.ExtensionSections.Sprites().Assets.Single(asset => asset.Name == "StatusSprite").Residency);

        var staticVramEnd = MasterSystemVram.SpritePatterns + (compiled.ExtensionSections.Sprites().ResidentTiles * MasterSystemVram.TileBytes);
        var pagedVramEnd = staticVramEnd + (compiled.ExtensionSections.Sprites().PagedBufferTiles * MasterSystemVram.TileBytes);
        var machine = MasterSystemManagedGame.NewMachine(compiled, gameGear);

        // Single-owner HeroSprite promotes first (pagedNames[0]) and therefore owns runtime slot 0.
        var pagedWrites = 0;
        var heroWaitRuns = new List<int>();
        var heroCurrentWait = 0;
        // The slot's loading frame, 4 bytes into its record.
        var heroSlotLoadingAddr = (ushort)(compiled.RamAddress("paged sprites.Slots") + 4);

        for (var frame = 0; frame < FrostArenaScriptFrames; frame++)
        {
            machine.Held.Clear();
            machine.Held.UnionWith(frame % 200 > 100 ? ["right"] : frame > 60 ? ["left"] : []);
            if (frame % 37 == 0)
            {
                machine.Held.Add("a");
            }

            if (frame % 23 < 3)
            {
                machine.Held.Add("b");
            }

            var wasDisplayOn = machine.DisplayEnabled;
            var step = MasterSystemManagedGame.Step(machine, MasterSystemManagedGame.QuietLine);
            MasterSystemManagedGame.AssertSafe(step, $"frame {frame}");
            if (!wasDisplayOn)
            {
                continue;
            }

            foreach (var write in step.VideoWrites)
            {
                if (write.Space == "sms-vram" && write.Address is >= MasterSystemVram.SpritePatterns and < MasterSystemVram.NameTable)
                {
                    Assert.True(
                        write.Address >= staticVramEnd && write.Address < pagedVramEnd,
                        $"frame {frame}: static sprite VRAM ${write.Address:X4} overwritten during active display (paged window ${staticVramEnd:X4}..${pagedVramEnd - 1:X4}).");
                    pagedWrites++;
                }
            }

            var heroLoading = Word(machine, heroSlotLoadingAddr) != 0;
            if (heroLoading)
            {
                heroCurrentWait++;
            }
            else if (heroCurrentWait > 0)
            {
                heroWaitRuns.Add(heroCurrentWait);
                heroCurrentWait = 0;
            }
        }

        if (heroCurrentWait > 0)
        {
            heroWaitRuns.Add(heroCurrentWait);
        }

        Assert.True(pagedWrites > 0, "Expected VBlank paged tile uploads while playing frost-arena.");
        Assert.NotEmpty(heroWaitRuns);
        heroWaitRuns.Sort();
        var medianWait = heroWaitRuns[heroWaitRuns.Count / 2];
        var longestWait = heroWaitRuns[^1];

        if (!gameGear)
        {
            Assert.True(medianWait <= 4, $"frost-arena sms hero median wait was {medianWait} frames (> ADR 0011 bound 4).");
            Assert.True(longestWait <= 18, $"frost-arena sms hero longest wait was {longestWait} frames (> ADR 0011 bound 18).");
        }
        else
        {
            Assert.True(longestWait <= 40, $"frost-arena gg hero longest wait was {longestWait} frames (> 40).");
        }
    }

    /// <summary>
    /// A camera scrolling diagonally (both column and row edges) or sideways while multiple 24x32 paged draws change
    /// frame keeps every video write outside the picture, whether target updates happen before or after WaitVBlank
    /// and across Camera.Init resets.
    /// </summary>
    [Theory]
    [InlineData(1, false, false, 2, false)]
    [InlineData(9, true, false, 2, false)]
    [InlineData(8, false, false, 3, false)]
    [InlineData(5, true, true, 3, false)]
    [InlineData(8, true, false, 3, true)]
    public void A_scrolling_camera_writes_video_only_outside_the_picture_while_sprites_page(
        int speed, bool targetAfterWait, bool resets, int draws, bool sideways)
    {
        var place = "Camera.SetPosition(cameraX, cameraY);";
        var source = $$"""
            import RetroSharp.Portable2D;

            SpriteAsset Hero = Sprite.Asset("{{HeroArt}}", {{ArtWidth}}, {{ArtHeight}}, 1);
            SpriteAsset Enemy = Sprite.Asset("{{EnemyArt}}", {{ArtWidth}}, {{ArtHeight}}, 1);

            void Main()
            {
                Video.Init();
                Scene.Column(0, 1, 2, 3, 4, 5, 1, 2, 3, 4, 5);
                Scene.Column(7, 5, 4, 3, 2, 1, 5, 4, 3, 2, 1);
                Scene.Map(80, 0, 10);
                Camera.Init(80, 0, 10);
                i16 cameraX = 0;
                i16 cameraY = 0;
                i16 step = {{speed}};
                u8 frame = 0;
                u8 tick = 0;
                bool flip = false;
                bool back = true;
                while (true)
                {
                    cameraX += step;
                    {{(sideways ? "" : "cameraY += step;")}}
                    if (cameraX > 300 || cameraX < 0)
                    {
                        step = 0 - step;
                    }

                    {{(targetAfterWait ? "" : place)}}
                    Video.WaitVBlank();
                    tick += 1;
                    {{(resets ? "if (tick == 50) { tick = 0; Camera.Init(80, 0, 10); }" : "if (tick == 50) { tick = 0; }")}}
                    {{(targetAfterWait ? place : "")}}
                    Camera.Apply();
                    frame += 1;
                    if (frame == 4)
                    {
                        frame = 0;
                        flip = !flip;
                        back = !flip;
                    }

                    Sprite.DrawTransformed(Hero, 40, 40, frame, flip, false);
                    Sprite.DrawTransformed(Enemy, 120, 40, frame, flip, flip);
                    {{(draws == 3 ? "Sprite.DrawTransformed(Hero, 80, 100, frame, back, flip);" : "")}}
                }
            }
            """;

        var compiled = Compile(source, TestRepository.Path(ArtDirectory), MasterSystemProfile.MasterSystem);
        Assert.True(compiled.ExtensionSections.Sprites().PagedBufferTiles > 0, "Test no longer exercises paged sprites.");
        var machine = MasterSystemManagedGame.NewMachine(compiled);
        var columnEdges = 0;
        var bothEdges = 0;
        var pagedUploads = 0;

        for (var frame = 0; frame < 300; frame++)
        {
            var displayed = machine.DisplayEnabled;
            var step = MasterSystemManagedGame.Step(machine, MasterSystemManagedGame.QuietLine);
            MasterSystemManagedGame.AssertSafe(step, $"frame {frame}");
            if (!displayed)
            {
                continue;
            }

            var spriteWritesThisFrame = step.VideoWrites.Count(write =>
                write.Space == "sms-vram" && write.Address is >= MasterSystemVram.SpritePatterns and < MasterSystemVram.NameTable);
            if (spriteWritesThisFrame > 0)
            {
                pagedUploads++;
            }

            var entries = step.VideoWrites
                .Where(write => write.Space == "sms-vram" && write.Address is >= MasterSystemVram.NameTable and < MasterSystemVram.SpriteAttributeTable)
                .Select(write => (write.Address - MasterSystemVram.NameTable) / 2)
                .Distinct()
                .ToArray();
            var rows = entries.GroupBy(entry => entry / 32).ToArray();
            var column = rows.Length > 1;
            var row = rows.Any(group => group.Count() > 1);
            columnEdges += column && !row ? 1 : 0;
            if (column && row)
            {
                bothEdges++;
                // Diagonal 2-edge VBlanks must yield completely to the column + row edges (0 paged tile uploads).
                Assert.Equal(0, spriteWritesThisFrame);
            }
        }

        Assert.True(pagedUploads > 0, "No VBlank paged sprite uploads occurred.");
        Assert.True(
            sideways ? columnEdges > 0 : bothEdges > 0,
            $"The camera wrote {columnEdges} lone columns and {bothEdges} diagonal edges, so the test no longer covers its edges.");
    }

    /// <summary>
    /// When runtime tilemap writes share the VBlank, a sideways camera's lone-column VBlanks upload at most 2 paged
    /// tiles (instead of 4), leaving room for the edge, the tilemap write and the sprite table.
    /// </summary>
    [Fact]
    public void Shared_vblank_tilemap_writes_cap_lone_edge_paged_uploads_at_two_tiles()
    {
        var source = $$"""
            import RetroSharp.Portable2D;

            SpriteAsset Hero = Sprite.Asset("{{HeroArt}}", {{ArtWidth}}, {{ArtHeight}}, 1);
            SpriteAsset Enemy = Sprite.Asset("{{EnemyArt}}", {{ArtWidth}}, {{ArtHeight}}, 1);

            void Main()
            {
                Video.Init();
                Scene.Column(0, 1, 2, 3, 4, 5, 1, 2, 3, 4, 5);
                Scene.Column(7, 5, 4, 3, 2, 1, 5, 4, 3, 2, 1);
                Scene.Map(80, 0, 10);
                Camera.Init(80, 0, 10);
                i16 cameraX = 0;
                i16 step = 8;
                u8 frame = 0;
                bool flip = false;
                while (true)
                {
                    cameraX += step;
                    if (cameraX > 300 || cameraX < 0)
                    {
                        step = 0 - step;
                    }

                    Camera.SetPosition(cameraX, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                    Tilemap.Set(3, 0, frame);
                    frame += 1;
                    if (frame == 4)
                    {
                        frame = 0;
                        flip = !flip;
                    }

                    Sprite.DrawTransformed(Hero, 40, 40, frame, flip, false);
                    Sprite.DrawTransformed(Enemy, 120, 40, frame, flip, flip);
                    Sprite.DrawTransformed(Hero, 80, 100, frame, !flip, flip);
                }
            }
            """;

        var compiled = Compile(source, TestRepository.Path(ArtDirectory), MasterSystemProfile.MasterSystem);
        Assert.True(compiled.ExtensionSections.Sprites().PagedBufferTiles > 0, "Test no longer exercises paged sprites.");
        var machine = MasterSystemManagedGame.NewMachine(compiled);
        var loneEdgeUploadBytes = new List<int>();

        for (var frame = 0; frame < 300; frame++)
        {
            var displayed = machine.DisplayEnabled;
            var step = MasterSystemManagedGame.Step(machine, MasterSystemManagedGame.QuietLine);
            MasterSystemManagedGame.AssertSafe(step, $"frame {frame}");
            var nameTableRows = step.VideoWrites
                .Where(write => write.Space == "sms-vram" && write.Address is >= MasterSystemVram.NameTable and < MasterSystemVram.SpriteAttributeTable)
                .Select(write => (write.Address - MasterSystemVram.NameTable) / 64)
                .Distinct()
                .Count();
            var spritePatternBytes = step.VideoWrites.Count(write =>
                write.Space == "sms-vram" && write.Address is >= MasterSystemVram.SpritePatterns and < MasterSystemVram.NameTable);
            loneEdgeUploadBytes.AddRange(displayed && nameTableRows > 2 ? [spritePatternBytes] : []);
        }

        Assert.Contains(loneEdgeUploadBytes, bytes => bytes > 0);
        Assert.All(loneEdgeUploadBytes, bytes => Assert.InRange(bytes, 0, 2 * 32));
    }

    /// <summary>
    /// Bounded multi-instance paged sprites preserve per-actor tiles when ActorSlots rotates band order every frame
    /// (via Band.Owner affinity) and separate colliding/out-of-range owners cleanly via ClaimFlag fallback scanning.
    /// </summary>
    [Fact]
    public void Multi_instance_actor_slots_and_colliding_owners_keep_each_actors_paged_tiles_isolated()
    {
        var directory = CreateTempDirectory();
        try
        {
            // 52-frame 16x16 sheet = 208 tiles > 192 -> promoted to 2-instance paged asset (16 buffer tiles).
            WriteCodedHeroStrip(Path.Combine(directory, "foe.png"), frameCount: 52);

            const string actorSlotsSource = """
                import RetroSharp.Portable2D;

                SpriteAsset Foe = Sprite.Asset("foe.png", 16, 16);

                struct FoeActor : IActor
                {
                    bool active;
                    i16 x;
                    i16 y;
                    u8 pose;

                    pure bool IsActive() => active;
                    pure i16 X() => x;
                    pure i16 Y() => y;

                    void Draw(i16 screenX, i16 screenY)
                    {
                        Sprite.Draw(Foe, screenX, screenY, pose);
                    }
                }

                void Main()
                {
                    Video.Init();
                    ActorSlots<FoeActor, 2> foes;
                    foes.slots[0].active = true;
                    foes.slots[0].x = 24;
                    foes.slots[0].y = 40;
                    foes.slots[0].pose = 7;
                    foes.slots[1].active = true;
                    foes.slots[1].x = 80;
                    foes.slots[1].y = 40;
                    foes.slots[1].pose = 45;
                    while (true)
                    {
                        foes.Draw(0, 0);
                        Video.WaitVBlank();
                    }
                }
                """;

            var compiled = Compile(actorSlotsSource, directory, MasterSystemProfile.MasterSystem);
            Assert.Equal("paged", compiled.ExtensionSections.Sprites().Assets.Single(asset => asset.Name == "Foe").Residency);
            Assert.Equal(16, compiled.ExtensionSections.Sprites().PagedBufferTiles);

            var machine = MasterSystemManagedGame.NewMachine(compiled);
            var uploadsAfterSettle = 0;
            for (var frame = 0; frame < 40; frame++)
            {
                var step = MasterSystemManagedGame.Step(machine, MasterSystemManagedGame.QuietLine);
                MasterSystemManagedGame.AssertSafe(step, $"actor-slots frame {frame}");
                if (frame >= 10)
                {
                    // Once settled, ActorSlots rotating start 0 -> 1 -> 0 must NEVER thrash VRAM tiles!
                    uploadsAfterSettle += step.VideoWrites.Count(write =>
                        write.Space == "sms-vram" && write.Address is >= MasterSystemVram.SpritePatterns and < MasterSystemVram.NameTable);
                    Assert.True(HeroCodeMatches(machine, MasterSystemProfile.MasterSystem, 24, 40, 7, flipX: false), $"frame {frame}: actor 0 pose 7 mismatch.");
                    Assert.True(HeroCodeMatches(machine, MasterSystemProfile.MasterSystem, 80, 40, 45, flipX: false), $"frame {frame}: actor 1 pose 45 mismatch.");
                }
            }

            Assert.Equal(0, uploadsAfterSettle);

            // Duplicate / out-of-range owner across 3 concurrent passes (more than a single slot's 2 ping-pong buffers)
            // must still give each pass its own slot via ClaimFlag scan so all 3 poses render simultaneously with 0 thrashing.
            const string collidingOwnerSource = """
                import RetroSharp.Portable2D;

                SpriteAsset Foe = Sprite.Asset("foe.png", 16, 16);

                struct FoeItem
                {
                    u8 pose;
                    i16 x;
                    void Draw()
                    {
                        Sprite.Draw(Foe, x, 40, pose);
                    }
                }

                void Main()
                {
                    Video.Init();
                    FoeItem items[4];
                    while (true)
                    {
                        u8 owner = 3; // out of 0..2 band range AND identical on all 3 passes!
                        for (u8 i in 0..3)
                        {
                            items[owner].x = i == 0 ? 24 : i == 1 ? 64 : 104;
                            items[owner].pose = i == 0 ? 12 : i == 1 ? 39 : 47;
                            items[owner].Draw();
                        }
                        Video.WaitVBlank();
                    }
                }
                """;

            var collidingCompiled = Compile(collidingOwnerSource, directory, MasterSystemProfile.MasterSystem);
            var collidingMachine = MasterSystemManagedGame.NewMachine(collidingCompiled);
            var collidingUploadsAfterSettle = 0;
            for (var frame = 0; frame < 30; frame++)
            {
                var step = MasterSystemManagedGame.Step(collidingMachine, MasterSystemManagedGame.QuietLine);
                MasterSystemManagedGame.AssertSafe(step, $"colliding frame {frame}");
                if (frame >= 15)
                {
                    collidingUploadsAfterSettle += step.VideoWrites.Count(write =>
                        write.Space == "sms-vram" && write.Address is >= MasterSystemVram.SpritePatterns and < MasterSystemVram.NameTable);
                }
            }

            Assert.Equal(0, collidingUploadsAfterSettle);
            Assert.True(HeroCodeMatches(collidingMachine, MasterSystemProfile.MasterSystem, 24, 40, 12, flipX: false), "pass 0 pose 12 mismatch.");
            Assert.True(HeroCodeMatches(collidingMachine, MasterSystemProfile.MasterSystem, 64, 40, 39, flipX: false), "pass 1 pose 39 mismatch.");
            Assert.True(HeroCodeMatches(collidingMachine, MasterSystemProfile.MasterSystem, 104, 40, 47, flipX: false), "pass 2 pose 47 mismatch.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// An empty frame (0 opaque pieces) draws nothing without disturbing buffers or an in-flight load, a flip undone
    /// while loading never shows, and an out-of-range runtime frame hides the paged sprite cleanly.
    /// </summary>
    [Fact]
    public void Empty_frame_out_of_range_frame_and_undone_flip_preserve_paged_sprite_state()
    {
        var directory = CreateTempDirectory();
        try
        {
            // Frame 0 is completely transparent (0 pieces); frames 1..51 are distinct 16x16 coded frames (204 tiles > 192).
            WriteCodedHeroStrip(Path.Combine(directory, "hero.png"), frameCount: 52, emptyFrameZero: true);

            const string source = """
                import RetroSharp.Portable2D;

                SpriteAsset Hero = Sprite.Asset("hero.png", 16, 16);

                void Main()
                {
                    Video.Init();
                    u8 t = 0;
                    u8 frame = 1;
                    bool flipX = false;
                    while (true)
                    {
                        Video.WaitVBlank();
                        t += 1;
                        if (t == 20) { frame = 2; flipX = true; }        // request load
                        else if (t == 21) { frame = 0; flipX = false; }  // empty frame mid-load
                        else if (t == 22) { frame = 1; flipX = false; }  // undo back to original frame 1
                        else if (t == 35) { frame = 99; flipX = false; } // out of range (>= 52) -> hidden
                        else if (t == 40) { frame = 1; flipX = false; }  // back to frame 1
                        Sprite.Draw(Hero, 40, 40, frame, flipX, 0);
                    }
                }
                """;

            var compiled = Compile(source, directory, MasterSystemProfile.MasterSystem);
            var machine = MasterSystemManagedGame.NewMachine(compiled);
            var variables = Variables(compiled);
            var sawHiddenOnEmpty = false;
            var sawHiddenOnOutOfRange = false;
            var sawRestoredFrame1 = false;

            for (var frame = 0; frame < 60; frame++)
            {
                MasterSystemManagedGame.AssertSafe(MasterSystemManagedGame.Step(machine, MasterSystemManagedGame.QuietLine), $"frame {frame}");
                var t = machine.Peek(variables["t"]);
                var hasAnySpriteAt40 = HasVisiblePixelInBox(machine, MasterSystemProfile.MasterSystem, 40, 40, 16, 16);
                if (t is >= 10 and <= 19)
                {
                    Assert.True(HeroCodeMatches(machine, MasterSystemProfile.MasterSystem, 40, 40, 1, flipX: false), $"t={t}: expected frame 1.");
                }
                else if (t == 22 && !hasAnySpriteAt40)
                {
                    sawHiddenOnEmpty = true;
                }
                else if (t is >= 36 and <= 39 && !hasAnySpriteAt40)
                {
                    sawHiddenOnOutOfRange = true;
                }
                else if (t >= 43 && HeroCodeMatches(machine, MasterSystemProfile.MasterSystem, 40, 40, 1, flipX: false))
                {
                    sawRestoredFrame1 = true;
                }

                // Frame 2 flipped (requested at t=20, overridden by empty at t=21 and frame 1 at t=22) must never appear.
                Assert.False(HeroCodeMatches(machine, MasterSystemProfile.MasterSystem, 40, 40, 2, flipX: true), $"t={t}: undone flipped frame 2 unexpectedly rendered.");
            }

            Assert.True(sawHiddenOnEmpty, "Empty frame 0 did not hide the sprite.");
            Assert.True(sawHiddenOnOutOfRange, "Out-of-range frame 99 did not hide the sprite.");
            Assert.True(sawRestoredFrame1, "Frame 1 did not reappear after empty/out-of-range frames.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// When Main runs inside switchable code banks (MasterSystemBankCrossing), VBlank paged sprite uploads from data
    /// banks cleanly restore ProgramBank.Current in slot 2 so execution continues without corruption.
    /// </summary>
    [Fact]
    public void Banked_code_crossing_restores_flow_bank_after_vblank_paged_sprite_uploads()
    {
        var directory = CreateTempDirectory();
        try
        {
            WriteCodedHeroStrip(Path.Combine(directory, "hero.png"), frameCount: 52);
            const string source = """
                import RetroSharp.Portable2D;

                SpriteAsset Hero = Sprite.Asset("hero.png", 16, 16);

                void Main()
                {
                    Video.Init();
                    u8 t = 0;
                    u8 frame = 1;
                    while (true)
                    {
                        Sprite.Draw(Hero, 40, 40, frame);
                        Video.WaitVBlank();
                        t += 1;
                        if (t == 8) { frame = 25; }
                        else if (t == 16) { frame = 50; }
                    }
                }
                """;

            var compiled = MasterSystemBankCrossing.Compile(source, directory, MasterSystemBankCrossing.SmallBanks);
            MasterSystemBankCrossing.AssertMainInCodeBank(compiled);
            Assert.Equal("paged", compiled.ExtensionSections.Sprites().Assets.Single(asset => asset.Name == "Hero").Residency);

            var machine = MasterSystemManagedGame.NewMachine(compiled);
            var variables = Variables(compiled);
            for (var frame = 0; frame < 45; frame++)
            {
                MasterSystemManagedGame.AssertSafe(MasterSystemManagedGame.Step(machine, MasterSystemManagedGame.QuietLine), $"banked frame {frame}");
            }

            var tVal = machine.Peek(variables["t"]);
            var flowBank = machine.Peek(Layout.ProgramBank.Current);
            var slot2 = machine.Peek(MasterSystemSegaMapperBanking.Slot2Register);
            Assert.True(tVal >= 25, $"Banked main loop stopped advancing after paged uploads: t={tVal}, flowBank={flowBank}, slot2={slot2}.");
            Assert.Equal(flowBank, slot2);
            Assert.True(HeroCodeMatches(machine, MasterSystemProfile.MasterSystem, 40, 40, 50, flipX: false), "Frame 50 did not render from banked ROM.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// An overflowing multi-frame asset drawn in an uncounted while loop cannot be paged and fails with RS3302 naming
    /// the asset and why paging was refused.
    /// </summary>
    [Fact]
    public void Unbounded_loop_overflow_reports_explicit_paging_refusal_diagnostic()
    {
        var directory = CreateTempDirectory();
        try
        {
            WriteCodedHeroStrip(Path.Combine(directory, "swarm.png"), frameCount: 52);
            const string source = """
                import RetroSharp.Portable2D;

                SpriteAsset Swarm = Sprite.Asset("swarm.png", 16, 16);

                void Main()
                {
                    Video.Init();
                    while (true)
                    {
                        u8 i = 0;
                        while (i < 2)
                        {
                            Sprite.Draw(Swarm, 40, 40, i);
                            i += 1;
                        }
                        Video.WaitVBlank();
                    }
                }
                """;

            var ex = DiagnosticAssert.ThrowsCode(
                () => Compile(source, directory, MasterSystemProfile.MasterSystem),
                DiagnosticCodes.ResourceLimitExceeded);
            Assert.Contains("Cannot page 'Swarm'", ex.Message, StringComparison.Ordinal);
            Assert.Contains("uncounted loop", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static MasterSystemCompileResult Compile(string source, string directory, MasterSystemProfile profile) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: profile);

    private static IReadOnlyDictionary<string, ushort> Variables(MasterSystemCompileResult compiled) =>
        compiled.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);

    private static ushort Word(MasterSystemTestMachine machine, ushort address) =>
        (ushort)(machine.Peek(address) | (machine.Peek((ushort)(address + 1)) << 8));

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"retrosharp-sms-paged-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    // Encodes each 16x16 frame with:
    // - solid HeroDark fill in all 4 8x8 tiles so every frame occupies 4 contiguous tiles (except optional empty frame 0);
    // - asymmetric orientation anchor at (0, 0) = HeroLight (moves to (15, 0) when flipped horizontally!);
    // - 7-bit binary frame code in pixels (2 + b, 2) for b = 0..6 (HeroLight = 1, HeroMid = 0), and unique per-tile
    //   pixels in the other 3 quadrants so no two tiles deduplicate across frames or orientations.
    private static void WriteCodedHeroStrip(string path, int frameCount, bool emptyFrameZero = false)
    {
        TestPng.Write(path, frameCount * 16, 16, (x, y) =>
        {
            var frame = x / 16;
            if (emptyFrameZero && frame == 0)
            {
                return null;
            }

            var lx = x % 16;
            if (lx == 0 && y == 0)
            {
                return HeroLight;
            }

            if (y == 2 && lx is >= 2 and < 9)
            {
                var bit = lx - 2;
                return ((frame >> bit) & 1) != 0 ? HeroLight : HeroMid;
            }

            // Distinct bit pattern in row 10 and columns 8..15 so every 8x8 tile is unique across all frames.
            if (y == 10 && lx is >= 1 and < 8)
            {
                var bit = lx - 1;
                return (((frame ^ 0x55) >> bit) & 1) != 0 ? HeroLight : HeroMid;
            }

            if (y == 10 && lx is >= 9 and < 16)
            {
                var bit = lx - 9;
                return (((frame + 17) >> bit) & 1) != 0 ? HeroLight : HeroMid;
            }

            if (y == 4 && lx is >= 9 and < 16)
            {
                var bit = lx - 9;
                return (((frame + 33) >> bit) & 1) != 0 ? HeroLight : HeroMid;
            }

            return HeroDark;
        });
    }

    private static void WriteSolidStrip(string path, int frames, (byte R, byte G, byte B) color) =>
        TestPng.Write(path, frames * 16, 16, (_, _) => color);

    private static void WriteTwoColorStrip(string path, (byte R, byte G, byte B) evenColor, (byte R, byte G, byte B) oddColor) =>
        TestPng.Write(path, 32, 16, (x, _) => x < 16 ? evenColor : oddColor);

    private static bool HeroCodeMatches(MasterSystemTestMachine machine, MasterSystemProfile profile, int sx, int sy, int expectedFrame, bool flipX)
    {
        var screen = machine.ScreenPixels();
        var width = profile.Capabilities.ScreenPixels.Width;
        var light = ExpectedRgb(profile, HeroLight);
        var mid = ExpectedRgb(profile, HeroMid);

        var anchorX = flipX ? sx + 15 : sx;
        if (screen[(sy * width) + anchorX] != light)
        {
            return false;
        }

        for (var bit = 0; bit < 7; bit++)
        {
            var px = flipX ? sx + 15 - (2 + bit) : sx + 2 + bit;
            var expected = ((expectedFrame >> bit) & 1) != 0 ? light : mid;
            if (screen[((sy + 2) * width) + px] != expected)
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasVisiblePixelInBox(MasterSystemTestMachine machine, MasterSystemProfile profile, int sx, int sy, int w, int h)
    {
        var screen = machine.ScreenPixels();
        var width = profile.Capabilities.ScreenPixels.Width;
        var bg = screen[0]; // top-left background pixel
        for (var y = sy; y < sy + h; y++)
        {
            for (var x = sx; x < sx + w; x++)
            {
                if (screen[(y * width) + x] != bg)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void AssertPixelRgb(MasterSystemTestMachine machine, MasterSystemProfile profile, int x, int y, (byte R, byte G, byte B) rgb, string? context = null)
    {
        var screen = machine.ScreenPixels();
        var width = profile.Capabilities.ScreenPixels.Width;
        var expected = ExpectedRgb(profile, rgb);
        var actual = screen[(y * width) + x];
        Assert.True(expected == actual, $"{context ?? $"({x},{y})"}: expected #{expected:X6}, actual #{actual:X6}.");
    }

    private static uint ExpectedRgb(MasterSystemProfile profile, (byte R, byte G, byte B) rgb)
    {
        var id = profile.ColorPalette.Nearest(new RetroSharp.Sdk.Portable2D.PaletteRgb(rgb.R, rgb.G, rgb.B)).Id;
        var cram = profile.CramFromIdentity(id);
        var actual = profile.CramRgb(cram);
        return ((uint)actual.R << 16) | ((uint)actual.G << 8) | actual.B;
    }

    private static string SingleLayerMapJson(string imageFile, int tileCount, int width, int height)
    {
        var sb = new StringBuilder();
        var data = string.Join(",", Enumerable.Repeat("1", width * height));
        sb.Append(CultureInfo.InvariantCulture, $$"""
            {
              "compressionlevel": -1,
              "height": {{height}},
              "infinite": false,
              "layers": [
                {
                  "data": [{{data}}],
                  "height": {{height}},
                  "id": 1,
                  "name": "scene",
                  "opacity": 1,
                  "type": "tilelayer",
                  "visible": true,
                  "width": {{width}},
                  "x": 0,
                  "y": 0
                }
              ],
              "nextlayerid": 2,
              "nextobjectid": 1,
              "orientation": "orthogonal",
              "properties": [
                {
                  "name": "retrosharpStreamY",
                  "type": "int",
                  "value": 0
                }
              ],
              "renderorder": "right-down",
              "tileheight": 8,
              "tilesets": [
                {
                  "columns": {{tileCount}},
                  "firstgid": 1,
                  "image": "{{imageFile}}",
                  "imageheight": 8,
                  "imagewidth": {{tileCount * 8}},
                  "margin": 0,
                  "name": "tiles",
                  "spacing": 0,
                  "tilecount": {{tileCount}},
                  "tileheight": 8,
                  "tilewidth": 8
                }
              ],
              "tilewidth": 8,
              "type": "map",
              "version": "1.10",
              "width": {{width}}
            }
            """);
        return sb.ToString();
    }
}
