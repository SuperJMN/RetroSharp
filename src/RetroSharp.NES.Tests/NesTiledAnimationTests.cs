namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestSupport;
using Xunit;

public sealed class NesTiledAnimationTests
{
    [Fact]
    public void Animated_tiles_keep_their_durations_and_hold_while_switched_off()
    {
        var directory = TileAnimationScenario.WriteWorld();
        try
        {
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(TileAnimationScenario.Program, directory);
            var waits = Assert.Single(build.Report.UserVariables, variable => variable.Name == "waits").Address;
            var cpu = new NesTestCpu(build.Rom);

            TileAnimationScenario.Run(new TileAnimationScreen(() => cpu.RunFrames(cpu.PhysicalFrames + 1), () => cpu.Ram((ushort)waits), cpu.BackgroundColor));

            Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
            Assert.Equal(1, cpu.ResetCount); // power-on only
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Runner_lift_waterfall_animates_every_authored_cell_through_shared_chr_banks()
    {
        var mapPath = TestRepository.File("benchmarks/runner-lift/assets/maps/Part2.tmx");
        var compiled = NesTiledWorldImporter.CompileWorldPack(mapPath, NesVideoProgram.FirstSpriteTile);
        Assert.True(compiled.Animations.UsesChrBanks);
        Assert.Equal(218, compiled.AnimationPlacements.Count);
        var placementsByRoot = compiled.AnimationPlacements.GroupBy(placement => placement.AnimationId)
            .Select(group => group.Count()).ToArray();
        Assert.Equal(new[] { 31, 25, 162 }, placementsByRoot);
        var anchors = compiled.Animations.Definitions.Select(definition =>
            compiled.LoweredWorld.WorldTileIds[compiled.AnimationPlacements
                .First(placement => placement.AnimationId == definition.Id).SourceY
                * compiled.Animations.MetatileHeight * compiled.LoweredWorld.Width
                + compiled.AnimationPlacements.First(placement => placement.AnimationId == definition.Id).SourceX
                * compiled.Animations.MetatileWidth]).ToArray();
        foreach (var placement in compiled.AnimationPlacements)
        {
            for (var subY = 0; subY < compiled.Animations.MetatileHeight; subY++)
            for (var subX = 0; subX < compiled.Animations.MetatileWidth; subX++)
            {
                var subcell = subY * compiled.Animations.MetatileWidth + subX;
                var tileIndex = (placement.SourceY * compiled.Animations.MetatileHeight + subY)
                                * compiled.LoweredWorld.Width
                                + placement.SourceX * compiled.Animations.MetatileWidth + subX;
                Assert.Equal(anchors[placement.AnimationId] + subcell,
                    compiled.LoweredWorld.WorldTileIds[tileIndex]);
            }
        }

        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(
            """
            void Main()
            {
                Video.Init();
                Scene.Load("Part2.tmx");
                Camera.Init(320, 0, 30);
                while (true)
                {
                    Camera.SetPosition(1872, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                }
            }
            """,
            Path.GetDirectoryName(mapPath));
        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(450);
        var resetsBefore = cpu.ResetCount;

        var observed = anchors.Select(_ => new HashSet<string>()).ToArray();
        for (var frame = 0; frame < 100; frame++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            for (var root = 0; root < anchors.Length; root++)
            {
                observed[root].Add(Convert.ToHexString(Enumerable.Range(0, 64)
                    .Select(offset => cpu.PpuVram((ushort)(((cpu.PpuControl & 0x10) << 8) + anchors[root] * 16 + offset))).ToArray()));
            }
        }

        Assert.All(observed, patterns => Assert.True(patterns.Count >= 2,
            "An authored waterfall or grass root did not change CHR pattern."));
        Assert.Contains(cpu.ChrBankWrites, write => write.Register == 5 && write.Bank != compiled.Animations.BankedChrPageBase);
        Assert.Equal(resetsBefore, cpu.ResetCount);
        Assert.DoesNotContain(cpu.PpuWrites,
            cpu.IsUnsafe);
    }

    [Fact]
    public void An_unreachable_wait_leaves_the_initial_animated_cells_on_screen()
    {
        var directory = TestRepository.Directory("samples/tiled-animation");
        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(
            """
            void Main()
            {
                Video.Init();
                Scene.Load("assets/maps/animated.tmj");
                if (false) { Video.WaitVBlank(); }
                Video.Present();
            }
            """, directory);

        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(120);
        var map = NesTiledWorldImporter.CompileWorldPack(Path.Combine(directory, "assets/maps/animated.tmj"), NesVideoProgram.FirstSpriteTile);
        Assert.Equal(map.Animations.Definitions[0].Frames[0].TileIds[0], cpu.PpuVram(0x2144));
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
    }

    [Fact]
    public void Restarting_the_camera_restores_the_first_chr_patterns_even_when_paused()
    {
        var directory = TestRepository.Directory("benchmarks/runner-lift/assets/maps");
        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(
            """
            void Main()
            {
                Video.Init();
                Scene.Load("Part2.tmx");
                Camera.Init(320, 0, 30);
                u8 frame = 0;
                while (true)
                {
                    if (frame == 34)
                    {
                        BackgroundAnimation.SetEnabled(false);
                        Camera.Init(320, 0, 30);
                    }
                    Camera.SetPosition(0, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                    frame++;
                }
            }
            """, directory);

        var cpu = new NesTestCpu(rom);
        cpu.RunFrames(120);
        var pages = cpu.ChrBankWrites.Where(write => write.Register == 5).Select(write => write.Bank).ToArray();
        Assert.Contains(pages, page => page != pages[0]);
        Assert.Equal(pages[0], pages[^1]);
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
    }

    [Fact]
    public void Native_tiled_animation_supports_exactly_two_hundred_fifty_six_single_cell_frames()
    {
        var mapPath = WriteSingleTileAnimationMap(frameCount: 256);
        try
        {
            var compiled = NesTiledWorldImporter.CompileWorldPack(
                mapPath,
                NesVideoProgram.FirstSpriteTile);
            var definition = Assert.Single(compiled.Animations.Definitions);
            var rom = ExplicitPortable2DTestHost.Nes.CompileSource(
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

            Assert.Equal(256, definition.Frames.Count);
            Assert.Equal(2, definition.Frames[255].DurationTicks);
            Assert.NotEmpty(rom);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(mapPath)!, recursive: true);
        }
    }

    [Fact]
    public void Native_tiled_animation_rejects_more_than_two_hundred_fifty_six_frame_table_entries()
    {
        var mapPath = WriteSingleTileAnimationMap(frameCount: 257);
        try
        {
            var error = Assert.Throws<RetroSharp.Core.CompilerDiagnosticException>(() =>
                NesTiledWorldImporter.CompileWorldPack(
                    mapPath,
                    NesVideoProgram.FirstSpriteTile));

            Assert.Equal(RetroSharp.Core.DiagnosticCodes.ResourceLimitExceeded, error.Diagnostics[0].Code);
            Assert.EndsWith("animated.tsj", error.Diagnostics[0].Location.Document!.Path);
            Assert.Contains("animation has 257 frames, exceeding the limit of 256", error.Message);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(mapPath)!, recursive: true);
        }
    }

    // A 1x1 scene whose animated tile is its background layer's, which repeats across the screen, animates every copy
    // the screen shows; one whose animated tile is the scene's own cell shows it once, narrower than the screen, centred
    // at column 16 (#3611), and animates only that cell, the columns beside it keeping the blank tile (#3522). The
    // scene's one row and its background layer's show centred vertically, at name-table row 14 (#3666), where the
    // animation rewrites them.
    [Theory]
    [InlineData("background", 0, 32)]
    [InlineData("scene", 16, 1)]
    public void Static_narrow_background_animation_updates_every_cell_that_shows_the_animated_tile(string animatedLayer, int first, int shown)
    {
        var baseDirectory = NesTestAssets.WriteSpritePng(
            "tiles.png",
            8,
            8,
            NarrowAliasAnimationFrame(0),
            NarrowAliasAnimationFrame(1));
        var mapPath = Path.Combine(baseDirectory, "level.tmj");
        try
        {
            File.WriteAllText(
                Path.Combine(baseDirectory, "tiles.tsj"),
                """
                {
                  "type": "tileset",
                  "name": "narrow-alias-animation",
                  "tilewidth": 8,
                  "tileheight": 8,
                  "tilecount": 2,
                  "columns": 2,
                  "image": "tiles.png",
                  "imagewidth": 16,
                  "imageheight": 8,
                  "tiles": [
                    {
                      "id": 0,
                      "animation": [
                        { "tileid": 0, "duration": 100 },
                        { "tileid": 1, "duration": 100 }
                      ]
                    }
                  ]
                }
                """);
            File.WriteAllText(
                mapPath,
                """
                {
                  "type": "map",
                  "orientation": "orthogonal",
                  "infinite": false,
                  "width": 1,
                  "height": 1,
                  "tilewidth": 8,
                  "tileheight": 8,
                  "properties": [
                    { "name": "retrosharpStreamY", "type": "int", "value": 0 }
                  ],
                  "tilesets": [
                    { "firstgid": 1, "source": "tiles.tsj" }
                  ],
                  "layers": [
                    {
                      "type": "tilelayer",
                      "name": "background",
                      "width": 1,
                      "height": 1,
                      "data": [BACKGROUND]
                    },
                    {
                      "type": "tilelayer",
                      "name": "scene",
                      "width": 1,
                      "height": 1,
                      "data": [SCENE]
                    }
                  ]
                }
                """.Replace("BACKGROUND", animatedLayer == "background" ? "1" : "0").Replace("SCENE", animatedLayer == "scene" ? "1" : "0"));

            var compiled = NesTiledWorldImporter.CompileWorldPack(mapPath, NesVideoProgram.FirstSpriteTile);
            var definition = Assert.Single(compiled.Animations.Definitions);
            var initialTile = definition.Frames[0].TileIds[0];
            var transitionedTile = definition.Frames[1].TileIds[0];
            Assert.NotEqual(initialTile, transitionedTile);

            var rom = ExplicitPortable2DTestHost.Nes.CompileSource(
                """
                void Main()
                {
                    Video.Init();
                    Scene.Load("level.tmj");
                    while (true) { Video.WaitVBlank(); }
                }
                """,
                baseDirectory);
            var cpu = new NesTestCpu(rom);
            for (var frame = 1; frame <= 900 && !cpu.RenderingEnabled; frame++)
            {
                cpu.RunFrames(frame);
            }

            const int Row = 0x2000 + (14 * 32);
            Assert.All(
                Enumerable.Range(0, 32),
                x => Assert.Equal(x >= first && x < first + shown ? initialTile : 0, cpu.PpuVram((ushort)(Row + x))));

            var writesBefore = cpu.PpuWrites.Count;
            for (var attempt = 0;
                 attempt < 20 && !cpu.PpuWrites.Skip(writesBefore).Any(write =>
                     write.Register == 0x2007 &&
                     write.VramAddress is >= Row and <= Row + 0x1F &&
                     write.Value == transitionedTile);
                 attempt++)
            {
                cpu.RunFrames(cpu.PhysicalFrames + 1);
            }

            var visibleTransitionWrites = cpu.PpuWrites
                .Skip(writesBefore)
                .Where(write =>
                    write.Register == 0x2007 &&
                    write.VramAddress is >= Row and <= Row + 0x1F &&
                    write.Value == transitionedTile)
                .ToArray();
            Assert.Equal(
                Enumerable.Range(Row + first, shown).Select(address => (ushort)address),
                visibleTransitionWrites.Select(write => write.VramAddress!.Value));
            Assert.All(
                Enumerable.Range(0, 32),
                x => Assert.Equal(x >= first && x < first + shown ? transitionedTile : 0, cpu.PpuVram((ushort)(Row + x))));
            var run = Assert.Single(compiled.Animations.Runs);
            Assert.Equal(0, run.HardwareX);
            Assert.Equal(shown, run.SubcellIndices.Count);
            Assert.All(run.SubcellIndices, subcell => Assert.Equal(0, subcell));
            Assert.Equal(shown, compiled.Animations.MaximumVisibleTileWrites);
            Assert.DoesNotContain(
                cpu.PpuWrites.Skip(writesBefore),
                cpu.IsUnsafe);
        }
        finally
        {
            Directory.Delete(baseDirectory, recursive: true);
        }
    }

    [Fact]
    public void Runtime_toggle_without_an_animated_world_is_a_safe_no_op()
    {
        const string source = """
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                bool enabled = false;
                BackgroundAnimation.SetEnabled(enabled);
                while (true)
                {
                    Video.WaitVBlank();
                }
            }
            """;

        var cpu = new NesTestCpu(ExplicitPortable2DTestHost.Nes.CompileSource(source));
        for (var frame = 1; frame <= 60 && cpu.VBlankWaitCompletions == 0; frame++)
        {
            cpu.RunFrames(frame);
        }

        Assert.True(cpu.VBlankWaitCompletions > 0);
        Assert.Equal(1, cpu.ResetCount);
    }

    [Fact]
    public void Native_tiled_animation_banks_thirty_three_cells_visible_under_fine_scroll()
    {
        const int mapWidth = 11;
        var baseDirectory = NesTestAssets.WriteSpritePng(
            "tiles.png",
            24,
            8,
            HorizontalAnimationFrame(0),
            HorizontalAnimationFrame(1));
        var mapPath = Path.Combine(baseDirectory, "level.tmj");
        try
        {
            File.WriteAllText(
                Path.Combine(baseDirectory, "tiles.tsj"),
                """
                {
                  "type": "tileset",
                  "name": "wide-animation",
                  "tilewidth": 24,
                  "tileheight": 8,
                  "tilecount": 2,
                  "columns": 2,
                  "image": "tiles.png",
                  "imagewidth": 48,
                  "imageheight": 8,
                  "tiles": [
                    {
                      "id": 0,
                      "animation": [
                        { "tileid": 0, "duration": 100 },
                        { "tileid": 1, "duration": 100 }
                      ]
                    }
                  ]
                }
                """);
            File.WriteAllText(
                mapPath,
                $$"""
                {
                  "type": "map",
                  "orientation": "orthogonal",
                  "infinite": false,
                  "width": {{mapWidth}},
                  "height": 1,
                  "tilewidth": 24,
                  "tileheight": 8,
                  "properties": [
                    { "name": "retrosharpStreamY", "type": "int", "value": 0 }
                  ],
                  "tilesets": [
                    { "firstgid": 1, "source": "tiles.tsj" }
                  ],
                  "layers": [
                    {
                      "type": "tilelayer",
                      "name": "scene",
                      "width": {{mapWidth}},
                      "height": 1,
                      "data": [{{string.Join(',', Enumerable.Repeat(1, mapWidth))}}]
                    }
                  ]
                }
                """);

            var compiled = NesTiledWorldImporter.CompileWorldPack(mapPath, NesVideoProgram.FirstSpriteTile);
            Assert.True(compiled.Animations.UsesChrBanks);
            Assert.Equal(33, compiled.Animations.MaximumVisibleTileWrites);
        }
        finally
        {
            Directory.Delete(baseDirectory, recursive: true);
        }
    }

    [Fact]
    public void Dense_banked_animation_rejects_transparent_cells_over_background_overlay()
    {
        const int mapWidth = 11;
        var transparentFirstFrame = HorizontalAnimationFrame(0)
            .Select(row => "00000000" + row[8..]).ToArray();
        var baseDirectory = NesTestAssets.WriteSpritePng(
            "tiles.png", 24, 8, transparentFirstFrame, HorizontalAnimationFrame(1));
        try
        {
            File.WriteAllText(Path.Combine(baseDirectory, "tiles.tsj"),
                """
                {
                  "type": "tileset", "name": "overlay-animation",
                  "tilewidth": 24, "tileheight": 8, "tilecount": 2, "columns": 2,
                  "image": "tiles.png", "imagewidth": 48, "imageheight": 8,
                  "tiles": [{ "id": 0, "animation": [
                    { "tileid": 0, "duration": 100 },
                    { "tileid": 1, "duration": 100 }
                  ] }]
                }
                """);
            var mapPath = Path.Combine(baseDirectory, "level.tmj");
            File.WriteAllText(mapPath,
                $$"""
                {
                  "type": "map", "orientation": "orthogonal", "infinite": false,
                  "width": {{mapWidth}}, "height": 1, "tilewidth": 24, "tileheight": 8,
                  "properties": [{ "name": "retrosharpStreamY", "type": "int", "value": 0 }],
                  "tilesets": [{ "firstgid": 1, "source": "tiles.tsj" }],
                  "layers": [
                    { "type": "tilelayer", "name": "background", "width": {{mapWidth}}, "height": 1,
                      "data": [{{string.Join(',', Enumerable.Repeat(2, mapWidth))}}] },
                    { "type": "tilelayer", "name": "scene", "width": {{mapWidth}}, "height": 1,
                      "data": [{{string.Join(',', Enumerable.Repeat(1, mapWidth))}}] }
                  ]
                }
                """);

            var error = DiagnosticAssert.ThrowsInDocument(
                () => NesTiledWorldImporter.CompileWorldPack(mapPath, NesBackgroundPatternTable.FirstTile),
                DiagnosticCodes.ResourceContentInvalid,
                mapPath);
            Assert.Contains("background overlay", error.Diagnostics[0].Message);
        }
        finally
        {
            Directory.Delete(baseDirectory, recursive: true);
        }
    }

    /// <summary>
    /// The tables only the column prepare reads (the animated cells' lists and frames, the copies of
    /// visual planes a bank boundary splits, the chunks' visual plane addresses) close the pinned R7
    /// bank, and only a camera that streams columns carries them: the same animated world under a
    /// camera that never moves keeps every other pinned byte and none of them.
    /// </summary>
    [Fact]
    public void Only_a_camera_that_streams_columns_carries_the_column_prepare_s_tables()
    {
        var directory = WriteWideAnimatedLevel();
        NesRomBuildResult Compile(string move) => ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(
            $$"""
            void Main()
            {
                Video.Init();
                Scene.Load("level.tmj");
                Camera.Init(80, 0, 30);
                i16 x = 0;
                while (true)
                {
                    {{move}}
                    Video.WaitVBlank();
                    Camera.Apply();
                }
            }
            """,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        NesRomBuildResult walking;
        NesRomBuildResult still;
        try
        {
            walking = Compile("x++; Camera.SetPosition(x, 0);");
            still = Compile(string.Empty);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        Assert.True(
            walking.Report.CodeSymbols.ContainsKey(NesPackedCameraRuntimeEmitter.PrepareWholeColumnLabel)
            && !still.Report.CodeSymbols.ContainsKey(NesPackedCameraRuntimeEmitter.PrepareWholeColumnLabel),
            "Only the walking camera should prepare columns; this test compares the pinned bytes of one that does and one that does not.");

        int[] Pinned(NesRomBuildResult result, bool columnTables) => result.Report.Segments
            .Where(segment => segment.Owner.StartsWith("pinned:", StringComparison.Ordinal)
                && segment.Owner != "pinned:routines"
                && segment.Owner == "pinned:worldpack-column-tables" == columnTables)
            .Select(segment => segment.Length)
            .ToArray();
        var tables = Assert.Single(Pinned(walking, columnTables: true));
        Assert.True(tables > 0, "The walking camera's animated scene should carry its animated cells' tables.");
        Assert.Empty(Pinned(still, columnTables: true));
        Assert.Equal(Pinned(still, columnTables: false), Pinned(walking, columnTables: false));
    }

    [Fact]
    public void Disabled_animation_yields_packed_vblank_to_camera_then_publishes_on_resume()
    {
        var directory = WriteWideAnimatedLevel();
        var mapPath = Path.Combine(directory, "level.tmj");
        // The animated cell's top-left tile: world column 20, row 10, in the first name table.
        const ushort AnimatedTile = 0x2154;
        try
        {
            var compiled = NesTiledWorldImporter.CompileWorldPack(mapPath, NesVideoProgram.FirstSpriteTile);
            var definition = Assert.Single(compiled.Animations.Definitions);
            var initialTile = definition.Frames[0].TileIds[0];
            var transitionedTile = definition.Frames[1].TileIds[0];
            Assert.NotEqual(initialTile, transitionedTile);

            const string source = """
            void Main()
            {
                Video.Init();
                Scene.Load("level.tmj");
                Camera.Init(80, 0, 30);
                u8 beginTransition = 0;
                u8 lateBoundaryDone = 0;
                u8 disableAndRequestCamera = 0;
                u8 disabledFrames = 0;
                u8 disabledWindowDone = 0;
                u8 resumeAnimation = 0;
                u8 reactivatedBoundaryDone = 0;
                for (u8 i = 0; i < 5; i++) { Video.WaitVBlank(); Camera.Apply(); }
                while (beginTransition == 0) { }
                Video.WaitVBlank();
                Camera.Apply();
                lateBoundaryDone = 1;
                while (disableAndRequestCamera == 0) { }
                BackgroundAnimation.SetEnabled(false);
                while (disabledFrames < 16)
                {
                    Camera.SetPosition(128, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                    disabledFrames++;
                }
                disabledWindowDone = 1;
                while (resumeAnimation == 0) { }
                BackgroundAnimation.SetEnabled(true);
                for (u8 i = 0; i < 6; i++) { Video.WaitVBlank(); Camera.Apply(); }
                reactivatedBoundaryDone = 1;
                while (true) { }
            }
            """;
            var result = ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(
                source,
                directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import]);
            var variables = result.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
            var cpu = new NesTestCpu(result.Rom);

            cpu.RunFrames(120);
            cpu.SetRam(variables["beginTransition"].Address, 1);
            cpu.RunFrames(cpu.PhysicalFrames + 2);

            // The program reached that frame wait long after its vertical blank's signal: the advance it prepared
            // shows in the next vertical blank (#1655).
            Assert.Equal(1, cpu.Ram(variables["lateBoundaryDone"].Address));
            Assert.Equal(transitionedTile, cpu.PpuVram(AnimatedTile));
            var writesBeforeDisabled = cpu.PpuWrites.Count;

            cpu.SetRam(variables["disableAndRequestCamera"].Address, 1);
            cpu.RunFrames(cpu.PhysicalFrames + 20);

            Assert.Equal(1, cpu.Ram(variables["disabledWindowDone"].Address));
            var disabledWrites = cpu.PpuWrites.Skip(writesBeforeDisabled).ToArray();
            Assert.Equal(transitionedTile, cpu.PpuVram(AnimatedTile));

            // One whole duration after resuming, the frame wraps.
            cpu.SetRam(variables["resumeAnimation"].Address, 1);
            cpu.RunFrames(cpu.PhysicalFrames + 8);

            Assert.Equal(1, cpu.Ram(variables["reactivatedBoundaryDone"].Address));
            // The camera keeps a lead of columns written ahead of the screen (ADR 0015, migration step 6), and power-on
            // fills the whole ring, columns 0 to 63, so only a camera at column 16 or past, its lead reaching column 64,
            // asks for a column: the disabled window's vertical blanks commit columns 64 and on, over the first name
            // table's column 0, while the animated cell at column 20 stays on the screen.
            bool InFirstColumn(NesPpuWrite write) =>
                write.Register == 0x2007 && write.VramAddress is >= 0x2000 and < 0x23C0 && (write.VramAddress & 0x1F) == 0;
            Assert.True(
                disabledWrites.Count(InFirstColumn) >= 30,
                $"The disabled window wrote {disabledWrites.Count(InFirstColumn)} tiles of the first name table's column 0, not scene column 64.");
            Assert.DoesNotContain(
                disabledWrites,
                write => write.Register == 0x2007 && write.VramAddress == AnimatedTile);
            // The animation's two frames wrap: its advance on resume shows the first frame again.
            Assert.Equal(initialTile, cpu.PpuVram(AnimatedTile));
            var animationWrites = cpu.PpuWrites
                .Skip(writesBeforeDisabled)
                .Where(write => write.Register == 0x2007 && write.VramAddress == AnimatedTile)
                .ToArray();
            Assert.Single(animationWrites);
            Assert.DoesNotContain(
                cpu.PpuWrites.Skip(writesBeforeDisabled),
                cpu.IsUnsafe);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Upper_background_band_animation_publishes_the_visible_subrow(bool usePackedColumns)
    {
        const int mapWidth = 16;
        const int mapHeight = 4;
        var baseDirectory = NesTestAssets.WriteSpritePng(
            "tiles.png",
            16,
            16,
            UpperBandAnimationFrame(0),
            UpperBandAnimationFrame(1));
        var mapPath = Path.Combine(baseDirectory, "level.tmj");
        try
        {
            File.WriteAllText(
                Path.Combine(baseDirectory, "tiles.tsj"),
                """
                {
                  "type": "tileset",
                  "name": "upper-band-animation",
                  "tilewidth": 16,
                  "tileheight": 16,
                  "tilecount": 2,
                  "columns": 2,
                  "image": "tiles.png",
                  "imagewidth": 32,
                  "imageheight": 16,
                  "tiles": [
                    {
                      "id": 0,
                      "animation": [
                        { "tileid": 0, "duration": 100 },
                        { "tileid": 1, "duration": 100 }
                      ]
                    }
                  ]
                }
                """);
            var background = Enumerable.Repeat(0, mapWidth * mapHeight).ToArray();
            background[mapWidth] = 1;
            File.WriteAllText(
                mapPath,
                $$"""
                {
                  "type": "map",
                  "orientation": "orthogonal",
                  "infinite": false,
                  "width": {{mapWidth}},
                  "height": {{mapHeight}},
                  "tilewidth": 16,
                  "tileheight": 16,
                  "properties": [
                    { "name": "retrosharpStreamY", "type": "int", "value": 1 },
                    { "name": "retrosharpSceneY", "type": "int", "value": 2 },
                    { "name": "retrosharpSceneHeight", "type": "int", "value": 1 }
                  ],
                  "tilesets": [
                    { "firstgid": 1, "source": "tiles.tsj" }
                  ],
                  "layers": [
                    {
                      "type": "tilelayer",
                      "name": "background",
                      "width": {{mapWidth}},
                      "height": {{mapHeight}},
                      "data": [{{string.Join(',', background)}}]
                    },
                    {
                      "type": "tilelayer",
                      "name": "scene",
                      "width": {{mapWidth}},
                      "height": {{mapHeight}},
                      "data": [{{string.Join(',', Enumerable.Repeat(0, mapWidth * mapHeight))}}]
                    }
                  ]
                }
                """);

            var compiled = NesTiledWorldImporter.CompileWorldPack(mapPath, NesVideoProgram.FirstSpriteTile);
            var placement = Assert.Single(compiled.AnimationPlacements);
            Assert.Equal(-1, placement.SourceY);
            Assert.Equal([-2, -1], compiled.Animations.Runs.Select(run => run.HardwareY));
            var definition = Assert.Single(compiled.Animations.Definitions);
            var initialTile = definition.Frames[0].TileIds[2];
            var transitionedTile = definition.Frames[1].TileIds[2];
            Assert.NotEqual(initialTile, transitionedTile);

            const string staticSource = """
                void Main()
                {
                    Video.Init();
                    Scene.Load("level.tmj");
                    while (true) { Video.WaitVBlank(); }
                }
                """;
            const string packedSource = """
                void Main()
                {
                    Video.Init();
                    Scene.Load("level.tmj");
                    Camera.Init(32, 1, 2);
                    while (true)
                    {
                        Video.WaitVBlank();
                        Camera.Apply();
                    }
                }
                """;
            var result = usePackedColumns
                ? ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(
                    packedSource,
                    baseDirectory,
                    sdkLibraryImports: [Portable2DTestLibrary.Import])
                : ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                    staticSource,
                    baseDirectory,
                    sdkLibraryImports: [Portable2DTestLibrary.Import]);
            Assert.Equal(
                usePackedColumns,
                result.Report.FixedSymbols.ContainsKey(NesPackedCameraRuntimeEmitter.WorldPackPrepareEdgeLabel));

            var cpu = new NesTestCpu(result.Rom);
            for (var frame = 1; frame <= 900 && !cpu.RenderingEnabled; frame++)
            {
                cpu.RunFrames(frame);
            }

            Assert.Equal(initialTile, cpu.PpuVram(0x2000));
            var writesBefore = cpu.PpuWrites.Count;
            for (var attempt = 0;
                 attempt < 20 && !cpu.PpuWrites.Skip(writesBefore).Any(write =>
                     write.Register == 0x2007 && write.VramAddress == 0x2000 && write.Value == transitionedTile);
                 attempt++)
            {
                cpu.RunFrames(cpu.PhysicalFrames + 1);
            }

            var transitionWrites = cpu.PpuWrites.Skip(writesBefore).ToArray();
            Assert.Contains(
                transitionWrites,
                write => write.Register == 0x2007 && write.VramAddress == 0x2000 && write.Value == transitionedTile);
            Assert.Equal(transitionedTile, cpu.PpuVram(0x2000));
            Assert.DoesNotContain(
                transitionWrites,
                cpu.IsUnsafe);
        }
        finally
        {
            Directory.Delete(baseDirectory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Fully_negative_upper_band_runs_never_wrap_into_bottom_nametable_rows(bool usePackedColumns)
    {
        const int mapWidth = 32;
        const int mapHeight = 2;
        var baseDirectory = NesTestAssets.WriteSpritePng(
            "tiles.png",
            8,
            32,
            TallUpperBandAnimationFrame(0),
            TallUpperBandAnimationFrame(1));
        var mapPath = Path.Combine(baseDirectory, "level.tmj");
        try
        {
            File.WriteAllText(
                Path.Combine(baseDirectory, "tiles.tsj"),
                """
                {
                  "type": "tileset",
                  "name": "tall-upper-band-animation",
                  "tilewidth": 8,
                  "tileheight": 32,
                  "tilecount": 2,
                  "columns": 2,
                  "image": "tiles.png",
                  "imagewidth": 16,
                  "imageheight": 32,
                  "tiles": [
                    {
                      "id": 0,
                      "animation": [
                        { "tileid": 0, "duration": 100 },
                        { "tileid": 1, "duration": 100 }
                      ]
                    }
                  ]
                }
                """);
            var background = Enumerable.Repeat(0, mapWidth * mapHeight).ToArray();
            background[0] = 1;
            File.WriteAllText(
                mapPath,
                $$"""
                {
                  "type": "map",
                  "orientation": "orthogonal",
                  "infinite": false,
                  "width": {{mapWidth}},
                  "height": {{mapHeight}},
                  "tilewidth": 8,
                  "tileheight": 32,
                  "properties": [
                    { "name": "retrosharpStreamY", "type": "int", "value": 1 },
                    { "name": "retrosharpSceneY", "type": "int", "value": 1 },
                    { "name": "retrosharpSceneHeight", "type": "int", "value": 1 }
                  ],
                  "tilesets": [
                    { "firstgid": 1, "source": "tiles.tsj" }
                  ],
                  "layers": [
                    {
                      "type": "tilelayer",
                      "name": "background",
                      "width": {{mapWidth}},
                      "height": {{mapHeight}},
                      "data": [{{string.Join(',', background)}}]
                    },
                    {
                      "type": "tilelayer",
                      "name": "scene",
                      "width": {{mapWidth}},
                      "height": {{mapHeight}},
                      "data": [{{string.Join(',', Enumerable.Repeat(0, mapWidth * mapHeight))}}]
                    }
                  ]
                }
                """);

            var compiled = NesTiledWorldImporter.CompileWorldPack(mapPath, NesVideoProgram.FirstSpriteTile);
            var placement = Assert.Single(compiled.AnimationPlacements);
            Assert.Equal(-1, placement.SourceY);
            Assert.Equal([-4, -3, -2, -1], compiled.Animations.Runs.Select(run => run.HardwareY));
            Assert.Equal([-3, -2, -1, 0], compiled.Animations.Runs.Select(run => compiled.Animations.StreamY + run.HardwareY));
            var definition = Assert.Single(compiled.Animations.Definitions);
            var initialTile = definition.Frames[0].TileIds[3];
            var transitionedTile = definition.Frames[1].TileIds[3];
            Assert.NotEqual(initialTile, transitionedTile);

            const string staticSource = """
                void Main()
                {
                    Video.Init();
                    Scene.Load("level.tmj");
                    while (true) { Video.WaitVBlank(); }
                }
                """;
            const string packedSource = """
                void Main()
                {
                    Video.Init();
                    Scene.Load("level.tmj");
                    Camera.Init(32, 1, 4);
                    while (true)
                    {
                        Video.WaitVBlank();
                        Camera.Apply();
                    }
                }
                """;
            var result = usePackedColumns
                ? ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(
                    packedSource,
                    baseDirectory,
                    sdkLibraryImports: [Portable2DTestLibrary.Import])
                : ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                    staticSource,
                    baseDirectory,
                    sdkLibraryImports: [Portable2DTestLibrary.Import]);

            var cpu = new NesTestCpu(result.Rom);
            for (var frame = 1; frame <= 900 && !cpu.RenderingEnabled; frame++)
            {
                cpu.RunFrames(frame);
            }

            Assert.Equal(initialTile, cpu.PpuVram(0x2000));
            var writesBefore = cpu.PpuWrites.Count;
            for (var attempt = 0;
                 attempt < 20 && !cpu.PpuWrites.Skip(writesBefore).Any(write =>
                     write.Register == 0x2007 && write.VramAddress == 0x2000 && write.Value == transitionedTile);
                 attempt++)
            {
                cpu.RunFrames(cpu.PhysicalFrames + 1);
            }

            var transitionWrites = cpu.PpuWrites.Skip(writesBefore).ToArray();
            Assert.Contains(
                transitionWrites,
                write => write.Register == 0x2007 && write.VramAddress == 0x2000 && write.Value == transitionedTile);
            var wrappedRows = new ushort[] { 0x2B60, 0x2B80, 0x2BA0 };
            Assert.DoesNotContain(
                transitionWrites,
                write => write.Register == 0x2007 && write.VramAddress is { } address && wrappedRows.Contains(address));
            Assert.DoesNotContain(
                transitionWrites,
                cpu.IsUnsafe);
        }
        finally
        {
            Directory.Delete(baseDirectory, recursive: true);
        }
    }

    // A scene narrower than the screen, shorter than it or taller, its first cell and its last row's first cell
    // animated, under a camera a call moves on both axes: wherever the camera stands, left of the scene or above it
    // included (#3612, #3601), a cell on the screen takes each of its frames in its name-table cell (#3638), and one
    // off the screen, below the screen of a camera far above the scene or below a taller scene's first 15 cells, takes
    // none.
    [Fact]
    public void An_animated_cell_animates_while_the_camera_shows_it_over_a_narrow_scene()
    {
        AnimatesWhereTheCameraShowsIt(mapHeight: 9, (-40, -40, true), (0, -120, false));
        AnimatesWhereTheCameraShowsIt(mapHeight: 20, (-40, 0, false));
    }

    private static void AnimatesWhereTheCameraShowsIt(int mapHeight, params (int X, int Y, bool LastRowShown)[] cameras)
    {
        const int mapWidth = 10;
        var directory = NesTestAssets.WriteSpritePng(
            "tiles.png",
            16,
            16,
            UpperBandAnimationFrame(0),
            UpperBandAnimationFrame(1),
            UpperBandAnimationFrame(2));
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "tiles.tsj"),
                """
                {
                  "type": "tileset",
                  "name": "small-scene-animation",
                  "tilewidth": 16,
                  "tileheight": 16,
                  "tilecount": 3,
                  "columns": 3,
                  "image": "tiles.png",
                  "imagewidth": 48,
                  "imageheight": 16,
                  "tiles": [
                    {
                      "id": 0,
                      "animation": [
                        { "tileid": 0, "duration": 100 },
                        { "tileid": 1, "duration": 100 }
                      ]
                    }
                  ]
                }
                """);
            var cells = Enumerable.Repeat(3, mapWidth * mapHeight).ToArray();
            cells[0] = 1;
            cells[(mapHeight - 1) * mapWidth] = 1;
            File.WriteAllText(
                Path.Combine(directory, "level.tmj"),
                $$"""
                {
                  "type": "map",
                  "orientation": "orthogonal",
                  "infinite": false,
                  "width": {{mapWidth}},
                  "height": {{mapHeight}},
                  "tilewidth": 16,
                  "tileheight": 16,
                  "properties": [
                    { "name": "retrosharpStreamY", "type": "int", "value": 0 }
                  ],
                  "tilesets": [
                    { "firstgid": 1, "source": "tiles.tsj" }
                  ],
                  "layers": [
                    {
                      "type": "tilelayer",
                      "name": "scene",
                      "width": {{mapWidth}},
                      "height": {{mapHeight}},
                      "data": [{{string.Join(',', cells)}}]
                    }
                  ]
                }
                """);
            var definition = Assert.Single(NesTiledWorldImporter.CompileWorldPack(Path.Combine(directory, "level.tmj"), NesVideoProgram.FirstSpriteTile).Animations.Definitions);
            var frames = definition.Frames.Select(frame => frame.TileIds[0]).ToHashSet();
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                """
                void Main()
                {
                    Video.Init();
                    Scene.Load("level.tmj");
                    i16 targetX = 0;
                    i16 targetY = 0;
                    while (true)
                    {
                        Camera.SetPosition(targetX, targetY);
                        Video.WaitVBlank();
                        Camera.Apply();
                    }
                }
                """,
                directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import]);
            ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
            var cpu = new NesTestCpu(build.Rom);
            short Word(string low, string high) => (short)(cpu.Ram(build.RamAddress($"packed camera.{low}")) | (cpu.Ram(build.RamAddress($"packed camera.{high}")) << 8));
            cpu.RunFrames(10);
            foreach (var camera in cameras)
            {
                cpu.SetRam(Address("targetX"), unchecked((byte)camera.X));
                cpu.SetRam((ushort)(Address("targetX") + 1), unchecked((byte)(camera.X >> 8)));
                cpu.SetRam(Address("targetY"), unchecked((byte)camera.Y));
                cpu.SetRam((ushort)(Address("targetY") + 1), unchecked((byte)(camera.Y >> 8)));
                cpu.RunFrames(cpu.PhysicalFrames + 10);
                Assert.Equal(
                    (camera.X, camera.Y),
                    (Word("VisibleCameraXLow", "VisibleCameraXHigh"), Word("VisibleCameraYLow", "VisibleCameraYHigh")));
                // The animated cells' top-left tiles, the first cell's first in the name tables.
                var animated = Enumerable.Range(0x2000, 0x1000).Select(address => (ushort)address)
                    .Where(address => (address & 0x3FF) < 0x3C0 && frames.Contains(cpu.PpuVram(address)))
                    .ToArray();
                Assert.Equal(2, animated.Length);
                var writesBefore = cpu.PpuWrites.Count;

                cpu.RunFrames(cpu.PhysicalFrames + 60);

                HashSet<byte> Shown(ushort cell) => cpu.PpuWrites.Skip(writesBefore)
                    .Where(write => write.Register == 0x2007 && write.VramAddress == cell)
                    .Select(write => write.Value)
                    .ToHashSet();
                Assert.Equal(frames, Shown(animated[0]));
                Assert.Equal(camera.LastRowShown ? frames : [], Shown(animated[1]));
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string[] NarrowAliasAnimationFrame(int phase) =>
        Enumerable.Range(0, 8)
            .Select(y => new string(
                Enumerable.Range(0, 8)
                    .Select(x => (char)('1' + (x + y + phase) % 3))
                    .ToArray()))
            .ToArray();

    private static string[] HorizontalAnimationFrame(int phase) =>
        Enumerable.Range(0, 8)
            .Select(y => new string(
                Enumerable.Range(0, 24)
                    .Select(x => (char)('1' + (x / 8 + y + phase) % 3))
                    .ToArray()))
            .ToArray();

    private static string[] UpperBandAnimationFrame(int phase) =>
        Enumerable.Range(0, 16)
            .Select(y => new string(
                Enumerable.Range(0, 16)
                    .Select(x =>
                    {
                        var block = (y / 8) * 2 + x / 8;
                        var localX = x % 8;
                        var localY = y % 8;
                        var color = localX == block
                            ? 0
                            : localY == (block * 3) % 8
                                ? 1
                                : 2;
                        return (char)('1' + (color + phase) % 3);
                    })
                    .ToArray()))
            .ToArray();

    private static string[] TallUpperBandAnimationFrame(int phase) =>
        Enumerable.Range(0, 32)
            .Select(y => new string(
                Enumerable.Range(0, 8)
                    .Select(x =>
                    {
                        var block = y / 8;
                        var localY = y % 8;
                        var color = x == block
                            ? 0
                            : localY == (block * 3) % 8
                                ? 1
                                : 2;
                        return (char)('1' + (color + phase) % 3);
                    })
                    .ToArray()))
            .ToArray();

    // An 80-column world (40 metatiles of 2x2) with one animated cell, at metatile 10 of row 5, whose
    // Tiled animation rewrites its tiles: wider than the name tables' 64-column ring, so a camera that
    // walks it streams columns. Returns the directory that holds level.tmj.
    internal static string WriteWideAnimatedLevel()
    {
        const int mapWidth = 40;
        const int mapHeight = 15;
        var directory = NesTestAssets.WriteSpritePng(
            "tiles.png",
            16,
            16,
            UpperBandAnimationFrame(0),
            UpperBandAnimationFrame(1));
        var mapPath = Path.Combine(directory, "level.tmj");
        File.WriteAllText(
            Path.Combine(directory, "tiles.tsj"),
            """
            {
              "type": "tileset",
              "name": "packed-camera-animation",
              "tilewidth": 16,
              "tileheight": 16,
              "tilecount": 2,
              "columns": 2,
              "image": "tiles.png",
              "imagewidth": 32,
              "imageheight": 16,
              "tiles": [
                {
                  "id": 0,
                  "animation": [
                    { "tileid": 0, "duration": 100 },
                    { "tileid": 1, "duration": 100 }
                  ]
                }
              ]
            }
            """);
        var background = Enumerable.Repeat(0, mapWidth * mapHeight).ToArray();
        background[(5 * mapWidth) + 10] = 1;
        File.WriteAllText(
            mapPath,
            $$"""
            {
              "type": "map",
              "orientation": "orthogonal",
              "infinite": false,
              "width": {{mapWidth}},
              "height": {{mapHeight}},
              "tilewidth": 16,
              "tileheight": 16,
              "properties": [
                { "name": "retrosharpStreamY", "type": "int", "value": 0 }
              ],
              "tilesets": [
                { "firstgid": 1, "source": "tiles.tsj" }
              ],
              "layers": [
                {
                  "type": "tilelayer",
                  "name": "background",
                  "width": {{mapWidth}},
                  "height": {{mapHeight}},
                  "data": [{{string.Join(',', background)}}]
                },
                {
                  "type": "tilelayer",
                  "name": "scene",
                  "width": {{mapWidth}},
                  "height": {{mapHeight}},
                  "data": [{{string.Join(',', Enumerable.Repeat(0, mapWidth * mapHeight))}}]
                }
              ]
            }
            """);
        return directory;
    }

    private static string WriteSingleTileAnimationMap(int frameCount)
    {
        var directory = NesTestAssets.WriteSpritePng(
            "animated.png",
            8,
            8,
            Enumerable.Repeat("11111111", 8).ToArray());
        var frames = string.Join(
            ",\n",
            Enumerable.Range(0, frameCount).Select(frameIndex =>
                $"{{ \"tileid\": 0, \"duration\": {(frameIndex == 255 ? 32 : 16)} }}"));
        File.WriteAllText(
            Path.Combine(directory, "animated.tsj"),
            $$"""
              {
                "type": "tileset",
                "name": "animated",
                "tilewidth": 8,
                "tileheight": 8,
                "tilecount": 1,
                "columns": 1,
                "image": "animated.png",
                "imagewidth": 8,
                "imageheight": 8,
                "tiles": [
                  {
                    "id": 0,
                    "animation": [
                      {{frames}}
                    ]
                  }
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
              "width": 1,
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
                  "width": 1,
                  "height": 1,
                  "data": [1]
                },
                {
                  "type": "tilelayer",
                  "name": "scene",
                  "width": 1,
                  "height": 1,
                  "data": [0]
                }
              ]
            }
            """);
        return mapPath;
    }
}

// An image alone cannot identify a deferred frame or a paused timer during camera work. Read the
// source state from the build report to check which picture should have been published.
internal static class NesAnimationState
{
    internal static ushort AnimationFrame(this NesRomBuildReport report, int slot) => Field(report, $"frame[{slot}]");

    internal static ushort AnimationPaused(this NesRomBuildReport report) => Field(report, "paused");

    private static ushort Field(NesRomBuildReport report, string name) =>
        report.UserVariables.Single(variable => variable.Name == $"RetroSharp_Portable2D___rs_animation::{name}").Address;
}
