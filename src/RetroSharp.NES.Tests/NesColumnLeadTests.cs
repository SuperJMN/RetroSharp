namespace RetroSharp.NES.Tests;

using RetroSharp.NES.Lowering;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// The lead a static band's packed camera fills in the nametable ring (ADR 0015, migration step 6), on runner-lift's
/// level with coins and on runner's world: columns written ahead of the camera and kept behind it, which a tile change,
/// a collect or an animation step must never leave showing another column's tiles or another frame, checked on what
/// the picture shows.
/// </summary>
[LongRunning]
public sealed class NesColumnLeadTests(ITestOutputHelper output)
{
    // runner-lift's coins lie on cell row 3, nametable rows 6 and 7.
    private const int CoinRow = 6;

    // runner-lift's level with coins: the camera moves to targetX, the program collects the coin at takeX, and it
    // counts its frame waits in waits.
    private const string CollectProgram = """
        import RetroSharp.Portable2D;

        SceneAsset Level = Scene.Load("Part2.tmx");

        enum TileKind { None, Coin }

        void Main()
        {
            Video.Init();
            Camera.Init(320, 0, 30);
            u16 targetX = 0;
            u16 takeX = 0;
            u8 take = 0;
            u8 coins = 0;
            u8 waits = 0;
            while (true)
            {
                Camera.SetPosition((i16)targetX, 0);
                if (take == 1)
                {
                    coins = coins + (u8)Scene.Collect((i16)takeX, 48, 8, 8, TileKind.Coin);
                    take = 2;
                }

                Video.WaitVBlank();
                Camera.Apply();
                waits = waits + 1;
            }
        }
        """;

    // A world of sky over ground, drawn with one palette as Scene.SetTile asks: the camera moves to targetX, and the
    // program draws a coin at SET_X, on cell row 2, and one more at FAR_X.
    private const string SetTileProgram = """
        import RetroSharp.Portable2D;

        SceneAsset Level = Scene.Load("settile.tmj");

        void Main()
        {
            Video.Init();
            Camera.Init(320, 0, 30);
            u16 targetX = 0;
            u8 change = 0;
            u8 changed = 0;
            while (true)
            {
                Camera.SetPosition((i16)targetX, 0);
                if (change == 1)
                {
                    if (Scene.SetTile(FAR_X, 32, "coin")) { changed = changed + 1; }
                    if (Scene.SetTile(SET_X, 32, "coin")) { changed = changed + 1; }
                    change = 2;
                }

                Video.WaitVBlank();
                Camera.Apply();
            }
        }
        """;

    public static TheoryData<string> Sides => new(["right", "left"]);

    private const string Standing = "standing";

    private const string WalkingAt16Pixels = "walking at 16 pixels a frame";

    public static TheoryData<string, string> Collects => new()
    {
        { "right", Standing },
        { "left", Standing },
        { "right", WalkingAt16Pixels },
    };

    // The camera fills its lead past one edge of the screen and stands. Scene.Collect takes a coin in the lead, in
    // columns the window holds, which trims the window there, so as the camera brings the coin onto the screen it shows
    // sky, never the coin the lead wrote. Or the camera then walks right at 16 pixels a frame, its lead refilling two
    // columns a vertical blank (#1589), until a vertical blank the level's Tiled animation takes commits only the first
    // column of a pair and leaves the second pending: the program then collects the coin of the lead just before that
    // column, which the collect gives up.
    [Theory]
    [MemberData(nameof(Collects))]
    public void A_tile_collected_in_the_lead_shows_taken_when_it_enters_the_screen(string side, string camera)
    {
        var right = side == "right";
        var walking = camera == WalkingAt16Pixels;

        // runner-lift's row 3 of cells is clear from cell 33 to 77 and from 80 to 87.
        int[] coins = walking ? [.. Enumerable.Range(66, 12), .. Enumerable.Range(80, 8)] : [right ? 70 : 82];
        var machine = LeadMachine.RunnerLift(CollectProgram, coins);
        AssertTheLeadTakesAChange(machine, right, right ? 800 : 1400, walking ? 1200 : right ? 1000 : 1200, () =>
        {
            var cell = walking ? WalkToACoinBeforeAPendingColumn(machine, coins) : coins[0];
            machine.AssertTheLeadHolds(cell);
            machine.Set("takeX", cell * 16);
            machine.Set("take", 1);
            machine.Frames(1);
            Assert.True(machine.Value("coins") == 1, "The collect took no coin.");
            return [cell];
        });
    }

    // Walks the camera right at 16 pixels a frame until a vertical blank leaves the second column of a pair pending,
    // and returns the coin cell just before that column, with the program back from that vertical blank's frame wait.
    private static int WalkToACoinBeforeAPendingColumn(LeadMachine machine, int[] coins)
    {
        for (var frame = 0; frame < 60; frame++)
        {
            machine.Set("targetX", machine.Value("targetX") + 16);
            machine.Frames(1);
            machine.RunToTheProgramsNextStep();
            if (machine.PendingSecondColumn is { } pending)
            {
                var cell = (pending - 2) / 2;
                Assert.True(coins.Contains(cell), $"The lead left scene column {pending} pending, past the test's coins; the test no longer collects before it.");
                return cell;
            }
        }

        Assert.Fail("In 60 frames of the walk no vertical blank left the second column of a pair pending; the test no longer collects before one.");
        return 0;
    }

    // The same with Scene.SetTile, which draws a coin in two cells of the lead, the farther one first.
    [Theory]
    [MemberData(nameof(Sides))]
    public void A_tile_changed_in_the_lead_shows_changed_when_it_enters_the_screen(string side)
    {
        var right = side == "right";
        var (far, near) = right ? (72, 70) : (80, 82);
        var source = SetTileProgram
            .Replace("FAR_X", (far * 16).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("SET_X", (near * 16).ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        var machine = LeadMachine.SkyOverGround(source);
        AssertTheLeadTakesAChange(machine, right, right ? 800 : 1400, right ? 1000 : 1200, () =>
        {
            machine.AssertTheLeadHolds(far, near);
            machine.Set("change", 1);
            machine.Frames(1);
            Assert.True(machine.Value("changed") == 2, $"Scene.SetTile changed {machine.Value("changed")} cells, not 2.");
            return [far, near];
        });
    }

    // Fills the lead to the right (or, after a run right, to the left) with the camera at x `at`, makes the change,
    // which returns the cells it changed, then moves the camera to x `to`, checking every frame that each of their
    // columns the picture shows shows the change.
    private static void AssertTheLeadTakesAChange(LeadMachine machine, bool right, int at, int to, Func<int[]> change)
    {
        if (right)
        {
            machine.MoveTo(at, 4);
        }
        else
        {
            machine.MoveTo(at + 200, 8);
            machine.MoveTo(at, 2);
        }

        machine.Frames(24);
        var columns = change().SelectMany(cell => new[] { 2 * cell, 2 * cell + 1 }).ToArray();
        var seen = new HashSet<int>();
        machine.MoveTo(to, 2, () =>
        {
            foreach (var column in columns.Where(machine.Shows))
            {
                seen.Add(column);
                Assert.True(machine.ShowsChanged(column), $"Frame {machine.Frame}: scene column {column}, which the program changed in the lead, shows its old tiles on the screen.");
            }
        });
        Assert.True(seen.Count == columns.Length, $"The camera showed only scene columns {string.Join(", ", seen.Order())} of [{string.Join(", ", columns)}].");
        machine.AssertVideoSafe();
    }

    // A bounded Camera.Follow over a non-repeating scene stops its lead at the world's ends: at the right end and at
    // the left end, the nametable ring still holds the world's 64 columns at that end, and standing, the camera writes
    // no nametable tile.
    [Fact]
    public void The_lead_stops_at_the_world_s_ends()
    {
        const string followProgram = """
            import RetroSharp.Portable2D;

            SceneAsset Level = Scene.Load("Part2.tmx");

            enum TileKind { None, Coin }

            struct Target : ICameraTarget
            {
                i16 x;

                pure i16 X() => x;
                pure i16 Y() => 0;
                pure i16 Width() => 16;
                pure i16 Height() => 16;
            }

            struct FollowGame : IGame
            {
                Target target;
                i16 targetX;
                u8 collect;

                void Start()
                {
                    target.x = 0;
                    Camera.Follow(target);
                }

                void Update()
                {
                    target.x = targetX;
                    if (collect != 0) { Scene.Collect(0, 0, 16, 16, TileKind.Coin); }
                }

                void Draw() { }
            }

            void Main()
            {
                FollowGame game;
                Game.Run(ref game);
            }
            """;
        var machine = LeadMachine.RunnerLift(followProgram);
        Action shown = machine.AssertShowsTheWorld;
        // Move target near right end (Camera.Follow walks at 2 px/frame and clamps at 2560 - 256 = 2304), then back to 0.
        foreach (var (targetX, expectedCameraX, end) in new[] { (2480, 2304, "right"), (0, 0, "left") })
        {
            machine.Set("targetX", targetX);
            for (var frames = 0; frames < 1400 && machine.ShownX != expectedCameraX; frames++)
            {
                machine.Frames(1, frames % 32 == 0 ? shown : null);
            }

            Assert.Equal(expectedCameraX, machine.ShownX);
            machine.Frames(30, shown);
            var written = 0;
            machine.Frames(10, () =>
            {
                shown();
                written += machine.LastFrameTileWrites.Count;
            });
            Assert.True(written == 0, $"At the level's {end} end the camera, standing, wrote {written} nametable tiles in 10 frames.");
            var ends = end == "right" ? Enumerable.Range(machine.WorldWidth - NesNameTableRing.RingColumns, NesNameTableRing.RingColumns) : Enumerable.Range(0, NesNameTableRing.RingColumns);
            var overwritten = ends.Where(column => !machine.ShowsTheWorld(column)).ToArray();
            Assert.True(overwritten.Length == 0, $"At the level's {end} end the nametables no longer hold scene columns {string.Join(", ", overwritten)}: the lead streamed past the end.");
        }

        machine.AssertVideoSafe();
    }

    // On a repeating packed scene (80 columns, Scene.RepeatHorizontally), Scene.Collect and Scene.SetTile stay valid
    // across both horizontal wrap seams (#4035): on-screen cells redraw at their wrapped ring column, off-screen lead
    // cells ahead across the seam trim the right side of the window, and off-screen behind-camera cells trim the left
    // side of the window so scrolling back shows the updated tile.
    [Fact]
    public void A_repeating_packed_lead_trims_and_redraws_collectibles_and_settile_across_both_seams()
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory)))!;
        const int tilesWidth = 40; // 80 hardware columns (packed, > 64, does not divide 64)
        const int widthCols = tilesWidth * 2;
        const int heightTiles = 15;
        var sample = Path.Combine(repository, CollectiblesSampleScenario.SampleDirectory);
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-repeat-lead-changes-");
        try
        {
            var tilesetsDir = Path.Combine(directory.FullName, "assets", "tilesets");
            var mapsDir = Path.Combine(directory.FullName, "assets", "maps");
            Directory.CreateDirectory(tilesetsDir);
            Directory.CreateDirectory(mapsDir);
            var tileset = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(sample, "assets", "tilesets", "coins.tsj")))!;
            tileset["image"] = Path.Combine(repository, "samples", "shared", "collectibles", "tiles.png");
            tileset["tiles"]![1]!["properties"]!.AsArray().Add(new System.Text.Json.Nodes.JsonObject { ["name"] = "name", ["type"] = "string", ["value"] = "ground" });
            tileset["tiles"]![1]!["animation"] = new System.Text.Json.Nodes.JsonArray(
                new System.Text.Json.Nodes.JsonObject { ["tileid"] = 1, ["duration"] = 250 },
                new System.Text.Json.Nodes.JsonObject { ["tileid"] = 0, ["duration"] = 250 });
            File.WriteAllText(Path.Combine(tilesetsDir, "coins.tsj"), tileset.ToJsonString());

            // Coins at authored (0, 2) [scene cols 0-1] and (4, 2) [scene cols 8-9]; sky elsewhere, ground on bottom row.
            var data = new System.Text.Json.Nodes.JsonArray();
            for (var row = 0; row < heightTiles; row++)
            {
                for (var col = 0; col < tilesWidth; col++)
                {
                    var gid = row == heightTiles - 1 ? 2
                        : row == 2 && (col == 0 || col == 4) ? 3
                        : 1;
                    data.Add(gid);
                }
            }

            var map = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(sample, "assets", "maps", "level.tmj")))!;
            map["width"] = tilesWidth;
            map["height"] = heightTiles;
            map["layers"]![0]!["width"] = tilesWidth;
            map["layers"]![0]!["height"] = heightTiles;
            map["layers"]![0]!["data"] = data;
            File.WriteAllText(Path.Combine(mapsDir, "level.tmj"), map.ToJsonString());

            const string source = """
                import RetroSharp.Portable2D;

                enum TileKind { None, Coin }

                void Main()
                {
                    Video.Init();
                    Scene.Load("assets/maps/level.tmj");
                    Scene.RepeatHorizontally();
                    Camera.Init(80, 0, 30);
                    i16 targetX = 0;
                    i16 actionX = 0;
                    u8 action = 0;
                    u8 results = 0;
                    while (true)
                    {
                        Camera.SetPosition(targetX, 0);
                        if (action == 1)
                        {
                            results = results + (u8)Scene.Collect(actionX, 32, 8, 8, TileKind.Coin);
                            action = 0;
                        }
                        if (action == 2)
                        {
                            if (Scene.SetTile(actionX, 32, "ground")) { results = results + 1; }
                            action = 0;
                        }

                        Video.WaitVBlank();
                        Camera.Apply();
                    }
                }
                """;
            var world = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(source, directory.FullName, sdkLibraryRegistry: null, sdkLibraryImports: null, sdkPluginRegistry: null)
                .VideoProgram.LibraryMap()!.LoweredWorld;
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory.FullName);
            Assert.True(build.Report.CodeSymbols.ContainsKey("nes_packed_lead_fill"), "Scene no longer uses packed column-lead runtime.");
            var vars = build.Report.UserVariables.ToDictionary(v => v.Name.Split('.')[^1], v => v.Address, StringComparer.Ordinal);
            var cpu = new NesTestCpu(build.Rom);
            var shownX = 0;
            void SetWord(string name, int value)
            {
                cpu.SetRam(vars[name], (byte)value);
                cpu.SetRam((ushort)(vars[name] + 1), (byte)(value >> 8));
            }

            void Step(int count = 1)
            {
                for (var i = 0; i < count; i++)
                {
                    cpu.RunFrames(cpu.PhysicalFrames + 1);
                    cpu.RunUntilScanline(240);
                    shownX = NesNameTableRing.VisibleCameraX(cpu, shownX);
                }
            }

            void MoveTo(int dest)
            {
                SetWord("targetX", dest);
                for (var i = 0; i < 400 && shownX != dest; i++)
                {
                    Step();
                }

                Step(20);
                Assert.Equal(dest, shownX);
            }

            Step(10);
            var skyTile = world.WorldTileIds[0];
            var coinTile = world.WorldTileIds[4 * widthCols + 0];
            var groundTile = world.WorldTileIds[(heightTiles * 2 - 2) * widthCols + 0];
            Assert.True(coinTile != skyTile && groundTile != skyTile);

            // 1. Straddle right seam at X = 400 (linear cols 50..81; cols 80-81 are scene cols 0-1 ON SCREEN, lead holds 82..95 = scene cols 2..15).
            MoveTo(400);
            Assert.Equal(coinTile, cpu.PpuVram(NesNameTableRing.NameTableAddress(80, 4)));
            Assert.Equal(coinTile, cpu.PpuVram(NesNameTableRing.NameTableAddress(88, 4))); // in the right lead!

            // 1a. Collect coin at scene col 0 (ON SCREEN past seam at linear col 80): redraws immediately.
            SetWord("actionX", 0);
            cpu.SetRam(vars["action"], 1);
            Step(6);
            Assert.Equal(1, cpu.Ram(vars["results"]));
            Assert.Equal(skyTile, cpu.PpuVram(NesNameTableRing.NameTableAddress(80, 4)));

            // 1b. Collect coin at scene col 8 (OFF SCREEN IN RIGHT LEAD at linear col 88): trims window right, then refills taken.
            SetWord("actionX", 64);
            cpu.SetRam(vars["action"], 1);
            Step(4);
            Assert.Equal(2, cpu.Ram(vars["results"]));
            MoveTo(480); // linear cols 60..91 -> linear col 88 is now on screen!
            Assert.Equal(skyTile, cpu.PpuVram(NesNameTableRing.NameTableAddress(88, 4)));

            // 1c. SetTile on scene col 50 (OFF SCREEN BEHIND camera at linear col 50, inside the 64-col window [48..107]!):
            // trims left side of window so walking back left re-prepares linear col 50 with the new ground tile.
            SetWord("actionX", 400);
            cpu.SetRam(vars["action"], 2);
            Step(4);
            Assert.Equal(3, cpu.Ram(vars["results"]));
            MoveTo(384); // linear cols 48..79 -> linear col 50 is back on screen!
            Assert.Equal(groundTile, cpu.PpuVram(NesNameTableRing.NameTableAddress(50, 4)));

            // 2. Walk left of column 0 to X = -32 (linear cols -4..27 = scene cols 76..79, 0..27; left lead holds -20..-5 = scene cols 60..75).
            MoveTo(-32);
            // 2a. SetTile on scene col 78 (ON SCREEN left of 0 at linear col -2, ring col 62): redraws immediately.
            SetWord("actionX", 78 * 8);
            cpu.SetRam(vars["action"], 2);
            Step(6);
            Assert.Equal(4, cpu.Ram(vars["results"]));
            Assert.Equal(groundTile, cpu.PpuVram(NesNameTableRing.NameTableAddress(-2, 4)));

            // 2b. SetTile on scene col 70 (OFF SCREEN IN LEFT LEAD at linear col -10, ring col 54): trims left lead, refills changed!
            SetWord("actionX", 70 * 8);
            cpu.SetRam(vars["action"], 2);
            Step(4);
            Assert.Equal(5, cpu.Ram(vars["results"]));
            MoveTo(-96); // linear cols -12..19 -> linear col -10 is now on screen!
            Assert.Equal(groundTile, cpu.PpuVram(NesNameTableRing.NameTableAddress(-10, 4)));
            Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
            Assert.True(cpu.ResetCount <= 1);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // A repeating packed scene whose width does not divide 64 (runner's 312-column stage1.tmx) animates its
    // nametable-rewriting Tiled animations across both horizontal wrap seams (#4035): animated runs animate in sync
    // at their shifted ring columns (including a 10-column run crossing the 31 -> 32 nametable boundary on pass 4)
    // and refresh in O(1) when entering from the lead past width and left of column 0.
    [Fact]
    public void A_repeating_packed_lead_animates_and_refreshes_tiles_across_both_seams()
    {
        var directory = TestRepository.Path("benchmarks/runner");
        var source = AnimatedProgram.Replace(
            "Camera.Init(312, 0, 40);",
            "Scene.RepeatHorizontally();\n            Camera.Init(312, 0, 40);",
            StringComparison.Ordinal);
        var videoProgram = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: null,
            sdkPluginRegistry: null).VideoProgram;
        var packed = videoProgram.LibraryMap()!;
        var world = packed.LoweredWorld;
        var anim = packed.Animations;
        Assert.True(anim.RewritesTiles && anim.WrapsAcrossStream, "Expected runner's repeating scene to use wrapped nametable-rewriting animations.");
        var definition = anim.Definitions[0];

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(
            source,
            directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        Assert.True(
            build.Report.CodeSymbols.ContainsKey("nes_packed_lead_fill")
            && build.Report.CodeSymbols.ContainsKey(Portable2DNesCamera.PublishVisibleCameraXRefreshingLabel),
            "Expected packed column-lead animation refresh runtime.");

        var vars = build.Report.UserVariables.ToDictionary(v => v.Name.Split('.')[^1], v => v.Address, StringComparer.Ordinal);
        var cpu = new NesTestCpu(build.Rom);
        var animCellsByCol = anim.Runs
            .SelectMany(run => Enumerable.Range(0, run.SubcellIndices.Count)
                .Select(i => (Col: run.HardwareX + i, Row: anim.StreamY + run.HardwareY, Subcell: run.SubcellIndices[i])))
            .GroupBy(c => c.Col)
            .ToDictionary(g => g.Key, g => g.Select(c => (c.Row, c.Subcell)).Distinct().ToArray());
        var firstAnimSceneCol = animCellsByCol.Keys.Min();
        var lastAnimSceneCol = animCellsByCol.Keys.Max();
        Assert.True(firstAnimSceneCol < world.Width && lastAnimSceneCol > firstAnimSceneCol);

        var shownX = 0;
        var wrong = new List<string>();
        void SetTarget(int x)
        {
            cpu.SetRam(vars["targetX"], (byte)x);
            cpu.SetRam((ushort)(vars["targetX"] + 1), (byte)(x >> 8));
        }

        void StepAndObserve(int count, HashSet<int>? seenFramesAt = null, IEnumerable<int>? observedLinearCols = null)
        {
            var cols = observedLinearCols?.ToArray();
            for (var i = 0; i < count; i++)
            {
                cpu.RunFrames(cpu.PhysicalFrames + 1);
                cpu.RunUntilScanline(240);
                shownX = NesNameTableRing.VisibleCameraX(cpu, shownX);
                if (cpu.Ram(NesRuntimeMemoryLayout.TransferScratch.PendingCommit) != 0)
                {
                    continue;
                }

                var frameIndex = cpu.Ram(build.Report.AnimationFrame(definition.Id));
                if (cols is not null)
                {
                    foreach (var linearCol in cols)
                    {
                        var sceneCol = ((linearCol % world.Width) + world.Width) % world.Width;
                        if (animCellsByCol.TryGetValue(sceneCol, out var cells))
                        {
                            foreach (var (row, subcell) in cells)
                            {
                                var actual = cpu.PpuVram(NesNameTableRing.NameTableAddress(linearCol, row));
                                var expected = definition.Frames[frameIndex].TileIds[subcell];
                                if (actual != expected)
                                {
                                    wrong.Add($"x={shownX} linearCol={linearCol} sceneCol={sceneCol} row={row}: tile ${actual:X2} != frame {frameIndex} tile ${expected:X2}");
                                }
                            }

                            seenFramesAt?.Add(frameIndex);
                        }
                    }
                }
            }
        }

        void WalkTo(int dest, int speed = 8)
        {
            var cur = (short)(cpu.Ram(vars["targetX"]) | (cpu.Ram((ushort)(vars["targetX"] + 1)) << 8));
            while (cur != dest)
            {
                cur = (short)(cur + Math.Clamp(dest - cur, -speed, speed));
                SetTarget(cur);
                StepAndObserve(1);
            }

            for (var i = 0; i < 60 && shownX != dest; i++)
            {
                StepAndObserve(1);
            }

            Assert.Equal(dest, shownX);
        }

        StepAndObserve(15);

        // 1. Walk past the right wrap seam so linear columns 312 + [first..last] are on screen (pass 1, ring shifted by 56).
        // Frame 0 of stage1.tsx holds for 1000 ms (60 frames), so observe 90 frames to guarantee >= 2 distinct frames.
        var pass1Cols = Enumerable.Range(firstAnimSceneCol, lastAnimSceneCol - firstAnimSceneCol + 1).Select(c => world.Width + c).ToArray();
        WalkTo((pass1Cols[0] - 8) * 8, speed: 16);
        var pass1Frames = new HashSet<int>();
        StepAndObserve(90, pass1Frames, pass1Cols);
        Assert.True(pass1Frames.Count >= 2, $"Animated columns past right seam showed only {pass1Frames.Count} frame(s).");

        // 2. Walk left across column 0 into negative X so linear columns [first..last] - 312 enter from the left lead and animate.
        var negCols = Enumerable.Range(firstAnimSceneCol, lastAnimSceneCol - firstAnimSceneCol + 1).Select(c => c - world.Width).ToArray();
        WalkTo(0, speed: 16);
        WalkTo((negCols[^1] + 2) * 8, speed: 8);
        // Wait until the animation advances to a different frame while negCols sit stale in the left lead, then step
        // left into negCols[^1] and check that the entering refresh updates it immediately!
        var leadFrame = cpu.Ram(build.Report.AnimationFrame(definition.Id));
        for (var i = 0; i < 90 && cpu.Ram(build.Report.AnimationFrame(definition.Id)) == leadFrame; i++)
        {
            StepAndObserve(1);
        }

        Assert.NotEqual(leadFrame, cpu.Ram(build.Report.AnimationFrame(definition.Id)));
        // Step left just past negCols[^1] so it enters from the left lead; check on the first settled frames before the next tick!
        SetTarget((negCols[^1] - 1) * 8);
        StepAndObserve(4);
        StepAndObserve(3, observedLinearCols: [negCols[^1]]);
        WalkTo((negCols[0] - 8) * 8, speed: 4);
        var negFrames = new HashSet<int>();
        StepAndObserve(90, negFrames, negCols);
        Assert.True(negFrames.Count >= 2, $"Animated columns left of column 0 showed only {negFrames.Count} frame(s).");

        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong.Take(12)));
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.True(cpu.ResetCount <= 1);

        // 3. With the authored 32-column run split preserved, trim a copy of stage1.tmx to 143 metatiles (286 columns,
        // 286 % 64 = 30) so the split run at scene cols 64..69 lands on ring cols 30..35 on pass 1 (linear 350..355),
        // exercising the dynamic 31 -> 32 nametable crossing in EmitRun!
        var trimmedDir = Directory.CreateTempSubdirectory("retrosharp-nes-anim-cross-");
        try
        {
            var mapsDir = Path.Combine(trimmedDir.FullName, "assets", "maps");
            Directory.CreateDirectory(mapsDir);
            foreach (var file in Directory.GetFiles(Path.Combine(directory, "assets", "maps")))
            {
                File.Copy(file, Path.Combine(mapsDir, Path.GetFileName(file)));
            }

            const int trimmedMetatiles = 143; // 286 hardware columns (286 % 64 == 30)
            var tmxPath = Path.Combine(mapsDir, "stage1.tmx");
            var doc = System.Xml.Linq.XDocument.Load(tmxPath);
            var mapEl = doc.Root!;
            mapEl.Attribute("width")!.Value = trimmedMetatiles.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var layerEl = mapEl.Element("layer")!;
            var oldW = int.Parse(layerEl.Attribute("width")!.Value, System.Globalization.CultureInfo.InvariantCulture);
            var oldH = int.Parse(layerEl.Attribute("height")!.Value, System.Globalization.CultureInfo.InvariantCulture);
            layerEl.Attribute("width")!.Value = trimmedMetatiles.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var dataEl = layerEl.Element("data")!;
            var oldCells = dataEl.Value.Split(',').Select(s => int.Parse(s.Trim(), System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            var trimmedCells = new List<int>(trimmedMetatiles * oldH);
            for (var r = 0; r < oldH; r++)
            {
                for (var c = 0; c < trimmedMetatiles; c++)
                {
                    trimmedCells.Add(oldCells[r * oldW + c]);
                }
            }

            dataEl.Value = "\n" + string.Join(",", trimmedCells) + "\n";
            doc.Save(tmxPath);

            var trimmedSource = source.Replace("Camera.Init(312, 0, 40);", "Camera.Init(286, 0, 40);", StringComparison.Ordinal);
            var trimmedVideo = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
                trimmedSource, trimmedDir.FullName, sdkLibraryRegistry: null, sdkLibraryImports: null, sdkPluginRegistry: null).VideoProgram;
            var trimmedPacked = trimmedVideo.RuntimeBackground.PackedMap!;
            var trimmedAnim = trimmedPacked.Animations;
            var trimmedDef = trimmedAnim.Definitions[0];
            // Verify a single run of the trimmed map actually spans ring columns 31 and 32 on pass 1 (+286).
            Assert.Contains(
                trimmedAnim.Runs,
                run => ((run.HardwareX + 286) & 63) <= 31 && ((run.HardwareX + 286) & 63) + run.SubcellIndices.Count > 32);
            var trimmedBuild = ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(
                trimmedSource, trimmedDir.FullName, sdkLibraryImports: [Portable2DTestLibrary.Import]);
            var trimmedVars = trimmedBuild.Report.UserVariables.ToDictionary(v => v.Name.Split('.')[^1], v => v.Address, StringComparer.Ordinal);
            var trimmedCpu = new NesTestCpu(trimmedBuild.Rom);
            var trimmedCellsByCol = trimmedAnim.Runs
                .SelectMany(run => Enumerable.Range(0, run.SubcellIndices.Count)
                    .Select(i => (Col: run.HardwareX + i, Row: trimmedAnim.StreamY + run.HardwareY, Subcell: run.SubcellIndices[i])))
                .GroupBy(c => c.Col)
                .ToDictionary(g => g.Key, g => g.Select(c => (c.Row, c.Subcell)).Distinct().ToArray());
            var crossCols = Enumerable.Range(64, 6).Select(c => 286 + c).ToArray(); // linear 350..355 -> ring 30..35
            var trimmedWrong = new List<string>();
            var trimmedShownX = 0;
            void StepTrimmed(int count, HashSet<int>? seenFrames = null, int[]? cols = null)
            {
                for (var i = 0; i < count; i++)
                {
                    trimmedCpu.RunFrames(trimmedCpu.PhysicalFrames + 1);
                    trimmedCpu.RunUntilScanline(240);
                    trimmedShownX = NesNameTableRing.VisibleCameraX(trimmedCpu, trimmedShownX);
                    if (cols is null || trimmedCpu.Ram(NesRuntimeMemoryLayout.TransferScratch.PendingCommit) != 0)
                    {
                        continue;
                    }

                    var fi = trimmedCpu.Ram(trimmedBuild.Report.AnimationFrame(trimmedDef.Id));
                    foreach (var lc in cols)
                    {
                        foreach (var (row, subcell) in trimmedCellsByCol[lc % 286])
                        {
                            var actual = trimmedCpu.PpuVram(NesNameTableRing.NameTableAddress(lc, row));
                            var expected = trimmedDef.Frames[fi].TileIds[subcell];
                            if (actual != expected)
                            {
                                trimmedWrong.Add($"linear={lc} ring={lc & 63} row={row}: ${actual:X2} != frame {fi} ${expected:X2}");
                            }
                        }

                        seenFrames?.Add(fi);
                    }
                }
            }

            var crossDest = (crossCols[0] - 8) * 8;
            for (var cur = 0; cur != crossDest;)
            {
                cur += Math.Clamp(crossDest - cur, -16, 16);
                trimmedCpu.SetRam(trimmedVars["targetX"], (byte)cur);
                trimmedCpu.SetRam((ushort)(trimmedVars["targetX"] + 1), (byte)(cur >> 8));
                StepTrimmed(1);
            }

            for (var i = 0; i < 60 && trimmedShownX != crossDest; i++)
            {
                StepTrimmed(1);
            }

            Assert.Equal(crossDest, trimmedShownX);
            var crossFrames = new HashSet<int>();
            StepTrimmed(90, crossFrames, crossCols);
            Assert.True(crossFrames.Count >= 2, $"Split run crossing 31->32 showed only {crossFrames.Count} frame(s).");
            Assert.True(trimmedWrong.Count == 0, string.Join(Environment.NewLine, trimmedWrong.Take(12)));
            Assert.DoesNotContain(trimmedCpu.PpuWrites, trimmedCpu.IsUnsafe);
            Assert.True(trimmedCpu.ResetCount <= 1);
        }
        finally
        {
            trimmedDir.Delete(recursive: true);
        }
    }

    // A repeating packed scene shown without a camera uses the static nametable-rewriting animation path, which relies
    // on runs splitting at column 32: an animated pair straddling authored columns 30..33 must write only columns 30..31
    // and never wrap into columns 0..1 of the rows below (#4035).
    [Fact]
    public void A_repeating_packed_scene_without_camera_keeps_animated_runs_within_each_nametable()
    {
        const int widthCells = 40;  // 80 hardware columns (packed, repeating, does not divide 64)
        const int heightCells = 15;
        object Property(string name, string value) => new { name, type = "string", value };
        var directory = CollectiblePrograms.Worlds(
            "collectibles", 16, widthCells, heightCells,
            ("level.tmj", Enumerable.Range(0, widthCells * heightCells).Select(i => (Col: i % widthCells, Row: i / widthCells) switch
            {
                { Row: 2, Col: 15 or 16 } => 3, // hardware cols 30..33, rows 4..5 (straddles column 32!)
                { Row: >= heightCells - 2 } => 2,
                _ => 1,
            }).ToArray(),
            [
                new { id = 0, properties = new[] { Property("name", "sky") } },
                new { id = 1, properties = new[] { Property("name", "ground") } },
                new
                {
                    id = 2,
                    properties = new[] { Property("name", "spark") },
                    animation = new[]
                    {
                        new { tileid = 2, duration = 100 },
                        new { tileid = 1, duration = 100 },
                        new { tileid = 0, duration = 100 },
                    },
                },
            ]));
        const string source = """
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                Scene.Load("level.tmj");
                Scene.RepeatHorizontally();
                while (true)
                {
                    Video.WaitVBlank();
                }
            }
            """;
        var program = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source, directory, sdkLibraryRegistry: null, sdkLibraryImports: null, sdkPluginRegistry: null).VideoProgram;
        var anim = program.RuntimeBackground.PackedMap!.Animations;
        Assert.True(anim.RewritesTiles && anim.WrapsAcrossStream, "Expected a repeating scene with nametable-rewriting animations.");
        var skyTile = program.LibraryMap()!.LoweredWorld.WorldTileIds[5 * 80 + 0];

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        Assert.DoesNotContain("nes_packed_lead_fill", build.Report.CodeSymbols.Keys);
        var cpu = new NesTestCpu(build.Rom);
        var seenAtCol30 = new HashSet<int>();
        for (var frame = 1; frame <= 45; frame++)
        {
            cpu.RunFrames(frame);
            cpu.RunUntilScanline(240);
            seenAtCol30.Add(cpu.PpuVram(NesNameTableRing.NameTableAddress(30, 4)));
            // Columns 0..1 of rows 5 and 6 must stay untouched sky (never overwritten by an unsplit run wrapping past col 31!).
            Assert.Equal(skyTile, cpu.PpuVram(NesNameTableRing.NameTableAddress(0, 5)));
            Assert.Equal(skyTile, cpu.PpuVram(NesNameTableRing.NameTableAddress(1, 5)));
            Assert.Equal(skyTile, cpu.PpuVram(NesNameTableRing.NameTableAddress(0, 6)));
            Assert.Equal(skyTile, cpu.PpuVram(NesNameTableRing.NameTableAddress(1, 6)));
        }

        Assert.True(seenAtCol30.Count >= 2, $"Expected column 30 to animate across frames, saw only {seenAtCol30.Count} distinct tile(s).");
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.Equal(1, cpu.ResetCount);
    }

    // A narrow repeating packed scene (40 columns < 65) activated beside a wide scene uses the packed column lead under
    // WrapsAtActiveWorldWidth (#4035). When a scene column (col 36) is pending in the left lead (linear col -4) while its
    // alias (linear col +36) is already committed in the right lead, Scene.Collect updates the pending column's edge list
    // AND trims the committed right-lead alias so neither side shows a stale coin. So does a change of the cell to sky
    // (`sets`), which joins no edge list: the pending column reads it from the change list (#4714).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_narrow_activated_repeating_scene_updates_pending_and_committed_aliases_across_the_lead(bool sets)
    {
        const int narrowWidthCells = 20; // 40 hardware columns (< 65 -> both leads hold copies of col 36)
        const int wideWidthCells = 50;   // 100 hardware columns (forces packed column lead)
        const int heightCells = 15;
        const int coinCellX = 16;        // hardware cols 32-33: at X=-16 (u=-2), d_back=-6 (left pending) AND d_fwd=+34 (right committed)
        const int coinCellY = 2;         // hardware rows 4-5
        object Property(string name, string value) => new { name, type = "string", value };
        object[] tiles =
        [
            new { id = 0, properties = new[] { Property("name", "sky") } },
            new { id = 1, properties = new[] { Property("name", "ground") } },
            new { id = 2, properties = new[] { Property("name", "coin"), Property("kind", "Coin"), Property("collected", "sky") } },
        ];
        var wideData = Enumerable.Range(0, wideWidthCells * heightCells)
            .Select(i => i / wideWidthCells >= heightCells - 2 ? 2 : 1)
            .ToArray();
        // narrow.tmj (20x15 cells = 40x30 cols) with a coin at (16, 2) and a ground marker at (0, 6).
        var narrowData = Enumerable.Range(0, narrowWidthCells * heightCells)
            .Select(i => (Col: i % narrowWidthCells, Row: i / narrowWidthCells) switch
            {
                { Row: >= heightCells - 2 } or { Row: 6, Col: 0 } => 2,
                { Row: coinCellY, Col: coinCellX } => 3,
                _ => 1,
            })
            .ToArray();
        var directory = CollectiblePrograms.Worlds(
            "collectibles", 16,
            ("wide.tmj", wideWidthCells, heightCells, wideData, tiles),
            ("narrow.tmj", narrowWidthCells, heightCells, narrowData, tiles));

        const string collects = """
            import RetroSharp.Portable2D;

            SceneAsset Wide = Scene.Load("wide.tmj");
            SceneAsset Narrow = Scene.Load("narrow.tmj");

            enum TileKind { None, Coin }

            void Main()
            {
                u8 ready = 0;
                Video.Init();
                Scene.RepeatHorizontally(Narrow);
                Scene.BeginActivate(Narrow);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Camera.Init(100, 0, 30);
                i16 targetX = 0;
                u8 collect = 0;
                u8 pulse = 0;
                i16 taken = 0;
                u8 waits = 0;
                ready = 1;
                while (true)
                {
                    if (collect == 1)
                    {
                        taken = Scene.Collect(256, 32, 16, 16, TileKind.Coin);
                        collect = 2;
                    }
                    else if (pulse == 1)
                    {
                        Scene.SetTile(0, 0, "ground");
                        pulse = 0;
                    }

                    Camera.SetX(targetX);
                    Video.WaitVBlank();
                    Camera.Apply();
                    waits += 1;
                }
            }
            """;
        const string collect = "taken = Scene.Collect(256, 32, 16, 16, TileKind.Coin);";
        Assert.Contains(collect, collects, StringComparison.Ordinal);
        var source = sets ? collects.Replace(collect, "if (Scene.SetTile(256, 32, \"sky\")) { taken = 1; }", StringComparison.Ordinal) : collects;
        var program = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source, directory, sdkLibraryRegistry: null, sdkLibraryImports: null, sdkPluginRegistry: null).VideoProgram;
        var narrowWorld = program.LibraryScene(1).LoweredWorld;
        var skyTile = narrowWorld.WorldTileIds[coinCellY * 2 * narrowWorld.Width + 0];
        var coinTile = narrowWorld.WorldTileIds[coinCellY * 2 * narrowWorld.Width + coinCellX * 2];
        var groundTile = narrowWorld.WorldTileIds[12 * narrowWorld.Width + 0];
        Assert.NotEqual(skyTile, coinTile);
        Assert.NotEqual(skyTile, groundTile);

        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        Assert.Contains("nes_packed_lead_fill", build.Report.CodeSymbols.Keys);
        var vars = build.Report.UserVariables.ToDictionary(v => v.Name.Split('.')[^1], v => v.Address, StringComparer.Ordinal);
        var cpu = new NesTestCpu(build.Rom);
        var frame = 0;
        void SetTarget(int x)
        {
            cpu.SetRam(vars["targetX"], (byte)x);
            cpu.SetRam((ushort)(vars["targetX"] + 1), (byte)(x >> 8));
        }

        // Wait for Narrow activation.
        for (var i = 0; i < 300 && cpu.Ram(vars["ready"]) == 0; i++) cpu.RunFrames(++frame);
        Assert.Equal(1, cpu.Ram(vars["ready"]));
        // Stand at X = 0 so right lead commits linear col +32 (which holds the coin).
        for (var i = 0; i < 30; i++) cpu.RunFrames(++frame);
        Assert.Equal(coinTile, cpu.PpuVram(NesNameTableRing.NameTableAddress(32, coinCellY * 2)));

        // Queue a one-shot on-screen SetTile right as we turn left: after DrainWaitFrames (4) frames, VBlank drains
        // the queue AND commits only Slot0 (col 33, linear -7), leaving Slot1 (col 32, linear -8) pending with
        // QueueCount == 0 while linear +32 (d_fwd = 34) is still committed in the right lead!
        cpu.SetRam(vars["pulse"], 1);
        SetTarget(-16);
        var caughtPending = false;
        var trace = new List<string>();
        for (var i = 0; i < 20; i++)
        {
            // Advance to right after Camera.Apply() (top of the next Main loop iteration), so poking collect = 1
            // executes Scene.Collect while Slot1 (col 32, linear -8) is still pending before WaitVBlank commits it!
            cpu.RunUntilRamEquals(vars["waits"], (byte)(cpu.Ram(vars["waits"]) + 1));
            var s0State = cpu.Ram((ushort)(build.RamAddress("packed camera.Slot0") + NesPackedCameraRuntime.StateOffset));
            var s1State = cpu.Ram((ushort)(build.RamAddress("packed camera.Slot1") + NesPackedCameraRuntime.StateOffset));
            var s1Edge = cpu.Ram((ushort)(build.RamAddress("packed camera.Slot1") + NesPackedCameraRuntime.WorldEdgeLowOffset));
            var qCount = cpu.Ram(build.RamAddress("collectibles.QueueCount"));
            trace.Add($"f{i}:s0={s0State},s1={s1State}@{s1Edge},q={qCount}");
            if (s1State == NesPackedCameraRuntime.Resident && s0State != NesPackedCameraRuntime.Resident && s1Edge == 32 && qCount == 0)
            {
                caughtPending = true;
                break;
            }
        }

        Assert.True(caughtPending, $"Expected Slot1 (col 32, linear -8) pending alone with empty queue: {string.Join(" ", trace.Take(10))}");
        cpu.SetRam(vars["collect"], 1);
        for (var i = 0; i < 10 && cpu.Ram(vars["collect"]) != 2; i++)
        {
            cpu.RunUntilRamEquals(vars["waits"], (byte)(cpu.Ram(vars["waits"]) + 1));
        }

        Assert.Equal(2, cpu.Ram(vars["collect"]));
        Assert.Equal(1, cpu.Ram(vars["taken"]));

        // Walk right first (only 6 columns, so +32 was never evicted by a far-left walk!) to bring linear col +32
        // (the previously committed right-lead alias) onto screen: must show sky, proving the right lead was trimmed!
        SetTarget(32);
        for (var i = 0; i < 40; i++) cpu.RunUntilRamEquals(vars["waits"], (byte)(cpu.Ram(vars["waits"]) + 1));
        Assert.Equal(skyTile, cpu.PpuVram(NesNameTableRing.NameTableAddress(32, coinCellY * 2)));
        Assert.Equal(skyTile, cpu.PpuVram(NesNameTableRing.NameTableAddress(33, coinCellY * 2)));

        // Standing at X = 32 (u = 4), the right lead fills to 4 + 49 = 53 (odd); walking right to X = 400 (u = 50)
        // fills pairs (53, 54), ..., (79, 80), landing 2 * W = 80 on Slot1 (EmitColumnLeadSecondColumn).
        SetTarget(400);
        for (var i = 0; i < 60; i++) cpu.RunUntilRamEquals(vars["waits"], (byte)(cpu.Ram(vars["waits"]) + 1));
        Assert.Equal(groundTile, cpu.PpuVram(NesNameTableRing.NameTableAddress(80, 12)));

        // Walk left to bring linear col -8 (the pending left-lead copy) onto screen: must ALSO show sky!
        SetTarget(-64);
        for (var i = 0; i < 80; i++) cpu.RunUntilRamEquals(vars["waits"], (byte)(cpu.Ram(vars["waits"]) + 1));
        Assert.Equal(skyTile, cpu.PpuVram(NesNameTableRing.NameTableAddress(-8, coinCellY * 2)));
        Assert.Equal(skyTile, cpu.PpuVram(NesNameTableRing.NameTableAddress(-7, coinCellY * 2)));
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.Equal(1, cpu.ResetCount);
    }

    // runner's world (benchmarks/runner), whose question blocks animate by rewriting their tiles, under a camera the
    // test moves through targetX; setting off to 1 turns the animation off.
    private const string AnimatedProgram = """
        void Main()
        {
            u16 targetX = 0;
            u8 off = 0;
            Video.Init();
            Scene.Load("assets/maps/stage1.tmx");
            Camera.Init(312, 0, 40);
            while (true)
            {
                if (off == 1)
                {
                    BackgroundAnimation.SetEnabled(false);
                    off = 2;
                }

                Camera.SetPosition((i16)targetX, 0);
                Video.WaitVBlank();
                Camera.Apply();
            }
        }
        """;

    // The frames the picture takes to follow its target: a target set before a frame shows within this many frames.
    internal const int ShownLatency = 2;

    // runner's question blocks animate every 100 ms for most of each second, by rewriting their tiles, and the
    // animation commit writes only the runs the screen shows. The lead keeps the columns it wrote however many steps
    // come (#1588): the camera brings the blocks in from the uploaded nametables after a step, from just past the
    // screen's right edge and from just before its left edge after steps it stood through beside a block the screen
    // shows, and then moves about at 1 to 3 pixels a frame. Whenever their columns are on the screen, all the cells of
    // one animation show the same frame, and below the walk cap the picture keeps to its target. Once the program turns
    // the animation off, the blocks the lead brings in show the frame the screen kept.
    [Fact]
    public void An_animated_run_entering_from_the_lead_shows_its_current_frame()
    {
        var animated = AnimatedWorld.Value;
        var cpu = new NesTestCpu(animated.Build.Rom);
        var variables = animated.Build.Report.UserVariables.ToDictionary(variable => variable.Name.Split('.')[^1], variable => variable.Address, StringComparer.Ordinal);
        var picture = new AnimatedPicture(cpu, animated);
        var target = 0;
        var lagging = new List<string>();

        void Frame()
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            cpu.RunUntilScanline(240);
            picture.Observe();
        }

        void Wait(int frames)
        {
            for (var i = 0; i < frames; i++)
            {
                Frame();
            }
        }

        void MoveTo(int x, int pixelsPerFrame)
        {
            while (target != x || picture.ShownX != x)
            {
                target += Math.Clamp(x - target, -pixelsPerFrame, pixelsPerFrame);
                cpu.SetRam(variables["targetX"], (byte)target);
                cpu.SetRam((ushort)(variables["targetX"] + 1), (byte)(target >> 8));
                Frame();

                // Below the walk cap the lead, or the columns the camera streams itself, keep the picture within its
                // latency of its target: a column the fill keeps pending holds back no crossing into the lead.
                if (pixelsPerFrame <= 3 && Math.Abs(picture.ShownX - target) > ShownLatency * pixelsPerFrame)
                {
                    lagging.Add($"frame {picture.Frame}: picture at x {picture.ShownX}, target {target}");
                }

                Assert.True(picture.Frame < 3_000, $"The camera no longer reaches x {x}.");
            }
        }

        void AssertHeldOffTheScreen(int column, string where) =>
            Assert.True(
                picture.HeldOffTheScreen(column),
                $"{where}: question block column {column} no longer lies written in the nametables off the screen; the test does not bring it in from the lead.");

        // The nametables uploaded with the world hold the question blocks' first columns; after a second, which holds
        // animation steps, the camera runs to them at its walk cap.
        for (var i = 0; i < 60 && (cpu.PpuMask & 0x08) == 0; i++)
        {
            Frame();
        }

        Wait(30);
        AssertHeldOffTheScreen(60, "after the upload");
        Wait(60);
        MoveTo(320, 8);

        // Columns the lead took just past the screen's right edge, while the screen shows the first question block
        // column, and just before its left edge, while it shows the last two: the camera stands there for a second, then
        // brings them onto the screen.
        MoveTo(160, 8);
        MoveTo(232, 2);
        AssertHeldOffTheScreen(61, "standing at x 232, over the first question block column");
        Wait(60);
        MoveTo(296, 2);
        MoveTo(700, 8);
        MoveTo(544, 2);
        AssertHeldOffTheScreen(67, "standing at x 544, over the last question block columns");
        Wait(60);
        MoveTo(480, 2);

        // Then about, at 1 to 3 pixels a frame.
        MoveTo(640, 2);
        Wait(40);
        MoveTo(240, 3);
        MoveTo(560, 1);

        // An animation turned off keeps the frame it shows, in the runs the lead brings in too.
        MoveTo(568, 1);
        AssertHeldOffTheScreen(69, "turning the animation off right of the question blocks");
        cpu.SetRam(variables["off"], 1);
        Wait(2);
        var stepsBeforeOff = picture.Steps;
        var enteredBeforeOff = picture.Entered;
        MoveTo(400, 3);
        output.WriteLine($"{picture.Steps} animation steps on the screen, {picture.Entered} question block columns entering beside one it showed.");
        Assert.True(picture.Steps == stepsBeforeOff, $"{picture.Steps - stepsBeforeOff} animation steps showed on the screen while the animation was off.");
        Assert.True(
            picture.Steps > 5 && picture.Entered > 4 && picture.Entered > enteredBeforeOff,
            $"{picture.Steps} animation steps showed on the screen and {picture.Entered} question block columns entered it beside one it showed: the walk no longer brings animated runs in from the lead.");
        Assert.True(picture.Wrong.Count == 0, string.Join(Environment.NewLine, picture.Wrong.Take(12)));
        Assert.True(lagging.Count == 0, $"The picture fell behind its target, moving at 1 to 3 pixels a frame: {string.Join("; ", lagging.Take(8))}.");
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.True(cpu.ResetCount <= 1, $"The program reset {cpu.ResetCount - 1} times after power-on.");
    }

    // A camera that keeps a lead walks up to 16 pixels a frame (ADR 0015, migration step 8). Over runner's world, whose
    // question blocks animate every 100 ms for most of each second, the camera's target runs at 16 pixels a frame from
    // the level's left end to its right end and back, over the question blocks both ways, and then stands. On every
    // frame each column the picture shows, the partly visible ones included, shows the world's tiles and palettes, the
    // cells of one animation the same frame; the picture moves at most 16 pixels a frame and never passes its target.
    // Each vertical blank the animation takes leaves room for one column, so the lead may run out and the picture fall
    // behind its target: above 4 pixels a frame the picture may stutter (#1821). Every vertical blank ends its writes,
    // the OAM DMA included, within the 2,273-cycle window and the frame plan's model of it. It reaches both ends. The
    // program moves its camera before its frame wait, or after it, where the scroll the next vertical blank restores
    // leaves no vertical blank between the move and the picture (#1581).
    [Theory]
    [MemberData(nameof(Orders))]
    public void A_camera_at_16_pixels_a_frame_over_runner_s_world_shows_only_the_world(string order)
    {
        const int speed = 16;
        var animated = (order == AfterTheFrameWait ? AnimatedWorldMovedAfterTheWait : AnimatedWorld).Value;
        var (build, _, _, animatedCells, world) = animated;
        var cpu = new NesTestCpu(build.Rom);
        var targetX = build.Report.UserVariables.Single(variable => variable.Name.EndsWith("targetX", StringComparison.Ordinal)).Address;
        var picture = new AnimatedPicture(cpu, animated);
        for (var i = 0; i < 60 && (cpu.PpuMask & 0x08) == 0; i++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            cpu.RunUntilScanline(240);
            picture.Observe();
        }

        Assert.True((cpu.PpuMask & 0x08) != 0, "runner's scene never showed.");
        for (var i = 0; i < 30; i++)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            cpu.RunUntilScanline(240);
            picture.Observe();
        }

        // The camera stays on the band's top row, so the picture shows its first 30 rows.
        Assert.True(world.StreamY == 0 && world.Height >= NesPackedCameraRuntime.NameTableRows, "runner's band no longer starts at row 0 and fills a nametable's rows.");
        var target = 0;
        var trailing = 0;
        var fastOverQuestionBlocks = new Dictionary<int, int> { [1] = 0, [-1] = 0 };

        void Frame(int direction)
        {
            var previous = picture.ShownX;
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            cpu.RunUntilScanline(240);
            picture.Observe();
            var x = picture.ShownX;
            Assert.True(cpu.ScrollY == 0, $"Frame {picture.Frame}: the picture scrolled to y {cpu.ScrollY}, below the band's first row.");
            var step = Math.Abs(x - previous);
            Assert.True(step <= speed, $"Frame {picture.Frame}: the picture moved {step} pixels, past the camera's cap of {speed}.");
            Assert.True((target - x) * direction >= 0, $"Frame {picture.Frame}: the picture at x {x} passed its target {target}.");
            trailing += Math.Abs(target - x) > ShownLatency * speed ? 1 : 0;
            if (step == speed && animatedCells.Keys.Any(column => column >= x / 8 && column <= (x + 255) / 8))
            {
                fastOverQuestionBlocks[direction]++;
            }
        }

        var rightEnd = (world.Width - NesNameTableRing.ScreenColumns) * 8;
        foreach (var (destination, direction) in new[] { (rightEnd, 1), (0, -1) })
        {
            while (target != destination)
            {
                target += Math.Clamp(destination - target, -speed, speed);
                cpu.SetRam(targetX, (byte)target);
                cpu.SetRam((ushort)(targetX + 1), (byte)(target >> 8));
                Frame(direction);
            }

            for (var frames = 0; frames < 120 && picture.ShownX != destination; frames++)
            {
                Frame(direction);
            }

            Assert.True(picture.ShownX == destination, $"The picture stopped at x {picture.ShownX}, short of {destination}.");
        }

        var videoSafe = Assert.Single(build.Report.CpuWork.Windows, window => window.Id == SdkCpuWorkWindowIds.VideoSafe);
        var modelled = Assert.IsType<long>(videoSafe.KnownUpper);
        var nmiToLastWrite = NmiToLastWrite(cpu);
        output.WriteLine($"{trailing} frames the picture trailed its target; NMI to the last PPU or OAM write: worst {nmiToLastWrite.Max()} cycles, the frame plan's model {modelled}.");
        Assert.True(picture.Wrong.Count == 0, string.Join(Environment.NewLine, picture.Wrong.Take(12)));
        Assert.True(
            fastOverQuestionBlocks.Values.All(count => count >= 2),
            $"The picture moved {speed} pixels a frame with question blocks on the screen on {fastOverQuestionBlocks[1]} frames to the right and {fastOverQuestionBlocks[-1]} to the left; the test no longer runs over them at its cap.");
        Assert.True(
            nmiToLastWrite.Max() <= NesFramePlan.NtscCpuCyclesPerVideoSafeWindow && nmiToLastWrite.Max() <= modelled,
            $"A vertical blank ended its PPU and OAM writes {nmiToLastWrite.Max()} cycles after the NMI, past the {NesFramePlan.NtscCpuCyclesPerVideoSafeWindow}-cycle window or the frame plan's model of {modelled}.");
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.True(cpu.ResetCount <= 1, $"The program reset {cpu.ResetCount - 1} times after power-on.");
    }

    // The cycles from each NMI to its frame's last PPU register write or the end of its OAM DMA, for every frame that
    // writes them with the display on.
    internal static long[] NmiToLastWrite(NesTestCpu cpu)
    {
        var writes = cpu.PpuWrites.Select(write => (write.Cycle, write.RenderingEnabled))
            .Concat(cpu.OamDmaTransfers.Select(dma => (Cycle: dma.Cycle + NesFramePlan.OamDmaCycles, dma.RenderingEnabled)))
            .ToArray();
        return cpu.NmiObservations.Zip(cpu.NmiObservations.Skip(1))
            .Select(pair => writes.Where(write => write.Cycle >= pair.First.StartCycle && write.Cycle < pair.Second.StartCycle).ToArray())
            .Zip(cpu.NmiObservations)
            .Where(frame => frame.First.Length > 0 && frame.First.All(write => write.RenderingEnabled))
            .Select(frame => frame.First.Max(write => write.Cycle) - frame.Second.StartCycle)
            .ToArray();
    }

    // What the picture of a level with animated cells shows, seen at line 240 of each frame. Each column it shows, the
    // partly visible ones included, shows the world: its still cells the world's tiles, its animated cells a frame of
    // their animation, all in the world's palettes; the cells of one animation in the columns it shows on two frames
    // running, which the animation commit writes for the second frame's camera, all show the same frame. Steps counts
    // the frames on which an animation's shown frame changed, and Entered the animated columns that entered the picture
    // beside a column of the same animation it already showed.
    internal sealed class AnimatedPicture(NesTestCpu cpu, AnimatedLevel animated)
    {
        private Dictionary<(int Column, int Row), int> tiles = [];
        private HashSet<int> pictured = [];
        private HashSet<int> picturedBefore = [];
        private Dictionary<int, int> agreed = [];

        public int ShownX { get; private set; }

        public int Frame { get; private set; }

        public int Steps { get; private set; }

        public int Entered { get; private set; }

        public List<string> Wrong { get; } = [];

        // Whether a world column lies off the screen showing the world, as the lead or the upload wrote it.
        public bool HeldOffTheScreen(int column) => !pictured.Contains(column) && WrongRow(column) < 0;

        // The first row of a world column that does not show the world, or -1.
        public int WrongRow(int column)
        {
            var world = animated.World;
            return Enumerable.Range(0, world.Height)
                .Where(row => world.StreamY + row < NesPackedCameraRuntime.NameTableRows)
                .FirstOrDefault(
                    row => (animated.AnimatedCells.TryGetValue(column, out var rows) && rows.Contains(world.StreamY + row)
                               ? !Frames(column, world.StreamY + row, Tile(column, world.StreamY + row)).Any()
                               : Tile(column, world.StreamY + row) != world.WorldTileIds[(row * world.Width) + column])
                           || NesNameTableRing.AttributeSlot(cpu, column, world.StreamY + row) != NesNameTableRing.WorldSlot(world, column, row),
                    -1);
        }

        public void Observe()
        {
            Frame++;
            ShownX = NesNameTableRing.VisibleCameraX(cpu, ShownX);
            var now = Enumerable.Range(ShownX / 8, Math.Min((ShownX + 255) / 8, animated.World.Width - 1) - (ShownX / 8) + 1).ToHashSet();

            // The previous frame's cells in the columns both frames show agree on each animation's frame.
            var kept = pictured.Where(now.Contains).Where(animated.AnimatedCells.ContainsKey).ToArray();
            var frames = new Dictionary<int, (HashSet<int> Frames, List<int> Columns)>();
            foreach (var column in kept)
            {
                foreach (var row in animated.AnimatedCells[column])
                {
                    var definition = animated.DefinitionOf[animated.Pack.VisualIdAt(column, row)];
                    var shown = Frames(column, row, tiles[(column, row)]);
                    if (!frames.TryGetValue(definition.Id, out var entry))
                    {
                        frames[definition.Id] = entry = (shown.ToHashSet(), []);
                    }

                    entry.Frames.IntersectWith(shown);
                    entry.Columns.Add(column);
                }
            }

            foreach (var (id, (agreedFrames, columns)) in frames)
            {
                if (agreedFrames.Count == 0)
                {
                    Wrong.Add($"frame {Frame - 1}: animated columns {string.Join(", ", columns.Distinct())} show different frames of animation {id}.");
                    continue;
                }

                Steps += agreed.TryGetValue(id, out var previous) && agreedFrames.Count == 1 && agreedFrames.Single() != previous ? 1 : 0;
                if (agreedFrames.Count == 1)
                {
                    agreed[id] = agreedFrames.Single();
                }

                Entered += columns.Distinct().Count(column => !picturedBefore.Contains(column)) is var entering and > 0
                           && columns.Any(picturedBefore.Contains)
                    ? entering
                    : 0;
            }

            picturedBefore = pictured;
            pictured = now;
            tiles = now.Where(animated.AnimatedCells.ContainsKey)
                .SelectMany(column => animated.AnimatedCells[column].Select(row => (column, row)))
                .ToDictionary(cell => cell, cell => Tile(cell.column, cell.row));
            foreach (var column in now)
            {
                if (WrongRow(column) is var row and >= 0)
                {
                    Wrong.Add(
                        $"frame {Frame} (picture x {ShownX}): scene column {column} row {row} shows tile {Tile(column, animated.World.StreamY + row)} " +
                        $"with palette {NesNameTableRing.AttributeSlot(cpu, column, animated.World.StreamY + row)}, not the scene's.");
                }
            }
        }

        private int Tile(int column, int row) => cpu.PpuVram(NesNameTableRing.NameTableAddress(column, row));

        private IEnumerable<int> Frames(int column, int row, int tile)
        {
            var definition = animated.DefinitionOf[animated.Pack.VisualIdAt(column, row)];
            var subcell = animated.Pack.Locate(column, row).SubcellIndex;
            return Enumerable.Range(0, definition.Frames.Count).Where(frame => definition.Frames[frame].TileIds[subcell] == tile);
        }
    }

    // A program that initializes its camera again when the test sets again to 1, in the middle of a frame, as a game's
    // own work leaves it, and turns its world's animation off when the test sets off to 1; WORLD and CAMERA name the
    // world and the camera, and CHANGE what the program does to the world once its camera starts.
    private const string RestartProgram = """
        enum TileKind { None, Coin }

        void Main()
        {
            u16 targetX = 0;
            u8 off = 0;
            u8 again = 0;
            u8 spin = 0;
            Video.Init();
            Scene.Load("WORLD");
            Camera.Init(CAMERA);
            CHANGE
            while (true)
            {
                if (off == 1)
                {
                    BackgroundAnimation.SetEnabled(false);
                    off = 2;
                }

                if (again == 1)
                {
                    spin = 0;
                    while (spin < 200)
                    {
                        spin = spin + 1;
                    }

                    Camera.Init(CAMERA);
                    again = 2;
                }

                Camera.SetPosition((i16)targetX, 0);
                Video.WaitVBlank();
                Camera.Apply();
            }
        }
        """;

    private const string RunnersWorld = "runner's scene, streamed from MMC3 banks";

    private const string WorldKeptWholeInRom = "a scene kept whole in ROM";

    private const string AnimatedWorldOfCoins = "an animated scene, under the packed camera";

    public static TheoryData<string> RestartedWorlds => new([RunnersWorld, WorldKeptWholeInRom, AnimatedWorldOfCoins]);

    // A camera initialized again starts over at (0, 0) as the boot starts it (#1701, #2143): it shows the world there,
    // not the columns the old camera left in the nametables. Over runner's world, whose animation the program holds on
    // a frame other than its first, and over a world of coins, kept whole in ROM on mapper 0 or, animated, streamed by
    // the packed camera, where the program takes a coin and sets a tile on the first screen before the walk, the camera walks to x `far` and settles, or is still walking 8
    // pixels a frame with a column in flight, when the program initializes it again and keeps it at 0. On every frame
    // after that each column the picture shows holds the world's tiles, the taken coin and the set tile as sky, and its
    // palettes, at x 0 and on a walk from there, where runner's question blocks show their first frame, held, as the
    // boot shows them. The display turns off and on only in vertical blanks, and nothing reaches the PPU while it draws.
    [Theory]
    [MemberData(nameof(RestartedWorlds))]
    public void A_camera_initialized_again_shows_the_world_at_its_start(string worldKind)
    {
        var (build, world, far, animations) = worldKind == RunnersWorld ? RunnersRestart() : CoinsRestart(animated: worldKind == AnimatedWorldOfCoins);
        var cpu = new NesTestCpu(build.Rom);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name.Split('.')[^1], variable => variable.Address, StringComparer.Ordinal);
        var frame = 0;

        void SetTarget(int x)
        {
            cpu.SetRam(variables["targetX"], (byte)x);
            cpu.SetRam((ushort)(variables["targetX"] + 1), (byte)(x >> 8));
        }

        int Frame()
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            cpu.RunUntilScanline(240);
            frame++;
            return NesNameTableRing.VisibleCameraX(cpu, NesNameTableRing.CameraX(cpu, build.Report));
        }

        void Walk(int from, int to, int pixelsPerFrame, bool check)
        {
            for (var x = from; x != to;)
            {
                x += Math.Clamp(to - x, -pixelsPerFrame, pixelsPerFrame);
                SetTarget(x);
                var shownX = Frame();
                if (check)
                {
                    NesNameTableRing.AssertShowsTheWorld(cpu, world, shownX, $"Frame {frame}");
                }
            }
        }

        void Restart(string context)
        {
            SetTarget(0);
            cpu.SetRam(variables["again"], 1);
            for (var i = 0; i < 10 && cpu.Ram(variables["again"]) != 2; i++)
            {
                Frame();
            }

            Assert.True(cpu.Ram(variables["again"]) == 2, $"{context}: the program no longer initializes its camera again.");
            for (var i = 0; i < 30; i++)
            {
                var shownX = Frame();
                Assert.True(cpu.RenderingEnabled && shownX == 0, $"{context}, frame {frame}: the picture is {(cpu.RenderingEnabled ? $"at x {shownX}" : "off")}, not at x 0.");
                NesNameTableRing.AssertShowsTheWorld(cpu, world, shownX, $"{context}, frame {frame}");
            }
        }

        for (var i = 0; i < 60 && !cpu.RenderingEnabled; i++)
        {
            Frame();
        }

        for (var i = 0; i < 10; i++)
        {
            Frame();
        }

        NesNameTableRing.AssertShowsTheWorld(cpu, world, 0, "before the walk");
        Walk(0, far, 8, check: false);
        for (var i = 0; i < 30; i++)
        {
            Frame();
        }

        cpu.SetRam(variables["off"], 1);
        Frame();
        Assert.True(
            animations.Length == 0 || animations.Any(id => cpu.Ram(build.Report.AnimationFrame(id)) != 0),
            "runner's animation is held on its first frame, so the test no longer shows the restart rewinding it.");
        Restart($"after the camera settled at x {far}");
        Walk(0, 480, 2, check: true);
        Walk(480, far * 2 / 3, 8, check: false);
        Restart("from a walk at 8 pixels a frame");
        Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
        Assert.All(
            cpu.PpuWrites.Where(write => write.Register == 0x2001 && (write.Value & 0x18) != 0 && !write.RenderingEnabled),
            write => Assert.Equal("vblank", cpu.PpuTiming(write.Cycle, true).Phase));
        Assert.True(cpu.ResetCount <= 1, $"The program reset {cpu.ResetCount - 1} times after power-on.");
    }

    // runner's stage1 under RestartProgram, whose question blocks the walk from x 0 to 480 shows.
    private static (NesRomBuildResult Build, NesTiledWorld World, int Far, int[] Animations) RunnersRestart()
    {
        var level = CompileAnimatedWorld(RestartProgram.Replace("WORLD", "assets/maps/stage1.tmx", StringComparison.Ordinal).Replace("CAMERA", "312, 0, 40", StringComparison.Ordinal).Replace("CHANGE", "", StringComparison.Ordinal));
        Assert.True(level.AnimatedCells.Keys.Min() < (480 + 255) / 8, "runner's question blocks no longer lie on the walk from x 0 to 480; the test does not show them held.");
        return (level.Build, level.World, 1200, [.. level.DefinitionOf.Values.Select(definition => definition.Id).Distinct()]);
    }

    // A world of 61 by 15 tiles of 16x16, 122 by 30 cells, under RestartProgram, whose camera's right end is x 720: sky
    // and ground in diagonal stripes, so neighbouring columns differ, with a coin at tile (2, 3), which the program
    // takes, and ground at tile (4, 6), which it sets to sky. It fits mapper 0 whole, unless its ground is animated,
    // which puts it under the packed camera.
    private static (NesRomBuildResult Build, NesTiledWorld World, int Far, int[] Animations) CoinsRestart(bool animated)
    {
        object Property(string name, string value) => new { name, type = "string", value };
        const int tiles = 61;
        const int columns = tiles * 2;
        var directory = CollectiblePrograms.Worlds(
            "collectibles", 16, tiles, 15,
            (CollectiblePrograms.MapFileName, Enumerable.Range(0, tiles * 15).Select(tile => (Column: tile % tiles, Row: tile / tiles) switch
            {
                (2, 3) => 3,
                (4, 6) => 2,
                var (column, row) => (column + row) % 3 == 1 ? 2 : 1,
            }).ToArray(),
            animated
                ?
                [
                    new { id = 0, properties = new[] { Property("name", "sky") } },
                    new { id = 1, properties = new[] { Property("retrosharpCollision", "Solid") }, animation = new[] { new { tileid = 1, duration = 250 }, new { tileid = 0, duration = 250 } } },
                    new { id = 2, properties = new[] { Property("kind", "Coin"), Property("collected", "sky") } },
                ]
                : null));
        var source = RestartProgram
            .Replace("WORLD", CollectiblePrograms.MapFileName, StringComparison.Ordinal)
            .Replace("CAMERA", $"{columns}, 0, 30", StringComparison.Ordinal)
            .Replace("CHANGE", """
                i16 taken = Scene.Collect(32, 48, 16, 16, TileKind.Coin);
                Video.WaitVBlank();
                bool cleared = Scene.SetTile(64, 96, "sky");
                """, StringComparison.Ordinal);
        var authored = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
                source, directory, sdkLibraryRegistry: null,
                sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null)
            .VideoProgram.LibraryMap()!.LoweredWorld;

        // The world as the program left it: the coin's and the ground's cells show the sky of tile (0, 0).
        int[] ids = [.. authored.WorldTileIds];
        foreach (var (column, row) in new[] { (4, 6), (8, 12) })
        {
            for (var cell = 0; cell < 4; cell++)
            {
                ids[((row + (cell / 2)) * authored.Width) + column + (cell % 2)] = ids[((cell / 2) * authored.Width) + (cell % 2)];
            }
        }

        Assert.True(!ids.SequenceEqual(authored.WorldTileIds), "The coin and the ground no longer look unlike sky.");
        var world = authored with { WorldTileIds = ids };
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
        Assert.True(
            build.Report.FixedSymbols.ContainsKey(NesPackedCameraRuntimeEmitter.WorldPackPrepareEdgeLabel) == animated,
            animated ? "The animated scene no longer streams through the packed camera." : "The scene is no longer kept whole in ROM: the program streams it through the packed camera.");
        return (build, world, (columns - NesNameTableRing.ScreenColumns) * 8, []);
    }

    private const string AfterTheFrameWait = "after the frame wait";

    public static TheoryData<string> Orders => new(["before the frame wait", AfterTheFrameWait]);

    // runner's world under AnimatedProgram, compiled once for the tests that animate it, and under the program that
    // moves its camera after its frame wait instead.
    private static readonly Lazy<AnimatedLevel> AnimatedWorld = new(() => CompileAnimatedWorld(AnimatedProgram));

    private static readonly Lazy<AnimatedLevel> AnimatedWorldMovedAfterTheWait = new(() =>
    {
        var source = AnimatedProgram
            .Replace("Camera.SetPosition((i16)targetX, 0);", string.Empty, StringComparison.Ordinal)
            .Replace("Video.WaitVBlank();", "Video.WaitVBlank();\n        Camera.SetPosition((i16)targetX, 0);", StringComparison.Ordinal);
        Assert.True(source.IndexOf("Camera.SetPosition", StringComparison.Ordinal) > source.IndexOf("Video.WaitVBlank", StringComparison.Ordinal), "The program no longer moves its camera after the frame wait.");
        return CompileAnimatedWorld(source);
    });

    // runner's world under a program: the world as runner itself packs it, the animation of each animated visual id,
    // and the rows of the animated cells of each world column.
    private static AnimatedLevel CompileAnimatedWorld(string program)
    {
        var game = PerceptionGame.Get("runner");
        var (source, libraries, directories) = game.ComposedProject();
        var packed = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
                source, game.Directory, SdkLibraryRegistry.FromDirectories(directories), libraries, null)
            .VideoProgram.LibraryMap()
            ?? throw new InvalidOperationException("runner's scene no longer packs, so its camera no longer streams packed columns.");
        Assert.True(packed.Animations is { IsEmpty: false, UsesChrBanks: false }, "runner's scene no longer animates by rewriting tiles; the test has no animated run to bring in.");
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(program, game.Directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);
        Assert.True(
            build.Report.CodeSymbols.ContainsKey("nes_packed_lead_fill") && build.Report.CodeSymbols.ContainsKey(Portable2DNesCamera.PublishVisibleCameraXRefreshingLabel),
            "The program's packed camera no longer keeps a lead whose animated runs the animation commit refreshes; the tests do not exercise it.");
        var animated = AnimatedLevel.Of(build, packed);
        Assert.True(animated.AnimatedCells.Count > 0, "runner's scene has no animated cell on the screen's rows.");
        return animated;
    }

    // A level whose animation rewrites tiles, as a program compiled with it streams it: its pack, the animation of each
    // animated visual id, the rows of the animated cells of each world column on the screen's rows, and the world's
    // tiles and palettes.
    internal sealed record AnimatedLevel(
        NesRomBuildResult Build,
        WorldPack Pack,
        IReadOnlyDictionary<int, NesTiledAnimationDefinition> DefinitionOf,
        IReadOnlyDictionary<int, int[]> AnimatedCells,
        NesTiledWorld World)
    {
        public static AnimatedLevel Of(NesRomBuildResult build, NesTiledWorldPack packed)
        {
            var pack = NesWorldPackRuntimePlan.Create(packed.SerializedBytes, packed.Animations).Pack;
            var definitionOf = packed.Animations.Definitions
                .SelectMany(definition => definition.VisualIds.Select(visualId => (visualId, definition)))
                .ToDictionary(item => item.visualId, item => item.definition);
            var animatedCells = Enumerable.Range(0, pack.Descriptor.HardwareWidth)
                .SelectMany(x => Enumerable.Range(0, NesPackedCameraRuntime.NameTableRows).Select(y => (X: x, Y: y)))
                .Where(cell => definitionOf.ContainsKey(pack.VisualIdAt(cell.X, cell.Y)))
                .GroupBy(cell => cell.X)
                .ToDictionary(column => column.Key, column => column.Select(cell => cell.Y).ToArray());
            return new(build, pack, definitionOf, animatedCells, packed.LoweredWorld);
        }
    }

    // A program that moves its camera to targetX and changes cells of row `changeRow` of cells, on the test CPU,
    // observed at line 240 of each frame: the cells it changes show `changed`'s tiles instead of the world's.
    private sealed class LeadMachine
    {
        private readonly Dictionary<string, NesRuntimeUserVariable> variables;
        private readonly NesTiledWorld world;
        private readonly int changeRow;
        private readonly Func<int, int, int> changed;
        private readonly NesRomBuildResult build;

        // The tests of the class that run the same program in the same world share its compilation.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Source, string Directory), Lazy<(NesRomBuildResult Build, NesTiledWorld World)>> Compiled = new();

        private LeadMachine(string source, string directory, int changeRow, Func<NesTiledWorld, Func<int, int, int>> changedTiles)
        {
            (var build, world) = Compiled.GetOrAdd((source, directory), key => new(() => (
                ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(key.Source, key.Directory, sdkLibraryImports: [Portable2DTestLibrary.Import]),
                ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
                        key.Source, key.Directory, sdkLibraryRegistry: null,
                        sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null)
                    .VideoProgram.LibraryMap()!.LoweredWorld))).Value;
            Assert.True(
                build.Report.CodeSymbols.ContainsKey("nes_packed_lead_fill") && build.Report.CodeSymbols.ContainsKey("nes_collect_window_filter"),
                "The program's packed camera no longer keeps a lead whose queue follows the window; the test does not exercise it.");
            Assert.True(world.StreamY == 0, "The scene no longer streams from row 0.");
            this.changeRow = changeRow;
            changed = changedTiles(world);
            this.build = build;
            variables = build.Report.UserVariables.ToDictionary(variable => variable.Name.Split('.')[^1], StringComparer.Ordinal);
            Cpu = new NesTestCpu(build.Rom.ToArray());
            Frames(60);
        }

        // runner-lift's level with coins on cell row 3, at `coinCells` too; a collected coin turns into the sky of
        // cell (150, 0).
        public static LeadMachine RunnerLift(string source, params int[] coinCells) =>
            new(source, CollectibleTests.RunnerLiftCoinDirectory(coinCells), 6, world => (column, row) => world.WorldTileIds[(row & 1) * world.Width + 300 + (column & 1)]);

        // A world of 160 by 15 cells of sky over ground, its ground animated through CHR pages so the packed camera
        // streams it, drawn with one palette, and a coin at its last cell of row 0, which Scene.SetTile draws on row 2.
        // Its 20 chunk columns take the fast lookup the one-call prepare reads with.
        public static LeadMachine SkyOverGround(string source)
        {
            object Property(string name, string value) => new { name, type = "string", value };
            const int width = 160;
            const int height = 15;
            var directory = CollectiblePrograms.Worlds(
                "collectibles", 16, width, height,
                (SetTilePrograms.MapFileName, Enumerable.Range(0, width * height).Select(cell => (Column: cell % width, Row: cell / width) switch
                {
                    { Row: height - 1 } => 2,
                    { Row: 0, Column: width - 1 } => 3,
                    _ => 1,
                }).ToArray(),
                [
                    new { id = 0, properties = new[] { Property("name", "sky") } },
                    new { id = 1, properties = new[] { Property("retrosharpCollision", "Solid"), Property("name", "ground") }, animation = new[] { new { tileid = 1, duration = 250 }, new { tileid = 0, duration = 250 } } },
                    new { id = 2, properties = new[] { Property("name", "coin") } },
                ]));
            return new(source, directory, 4, world => (column, row) => world.WorldTileIds[(row & 1) * world.Width + 2 * (width - 1) + (column & 1)]);
        }

        public NesTestCpu Cpu { get; }

        public int Frame { get; private set; }

        // The camera x the picture shows, followed from frame to frame through the PPU scroll.
        public int ShownX { get; private set; }

        public int WorldWidth => world.Width;

        // The nametable tile writes of the last frame, in the order the PPU took them.
        public IReadOnlyList<ushort> LastFrameTileWrites { get; private set; } = [];

        public int Value(string variable) =>
            Enumerable.Range(0, variables[variable].Size).Sum(i => Cpu.Ram((ushort)(variables[variable].Address + i)) << (8 * i));

        public void Set(string variable, int value)
        {
            for (var i = 0; i < variables[variable].Size; i++)
            {
                Cpu.SetRam((ushort)(variables[variable].Address + i), (byte)(value >> (8 * i)));
            }
        }

        // Runs on until the program, which counts its frame waits in waits, is back from its frame wait, before it
        // next moves its camera.
        public void RunToTheProgramsNextStep() => Cpu.RunUntilRamEquals(variables["waits"].Address, (byte)(Value("waits") + 1));

        // The second column of the lead's pair when the last vertical blank committed only the first: slot 1 still
        // holds it, ready, and slot 0 no longer does.
        // The first byte of a staged column slot's metadata.
        private ushort Slot(int slot) => build.RamAddress($"packed camera.Slot{slot}");

        public int? PendingSecondColumn
        {
            get
            {
                bool Resident(int slot) => Cpu.Ram((ushort)(Slot(slot) + NesPackedCameraRuntime.StateOffset)) == NesPackedCameraRuntime.Resident;
                var slot1 = Slot(1);
                return Resident(1) && !Resident(0)
                    ? Cpu.Ram((ushort)(slot1 + NesPackedCameraRuntime.WorldEdgeLowOffset)) | Cpu.Ram((ushort)(slot1 + NesPackedCameraRuntime.WorldEdgeHighOffset)) << 8
                    : null;
            }
        }

        public void Frames(int frames, Action? check = null)
        {
            for (var i = 0; i < frames; i++)
            {
                var writesBefore = Cpu.PpuWrites.Count;
                Cpu.RunFrames(Cpu.PhysicalFrames + 1);
                Cpu.RunUntilScanline(240);
                Frame++;
                ShownX = NesNameTableRing.VisibleCameraX(Cpu, ShownX);
                LastFrameTileWrites = Cpu.PpuWrites.Skip(writesBefore)
                    .Where(write => write.Register == 0x2007 && write.VramAddress is >= 0x2000 and < 0x2800 && (write.VramAddress & 0x3FF) < 0x3C0)
                    .Select(write => write.VramAddress!.Value)
                    .ToArray();
                check?.Invoke();
            }
        }

        // Moves the camera's target to x at `pixelsPerFrame`, then waits for the picture to get there.
        public void MoveTo(int x, int pixelsPerFrame, Action? check = null)
        {
            var target = Value("targetX");
            while (target != x)
            {
                target += Math.Clamp(x - target, -pixelsPerFrame, pixelsPerFrame);
                Set("targetX", target);
                Frames(1, check);
            }

            for (var frames = 0; frames < 30 && ShownX != x; frames++)
            {
                Frames(1, check);
            }

            Assert.True(ShownX == x, $"The picture stopped at x {ShownX}, short of {x}.");
        }

        // Whether the picture shows a world column, partly or whole.
        public bool Shows(int column) => column >= ShownX / 8 && column <= (ShownX + 255) / 8;

        // Whether the nametables hold a world column's tiles and palettes where the ring keeps it.
        public bool ShowsTheWorld(int column) => NesNameTableRing.Difference(Cpu, world, column) is null;

        // Each column of the cells lies in the lead, written in the nametables with the world's tiles and off the screen.
        public void AssertTheLeadHolds(params int[] cells)
        {
            foreach (var column in cells.SelectMany(cell => new[] { 2 * cell, 2 * cell + 1 }))
            {
                Assert.True(
                    ShowsTheWorld(column) && !Shows(column),
                    $"World column {column} no longer lies in the lead, written in the nametables with the scene's tiles and off the screen.");
            }
        }

        // Whether a column's rows of the changed cell row show the change.
        public bool ShowsChanged(int column) =>
            Enumerable.Range(changeRow, 2).All(row => Shown(column, row) == changed(column, row));

        // Each column the picture shows holds the world's tiles and palettes.
        public void AssertShowsTheWorld() => NesNameTableRing.AssertShowsTheWorld(Cpu, world, ShownX, $"Frame {Frame}");

        public void AssertVideoSafe()
        {
            Assert.DoesNotContain(Cpu.PpuWrites, Cpu.IsUnsafe);
            Assert.True(Cpu.ResetCount <= 1, $"The program reset {Cpu.ResetCount - 1} times after power-on.");
        }

        private int Shown(int column, int row) => Cpu.PpuVram(NesNameTableRing.NameTableAddress(column, row));
    }
}
