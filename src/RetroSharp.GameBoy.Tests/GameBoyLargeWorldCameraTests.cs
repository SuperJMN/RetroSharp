namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.TestSupport;
using Xunit;

public sealed class GameBoyLargeWorldCameraTests
{
    [Fact]
    public void Camera_accepts_logical_map_width_above_byte_range()
    {
        var rom = GameBoyRomCompiler.CompileSource(WideCameraSource(256));

        Assert.True(rom.Length >= 32 * 1024);
    }

    [Fact]
    public void Camera_streams_logical_column_256_when_moving_from_255_to_256()
    {
        var cpu = new GameBoyTestCpu(GameBoyRomCompiler.CompileSource(WideCameraSource(1888)))
        {
            CycleAccurateLy = true,
        };

        // Placing the camera two tiles on takes this program past its vertical blank, so each
        // move commits its columns a frame later (#1329): the 1888 px walk takes 236 frames.
        cpu.RunFrames(260);

        Assert.Equal(4, cpu.Vram(0x9800));
        Assert.Equal(0x60, cpu.IoRegister(0xFF43));
    }

    [Fact]
    public void Camera_streams_logical_column_256_when_moving_from_256_to_255()
    {
        var source = WideCameraSource(
            requestedX: 2056,
            beforeApply: "if (ticks == 300) { cameraX = 2055; }",
            afterApply: "ticks += 1;",
            declarations: "i16 ticks = 0;");
        var cpu = new GameBoyTestCpu(GameBoyRomCompiler.CompileSource(source))
        {
            CycleAccurateLy = true,
        };

        // Two tiles every other frame (#1329): the camera reaches 2056 by frame 257, then steps back.
        cpu.RunFrames(306);

        Assert.Equal(4, cpu.Vram(0x9800));
        Assert.Equal(0x07, cpu.IoRegister(0xFF43));
    }

    [Fact]
    public void Vertical_stream_keeps_logical_source_column_256_after_horizontal_camera_crossing()
    {
        var cpu = new GameBoyTestCpu(GameBoyRomCompiler.CompileSource(WideDiagonalCameraSource()))
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };

        // The diagonal walk reaches x 2048 by frame 512 (#1329), then scrolls down one tile.
        cpu.RunFrames(560);

        Assert.Equal(7, cpu.Vram(0x9A60));
        // The row of a 312-column map fits the vertical blank (#1339).
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    [Fact]
    public void Banked_vertical_stream_uses_physical_map_stride_when_camera_width_is_narrower()
    {
        var build = GameBoyBankCrossing.Compile(
            BankedVerticalCameraSource(
                physicalMapWidth: 100,
                logicalCameraWidth: 80,
                cameraX: 480,
                markerColumn: 0,
                verticalTriggerTick: 200,
                repeatsHorizontally: true),
            GameBoyBankCrossing.DataBanks);
        GameBoyBankCrossing.AssertProgramBanks(build, switchableBanks: 1);
        GameBoyBankCrossing.AssertDataBankedApartFromProgram(build, "read-only:map_data");
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };

        cpu.RunFrames(200);
        var writesBeforeVerticalStream = cpu.VramWrites.Count;
        var bankWritesBeforeVerticalStream = cpu.RomBankWrites.Count;
        cpu.RunFrames(220);

        GameBoyBankCrossing.AssertSelectedDataBanks(cpu, build, bankWritesBeforeVerticalStream);
        Assert.Equal(20, cpu.Vram(0x9A60));
        Assert.Equal(7, cpu.Vram(0x9A70));
        Assert.Equal(0, cpu.ResetCount);
        Assert.DoesNotContain(
            cpu.VramWrites.Skip(writesBeforeVerticalStream),
            write => write.Unsafe);
    }

    [Fact]
    public void Banked_vertical_stream_keeps_logical_source_column_256_in_a_312_column_map()
    {
        var build = GameBoyBankCrossing.Compile(
            BankedVerticalCameraSource(
                physicalMapWidth: 312,
                logicalCameraWidth: 312,
                cameraX: 2048,
                markerColumn: 256,
                verticalTriggerTick: 280),
            GameBoyBankCrossing.DataBanks);
        GameBoyBankCrossing.AssertProgramBanks(build, switchableBanks: 1);
        GameBoyBankCrossing.AssertDataBankedApartFromProgram(build, "read-only:map_data");
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };

        // A column of a map in a switchable bank still takes most of a vertical blank, so the
        // camera walks one column a frame (#1329): it reaches x 2048 by frame 257, before the row.
        cpu.RunFrames(280);
        var writesBeforeVerticalStream = cpu.VramWrites.Count;
        var bankWritesBeforeVerticalStream = cpu.RomBankWrites.Count;
        cpu.RunFrames(300);

        GameBoyBankCrossing.AssertSelectedDataBanks(cpu, build, bankWritesBeforeVerticalStream);
        Assert.Equal(7, cpu.Vram(0x9A60));
        Assert.Equal(0, cpu.ResetCount);
        Assert.DoesNotContain(
            cpu.VramWrites.Skip(writesBeforeVerticalStream),
            write => write.Unsafe);
    }

    // A camera initialized again starts over at (0, 0) as the boot starts it (#2124, #2143): it shows the world there,
    // not the columns the old camera left in the background map. Over runner's stage1, whose tilemap the fixed bank
    // holds, and over a world of coins, whose tilemap and program lie in switchable banks, or whose animated tile puts
    // it under the packed camera, where the program takes a coin and sets a tile on the first screen before the walk,
    // the camera walks to x 2000 and settles, or is still walking 8 pixels a frame with a column in flight, when the
    // program initializes it again, in the middle of a frame, and keeps it at 0. Over stage1 the program sets a tile
    // on the screen just before, whose redraw, stamped with a left column whose low byte lies 6 short of 0, would land
    // on the first screen in the vertical blank after the restart. On every frame after that the LCD shows the world's
    // tiles at (0, 0) in every cell, the taken coin as sky and the set tiles as dust or dirt, and on a walk from there.
    // The LCD turns off only in a vertical blank, and nothing reaches VRAM while it draws.
    [Theory]
    [InlineData("runner's stage1", false)]
    [InlineData("a scene of coins", true)]
    [InlineData("a scene of animated coins", false)]
    public void A_camera_initialized_again_shows_the_world_at_its_start(string worldKind, bool banked)
    {
        // The world of coins: tile-pieces' plain tiles in stripes of three, so neighbouring columns and columns a
        // tilemap's 32 apart differ, with a coin at cell (3, 5), ground at (7, 9) that the program sets to dust, and sky
        // and dust at (240, 0) and (241, 0); its animated variant has CollectiblePrograms' tiles with plain tile 5
        // animated.
        object Property(string name, string value) => new { name, type = "string", value };
        object[]? tiles = worldKind != "a scene of animated coins" ? null :
        [
            new { id = 0, properties = new[] { Property("name", "sky") } },
            new { id = 1, properties = new[] { Property("retrosharpCollision", "Solid") } },
            new { id = 2, properties = new[] { Property("kind", "Coin"), Property("collected", "sky") } },
            new { id = 3, properties = new[] { Property("kind", "Gem"), Property("collected", "dust") } },
            new { id = 4, properties = new[] { Property("kind", "Dust"), Property("name", "dust") } },
            new { id = 5, animation = new[] { new { tileid = 5, duration = 250 }, new { tileid = 6, duration = 250 } } },
        ];
        const int coinsWidth = 248;
        const int coinsHeight = 18;
        int[] stripes = [2, 6, 7];
        // Each cell the program changes, and a cell that holds the tile it changes it into: the sky of stage1's tile
        // (130, 4) into the dirt of tile (93, 18); the coin into sky and the ground into dust.
        var (directory, mapFile, camera, change, changeAgain, changed) = worldKind == "runner's stage1"
            ? (RunnerStage1WithDirt(), "stage1.tmx", "312, 0, 32", "", """bool dirtied = Scene.SetTile(2088, 64, "dirt");""",
                new[] { (260, 8, 186, 36), (261, 8, 187, 36), (260, 9, 186, 37), (261, 9, 187, 37) })
            : (CollectiblePrograms.Worlds(
                    "tile-pieces", 8, coinsWidth, coinsHeight,
                    (CollectiblePrograms.MapFileName, Enumerable.Range(0, coinsWidth * coinsHeight).Select(cell => (Column: cell % coinsWidth, Row: cell / coinsWidth) switch
                    {
                        (3, 5) => 3,
                        (7, 9) => 2,
                        (240, 0) => 1,
                        (241, 0) => 5,
                        var (column, row) => stripes[(column + row) % stripes.Length],
                    }).ToArray(), tiles)),
                CollectiblePrograms.MapFileName,
                $"{coinsWidth}, 0, {coinsHeight}",
                """
                i16 taken = Scene.Collect(24, 40, 8, 8, TileKind.Coin);
                bool dusted = Scene.SetTile(56, 72, "dust");
                """,
                "",
                new[] { (3, 5, 240, 0), (7, 9, 241, 0) });
        var source = """
            enum TileKind { None, Coin, Gem, Dust }

            void Main()
            {
                u16 targetX = 0;
                u8 again = 0;
                u8 spin = 0;
                Video.Init();
                Scene.Load("WORLD");
                Camera.Init(CAMERA);
                CHANGE
                while (true)
                {
                    if (again == 1)
                    {
                        spin = 0;
                        while (spin < 200)
                        {
                            spin = spin + 1;
                        }

                        CHANGE_AGAIN
                        Camera.Init(CAMERA);
                        again = 2;
                    }

                    Camera.SetPosition((i16)targetX, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                }
            }
            """.Replace("WORLD", mapFile, StringComparison.Ordinal).Replace("CAMERA", camera, StringComparison.Ordinal).Replace("CHANGE_AGAIN", changeAgain, StringComparison.Ordinal).Replace("CHANGE", change, StringComparison.Ordinal);
        var map = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
                source, directory, sdkLibraryRegistry: null,
                sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null)
            .LibraryImage.Map!;
        int[] ids = [.. map.TileIds];
        foreach (var (column, row, fromColumn, fromRow) in changed)
        {
            ids[(row * map.Width) + column] = ids[(fromRow * map.Width) + fromColumn];
        }

        Assert.True(
            changed.All(cell => ids[(cell.Item2 * map.Width) + cell.Item1] != map.TileIds[(cell.Item2 * map.Width) + cell.Item1]),
            "A cell the program changes no longer looks unlike what it turns into.");
        map = map with { TileIds = ids };
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import],
            programCapacity: banked ? GameBoyBankCrossing.DataBanks : null);
        var tileMap = build.Report.ReadOnlyDataPlan.Entry(GameBoyReadOnlyDataPlan.TileMapLabel).PhysicalRange!;
        Assert.True(
            (tileMap.Kind == GameBoyReadOnlyDataPlacementKind.Banked) == banked,
            $"The tilemap lies in {tileMap.Kind} ROM, so the restart no longer copies it {(banked ? "from a switchable bank" : "from the fixed bank")}.");
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name.Split('.')[^1], variable => variable.Address, StringComparer.Ordinal);
        // LY reads 0 while the LCD is off, as on the DMG; the boot ROM hands over with the LCD on.
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true, LyReadsZeroWhileLcdOff = true };
        cpu.SetIoRegister(0xFF40, 0x91);
        var frame = 0;

        void SetTarget(int x)
        {
            cpu.SetWram(variables["targetX"], (byte)x);
            cpu.SetWram((ushort)(variables["targetX"] + 1), (byte)(x >> 8));
        }

        void Frame()
        {
            cpu.RunPhysicalFrame();
            frame++;
        }

        void Walk(int from, int to, int pixelsPerFrame, bool check)
        {
            for (var x = from; x != to;)
            {
                x += Math.Clamp(to - x, -pixelsPerFrame, pixelsPerFrame);
                SetTarget(x);
                Frame();
                if (check)
                {
                    GameBoyShownCamera.AssertScreenShowsWorld(cpu, build, map, $"frame {frame}");
                }
            }
        }

        void Restart(string context)
        {
            SetTarget(0);
            var writes = cpu.IoWrites.Count;
            cpu.SetWram(variables["again"], 1);
            for (var i = 0; i < 10 && cpu.Wram(variables["again"]) != 2; i++)
            {
                Frame();
            }

            Assert.True(cpu.Wram(variables["again"]) == 2, $"{context}: the program no longer initializes its camera again.");
            for (var i = 0; i < 30; i++)
            {
                Frame();
                Assert.True(GameBoyShownCamera.Read(cpu, build, $"{context}, frame {frame}") == (0, 0), $"{context}, frame {frame}: the screen does not show the camera at (0, 0).");
                GameBoyShownCamera.AssertScreenShowsWorld(cpu, build, map, $"{context}, frame {frame}");
            }

            // Every line drawn from the restart on scrolls by (0, 0), not only the line each frame is sampled on.
            var restart = cpu.IoWrites.Skip(writes).SkipWhile(write => write.Register != 0xFF40 || (write.Value & 0x80) != 0).ToList();
            Assert.True(restart.Count > 0, $"{context}: the LCD never turned off for the restart.");
            Assert.All(
                restart.Where(write => write.Register is 0xFF42 or 0xFF43),
                write => Assert.True(write.Value == 0, $"{context}: {(write.Register == 0xFF43 ? "SCX" : "SCY")} became {write.Value} on line {write.Ly} after the restart."));
        }

        for (var i = 0; i < 10; i++)
        {
            Frame();
        }

        GameBoyShownCamera.AssertScreenShowsWorld(cpu, build, map, "before the walk");
        Walk(0, 2000, 8, check: false);
        for (var i = 0; i < 30; i++)
        {
            Frame();
        }

        Restart("after the camera settled at x 2000");
        Walk(0, 480, 2, check: true);
        Walk(480, 800, 8, check: false);
        Restart("from a walk at 8 pixels a frame");
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.All(
            cpu.IoWrites.Where(write => write.Register == 0xFF40 && (write.Value & 0x80) == 0 && write.LcdEnabled),
            write => Assert.True(write.Ly >= 144, $"The LCD turned off on line {write.Ly}, outside the vertical blank."));
        Assert.Equal(0, cpu.ResetCount);
    }

    private const int TallRows = 60;

    // A camera that follows a target down a world of 60 rows, runner-lift's cave (#2270), and back up reaches the
    // world's bottom, camera Y (60 - 18) * 8 = 336, past the byte, and the screen shows the world's rows on every frame
    // of the walk, the only world or the one a game activates after a world shorter than the screen, where the camera
    // first stays at its centred start, camera Y -8, below a target far down (#3662). The world's tiles run in diagonal stripes of three,
    // so a row the camera did not stream, which holds the row 32 above or below it, shows the wrong tiles. Nothing
    // reaches VRAM while the picture is drawn. The game's own Camera.VerticalScrollMax() over the same world still
    // fails, naming that call.
    [Theory]
    [InlineData(false, 0, (TallRows - 18) * 8)]
    [InlineData(true, -8, -8)]
    public void A_camera_following_a_target_walks_a_60_row_world_from_top_to_bottom(bool activated, int firstWorldTop, int firstWorldLimit)
    {
        const int width = 20;
        int[] stripes = [2, 6, 7];
        int[] Stripes(int rows) => [.. Enumerable.Range(0, width * rows).Select(cell => stripes[(cell % width + cell / width) % stripes.Length])];
        var directory = CollectiblePrograms.Worlds(
            "tile-pieces", 8, ("short.tmj", width, 16, Stripes(16), null), ("tall.tmj", width, TallRows, Stripes(TallRows), null));
        var source = ScriptedGame.Source(
            $$"""
            {{(activated ? "SceneAsset Short = Scene.Load(\"short.tmj\");" : "")}}
            SceneAsset Tall = Scene.Load("tall.tmj");

            struct Walker : ICameraTarget
            {
                i16 x;
                i16 y;
                inline pure i16 X() => x;
                inline pure i16 Y() => y;
            }
            """,
            "Walker walker; u8 phase; i16 startY; i16 bottomY; i16 topY;",
            (activated ? "Scene.Activate(Short); " : "") + "walker.x = 80; walker.y = 200; Camera.Follow(walker);",
            "startY = Camera.Y();" + (activated ? " Scene.Activate(Tall);" : ""),
            $"phase = 1; if (walker.y < {TallRows * 8 - 1}) {{ walker.y += 2; return; }}",
            ScriptedGame.Wait(60),
            "bottomY = Camera.Y(); phase = 2;",
            "if (walker.y > 0) { walker.y -= 2; return; }",
            ScriptedGame.Wait(60),
            "topY = Camera.Y(); phase = 3;");
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source, directory, sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null);
        var map = program.LibraryImage.Scenes?.Maps.Single(world => world.Name == "Tall") ?? program.LibraryImage.Map!;
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        int Word(string name) => (short)(cpu.Wram(variables["game." + name]) | cpu.Wram((ushort)(variables["game." + name] + 1)) << 8);

        var lowest = 0;
        var checkedFrames = 0;
        for (var frame = 0; frame < 3_000 && cpu.Wram(variables["game.phase"]) != 3; frame++)
        {
            cpu.RunPhysicalFrame();
            Assert.False(cpu.VramWrites.Any(write => write.Unsafe), $"frame {frame}: a VRAM write reached the picture while it was drawn.");
            if (cpu.Wram(variables["game.phase"]) is 1 or 2 && GameBoyShownCamera.LcdOn(cpu))
            {
                var shown = GameBoyShownCamera.Read(cpu, build, $"frame {frame}");
                lowest = Math.Max(lowest, shown.Y);
                GameBoyShownCamera.AssertScreenShowsWorld(cpu, build, map, $"frame {frame}, camera Y {shown.Y}", shown);
                checkedFrames++;
            }
        }

        Assert.Equal(3, cpu.Wram(variables["game.phase"]));
        Assert.InRange(Word("startY"), firstWorldTop, firstWorldLimit);
        Assert.Equal((TallRows - 18) * 8, Word("bottomY"));
        Assert.Equal((TallRows - 18) * 8, lowest);
        Assert.Equal(0, Word("topY"));
        Assert.True(checkedFrames > 400, $"the screen was checked on {checkedFrames} frames of the walk");
        Assert.Equal(0, cpu.ResetCount);

        // The game's own call of the query keeps its byte limit, and the error names that call and is placed on it.
        var ownQuery = DiagnosticAssert.ThrowsAt(
            () => ExplicitPortable2DTestHost.GameBoy.CompileSource(
                source.Replace("phase = 3;", "phase = 3; i16 limit = Camera.VerticalScrollMax();"), directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import]),
            DiagnosticCodes.SdkOperationTarget,
            "Camera.VerticalScrollMax()");
        Assert.StartsWith("Camera.VerticalScrollMax() would be 336px, which exceeds its 8-bit result; use a scene", ownQuery.Message);
    }

    // runner's stage1, with its tile 103, the dirt of tile (93, 18), named "dirt".
    private static string RunnerStage1WithDirt()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-runner-dirt-").FullName;
        var maps = TestRepository.Path("benchmarks/runner/assets/maps");
        File.Copy(Path.Combine(maps, "stage1.png"), Path.Combine(directory, "stage1.png"));
        File.Copy(Path.Combine(maps, "stage1.tmx"), Path.Combine(directory, "stage1.tmx"));
        var tileset = File.ReadAllText(Path.Combine(maps, "stage1.tsx"));
        const string dirt = " <tile id=\"103\">\n";
        Assert.Contains(dirt, tileset, StringComparison.Ordinal);
        File.WriteAllText(
            Path.Combine(directory, "stage1.tsx"),
            tileset.Replace(dirt, dirt + "  <properties>\n   <property name=\"name\" value=\"dirt\"/>\n  </properties>\n", StringComparison.Ordinal));
        return directory;
    }

    private static string WideCameraSource(
        int requestedX,
        string beforeApply = "",
        string afterApply = "",
        string declarations = "")
    {
        return $$"""
                 void Main() {
                     Video.Init();
                     Scene.Column(0, 1);
                     Scene.Column(256, 4);
                     Scene.Column(311, 1);
                     Scene.Map(312, 0, 1);
                     Camera.Init(312, 0, 1);
                     i16 cameraX = {{requestedX}};
                     {{declarations}}
                     while (true) {
                         Video.WaitVBlank();
                         {{beforeApply}}
                         Camera.SetPosition(cameraX, 0);
                         Camera.Apply();
                         {{afterApply}}
                     }
                 }
                 """;
    }

    private static string WideDiagonalCameraSource()
    {
        var ordinaryColumn = string.Join(", ", Enumerable.Repeat("1", 22));
        var markerColumn = string.Join(", ", Enumerable.Repeat("0", 19).Append("7").Concat(Enumerable.Repeat("0", 2)));
        return $$"""
                 void Main() {
                     Video.Init();
                     Scene.Column(0, {{ordinaryColumn}});
                     Scene.Column(256, {{markerColumn}});
                     Scene.Column(311, {{ordinaryColumn}});
                     Scene.Map(312, 0, 22);
                     Camera.Init(312, 0, 22);
                     i16 cameraX = 2048;
                     i16 cameraY = 0;
                     i16 ticks = 0;
                     while (true) {
                         Video.WaitVBlank();
                         if (ticks == 540) { cameraY = 8; }
                         Camera.SetPosition(cameraX, cameraY);
                         Camera.Apply();
                         ticks += 1;
                     }
                 }
                 """;
    }

    private static string BankedVerticalCameraSource(
        int physicalMapWidth,
        int logicalCameraWidth,
        int cameraX = 0,
        int? markerColumn = null,
        int verticalTriggerTick = 130,
        bool repeatsHorizontally = false)
    {
        const int mapHeight = 22;
        var columns = string.Join(
            Environment.NewLine,
            Enumerable.Range(0, physicalMapWidth)
                .Select(column =>
                {
                    var tiles = Enumerable.Range(1, mapHeight)
                        .Select((tile, row) => column == markerColumn && row == 19 ? 7 : tile);
                    return $"Scene.Column({column}, {string.Join(", ", tiles)});";
                }));
        var repeat = repeatsHorizontally ? "Scene.RepeatHorizontally();" : "";
        return $$"""
                 void Main() {
                     Video.Init();
                     {{columns}}
                     Scene.Map({{physicalMapWidth}}, 0, {{mapHeight}});
                     {{repeat}}
                     Camera.Init({{logicalCameraWidth}}, 0, {{mapHeight}});
                     i16 cameraX = {{cameraX}};
                     u8 cameraY = 0;
                     i16 ticks = 0;
                     while (true) {
                         Video.WaitVBlank();
                         Camera.Apply();
                         if (ticks == {{verticalTriggerTick}}) { cameraY = 8; }
                         Camera.SetPosition(cameraX, cameraY);
                         ticks += 1;
                     }
                 }
                 """;
    }
}
