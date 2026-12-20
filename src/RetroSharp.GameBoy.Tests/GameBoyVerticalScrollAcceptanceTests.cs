namespace RetroSharp.GameBoy.Tests;

using System.Text.RegularExpressions;
using Xunit;
using RetroSharp.Sdk.Portable2D.GameBoy;

public sealed class GameBoyVerticalScrollAcceptanceTests
{
    [Fact]
    public void Game_boy_vertical_scroll_sample_streams_fresh_rows()
    {
        var samplePath = TestRepository.File("samples/source-vscroll/vscroll.rcs");
        var sampleDirectory = Path.GetDirectoryName(samplePath)
            ?? throw new InvalidOperationException("Could not locate vertical scroll sample directory.");
        var source = File.ReadAllText(samplePath);
        var rom = GameBoyRomCompiler.CompileSource(source, sampleDirectory);

        var scrolling = new GameBoyTestCpu(rom) { CycleAccurateLy = true };
        var still = new GameBoyTestCpu(GameBoyRomCompiler.CompileSource(StationarySource(source), sampleDirectory))
        {
            CycleAccurateLy = true,
        };

        var observedFreshRow = false;
        for (var frames = 1; frames <= 260; frames++)
        {
            scrolling.RunFrames(frames);
            still.RunFrames(frames);

            // Row 0 is overwritten only after vertical movement wraps the 32-row GB background buffer.
            // A stationary ROM keeps the initial source row there.
            const ushort topRow = 0x9800;
            for (var column = 0; column < 20; column++)
            {
                var scrolledTile = scrolling.Vram((ushort)(topRow + column));
                var stillTile = still.Vram((ushort)(topRow + column));
                Assert.InRange(scrolledTile, (byte)0, (byte)64);

                if (scrolledTile != stillTile)
                {
                    observedFreshRow = true;
                }
            }

            if (observedFreshRow)
            {
                break;
            }
        }

        Assert.True(observedFreshRow, "The vertical scroll sample did not stream a fresh row into the wrapped background buffer.");
    }

    [Fact]
    public void Game_boy_tall_tiled_world_load_streams_fresh_rows_when_camera_moves_vertically()
    {
        var samplePath = TestRepository.File("samples/tiled-tall/tall.rcs");
        var sampleDirectory = Path.GetDirectoryName(samplePath)
            ?? throw new InvalidOperationException("Could not locate tall Tiled sample directory.");
        var source = File.ReadAllText(samplePath);

        var rom = GameBoyRomCompiler.CompileSource(source, sampleDirectory);

        var scrolling = new GameBoyTestCpu(rom) { CycleAccurateLy = true };
        var still = new GameBoyTestCpu(GameBoyRomCompiler.CompileSource(StationaryTallTiledSource(source), sampleDirectory))
        {
            CycleAccurateLy = true,
        };

        var observedFreshRow = false;
        for (var frame = 1; frame <= 220; frame++)
        {
            scrolling.RunFrames(frame);
            still.RunFrames(frame);

            const ushort topRow = 0x9800;
            var changedColumns = 0;
            for (var column = 0; column < 20; column++)
            {
                if (scrolling.Vram((ushort)(topRow + column)) != still.Vram((ushort)(topRow + column)))
                {
                    changedColumns++;
                }
            }

            if (changedColumns >= 8)
            {
                observedFreshRow = true;
                break;
            }
        }

        Assert.True(observedFreshRow, "The tall Tiled Scene.Load sample did not stream fresh rows into the wrapped background buffer.");
    }

    [Fact]
    public void Game_boy_tiled_vertical_scroll_keeps_visible_rows_aligned_at_bottom_wrap()
    {
        var samplePath = TestRepository.File("samples/tiled-vertical-scroll/vertical-scroll.rcs");
        var sampleDirectory = Path.GetDirectoryName(samplePath)
            ?? throw new InvalidOperationException("Could not locate tiled vertical scroll sample directory.");
        var source = File.ReadAllText(samplePath);
        var rom = GameBoyRomCompiler.CompileSource(source, sampleDirectory);
        var map = GameBoyTiledMapImporter.Load(Path.Combine(sampleDirectory, "assets", "maps", "vertical-scroll.tmj"));
        var cpu = new GameBoyTestCpu(rom) { CycleAccurateLy = true };

        for (var frame = 1; frame <= 260; frame++)
        {
            cpu.RunFrames(frame);

            Assert.Equal(0, cpu.IoRegister(0xFF43)); // SCX
            if (cpu.IoRegister(0xFF42) >= 200)
            {
                AssertVisibleTilesMatchTiledWorld(cpu, map, $"tiled-vertical-scroll frame {frame}");
            }
        }
    }

    [Fact]
    public void Game_boy_tiled_vertical_scroll_keeps_gameplay_and_the_picture_at_baseline_cadence_on_the_production_packed_path()
    {
        var samplePath = TestRepository.File("samples/tiled-vertical-scroll/vertical-scroll.rcs");
        var sampleDirectory = Path.GetDirectoryName(samplePath)
            ?? throw new InvalidOperationException("Could not locate tiled vertical scroll sample directory.");
        var source = File.ReadAllText(samplePath);
        var result = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, sampleDirectory);

        Assert.Contains(result.Report.Segments, segment => segment.Owner == "worldpack:default");
        Assert.DoesNotContain(result.Report.Segments, segment => segment.Owner == "map-data:default");

        var cpu = new GameBoyTestCpu(result.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };

        var cameraY = result.Report.UserVariables.Single(variable => variable.Name == "cameraY").Address;
        var scy = new List<int>();
        for (var frame = 1; frame <= 90; frame++)
        {
            cpu.RunFrames(frame);
            scy.Add(cpu.IoRegister(0xFF42));
        }

        // The program steps the camera a pixel on every frame, and the picture shows the camera of
        // the frame before (#1566): SCY trails it by a few pixels. A tile crossing may hold the
        // picture for one frame, which the next frame catches up; it never stalls for two.
        var diagnostics = $"cameraY={cpu.Wram(cameraY)} SCY per frame={string.Join(",", scy)}";
        var steps = scy.Skip(10).Zip(scy.Skip(11), (before, after) => after - before).ToArray();
        Assert.True(cpu.Wram(cameraY) is >= 87 and <= 90, diagnostics);
        Assert.True(scy[^1] is >= 85 and <= 88, diagnostics);
        Assert.True(steps.All(step => step is >= 0 and <= 2), diagnostics);
        Assert.True(steps.Zip(steps.Skip(1)).All(pair => pair.First + pair.Second > 0), diagnostics);
    }

    [Fact]
    public void Game_boy_free_scroll_sample_streams_fresh_columns_and_rows()
    {
        var samplePath = TestRepository.File("samples/source-free-scroll/freescroll.rcs");
        var sampleDirectory = Path.GetDirectoryName(samplePath)
            ?? throw new InvalidOperationException("Could not locate free scroll sample directory.");
        var source = File.ReadAllText(samplePath);
        var rom = GameBoyRomCompiler.CompileSource(source, sampleDirectory);

        var scrolling = new GameBoyTestCpu(rom) { CycleAccurateLy = true };
        var still = new GameBoyTestCpu(GameBoyRomCompiler.CompileSource(StationaryFreeScrollSource(source), sampleDirectory))
        {
            CycleAccurateLy = true,
        };

        var observedFreshColumn = false;
        var observedFreshRow = false;
        for (var frame = 1; frame <= 500; frame++)
        {
            scrolling.RunFrames(frame);
            still.RunFrames(frame);

            const ushort background = 0x9800;
            for (var column = 0; column < 32; column++)
            {
                var changedRows = 0;
                for (var row = 1; row < 18; row++)
                {
                    var address = (ushort)(background + row * 32 + column);
                    if (scrolling.Vram(address) != still.Vram(address))
                    {
                        changedRows++;
                    }
                }

                if (changedRows >= 2)
                {
                    observedFreshColumn = true;
                }
            }

            for (var row = 0; row < 32; row++)
            {
                var changedColumns = 0;
                for (var column = 1; column < 32; column++)
                {
                    var address = (ushort)(background + row * 32 + column);
                    if (scrolling.Vram(address) != still.Vram(address))
                    {
                        changedColumns++;
                    }
                }

                if (changedColumns >= 2)
                {
                    observedFreshRow = true;
                }
            }

            if (observedFreshColumn && observedFreshRow)
            {
                break;
            }
        }

        Assert.True(observedFreshColumn, "The diagonal free-scroll sample did not stream a fresh wrapped column.");
        Assert.True(observedFreshRow, "The diagonal free-scroll sample did not stream a fresh wrapped row.");
    }

    [Fact]
    public void Game_boy_diagonal_tiled_world_load_streams_fresh_columns_and_rows_from_full_map()
    {
        var samplePath = TestRepository.File("samples/tiled-gb-diagonal-streaming/diagonal-streaming.rcs");
        var sampleDirectory = Path.GetDirectoryName(samplePath)
            ?? throw new InvalidOperationException("Could not locate diagonal Tiled sample directory.");
        var source = File.ReadAllText(samplePath);
        Assert.Contains("Scene.Load(\"assets/maps/diagonal-streaming.tmj\");", source, StringComparison.Ordinal);

        var rom = GameBoyRomCompiler.CompileSource(source, sampleDirectory);

        var scrolling = new GameBoyTestCpu(rom) { CycleAccurateLy = true };
        var still = new GameBoyTestCpu(GameBoyRomCompiler.CompileSource(StationaryDiagonalTiledSource(source), sampleDirectory))
        {
            CycleAccurateLy = true,
        };

        var observedFreshColumn = false;
        var observedFreshRow = false;
        var maxChangedRows = 0;
        var maxChangedColumns = 0;
        for (var frame = 1; frame <= 520; frame++)
        {
            scrolling.RunFrames(frame);
            still.RunFrames(frame);

            const ushort background = 0x9800;
            for (var column = 0; column < 32; column++)
            {
                var changedRows = 0;
                for (var row = 1; row < 18; row++)
                {
                    var address = (ushort)(background + row * 32 + column);
                    if (scrolling.Vram(address) != still.Vram(address))
                    {
                        changedRows++;
                    }
                }

                if (changedRows >= 8)
                {
                    observedFreshColumn = true;
                }

                maxChangedRows = Math.Max(maxChangedRows, changedRows);
            }

            for (var row = 0; row < 32; row++)
            {
                var changedColumns = 0;
                for (var column = 1; column < 32; column++)
                {
                    var address = (ushort)(background + row * 32 + column);
                    if (scrolling.Vram(address) != still.Vram(address))
                    {
                        changedColumns++;
                    }
                }

                if (changedColumns >= 8)
                {
                    observedFreshRow = true;
                }

                maxChangedColumns = Math.Max(maxChangedColumns, changedColumns);
            }

            if (observedFreshColumn && observedFreshRow)
            {
                break;
            }
        }

        Assert.True(observedFreshColumn, $"The diagonal Tiled Scene.Load sample did not stream a fresh wrapped column. Max changed rows: {maxChangedRows}.");
        Assert.True(observedFreshRow, $"The diagonal Tiled Scene.Load sample did not stream a fresh wrapped row. Max changed columns: {maxChangedColumns}.");
    }

    // Two 18-row columns provably fit one vertical blank (#1338), so a camera chasing a target
    // 16 px a frame away moves two tiles every frame, and every column it reveals is on the screen.
    [Fact]
    public void Game_boy_camera_set_position_streams_fast_horizontal_targets_without_one_tile_ceiling()
    {
        const int mapWidth = 64;
        const int mapHeight = 18;
        const int stepPixels = 16;
        var source = FastCameraSource(mapWidth, mapHeight, stepPixels, vertical: false);
        var rom = GameBoyRomCompiler.CompileSource(source);
        var cpu = new GameBoyTestCpu(rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };

        var scxWrites = cpu.RunUntilIoRegisterWrites(0xFF43, 12, maxInstructions: 50_000_000);
        var movementWrites = scxWrites.Where(value => value != 0).ToArray();

        Assert.True(movementWrites.Length >= 8, $"Expected at least 8 non-zero SCX writes, got: {string.Join(", ", scxWrites)}.");
        Assert.Equal((byte)stepPixels, movementWrites[0]);
        Assert.Equal((byte)(stepPixels * 8), movementWrites[7]);
        AssertVisibleTilesMatchGeneratedWorld(cpu, mapWidth, mapHeight, tileByRow: false, "fast horizontal camera");

        var unsafeWrites = cpu.VramWrites
            .Where(write => write is { Address: >= 0x9800 and < 0x9C00, Unsafe: true })
            .Take(8)
            .ToArray();
        Assert.True(
            unsafeWrites.Length == 0,
            "Fast camera streaming wrote background tiles outside VBlank: "
            + string.Join(", ", unsafeWrites.Select(write => $"0x{write.Address:X4}=0x{write.Value:X2} LY={write.Ly} cycles={write.Cycles}")));
    }

    [Fact]
    public void Game_boy_camera_set_position_streams_fast_vertical_targets_without_one_tile_ceiling()
    {
        const int mapWidth = 21;
        const int mapHeight = 64;
        const int stepPixels = 16;
        var source = FastCameraSource(mapWidth, mapHeight, stepPixels, vertical: true);
        var rom = GameBoyRomCompiler.CompileSource(source);
        var cpu = new GameBoyTestCpu(rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };

        var scyWrites = cpu.RunUntilIoRegisterWrites(0xFF42, 12, maxInstructions: 50_000_000);
        var movementWrites = scyWrites.Where(value => value != 0).ToArray();

        Assert.True(movementWrites.Length >= 8, $"Expected at least 8 non-zero SCY writes, got: {string.Join(", ", scyWrites)}.");
        Assert.Equal((byte)stepPixels, movementWrites[0]);
        Assert.Equal((byte)(stepPixels * 8), movementWrites[7]);
        AssertVisibleTilesMatchGeneratedWorld(cpu, mapWidth, mapHeight, tileByRow: true, "fast vertical camera");

        var unsafeWrites = cpu.VramWrites
            .Where(write => write is { Address: >= 0x9800 and < 0x9C00, Unsafe: true })
            .Take(8)
            .ToArray();
        Assert.True(
            unsafeWrites.Length == 0,
            "Fast vertical camera streaming wrote background tiles outside VBlank: "
            + string.Join(", ", unsafeWrites.Select(write => $"0x{write.Address:X4}=0x{write.Value:X2} LY={write.Ly} cycles={write.Cycles}")));
    }

    [Fact]
    public void Game_boy_dead_zone_follow_sample_keeps_scroll_still_inside_band_then_follows_both_axes()
    {
        var samplePath = TestRepository.File("samples/deadzone-follow/deadzone.rcs");
        var sampleDirectory = Path.GetDirectoryName(samplePath)
            ?? throw new InvalidOperationException("Could not locate dead-zone follow sample directory.");
        var source = File.ReadAllText(samplePath);

        Assert.Contains("Scene.Load(\"assets/maps/deadzone.tmj\");", source, StringComparison.Ordinal);

        var cpu = new GameBoyTestCpu(GameBoyRomCompiler.CompileSource(source, sampleDirectory))
        {
            CycleAccurateLy = true,
        };

        for (var startupFrame = 0; startupFrame < 240 && cpu.Oam(0xFE01) == 0; startupFrame++)
        {
            cpu.RunAdditionalFrames(1);
        }

        Assert.NotEqual(0, cpu.Oam(0xFE01));
        var earlySpriteX = cpu.Oam(0xFE01);
        var earlySpriteY = cpu.Oam(0xFE00);

        cpu.RunAdditionalFrames(10);
        Assert.Equal(0, cpu.IoRegister(0xFF43)); // SCX
        Assert.Equal(0, cpu.IoRegister(0xFF42)); // SCY
        Assert.True(cpu.Oam(0xFE01) > earlySpriteX, "The player point should move on screen while still inside the horizontal dead-zone.");
        Assert.True(cpu.Oam(0xFE00) > earlySpriteY, "The player point should move on screen while still inside the vertical dead-zone.");

        cpu.RunAdditionalFrames(43);
        var followedX = cpu.IoRegister(0xFF43);
        var followedY = cpu.IoRegister(0xFF42);
        Assert.InRange(followedX, (byte)1, (byte)64);
        Assert.InRange(followedY, (byte)1, (byte)64);
        Assert.Equal(followedX, followedY);

        // Move to the final fine-scroll pixel before a diagonal tile crossing. The visible camera
        // now publishes both axes together every frame; the column and row VRAM payloads still
        // commit one edge per VBlank behind that smooth scroll rather than stalling it.
        for (var alignmentFrame = 0;
             alignmentFrame < 8 && (cpu.IoRegister(0xFF43) & 0x07) != 0x07;
             alignmentFrame++)
        {
            cpu.RunAdditionalFrames(1);
        }

        followedX = cpu.IoRegister(0xFF43);
        followedY = cpu.IoRegister(0xFF42);
        Assert.Equal(0x07, followedX & 0x07);
        Assert.Equal(followedX, followedY);

        const int maximumLeadingAxisPublicationFrames = 4;
        for (var publicationFrame = 0;
             publicationFrame < maximumLeadingAxisPublicationFrames
             && cpu.IoRegister(0xFF43) <= followedX;
             publicationFrame++)
        {
            cpu.RunAdditionalFrames(1);
        }

        var leadingAxisDiagnostics = $"SCX={cpu.IoRegister(0xFF43)} SCY={cpu.IoRegister(0xFF42)} cycles={cpu.Cycles}";
        Assert.True(cpu.IoRegister(0xFF43) > followedX, $"The leading column should publish within the bounded preparation window. {leadingAxisDiagnostics}");
        // The freeze fix publishes both axes of the visible camera together every frame, so the
        // trailing row's scroll advances alongside the leading column instead of stalling behind it.
        // The column and row VRAM payloads still commit one edge per VBlank behind that smooth scroll.
        Assert.True(
            cpu.IoRegister(0xFF42) > followedY,
            $"The trailing row should publish together with the leading column. {leadingAxisDiagnostics}");
        Assert.Equal(cpu.IoRegister(0xFF43), cpu.IoRegister(0xFF42));
    }

    private static string FastCameraSource(int mapWidth, int mapHeight, int stepPixels, bool vertical)
    {
        var columns = string.Join(
            Environment.NewLine,
            Enumerable.Range(0, mapWidth)
                .Select(column =>
                {
                    var tiles = string.Join(
                        ", ",
                        Enumerable.Range(0, mapHeight)
                            .Select(row => (vertical ? row + 1 : column + 1).ToString()));
                    return $"    Scene.Column({column}, {tiles});";
                }));
        var position = vertical
            ? $"Camera.SetPosition(0, cameraY);"
            : $"Camera.SetPosition(cameraX, 0);";
        var variable = vertical
            ? "u8 cameraY = 0;"
            : "u8 cameraX = 0;";
        var movement = vertical
            ? $"cameraY += {stepPixels};"
            : $"cameraX += {stepPixels};";

        return $$"""
                 void Main() {
                     Video.Init();
                 {{columns}}
                     Scene.Map({{mapWidth}}, 0, {{mapHeight}});
                     Camera.Init({{mapWidth}}, 0, {{mapHeight}});
                     {{variable}}
                     while (true) {
                         Video.WaitVBlank();
                         Camera.Apply();
                         {{movement}}
                         {{position}}
                     }
                 }
                 """;
    }

    private static void AssertVisibleTilesMatchGeneratedWorld(GameBoyTestCpu cpu, int mapWidth, int mapHeight, bool tileByRow, string label)
    {
        // Compare VRAM with the camera the scroll shows when a frame starts.
        cpu.RunUntilLy(0);
        AssertScreenShows(cpu, mapWidth, mapHeight, (column, row) => (byte)((tileByRow ? row : column) + 1), label);
    }

    private static void AssertVisibleTilesMatchTiledWorld(GameBoyTestCpu cpu, GameBoyTiledMap map, string label) =>
        AssertScreenShows(cpu, map.Width, map.Height, (column, row) => (byte)map.WorldTileIds[row * map.Width + column], label);

    // The screen shows the world tiles under the scroll registers. The cameras of these programs stay
    // below x and y 256, so SCX and SCY are the world pixel the screen starts at.
    private static void AssertScreenShows(GameBoyTestCpu cpu, int mapWidth, int mapHeight, Func<int, int, byte> tile, string label)
    {
        var scx = cpu.IoRegister(0xFF43);
        var scy = cpu.IoRegister(0xFF42);
        var screenColumns = scx % 8 == 0 ? 20 : 21;
        var screenRows = scy % 8 == 0 ? 18 : 19;
        var mismatches = new List<string>();
        for (var screenRow = 0; screenRow < screenRows && mismatches.Count < 12; screenRow++)
        {
            for (var screenColumn = 0; screenColumn < screenColumns && mismatches.Count < 12; screenColumn++)
            {
                var sourceColumn = (scx / 8 + screenColumn) % mapWidth;
                var sourceRow = (scy / 8 + screenRow) % mapHeight;
                var bufferColumn = (scx / 8 + screenColumn) % 32;
                var bufferRow = (scy / 8 + screenRow) % 32;
                var expected = tile(sourceColumn, sourceRow);
                var actual = cpu.Vram((ushort)(0x9800 + bufferRow * 32 + bufferColumn));
                if (actual != expected)
                {
                    mismatches.Add(
                        $"{label}: scx={scx} scy={scy} screen=({screenColumn},{screenRow}) source=({sourceColumn},{sourceRow}) "
                        + $"expected=0x{expected:X2} actual=0x{actual:X2}");
                }
            }
        }

        Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));
    }

    private static string StationarySource(string source)
    {
        var stationary = source
            .Replace("Camera.SetPosition(0, cameraY);", "Camera.SetPosition(0, 0);", StringComparison.Ordinal);
        return ReplaceDirectionConditionWithFalse(stationary);
    }

    private static string StationaryFreeScrollSource(string source)
    {
        return source
            .Replace("cameraX += stepX;", "cameraX = 0;", StringComparison.Ordinal)
            .Replace("cameraY += stepY;", "cameraY = 0;", StringComparison.Ordinal);
    }

    private static string StationaryTallTiledSource(string source)
    {
        return ReplaceDirectionConditionWithFalse(source);
    }

    private static string StationaryDiagonalTiledSource(string source)
    {
        return source
            .Replace("cameraX += 1;", "cameraX = 0;", StringComparison.Ordinal)
            .Replace("cameraY += 1;", "cameraY = 0;", StringComparison.Ordinal)
            .Replace("cameraX -= 1;", "cameraX = 0;", StringComparison.Ordinal)
            .Replace("cameraY -= 1;", "cameraY = 0;", StringComparison.Ordinal);
    }

    private static string ReplaceDirectionConditionWithFalse(string source)
    {
        return Regex.Replace(source, @"if\s*\(\s*direction\s*==\s*1\s*\)", "if (false)");
    }
}
