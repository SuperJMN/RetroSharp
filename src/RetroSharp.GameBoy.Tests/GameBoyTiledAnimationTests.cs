namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.TestSupport;
using RetroSharp.Z80Family.Sdk;
using RetroSharp.Core;
using Xunit;

public sealed class GameBoyTiledAnimationTests
{
    // Two rows use the last transfer slot. The newer one is in another bank and must
    // replace the waiting request, even with the queue paused in between.
    [Theory]
    [InlineData(2, 0x8000, 255)]
    [InlineData(160, 0x9000, 127)]
    public void Held_tile_uploads_resume_with_the_newest_row_across_banks(int spriteTiles, int origin, byte last)
    {
        var directory = TestTemp.Directory($"tile-uploads-{spriteTiles}");
        GameBoyTypedSpriteResourceDeclarationTests.CreateUniqueWorldMap(directory, "map", 100);
        GameBoyTypedSpriteResourceDeclarationTests.CreateSpriteFrames(directory, "hero", spriteTiles);
        var table = new byte[16384 + 8 + 3];
        new byte[] { 249, 4, 1 }.CopyTo(table, 0);
        new byte[] { 2, 6, 1, 2 }.CopyTo(table, 8);
        new byte[] { 249, 5, 2 }.CopyTo(table, 16384);
        new byte[] { 7, 42, 3 }.CopyTo(table, 16); // seven patterns do not fit a record
        new byte[] { 2, last, 1, 2 }.CopyTo(table, 24); // past pattern memory
        new byte[] { 1, 21, 3 }.CopyTo(table, 16392); // incomplete last row
        new byte[] { 254, 250, 1, 2, 1, 2, 1, 2 }.CopyTo(table, 40);
        var plugins = BankReadTests.PluginWith(analysis => analysis.DeclareBankedData("rows", table));
        const string source = """
            SpriteAsset Hero = Sprite.Asset("hero.png", 8, 16);
            SceneAsset Stage = Scene.Load("map.tmj");
            [intrinsic("vblank_tile_upload")] extern void upload(string table, u16 offset);
            [intrinsic("vblank_tile_upload_hold")] extern void hold(bool paused);

            void Main()
            {
                Video.Init();
                u8 phase = 0;
                Sprite.Draw(Hero, 0, 0, 0);
                Video.WaitVBlank();
                phase = 1;
                upload("rows", 0);
                hold(true);
                Video.WaitVBlank();
                phase = 2;
                upload("rows", 8);
                upload("rows", 16384);
                upload("rows", 16);
                upload("rows", 24);
                upload("rows", 32);
                upload("rows", 1);
                upload("rows", 16392);
                upload("rows", 32768);
                hold(false);
                Video.WaitVBlank();
                phase = 3;

                // Leave room for only part of the six patterns. A newer request for
                // the same slot must wait for the rest of that transfer.
                for (u8 i = 0; i < 18; i++) { Tilemap.Set(i, 2, 1); }
                upload("rows", 40);
                Video.WaitVBlank();
                phase = 4;
                upload("rows", 0);
                while (true) { Video.WaitVBlank(); phase += 1; }
            }
            """;
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory, sdkPluginRegistry: plugins);
        var phase = build.Report.UserVariables.Single(variable => variable.Name == "phase").Address;
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        cpu.RunUntilWramEquals(phase, 1);
        Assert.Equal(origin == 0x9000, (cpu.IoRegister(0xFF40) & 0x10) == 0);
        var pair = Enumerable.Range(origin + 16, 32).Select(address => cpu.Vram((ushort)address)).ToArray();
        Assert.NotEqual(pair[..16], pair[16..]);
        var before = cpu.VramWrites.Count;
        cpu.RunUntilWramEquals(phase, 2);
        Assert.Equal(before, cpu.VramWrites.Count);
        cpu.RunUntilWramEquals(phase, 3);

        var writes = cpu.VramWrites.Skip(before).ToArray();
        Assert.Equal(new[] { 6, 7, 5 }.SelectMany(tile => Enumerable.Range(origin + 16 * tile, 16)),
            writes.Select(write => (int)write.Address));
        // The room table charges one tile between consecutive patterns, two across transfers.
        Assert.InRange(writes[16].Cycles - writes[0].Cycles, 1, GameBoyTileUploads.TileTCycles);
        Assert.InRange(writes[32].Cycles - writes[16].Cycles, 1, 2 * GameBoyTileUploads.TileTCycles);
        before = cpu.VramWrites.Count;
        cpu.RunUntilWramEquals(phase, 4);
        var started = cpu.VramWrites.Skip(before).Count(write => write.Address < 0x9800);
        Assert.True(started is > 0 and < 96, $"The queued cells no longer split the upload ({started} bytes).");
        cpu.RunUntilWramEquals(phase, 7);
        var resumed = cpu.VramWrites.Skip(before).Where(write => write.Address < 0x9800).ToArray();
        Assert.Equal(Enumerable.Range(0x8FA0, 96).Concat(Enumerable.Range(origin + 64, 16)),
            resumed.Select(write => (int)write.Address));
        Assert.Equal(pair.Concat(pair).Concat(pair).Concat(pair[..16]), resumed.Select(write => write.Value));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
    }

    [Fact]
    public void Reactivating_a_paused_scene_starts_its_first_frame_with_the_full_duration()
    {
        var directory = TileAnimationScenario.WriteWorld();
        try
        {
            var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
                """
                SceneAsset Level = Scene.Load("animated.tmj");

                void Main()
                {
                    Video.Init();
                    u8 phase = 0;
                    Scene.BeginActivate(Level);
                    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                    for (u8 i = 0; i < 4; i++) { Video.WaitVBlank(); }
                    BackgroundAnimation.SetEnabled(false);
                    Scene.BeginActivate(Level);
                    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                    phase = 1;
                    while (true) { Video.WaitVBlank(); phase += 1; }
                }
                """, directory);
            var phase = build.Report.UserVariables.Single(variable => variable.Name == "phase").Address;
            var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
            cpu.RunUntilWramEquals(phase, 1);
            var before = cpu.VramWrites.Count;
            cpu.RunUntilWramEquals(phase, 3);
            Assert.DoesNotContain(cpu.VramWrites.Skip(before), write => write.Address < 0x9800);
            cpu.RunUntilWramEquals(phase, 4);
            Assert.Equal(16, cpu.VramWrites.Skip(before).Count(write => write.Address < 0x9800));
            Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Animated_tiles_keep_their_durations_and_hold_while_switched_off()
    {
        var directory = TileAnimationScenario.WriteWorld();
        try
        {
            var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(TileAnimationScenario.Program, directory);
            var waits = Assert.Single(build.Report.UserVariables, variable => variable.Name == "waits").Address;
            var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
            var frame = 0;

            TileAnimationScenario.Run(new TileAnimationScreen(() => cpu.RunFrames(++frame), () => cpu.Wram(waits), cpu.BackgroundShade));

            Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
            Assert.Equal(0, cpu.ResetCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Game_boy_rejects_animated_tiles_with_more_than_256_frames()
    {
        var mapPath = TileAnimationScenario.WriteAnimatedMap(frameCount: 257);
        try
        {
            var exception = Assert.Throws<CompilerDiagnosticException>(() =>
                GameBoyTiledMapImporter.CompileWorldPack(
                    mapPath,
                    GameBoyBackgroundImage.FirstTile));

            Assert.Equal(DiagnosticCodes.ResourceLimitExceeded, exception.Diagnostics[0].Code);
            Assert.EndsWith("animated.tsj", exception.Diagnostics[0].Location.Document!.Path);
            Assert.Contains("animation has 257 frames, exceeding the limit of 256", exception.Message);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(mapPath)!, recursive: true);
        }
    }

    // An animated tile of 32x32 uploads 256 pattern bytes, past the 96 one vertical blank uploads; the tile size is a
    // property of the map, so the limit is reported in the map file (#2547).
    [Fact]
    public void Game_boy_refuses_an_animated_tile_larger_than_one_vertical_blank_uploads_in_its_map_file()
    {
        var mapPath = TileAnimationScenario.WriteAnimatedMap(frameCount: 2, tileSize: 32);
        try
        {
            var exception = Assert.Throws<CompilerDiagnosticException>(() =>
                GameBoyTiledMapImporter.CompileWorldPack(mapPath, GameBoyBackgroundImage.FirstTile));

            var diagnostic = exception.Diagnostics[0];
            Assert.Equal(DiagnosticCodes.ResourceLimitExceeded, diagnostic.Code);
            Assert.Equal(mapPath, diagnostic.Location.Document!.Path);
            Assert.Equal(File.ReadAllText(mapPath).Trim(), diagnostic.Location.Document.Text.Substring(diagnostic.Location.Start, diagnostic.Location.Length));
            Assert.Equal("Tiled map 'animated.tmj' requires 256 animated Game Boy pattern bytes for one tile, exceeding the v1 VBlank limit of 96.", diagnostic.Message);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(mapPath)!, recursive: true);
        }
    }

    [Fact]
    public void Game_boy_reports_a_tile_the_tileset_image_does_not_hold_at_the_tileset()
    {
        // The tileset says 4 tiles of 8x8 in a row, but its image holds two; the map draws the fourth.
        var mapPath = TileAnimationScenario.WriteAnimatedMap(frameCount: 2);
        var tilesetPath = Path.Combine(Path.GetDirectoryName(mapPath)!, "animated.tsj");
        File.WriteAllText(tilesetPath, File.ReadAllText(tilesetPath).Replace("\"tilecount\": 2", "\"tilecount\": 4").Replace("\"columns\": 2", "\"columns\": 4"));
        File.WriteAllText(mapPath, File.ReadAllText(mapPath).Replace("\"data\": [1]", "\"data\": [4]"));
        try
        {
            var exception = Assert.Throws<CompilerDiagnosticException>(() =>
                GameBoyTiledMapImporter.CompileWorldPack(mapPath, GameBoyBackgroundImage.FirstTile));

            var diagnostic = exception.Diagnostics[0];
            Assert.Equal(DiagnosticCodes.ResourceContentInvalid, diagnostic.Code);
            Assert.Equal(tilesetPath, diagnostic.Location.Document!.Path);
            Assert.Equal(mapPath, Assert.Single(diagnostic.Notes).Location.Document!.Path);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(mapPath)!, recursive: true);
        }
    }

    [Fact]
    public void Game_boy_accepts_animated_tiles_with_exactly_256_frames()
    {
        var mapPath = TileAnimationScenario.WriteAnimatedMap(frameCount: 256);
        try
        {
            var compiled = GameBoyTiledMapImporter.CompileWorldPack(
                mapPath,
                GameBoyBackgroundImage.FirstTile);
            var rom = GameBoyRomCompiler.CompileSource(
                """
                void Main()
                {
                    Video.Init();
                    Scene.Load("animated.tmj");
                    while (true)
                    {
                        Video.WaitVBlank();
                    }
                }
                """,
                Path.GetDirectoryName(mapPath));

            Assert.Equal(256, Assert.Single(compiled.Animations.Definitions).Frames.Count);
            Assert.NotEmpty(rom);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(mapPath)!, recursive: true);
        }
    }

    [Fact]
    public void Late_256_frame_animation_uploads_frame_255_and_wraps_inside_vblank()
    {
        const ushort phaseAddress = 0xC000;
        const ushort checkpointAddress = 0xC001;
        var mapPath = TileAnimationScenario.WriteAnimatedMap(frameCount: 256, lastFrameDurationMs: 32);
        try
        {
            var directory = Path.GetDirectoryName(mapPath)!;
            var compiled = GameBoyTiledMapImporter.CompileWorldPack(
                mapPath,
                GameBoyBackgroundImage.FirstTile);
            var definition = Assert.Single(compiled.Animations.Definitions);
            var rom = GameBoyRomCompiler.CompileSource(
                """
                void Main()
                {
                    Video.Init();
                    Scene.Load("animated.tmj");
                    u8 phase = 0;
                    u8 checkpoint = 0;
                    while (true)
                    {
                        Video.WaitVBlank();
                        phase += 1;
                        if (phase == 254)
                        {
                            checkpoint = 1;
                        }
                        if (phase == 255)
                        {
                            checkpoint = 2;
                        }
                        if (phase == 0)
                        {
                            checkpoint = 3;
                        }
                        if (phase == 1 && checkpoint == 3)
                        {
                            checkpoint = 4;
                        }
                    }
                }
                """,
                directory);
            var cpu = new GameBoyTestCpu(rom)
            {
                CycleAccurateLy = true,
                EnforceVblankVramWrites = true,
            };
            var firstPatternAddress = checked((ushort)(0x8000 + definition.StableTileIds[0] * 16));
            var endPatternAddress = firstPatternAddress + definition.StableTileIds.Count * 16;

            cpu.RunUntilWramEquals(checkpointAddress, 1);
            var writesBeforeFrame255 = cpu.VramWrites.Count;
            cpu.RunUntilWramEquals(checkpointAddress, 2);
            var frame255Writes = cpu.VramWrites
                .Skip(writesBeforeFrame255)
                .Where(write => write.Address >= firstPatternAddress && write.Address < endPatternAddress)
                .ToArray();

            var phaseAtFrame255 = cpu.Wram(phaseAddress);
            var frame255Pattern = ReadPattern(cpu, definition.StableTileIds[0]);

            var writesBeforeHeldFrame = cpu.VramWrites.Count;
            cpu.RunUntilWramEquals(checkpointAddress, 3);
            var heldFrameWrites = cpu.VramWrites
                .Skip(writesBeforeHeldFrame)
                .Where(write => write.Address >= firstPatternAddress && write.Address < endPatternAddress)
                .ToArray();

            Assert.Equal(0, cpu.Wram(phaseAddress));
            Assert.Empty(heldFrameWrites);

            var writesBeforeWrap = cpu.VramWrites.Count;
            cpu.RunUntilWramEquals(checkpointAddress, 4);
            var wrapWrites = cpu.VramWrites
                .Skip(writesBeforeWrap)
                .Where(write => write.Address >= firstPatternAddress && write.Address < endPatternAddress)
                .ToArray();
            var wrapPattern = ReadPattern(cpu, definition.StableTileIds[0]);

            Assert.Equal(1, cpu.Wram(phaseAddress));
            Assert.Equal(255, phaseAtFrame255);
            Assert.Equal(ReadPattern(cpu, definition.Frames[255].SourceTileIds[0]), frame255Pattern);
            Assert.Equal(ReadPattern(cpu, definition.Frames[0].SourceTileIds[0]), wrapPattern);
            AssertPatternWritesAreSafe(
                definition.StableTileIds.Count,
                ("frame 255", frame255Writes),
                ("frame 255 -> 0", wrapWrites));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(mapPath)!, recursive: true);
        }
    }

    [Fact]
    public void Three_256_frame_animation_roots_with_banked_program_tail_compile_and_boot()
    {
        const ushort checkpointAddress = 0xC001;
        var mapPath = WriteThreeRootLongAnimationMap();
        try
        {
            var directory = Path.GetDirectoryName(mapPath)!;
            var compiled = GameBoyTiledMapImporter.CompileWorldPack(
                mapPath,
                GameBoyBackgroundImage.FirstTile);

            Assert.Equal(3, compiled.Animations.Definitions.Count);
            Assert.All(compiled.Animations.Definitions, definition => Assert.Equal(256, definition.Frames.Count));

            var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
                $$"""
                void Main()
                {
                    Video.Init();
                    Scene.Load("animated.tmj");
                    u8 progress = 0;
                    u8 checkpoint = 0;
                    while (true)
                    {
                        Video.WaitVBlank();
                        progress += 1;
                        checkpoint = 1;
                    }
                }
                """,
                directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import],
                programCapacity: GameBoyBankCrossing.MainInBank1);
            GameBoyBankCrossing.AssertProgramBanks(build, switchableBanks: 1);
            var cpu = new GameBoyTestCpu(build.Rom)
            {
                CycleAccurateLy = true,
                EnforceVblankVramWrites = true,
            };

            cpu.RunUntilWramEquals(checkpointAddress, 1);
            GameBoyBankCrossing.AssertRunsInSwitchableBank(cpu);

            Assert.All(compiled.Animations.Definitions, definition =>
                Assert.Contains(cpu.VramWrites, write => write.LcdEnabled && write.Address == 0x8000 + definition.StableTileIds[0] * 16));
            Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(mapPath)!, recursive: true);
        }
    }

    [Fact]
    public void Native_tiled_animation_updates_dedicated_patterns_inside_vblank()
    {
        var mapPath = TestRepository.File("samples/tiled-animation/assets/maps/animated.tmj");
        var compiled = GameBoyTiledMapImporter.CompileWorldPack(
            mapPath,
            GameBoyBackgroundImage.FirstTile);
        var definition = Assert.Single(compiled.Animations.Definitions);

        Assert.Equal(new ushort[] { 6, 6, 6 }, definition.Frames.Select(frame => frame.DurationTicks));
        Assert.Equal(4, definition.StableTileIds.Count);

        var sourcePath = TestRepository.File("samples/tiled-animation/animation.rcs");
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            File.ReadAllText(sourcePath),
            Path.GetDirectoryName(sourcePath)!,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);

        var cpu = new GameBoyTestCpu(build.Rom)
        {
            Marks = build.Report.CodeMarks,
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };
        for (var frame = 1; frame <= 900 && cpu.VBlankWaitCompletions == 0; frame++)
        {
            cpu.RunFrames(frame);
        }

        var writesBefore = cpu.VramWrites.Count;
        cpu.RunAdditionalFrames(24);
        var firstAddress = checked((ushort)(0x8000 + definition.StableTileIds[0] * 16));
        var endAddress = firstAddress + definition.StableTileIds.Count * 16;
        var animationWrites = cpu.VramWrites
            .Skip(writesBefore)
            .Where(write => write.Address >= firstAddress && write.Address < endAddress)
            .ToArray();

        Assert.True(animationWrites.Length >= 64, "The animated pattern slots were not refreshed after boot.");
        Assert.DoesNotContain(animationWrites, write => write.Unsafe);
    }

    // The frame wait uploads the animated patterns in the vertical blank after the sprite publication, so
    // whatever else the publication does there comes out of their room: the hide of the reserved sprites,
    // which writes only the shadow, runs after the upload (#1684). Eight or nine single-tile roots changing on every
    // frame beside 40 reserved sprites overload the room, so the cursor takes them in turns (ADR 0017 D2): each
    // is still written again and again and nothing is written outside the vertical blank. The warning of such frames is
    // GameBoyTileAnimationWarningTests'.
    [Theory]
    [InlineData(8)]
    [InlineData(9)]
    public void Animated_patterns_stay_in_the_vertical_blank_beside_forty_reserved_sprites(int tiles)
    {
        var mapPath = TileAnimationScenario.WriteAnimatedMap(frameCount: 2, roots: tiles);
        try
        {
            var directory = Path.GetDirectoryName(mapPath)!;
            GameBoyTestSupport.WriteTiledTilesheetPng(directory, "hero.png", 16, 16, 3);
            var compiled = GameBoyTiledMapImporter.CompileWorldPack(mapPath, GameBoyBackgroundImage.FirstTile);
            Assert.Equal(tiles, compiled.Animations.Definitions.Sum(definition => definition.StableTileIds.Count));
            var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
                """
                SpriteAsset Hero = Sprite.Asset("hero.png", 16, 16);
                void Main()
                {
                    Video.Init();
                    Scene.Load("animated.tmj");
                    u8 x = 0;
                    while (true)
                    {
                        Video.WaitVBlank();
                        x += 1;
                        for (u8 i = 0; i < 20; i++)
                        {
                            Sprite.Draw(Hero, (i16)(8 + x), (i16)(16 + i * 6), 0);
                        }
                    }
                }
                """,
                directory);
            var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
            var stableTiles = compiled.Animations.Definitions.SelectMany(definition => definition.StableTileIds).ToArray();
            cpu.RunFrames(120);

            // Nobody starves: every root is written again and again, though under overload a frame it skips can
            // pass unseen, which the warning announces.
            Assert.All(
                stableTiles,
                tile => Assert.True(
                    cpu.VramWrites.Count(write => write.Address >= 0x8000 + tile * 16 && write.Address < 0x8000 + tile * 16 + 16) >= 32,
                    $"tile {tile} was written fewer than twice over 120 frames"));
            var lastPublication = cpu.OamDmaTransfers[^1].SourceSnapshot;
            Assert.Equal(40, Enumerable.Range(0, 40).Count(slot => lastPublication[slot * 4] != 0));
            var unsafeWrites = cpu.VramWrites.Where(write => write.Unsafe).ToArray();
            Assert.True(
                unsafeWrites.Length == 0,
                $"{unsafeWrites.Length} of {cpu.VramWrites.Count} video memory writes fell outside the vertical blank, first on line {unsafeWrites.FirstOrDefault().Ly}.");
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(mapPath)!, recursive: true);
        }
    }

    [Fact]
    public void Runtime_toggle_without_an_animated_map_compiles_as_a_safe_noop()
    {
        const string source = """
            void Main()
            {
                Video.Init();
                BackgroundAnimation.SetEnabled(true);
                u8 reached = 1;
                while (true)
                {
                    Video.WaitVBlank();
                }
            }
            """;
        var cpu = new GameBoyTestCpu(GameBoyRomCompiler.CompileSource(source))
        {
            CycleAccurateLy = true,
        };

        cpu.RunUntilWramEquals(0xC000, 1);

    }

    [Fact]
    public void Animated_packed_camera_boundaries_never_republish_a_skipped_sprite_draw()
    {
        var directory = TestRepository.Directory("validation/fixtures/diagonal-scroll-v1");
        const string source = """
            SpriteAsset Player = Sprite.Asset("assets/pilot-player.png", 18, 32);
            void Main()
            {
                Video.Init();
                Scene.Load("assets/maps/stage1.tmx");
                Camera.Init(312, 10, 30);
                i16 cameraX = 0;
                i16 ticks = 0;
                u8 x = 16;
                while (true)
                {
                    if (ticks < 70)
                    {
                        cameraX += 8;
                        Camera.SetPosition(cameraX, 80);
                    }
                    if ((ticks & 1) == 0)
                    {
                        Sprite.Draw(Player, x, 64, 0);
                    }
                    Video.WaitVBlank();
                    Camera.Apply();
                    ticks += 1;
                    x += 1;
                }
            }
            """;
        var cpu = new GameBoyTestCpu(GameBoyRomCompiler.CompileSource(source, directory))
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };

        cpu.RunUntilSourceWaitCompletions(100);

        // The blinking sprite advances one pixel per tick, so every visible publication must
        // show a pose drawn after the previously published one.
        var published = cpu.OamDmaTransfers
            .Select(transfer => transfer.SourceSnapshot)
            .Select(snapshot => snapshot[0] is > 0 and < 160 ? snapshot[1] : (byte?)null)
            .ToArray();
        var visible = published.OfType<byte>().ToArray();
        Assert.True(visible.Length >= 10, $"Expected the blinking sprite to be published, got {visible.Length} visible publications.");
        Assert.Contains(published, x => x is null);
        Assert.All(
            visible.Zip(visible.Skip(1)),
            pair => Assert.True(pair.Second > pair.First, $"A skipped draw republished an older pose: X {pair.First} then {pair.Second}."));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
    }

    // In a program with the packed camera, whether it animates tiles or not, a tile the program sets right
    // after a frame wait that commits a waiting edge of the camera is written inside a vertical blank however late
    // the frame ends, and shows by the next frame wait, which writes it after its edge (#1806, #1714, #2089). After
    // the camera application the program sets a group of seven cells to one tile, which the queue writes whole or
    // keeps whole for a later vertical blank, so no frame starts with the group half written; with the tile set
    // before it, two groups fill the queue. The update grows a little each frame, so these waits sweep a whole frame,
    // many of them starting their commit on visible lines. The camera never streams rows 30 and 31, below the screen.
    // The program sets the strip's tiles and a blank one past them in turn (#2368), so a cell tells which of the last
    // four sets it shows.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_tile_set_right_after_a_frame_wait_that_commits_an_edge_is_written_in_a_vertical_blank_and_shows_from_the_next_frame_wait_and_a_group_set_together_shows_together(bool animated)
    {
        // A world without animated tiles takes the packed camera only past 255 columns.
        var width = animated ? 64 : 300;
        var directory = WriteStripWorld(width, animated);
        try
        {
            var source = $$"""
                void Main()
                {
                    Video.Init();
                    Scene.Load("strip.tmj");
                    Camera.Init({{width}}, 0, 4);
                    i16 cameraX = 0;
                    u8 back = 0;
                    u8 tile = 0;
                    u8 delay = 0;
                    u8 spin = 0;
                    u8 inner = 0;
                    u8 cell = 0;
                    while (true)
                    {
                        if (back == 0) { cameraX += 8; if (cameraX >= 352) { back = 1; } }
                        else { cameraX -= 8; if (cameraX <= 0) { back = 0; } }
                        Camera.SetPosition(cameraX, 0);
                        Video.WaitVBlank();
                        Tilemap.Set(0, 30, tile & 3);
                        tile += 1;
                        // Late enough that the commit waits for a vertical blank of its own.
                        spin = 200;
                        while (spin > 0) { spin -= 1; }
                        Camera.Apply();
                        // A group, which a late vertical blank has no room for.
                        cell = 0;
                        while (cell < 7) { Tilemap.Set(cell, 31, tile & 3); cell += 1; }
                        delay += 1;
                        spin = delay;
                        while (spin > 0)
                        {
                            inner = 6;
                            while (inner > 0) { inner -= 1; }
                            spin -= 1;
                        }
                    }
                }
                """;
            var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
                source,
                directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import]);
            Assert.Equal(animated, GameBoyTiledMapImporter.CompileWorldPack(
                Path.Combine(directory, "strip.tmj"), GameBoyBackgroundImage.FirstTile).Animations.Definitions.Count > 0);
            var waitEntry = build.Report.CodeSymbols.Single(symbol => symbol.Name.StartsWith(GameBoySdkOperationLowerer.FrameWaitLabel, StringComparison.Ordinal)).Address;
            var commitEntry = build.Report.CodeSymbols.Single(symbol => symbol.Name == Portable2DGameBoyCamera.PackedCommitLabel).Address;
            var tileAddress = build.Report.UserVariables.Single(variable => variable.Name == "tile").Address;
            var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
            // The line each frame wait's commit of the camera's edge starts on.
            var commitLines = new List<int>();
            // At each frame wait, how many sets ago the shown tile was set: 0 when the last set is written, 1 when the
            // last frame wait wrote it, 4 when it shows none of the last four. The program's numbers repeat every four
            // sets, so a cell four or more sets late reads as fewer.
            var setsBehind = new List<int>();
            byte[]? strip = null;
            // The group's cells as each frame starts to show.
            var groups = new List<byte[]>();
            var line = 0;
            cpu.OnStep = step =>
            {
                var now = (int)(cpu.Cycles / 456 % 154);
                if (now == 0 && line != 0)
                {
                    groups.Add(Enumerable.Range(0, 7).Select(column => cpu.Vram((ushort)(0x9800 + (31 * 32) + column))).ToArray());
                }

                line = now;
                if (step.ProgramCounter == commitEntry)
                {
                    commitLines.Add(now);
                }

                if (step.ProgramCounter == waitEntry)
                {
                    strip ??= StripTiles(cpu);
                    var last = cpu.Wram(tileAddress) - 1;
                    var shown = cpu.Vram(0x9800 + (30 * 32));
                    setsBehind.Add(Enumerable.Range(0, 4).FirstOrDefault(behind => strip[(last - behind) & 3] == shown, 4));
                }
            };
            cpu.RunUntilSourceWaitCompletions(1500);

            Assert.True(
                commitLines.Count >= 100 && commitLines.Distinct().Count() >= 50,
                $"{commitLines.Count} frame waits committed an edge, from {commitLines.Distinct().Count()} lines: the test no longer sweeps the frame with that wait.");
            var unsafeWrites = cpu.VramWrites.Count(write => write.Unsafe);
            Assert.True(unsafeWrites == 0, $"{unsafeWrites} video memory writes were made while the LCD drew.");
            var late = setsBehind.Skip(4).Count(behind => behind > 1);
            Assert.True(late == 0, $"at {late} of {setsBehind.Count} frame waits the cell did not show the tile set before the last one, at worst one set {setsBehind.Skip(4).Max()} sets before.");
            var halves = groups.Where(group => group.Distinct().Count() > 1).ToList();
            Assert.True(halves.Count == 0, $"{halves.Count} of {groups.Count} frames started with the group of cells set together half written, first {string.Join(", ", halves.FirstOrDefault() ?? [])}.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // With the packed camera scrolling a column each frame, its edge is queued at every frame wait; a tile the
    // program sets after one still shows from the next frame wait, which writes the queued cells (#1806). The cell
    // is in the camera's left column, which the camera streams again only when the ring wraps. The program sets the
    // strip's tiles and a blank one past them in turn (#2368).
    [Fact]
    public void A_tile_set_while_the_packed_camera_scrolls_every_frame_shows_from_the_next_frame_wait()
    {
        var directory = WriteStripWorld(300, animated: false);
        try
        {
            const string source = """
                void Main()
                {
                    Video.Init();
                    Scene.Load("strip.tmj");
                    Camera.Init(300, 0, 4);
                    i16 cameraX = 0;
                    u8 column = 0;
                    u8 tile = 4;
                    while (true)
                    {
                        cameraX += 8;
                        Camera.SetPosition(cameraX, 0);
                        Video.WaitVBlank();
                        column = (column + 1) & 31;
                        Tilemap.Set(column, 2, tile & 3);
                        tile += 1;
                        Camera.Apply();
                    }
                }
                """;
            var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
                source,
                directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import]);
            var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
            var waitEntry = build.Report.CodeSymbols.Single(symbol => symbol.Name.StartsWith(GameBoySdkOperationLowerer.FrameWaitLabel, StringComparison.Ordinal)).Address;
            var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
            var waitsWithEdge = 0;
            cpu.OnStep = step =>
            {
                if (step.ProgramCounter == waitEntry && cpu.Wram(build.RamAddress("camera.PendingDiagonalColumnKind")) != 0)
                {
                    waitsWithEdge++;
                }
            };
            // At each frame wait, the cell set since the one before and row 2 as the tilemap holds it.
            var waits = new List<(int Column, int Tile, byte[] Row)>();
            byte[]? strip = null;
            for (var wait = 1; wait <= 40; wait++)
            {
                cpu.RunUntilSourceWaitCompletions(wait);
                strip ??= StripTiles(cpu);
                waits.Add((
                    cpu.Wram(variables["column"]),
                    strip[(cpu.Wram(variables["tile"]) - 1) & 3],
                    Enumerable.Range(0, 32).Select(column => cpu.Vram((ushort)(0x9840 + column))).ToArray()));
            }

            Assert.True(waitsWithEdge >= 30, $"{waitsWithEdge} of 40 frame waits found a camera edge queued: the test no longer reaches that wait.");
            Assert.All(
                Enumerable.Range(1, waits.Count - 2),
                wait => Assert.True(
                    waits[wait + 1].Row[waits[wait].Column] == waits[wait].Tile,
                    $"frame wait {wait + 2}: cell {waits[wait].Column},2 holds {waits[wait + 1].Row[waits[wait].Column]}, not the tile {waits[wait].Tile} set before frame wait {wait + 1}."));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // The tiles the strip programs' numbers 0 to 3 show: the strip's three tiles, which the first three cells of its
    // top row hold until the camera's ring wraps, and a blank one past them (#2368).
    private static byte[] StripTiles(GameBoyTestCpu cpu) => [cpu.Vram(0x9800), cpu.Vram(0x9801), cpu.Vram(0x9802), 0];

    private static byte[] ReadPattern(GameBoyTestCpu cpu, int tileId) =>
        Enumerable.Range(0, 16)
            .Select(offset => cpu.Vram(checked((ushort)(0x8000 + tileId * 16 + offset))))
            .ToArray();

    private static void AssertPatternWritesAreSafe(
        int stableTileCount,
        params (string Transition, IReadOnlyList<VramWrite> Writes)[] observations)
    {
        Assert.All(observations, observation => Assert.Equal(stableTileCount * 16, observation.Writes.Count));
        var unsafeWrites = observations
            .SelectMany(observation => observation.Writes)
            .Where(write => write.Unsafe)
            .ToArray();
        var diagnostics = string.Join(
            "; ",
            observations.Select(observation => observation.Writes.Count == 0
                ? $"{observation.Transition}: no animation pattern writes"
                : $"{observation.Transition}: writes={observation.Writes.Count}, "
                  + $"unsafe={observation.Writes.Count(write => write.Unsafe)}, "
                  + $"first=(cycles={observation.Writes[0].Cycles}, LY={observation.Writes[0].Ly}), "
                  + $"last=(cycles={observation.Writes[^1].Cycles}, LY={observation.Writes[^1].Ly})"));

        Assert.True(unsafeWrites.Length == 0, diagnostics);
    }

    // A directory with strip.tmj, a world `width` columns wide and 4 rows tall whose first tile animates
    // unless not animated, and dot.png, an 8x8 sprite.
    private static string WriteStripWorld(int width = 64, bool animated = true)
    {
        const int height = 4;
        var directory = Path.Combine(
            Path.GetTempPath(),
            "RetroSharp.GameBoy.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        GameBoyTestSupport.WriteTiledTilesheetPng(directory, "strip.png", 8, 8, 1, 2, 3);
        GameBoyTestSupport.WriteTiledTilesheetPng(directory, "dot.png", 8, 8, 3);
        var tiles = animated
            ? """
              {
                "id": 0,
                "animation": [
                  { "tileid": 0, "duration": 100 },
                  { "tileid": 1, "duration": 100 }
                ]
              }
              """
            : "";
        File.WriteAllText(
            Path.Combine(directory, "strip.tsj"),
            $$"""
            {
              "type": "tileset",
              "name": "strip",
              "tilewidth": 8,
              "tileheight": 8,
              "tilecount": 3,
              "columns": 3,
              "image": "strip.png",
              "imagewidth": 24,
              "imageheight": 8,
              "tiles": [{{tiles}}]
            }
            """);
        var background = string.Join(
            ", ",
            Enumerable.Range(0, width * height).Select(index => 1 + (index % width + index / width) % 3));
        var world = string.Join(", ", Enumerable.Repeat(0, width * height));
        File.WriteAllText(
            Path.Combine(directory, "strip.tmj"),
            $$"""
              {
                "type": "map",
                "orientation": "orthogonal",
                "infinite": false,
                "width": {{width}},
                "height": {{height}},
                "tilewidth": 8,
                "tileheight": 8,
                "properties": [
                  { "name": "retrosharpStreamY", "type": "int", "value": 0 }
                ],
                "tilesets": [
                  { "firstgid": 1, "source": "strip.tsj" }
                ],
                "layers": [
                  { "type": "tilelayer", "name": "background", "width": {{width}}, "height": {{height}}, "data": [{{background}}] },
                  { "type": "tilelayer", "name": "scene", "width": {{width}}, "height": {{height}}, "data": [{{world}}] }
                ]
              }
              """);
        return directory;
    }

    private static string WriteThreeRootLongAnimationMap()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "RetroSharp.GameBoy.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        GameBoyTestSupport.WriteTiledTilesheetPng(
            directory,
            "animated.png",
            8,
            8,
            0,
            1,
            1,
            2,
            2,
            3);
        var animatedTiles = string.Join(
            ",\n",
            Enumerable.Range(0, 3).Select(rootIndex =>
            {
                var rootTileId = rootIndex * 2;
                var frames = string.Join(
                    ",\n",
                    Enumerable.Range(0, 256).Select(frameIndex =>
                    {
                        var tileId = frameIndex == 255 ? rootTileId + 1 : rootTileId;
                        var duration = frameIndex == 255 ? 32 + rootIndex * 16 : 16;
                        return $"{{ \"tileid\": {tileId}, \"duration\": {duration} }}";
                    }));
                return $$"""
                         {
                           "id": {{rootTileId}},
                           "animation": [
                             {{frames}}
                           ]
                         }
                         """;
            }));
        File.WriteAllText(
            Path.Combine(directory, "animated.tsj"),
            $$"""
              {
                "type": "tileset",
                "name": "animated",
                "tilewidth": 8,
                "tileheight": 8,
                "tilecount": 6,
                "columns": 6,
                "image": "animated.png",
                "imagewidth": 48,
                "imageheight": 8,
                "tiles": [
                  {{animatedTiles}}
                ]
              }
              """);
        var mapPath = Path.Combine(directory, "animated.tmj");
        File.WriteAllText(
            mapPath,
            """
            {
              "type": "map",
              "orientation": "orthogonal",
              "infinite": false,
              "width": 3,
              "height": 1,
              "tilewidth": 8,
              "tileheight": 8,
              "properties": [
                { "name": "retrosharpStreamY", "type": "int", "value": 0 }
              ],
              "tilesets": [
                { "firstgid": 1, "source": "animated.tsj" }
              ],
              "layers": [
                {
                  "type": "tilelayer",
                  "name": "background",
                  "width": 3,
                  "height": 1,
                  "data": [1, 3, 5]
                },
                {
                  "type": "tilelayer",
                  "name": "scene",
                  "width": 3,
                  "height": 1,
                  "data": [0, 0, 0]
                }
              ]
            }
            """);
        return mapPath;
    }
}
