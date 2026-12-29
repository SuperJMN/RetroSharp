namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestSupport;
using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.Z80Family.Sdk;
using RetroSharp.TestFixtures;
using Xunit;

[LongRunning]
public sealed class GameBoyWorldActivationTests
{
    [Fact]
    public void Two_declared_worlds_with_explicit_activation_compile_to_a_game_boy_cartridge()
    {
        var directory = WriteTinyStaticWorlds();
        const string source = """
                              import RetroSharp.Portable2D;

                              SceneAsset Stage1 = Scene.Load("stage1.tmj");
                              SceneAsset Stage2 = Scene.Load("stage2.tmj");

                              void Main()
                              {
                                  Video.Init();
                                  Scene.BeginActivate(Stage1);
                                  bool ready = Scene.AdvanceActivation();
                                  Scene.BeginActivate(Stage1);
                                  Scene.BeginActivate(Stage2);
                                  ready = Scene.AdvanceActivation();
                              }
                              """;

        var rom = GameBoyRomCompiler.CompileSource(source, directory);

        Assert.Equal((byte)0xCE, rom[0x0104]);
        Assert.Equal(32 * 1024, rom.Length);
        Assert.Equal(0x00, rom[0x0147]);
    }

    // Scene.Width and Scene.Height answer the size of the scene a statement loads as of a declared one: the analyses
    // read its map as the declaration the compiler writes for the statement (#4946).
    [Fact]
    public void Scene_size_answers_the_scene_a_statement_loads()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              void Main()
                              {
                                  Video.Init();
                                  Scene.Load("stage2.tmj");
                                  i16 width = Scene.Width();
                                  i16 height = Scene.Height();
                                  u8 done = 1;
                                  while (true) { Video.WaitVBlank(); }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, WriteDistinctWorlds());
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom);
        cpu.RunUntilWramEquals(variables["done"], 1);

        Assert.Equal((192, 160), (Word(cpu, variables["width"]), Word(cpu, variables["height"])));
    }

    // A statement the program never runs, in a function it never calls or an arm a constant condition does not take,
    // loads no scene, so Scene.Width has none to answer (#4946).
    [Theory]
    [InlineData("void Unused() { Scene.Load(\"stage2.tmj\"); }", "")]
    [InlineData("", "if (false) { Scene.Load(\"stage2.tmj\"); }")]
    public void Scene_size_is_refused_where_only_a_statement_the_program_never_runs_loads_a_scene(string functions, string setup)
    {
        var source = $$"""
                       import RetroSharp.Portable2D;

                       {{functions}}

                       void Main()
                       {
                           Video.Init();
                           {{setup}}
                           i16 width = Scene.Width();
                           while (true) { Video.WaitVBlank(); }
                       }
                       """;

        var error = Assert.Throws<CompilerDiagnosticException>(() => ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, WriteDistinctWorlds()));

        Assert.Contains("this program loads none", error.Diagnostics[0].Message, StringComparison.Ordinal);
    }

    // Scene.Width and Scene.Height answer the active scene's size (#3021), and before the first commit the size of
    // the scene the program starts in, the first declared one in a program that runs its own loop.
    [Fact]
    public void Stage1_stage2_stage1_commits_visuals_collision_camera_size_and_animation_without_hidden_ticks()
    {
        var directory = WriteDistinctWorlds();
        const string source = """
                              import RetroSharp.Portable2D;

                              SceneAsset Stage1 = Scene.Load("stage1.tmj");
                              SceneAsset Stage2 = Scene.Load("stage2.tmj");

                              void Main()
                              {
                                  Video.Init();
                                  Camera.Init(24, 0, 20);
                                  u8 phase = 0;
                                  i16 observedFlags = 0;
                                  i16 observedVerticalMax = 0;
                                  i16 startWidth = Scene.Width();
                                  i16 startHeight = Scene.Height();
                                  i16 observedWidth = 0;
                                  i16 observedHeight = 0;

                                  Scene.BeginActivate(Stage1);
                                  while (!Scene.AdvanceActivation()) { }
                                  observedFlags = Scene.TileFlagsAt(0, 0);
                                  observedVerticalMax = Camera.VerticalScrollMax();
                                  observedWidth = Scene.Width();
                                  observedHeight = Scene.Height();
                                  phase = 1;
                                  while (phase == 1) { }
                                  Video.WaitVBlank();
                                  Video.WaitVBlank();

                                  Scene.BeginActivate(Stage1);
                                  Scene.BeginActivate(Stage2);
                                  while (!Scene.AdvanceActivation()) { }
                                  observedFlags = Scene.TileFlagsAt(0, 0);
                                  observedVerticalMax = Camera.VerticalScrollMax();
                                  observedWidth = Scene.Width();
                                  observedHeight = Scene.Height();
                                  phase = 2;
                                  while (phase == 2) { }
                                  Video.WaitVBlank();
                                  Video.WaitVBlank();

                                  Scene.BeginActivate(Stage1);
                                  while (!Scene.AdvanceActivation()) { }
                                  observedFlags = Scene.TileFlagsAt(0, 0);
                                  observedVerticalMax = Camera.VerticalScrollMax();
                                  observedWidth = Scene.Width();
                                  observedHeight = Scene.Height();
                                  phase = 3;
                                  while (true) { }
                              }
                              """;

        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
        Assert.Equal(0x00, build.Rom[0x0147]);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var phase = variables["phase"].Address;
        var flags = variables["observedFlags"].Address;
        var verticalMax = variables["observedVerticalMax"].Address;
        var width = variables["observedWidth"].Address;
        var height = variables["observedHeight"].Address;
        var prepared = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null);
        var plan = prepared.LibraryImage.Scenes!;

        // The scenes number their tiles alike (#3702), so what tells them apart is the pattern their first cell shows.
        byte[] FirstCellPattern(Portable2DGameBoyMapImage world) =>
            world.Patterns.AsSpan((world.TileMap[0] - plan.FirstTile) * 16, 16).ToArray();
        byte[] ShownFirstCellPattern(GameBoyTestCpu shown) =>
            [.. Enumerable.Range(0, 16).Select(offset => shown.Vram((ushort)((prepared.UsesSplitVideoTileRegions ? 0x9000 : 0x8000) + shown.Vram(0x9800) * 16 + offset)))];
        var stage1Tile = FirstCellPattern(plan.Maps[0]);
        var stage2Tile = FirstCellPattern(plan.Maps[1]);
        Assert.NotEqual(stage1Tile, stage2Tile);

        var cpu = new GameBoyTestCpu(build.Rom)
        {
            Marks = build.Report.CodeMarks,
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };
        var resets = cpu.ResetCount;

        cpu.RunUntilWramEquals(phase, 1);
        Assert.Equal((160, 144), (Word(cpu, variables["startWidth"].Address), Word(cpu, variables["startHeight"].Address)));
        Assert.Equal(stage1Tile, ShownFirstCellPattern(cpu));
        Assert.Equal(1, Word(cpu, flags));
        Assert.Equal(0, Word(cpu, verticalMax));
        Assert.Equal((160, 144), (Word(cpu, width), Word(cpu, height)));
        Assert.Equal(1, cpu.Wram(build.RamAddress("world activation.ActiveWorld")));
        var startupAndActivationWaits = cpu.VBlankWaitCompletions;

        cpu.SetWram(phase, 0);
        cpu.RunUntilWramEquals(phase, 2);
        Assert.Equal(stage2Tile, ShownFirstCellPattern(cpu));
        Assert.Equal(2, Word(cpu, flags));
        Assert.Equal(16, Word(cpu, verticalMax));
        Assert.Equal((192, 160), (Word(cpu, width), Word(cpu, height)));
        Assert.Equal(2, cpu.Wram(build.RamAddress("world activation.ActiveWorld")));
        Assert.Equal(startupAndActivationWaits + 2, cpu.VBlankWaitCompletions);

        cpu.SetWram(phase, 0);
        cpu.RunUntilWramEquals(phase, 3);
        Assert.Equal(stage1Tile, ShownFirstCellPattern(cpu));
        Assert.Equal(1, Word(cpu, flags));
        Assert.Equal(0, Word(cpu, verticalMax));
        Assert.Equal((160, 144), (Word(cpu, width), Word(cpu, height)));
        Assert.Equal(1, cpu.Wram(build.RamAddress("world activation.ActiveWorld")));
        Assert.Equal(startupAndActivationWaits + 4, cpu.VBlankWaitCompletions);
        Assert.Null(build.AudioUpdateAddress());
        Assert.Equal(resets, cpu.ResetCount);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    // runner-lift's exterior, 320 x 30 cells of 8 pixels, and its cave, 48 x 30 cells of 16 pixels, each with an
    // animated tile, used to overflow the fixed bank as two activatable worlds, whose WorldPack runtime kept their
    // pack's directory there (#2284). A walk across each world shows its tiles on every frame, its far columns
    // included, and the screen held still changes as its tile animates. Nothing reaches VRAM while the picture is drawn.
    [Fact]
    public void Two_activated_worlds_as_large_as_runner_lifts_exterior_and_cave_show_and_animate_their_tiles()
    {
        int[] Stripes(int width, int height, params int[] tiles) =>
            [.. Enumerable.Range(0, width * height).Select(cell => tiles[(cell % width + cell / width) % tiles.Length])];
        object[] Animated(int tile, int other) =>
            [new { id = tile, animation = new[] { new { tileid = tile, duration = 250 }, new { tileid = other, duration = 250 } } }];
        var directory = CollectiblePrograms.Worlds(
            ("exterior.tmj", "tile-pieces", 8, 320, 30, Stripes(320, 30, 2, 6, 7), Animated(1, 5)),
            ("cave.tmj", "collectibles", 16, 48, 30, Stripes(48, 30, 1, 2, 3), Animated(1, 2)));
        var source = ScriptedGame.Source(
            """
            SceneAsset Exterior = Scene.Load("exterior.tmj");
            SceneAsset Cave = Scene.Load("cave.tmj");

            struct Walker : ICameraTarget
            {
                i16 x;
                i16 y;
                inline pure i16 X() => x;
                inline pure i16 Y() => y;
            }
            """,
            "Walker walker; u8 phase;",
            "Scene.Activate(Exterior); walker.x = 80; walker.y = 120; Camera.Follow(walker);",
            "phase = 1; if (walker.x < 2556) { walker.x += 2; return; } phase = 2;",
            ScriptedGame.Wait(60),
            "walker.x = 80; walker.y = 72; Scene.Activate(Cave);",
            "phase = 3; if (walker.y < 476) { walker.x += 2; walker.y += 2; return; } phase = 4;",
            ScriptedGame.Wait(60),
            "phase = 5;");
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
        Assert.True(
            build.Report.Segments.Where(segment => segment.Owner == "worldpack:default").Select(segment => segment.Bank).Distinct().Count() > 1,
            "The scenes' pack fits one bank, so the walk no longer reads it across banks.");
        var plan = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null).LibraryImage.Scenes!;
        var phase = build.Report.UserVariables.Single(variable => variable.Name == "game.phase").Address;
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        var worlds = new[] { "Exterior", "Cave" }.Select(name => plan.Maps.Single(world => world.Name == name)).ToArray();
        var walkedFrames = new int[2];

        // What the screen held still showed, by camera, as each frame's background shades.
        var heldScreens = new[] { new HashSet<((int X, int Y) Camera, string Shades)>(), [] };

        for (var frame = 0; frame < 3_000 && cpu.Wram(phase) != 5; frame++)
        {
            cpu.RunPhysicalFrame();
            Assert.False(cpu.VramWrites.Any(write => write.Unsafe), $"frame {frame}: a VRAM write reached the picture while it was drawn.");
            if (cpu.Wram(phase) is not (>= 1 and <= 4) || !GameBoyShownCamera.LcdOn(cpu))
            {
                continue;
            }

            var world = (cpu.Wram(phase) - 1) / 2;
            var shown = GameBoyShownCamera.Read(cpu, build, $"frame {frame}");
            GameBoyShownCamera.AssertScreenShowsWorld(
                cpu, build, worlds[world], $"frame {frame}, {worlds[world].Name}, camera {shown}", shown);
            if (cpu.Wram(phase) % 2 == 1)
            {
                walkedFrames[world]++;
            }
            else
            {
                heldScreens[world].Add((shown, string.Concat(Enumerable.Range(0, 160 * 144).Select(pixel => cpu.BackgroundShade(pixel % 160, pixel / 160)))));
            }
        }

        Assert.Equal(5, cpu.Wram(phase));
        Assert.True(walkedFrames[0] > 1_200 && walkedFrames[1] > 190, $"the screen was checked on {walkedFrames[0]} frames of the exterior's walk and {walkedFrames[1]} of the cave's");
        Assert.All(heldScreens, (screens, world) => Assert.True(
            screens.Count > screens.Select(screen => screen.Camera).Distinct().Count(),
            $"{worlds[world].Name} showed one picture at each camera while held still, so its tile did not animate"));
        Assert.Equal(0, cpu.ResetCount);
    }

    // A program that activates runner-lift's exterior, 320 x 30 cells of 8 pixels, and its cave, 48 x 30 cells of
    // 16 pixels, read their collision slowly enough to lose every other frame (#2312). Followed by the camera across
    // each world, four camera boxes a step find the floor, whose height changes along each world, where each world
    // has it, and each walk takes as many frames as the same walk without them: the camera's own work still costs
    // its frames, the reads cost none.
    // The camera's top row is at the bottom of the shorter exterior in one run and at row 0 in the other, where a column
    // starts in the slack above the world, a row of the composite's height that the plane holds at the world's last.
    [Theory]
    [InlineData(230, 240, -1)]
    [InlineData(40, 40, 1)]
    public void Collision_and_camera_over_two_activated_worlds_as_large_as_runner_lifts_exterior_and_cave_lose_no_frame(int exteriorWalkerY, int caveWalkerY, int walkerStepY)
    {
        // Each world's first solid row at each of its columns, of cells of its own size: sky above it, ground below.
        (int Cell, Func<int, int> FloorRow)[] floors = [(8, column => 20 + column / 4 % 6), (16, column => 12 + column / 2 % 7)];
        int[] Floor(int world, int width, int height) =>
            [.. Enumerable.Range(0, width * height).Select(cell => cell / width >= floors[world].FloorRow(cell % width) ? 2 : 1)];
        var directory = CollectiblePrograms.Worlds(
            ("exterior.tmj", "tile-pieces", 8, 320, 30, Floor(0, 320, 30), null),
            ("cave.tmj", "collectibles", 16, 48, 30, Floor(1, 48, 30), null));
        int[] screenXs = [8, 48, 88, 128];
        (int Y, int Height, int Rows)[] boxes = [(168, 16, 30), (232, 8, 60)];
        string Source(bool readCollision)
        {
            string Walk(int world, int endX) => $$"""
                if (walker.x < {{endX}})
                {
                    walker.x += 4;
                    walker.y += {{walkerStepY}};
                    cameraX = Camera.X();
                    cameraY = Camera.Y();
                    {{string.Concat(screenXs.Select((screenX, probe) => $"top{probe} = {(readCollision ? $"Camera.AabbHitTop({screenX}, {boxes[world].Y}, 8, {boxes[world].Height}, 1)" : "0")}; "))}}
                    steps += 1;
                    return;
                }
                """;
            // The camera first catches up with the walker it now follows, a cost of its own.
            const string settle = "if (steps < 40) { steps += 1; return; }";
            return ScriptedGame.Source(
                """
                SceneAsset Exterior = Scene.Load("exterior.tmj");
                SceneAsset Cave = Scene.Load("cave.tmj");

                struct Walker : ICameraTarget
                {
                    i16 x;
                    i16 y;
                    inline pure i16 X() => x;
                    inline pure i16 Y() => y;
                }
                """,
                "Walker walker; u8 phase; u8 steps; i16 cameraX; i16 cameraY; i16 top0; i16 top1; i16 top2; i16 top3;",
                $"Scene.Activate(Exterior); walker.x = 1900; walker.y = {exteriorWalkerY}; Camera.Follow(walker);",
                settle,
                $"phase = 1; {Walk(0, 2500)} phase = 2; walker.x = 80; walker.y = {caveWalkerY}; steps = 0; Scene.Activate(Cave);",
                settle,
                $"phase = 3; {Walk(1, 700)} phase = 4;");
        }

        var image = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            Source(readCollision: true),
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null).LibraryImage;
        var plan = image.Scenes!;
        var composite = image.Columns;
        Assert.True(
            composite.Map.Count * composite.Height > 16 * 1024,
            "The scenes side by side take no more than a bank's worth of cells, so their collision no longer has to leave out the cells between them.");

        // Runs both walks and returns the frames each took and, for each step over by the frame's end, its world, its
        // camera and the tops its boxes found.
        (int[] Frames, List<(int World, int CameraX, int[] Tops)> Steps, List<string> Mismatches) Run(bool readCollision)
        {
            var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(Source(readCollision), directory);
            var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
            ushort Address(string name) => variables["game." + name].Address;
            var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
            var frames = new int[2];
            var steps = new List<(int World, int CameraX, int[] Tops)>();
            var mismatches = new List<string>();
            (int Phase, int Steps) last = (0, 0);
            for (var frame = 0; frame < 2_000 && cpu.Wram(Address("phase")) != 4; frame++)
            {
                // Each frame is read before the vertical blank, where a step that is over waits for it.
                cpu.RunPhysicalFrame();
                cpu.RunUntilLy(140);
                Assert.False(cpu.VramWrites.Any(write => write.Unsafe), $"frame {frame}: a VRAM write reached the picture while it was drawn.");
                var phase = cpu.Wram(Address("phase"));
                var stepCount = cpu.Wram(Address("steps"));
                if (phase is 1 or 3)
                {
                    frames[phase / 2]++;
                    mismatches.AddRange(ScreenMismatches(cpu, build, plan.Maps[phase / 2], (short)Word(cpu, Address("cameraX")), (short)Word(cpu, Address("cameraY"))).Select(mismatch => $"frame {frame}, scene {phase / 2}: {mismatch}"));
                }

                if (phase is 1 or 3 && last.Phase == phase && (byte)(stepCount - last.Steps) == 1)
                {
                    steps.Add((phase / 2, (short)Word(cpu, Address("cameraX")), [.. screenXs.Select((_, probe) => (int)(short)Word(cpu, Address($"top{probe}")))]));
                }

                last = (phase, stepCount);
            }

            Assert.Equal(4, cpu.Wram(Address("phase")));
            Assert.Equal(0, cpu.ResetCount);
            return (frames, steps, mismatches);
        }

        // The cells the screen shows against the active world's. SCX and SCY hold the camera's low eight bits (SCX
        // from the world's origin in the map that holds every world); the camera is the one they name nearest to the
        // program's last reading of it.
        IEnumerable<string> ScreenMismatches(GameBoyTestCpu cpu, GameBoyRomBuildResult build, Portable2DGameBoyMapImage world, int cameraX, int cameraY)
        {
            var (scx, scy) = (cpu.IoRegister(0xFF43), cpu.IoRegister(0xFF42));
            var x = cameraX + (sbyte)(byte)(scx - cpu.Wram(build.RamAddress("world activation.OriginPixelXLow")) - cameraX);
            var y = cameraY + (sbyte)(byte)(scy - cameraY);
            for (var row = 0; row < (y % 8 == 0 ? 18 : 19); row++)
            {
                for (var column = 0; column < (x % 8 == 0 ? 20 : 21); column++)
                {
                    var (worldColumn, worldRow) = (x / 8 + column, y / 8 + row);
                    var actual = cpu.Vram((ushort)(0x9800 + (scy / 8 + row) % 32 * 32 + (scx / 8 + column) % 32));
                    if (worldRow < world.Height && worldColumn < world.Width && actual != (byte)world.TileIds[worldRow * world.Width + worldColumn])
                    {
                        yield return $"camera ({x},{y}): cell ({worldColumn},{worldRow}) shows 0x{actual:X2}, the scene has 0x{world.TileIds[worldRow * world.Width + worldColumn]:X2}";
                    }
                }
            }
        }

        // The top of the box's first 8-pixel row, from world pixel Y down, with ground under either of the two
        // 8-pixel columns the box spans at a screen column; -1 with none.
        int FloorTop(int world, int cameraX, int screenX)
        {
            var (y, height, rows) = boxes[world];
            var (cell, floorRow) = floors[world];
            var columns = new[] { cameraX + screenX, cameraX + screenX + 7 };
            return Enumerable.Range(y / 8, (y + height - 1) / 8 - y / 8 + 1)
                .Where(row => row < rows && columns.Any(x => row * 8 / cell >= floorRow(x / cell)))
                .Select(row => row * 8)
                .DefaultIfEmpty(-1)
                .First();
        }

        var withoutReads = Run(readCollision: false);
        var withReads = Run(readCollision: true);
        Assert.True(
            withReads.Frames.SequenceEqual(withoutReads.Frames),
            $"The exterior's and the cave's walks took {string.Join(" and ", withReads.Frames)} frames reading collision, {string.Join(" and ", withoutReads.Frames)} without.");
        // The camera takes a step a frame, 150 and 155 in the walks (4 pixels each), without losing one to decoding a column
        // of the pack, and shows the active world's cells all along (#2315).
        Assert.True(
            withoutReads.Frames[0] <= 152 && withoutReads.Frames[1] <= 157,
            $"The exterior's and the cave's walks took {string.Join(" and ", withoutReads.Frames)} frames for 150 and 155 steps.");
        Assert.True(
            withReads.Mismatches.Count == 0,
            $"{withReads.Mismatches.Count} cells differ from the scene's, as {string.Join("; ", withReads.Mismatches.Take(5))}");
        Assert.All(withReads.Steps, step => Assert.Equal(screenXs.Select(screenX => FloorTop(step.World, step.CameraX, screenX)), step.Tops));
        var cameraColumns = new[] { 0, 1 }.Select(world => withReads.Steps.Where(step => step.World == world).Select(step => step.CameraX / 8).ToArray()).ToArray();
        Assert.True(cameraColumns.All(columns => columns.Length > 140), $"{cameraColumns[0].Length} steps were checked in the exterior and {cameraColumns[1].Length} in the cave");
        Assert.True(cameraColumns[0].Max() > 256, "The camera no longer reaches the exterior's columns past 256.");
        Assert.True(cameraColumns[1].Distinct().Count() > 30, "The camera no longer walks the cave.");
    }

    // Before any world is active the camera walks the composite of both worlds, which the per-world column plane does
    // not hold, so it decodes: the screen shows the composite's cells along both axes (#2315).
    [Fact]
    public void Camera_walks_the_composite_of_two_large_worlds_before_any_activation()
    {
        var directory = CollectiblePrograms.Worlds(
            ("exterior.tmj", "tile-pieces", 8, 320, 30, [.. Enumerable.Range(0, 320 * 30).Select(cell => 1 + cell / 3 % 2)], null),
            ("cave.tmj", "collectibles", 16, 48, 30, [.. Enumerable.Range(0, 48 * 30).Select(cell => 1 + cell / 5 % 2)], null));
        const string source = """
            import RetroSharp.Portable2D;

            enum TileKind { None, Coin }

            SceneAsset Exterior = Scene.Load("exterior.tmj");
            SceneAsset Cave = Scene.Load("cave.tmj");

            void Main()
            {
                Video.Init();
                i16 targetX = 0;
                i16 targetY = 0;
                Camera.Init(416, 0, 60);
                while (true)
                {
                    Camera.SetPosition(targetX, targetY);
                    Video.WaitVBlank();
                    Camera.Apply();
                }
                Scene.BeginActivate(Exterior);
                Scene.BeginActivate(Cave);
            }
            """;
        var map = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source, directory, null,
            [Portable2DTestLibrary.Import], null).BackgroundImage.Columns;
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        var frames = 0;
        void SetWord(string name, int value)
        {
            cpu.SetWram(variables[name].Address, (byte)value);
            cpu.SetWram((ushort)(variables[name].Address + 1), (byte)(value >> 8));
        }

        void Walk(int fromX, int fromY, int toX, int toY)
        {
            for (int x = fromX, y = fromY; (x, y) != (toX, toY);)
            {
                x += Math.Clamp(toX - x, -4, 4);
                y += Math.Clamp(toY - y, -4, 4);
                SetWord("targetX", x);
                SetWord("targetY", y);
                cpu.RunPhysicalFrame();
                cpu.RunUntilLy(140);
                Assert.True(++frames < 1_300, "The walk takes more frames than it has steps.");
                if (frames > 48)
                {
                    GameBoyShownCamera.AssertScreenShowsWorld(cpu, build, map, $"frame {frames}");
                }
            }
        }

        for (var start = 0; start < 120 && !(GameBoyShownCamera.LcdOn(cpu) && start > 3); start++)
        {
            cpu.RunPhysicalFrame();
        }

        Walk(0, 0, 2480, 0);
        Walk(2480, 0, 2480, 100);
        Walk(2480, 100, 100, 100);
    }

    [Fact]
    public void Mbc1_activation_reads_each_world_from_its_own_nonoverlapping_placement()
    {
        var directory = WriteDistinctWorlds();
        var functions = string.Join(
            Environment.NewLine,
            Enumerable.Range(0, 130).Select(index => $"u8 activation_padding_{index}(u8 index) {{ return 0; }}"));
        var source = $$"""
                       import RetroSharp.Portable2D;

                       SceneAsset Stage1 = Scene.Load("stage1.tmj");
                       SceneAsset Stage2 = Scene.Load("stage2.tmj");

                       void Main()
                       {
                           Video.Init();
                           Camera.Init(24, 0, 20);
                           u8 phase = 0;
                           i16 observedFlags = 0;
                           i16 observedVerticalMax = 0;
                           Scene.BeginActivate(Stage2);
                           while (!Scene.AdvanceActivation()) { }
                           observedFlags = Scene.TileFlagsAt(0, 0);
                           observedVerticalMax = Camera.VerticalScrollMax();
                           phase = 1;
                           while (true) { }
                       }

                       {{functions}}
                       """;
        var tables = Enumerable.Range(0, 130).ToDictionary(
            index => $"activation_padding_{index}",
            index => new RetroSharp.Sdk.CompilerGeneratedRomTable(
                $"activation_padding_{index}",
                Enumerable.Repeat((byte)index, byte.MaxValue).ToArray()),
            StringComparer.Ordinal);

        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            directory,
            generatedRomTablesOverride: tables);
        Assert.Equal(0x01, build.Rom[0x0147]);
        var stage1Placement = Assert.Single(build.Report.Segments.Where(segment => segment.Owner == "read-only:map_tiles_1"));
        var stage2Placement = Assert.Single(build.Report.Segments.Where(segment => segment.Owner == "read-only:map_tiles_2"));
        Assert.Equal(stage1Placement.Bank, stage2Placement.Bank);
        Assert.NotEqual(stage1Placement.PhysicalStart, stage2Placement.PhysicalStart);
        Assert.True(stage1Placement.PhysicalStart + stage1Placement.Length <= stage2Placement.PhysicalStart
                    || stage2Placement.PhysicalStart + stage2Placement.Length <= stage1Placement.PhysicalStart);

        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var phase = variables["phase"].Address;
        var flags = variables["observedFlags"].Address;
        var verticalMax = variables["observedVerticalMax"].Address;
        var expectedStage2Tile = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null).LibraryImage.Scenes!.Maps[1].TileMap[0];
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };

        cpu.RunUntilWramEquals(phase, 1);

        Assert.Equal(2, cpu.Wram(build.RamAddress("world activation.ActiveWorld")));
        Assert.Equal(expectedStage2Tile, cpu.Vram(0x9800));
        Assert.Equal(2, Word(cpu, flags));
        Assert.Equal(16, Word(cpu, verticalMax));
        Assert.Null(build.AudioUpdateAddress());
        Assert.Equal(0, cpu.ResetCount);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    [Fact]
    public void Long_animations_across_many_scenes_fit_and_play_from_banked_frame_tables()
    {
        var directory = WriteTinyStaticWorlds(
            worldCount: 17,
            width: 32,
            height: 32,
            animatedWorldCount: 10,
            distinctTileMapPatterns: true,
            animationFrames: 256);
        var declarations = string.Join(
            Environment.NewLine,
            Enumerable.Range(1, 17).Select(index => $"SceneAsset Stage{index} = Scene.Load(\"stage{index}.tmj\");"));
        var source = $$"""
                       import RetroSharp.Portable2D;

                       {{declarations}}

                       void Main()
                       {
                           Video.Init();
                           Scene.BeginActivate(Stage1);
                           while (!Scene.AdvanceActivation()) { }
                           while (true) { Video.WaitVBlank(); }
                       }
                       """;

        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        cpu.RunFrames(240);
        Assert.Contains(cpu.VramWrites, write => write.LcdEnabled && write.Address < 0x9800);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
    }

    [Fact]
    public void Fixed_bank_pressure_activation_completes_a_world_activation_within_its_published_bound()
    {
        var directory = WriteTinyStaticWorlds(
            worldCount: 17,
            width: 32,
            height: 32,
            animatedWorldCount: 6,
            distinctTileMapPatterns: true,
            // The long frame sequences that once pressed the fixed bank now live in banked tables.
            animationFrames: 164); // #2286: the placement relaxation hung here
        File.Copy(
            Path.Combine(TestRepository.Directory("samples/shared/platformer-assets/music"), "runner.gb.vgz"),
            Path.Combine(directory, "runner.gb.vgz"));
        var declarations = string.Join(
            Environment.NewLine,
            Enumerable.Range(1, 17).Select(index => $"SceneAsset Stage{index} = Scene.Load(\"stage{index}.tmj\");"));
        var source = $$"""
                       import RetroSharp.Portable2D;

                       {{declarations}}

                       MusicAsset Theme = Music.Asset("runner.vgz");
                       void Main()
                       {
                           Video.Init();
                           Camera.Init(1, 0, 1);
                           Audio.Init();
                           Music.Play(Theme);
                           u8 gate = 0;
                           Scene.BeginActivate(Stage1);
                           while (!Scene.AdvanceActivation()) { }
                           gate = 4;
                           while (gate == 4) { }
                           Scene.BeginActivate(Stage2);
                           while (!Scene.AdvanceActivation()) { }
                           gate = 1;
                           while (gate == 1) { }
                           gate = 2;
                           Scene.BeginActivate(Stage17);
                           while (!Scene.AdvanceActivation()) { }
                           gate = 3;
                           while (true) { }
                       }
                       """;

        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
        var control = GameBoyRomBuilder.BuildWithReport(
            program,
            GameBoyReadOnlyDataPlan.Create(program, program.BackgroundImage.PackedMap is not null),
            program.BackgroundImage.PackedMap?.Bytes,
            packEligibleLoadTileMaps: false);
        Assert.Equal(0x01, build.Rom[0x0147]);
        Assert.Equal(0x01, control.Rom[0x0147]);

        var candidateTileMaps = WorldTileMapEntries(build);
        var controlTileMaps = WorldTileMapEntries(control);
        var sourceTileMaps = Assert.IsType<Portable2DGameBoyMaps>(program.LibraryImage.Scenes).Maps
            .Select(world => world.TileMap)
            .ToArray();
        Assert.All(sourceTileMaps, tileMap => Assert.True(tileMap.Distinct().Count() > 1));
        Assert.Equal(sourceTileMaps.Length, sourceTileMaps.Select(Convert.ToHexStringLower).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(17, controlTileMaps.Select(entry => entry.PhysicalRange!.Bank).Distinct().Count());
        Assert.Equal(2, candidateTileMaps.Select(entry => entry.PhysicalRange!.Bank).Distinct().Count());
        Assert.Equal(
            controlTileMaps.Select(entry => (entry.Label, entry.LogicalBytes, Bytes: entry.Bytes.ToArray())),
            candidateTileMaps.Select(entry => (entry.Label, entry.LogicalBytes, Bytes: entry.Bytes.ToArray())));
        AssertAllTileMapRanges(control, controlTileMaps);
        AssertAllTileMapRanges(build, candidateTileMaps);
        Assert.All(controlTileMaps, entry =>
        {
            Assert.Equal(0x4000, entry.PhysicalRange!.Address);
            Assert.Equal(16 * 1024 - 32 * 32, entry.BankSlack);
        });
        Assert.Equal(0x4000, candidateTileMaps[0].PhysicalRange!.Address);
        Assert.Equal(0x7C00, candidateTileMaps[15].PhysicalRange!.Address);
        Assert.Equal(0, candidateTileMaps[15].BankSlack);
        Assert.Equal(0x4000, candidateTileMaps[16].PhysicalRange!.Address);
        AssertNoOverlappingRanges(candidateTileMaps);

        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var activationGate = variables["gate"].Address;
        var targetResetAddresses = build.WorldActivationResetBlocks()
            .SelectMany(block => Enumerable.Range(0, block.Bytes).Select(offset => (ushort)(block.Address + offset)))
            .Distinct()
            .ToArray();
        var activeWorldAddress = build.RamAddress("world activation.ActiveWorld");
        var stage17 = Assert.IsType<Portable2DGameBoyMaps>(program.LibraryImage.Scenes).Maps[16];
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
            EnforceProgramBankCoherence = true,
        };
        cpu.TracedWramBytes.Add(activationGate);
        cpu.TracedWramBytes.Add(activeWorldAddress);
        foreach (var address in targetResetAddresses)
        {
            cpu.TracedWramBytes.Add(address);
        }

        cpu.RunUntilWramEquals(activationGate, 4, 100_000_000);
        var stage2EntryRomBank = cpu.CurrentRomBank;
        var stage2BankWriteCount = cpu.RomBankWrites.Count;
        cpu.SetWram(activationGate, 0);
        cpu.RunUntilWramEquals(activationGate, 1, 100_000_000);
        Assert.Equal(2, cpu.Wram(activeWorldAddress));
        var candidateCoPackedVram = BackgroundTileMapVram(cpu);
        var candidateStage2Publication = cpu.WramByteWrites.Last(write =>
            write.Address == activeWorldAddress && write.Value == 2);
        var candidateStage2LcdDisable = cpu.IoWrites.Last(write =>
            write.Register == 0xFF40 && write.Value == 0 && write.Cycles < candidateStage2Publication.Cycles);
        const long activationCoreCycleBound = 150_000;
        Assert.InRange(candidateStage2Publication.Cycles - candidateStage2LcdDisable.Cycles, 0, activationCoreCycleBound);
        AssertActivationBankWrites(build, runtimeId: 2, stage2EntryRomBank, cpu, stage2BankWriteCount);
        var entryRomBank = cpu.CurrentRomBank;
        var entryVisibleBank = cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank);
        var entryProgramBank = cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank);
        var entryLcdc = cpu.IoRegister(0xFF40);
        var bankWriteCount = cpu.RomBankWrites.Count;

        cpu.SetWram(activationGate, 0);
        cpu.RunUntilWramEquals(activationGate, 3, 100_000_000);

        Assert.Equal(17, cpu.Wram(activeWorldAddress));
        Assert.Equal(0, cpu.Wram(build.RamAddress("world activation.PendingWorld")));
        Assert.Equal(stage17.OriginTileX, Word(cpu, build.RamAddress("world activation.OriginTileXLow")));
        Assert.Equal(stage17.Width, Word(cpu, build.RamAddress("world activation.WidthLow")));
        Assert.Equal(stage17.Height, Word(cpu, build.RamAddress("world activation.HeightLow")));
        Assert.Equal(stage17.StreamY, cpu.Wram(build.RamAddress("world activation.StreamY")));
        Assert.Equal(stage17.OriginTileX * 8, Word(cpu, build.RamAddress("world activation.OriginPixelXLow")));
        Assert.Equal(stage17.OriginTileX * 8, Word(cpu, build.RamAddress("camera.XLow")));
        Assert.Equal(
            stage17.OriginTileX,
            Word(cpu, build.RamAddress("camera.ScreenLeftColumn"), build.RamAddress("camera.ScreenLeftColumnHigh")));
        Assert.Equal(21, cpu.Wram(build.RamAddress("camera.RightBackgroundColumn")));
        Assert.Equal(31, cpu.Wram(build.RamAddress("camera.LeftBackgroundColumn")));
        Assert.Equal(
            stage17.OriginTileX + 21 % stage17.Width,
            Word(cpu, build.RamAddress("camera.RightSourceColumn"), build.RamAddress("camera.RightSourceColumnHigh")));
        Assert.Equal(stage17.StreamY, cpu.Wram(build.RamAddress("camera.TopBackgroundRow")));
        Assert.Equal((stage17.StreamY + Math.Min(stage17.Height, 18)) % 32, cpu.Wram(build.RamAddress("camera.BottomBackgroundRow")));
        Assert.Equal(Math.Min(stage17.Height, 18) % stage17.Height, cpu.Wram(build.RamAddress("camera.BottomSourceRow")));
        Assert.Equal(program.BackgroundImage.Bgp, cpu.IoRegister(0xFF47));
        Assert.Equal(17, cpu.Wram(build.RamAddress("world activation.PaletteProvenance")));
        Assert.Equal(17, cpu.Wram(build.RamAddress("world activation.TilesetProvenance")));
        Assert.Equal((byte)(stage17.OriginTileX * 8), cpu.IoRegister(0xFF43));
        Assert.Equal(0, cpu.IoRegister(0xFF42));
        Assert.Equal(entryRomBank, cpu.CurrentRomBank);
        Assert.Equal(entryVisibleBank, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank));
        Assert.Equal(entryProgramBank, cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ProgramCurrentBank));
        Assert.Equal(entryLcdc, cpu.IoRegister(0xFF40));

        var activationStart = cpu.WramByteWrites.Last(write => write.Address == activationGate && write.Value == 2);
        var publication = cpu.WramByteWrites.Last(write =>
            write.Address == activeWorldAddress && write.Value == 17);
        var lcdDisable = cpu.IoWrites.Last(write =>
            write.Register == 0xFF40 && write.Value == 0 && write.Cycles > activationStart.Cycles);
        Assert.InRange(publication.Cycles - lcdDisable.Cycles, 0, activationCoreCycleBound);
        foreach (var address in targetResetAddresses)
        {
            var reset = cpu.WramByteWrites.Last(write =>
                write.Address == address && write.Value == 0 && write.Cycles > activationStart.Cycles);
            Assert.True(reset.Cycles < publication.Cycles, $"Target state 0x{address:X4} was not reset before active-world publication.");
        }
        AssertActivationBankWrites(build, stage17.RuntimeId, entryRomBank, cpu, bankWriteCount);
        Assert.Equal(0, cpu.ResetCount);
        Assert.Empty(cpu.ProgramBankIncoherences);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);

        var candidateStage17Vram = BackgroundTileMapVram(cpu);
        Assert.Equal(sourceTileMaps[1], candidateCoPackedVram);
        Assert.Equal(sourceTileMaps[16], candidateStage17Vram);
        Assert.NotEqual(candidateCoPackedVram, candidateStage17Vram);
        var controlVariables = control.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        Assert.Equal(activationGate, controlVariables["gate"].Address);
        var controlCpu = new GameBoyTestCpu(control.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
            EnforceProgramBankCoherence = true,
        };
        var controlActivationGate = controlVariables["gate"].Address;
        var controlActiveWorldAddress = control.RamAddress("world activation.ActiveWorld");
        controlCpu.TracedWramBytes.Add(controlActivationGate);
        controlCpu.TracedWramBytes.Add(controlActiveWorldAddress);
        controlCpu.RunUntilWramEquals(controlActivationGate, 4, 100_000_000);
        var controlStage2EntryRomBank = controlCpu.CurrentRomBank;
        var controlStage2BankWriteCount = controlCpu.RomBankWrites.Count;
        controlCpu.SetWram(controlActivationGate, 0);
        controlCpu.RunUntilWramEquals(controlActivationGate, 1, 100_000_000);
        var controlCoPackedVram = BackgroundTileMapVram(controlCpu);
        var controlStage2Publication = controlCpu.WramByteWrites.Last(write =>
            write.Address == controlActiveWorldAddress && write.Value == 2);
        var controlStage2LcdDisable = controlCpu.IoWrites.Last(write =>
            write.Register == 0xFF40 && write.Value == 0 && write.Cycles < controlStage2Publication.Cycles);
        Assert.InRange(controlStage2Publication.Cycles - controlStage2LcdDisable.Cycles, 0, activationCoreCycleBound);
        AssertActivationBankWrites(control, runtimeId: 2, controlStage2EntryRomBank, controlCpu, controlStage2BankWriteCount);
        var controlEntryRomBank = controlCpu.CurrentRomBank;
        var controlBankWriteCount = controlCpu.RomBankWrites.Count;
        controlCpu.SetWram(controlActivationGate, 0);
        controlCpu.RunUntilWramEquals(controlActivationGate, 3, 100_000_000);
        var controlStage17Vram = BackgroundTileMapVram(controlCpu);

        Assert.Equal(candidateCoPackedVram, controlCoPackedVram);
        Assert.Equal(candidateStage17Vram, controlStage17Vram);
        Assert.Equal(sourceTileMaps[1], controlCoPackedVram);
        Assert.Equal(sourceTileMaps[16], controlStage17Vram);
        AssertActivationBankWrites(control, stage17.RuntimeId, controlEntryRomBank, controlCpu, controlBankWriteCount);
        var controlActivationStart = controlCpu.WramByteWrites.Last(write => write.Address == controlActivationGate && write.Value == 2);
        var controlPublication = controlCpu.WramByteWrites.Last(write =>
            write.Address == controlActiveWorldAddress && write.Value == 17);
        var controlLcdDisable = controlCpu.IoWrites.Last(write =>
            write.Register == 0xFF40 && write.Value == 0 && write.Cycles > controlActivationStart.Cycles);
        Assert.InRange(controlPublication.Cycles - controlLcdDisable.Cycles, 0, activationCoreCycleBound);
        Assert.Equal(publication.Cycles - lcdDisable.Cycles, controlPublication.Cycles - controlLcdDisable.Cycles);
        Assert.Equal(17, controlCpu.Wram(controlActiveWorldAddress));
        Assert.Equal(0, controlCpu.Wram(control.RamAddress("world activation.PendingWorld")));
        Assert.Equal(0, controlCpu.ResetCount);
        Assert.Empty(controlCpu.ProgramBankIncoherences);
        Assert.DoesNotContain(controlCpu.VramWrites, write => write.Unsafe);
        Assert.DoesNotContain(controlCpu.OamWrites, write => write.Unsafe);
    }

    [Fact]
    public void World_aabb_accepts_local_worlds_when_the_composite_exceeds_256_columns()
    {
        var directory = WriteTinyStaticWorlds(worldCount: 2, width: 129);
        try
        {
            const string source = """
                                  import RetroSharp.Portable2D;
                                  SceneAsset Stage1 = Scene.Load("stage1.tmj");
                                  SceneAsset Stage2 = Scene.Load("stage2.tmj");
                                  void Main()
                                  {
                                      Video.Init();
                                      Scene.BeginActivate(Stage2);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      bool hit = Scene.AabbTiles(0, 0, 8, 8, 1);
                                      while (true) { Video.WaitVBlank(); }
                                  }
                                  """;
            var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
                source, directory,
                sdkLibraryRegistry: null, sdkLibraryImports: null, sdkPluginRegistry: null);
            Assert.True(program.BackgroundImage.Columns.Map.Count > 256);
            Assert.All(program.LibraryImage.Scenes!.Maps, world => Assert.True(world.Width <= 256));
            Assert.NotEmpty(ExplicitPortable2DTestHost.GameBoy.CompileSource(source, directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // The second scene starts at tile 256 of the map that holds both: Scene.TileFlagsAt answers each of its columns
    // with its own flags, in a program that declares no camera.
    [Fact]
    public void Tile_flags_past_the_256th_column_of_the_map_of_every_scene_are_the_active_scene_s()
    {
        const string source = """
                              import RetroSharp.Portable2D;
                              SceneAsset Large = Scene.Load("large.tmj");
                              SceneAsset Narrow = Scene.Load("narrow.tmj");
                              void Main()
                              {
                                  Video.Init();
                                  u8 flags[12];
                                  u8 done = 0;
                                  Scene.BeginActivate(Narrow);
                                  while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                  i16 x = 0;
                                  for (u8 i = 0; i < 12; i++) { flags[i] = (u8)Scene.TileFlagsAt(x, 0); x += 8; }
                                  done = 1;
                                  while (true) { Video.WaitVBlank(); }
                              }
                              """;
        var directory = RetroSharp.TestSupport.AabbQueryConformanceCases.StripedNarrowAndLarge(128, rows: 8);
        var image = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source, directory,
            sdkLibraryRegistry: null, sdkLibraryImports: null, sdkPluginRegistry: null).LibraryImage;
        var narrow = image.Scenes!.Maps[1];
        Assert.Equal((256, 12), (narrow.OriginTileX, narrow.Width));
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };

        cpu.RunUntilWramEquals(variables["done"], 1);

        Assert.Equal(
            Enumerable.Range(narrow.OriginTileX, 12).Select(column => image.Columns.Flags[column][0]),
            Enumerable.Range(variables["flags[0]"], 12).Select(address => cpu.Wram((ushort)address)));
    }

    // Scene.Aabb asks every activatable world for the flags, not only the one that starts: a flag
    // only the second world has hits once that world is active, and misses in the first.
    [Fact]
    public void World_aabb_hits_a_flag_only_the_second_activated_world_has()
    {
        var directory = WriteWorldsWhereOnlyStage2IsSolid();
        try
        {
            const string source = """
                                  import RetroSharp.Portable2D;
                                  SceneAsset Stage1 = Scene.Load("stage1.tmj");
                                  SceneAsset Stage2 = Scene.Load("stage2.tmj");
                                  void Main()
                                  {
                                      Video.Init();
                                      u8 phase = 0;
                                      bool stage1Hit = true;
                                      i16 stage1Top = 0;
                                      bool stage2Hit = false;
                                      i16 stage2Top = 0;
                                      Scene.BeginActivate(Stage1);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      stage1Hit = Scene.AabbTiles(0, 9, 8, 4, 1);
                                      stage1Top = Scene.AabbHitTop(0, 9, 8, 4, 1);
                                      Scene.BeginActivate(Stage2);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      stage2Hit = Scene.AabbTiles(0, 9, 8, 4, 1);
                                      stage2Top = Scene.AabbHitTop(0, 9, 8, 4, 1);
                                      phase = 1;
                                      while (true) { Video.WaitVBlank(); }
                                  }
                                  """;
            var video = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
                source, directory,
                sdkLibraryRegistry: null, sdkLibraryImports: null, sdkPluginRegistry: null);
            var image = video.LibraryImage;
            var plan = image.Scenes!;
            Assert.True(
                plan.Maps[0].Name == "Stage1" && plan.Maps[1].Name == "Stage2",
                "the test no longer declares Stage1 then Stage2");
            Assert.False(
                GameBoyLibraryStaticSetup.Of(video).FlagMaps[0].HasAny(RetroSharp.Sdk.Portable2D.WorldTileFlags.Solid),
                "Stage1 has a solid tile, so the test no longer queries a flag only the second scene has");
            var stage2 = plan.Maps[1];
            Assert.All(
                Enumerable.Range(stage2.OriginTileX, stage2.Width).SelectMany(column => image.Columns.Flags[column].Take(stage2.Height)),
                flags => Assert.True(((RetroSharp.Sdk.Portable2D.WorldTileFlags)flags).HasFlag(RetroSharp.Sdk.Portable2D.WorldTileFlags.Solid), "every Stage2 tile is solid"));

            var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
            var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
            var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };
            var resets = cpu.ResetCount;
            cpu.RunUntilWramEquals(variables["phase"].Address, 1);

            Assert.Equal(0, cpu.Wram(variables["stage1Hit"].Address));
            Assert.Equal(0xFFFF, Word(cpu, variables["stage1Top"].Address));
            Assert.Equal(1, cpu.Wram(variables["stage2Hit"].Address));
            Assert.Equal(8, Word(cpu, variables["stage2Top"].Address));
            Assert.Equal(resets, cpu.ResetCount);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A 16x16 box at a pixel that is no tile's first covers 3x3 tiles of an activated packed scene; with none of them
    // solid it reads all of them. Sixteen such queries, less a loop that asks none, cost at most 9,000 T-cycles a
    // query: a body walking diagonally asks two a frame of 70,224 (#3453). Reading each of the plan's nine probe
    // pixels through its own coordinate math and lookup took about 12,000.
    [Fact]
    public void A_16x16_scene_box_over_an_activated_packed_scene_costs_at_most_9000_cycles()
    {
        var directory = WriteWorldsWhereOnlyStage2IsSolid(stage1Size: 8);
        try
        {
            const string source = """
                                  import RetroSharp.Portable2D;
                                  SceneAsset Stage1 = Scene.Load("stage1.tmj");
                                  SceneAsset Stage2 = Scene.Load("stage2.tmj");
                                  void Main()
                                  {
                                      Video.Init();
                                      u8 phase = 0;
                                      u8 hits = 0;
                                      i16 x = 13;
                                      i16 y = 19;
                                      Scene.BeginActivate(Stage1);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      phase = 1;
                                      for (u8 i = 0; i < 16; i++) { if (Scene.AabbTiles(x, y, 16, 16, 1)) { hits += 1; } }
                                      phase = 2;
                                      for (u8 j = 0; j < 16; j++) { if (x == y) { hits += 1; } }
                                      phase = 3;
                                      while (true) { Video.WaitVBlank(); }
                                  }
                                  """;
            var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
            Assert.True(
                build.Report.FixedSymbols.ContainsKey(GameBoyWorldPackRuntimeEmitter.WorldPackCompiledCollisionLookupLabel),
                "the scenes no longer read their collision from the packed scene's compiled plane");
            var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
            var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true };
            cpu.RunUntilWramEquals(variables["phase"], 1, 20_000_000);
            var queriesStart = cpu.Cycles;
            cpu.RunUntilWramEquals(variables["phase"], 2);
            var loopStart = cpu.Cycles;
            cpu.RunUntilWramEquals(variables["phase"], 3);

            Assert.Equal(0, cpu.Wram(variables["hits"]));
            var perQuery = (loopStart - queriesStart - (cpu.Cycles - loopStart)) / 16;
            Assert.InRange(perQuery, 1, 9_000);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // The 256-tile limit of Scene.Aabb holds for every activatable world, and the diagnostic names
    // the one past it, even when it is not the world that starts.
    [Fact]
    public void World_aabb_rejects_a_second_world_past_256_tiles_and_names_it()
    {
        var directory = WriteWorldsWhereOnlyStage2IsSolid(stage2Width: 300);
        try
        {
            const string source = """
                                  import RetroSharp.Portable2D;
                                  SceneAsset Stage1 = Scene.Load("stage1.tmj");
                                  SceneAsset Stage2 = Scene.Load("stage2.tmj");
                                  void Main()
                                  {
                                      Video.Init();
                                      Scene.BeginActivate(Stage1);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      Scene.BeginActivate(Stage2);
                                      while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                      bool hit = Scene.AabbTiles(0, 0, 8, 8, 1);
                                      while (true) { Video.WaitVBlank(); }
                                  }
                                  """;
            var plan = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
                source, directory,
                sdkLibraryRegistry: null, sdkLibraryImports: null, sdkPluginRegistry: null).LibraryImage.Scenes!;
            Assert.True(plan.Maps[0].Width <= 256, "Stage1 is past the limit too, so the test no longer isolates the second scene");
            Assert.True(plan.Maps[1].Width > 256, "Stage2 is no longer past the 256-tile limit");

            var error = Assert.ThrowsAny<InvalidOperationException>(
                () => ExplicitPortable2DTestHost.GameBoy.CompileSource(source, directory));

            Assert.Contains("Scene.Aabb", error.Message, StringComparison.Ordinal);
            Assert.Contains("'Stage2'", error.Message, StringComparison.Ordinal);
            Assert.Contains("300x2", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Scene.Map composes the world from declared Scene.Column calls; without any, the diagnostic says so and what to
    // write.
    [Fact]
    public void World_map_without_declared_columns_says_what_to_write()
    {
        var directory = WriteTinyStaticWorlds(worldCount: 1);
        try
        {
            const string source = """
                                  import RetroSharp.Portable2D;
                                  void Main()
                                  {
                                      Video.Init();
                                      Scene.Map(8, 0, 1);
                                      while (true) { Video.WaitVBlank(); }
                                  }
                                  """;

            var error = Assert.ThrowsAny<InvalidOperationException>(
                () => ExplicitPortable2DTestHost.GameBoy.CompileSource(source, directory));

            Assert.Contains("'Scene.Map' composes the scene from the columns Scene.Column declares, and the program declares none; declare them with Scene.Column.", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A game that Game.Run runs starts in the scene its Start leaves requested, wherever and however the request is
    // written: there, before the request commits, Scene.Width and Scene.Height already answer that scene's size, the
    // second declared one here (#3021). A path that requests no scene adds none, as none is active before a commit, and an
    // arm folding removes requests nothing (#3061).
    [Theory]
    [InlineData("", "Scene.Activate(Stage2);")]
    [InlineData("void Begin() { Scene.Activate(Stage2); }", "Begin();")]
    [InlineData("void Go(SceneAsset scene) { Scene.Activate(scene); }", "Go(Stage2);")]
    [InlineData("", "if (width == 0) { Scene.Activate(Stage2); }")]
    [InlineData("", "if (width != 0) { return; } Scene.Activate(Stage2);")]
    [InlineData("", "if (true) { Scene.Activate(Stage2); } else { Scene.Activate(Stage1); }")]
    public void The_size_read_in_start_is_the_scene_start_requests(string members, string request)
    {
        var directory = WriteDistinctWorlds();
        var source = ScriptedGame.Source(
            """
            SceneAsset Stage1 = Scene.Load("stage1.tmj");
            SceneAsset Stage2 = Scene.Load("stage2.tmj");
            """,
            "i16 width; i16 height; u8 phase; " + members,
            request + " width = Scene.Width(); height = Scene.Height();",
            "phase = 1;");
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom);

        cpu.RunUntilWramEquals(variables["game.phase"].Address, 1);

        Assert.Equal((192, 160), (Word(cpu, variables["game.width"].Address), Word(cpu, variables["game.height"].Address)));
    }

    // When the build cannot tell which scene Start leaves requested, the scenes it may be differ in size, and Start reads
    // Scene.Width, it warns at each request Start may leave, as that read answers the first declared scene's size (#3061).
    [Theory]
    [InlineData("if (width == 0) { Scene.Activate(Stage2); } else { Scene.Activate(Stage1); }", new[] { "Scene.Activate(Stage2)", "Scene.Activate(Stage1)" })]
    [InlineData("door = Stage2; Scene.Activate(door);", new[] { "Scene.Activate(door)" })]
    [InlineData("if (width == 0) { Go(Stage2); } else { Scene.Activate(Stage2); }", new[] { "Scene.Activate(scene)", "Scene.Activate(Stage2)" })]
    public void A_starting_scene_the_build_cannot_tell_warns_at_each_request(string start, string[] at)
    {
        var source = StartingSceneSource(start + " width = Scene.Width();", "");

        var warnings = StartingSceneWarnings(WriteDistinctWorlds(), source);

        Assert.Equal(at.Select(each => source.IndexOf(each, StringComparison.Ordinal)).Order(), warnings.Select(warning => warning.Location.Start));
        Assert.All(warnings, warning => Assert.Contains("the scene the game starts in is not known at build time", warning.Message, StringComparison.Ordinal));
    }

    // The build warns nothing when no read can tell the scenes Start may leave apart: among scenes of one size, or when
    // Scene.Width is read only once Update runs, after the first activation has committed (#3061).
    [Theory]
    [InlineData(true, "width = Scene.Width();", "")]
    [InlineData(false, "", "width = Scene.Width();")]
    public void A_starting_scene_no_read_can_tell_apart_warns_nothing(bool oneSize, string startRead, string updateRead)
    {
        var source = StartingSceneSource("if (width == 0) { Scene.Activate(Stage2); } else { Scene.Activate(Stage1); } " + startRead, updateRead);

        Assert.Empty(StartingSceneWarnings(oneSize ? WriteTinyStaticWorlds() : WriteDistinctWorlds(), source));
    }

    private static string StartingSceneSource(string start, string update) => ScriptedGame.Source(
        """
        SceneAsset Stage1 = Scene.Load("stage1.tmj");
        SceneAsset Stage2 = Scene.Load("stage2.tmj");
        """,
        "i16 width; SceneAsset door; void Go(SceneAsset scene) { scene = Stage1; Scene.Activate(scene); }",
        start,
        update);

    private static Diagnostic[] StartingSceneWarnings(string directory, string source) =>
        ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory).Report.Warnings
            .Where(warning => warning.Code == DiagnosticCodes.PluginWarning).OrderBy(warning => warning.Location.Start).ToArray();

    // A program with one scene reads its size as a constant: the ROM is the one the literals give (#3021).
    [Fact]
    public void The_size_of_a_programs_one_scene_compiles_as_its_literals()
    {
        var directory = WriteTinyStaticWorlds(worldCount: 1, width: 24, height: 20);
        try
        {
            const string program = """
                                   import RetroSharp.Portable2D;
                                   SceneAsset Stage1 = Scene.Load("stage1.tmj");
                                   static class Seen { static i16 width; static i16 height; }
                                   void Main()
                                   {
                                       Video.Init();
                                       Seen.width = WIDTH;
                                       Seen.height = HEIGHT;
                                       while (true) { Video.WaitVBlank(); }
                                   }
                                   """;
            string Source(string width, string height) => program.Replace("WIDTH", width, StringComparison.Ordinal).Replace("HEIGHT", height, StringComparison.Ordinal);

            Assert.Equal(
                ExplicitPortable2DTestHost.GameBoy.CompileSource(Source("192", "160"), directory),
                ExplicitPortable2DTestHost.GameBoy.CompileSource(Source("Scene.Width()", "Scene.Height()"), directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // The size comes from the map of a declared SceneAsset; a scene built from source columns has none to read.
    [Fact]
    public void Scene_width_without_a_declared_scene_says_what_to_declare()
    {
        const string source = """
                              import RetroSharp.Portable2D;
                              static class Seen { static i16 width; }
                              void Main()
                              {
                                  Video.Init();
                                  Scene.Column(0, 1);
                                  Scene.Map(1, 0, 1);
                                  Seen.width = Scene.Width();
                                  while (true) { Video.WaitVBlank(); }
                              }
                              """;

        var error = DiagnosticAssert.ThrowsAt(
            () => ExplicitPortable2DTestHost.GameBoy.CompileSource(source, Path.GetTempPath()), DiagnosticCodes.PluginSourceError, "Scene.Width()");

        Assert.Contains("SceneAsset Level = Scene.Load(\"level.tmj\")", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Camera.Init(1, 0, 1);")]
    public void The_last_activated_scene_sets_the_right_edge_of_the_combined_band(string setup)
    {
        var directory = WriteTinyStaticWorlds(worldCount: 2, width: 2050);
        try
        {
            var source = $$"""
                import RetroSharp.Portable2D;
                SceneAsset Stage1 = Scene.Load("stage1.tmj");
                SceneAsset Stage2 = Scene.Load("stage2.tmj");
                void Main()
                {
                    Video.Init();
                    Scene.BeginActivate(Stage1);
                    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                    {{setup}}
                    Camera.SetX(1);
                    Camera.Apply();
                    Video.WaitVBlank();
                }
                """;

            var error = DiagnosticAssert.ThrowsAt(
                () => ExplicitPortable2DTestHost.GameBoy.CompileSource(source, directory),
                DiagnosticCodes.SdkArgumentOutOfRange, "Scene.Load(\"stage2.tmj\")");

            Assert.Equal("Combined scene width (4130 columns) must be between 1 and 4096 on Game Boy.", error.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A scene wider than an i16 world coordinate reaches has no width to answer.
    [Fact]
    public void Scene_width_over_a_scene_past_i16_pixels_is_reported_at_the_scene()
    {
        var directory = WriteTinyStaticWorlds(worldCount: 1, width: 4096);
        try
        {
            const string source = """
                                  import RetroSharp.Portable2D;
                                  SceneAsset Stage1 = Scene.Load("stage1.tmj");
                                  static class Seen { static i16 width; }
                                  void Main()
                                  {
                                      Video.Init();
                                      Seen.width = Scene.Width();
                                      while (true) { Video.WaitVBlank(); }
                                  }
                                  """;

            var error = DiagnosticAssert.ThrowsAt(
                () => ExplicitPortable2DTestHost.GameBoy.CompileSource(source, directory), DiagnosticCodes.PluginSourceError, "Stage1");

            Assert.Contains("fit positive i16 world coordinates", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void World_tilemap_packing_rejects_every_ineligible_entry_and_preserves_exclusive_banks()
    {
        var directory = WriteTinyStaticWorlds(worldCount: 2, width: 16, distinctTileMapPatterns: true);
        const string source = """
                              import RetroSharp.Portable2D;

                              SceneAsset Stage1 = Scene.Load("stage1.tmj");
                              SceneAsset Stage2 = Scene.Load("stage2.tmj");

                              void Main()
                              {
                                  Video.Init();
                                  Scene.BeginActivate(Stage1);
                                  while (!Scene.AdvanceActivation()) { }
                                  Scene.BeginActivate(Stage2);
                                  while (!Scene.AdvanceActivation()) { }
                              }
                              """;
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null);
        var basePlan = GameBoyReadOnlyDataPlan.Create(program, program.BackgroundImage.PackedMap is not null);
        var stage1 = basePlan.Entry(GameBoyReadOnlyDataPlan.LoadTileMapLabel(1));
        var stage2 = basePlan.Entry(GameBoyReadOnlyDataPlan.LoadTileMapLabel(2));
        var stage1Transfer = Assert.Single(basePlan.ActivationTransfers.Where(transfer => transfer.SourceLabel == stage1.Label));
        var stage2Transfer = Assert.Single(basePlan.ActivationTransfers.Where(transfer => transfer.SourceLabel == stage2.Label));
        var changedBytes = stage1.Bytes.ToArray();
        changedBytes[0] ^= 0xFF;
        var offsetContent = new byte[GameBoyTileMapBankPacking.FullTileMapBytes + 1];
        stage1.Bytes.CopyTo(offsetContent.AsSpan(1));
        var oversizedContent = new byte[16 * 1024 + 1];

        var cases = new (string Name, GameBoyReadOnlyDataEntry Entry, IReadOnlyList<GameBoyReadOnlyDataTransfer> Transfers)[]
        {
            ("non-primary", CloneTileMapEntry(stage1, kind: GameBoyReadOnlyDataEntryKind.LegacyMapData), [stage1Transfer, stage2Transfer]),
            ("alias", CloneTileMapEntry(stage1, isAlias: true), [stage1Transfer, stage2Transfer]),
            ("physical-range", CloneTileMapEntry(stage1, physicalRange: new GameBoyReadOnlyDataPhysicalRange(GameBoyReadOnlyDataPlacementKind.Banked, 0x4000, stage1.LogicalBytes, 1, 0x4000, 0, "test")), [stage1Transfer, stage2Transfer]),
            ("slice-offset", CloneTileMapEntry(stage1, content: GameBoyReadOnlyDataContent.Create(offsetContent), slice: new GameBoyReadOnlyDataSlice(1, GameBoyTileMapBankPacking.FullTileMapBytes)), [stage1Transfer, stage2Transfer]),
            ("non-full-length", CloneTileMapEntry(stage1, slice: new GameBoyReadOnlyDataSlice(0, GameBoyTileMapBankPacking.FullTileMapBytes - 1)), [stage1Transfer, stage2Transfer]),
            ("unmatched-world", CloneTileMapEntry(stage1, label: GameBoyReadOnlyDataPlan.LoadTileMapLabel(99), loadTileMapRuntimeId: 99), [stage1Transfer, stage2Transfer]),
            ("mismatched-world-bytes", CloneTileMapEntry(stage1, content: GameBoyReadOnlyDataContent.Create(changedBytes)), [stage1Transfer, stage2Transfer]),
            ("missing-transfer", stage1, [stage2Transfer]),
            ("wrong-transfer-kind", stage1, [stage1Transfer with { Kind = GameBoyReadOnlyDataTransferKind.Startup }, stage2Transfer]),
            ("wrong-transfer-world", stage1, [stage1Transfer with { MapId = 2 }, stage2Transfer]),
            ("wrong-transfer-length", stage1, [stage1Transfer with { Length = stage1Transfer.Length - 1 }, stage2Transfer]),
            ("wrong-transfer-label", stage1, [stage1Transfer with { SourceLabel = GameBoyReadOnlyDataPlan.LoadTileMapLabel(99) }, stage2Transfer]),
            ("duplicate-transfer", stage1, [stage1Transfer, stage1Transfer, stage2Transfer]),
        };

        foreach (var @case in cases)
        {
            var plan = new GameBoyReadOnlyDataPlan([@case.Entry, stage2], [], @case.Transfers);
            Assert.False(GameBoyTileMapBankPacking.IsEligible(@case.Entry, plan, program), @case.Name);
            AssertHistoricalExclusiveFallback(program, plan, @case.Entry.Label, stage2.Label, @case.Name);
        }

        var oversized = CloneTileMapEntry(
            stage1,
            content: GameBoyReadOnlyDataContent.Create(oversizedContent),
            slice: new GameBoyReadOnlyDataSlice(0, oversizedContent.Length));
        var oversizedPlan = new GameBoyReadOnlyDataPlan([oversized, stage2], [], [stage1Transfer, stage2Transfer]);
        Assert.False(GameBoyTileMapBankPacking.IsEligible(oversized, oversizedPlan, program), "oversized");
        DiagnosticAssert.ThrowsProgram(
            () => GameBoyRomLayout.CreateBankedLayout(
                program,
                oversizedPlan,
                payloadBytes: null,
                columnTiles: null,
                bankReadOnlyData: true),
            DiagnosticCodes.TargetCapacityExceeded);

        var noActivationProgram = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            "void Main() { }",
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null);
        var noActivationPlan = new GameBoyReadOnlyDataPlan([stage1, stage2], [], [stage1Transfer, stage2Transfer]);
        Assert.Null(noActivationProgram.LibraryImage.Scenes);
        Assert.False(GameBoyTileMapBankPacking.IsEligible(stage1, noActivationPlan, noActivationProgram), "no activation plan");
        AssertHistoricalExclusiveFallback(noActivationProgram, noActivationPlan, stage1.Label, stage2.Label, "no activation plan");
    }

    [Fact]
    public void Maintained_actor_free_fixture_reaches_authored_fresh_stage1_reentry()
    {
        var fixtureDirectory = TestRepository.Directory("validation/fixtures/world-activation-gb-v1");
        var source = File.ReadAllText(Path.Combine(fixtureDirectory, "src", "main.rcs"));
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, fixtureDirectory);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var stage1Flags = variables["stage1Flags"].Address;
        var stage2Flags = variables["stage2Flags"].Address;
        var stage1FlagsAgain = variables["stage1FlagsAgain"].Address;
        var stage2CameraY = variables["stage2CameraY"].Address;
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };

        cpu.RunUntilWramEquals(stage1FlagsAgain, 1, 100_000_000);

        Assert.Equal(1, Word(cpu, stage1Flags));
        Assert.Equal(2, Word(cpu, stage2Flags));
        Assert.Equal(1, Word(cpu, stage1FlagsAgain));
        Assert.Equal(16, Word(cpu, stage2CameraY));
        Assert.Equal(1, cpu.Wram(build.RamAddress("world activation.ActiveWorld")));
        Assert.Null(build.AudioUpdateAddress());
        Assert.Equal(0, cpu.ResetCount);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    private static GameBoyReadOnlyDataEntry[] WorldTileMapEntries(GameBoyRomBuildResult build) =>
        build.Report.ReadOnlyDataPlan.Entries
            .Where(entry => entry.LoadTileMapRuntimeId is not null)
            .OrderBy(entry => entry.LoadTileMapRuntimeId)
            .ToArray();

    private static byte[] BackgroundTileMapVram(GameBoyTestCpu cpu) =>
        Enumerable.Range(0, GameBoyTileMapBankPacking.FullTileMapBytes)
            .Select(offset => cpu.Vram((ushort)(0x9800 + offset)))
            .ToArray();

    // The activation selects each transfer's source bank and then restores the bank it entered
    // with; the writes of the program's own bank transfer (program_bank_continue and program_bank_jump) are not the activation's.
    private static void AssertActivationBankWrites(
        GameBoyRomBuildResult build,
        byte runtimeId,
        byte restoreBank,
        GameBoyTestCpu cpu,
        int fromWrite)
    {
        var expected = build.Report.ReadOnlyDataPlan.ActivationTransfers
            .Where(transfer => transfer.MapId == runtimeId)
            .Select(transfer => build.Report.ReadOnlyDataPlan.Entry(transfer.SourceLabel).PhysicalRange!.Bank)
            .Append(restoreBank)
            .ToArray();
        var symbols = build.Report.CodeSymbols.OrderBy(symbol => symbol.Address).ToArray();
        // A program that fits the fixed bank has no program bank flow, and so no such writes to leave out.
        var flowStart = symbols.SingleOrDefault(symbol => symbol.Name == "program_bank_continue")?.Address;
        var flowEnd = flowStart is null
            ? (int?)null
            : symbols.First(symbol => symbol.Address > symbols.Single(s => s.Name == "program_bank_jump").Address).Address;
        var activationWrites = cpu.RomBankWrites.Skip(fromWrite)
            .Where(write => flowStart is null || write.ProgramCounter < flowStart || write.ProgramCounter >= flowEnd)
            .Select(write => write.SelectedBank);
        Assert.Equal(expected, activationWrites);
    }

    private static GameBoyReadOnlyDataEntry CloneTileMapEntry(
        GameBoyReadOnlyDataEntry source,
        string? label = null,
        GameBoyReadOnlyDataContent? content = null,
        GameBoyReadOnlyDataSlice? slice = null,
        GameBoyReadOnlyDataEntryKind? kind = null,
        bool? isAlias = null,
        GameBoyReadOnlyDataPhysicalRange? physicalRange = null,
        byte? loadTileMapRuntimeId = null) =>
        new(
            label ?? source.Label,
            source.LogicalOwner,
            source.InlineReportOwner,
            content ?? source.Content,
            slice ?? source.Slice,
            kind ?? source.Kind,
            isAlias ?? source.IsAlias,
            source.InlineEmissionOrder,
            source.TransferLength,
            physicalRange,
            loadTileMapRuntimeId ?? source.LoadTileMapRuntimeId);

    private static void AssertHistoricalExclusiveFallback(
        GameBoyVideoProgram program,
        GameBoyReadOnlyDataPlan plan,
        string firstLabel,
        string secondLabel,
        string name)
    {
        var layout = GameBoyRomLayout.CreateBankedLayout(
            program,
            plan,
            payloadBytes: null,
            columnTiles: null,
            bankReadOnlyData: true);
        var first = layout.ReadOnlyDataPlan.Entry(firstLabel).PhysicalRange!;
        var second = layout.ReadOnlyDataPlan.Entry(secondLabel).PhysicalRange!;
        Assert.Equal(1, first.Bank);
        Assert.Equal(0x4000, first.Address);
        Assert.Equal(2, second.Bank);
        Assert.Equal(0x4000, second.Address);
        Assert.NotEqual(first.Bank, second.Bank);
    }

    private static void AssertNoOverlappingRanges(IEnumerable<GameBoyReadOnlyDataEntry> entries)
    {
        var ranges = entries
            .Select(entry => entry.PhysicalRange!)
            .OrderBy(range => range.PhysicalStart)
            .ToArray();
        Assert.All(
            ranges.Zip(ranges.Skip(1)),
            pair => Assert.True(pair.First.PhysicalStart + pair.First.Length <= pair.Second.PhysicalStart));
    }

    private static void AssertAllTileMapRanges(
        GameBoyRomBuildResult build,
        IEnumerable<GameBoyReadOnlyDataEntry> entries)
    {
        foreach (var entry in entries)
        {
            Assert.Equal(32 * 32, entry.LogicalBytes);
            Assert.Equal(entry.LogicalBytes, entry.PhysicalRange!.Length);
            Assert.InRange(entry.PhysicalRange.Address, 0x4000, 0x7C00);
            Assert.True(entry.PhysicalRange.Address + entry.LogicalBytes <= 0x8000);
            Assert.Equal(entry.Bytes.ToArray(), build.Rom.AsSpan(entry.PhysicalRange.PhysicalStart, entry.LogicalBytes).ToArray());
        }
    }

    // At the guaranteed 4 pixels a frame on each axis, the packed camera moving diagonally over the active world
    // advances on every frame, also while the rows it streams cross the world's right edge, which they copy by
    // counting round it (#1925). The map is wider than 255 columns, so the camera is the packed one, which the test
    // asserts.
    [Fact]
    public void A_packed_camera_moving_diagonally_at_guaranteed_speed_advances_every_frame_across_the_active_world_edge()
    {
        // Large is 1088 pixels wide: from 928 pixels into each pass over it, the screen's rows run past its edge.
        const int edgeStart = 2040;
        var source = $$"""
                     import RetroSharp.Portable2D;

                     SceneAsset Narrow = Scene.Load("narrow.tmj");
                     SceneAsset Large = Scene.Load("large.tmj");

                     void Main()
                     {
                         Video.Init();
                         Scene.RepeatHorizontally(Large);
                         Camera.Init(272, 0, 24);
                         u8 phase = 0;
                         Scene.BeginActivate(Large);
                         while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                         i16 x = 0;
                         i16 y = 0;
                         while (x < {{edgeStart}}) { x += 8; Camera.SetPosition(x, 0); Video.WaitVBlank(); Camera.Apply(); }
                         phase = 1;
                         u8 n = 0;
                         while (n < 12) { n += 1; x += 4; y += 2; Camera.SetPosition(x, y); Video.WaitVBlank(); Camera.Apply(); }
                         while (n < 24) { n += 1; x += 4; y -= 2; Camera.SetPosition(x, y); Video.WaitVBlank(); Camera.Apply(); }
                         phase = 2;
                         while (true) { Video.WaitVBlank(); }
                     }
                     """;
        var directory = RetroSharp.TestSupport.AabbQueryConformanceCases.StripedNarrowAndLarge(136, rows: 12);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
        Assert.Contains(build.Report.CodeSymbols, symbol => symbol.Name == GameBoyWorldPackRuntimeEmitter.WorldPackPrepareEdgeLabel);
        var phase = build.Report.UserVariables.Single(variable => variable.Name == "phase").Address;
        var cpu = new GameBoyTestCpu(build.Rom) { Marks = build.Report.CodeMarks, CycleAccurateLy = true, EnforceVblankVramWrites = true };
        // A row copies from the guard that lets it start in the active display to the end of its preparation: it must
        // end well before the commit window, from the last line the guard admits (a late start is the worst case).
        var guardDone = build.Report.CodeSymbols.Single(symbol => symbol.Name.StartsWith("packed_world_row_plane_guard_done_", StringComparison.Ordinal)).Address;
        var prepared = build.Report.CodeSymbols.Single(symbol => symbol.Name.StartsWith("worldpack_edge_prepare_success_", StringComparison.Ordinal)).Address;
        long copyStart = -1;
        long longestCopy = 0;
        var copies = 0;
        cpu.OnStep = step =>
        {
            if (step.ProgramCounter == guardDone)
            {
                copyStart = step.Cycle;
            }
            else if (step.ProgramCounter == prepared && copyStart >= 0)
            {
                longestCopy = Math.Max(longestCopy, step.Cycle - copyStart);
                copies++;
                copyStart = -1;
            }
        };
        var repeated = new List<int>();
        var panFrames = 0;
        var lastTick = cpu.VBlankWaitCompletions;
        for (var frame = 0; frame < 6_000 && cpu.Wram(phase) != 2; frame++)
        {
            cpu.RunPhysicalFrame();
            var tick = cpu.VBlankWaitCompletions;
            if (cpu.Wram(phase) == 1)
            {
                if (tick == lastTick)
                {
                    repeated.Add(panFrames);
                }

                panFrames++;
            }

            lastTick = tick;
        }

        Assert.Equal(2, cpu.Wram(phase));
        Assert.Empty(repeated);
        Assert.Equal(24, panFrames);
        Assert.True(copies >= 5, $"Only {copies} rows were copied from the plane, so the test no longer exercises the row copy.");
        const int scanlineCycles = 456;
        var lastEndLine = GameBoyPackedCameraRuntimeEmitter.SafeRowPlaneScanlineEnd - 1 + (longestCopy + scanlineCycles - 1) / scanlineCycles;
        Assert.True(
            // Four lines of headroom over the longest copy measured on this program's rows.
            lastEndLine <= GameBoyRomBuilder.PackedCommitWindowLastLine - 4,
            $"A row copy of {longestCopy} T-cycles that starts on line {GameBoyPackedCameraRuntimeEmitter.SafeRowPlaneScanlineEnd - 1} ends on line {lastEndLine}, less than 4 lines before the commit window ends.");
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
    }

    // What the camera and the world readers kept of the scene before, whatever it was, says nothing of the one that
    // activates: the camera starts at that scene's origin and shows the same picture after the same walk.
    [Fact]
    public void Activating_a_packed_scene_forgets_the_state_kept_for_the_scene_before()
    {
        const string source = """
                              import RetroSharp.Portable2D;

                              SceneAsset Narrow = Scene.Load("narrow.tmj");
                              SceneAsset Large = Scene.Load("large.tmj");

                              void Main()
                              {
                                  Video.Init();
                                  Camera.Init(272, 0, 24);
                                  u8 gate = 1;
                                  while (gate == 1) { }
                                  Scene.BeginActivate(Large);
                                  while (!Scene.AdvanceActivation()) { }
                                  gate = 3;
                                  while (gate == 3) { }
                                  i16 x = 0;
                                  while (x < 400) { x += 4; Camera.SetPosition(x, 0); Video.WaitVBlank(); Camera.Apply(); }
                                  gate = 5;
                                  while (true) { Video.WaitVBlank(); }
                              }
                              """;
        var directory = RetroSharp.TestSupport.AabbQueryConformanceCases.StripedNarrowAndLarge(136, rows: 12);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var gate = build.Report.UserVariables.Single(variable => variable.Name == "gate").Address;
        var kept = build.WorldActivationResetBlocks()
            .SelectMany(block => Enumerable.Range(block.Address, block.Bytes))
            .Select(address => (ushort)address)
            .ToArray();
        Assert.Contains(build.RamAddress("packed camera.VisibleCameraXLow"), kept);

        var clean = Run(0);
        var dirty = Run(0xA5);

        Assert.Equal(clean.Origin * 8, clean.VisibleX);
        Assert.Equal(clean.Kept, dirty.Kept);
        Assert.Equal(clean.Picture, dirty.Picture);

        (int Origin, int VisibleX, byte[] Kept, byte[] Picture) Run(byte left)
        {
            var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
            cpu.RunUntilWramEquals(gate, 1, 100_000_000);
            foreach (var address in kept)
            {
                cpu.SetWram(address, left);
            }

            cpu.SetWram(gate, 2);
            cpu.RunUntilWramEquals(gate, 3, 100_000_000);
            var origin = Word(cpu, build.RamAddress("world activation.OriginTileXLow"));
            var visibleX = Word(cpu, build.RamAddress("packed camera.VisibleCameraXLow"));
            var state = kept.Select(address => cpu.Wram(address)).ToArray();
            cpu.SetWram(gate, 4);
            cpu.RunUntilWramEquals(gate, 5, 100_000_000);
            return (origin, visibleX, state, BackgroundTileMapVram(cpu));
        }
    }

    private static int Word(GameBoyTestCpu cpu, ushort address) =>
        cpu.Wram(address) | cpu.Wram((ushort)(address + 1)) << 8;

    private static int Word(GameBoyTestCpu cpu, ushort lowAddress, ushort highAddress) =>
        cpu.Wram(lowAddress) | cpu.Wram(highAddress) << 8;

    // A camera that walks past the active world's edges shows that world's columns again, as the box queries read
    // them (AabbQueryConformanceCases), never the columns beside it in the map that holds every world (#1786):
    // Narrow, narrower than the screen, walked down and up 64 pixels in, where a row the camera streams wraps at
    // Narrow's width twice, then right past 256 columns, and Large after it, walked down and up, then left past its
    // first column and to where the screen's 20th column lies past Large's edge, then stepped a column at a time
    // across Large's edge, 4 pixels into a column so that 21 show, with a
    // row streamed at each, so that a row meets every count of cells left in the world and shows the world's first
    // column after its last (the cells past what the screen shows are rewritten by a column before they show, so a
    // wrap point beyond the shown ones is not observable). The camera is placed on both axes at once, so it streams
    // diagonally. Before any world activates, the camera starts at the map's first column and counts round the whole map's, whatever work RAM held.
    [Theory]
    [InlineData(24)]
    [InlineData(136)]
    public void A_camera_past_the_active_world_shows_its_columns_again(int largeWidth)
    {
        // Column 270, where the screen's 20th lies past Large's edge, either width.
        const int largeWalkEnd = 2160;
        // 208 pixels before the second pass over Large's edge at 2176 (1088 a pass), where a row of 23 cells crosses it
        // from its first to its last cell, or before a later one of Large's 192 pixels, which the same steps cover.
        const int sweepStart = 1968;
        var source = $$"""
                     import RetroSharp.Portable2D;

                     SceneAsset Narrow = Scene.Load("narrow.tmj");
                     SceneAsset Large = Scene.Load("large.tmj");

                     void Step(i16 x, i16 y)
                     {
                         Camera.SetPosition(x, y);
                         Video.WaitVBlank();
                         Camera.Apply();
                     }

                     void Main()
                     {
                         Video.Init();
                         Camera.Init({{largeWidth * 2}}, 0, 24);
                         u8 world = 0;
                         i16 x = 0;
                         while (x < 560) { x += 8; Camera.SetPosition(x, 0); Video.WaitVBlank(); Camera.Apply(); }
                         Scene.BeginActivate(Narrow);
                         while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                         world = 1;
                         x = 0;
                         while (x < 64) { x += 8; Camera.SetPosition(x, 0); Video.WaitVBlank(); Camera.Apply(); }
                         i16 y = 0;
                         while (y < 48) { y += 4; Camera.SetPosition(64, y); Video.WaitVBlank(); Camera.Apply(); }
                         while (y > 0) { y -= 4; Camera.SetPosition(64, y); Video.WaitVBlank(); Camera.Apply(); }
                         while (x < 2400) { x += 8; Camera.SetPosition(x, 0); Video.WaitVBlank(); Camera.Apply(); }
                         world = 0;
                         Scene.BeginActivate(Large);
                         while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                         world = 2;
                         while (y < 48) { y += 4; Camera.SetPosition(0, y); Video.WaitVBlank(); Camera.Apply(); }
                         while (y > 0) { y -= 4; Camera.SetPosition(0, y); Video.WaitVBlank(); Camera.Apply(); }
                         x = 0;
                         while (x > -200) { x -= 8; Camera.SetPosition(x, 0); Video.WaitVBlank(); Camera.Apply(); }
                         while (x < {{largeWalkEnd}}) { x += 8; Camera.SetPosition(x, 0); Video.WaitVBlank(); Camera.Apply(); }
                         while (x > {{sweepStart}}) { x -= 8; Camera.SetPosition(x, 0); Video.WaitVBlank(); Camera.Apply(); }
                         while (x < {{sweepStart + 232}})
                         {
                             Step(x + 4, 8);
                             Step(x + 4, 4);
                             x += 8;
                         }
                         world = 3;
                         while (true) { Video.WaitVBlank(); }
                     }
                     """;
        var directory = RetroSharp.TestSupport.AabbQueryConformanceCases.StripedNarrowAndLarge(largeWidth, rows: 12);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null);
        var plan = program.LibraryImage.Scenes!;
        Assert.True(GameBoyLibraryStaticSetup.Of(program).StaticSetup.Camera.StreamsDiagonally, "The camera does not stream diagonally.");
        Assert.True(
            build.Report.CodeSymbols.Any(symbol => symbol.Name == GameBoyWorldPackRuntimeEmitter.WorldPackPrepareEdgeLabel) == largeWidth > 128,
            $"The packed camera {(largeWidth > 128 ? "does not stream" : "streams")} a map {program.BackgroundImage.Columns.Map.Count} columns wide, so the test does not exercise the camera it names.");
        var world = build.Report.UserVariables.Single(variable => variable.Name == "world").Address;
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        // Work RAM holds anything at power-on: a camera set up before any world activates must not read it as one.
        ushort[] activeWorldPlace =
        [
            build.RamAddress("world activation.OriginTileXLow"), build.RamAddress("world activation.OriginTileXHigh"),
            build.RamAddress("world activation.WidthLow"), build.RamAddress("world activation.WidthHigh"),
            build.RamAddress("world activation.OriginPixelXLow"), build.RamAddress("world activation.OriginPixelXHigh"),
        ];
        foreach (var address in activeWorldPlace)
        {
            cpu.SetWram(address, 0x5A);
        }

        var checkedFrames = new int[3];
        for (var frame = 0; frame < 4_000 && cpu.Wram(world) != 3; frame++)
        {
            cpu.RunPhysicalFrame();
            Assert.True(cpu.ResetCount <= 1, $"frame {frame}: the game reset.");
            Assert.False(cpu.VramWrites.Any(write => write.Unsafe), $"frame {frame}: a VRAM write reached the picture while it was drawn.");
            var active = cpu.Wram(world);
            if (active is 1 or 2 && GameBoyShownCamera.LcdOn(cpu))
            {
                var shown = plan.Maps[active - 1];
                GameBoyShownCamera.AssertScreenShowsWorld(cpu, build, shown, $"{shown.Name}, frame {frame}");
                checkedFrames[active]++;
            }
        }

        Assert.Equal(3, cpu.Wram(world));
        Assert.True(
            checkedFrames[1] > 250 && checkedFrames[2] > 300,
            $"the screen was checked on {checkedFrames[1]} and {checkedFrames[2]} frames of the walks");
    }

    // A world narrower than the tilemap, and at least as wide as the screen, holds each of its columns in several
    // places: on the screen twice when it is as wide as the screen, or in a column the camera's window wrote past the
    // screen, and a row the camera streams across the world's edge holds columns of its end and of its start. A coin
    // taken and a tile set there leave no copy with the old tile as the camera walks either way, and a camera query past
    // the world's edge reads the set tile, as the world query does, and the world's first and third cells, solid,
    // beside it, while a world box from the set cell across the world's right edge does not count round to the first
    // (#1786). A world narrower than the screen shows once, with the blank tile beside it, where the camera queries find
    // nothing (`pastEdgeHits` 0), and the coin and the set tile change its one cell, though the other world, of
    // `largeCells`, 20 columns wide, repeats, so the camera's columns and a streamed row's span hold its columns at two
    // places (#3596); beside a 20-column world, the other is 80 columns wide, so the narrower decides the copies, or 16,
    // so the program holds both kinds. A change to a 20-column world comes at X 16, where the camera's columns hold the
    // coin's at both its places and the camera's right column lies left of the set cell's, counted round the world. The
    // change comes with the camera at `changeX`: over a world the screen shows once, left of it, where its cells lie at
    // the screen's right and a world's width to their left the screen's first columns, blank, or at its origin, where a
    // row the camera streams holds its cells and, a world's width on, blank columns. The coin's redraws fill a frame's
    // queue, so the tile is set once it has room. Over worlds as tall as the screen the program keeps the camera's Y at
    // 0, so the camera streams only columns; over taller ones it walks down and up, and streams rows too (#3651).
    [Theory]
    [InlineData(8, 9, 1, 0, -112, 10)]
    [InlineData(10, 9, -1, 1, 16, 40)]
    [InlineData(10, 9, 1, 1, 16, 8)]
    [InlineData(10, 20, 1, 1, 16, 8)]
    [InlineData(10, 20, 1, 1, 16, 40)]
    [InlineData(12, 9, -1, 1, 136, 10)]
    [InlineData(8, 20, -1, 0, 0, 10)]
    [InlineData(12, 20, 1, 1, 136, 10)]
    public void A_change_in_a_narrow_world_reaches_every_copy_of_its_cell(
        int narrowCells, int rows, int firstWay, int pastEdgeHits, int changeX, int largeCells)
    {
        var narrowPixels = narrowCells * 16;
        var cameraX = narrowPixels - 56;
        var probeX = 48 + narrowPixels - cameraX;
        int[] Narrow() => Enumerable.Range(0, narrowCells * rows).Select(cell => cell == narrowCells + 1 ? 3 : cell == narrowCells || cell == narrowCells + 2 || cell == narrowCells + 3 ? 2 : 1).ToArray();
        var directory = RetroSharp.TestSupport.CollectiblePrograms.Worlds(
            "collectibles",
            16,
            ("large.tmj", largeCells, rows, Enumerable.Range(0, largeCells * rows).Select(cell => cell == 0 ? 1 : 2).ToArray(), null),
            ("narrow.tmj", narrowCells, rows, Narrow(), null));
        var repeatNarrow = pastEdgeHits == 1 ? "Scene.RepeatHorizontally(Narrow);" : "";
        var repeatLarge = largeCells >= 10 ? "Scene.RepeatHorizontally(Large);" : "";
        var source = $$"""
                     enum TileKind { None, Coin }

                     SceneAsset Large = Scene.Load("large.tmj");
                     SceneAsset Narrow = Scene.Load("narrow.tmj");

                     void Main()
                     {
                         Video.Init();
                         {{repeatLarge}}
                         {{repeatNarrow}}
                         Camera.Init({{Math.Max(largeCells, narrowCells) * 2}}, 0, {{rows * 2}});
                         Scene.BeginActivate(Narrow);
                         while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                         i16 cameraX = 0;
                         i16 cameraY = 0;
                         u8 change = 0;
                         u8 taken = 0;
                         u8 cameraHit = 0;
                         u8 cameraTop = 0;
                         u8 worldHit = 0;
                         u8 cameraSolid = 0;
                         u8 worldPastEdge = 0;
                         u8 edgeQuery = 0;
                         u8 ready = 1;
                         while (true)
                         {
                             Video.WaitVBlank();
                             Camera.Apply();
                             Camera.SetPosition(cameraX, {{(rows > 9 ? "cameraY" : "0")}});
                             if (change == 2 && Scene.SetTile(48, 16, "sky"))
                             {
                                 change = 0;
                             }

                             if (change == 1)
                             {
                                 taken = (u8)Scene.Collect(16, 16, 16, 16, TileKind.Coin);
                                 change = 2;
                             }

                             cameraHit = (u8)Camera.AabbTiles({{probeX}}, 16, 8, 8, 1);
                             cameraTop = (u8)(Camera.AabbHitTop({{probeX}}, 16, 8, 8, 1) + 1);
                             worldHit = Scene.AabbTiles(48, 16, 8, 8, 1);
                             cameraSolid = (u8)(Camera.AabbTiles({{probeX - 48}}, 16, 8, 8, 1) + Camera.AabbTiles({{probeX - 16}}, 16, 8, 8, 1));
                             if (edgeQuery == 1)
                             {
                                 worldPastEdge = Scene.AabbTiles(56, 16, {{narrowPixels - 52}}, 8, 1);
                                 edgeQuery = 2;
                             }
                         }
                     }
                     """;
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var plan = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null).LibraryImage.Scenes!;
        var narrow = plan.Maps[1];
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        void Walk(int from, int to, Portable2DGameBoyMapImage shown, string context)
        {
            for (var x = from + Math.Sign(to - from) * 8; x != to + Math.Sign(to - from) * 8; x += Math.Sign(to - from) * 8)
            {
                cpu.SetWram(variables["cameraX"], (byte)x);
                cpu.SetWram((ushort)(variables["cameraX"] + 1), (byte)(x >> 8));
                cpu.RunAdditionalFrames(2);
                GameBoyShownCamera.AssertScreenShowsWorld(cpu, build, shown, $"{context}, camera {x}", repeats: pastEdgeHits == 1);
            }
        }

        cpu.RunUntilWramEquals(variables["ready"], 1);
        cpu.RunAdditionalFrames(10);
        Walk(0, cameraX, narrow, "before the change");
        Assert.True(
            cpu.Wram(variables["cameraHit"]) == pastEdgeHits && cpu.Wram(variables["cameraTop"]) == 17 * pastEdgeHits && cpu.Wram(variables["worldHit"]) == 1,
            $"Before the change the queries find {cpu.Wram(variables["cameraHit"])} and {cpu.Wram(variables["worldHit"])} solid tiles where the narrow scene has {pastEdgeHits} past its edge and one in it, and the camera's top {cpu.Wram(variables["cameraTop"]) - 1}, not {17 * pastEdgeHits - 1} (the cell's top, 16, or none, -1).");

        // The camera walks down and up at `changeX`, so a change reaches copies on either side of the world's edge. Over
        // a tall world the change comes while the camera walks up, so a row it queued may wait for the cell.
        Walk(cameraX, changeX, narrow, "to the change");
        var bottom = (rows - 9) * 16;
        void WalkDownAndUp(int? changeAt)
        {
            for (var y = 8; y <= bottom; y += 8)
            {
                cpu.SetWram(variables["cameraY"], (byte)y);
                cpu.RunAdditionalFrames(2);
            }

            for (var y = bottom - 8; y >= 0; y -= 8)
            {
                cpu.SetWram(variables["cameraY"], (byte)y);
                if (y == changeAt)
                {
                    cpu.SetWram(variables["change"], 1);
                }

                cpu.RunAdditionalFrames(2);
            }
        }

        if (bottom == 0)
        {
            cpu.SetWram(variables["change"], 1);
        }

        WalkDownAndUp(changeAt: 16);
        cpu.RunUntilWramEquals(variables["change"], 0);
        cpu.RunAdditionalFrames(4);
        Assert.Equal(1, cpu.Wram(variables["taken"]));

        // The coin's and the set cell's tiles become a sky cell's.
        var changed = narrow with { TileIds = narrow.TileIds.ToArray() };
        foreach (var cell in new[] { 1, 3 })
        {
            for (var tile = 0; tile < 4; tile++)
            {
                var (dx, dy) = (tile % 2, tile / 2);
                changed.TileIds[(2 + dy) * narrow.Width + cell * 2 + dx] = narrow.TileIds[dy * narrow.Width + dx];
            }
        }

        GameBoyShownCamera.AssertScreenShowsWorld(cpu, build, changed, "after the change", repeats: pastEdgeHits == 1);
        WalkDownAndUp(changeAt: null);
        cpu.RunAdditionalFrames(4);
        GameBoyShownCamera.AssertScreenShowsWorld(cpu, build, changed, "after the vertical walk", repeats: pastEdgeHits == 1);
        Walk(changeX, cameraX, changed, "after the change, to the walks");
        // Either way first, so the copies the window holds ahead of the screen, or behind it, show before a walk
        // writes them again.
        var far = cameraX + firstWay * narrowPixels * 2;
        Walk(cameraX, far, changed, "after the change");
        Walk(far, cameraX - firstWay * narrowPixels * 2, changed, "after the change, back");
        Walk(cameraX - firstWay * narrowPixels * 2, cameraX, changed, "after the change, to the query");

        // The world box walks a probe every 8 pixels of a world's width, which takes frames, so it runs once.
        cpu.SetWram(variables["edgeQuery"], 1);
        cpu.RunUntilWramEquals(variables["edgeQuery"], 2);
        Assert.True(
            cpu.Wram(variables["cameraHit"]) == 0 && cpu.Wram(variables["worldHit"]) == 0,
            $"After the set tile the camera query past the edge finds {cpu.Wram(variables["cameraHit"])} solid tiles and the world query {cpu.Wram(variables["worldHit"])}, not none.");
        Assert.True(
            cpu.Wram(variables["cameraSolid"]) == 2 * pastEdgeHits && cpu.Wram(variables["worldPastEdge"]) == 0,
            $"After the set tile a camera query past the edge finds {cpu.Wram(variables["cameraSolid"])} solid tiles over the world's first and third cells, both solid, not {2 * pastEdgeHits}, and a world box across its right edge {cpu.Wram(variables["worldPastEdge"])}, not none.");
        Assert.True(cpu.ResetCount <= 1, "The game reset.");
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    // A row the camera streams diagonally across the edge of a wide active world holds the coins of both its ends
    // in one span: more taken coins than any window within the world's columns holds, so a list that holds only
    // those would drop a coin taken while the row waited, which then shows again (#1915).
    [Fact]
    public void A_row_streamed_across_a_wide_worlds_edge_shows_every_coin_taken_at_both_its_ends()
    {
        const int cells = 40;
        const int rows = 20;
        const int coinRow = 3;
        const int coinsPerEnd = 6;
        var data = Enumerable.Range(0, cells * rows).Select(cell =>
            cell / cells == coinRow && (cell % cells < coinsPerEnd || cell % cells >= cells - coinsPerEnd) ? 3 : 1).ToArray();
        var directory = RetroSharp.TestSupport.CollectiblePrograms.Worlds("collectibles", 16, ("wide.tmj", cells, rows, data, null));
        var source = $$"""
                     enum TileKind { None, Coin }

                     SceneAsset Wide = Scene.Load("wide.tmj");

                     void Main()
                     {
                         Video.Init();
                         Camera.Init({{cells * 2}}, 0, {{rows * 2}});
                         Scene.BeginActivate(Wide);
                         while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                         i16 cameraX = 0;
                         i16 cameraY = 0;
                         u8 take = 0;
                         i16 next = 0;
                         u8 got = 0;
                         u8 ready = 1;
                         while (true)
                         {
                             Video.WaitVBlank();
                             Camera.Apply();
                             Camera.SetPosition(cameraX, cameraY);
                             if (take == 1)
                             {
                                 i16 x = next < {{coinsPerEnd}} ? next * 16 : ({{cells - coinsPerEnd}} + next - {{coinsPerEnd}}) * 16;
                                 got = (u8)Scene.Collect(x, {{coinRow * 16}}, 16, 16, TileKind.Coin);
                                 if (got > 0)
                                 {
                                     next = next + 1;
                                 }

                                 if (next == {{2 * coinsPerEnd}})
                                 {
                                     take = 2;
                                 }
                             }
                         }
                     }
                     """;
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var plan = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            sdkPluginRegistry: null).LibraryImage.Scenes!;
        var wide = plan.Maps[0];
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        void SetCamera(int x, int y)
        {
            cpu.SetWram(variables["cameraX"], (byte)x);
            cpu.SetWram((ushort)(variables["cameraX"] + 1), (byte)(x >> 8));
            cpu.SetWram(variables["cameraY"], (byte)y);
            cpu.SetWram((ushort)(variables["cameraY"] + 1), (byte)(y >> 8));
        }

        var changed = wide with { TileIds = wide.TileIds.ToArray() };
        foreach (var cell in Enumerable.Range(0, cells).Where(cell => cell < coinsPerEnd || cell >= cells - coinsPerEnd))
        {
            for (var tile = 0; tile < 4; tile++)
            {
                changed.TileIds[(coinRow * 2 + tile / 2) * wide.Width + cell * 2 + tile % 2] = wide.TileIds[tile / 2 * wide.Width + tile % 2];
            }
        }

        cpu.RunUntilWramEquals(variables["ready"], 1);
        cpu.RunAdditionalFrames(10);
        cpu.SetWram(variables["take"], 1);

        // The camera climbs and descends the world diagonally across its right edge while the coins are taken, one
        // pixel a frame in each direction, so the rows it streams wait for the coins as they go.
        var rightEdge = cells * 16 - 160;
        const int climb = 2 * 24;
        foreach (var offset in Enumerable.Range(0, climb + 1).Concat(Enumerable.Range(0, climb + 1).Reverse()))
        {
            SetCamera(rightEdge - 8 + offset, 24 + offset);
            cpu.RunAdditionalFrames(1);
        }

        cpu.RunAdditionalFrames(60);
        Assert.Equal(2 * coinsPerEnd, (int)cpu.Wram(variables["next"]));

        // From before the edge to the camera that shows the last left coin beyond it: every taken coin is on screen.
        for (var x = rightEdge - 8; x <= cells * 16 + coinsPerEnd * 16 - 160 + 16; x += 8)
        {
            SetCamera(x, 24);
            cpu.RunAdditionalFrames(3);
            GameBoyShownCamera.AssertScreenShowsWorld(cpu, build, changed, $"after the coins were taken, camera {x}");
        }

        Assert.True(cpu.ResetCount <= 1, "The game reset.");
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    // A world 40 columns wide and 20 rows high kept as a band from background row 4, beside one from row 0, whose rows
    // carry tiles 1, 2 and 3 in turn: after its activation the camera walks right across it, and the columns it streams
    // land in the band's rows, from row 4, where the commit starts the camera's top row (#3662).
    [Fact]
    public void Columns_streamed_over_a_band_world_land_in_its_rows()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        GameBoyTestSupport.WriteTiledTilesheetPng(directory, "worlds.png", 8, 8, 1, 2, 3, 0);
        WriteBandMap(directory, "top", streamY: 0, width: 40, height: 20);
        WriteBandMap(directory, "band", streamY: 4, width: 40, height: 20);
        const string source = """
                              import RetroSharp.Portable2D;

                              SceneAsset Top = Scene.Load("top.tmj");
                              SceneAsset Band = Scene.Load("band.tmj");

                              void Main()
                              {
                                  Video.Init();
                                  Camera.Init(40, 0, 20);
                                  Scene.BeginActivate(Band);
                                  while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                                  i16 x = 0;
                                  while (true)
                                  {
                                      Video.WaitVBlank();
                                      Camera.SetX(x);
                                      Camera.Apply();
                                      if (x < 160) { x += 2; }
                                  }
                              }
                              """;
        var plan = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source, directory, sdkLibraryRegistry: null, sdkLibraryImports: [], sdkPluginRegistry: null).LibraryImage.Scenes!;
        var band = plan.Maps.Single(world => world.Name == "Band");
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };

        var pictures = 0;
        for (var frame = 0; frame < 120; frame++)
        {
            cpu.RunPhysicalFrame();
            if (GameBoyShownCamera.LcdOn(cpu) && cpu.Wram(build.RamAddress("world activation.ActiveWorld")) == band.RuntimeId)
            {
                pictures++;
                GameBoyShownCamera.AssertScreenShowsWorld(cpu, build, band, $"frame {frame}", streamY: band.StreamY);
            }
        }

        Assert.True(pictures >= 90, $"the screen showed the band in {pictures} frames.");
        Assert.Equal(160, GameBoyShownCamera.Read(cpu, build, "after the walk").X - band.OriginTileX * 8);
    }

    // A world `width` columns wide and `height` rows high (20x6 unless named) kept as a band from background row
    // `streamY`, whose first row is solid; its rows carry tiles 1, 2 and 3 in turn.
    private static void WriteBandMap(string directory, string name, int streamY, int width = 20, int height = 6)
    {
        var tiles = string.Join(",", Enumerable.Range(0, width * height).Select(index => 1 + index / width % 3));
        var collision = string.Join(",", Enumerable.Range(0, width * height).Select(index => index < width ? 1 : 0));
        File.WriteAllText(
            Path.Combine(directory, name + ".tmj"),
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
                  { "name": "retrosharpStreamY", "type": "int", "value": {{streamY}} },
                  { "name": "retrosharpSceneY", "type": "int", "value": 0 },
                  { "name": "retrosharpSceneHeight", "type": "int", "value": {{height}} }
                ],
                "tilesets": [
                  { "firstgid": 1, "name": "worlds", "tilewidth": 8, "tileheight": 8, "tilecount": 4, "columns": 4, "image": "worlds.png", "imagewidth": 32, "imageheight": 8 }
                ],
                "layers": [
                  { "type": "tilelayer", "name": "scene", "width": {{width}}, "height": {{height}}, "data": [{{tiles}}] },
                  { "type": "tilelayer", "name": "collision", "width": {{width}}, "height": {{height}}, "data": [{{collision}}] }
                ]
              }
              """);
    }

    private static string WriteDistinctWorlds()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        GameBoyTestSupport.WriteTiledTilesheetPng(directory, "worlds.png", 8, 8, 1, 2, 3, 0);
        File.WriteAllText(
            Path.Combine(directory, "stage1.tsj"),
            """
            {
              "type": "tileset",
              "name": "stage1",
              "tilewidth": 8,
              "tileheight": 8,
              "tilecount": 4,
              "columns": 4,
              "image": "worlds.png",
              "imagewidth": 32,
              "imageheight": 8,
              "tiles": [
                {
                  "id": 0,
                  "objectgroup": {
                    "draworder": "topdown",
                    "objects": [ { "id": 1, "x": 0, "y": 0, "width": 8, "height": 8 } ]
                  },
                  "animation": [
                    { "tileid": 0, "duration": 16 },
                    { "tileid": 1, "duration": 16 }
                  ]
                }
              ]
            }
            """);
        File.WriteAllText(
            Path.Combine(directory, "stage2.tsj"),
            """
            {
              "type": "tileset",
              "name": "stage2",
              "tilewidth": 8,
              "tileheight": 8,
              "tilecount": 4,
              "columns": 4,
              "image": "worlds.png",
              "imagewidth": 32,
              "imageheight": 8,
              "tiles": [
                {
                  "id": 2,
                  "properties": [
                    { "name": "retrosharpCollision", "type": "string", "value": "Hazard" }
                  ],
                  "animation": [
                    { "tileid": 2, "duration": 16 },
                    { "tileid": 3, "duration": 16 }
                  ]
                }
              ]
            }
            """);
        WriteMap(directory, "stage1", width: 20, height: 18, gid: 1, streamY: 0);
        WriteMap(directory, "stage2", width: 24, height: 20, gid: 3, streamY: 0);
        return directory;
    }

    // Two 2-tile-high worlds of one tile: Stage1's has no flags, Stage2's is solid.
    private static string WriteWorldsWhereOnlyStage2IsSolid(int stage2Width = 2, int stage1Size = 2)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        GameBoyTestSupport.WriteTiledTilesheetPng(directory, "worlds.png", 8, 8, 1, 3);
        foreach (var (name, tiles) in new[]
                 {
                     ("plain", ""),
                     ("solid", """
                               ,
                               "tiles": [
                                 { "id": 0, "properties": [ { "name": "retrosharpCollision", "type": "string", "value": "Solid" } ] }
                               ]
                               """),
                 })
        {
            File.WriteAllText(
                Path.Combine(directory, name + ".tsj"),
                $$"""
                  {
                    "type": "tileset",
                    "name": "{{name}}",
                    "tilewidth": 8,
                    "tileheight": 8,
                    "tilecount": 2,
                    "columns": 2,
                    "image": "worlds.png",
                    "imagewidth": 16,
                    "imageheight": 8{{tiles}}
                  }
                  """);
        }

        WriteStaticMap(directory, "stage1", gid: 1, width: stage1Size, height: stage1Size, tileset: "plain.tsj");
        WriteStaticMap(directory, "stage2", gid: 1, width: stage2Width, height: 2, tileset: "solid.tsj");
        return directory;
    }

    // Guards #1709: the loop `while (!AdvanceActivation()) { WaitVBlank(); <work longer than vblank> }`
    // used to never finish, because the advance returned false without waiting while LY < 144.
    // The advance now waits for the vertical blank, so it must still turn the LCD off only there.
    [Fact]
    public void A_user_activation_loop_whose_work_outlasts_vblank_still_completes_activation()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        GameBoyTestSupport.WriteTiledTilesheetPng(directory, "worlds.png", 8, 8, 1, 2, 3, 0);
        WriteBandMap(directory, "stage1", streamY: 0);
        try
        {
            const string source = """
                                  import RetroSharp.Portable2D;

                                  SceneAsset Stage1 = Scene.Load("stage1.tmj");

                                  void Main()
                                  {
                                      Video.Init();
                                      Camera.Init(20, 0, 6);
                                      u8 done = 0;
                                      u16 work = 0;

                                      Scene.BeginActivate(Stage1);
                                      while (!Scene.AdvanceActivation())
                                      {
                                          Video.WaitVBlank();
                                          for (u16 i = 0; i < 1500; i++) { work = work + 1; }
                                      }
                                      done = 1;
                                      while (true) { }
                                  }
                                  """;

            var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory);
            var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
            var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };

            cpu.RunUntilWramEquals(variables["done"], 1, 20_000_000);

            // The activation still turns the LCD off only in a vertical blank, whatever the loop's work.
            var lcdOff = cpu.IoWrites.Where(write => write.Register == 0xFF40 && (write.Value & 0x80) == 0 && write.LcdEnabled).ToArray();
            Assert.True(lcdOff.Length > 0, "the activation never turned the LCD off, so the test does not watch when it does");
            Assert.All(lcdOff, write => Assert.True(write.Ly >= 144, $"the activation turned the LCD off on line {write.Ly}, while the picture was drawn"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string WriteTinyStaticWorlds(
        int worldCount = 2,
        int width = 1,
        int height = 1,
        int animatedWorldCount = 0,
        bool distinctTileMapPatterns = false,
        int animationFrames = 2)
    {
        var directory = Path.Combine(Path.GetTempPath(), "RetroSharp.GameBoy.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        GameBoyTestSupport.WriteTiledTilesheetPng(directory, "worlds.png", 8, 8, 1, 3);
        File.WriteAllText(
            Path.Combine(directory, "worlds.tsj"),
            """
            {
              "type": "tileset",
              "name": "worlds",
              "tilewidth": 8,
              "tileheight": 8,
              "tilecount": 2,
              "columns": 2,
              "image": "worlds.png",
              "imagewidth": 16,
              "imageheight": 8
            }
            """);
        if (animatedWorldCount > 0)
        {
            var frames = string.Join(
                ",\n",
                Enumerable.Range(0, animationFrames).Select(frame => $"{{ \"tileid\": {frame % 2}, \"duration\": 100 }}"));
            File.WriteAllText(
                Path.Combine(directory, "animated.tsj"),
                $$"""
                {
                  "type": "tileset",
                  "name": "animated",
                  "tilewidth": 8,
                  "tileheight": 8,
                  "tilecount": 2,
                  "columns": 2,
                  "image": "worlds.png",
                  "imagewidth": 16,
                  "imageheight": 8,
                  "tiles": [
                    {
                      "id": 0,
                      "animation": [ {{frames}} ]
                    }
                  ]
                }
                """);
        }
        for (var index = 1; index <= worldCount; index++)
        {
            WriteStaticMap(
                directory,
                $"stage{index}",
                gid: index % 2 == 0 ? 2 : 1,
                width,
                height,
                index <= animatedWorldCount ? "animated.tsj" : "worlds.tsj",
                // Six cells spell the scene's number in two tiles; the sixth is always the first tile, so no scene's map
                // is another's with the two tiles swapped, which scenes that number their tiles alike would share.
                distinctTileMapPatterns
                    ? Enumerable.Range(0, width * height).Select(tileIndex => 1 + (index >> (tileIndex % 6) & 1)).ToArray()
                    : null);
        }
        return directory;
    }

    private static void WriteStaticMap(
        string directory,
        string name,
        int gid,
        int width = 1,
        int height = 1,
        string tileset = "worlds.tsj",
        IReadOnlyList<int>? tileData = null)
    {
        File.WriteAllText(
            Path.Combine(directory, name + ".tmj"),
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
                  { "firstgid": 1, "source": "{{tileset}}" }
                ],
                "layers": [
                  {
                    "type": "tilelayer",
                    "name": "scene",
                    "width": {{width}},
                    "height": {{height}},
                    "data": [{{string.Join(',', tileData ?? Enumerable.Repeat(gid, width * height))}}]
                  }
                ]
              }
              """);
    }

    private static void WriteMap(string directory, string name, int width, int height, int gid, int streamY)
    {
        var data = string.Join(",", Enumerable.Repeat(gid, width * height));
        File.WriteAllText(
            Path.Combine(directory, name + ".tmj"),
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
                  { "name": "retrosharpStreamY", "type": "int", "value": {{streamY}} }
                ],
                "tilesets": [
                  { "firstgid": 1, "source": "{{name}}.tsj" }
                ],
                "layers": [
                  {
                    "type": "tilelayer",
                    "name": "scene",
                    "width": {{width}},
                    "height": {{height}},
                    "data": [{{data}}]
                  }
                ]
              }
              """);
    }
}
