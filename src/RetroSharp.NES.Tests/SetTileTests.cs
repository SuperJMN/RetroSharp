namespace RetroSharp.NES.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Scene.SetTile on the NES (#1502): samples/tile-switches as <see cref="TileSwitchesSampleScenario"/> plays it, over
/// the plain camera and the packed camera (#1504); the values every target leaves
/// (<see cref="SetTilePrograms"/>), over one world and over two it activates in turn; the redraw queue; the capacity
/// report; and what it refuses.
/// </summary>
[LongRunning]
public sealed class SetTileTests
{
    public static TheoryData<string> Cases => SetTilePrograms.Names;

    [Fact]
    public void A_switch_opens_the_gate_which_stays_open_while_the_camera_scrolls_and_closes_with_the_level()
    {
        var directory = TestRepository.Directory(TileSwitchesSampleScenario.SampleDirectory);
        var build = Compile(File.ReadAllText(Path.Combine(directory, TileSwitchesSampleScenario.SourcePath)), directory);
        TileSwitchesSampleScenario.Run(new Machine(build));
    }

    // Wider than the two name tables, the world streams column by column through the plain camera.
    [Fact]
    public void The_gate_stays_open_while_the_camera_streams_a_wide_world()
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(TileSwitchesSampleScenario.SampleDirectory)))!;
        var (source, directory, lastX) = TileSwitchesSampleScenario.Variant(repository, width: 48, reactivates: false, animatedGround: false);
        TileSwitchesSampleScenario.Run(new Machine(Compile(source, directory)), lastX, reactivates: false);
    }

    // Without Scene.Activate, boot initialization must mark the edge lists free (0xFF); if left zeroed in RAM,
    // a change to column 0 before the first scroll would match the phantom column-0 edge list instead of redrawing.
    [Fact]
    public void A_tile_changed_in_column_zero_at_boot_redraws_on_a_streaming_camera()
    {
        const string source = """
            enum TileKind { None, Coin, Spring }

            SceneAsset Level = Scene.Load("settile.tmj");

            void Main()
            {
                Video.Init();
                Camera.Init(80, 0, 4);
                Camera.SetPosition(0, 0);
                bool changed = Scene.SetTile(0, 16, "wall");
                while (true)
                {
                    Video.WaitVBlank();
                    Camera.Apply();
                }
            }
            """;
        var build = Compile(source, SetTilePrograms.ValueWorldDirectory);
        Assert.True(
            build.Report.CodeSymbols.ContainsKey("nes_collect_find_list"),
            "The build no longer streams columns with edge lists; the test no longer exercises boot initialization of FreeEdgeList.");
        Assert.False(
            build.Report.CodeSymbols.ContainsKey("nes_collect_patch_slots"),
            "The build switched to a packed camera; the test no longer exercises the plain streaming camera's boot edge lists.");
        var machine = new Machine(build);
        for (var frame = 0; frame < 6; frame++)
        {
            machine.Frame($"boot frame {frame}");
        }

        Assert.Equal(1, machine.Byte("changed"));
        // Cell (0, 2) starts as sky (like untouched (1, 2)); column 40 of row 2 holds the authored "wall" tile in the second name table.
        var sky = machine.ShownTile(1, 2);
        var wall = machine.ShownTile(40, 2);
        Assert.NotEqual(sky, wall);
        Assert.Equal(wall, machine.ShownTile(0, 2));
    }

    // A program that sets tiles pays a count test on each box query while no change is kept, and a test of the rows
    // the changes cover while some are, none on the box's rows (#3933). The baseline is the same query in a program
    // without Scene.SetTile; the bounds hold the count test, about 10 cycles, and with it the rows test, under 100 more.
    [Fact]
    public void A_box_query_costs_a_count_test_while_no_change_is_kept_and_a_rows_test_while_none_is_on_its_rows()
    {
        var with = NesCodegenRun.Run(Compile(SetTilePrograms.CostProgram, SetTilePrograms.ValueWorldDirectory));
        var without = NesCodegenRun.Run(Compile(SetTilePrograms.CostBaseline, SetTilePrograms.ValueWorldDirectory));
        with.AssertValues("far=1 near=1");
        var baseline = without.SpanCycles(1);
        with.AssertSpanWithin(baseline + 20, "a 16x16 Scene.AabbTiles with no change kept", from: 1);
        with.AssertSpanWithin(baseline + 120, "a 16x16 Scene.AabbTiles with a change kept off its rows", from: 3);
    }

    [Fact]
    public void Two_worlds_without_queries_build_and_change_tiles()
    {
        var build = Compile(SetTilePrograms.TwoWorldsWithoutQueriesProgram, SetTilePrograms.TwoWorldDirectory);
        Assert.False(build.Report.CodeSymbols.ContainsKey("nes_settile_box"), "A program that asks no query keeps the routines that read changed cells.");
        NesCodegenRun.Run(build, maxInstructions: 50_000_000).AssertValues(SetTilePrograms.TwoWorldsWithoutQueriesValues);
    }

    // A managed game that changes a tile, or collects, after Scene.Activate in the same Update stops the build: the
    // pending activation would undo the change, or keep it for the wrong world.
    [Theory]
    [InlineData("Scene.SetTile(16, 0, \"wall\");", "Scene.SetTile")]
    [InlineData("bool set = Scene.SetTile(16, 0, \"wall\");", "Scene.SetTile")]
    [InlineData("coins += (u8)Scene.Collect(0, 0, 8, 8, TileKind.Coin);", "Scene.Collect")]
    public void A_change_after_world_activate_in_the_same_update_is_refused(string change, string call)
    {
        var error = Assert.ThrowsAny<Exception>(() => Compile(SetTilePrograms.ActivateThenChangeGame(change), SetTilePrograms.ValueWorldDirectory));
        Assert.Contains(SetTilePrograms.ActivateThenChangeMessage(call), error.Message, StringComparison.Ordinal);
    }

    // The plain camera builds a column in RAM before the vertical blank and writes its changed cells into it there,
    // from the change list (#4717), as the packed camera does, so a column refuses no change for the changed cells it
    // already holds: nine of one authored column, every row the screen shows of it.
    [Fact]
    public void A_column_the_plain_camera_streams_takes_every_changed_cell_it_holds()
    {
        var build = Compile(SetTilePrograms.CrowdedEdgesLevelGame, SetTilePrograms.CrowdedEdgesNarrowWorldsDirectory);
        Assert.False(build.Report.CodeSymbols.ContainsKey("nes_collect_patch_slots"),
            "The scene streams through the packed camera; the test does not exercise the plain one.");
        SetTilePrograms.AssertCrowdedEdges(new Machine(build));
    }

    // Without a camera the name tables hold the scene's first 30 rows and nothing shows the others, so a coin collected
    // and a cell changed in rows 30 and 31, the first they do not hold, change the scene and write no tile (#1691): a
    // write of their name-table row, taken for one the tables hold, would land on the tables' attributes.
    [Fact]
    public void A_cell_below_the_rows_the_name_tables_hold_changes_without_a_write_to_them()
    {
        const string game = """
            import RetroSharp.Portable2D;

            enum TileKind { None, Coin }

            SceneAsset Level = Scene.Load("collectibles.tmj");

            struct DeepGame : IGame
            {
                u8 frames;
                u8 coins;
                bool set;
                i16 kind;

                void Start() { }

                void Draw() { }

                void Update()
                {
                    if (frames == 10)
                    {
                        coins = (u8)Scene.Collect(0, 240, 16, 16, TileKind.Coin);
                        set = Scene.SetTile(16, 240, "sky");
                        kind = Scene.TileKindAt(0, 240);
                    }

                    if (frames < 200)
                    {
                        frames += 1;
                    }
                }
            }

            void Main()
            {
                DeepGame game;
                Game.Run(ref game);
            }
            """;

        // 2x20 tiles of 16x16, 40 rows of 8x8: sky, with a Coin and ground in authored row 15, rows 30 and 31.
        var directory = CollectiblePrograms.Worlds(
            "collectibles", 16, 2, 20,
            (CollectiblePrograms.MapFileName, Enumerable.Range(0, 2 * 20).Select(cell => cell == 2 * 15 ? 3 : cell == 2 * 15 + 1 ? 2 : 1).ToArray(), null));
        var machine = new Machine(Compile(game, directory));
        int[] VideoMemory() => Enumerable.Range(0x2000, 0x1F20).Select(machine.PpuVram).ToArray();
        void RunTo(int frames)
        {
            for (var i = 0; i < 120 && machine.Byte("game.frames") < frames; i++)
            {
                machine.Frame($"frame {i + 1} towards the game's frame {frames}");
            }
        }

        RunTo(5);
        var before = VideoMemory();
        RunTo(20);
        Assert.Equal((1, 1, 0), (machine.Byte("game.coins"), machine.Byte("game.set"), machine.Word("game.kind")));
        Assert.Equal(before, VideoMemory());
    }

    [Fact]
    public void A_world_no_camera_streams_takes_a_change_in_every_cell_of_a_column() =>
        SetTilePrograms.AssertUnstreamedColumn(new Machine(Compile(SetTilePrograms.UnstreamedColumnGame, SetTilePrograms.QueueWorldDirectory)));

    [Fact]
    public void Camera_queries_read_the_changed_cells_under_a_scrolled_camera() =>
        SetTilePrograms.AssertScrolledCamera(new Machine(Compile(SetTilePrograms.ScrolledCameraGame, SetTilePrograms.ColumnWorldDirectory)));

    [Fact]
    public void A_kind_read_over_a_world_without_kinds_answers_none() =>
        NesCodegenRun.Run(Compile(SetTilePrograms.NoKindsProgram, SetTilePrograms.QueueWorldDirectory)).AssertValues(SetTilePrograms.NoKindsValues);

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_program_that_sets_tiles_leaves_its_values(string name) =>
        SetTilePrograms.Assert(SetTilePrograms.Named(name), (source, directory) => NesCodegenRun.Run(Compile(source, directory)));

    [Fact]
    public void Each_activation_starts_its_world_with_no_tile_changed() =>
        NesCodegenRun.Run(Compile(SetTilePrograms.TwoWorldsProgram, SetTilePrograms.TwoWorldDirectory), maxInstructions: 50_000_000)
            .AssertValues(SetTilePrograms.TwoWorldValues);

    [Fact]
    public void An_activation_keeps_the_remembered_cells_as_the_game_left_them() =>
        NesCodegenRun.Run(Compile(SetTilePrograms.RememberedProgram, SetTilePrograms.RememberedWorldDirectory), maxInstructions: 80_000_000)
            .AssertValues(SetTilePrograms.RememberedValues);

    [Fact]
    public void An_activation_keeps_the_remembered_collectibles_taken() =>
        NesCodegenRun.Run(Compile(SetTilePrograms.RememberedCollectibleProgram, SetTilePrograms.RememberedCollectibleDirectory), maxInstructions: 80_000_000)
            .AssertValues(SetTilePrograms.RememberedCollectibleValues);

    [Fact]
    public void An_activation_keeps_the_remembered_collectibles_taken_across_scenes_of_different_tile_sizes() =>
        NesCodegenRun.Run(Compile(SetTilePrograms.RememberedMixedCellSizesProgram, SetTilePrograms.RememberedMixedCellSizesDirectory), maxInstructions: 80_000_000)
            .AssertValues(SetTilePrograms.RememberedMixedCellSizesValues);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_remembered_cell_shows_as_the_game_left_it_when_its_world_comes_back(bool follows)
    {
        var build = Compile(SetTilePrograms.RememberedGame(follows), SetTilePrograms.RememberedWorldDirectory);
        SetTilePrograms.AssertOneActivationACall(build.Report.Functions);
        SetTilePrograms.AssertRemembered(new Machine(build));
    }

    // A 16x16 tile is four name-table writes; the queue holds four a vertical blank.
    [Fact]
    public void Changes_past_what_one_vertical_blank_redraws_are_refused_until_the_queue_drains() =>
        SetTilePrograms.AssertQueue(new Machine(Compile(SetTilePrograms.QueueGame, SetTilePrograms.QueueWorldDirectory)), changesPerFrame: 1);

    // Every place of the change list, against an independent model (#184).
    [Fact]
    public void A_change_list_keeps_replaces_refuses_and_redraws_as_its_model() =>
        SetTilePrograms.AssertList(new Machine(Compile(SetTilePrograms.ListProgram, SetTilePrograms.QueueWorldDirectory)));

    [Fact]
    public void A_coin_set_tile_draws_shows_and_once_collected_shows_its_collected_tile() =>
        SetTilePrograms.AssertDrop(new Machine(Compile(SetTilePrograms.DropGame, SetTilePrograms.DropWorldDirectory)));

    // RetroSharp.Kinematics asks Camera queries, which read the changed cells too.
    [Fact]
    public void Camera_queries_read_the_changed_cells() =>
        SetTilePrograms.AssertCamera(new Machine(Compile(SetTilePrograms.CameraGame, SetTilePrograms.QueueWorldDirectory)));

    [Fact]
    public void The_capacity_report_shows_the_tiles_world_set_tile_names_and_what_its_changes_cost()
    {
        var directory = TestRepository.Directory(TileSwitchesSampleScenario.SampleDirectory);
        var compiled = Compile(File.ReadAllText(Path.Combine(directory, TileSwitchesSampleScenario.SourcePath)), directory);
        var report = NesCapacityReportProjection.Create(compiled);
        var changes = Assert.Single(report.Resources, resource => resource.Name == "tile-changes");
        Assert.Equal((2L, 32L, "tiles"), (changes.Used, changes.Capacity, changes.Unit));
        Assert.Matches(@"^Name fewer different tiles .* names at most 32\.$", changes.Remedy);
        Assert.Contains(report.Notes, note => note.StartsWith("tile-changes counts the tiles Scene.SetTile names, of at most 32.", StringComparison.Ordinal) && note.Contains($"keeps at most 25 changes, 76 bytes of RAM with their count, from ${compiled.RamBlock("tile_changes").Address:X4} among 80 bytes with its scratch, beside", StringComparison.Ordinal));

        var coins = TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory);
        var plain = NesCapacityReportProjection.Create(Compile(File.ReadAllText(Path.Combine(coins, CollectiblesSampleScenario.SourcePath)), coins));
        Assert.DoesNotContain(plain.Resources, resource => resource.Name == "tile-changes");
    }

    // Background animation streams a NES world through the packed camera (#1504), which writes the changed cells into
    // the columns it prepares; the ground's animation switches CHR banks.
    [Fact]
    public void The_gate_stays_open_while_the_packed_camera_streams_a_wide_world()
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(TileSwitchesSampleScenario.SampleDirectory)))!;
        var (source, directory, lastX) = TileSwitchesSampleScenario.Variant(repository, width: 64, reactivates: false, animatedGround: true);
        var build = Compile(source, directory);
        Assert.True(build.Report.CodeSymbols.ContainsKey("nes_collect_patch_slots"),
            "The scene no longer streams through the packed camera; the test does not exercise it.");
        TileSwitchesSampleScenario.Run(new Machine(build), lastX, reactivates: false);
    }

    // An animation that switches CHR banks leaves the name tables alone, so an activated world with one changes tiles
    // as one without (#1504).
    [Fact]
    public void The_gate_opens_in_an_activated_world_whose_animation_switches_chr_banks()
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(TileSwitchesSampleScenario.SampleDirectory)))!;
        var (source, directory, lastX) = TileSwitchesSampleScenario.Variant(repository, width: 32, reactivates: true, animatedGround: true);
        var plan = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source, directory, sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null).VideoProgram.RuntimeBackground.ActivatedMaps!;
        Assert.True(plan.Worlds.All(world => world.PackedWorld.Animations.UsesChrBanks),
            "The ground's animation no longer switches CHR banks; the test does not exercise it.");
        TileSwitchesSampleScenario.Run(new Machine(Compile(source, directory)), lastX, reactivates: true);
    }

    // The sky the gate opens into is animated through CHR banks: the opened gate shows the tiles every sky cell shows,
    // the animation's, not a still picture of its first frame (#3332).
    [Fact]
    public void The_gate_opens_into_a_sky_animated_through_chr_banks()
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(TileSwitchesSampleScenario.SampleDirectory)))!;
        var (source, directory, lastX) = TileSwitchesSampleScenario.Variant(repository, width: 32, reactivates: false, animatedGround: false, animatedSky: true);
        var build = Compile(source, directory);
        var plan = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source, directory, sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null).VideoProgram;
        Assert.True(plan.RuntimeBackground.PackedMap!.Animations.UsesChrBanks, "The sky's animation no longer switches CHR banks; the test does not exercise it.");
        TileSwitchesSampleScenario.Run(new Machine(build), lastX, reactivates: false);
    }

    // A world of 140 tiles of 16x16, 280 columns of 8x8 cells, its ground animated through CHR banks for the packed
    // camera or still for the plain one (#1504): once the runner reaches x 2000 the game draws a coin at authored
    // column 129, columns 258 and 259 of 8x8 cells, which shows at once, stays while the camera scrolls far enough
    // away for its column to leave the name tables, and streams back in changed.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_tile_changed_past_column_255_stays_changed_while_the_camera_scrolls_away_and_back(bool packed)
    {
        object Property(string name, string value) => new { name, type = "string", value };
        var directory = CollectiblePrograms.Worlds(
            "collectibles", 16, 140, 9,
            (SetTilePrograms.MapFileName, Enumerable.Range(0, 140 * 9).Select(cell => (Column: cell % 140, Row: cell / 140) switch
            {
                { Row: 8 } => 2,
                { Row: 0, Column: 139 } => 3,
                _ => 1,
            }).ToArray(),
            [
                new { id = 0, properties = new[] { Property("name", "sky") } },
                packed
                    ? new { id = 1, properties = new[] { Property("retrosharpCollision", "Solid") }, animation = new[] { new { tileid = 1, duration = 250 }, new { tileid = 0, duration = 250 } } }
                    : (object)new { id = 1, properties = new[] { Property("retrosharpCollision", "Solid") } },
                new { id = 2, properties = new[] { Property("name", "coin") } },
            ]));
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Level = Scene.Load("settile.tmj");

            struct Runner : ICameraTarget
            {
                i16 x;
                i16 y;

                pure i16 X() => x;
                pure i16 Y() => y;
            }

            struct ChangeGame : IGame
            {
                Runner runner;
                u8 set;

                void Start()
                {
                    runner.x = 1900;
                    runner.y = 48;
                    Camera.Follow(runner);
                }

                void Update()
                {
                    if (Input.IsDown(Button.Right) && runner.x < 2150)
                    {
                        runner.x += 2;
                    }

                    if (Input.IsDown(Button.Left) && runner.x > 1300)
                    {
                        runner.x -= 2;
                    }

                    if (set == 0 && runner.x >= 2000 && Scene.SetTile(2064, 48, "coin"))
                    {
                        set = 1;
                    }
                }

                void Draw()
                {
                }
            }

            void Main()
            {
                ChangeGame game;
                Game.Run(ref game);
            }
            """;
        var build = Compile(source, directory);
        Assert.True(build.Report.CodeSymbols.ContainsKey("nes_collect_patch_slots") == packed,
            packed ? "The animated scene no longer streams through the packed camera." : "The still scene no longer streams through the plain camera.");
        var machine = new Machine(build);
        var frame = 0;
        int[] Cell(int column) =>
            [machine.ShownTile(column * 2, 6), machine.ShownTile(column * 2 + 1, 6), machine.ShownTile(column * 2, 7), machine.ShownTile(column * 2 + 1, 7)];
        void Walk(string button, Func<int, bool> until)
        {
            machine.Held.Add(button);
            for (var i = 0; i < 900 && !until(machine.Word("game.runner.x")); i++)
            {
                machine.Frame($"frame {++frame} (walking {button})");
            }

            machine.Held.Remove(button);
            for (var i = 0; i < 30; i++)
            {
                machine.Frame($"frame {++frame} (standing after walking {button})");
            }

            Assert.True(until(machine.Word("game.runner.x")), $"Walking {button} did not get the runner there: it is at x {machine.Word("game.runner.x")}.");
        }

        for (var i = 0; i < 400; i++)
        {
            machine.Frame($"frame {++frame} (the camera reaching the runner)");
        }

        var sky = machine.ShownTile(0, 0);
        Assert.True(Cell(129).All(tile => tile == sky), $"The cell at column 129 shows {string.Join(", ", Cell(129))} before the game changes it, not the sky's {sky}.");
        Walk("right", x => x >= 2150);
        Assert.Equal(1, machine.Byte("game.set"));
        int[] coin = [machine.ShownTile(278, 0), machine.ShownTile(279, 0), machine.ShownTile(278, 1), machine.ShownTile(279, 1)];
        Assert.True(coin.Any(tile => tile != sky), $"The scene's coin shows {string.Join(", ", coin)}, not told from the sky's {sky}; the test cannot see the change.");
        Assert.True(Cell(129).SequenceEqual(coin), $"The changed cell shows {string.Join(", ", Cell(129))} once the game drew the coin there, not the coin's {string.Join(", ", coin)}.");

        Walk("left", x => x <= 1300);
        Assert.False(Cell(129).SequenceEqual(coin), "Far to the left the name tables still hold the changed cell's column, so the walk back does not stream it in again.");
        Walk("right", x => x >= 2150);
        Assert.True(Cell(129).SequenceEqual(coin), $"The changed cell shows {string.Join(", ", Cell(129))} after the camera scrolled away and back, not the coin's {string.Join(", ", coin)}.");
    }

    // The packed camera prepares a column in RAM before the vertical blank and writes its changed cells into it there,
    // from the change list (#4714), so a column refuses no change for the changed cells it already holds; the NES
    // streams no row, and shows the row's cells as they change.
    [Fact]
    public void A_column_the_packed_camera_streams_takes_every_changed_cell_it_holds()
    {
        var build = Compile(SetTilePrograms.CrowdedEdgesGame, SetTilePrograms.CrowdedEdgesWorldsDirectory);
        Assert.True(build.Report.CodeSymbols.ContainsKey("nes_collect_patch_slots"),
            "The scenes no longer stream through the packed camera; the test does not exercise it.");
        SetTilePrograms.AssertCrowdedEdges(new Machine(build));
    }

    // A program that never waits for a frame applies its camera where it asks, in the vertical blank the application
    // waits for, and the plain camera's column is staged before that wait (#1807, #4717): five changed cells of one
    // authored column, off the screen, show the coin once the camera has streamed the column in.
    [Fact]
    public void A_program_that_never_waits_stages_the_plain_camera_s_column_with_its_changed_cells()
    {
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Level = Scene.Load("settile.tmj");

            void Main()
            {
                Video.Init();
                Camera.Init(96, 0, 18);
                u8 taken = 0;
                i16 nextY = 0;
                i16 x = 0;
                while (true)
                {
                    if (taken < 5)
                    {
                        if (Scene.SetTile(640, nextY, "coin")) { taken += 1; nextY += 16; }
                    }
                    else if (x < 512) { x += 2; }

                    Camera.SetPosition(x, 0);
                    Camera.Apply();
                }
            }
            """;
        var build = Compile(source, SetTilePrograms.ColumnWorldDirectory);
        Assert.False(build.Report.CodeSymbols.ContainsKey("nes_collect_patch_slots"),
            "The scene streams through the packed camera; the test does not exercise the plain one.");
        var machine = new Machine(build);
        int[] Cell(int column, int row) =>
            [machine.ShownTile(column * 2, row * 2), machine.ShownTile(column * 2 + 1, row * 2),
             machine.ShownTile(column * 2, row * 2 + 1), machine.ShownTile(column * 2 + 1, row * 2 + 1)];
        for (var frame = 1; frame <= 600 && machine.Word("x") < 512; frame++)
        {
            machine.Frame($"frame {frame}");
        }

        Assert.Equal((5, 512), (machine.Byte("taken"), machine.Word("x")));
        for (var frame = 1; frame <= 4; frame++)
        {
            machine.Frame($"frame {frame} at the scene's end");
        }

        var coin = Cell(47, 0);
        Assert.False(coin.SequenceEqual(Cell(46, 0)), "The level's coin is not told from its sky; the test cannot see the changes.");
        Assert.Equal(
            Enumerable.Repeat(string.Join(",", coin), 5),
            Enumerable.Range(0, 5).Select(row => string.Join(",", Cell(40, row))));
    }

    // A free camera walks past the right end of a scene shown once, whose columns outside it are the backdrop's (#3902):
    // a column the plain camera stages there is blank, not the bytes the column staged before it left (#4717).
    [Fact]
    public void A_column_the_plain_camera_stages_outside_a_scene_shown_once_is_blank()
    {
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Level = Scene.Load("settile.tmj");

            void Main()
            {
                Video.Init();
                Camera.Init(96, 0, 18);
                bool set = Scene.SetTile(640, 0, "coin");
                i16 x = 0;
                i16 shownX = 0;
                while (true)
                {
                    if (x < 904) { x += 2; }
                    Camera.SetPosition(x, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                    shownX = Camera.X();
                }
            }
            """;
        var build = Compile(source, SetTilePrograms.ColumnWorldDirectory);
        Assert.False(build.Report.CodeSymbols.ContainsKey("nes_collect_patch_slots"),
            "The scene streams through the packed camera; the test does not exercise the plain one.");
        var machine = new Machine(build);
        machine.Frame("the first frame");
        Assert.NotEqual(0, machine.ShownTile(0, 16));
        for (var frame = 1; frame <= 900 && machine.Word("shownX") < 904; frame++)
        {
            machine.Frame($"frame {frame}");
        }

        Assert.Equal(904, machine.Word("shownX"));
        Assert.All(
            from column in Enumerable.Range(113, 32)
            from row in Enumerable.Range(0, 18)
            select (column, row),
            cell => Assert.True(
                machine.ShownTile(cell.column, cell.row) == 0,
                $"Column {cell.column} of row {cell.row}, past the scene's 96 columns, shows tile {machine.ShownTile(cell.column, cell.row)}, not the backdrop's 0."));
    }

    // A game whose camera follows a target that walks right over the wide world while, on every frame of the walk, it
    // changes one cell ahead of the camera, authored column 41 of row 6, between the coin and the sky, counting the
    // changes that took, until the test sets its stop.
    private const string FlipGame = """
        import RetroSharp.Portable2D;

        SceneAsset Level = Scene.Load("settile.tmj");

        struct Target : ICameraTarget
        {
            i16 x;
            i16 y;

            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct FlipGame : IGame
        {
            Target target;
            bool stop;
            bool coin;
            u8 taken;

            void Start()
            {
                target.x = 16;
                target.y = 16;
                Camera.Follow(target);
            }

            void Draw() { }

            void Update()
            {
                if (target.x >= 700) { return; }
                target.x += 2;
                if (stop) { return; }
                if (coin)
                {
                    if (Scene.SetTile(656, 96, "sky")) { coin = false; taken += 1; }
                }
                else if (Scene.SetTile(656, 96, "coin")) { coin = true; taken += 1; }
            }
        }

        void Main()
        {
            FlipGame game;
            Game.Run(ref game);
        }
        """;

    // A cell that changes while the packed camera has queued its column and not committed it takes the change, and the
    // column shows the cell's latest tile once it is committed (#4714): the prepared column reads the change list before
    // each frame wait. The game changes one cell ahead of the camera on every frame of the approach, between the coin
    // and the sky, until the test stops it right after a change to the coin that took while an edge list named the
    // cell's column.
    [Fact]
    public void A_cell_changed_while_the_packed_camera_s_queued_column_waits_shows_its_latest_tile()
    {
        var build = Compile(FlipGame, PackedWorldDirectory(48, 15));
        Assert.True(build.Report.CodeSymbols.ContainsKey("nes_collect_patch_slots"),
            "The scene no longer streams through the packed camera; the test does not exercise it.");
        var machine = new Machine(build);
        var stop = build.Report.UserVariables.Single(variable => variable.Name == "game.stop").Address;
        int[] Cell(int column, int row) =>
            [machine.ShownTile(column * 2, row * 2), machine.ShownTile(column * 2 + 1, row * 2),
             machine.ShownTile(column * 2, row * 2 + 1), machine.ShownTile(column * 2 + 1, row * 2 + 1)];

        // Whether an edge list names one of the changed cell's two columns of 8x8 cells, 82 and 83: the camera has
        // queued it and not committed it.
        bool Queued() => Enumerable.Range(0, 2)
            .Select(list => build.RamAddress("collectibles.EdgeList0") + list * Portable2DNesRam.RedrawQueueBlock.EdgeListBytes)
            .Any(list => machine.Peek(list + 3) != Portable2DNesRam.RedrawQueueBlock.FreeEdgeList && machine.Peek(list + 1) == 0 && machine.Peek(list) is 82 or 83);

        var tookWhileQueued = false;
        for (var frame = 1; frame <= 400 && !tookWhileQueued; frame++)
        {
            var queued = Queued();
            var taken = machine.Byte("game.taken");
            machine.Frame($"frame {frame} of the approach");
            tookWhileQueued = queued && machine.Byte("game.taken") != taken && machine.Byte("game.coin") != 0;
        }

        Assert.True(tookWhileQueued, "No change to the coin took while the camera had queued the cell's column; the test does not exercise it.");
        machine.Poke(stop, 1);
        for (var frame = 1; frame <= 400 && machine.Word("game.target.x") < 700; frame++)
        {
            machine.Frame($"frame {frame} after the last change");
        }

        Assert.Equal(700, machine.Word("game.target.x"));
        Assert.False(Cell(47, 0).SequenceEqual(Cell(46, 0)), "The level's coin is not told from its sky; the test cannot see the change.");
        Assert.Equal(string.Join(",", Cell(47, 0)), string.Join(",", Cell(41, 6)));
    }

    // The plain camera stages a column it queued before each vertical blank that may commit it, from the change list as
    // it stands then (#4717): a cell that changes on the frame its column is queued, or on the frames around it, shows
    // its latest tile once the column is in. A first run finds the frame after which the camera has queued the changed
    // cell's first column of 8x8 cells, 82; then the game is stopped on each frame around it, in a run of its own.
    [Fact]
    public void A_cell_changed_on_the_frames_the_plain_camera_streams_its_column_shows_its_latest_tile()
    {
        var build = Compile(FlipGame, SetTilePrograms.ColumnWorldDirectory);
        Assert.False(build.Report.CodeSymbols.ContainsKey("nes_collect_patch_slots"),
            "The scene streams through the packed camera; the test does not exercise the plain one.");
        var stop = build.Report.UserVariables.Single(variable => variable.Name == "game.stop").Address;
        var probe = new Machine(build);
        var queuedOn = 0;
        for (var frame = 1; frame <= 400 && queuedOn == 0; frame++)
        {
            probe.Frame($"frame {frame} of the approach");
            queuedOn = probe.Camera("PendingColumnSource") == 82 ? frame : 0;
        }

        Assert.True(queuedOn > 4, "The camera never queued the changed cell's column; the test does not exercise it.");
        var shown = new HashSet<bool>();
        for (var last = queuedOn - 4; last <= queuedOn + 8; last++)
        {
            var machine = new Machine(build);
            int[] Cell(int column, int row) =>
                [machine.ShownTile(column * 2, row * 2), machine.ShownTile(column * 2 + 1, row * 2),
                 machine.ShownTile(column * 2, row * 2 + 1), machine.ShownTile(column * 2 + 1, row * 2 + 1)];
            for (var frame = 1; frame <= last; frame++)
            {
                machine.Frame($"frame {frame} of the approach, changing until frame {last}");
            }

            machine.Poke(stop, 1);
            for (var frame = 1; frame <= 400 && machine.Word("game.target.x") < 700; frame++)
            {
                machine.Frame($"frame {frame} after the last change, on frame {last}");
            }

            Assert.Equal(700, machine.Word("game.target.x"));
            Assert.False(Cell(47, 0).SequenceEqual(Cell(46, 0)), "The level's coin is not told from its sky; the test cannot see the change.");
            var coin = machine.Byte("game.coin") != 0;
            shown.Add(coin);
            Assert.True(
                Cell(41, 6).SequenceEqual(Cell(coin ? 47 : 46, 0)),
                $"The cell last changed on frame {last}, to the {(coin ? "coin" : "sky")}, shows {string.Join(",", Cell(41, 6))} once its column streamed in (queued by frame {queuedOn}).");
        }

        Assert.True(shown.Count == 2, "The runs did not end on both the coin and the sky; the test does not see each as the latest tile.");
    }

    // A packed camera the program never moves streams no column: the name tables hold the scene's first columns, and
    // Scene.Uncover writes them again from the scene's image, each with its changed cells from the change list (#4714).
    [Fact]
    public void A_changed_cell_shows_again_once_a_scene_the_packed_camera_never_scrolls_is_uncovered()
    {
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Level = Scene.Load("settile.tmj");

            struct CoverGame : IGame
            {
                u8 phase;

                void Start() { Camera.Init(96, 0, 30); }
                void Draw() { }

                void Update()
                {
                    if (phase == 1 && Scene.SetTile(48, 32, "coin")) { phase = 2; }
                    if (phase == 3) { Scene.Cover(); phase = 4; }
                    if (phase == 5) { Scene.Uncover(); phase = 6; }
                }
            }

            void Main()
            {
                CoverGame game;
                Game.Run(ref game);
            }
            """;
        var build = Compile(source, PackedWorldDirectory(48, 15));
        Assert.True(
            build.Report.CodeSymbols.ContainsKey("nes_settile_patch") && !build.Report.CodeSymbols.ContainsKey("nes_packed_lead_fill"),
            "The scene no longer stands under a packed camera that streams no column; the test does not exercise its uncover.");
        var machine = new Machine(build);
        var phase = build.Report.UserVariables.Single(variable => variable.Name == "game.phase").Address;
        var frame = 0;
        void Step(int count, string what) { for (var i = 0; i < count; i++) { machine.Frame($"frame {++frame} ({what})"); } }
        string Cell() => string.Join(",", machine.ShownTile(6, 4), machine.ShownTile(7, 4), machine.ShownTile(6, 5), machine.ShownTile(7, 5));

        Step(10, "standing");
        var sky = Cell();
        machine.Poke(phase, 1);
        Step(4, "the change");
        Assert.Equal(2, machine.Byte("game.phase"));
        var coin = Cell();
        Assert.NotEqual(sky, coin);

        machine.Poke(phase, 3);
        Step(10, "covered");
        Assert.NotEqual(coin, Cell());
        machine.Poke(phase, 5);
        Step(20, "uncovered");
        Assert.Equal(coin, Cell());
    }

    // The packed camera also holds committed columns past its leading one, its lead (#1504), so a change there reaches
    // the name tables before the column shows. The game changes the cell the test names once the camera stands with
    // that column committed.
    [Fact]
    public void A_change_reaches_the_committed_column_past_the_packed_camera_s_leading_one()
    {
        var directory = PackedWorldDirectory(48, 9);
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Level = Scene.Load("settile.tmj");

            struct Target : ICameraTarget
            {
                i16 x;
                i16 y;

                pure i16 X() => x;
                pure i16 Y() => y;
            }

            struct LeadGame : IGame
            {
                Target target;
                i16 changeX;
                u8 change;

                void Start()
                {
                    target.x = 16;
                    target.y = 64;
                    Camera.Follow(target);
                }

                void Draw() { }

                void Update()
                {
                    if (Input.IsDown(Button.Right))
                    {
                        target.x += 1;
                    }

                    if (change == 1 && Scene.SetTile(changeX, 32, "coin"))
                    {
                        change = 2;
                    }
                }
            }

            void Main()
            {
                LeadGame game;
                Game.Run(ref game);
            }
            """;
        var build = Compile(source, directory);
        Assert.True(build.Report.CodeSymbols.ContainsKey("nes_collect_patch_slots"),
            "The scene no longer streams through the packed camera; the test does not exercise it.");
        var world = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source, directory, sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null).VideoProgram.LibraryMap()!.LoweredWorld;
        var machine = new Machine(build);
        var frame = 0;
        machine.Held.Add("right");
        for (var i = 0; i < 400 && !(machine.Camera("X") >= 100 && machine.Camera("X") % 8 == 5); i++)
        {
            machine.Frame($"frame {++frame} (walking right)");
        }

        machine.Held.Remove("right");
        for (var i = 0; i < 30; i++)
        {
            machine.Frame($"frame {++frame} (standing)");
        }

        var tileColumn = machine.Camera("TileColumn");
        var column = tileColumn + 33;
        var low = machine.Peek(build.RamAddress("packed camera.ColumnWindowLow"));
        var width = machine.Peek(build.RamAddress("packed camera.ColumnWindowWidth"));
        Assert.True(((column - low) & 0xFF) < width && column < world.Width,
            $"The camera stands at tile column {tileColumn} with the committed window {low}+{width}, which does not hold column {column}; the test does not pose a committed column past the leading one.");
        machine.Poke(build.Report.UserVariables.Single(variable => variable.Name == "game.changeX").Address, column * 8 & 0xFF);
        machine.Poke(build.Report.UserVariables.Single(variable => variable.Name == "game.changeX").Address + 1, column * 8 >> 8);
        machine.Poke(build.Report.UserVariables.Single(variable => variable.Name == "game.change").Address, 1);
        for (var i = 0; i < 3; i++)
        {
            machine.Frame($"frame {++frame} (changing column {column})");
        }

        Assert.Equal(2, machine.Byte("game.change"));
        var coin = world.WorldTileIds[94 + (column & 1)];
        Assert.True(coin != 0 && machine.ShownTile(column, 4) == coin,
            $"The changed cell at column {column} shows tile {machine.ShownTile(column, 4)}, not the coin's {coin}, although the camera holds that column.");
    }

    // A print on every frame over a scene the packed camera streams (#3293): its cells lie past the staging the
    // camera's columns write, so after a walk right, where the camera streams the ground's columns, and back, the
    // ground shows on every column the screen shows and the print its glyphs.
    [Fact]
    public void A_print_on_every_frame_shows_beside_the_columns_the_packed_camera_streams()
    {
        var directory = PackedWorldDirectory(64, 15);
        File.Copy(TestRepository.Path("samples/text-print/assets/fonts/font.png"), Path.Combine(directory, "font.png"), overwrite: true);
        const string source = """
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");
            SceneAsset Level = Scene.Load("settile.tmj");

            struct Target : ICameraTarget
            {
                i16 x;
                i16 y;

                pure i16 X() => x;
                pure i16 Y() => y;
            }

            struct PrintGame : IGame
            {
                Target target;

                void Start()
                {
                    target.x = 16;
                    target.y = 64;
                    Camera.Follow(target);
                }

                void Draw() { }

                void Update()
                {
                    if (Input.IsDown(Button.Right))
                    {
                        target.x += 2;
                    }

                    if (Input.IsDown(Button.Left) && target.x > 16)
                    {
                        target.x -= 2;
                    }

                    Text.Print(Ui, 1, 1, "HI");
                }
            }

            void Main()
            {
                PrintGame game;
                Game.Run(ref game);
            }
            """;
        var build = Compile(source, directory);
        Assert.True(build.Report.CodeSymbols.ContainsKey(NesWorldPackRuntimeEmitter.WorldPackInitializeLabel),
            "The scene no longer streams through the packed camera; the test does not exercise its staging.");
        // The kept cells fit before the 408 bytes the columns stage from $0400 with one-byte ids.
        var text = Assert.Single(build.Report.CompilerStorage, slot => slot.Reason.Contains("run-time Text.Print", StringComparison.Ordinal));
        Assert.True(text.Address + text.Bytes <= build.RamBlock("world_pack_staging").Address);
        var machine = new Machine(build);
        var frame = 0;
        void Walk(string button, Func<int, bool> until)
        {
            machine.Held.Add(button);
            for (var i = 0; i < 600 && !until(machine.Word("game.target.x")); i++)
            {
                machine.Frame($"frame {++frame} (walking {button})");
            }

            machine.Held.Remove(button);
            for (var i = 0; i < 60; i++)
            {
                machine.Frame($"frame {++frame} (standing after walking {button})");
            }

            Assert.True(until(machine.Word("game.target.x")), $"Walking {button} did not get the target there: it is at x {machine.Word("game.target.x")}.");
        }

        for (var i = 0; i < 60; i++)
        {
            machine.Frame($"frame {++frame} (the camera settling)");
        }

        // Rows 0 and 1 hold the coin and the print; the columns' staging feeds every row below them.
        int[] Ground(int column) => [.. Enumerable.Range(2, 28).Select(row => machine.ShownTile(column, row))];
        var ground = Enumerable.Range(0, 32).Select(Ground).ToArray();
        Walk("right", x => x >= 900);
        var right = machine.Camera("TileColumn");
        Assert.True(right >= 64, $"The camera stands at tile column {right}, short of the 64 the name tables hold; the test no longer streams columns.");
        for (var column = right; column < right + 32; column++)
        {
            Assert.True(Ground(column).SequenceEqual(ground[column % 2]), $"Column {column} shows {string.Join(", ", Ground(column))} below row 1, not the {string.Join(", ", ground[column % 2])}.");
        }

        Walk("left", x => x <= 16);
        for (var column = 0; column < 32; column++)
        {
            Assert.True(Ground(column).SequenceEqual(ground[column]), $"Column {column} shows {string.Join(", ", Ground(column))} below row 1 after the walk back, not the {string.Join(", ", ground[column])} it showed first.");
        }

        var glyphs = Assert.Single(build.Report.Fonts);
        Assert.Equal([glyphs.FirstTile, glyphs.FirstTile + 1], [machine.ShownTile(1, 1), machine.ShownTile(2, 1)]);
    }

    // Beside the 408 bytes the packed camera's columns stage, internal RAM leaves 103 cells (#3293): a print at
    // a non-constant row that keeps 120 cells (4 columns × 30 rows) spills to cartridge PRG-RAM ($6000-$7FFF, #4234)
    // and succeeds, whether the program shows its scene as it loads it or activates it.
    [Theory]
    [InlineData("")]
    [InlineData("Scene.Activate(Level);")]
    public void Prints_past_internal_staging_spill_to_prg_ram(string activate)
    {
        var directory = PackedWorldDirectory(64, 15);
        File.Copy(TestRepository.Path("samples/text-print/assets/fonts/font.png"), Path.Combine(directory, "font.png"), overwrite: true);
        string Program(string text) => """
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");
            SceneAsset Level = Scene.Load("settile.tmj");

            struct Target : ICameraTarget
            {
                i16 x;
                i16 y;

                pure i16 X() => x;
                pure i16 Y() => y;
            }

            struct PrintGame : IGame
            {
                Target target;
                u8 row;

                void Start()
                {
                    target.x = 16;
                    target.y = 64;
                    Camera.Follow(target);
                    ACTIVATE
                    row = 1;
                }

                void Draw() { }

                void Update() { Text.Print(Ui, 0, row, "TEXT"); }
            }

            void Main()
            {
                PrintGame game;
                Game.Run(ref game);
            }
            """.Replace("ACTIVATE", activate, StringComparison.Ordinal).Replace("TEXT", text, StringComparison.Ordinal);

        // 120 cells (> 102 internal staging): spills to cartridge PRG-RAM ($6000-$7FFF).
        var spilled = Compile(Program("ABCD"), directory);
        Assert.NotNull(spilled.Report.PrgRam);
        var textSlot = Assert.Single(spilled.Report.CompilerStorage, slot => slot.Reason.Contains("run-time Text.Print", StringComparison.Ordinal));
        Assert.InRange(textSlot.Address, 0x6000, 0x7FFF);
    }

    // A world of `width` by `height` tiles of 16x16 (samples/shared/collectibles), ground on its last row, animated
    // through CHR banks so the packed camera streams it, and the coin picture as a tile of its own ("coin") at the
    // last column of row 0.
    private static string PackedWorldDirectory(int width, int height)
    {
        object Property(string name, string value) => new { name, type = "string", value };
        return CollectiblePrograms.Worlds(
            "collectibles", 16, width, height,
            (SetTilePrograms.MapFileName, Enumerable.Range(0, width * height).Select(cell => (Column: cell % width, Row: cell / width) switch
            {
                { Row: var row } when row == height - 1 => 2,
                { Row: 0, Column: var c } when c == width - 1 => 3,
                _ => 1,
            }).ToArray(),
            [
                new { id = 0, properties = new[] { Property("name", "sky") } },
                new { id = 1, properties = new[] { Property("retrosharpCollision", "Solid"), Property("name", "ground") }, animation = new[] { new { tileid = 1, duration = 250 }, new { tileid = 0, duration = 250 } } },
                new { id = 2, properties = new[] { Property("name", "coin") } },
            ]));
    }

    // Without a camera a packed world keeps its collision flags only as a resident grid of at most 1024 cells; a
    // larger one is refused by name (#1504). The ground's animation runs the packed world runtime; 64x18 cells.
    [Fact]
    public void A_packed_world_without_a_camera_larger_than_the_resident_flag_grid_is_refused()
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(TileSwitchesSampleScenario.SampleDirectory)))!;
        var (source, directory, _) = TileSwitchesSampleScenario.Variant(repository, width: 32, reactivates: false, animatedGround: true);
        source = source.Replace("Camera.Follow(runner);", "", StringComparison.Ordinal);
        var error = DiagnosticAssert.ThrowsAt(
            () => Compile(source, directory),
            DiagnosticCodes.SdkOperationTarget,
            "Scene.SetTile(Gate.X, Gate.Y, \"sky\")");
        Assert.Contains("Scene.SetTile changes tiles of a scene the NES reads through its packed scene runtime without a camera", error.Message, StringComparison.Ordinal);
        Assert.Contains("only from a resident grid of at most 1024 cells of 8x8, and this scene is 64x18, 1152 cells.", error.Message, StringComparison.Ordinal);
    }

    // An animation of few cells rewrites them in the name tables, which would draw over a changed cell. Here the
    // switch, which stands once and which Scene.SetTile does not draw, animates; an animated tile Scene.SetTile draws
    // animates through CHR banks instead (#3332).
    [Fact]
    public void A_world_whose_animation_rewrites_its_cells_is_refused()
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(TileSwitchesSampleScenario.SampleDirectory)))!;
        var (source, directory, _) = TileSwitchesSampleScenario.Variant(repository, width: 32, reactivates: true, animatedGround: false);
        var tileset = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "assets", "tilesets", "switches.tsj")))!;
        tileset["tiles"]![3]!["animation"] = new System.Text.Json.Nodes.JsonArray(
            new System.Text.Json.Nodes.JsonObject { ["tileid"] = 3, ["duration"] = 250 },
            new System.Text.Json.Nodes.JsonObject { ["tileid"] = 0, ["duration"] = 250 });
        File.WriteAllText(Path.Combine(directory, "assets", "tilesets", "switches.tsj"), tileset.ToJsonString());
        var error = DiagnosticAssert.ThrowsAt(
            () => Compile(source, directory),
            DiagnosticCodes.SdkOperationTarget,
            "\"sky\"");
        Assert.Contains("whose background tile animation the NES runs by rewriting the animated cells, which would draw over a changed cell", error.Message, StringComparison.Ordinal);
    }

    // A NES attribute gives one palette to each 16x16 quadrant of the screen, so a changed cell shows its tile's palette
    // only where its cell is that quadrant. Here the wall's three colours and the other tile's three others take two
    // palettes, also when the map places no wall and draws every cell with that other tile, so only the wall
    // Scene.SetTile draws takes the second palette (#3332). The error names the map and the wall, at the call that
    // draws it (#3709). A map whose rows start on an odd name-table row (its retrosharpStreamY) puts its 16x16 cells
    // off the grid too.
    [Theory]
    [InlineData(8, true, 0, "and the map's 8x8 cells lie off that grid, so draw the scene with tiles of 16x16 pixels, or draw the scene with one background palette.")]
    [InlineData(8, false, 0, "and the map's 8x8 cells lie off that grid, so draw the scene with tiles of 16x16 pixels, or draw the scene with one background palette.")]
    [InlineData(16, true, 1, "and the map's rows start on row 1 of the name tables, off that grid, so start them on an even row (the map's retrosharpStreamY), or draw the scene with one background palette.")]
    public void A_world_drawn_with_two_palettes_whose_changed_cells_lose_their_palette_is_refused(int size, bool placesWall, int streamY, string reason)
    {
        var data = Enumerable.Range(0, 8 * 4).Select(cell => (Column: cell % 8, Row: cell / 8, placesWall) switch
        {
            { placesWall: false } => 4,
            { Row: 1, Column: 1 } => 3,
            { Row: 1, Column: 5 } => 4,
            _ => 1,
        }).ToArray();
        var directory = StreamedFrom(streamY, CollectiblePrograms.Worlds(TwoPaletteArt(size), size, 8, 4, (SetTilePrograms.MapFileName, data, [Tile(0, ("name", "sky")), Tile(2, ("name", "wall"))])));

        var source = """
            void Main()
            {
                Scene.Load("settile.tmj");
                bool set = Scene.SetTile(8, 8, "wall");
                while (true) { }
            }
            """;
        var program = SdkProjectSources.Plain([new PhysicalNamespaceSourceFile(Path.Combine(directory, "main.rcs"), source)]);
        var error = Assert.Throws<CompilerDiagnosticException>(() => ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            program, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]));
        Assert.Contains($"Scene.SetTile draws 'wall' in Tiled map '{SetTilePrograms.MapFileName}', which is drawn with background palettes 0 and 1; ", error.Message, StringComparison.Ordinal);
        Assert.Contains(reason, error.Message, StringComparison.Ordinal);
        DiagnosticAssert.Located(error, DiagnosticCodes.SdkOperationTarget, source, "\"wall\"");
    }

    // A collected cell shows its replacement's palette under the same conditions (#4002): here the coin's three colours
    // and its replacement's three others take two palettes, the coins on the first two rows of columns 0 and 1, the
    // replacement on those of columns 4 and 5, so that each fills a quadrant of the attributes whatever the tiles' size;
    // the error names the kind and both palettes when the map lies off the 16x16 attribute grid.
    [Theory]
    [InlineData(8, 0, "a NES attribute gives one palette to each 16x16 quadrant of the screen, and the map's 8x8 cells lie off that grid, so draw the scene with tiles of 16x16 pixels, or draw the replacement with the collectible's colors.")]
    [InlineData(16, 1, "a NES attribute gives one palette to each 16x16 quadrant of the screen, and the map's rows start on row 1 of the name tables, off that grid, so start them on an even row (the map's retrosharpStreamY), or draw the replacement with the collectible's colors.")]
    public void A_replacement_drawn_with_another_palette_that_its_cell_would_not_show_is_refused(int size, int streamY, string reason)
    {
        var data = Enumerable.Range(0, 8 * 4).Select(cell => (Column: cell % 8, Row: cell / 8) switch
        {
            { Row: < 2, Column: < 2 } => 3,
            { Row: < 2, Column: 4 or 5 } => 4,
            _ => 1,
        }).ToArray();
        var directory = StreamedFrom(streamY, CollectiblePrograms.Worlds(
            TwoPaletteArt(size), size, 8, 4,
            (SetTilePrograms.MapFileName, data, [Tile(0, ("name", "sky")), Tile(2, ("kind", "Coin"), ("collected", "plain")), Tile(3, ("name", "plain"))])));
        var source = $$"""
            enum TileKind { None, Coin }

            void Main()
            {
                Scene.Load("{{SetTilePrograms.MapFileName}}");
                i16 taken = Scene.Collect({{size}}, {{size}}, 8, 8, TileKind.Coin);
                while (true) { }
            }
            """;
        var program = SdkProjectSources.Plain([new PhysicalNamespaceSourceFile(Path.Combine(directory, "main.rcs"), source)]);
        var error = Assert.Throws<CompilerDiagnosticException>(() => ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            program, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]));
        Assert.Contains($"A collectible of tile kind Coin is drawn with background palette 0, and its replacement tile with palette 1; {reason}", error.Message, StringComparison.Ordinal);
        DiagnosticAssert.Located(error, DiagnosticCodes.SdkOperationTarget, source, $"Scene.Collect({size}, {size}, 8, 8, TileKind.Coin)");
    }

    // A replacement shows the palette the NES gives its 16x16 quadrant, the one most of its 8x8s take (#4002): here its
    // top left 8x8 is blank and shows the background layer's moss, in a third palette, and its other three take the
    // replacement's own colours, the palette the refusal names when off the grid. A blank replacement takes no palette
    // at all: a coin collected into the sky keeps its attribute, so the build does not refuse it even off the grid.
    [Fact]
    public void A_replacement_shows_the_palette_most_of_its_quadrant_takes()
    {
        (byte R, byte G, byte B)?[] colours = [(0, 0, 0), (252, 252, 252), (248, 56, 0), (0, 120, 248), (0, 168, 0), (248, 184, 0), (216, 0, 204), (120, 124, 0), (0, 88, 248), (168, 16, 32)];
        var art = Path.Combine(Path.GetTempPath(), "retrosharp-settile", $"moss-{Guid.NewGuid():N}.png");
        Directory.CreateDirectory(Path.GetDirectoryName(art)!);

        // Tile 2, the coin, takes colours 1 to 3; tile 3, the replacement, colours 4 to 6 but in its blank top left
        // quarter; tile 4, the moss, colours 7 to 9; every other tile colour 0.
        TestPng.Write(art, 5 * 16, 16, (x, y) => colours[(x / 16) switch
        {
            2 => 1 + (x + y) % 3,
            3 when x % 16 < 8 && y < 8 => 0,
            3 => 4 + (x + y) % 3,
            4 => 7 + (x + y) % 3,
            _ => 0,
        }]);
        string Worlds(string collected)
        {
            var data = Enumerable.Range(0, 8 * 4).Select(cell => (Column: cell % 8, Row: cell / 8) switch
            {
                { Row: 1, Column: 1 } => 3,
                { Row: 1, Column: 5 } => 4,
                _ => 1,
            }).ToArray();
            var directory = CollectiblePrograms.Worlds(
                art, 16, 8, 4,
                (SetTilePrograms.MapFileName, data, [Tile(0, ("name", "sky")), Tile(2, ("kind", "Coin"), ("collected", collected)), Tile(3, ("name", "plain"))]));
            var copy = Path.Combine(Path.GetTempPath(), "retrosharp-settile", $"moss-{Guid.NewGuid():N}");
            System.IO.Directory.CreateDirectory(copy);
            foreach (var file in System.IO.Directory.GetFiles(directory))
            {
                File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
            }

            // The moss lies under the replacement, on a background layer below the scene's.
            var map = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(copy, SetTilePrograms.MapFileName)))!;
            var layers = map["layers"]!.AsArray();
            var background = layers[0]!.DeepClone();
            background["name"] = "background";
            background["id"] = 9;
            background["data"] = new System.Text.Json.Nodes.JsonArray([.. Enumerable.Range(0, 8 * 4).Select(cell => (System.Text.Json.Nodes.JsonNode)(cell == 8 + 5 ? 5 : 0))]);
            layers.Insert(0, background);
            File.WriteAllText(Path.Combine(copy, SetTilePrograms.MapFileName), map.ToJsonString());
            return copy;
        }

        var source = $$"""
            enum TileKind { None, Coin }

            void Main()
            {
                Scene.Load("{{SetTilePrograms.MapFileName}}");
                i16 taken = Scene.Collect(16, 16, 8, 8, TileKind.Coin);
                while (true) { }
            }
            """;
        var error = DiagnosticAssert.ThrowsAt(
            () => Compile(source, StreamedFrom(1, Worlds("plain"))),
            DiagnosticCodes.SdkOperationTarget,
            "Scene.Collect(16, 16, 8, 8, TileKind.Coin)");
        Assert.True(error.Message.Contains("A collectible of tile kind Coin is drawn with background palette 1, and its replacement tile with palette 2; ", StringComparison.Ordinal), error.Message);
        Compile(source, StreamedFrom(1, Worlds("sky")));
        Compile(source, Worlds("plain"));
    }

    // Changed and collected cells show their tile's palette on plain-camera scenes too (#3996): at once, after
    // scrolling away and back, after Scene.Cover/Scene.Uncover, and after a Scene.Cover(rows) box closes over them.
    [Fact]
    public void Changed_and_collected_cells_show_their_palettes_over_a_plain_camera_scene()
    {
        const int width = 48;
        const int height = 14;
        const int RowY = (height - 1) * 16;
        const int GemY = 4 * 16;
        object Property(string name, string value) => new { name, type = "string", value };
        var directory = CollectiblePrograms.Worlds(
            TwoPaletteArt(16), 16, width, height,
            (SetTilePrograms.MapFileName, Enumerable.Range(0, width * height).Select(cell => (Column: cell % width, Row: cell / width) switch
            {
                { Row: height - 1, Column: 19 } => 4, // ground -> changed to gem
                { Row: height - 1 } => 5,             // coin -> collected into gem
                { Row: GemY / 16, Column: 2 } => 3,   // reference gem
                _ => 1,
            }).ToArray(),
            [
                new { id = 0, properties = new[] { Property("name", "sky") } },
                new { id = 2, properties = new[] { Property("name", "gem") } },
                new { id = 3, properties = new[] { Property("name", "ground") } },
                new { id = 4, properties = new[] { Property("kind", "Coin"), Property("collected", "gem") } },
            ]));
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Level = Scene.Load("settile.tmj");

            enum TileKind { None, Coin }

            struct Target : ICameraTarget
            {
                i16 x;
                i16 y;
                pure i16 X() => x;
                pure i16 Y() => y;
            }

            struct PaletteGame : IGame
            {
                Target target;
                u8 phase;

                void Start()
                {
                    target.x = 16;
                    target.y = 0;
                    Camera.Follow(target);
                }

                void Draw() { }

                void Update()
                {
                    if (Input.IsDown(Button.Right) && target.x < 750) { target.x += 2; }
                    if (Input.IsDown(Button.Left) && target.x > 16) { target.x -= 2; }
                    if (phase == 1 && Scene.SetTile(19 * 16, 208, "gem")) { phase = 2; }
                    if (phase == 3) { i16 taken = Scene.Collect(21 * 16, 208, 16, 16, TileKind.Coin); phase = (u8)(taken > 0 ? 4 : 5); }
                    if (phase == 6) { Scene.Cover(); phase = 7; }
                    if (phase == 8) { Scene.Uncover(); phase = 9; }
                    if (phase == 10) { target.x += 8; phase = 11; }
                    if (phase == 12) { Scene.Cover(rows: 4); phase = 13; }
                    if (phase == 14) { Scene.Uncover(); phase = 15; }
                }
            }

            void Main()
            {
                PaletteGame game;
                Game.Run(ref game);
            }
            """;
        var build = Compile(source, directory);
        Assert.DoesNotContain("nes_packed_lead_fill", build.Report.CodeSymbols.Keys);
        var walk = new PaletteWalk(new Machine(build));
        var machine = walk.Machine;
        var phaseAddress = build.Report.UserVariables.Single(variable => variable.Name == "game.phase").Address;
        walk.Frames(40, "standing");
        var gem = walk.Cell(32, GemY);

        walk.Walk("right", x => x >= 320);
        var besideChanged = walk.Colours(18 * 16, RowY);
        var besideCollected = walk.Colours(20 * 16, RowY);
        Assert.False(walk.Cell(19 * 16, RowY).SequenceEqual(gem));
        Assert.False(walk.Cell(21 * 16, RowY).SequenceEqual(gem));

        machine.Poke(phaseAddress, 1);
        walk.Frames(4, "SetTile");
        Assert.Equal(2, machine.Byte("game.phase"));
        machine.Poke(phaseAddress, 3);
        walk.Frames(4, "Collect");
        Assert.Equal(4, machine.Byte("game.phase"));

        void AssertBoth(string when)
        {
            Assert.True(walk.Cell(19 * 16, RowY).SequenceEqual(gem), $"Changed cell lost gem palette {when}.");
            Assert.True(walk.Cell(21 * 16, RowY).SequenceEqual(gem), $"Collected cell lost gem palette {when}.");
            Assert.True(walk.Colours(18 * 16, RowY).SequenceEqual(besideChanged), $"Neighbour of changed cell lost its palette {when}.");
            Assert.True(walk.Colours(20 * 16, RowY).SequenceEqual(besideCollected), $"Neighbour of collected cell lost its palette {when}.");
        }

        AssertBoth("immediately");

        // Scroll far right then back so both cells stream back in through the plain camera's column streaming.
        walk.Walk("right", x => x >= 740);
        walk.Walk("left", x => x <= 16);
        walk.Walk("right", x => x >= 320);
        AssertBoth("after scrolling away and back");

        // Whole-page cover and uncover (nes_scene_write).
        machine.Poke(phaseAddress, 6);
        walk.Frames(6, "cover");
        machine.Poke(phaseAddress, 8);
        walk.Frames(10, "uncover");
        AssertBoth("after Scene.Cover/Uncover");

        // Step the camera right before the box opens over the cells' rows, so a plain-camera column is pending on the frame
        // its band starts; the box's close writes those rows again.
        machine.Poke(phaseAddress, 10);
        walk.Frames(1, "queue pending column");
        machine.Poke(phaseAddress, 12);
        walk.Frames(42, "box opens after pending column");
        machine.Poke(phaseAddress, 14);
        walk.Frames(42, "box closes");
        AssertBoth("after a Scene.Cover(rows) box closes");
    }

    // Changed and collected cells show their tile's palette on a narrow left-centred fixed scene too (#3996): at once,
    // after Scene.Cover/Scene.Uncover, and after a Scene.Cover(rows) box closes.
    [Fact]
    public void Changed_and_collected_cells_show_their_palettes_over_a_narrow_fixed_scene()
    {
        const int width = 12;
        const int height = 15;
        const int RowCell = 12;
        const int RowY = RowCell * 16;
        const int GemY = 2 * 16;
        object Property(string name, string value) => new { name, type = "string", value };
        var directory = CollectiblePrograms.Worlds(
            TwoPaletteArt(16), 16, width, height,
            (SetTilePrograms.MapFileName, Enumerable.Range(0, width * height).Select(cell => (Column: cell % width, Row: cell / width) switch
            {
                { Row: RowCell, Column: 3 } => 4,  // ground -> changed to gem
                { Row: RowCell } => 5,             // coin -> collected into gem
                { Row: GemY / 16, Column: 2 } => 3,   // reference gem
                _ => 1,
            }).ToArray(),
            [
                new { id = 0, properties = new[] { Property("name", "sky") } },
                new { id = 2, properties = new[] { Property("name", "gem") } },
                new { id = 3, properties = new[] { Property("name", "ground") } },
                new { id = 4, properties = new[] { Property("kind", "Coin"), Property("collected", "gem") } },
            ]));
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Level = Scene.Load("settile.tmj");

            enum TileKind { None, Coin }

            struct PaletteGame : IGame
            {
                u8 phase;

                void Start() { }
                void Draw() { }

                void Update()
                {
                    if (phase == 1 && Scene.SetTile(3 * 16, 192, "gem")) { phase = 2; }
                    if (phase == 3) { i16 taken = Scene.Collect(5 * 16, 192, 16, 16, TileKind.Coin); phase = (u8)(taken > 0 ? 4 : 5); }
                    if (phase == 6) { Scene.Cover(); phase = 7; }
                    if (phase == 8) { Scene.Uncover(); phase = 9; }
                    if (phase == 10) { Scene.Cover(rows: 8); phase = 11; }
                    if (phase == 12) { Scene.Uncover(); phase = 13; }
                }
            }

            void Main()
            {
                PaletteGame game;
                Game.Run(ref game);
            }
            """;
        var build = Compile(source, directory);
        Assert.DoesNotContain("nes_packed_lead_fill", build.Report.CodeSymbols.Keys);
        var machine = new Machine(build);
        var phaseAddress = build.Report.UserVariables.Single(variable => variable.Name == "game.phase").Address;
        var frame = 0;
        void Step(int count, string what) { for (var i = 0; i < count; i++) { machine.Frame($"frame {++frame} ({what})"); } }
        // Narrow 12-cell-wide (24-tile) full-height (240px) map is centred at column 4 (32 px) on the 256 px NES screen.
        const int StartPx = (256 - width * 16) / 2;
        uint[] Cell(int worldX, int worldY) =>
            Enumerable.Range(0, 16 * 16)
                .Select(pixel => machine.ScreenRgb(StartPx + worldX + pixel % 16, worldY + pixel / 16))
                .ToArray();
        uint[] Colours(int worldX, int worldY) => Cell(worldX, worldY).Distinct().Order().ToArray();

        Step(10, "standing");
        var gem = Cell(2 * 16, GemY);
        Assert.True(gem.Distinct().Count() >= 3, "Reference gem cell is blank; screen coordinates are wrong.");
        var besideChanged = Colours(2 * 16, RowY);
        var besideCollected = Colours(4 * 16, RowY);
        Assert.False(Cell(3 * 16, RowY).SequenceEqual(gem), "Target ground cell already matches gem.");
        Assert.False(Cell(5 * 16, RowY).SequenceEqual(gem), "Target coin cell already matches gem.");

        machine.Poke(phaseAddress, 1);
        Step(4, "SetTile");
        Assert.Equal(2, machine.Byte("game.phase"));
        machine.Poke(phaseAddress, 3);
        Step(4, "Collect");
        Assert.Equal(4, machine.Byte("game.phase"));

        void AssertBoth(string when)
        {
            Assert.True(Cell(3 * 16, RowY).SequenceEqual(gem), $"Changed cell lost gem palette {when}.");
            Assert.True(Cell(5 * 16, RowY).SequenceEqual(gem), $"Collected cell lost gem palette {when}.");
            Assert.True(Colours(2 * 16, RowY).SequenceEqual(besideChanged), $"Neighbour of changed cell lost its palette {when}.");
            Assert.True(Colours(4 * 16, RowY).SequenceEqual(besideCollected), $"Neighbour of collected cell lost its palette {when}.");
        }

        AssertBoth("immediately");

        machine.Poke(phaseAddress, 6);
        Step(6, "cover");
        machine.Poke(phaseAddress, 8);
        Step(10, "uncover");
        AssertBoth("after Scene.Cover/Uncover");

        machine.Poke(phaseAddress, 10);
        Step(40, "box open");
        machine.Poke(phaseAddress, 12);
        Step(40, "box close");
        AssertBoth("after Scene.Cover(rows)/Uncover");
    }

    // A ground cell, in the ground's palette, changed to a gem, whose colours take the other palette, shows the gem's
    // colours as the gem the map places shows them (#3709): at once, through the vertical blank's queue, and after the
    // camera scrolls its column out of the name tables and back, through the columns the packed camera's lead stages.
    // The cell is the lower right quadrant of its attribute byte, in the right name table, so the left half of its
    // block commits after it on the walk back and writes the block's byte again; the ground cell beside it, in the
    // same byte, keeps its own palette throughout. The world is 38 rows tall, which the camera scrolls down, so the
    // ground, on rows 36 and 37, lies in the lower name tables, where they are rows 6 and 7, and the gem, on rows 26
    // and 27, in the upper ones.
    [Fact]
    public void A_changed_cell_shows_its_tile_s_palette_beside_the_packed_camera_s_lead()
    {
        const int width = 64;
        const int height = 19;
        const int GroundY = (height - 1) * 16;
        const int RockY = GroundY - 16;
        const int GemY = 13 * 16;
        object Property(string name, string value) => new { name, type = "string", value };
        var directory = CollectiblePrograms.Worlds(
            TwoPaletteArt(16), 16, width, height,
            (SetTilePrograms.MapFileName, Enumerable.Range(0, width * height).Select(cell => (Column: cell % width, Row: cell / width) switch
            {
                { Row: height - 1 } => 4,
                { Row: GemY / 16, Column: 2 } => 3,
                _ => 1,
            }).ToArray(),
            [
                new { id = 0, properties = new[] { Property("name", "sky") } },
                new { id = 2, properties = new[] { Property("name", "gem") } },
                new { id = 5, properties = new[] { Property("name", "rock") } },
                new { id = 3, properties = new[] { Property("retrosharpCollision", "Solid"), Property("name", "ground") }, animation = new[] { new { tileid = 3, duration = 250 }, new { tileid = 4, duration = 250 } } },
            ]));
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Level = Scene.Load("settile.tmj");

            struct Target : ICameraTarget
            {
                i16 x;
                i16 y;

                pure i16 X() => x;
                pure i16 Y() => y;
            }

            struct PaletteGame : IGame
            {
                Target target;
                i16 changeX;
                u8 change;

                void Start()
                {
                    target.x = 16;
                    target.y = 300;
                    Camera.Follow(target);
                }

                void Draw() { }

                void Update()
                {
                    if (Input.IsDown(Button.Right) && target.x < 1000)
                    {
                        target.x += 2;
                    }

                    if (Input.IsDown(Button.Left) && target.x > 16)
                    {
                        target.x -= 2;
                    }

                    if (change == 1 && Scene.SetTile(changeX, 288, "gem"))
                    {
                        change = 2;
                    }

                    if (change == 3 && Scene.SetTile(32, 208, "rock"))
                    {
                        change = 4;
                    }

                    if (change == 5 && Scene.SetTile(changeX, 272, "rock"))
                    {
                        change = 6;
                    }
                }
            }

            void Main()
            {
                PaletteGame game;
                Game.Run(ref game);
            }
            """;
        var build = Compile(source, directory);
        Assert.True(build.Report.CodeSymbols.ContainsKey("nes_collect_patch_slots") && build.Report.CodeSymbols.ContainsKey("nes_packed_lead_fill"),
            "The scene no longer streams through the packed camera's lead; the test does not exercise it.");
        var walk = new PaletteWalk(new Machine(build));
        var machine = walk.Machine;
        walk.Frames(60, "standing");

        var gem = walk.Cell(32, GemY);
        var gemTile = machine.ShownTile(4, GemY / 8);
        var changeAddress = build.Report.UserVariables.Single(variable => variable.Name == "game.change").Address;

        // The gem and the rock lie in different palettes, so one of the two changes needs a palette other than the first.
        var ground = walk.Colours(0, GroundY);
        machine.Poke(changeAddress, 3);
        walk.Frames(3, "changing the gem to a rock");

        Assert.Equal(4, machine.Byte("game.change"));
        Assert.True(walk.Colours(32, GemY).SequenceEqual(ground), "The gem changed to a rock does not show the rock's colours, the ground's.");

        walk.Walk("right", x => x >= 400);
        var column = walk.RightCellAhead();
        var changeX = build.Report.UserVariables.Single(variable => variable.Name == "game.changeX").Address;
        Assert.False(walk.Cell(column * 16, GroundY).SequenceEqual(gem), "The ground cell already shows the gem's picture; the test cannot see the change.");
        var beside = walk.Colours((column - 1) * 16, GroundY);
        machine.Poke(changeX, column * 16 & 0xFF);
        machine.Poke(changeX + 1, column * 16 >> 8);
        machine.Poke(changeAddress, 1);
        walk.Frames(3, $"changing column {column}");

        Assert.Equal(2, machine.Byte("game.change"));
        Assert.True(walk.Cell(column * 16, GroundY).SequenceEqual(gem), $"The cell changed at column {column} does not show the gem as the map's gem shows it.");
        Assert.True(walk.Colours((column - 1) * 16, GroundY).SequenceEqual(beside), $"The ground cell beside the change, at column {column - 1}, no longer shows the ground's colours.");

        // The sky cell above it changed to a rock, which takes the ground's palette, the other way round.
        machine.Poke(changeAddress, 5);
        walk.Frames(3, $"changing the sky at column {column} to a rock");

        Assert.Equal(6, machine.Byte("game.change"));
        Assert.True(walk.Colours(column * 16, RockY).SequenceEqual(ground), $"The sky changed to a rock at column {column} does not show the rock's colours, the ground's.");

        walk.AwayAndBack(column, GroundY, gemTile);
        Assert.True(walk.Cell(column * 16, GroundY).SequenceEqual(gem), $"The cell changed at column {column} does not show the gem as the map's gem shows it after the camera scrolled away and back.");
        Assert.True(walk.Colours((column - 1) * 16, GroundY).SequenceEqual(beside), $"The ground cell beside the change, at column {column - 1}, no longer shows the ground's colours after the camera scrolled away and back.");
        Assert.True(walk.Colours(column * 16, RockY).SequenceEqual(ground), $"The sky changed to a rock at column {column} does not show the rock's colours, the ground's, after the camera scrolled away and back.");
    }

    // A coin, in the coins' palette, collected into a gem, whose colours take the other palette, shows the gem's colours
    // as the gem the map places shows them (#4002): at once, through the vertical blank's queue, and after the camera
    // scrolls its column out of the name tables and back, through the columns the packed camera's lead stages. The coins
    // line the bottom row, in the lower name tables, and the coin collected is the lower right quadrant of its attribute
    // byte, in the right name table; the coin beside it, in the same byte, keeps the coins' palette throughout. The
    // second case swaps the coin's and the gem's pictures, so the replacement takes the other palette.
    [Theory]
    [InlineData(6, 3)]
    [InlineData(3, 6)]
    public void A_collected_cell_shows_its_replacement_s_palette_beside_the_packed_camera_s_lead(int coinTile, int gemTile)
    {
        const int width = 64;
        const int height = 19;
        const int CoinY = (height - 1) * 16;
        const int GemY = 13 * 16;
        object Property(string name, string value) => new { name, type = "string", value };
        var directory = CollectiblePrograms.Worlds(
            TwoPaletteArt(16), 16, width, height,
            (SetTilePrograms.MapFileName, Enumerable.Range(0, width * height).Select(cell => (Column: cell % width, Row: cell / width) switch
            {
                { Row: height - 1 } => coinTile,
                { Row: GemY / 16, Column: 2 } => gemTile,
                _ => 1,
            }).ToArray(),
            [
                new { id = 0, properties = new[] { Property("name", "sky") } },
                new { id = gemTile - 1, properties = new[] { Property("name", "gem") } },
                new { id = coinTile - 1, properties = new[] { Property("kind", "Coin"), Property("collected", "gem") } },
            ]));
        const string source = """
            import RetroSharp.Portable2D;

            enum TileKind { None, Coin }

            SceneAsset Level = Scene.Load("settile.tmj");

            struct Target : ICameraTarget
            {
                i16 x;
                i16 y;

                pure i16 X() => x;
                pure i16 Y() => y;
            }

            struct PaletteGame : IGame
            {
                Target target;
                i16 collectX;
                u8 collect;

                void Start()
                {
                    target.x = 16;
                    target.y = 300;
                    Camera.Follow(target);
                }

                void Draw() { }

                void Update()
                {
                    if (Input.IsDown(Button.Right) && target.x < 1000)
                    {
                        target.x += 2;
                    }

                    if (Input.IsDown(Button.Left) && target.x > 16)
                    {
                        target.x -= 2;
                    }

                    if (collect == 1 && Scene.Collect(collectX + 4, 292, 8, 8, TileKind.Coin) != 0)
                    {
                        collect = 2;
                    }
                }
            }

            void Main()
            {
                PaletteGame game;
                Game.Run(ref game);
            }
            """;
        var build = Compile(source, directory);
        Assert.True(build.Report.CodeSymbols.ContainsKey("nes_collect_patch_slots") && build.Report.CodeSymbols.ContainsKey("nes_packed_lead_fill"),
            "The scene no longer streams through the packed camera's lead; the test does not exercise it.");
        var walk = new PaletteWalk(new Machine(build));
        var machine = walk.Machine;
        walk.Frames(60, "standing");
        var gem = walk.Cell(32, GemY);
        var gemShownTile = machine.ShownTile(4, GemY / 8);

        walk.Walk("right", x => x >= 400);
        var column = walk.RightCellAhead();
        var coin = walk.Colours(column * 16, CoinY);
        Assert.False(coin.SequenceEqual(gem.Distinct().Order()), "The coin already shows the gem's colours; the test cannot see the palette change.");
        var collectX = build.Report.UserVariables.Single(variable => variable.Name == "game.collectX").Address;
        machine.Poke(collectX, column * 16 & 0xFF);
        machine.Poke(collectX + 1, column * 16 >> 8);
        machine.Poke(build.Report.UserVariables.Single(variable => variable.Name == "game.collect").Address, 1);
        walk.Frames(3, $"collecting column {column}");

        Assert.Equal(2, machine.Byte("game.collect"));
        Assert.True(walk.Cell(column * 16, CoinY).SequenceEqual(gem), $"The coin collected at column {column} does not show the gem as the map's gem shows it.");
        Assert.True(walk.Colours((column - 1) * 16, CoinY).SequenceEqual(coin), $"The coin beside the collected one, at column {column - 1}, no longer shows the coins' colours.");

        walk.AwayAndBack(column, CoinY, gemShownTile);
        Assert.True(walk.Cell(column * 16, CoinY).SequenceEqual(gem), $"The coin collected at column {column} does not show the gem as the map's gem shows it after the camera scrolled away and back.");
        Assert.True(walk.Colours((column - 1) * 16, CoinY).SequenceEqual(coin), $"The coin beside the collected one, at column {column - 1}, no longer shows the coins' colours after the camera scrolled away and back.");
    }

    // On an odd-width repeating packed scene (35 tiles = 70 columns, 70 % 4 == 2), authored column 34 (scene cols 68-69)
    // and wrapped authored column 0 (scene cols 0-1 at linear cols 70-71) share one 4-column ring attribute block across
    // the wrap seam. Multi-palette Scene.SetTile and Scene.Collect must stage each half into its ring quadrant without
    // corrupting the neighbouring half (#1563, #4035).
    [Fact]
    public void Multi_palette_settile_and_collect_keep_quadrant_palettes_across_an_odd_width_repeating_seam()
    {
        const int width = 35; // 70 hardware columns: packed, > 64, width % 4 == 2
        const int height = 14;
        const int RowY = (height - 1) * 16;
        const int GemY = 4 * 16;
        object Property(string name, string value) => new { name, type = "string", value };
        var directory = CollectiblePrograms.Worlds(
            TwoPaletteArt(16), 16, width, height,
            (SetTilePrograms.MapFileName, Enumerable.Range(0, width * height).Select(cell => (Column: cell % width, Row: cell / width) switch
            {
                { Row: height - 1, Column: 0 } => 4,          // ground -> changed to gem (right half of seam ring block)
                { Row: height - 1, Column: width - 1 } => 5,  // coin -> collected into gem (left half of seam ring block)
                { Row: height - 1, Column: 1 } => 4,          // ground neighbour (must keep ground palette!)
                { Row: GemY / 16, Column: 2 } => 3,           // reference gem
                _ => 1,
            }).ToArray(),
            [
                new { id = 0, properties = new[] { Property("name", "sky") } },
                new { id = 2, properties = new[] { Property("name", "gem") } },
                new { id = 3, properties = new[] { Property("name", "ground") } },
                new { id = 4, properties = new[] { Property("kind", "Coin"), Property("collected", "gem") } },
            ]));
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Level = Scene.Load("settile.tmj");

            enum TileKind { None, Coin }

            void Main()
            {
                Video.Init();
                Scene.RepeatHorizontally(Level);
                Camera.Init(70, 0, 28);
                i16 targetX = 0;
                u8 phase = 0;
                while (true)
                {
                    Camera.SetPosition(targetX, 0);
                    if (phase == 1 && Scene.SetTile(0, 208, "gem")) { phase = 2; }
                    if (phase == 3) { i16 taken = Scene.Collect(34 * 16, 208, 16, 16, TileKind.Coin); phase = (u8)(taken > 0 ? 4 : 5); }
                    Video.WaitVBlank();
                    Camera.Apply();
                }
            }
            """;
        var pack = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source,
            directory,
            sdkLibraryRegistry: null,
            sdkLibraryImports: null,
            sdkPluginRegistry: null).VideoProgram.RuntimeBackground.PackedMap!;
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(
            source,
            directory,
            packedWorldOverride: pack.SerializedBytes);
        Assert.Contains("nes_packed_lead_fill", build.Report.CodeSymbols.Keys);
        var walk = new PaletteWalk(new Machine(build));
        var machine = walk.Machine;
        var phaseAddress = build.Report.UserVariables.Single(v => v.Name == "phase").Address;
        var targetAddress = build.Report.UserVariables.Single(v => v.Name == "targetX").Address;
        int CameraX() => (short)(machine.Camera("X") | (machine.Camera("XHigh") << 8));
        void MoveTo(int dest)
        {
            machine.Poke(targetAddress, (byte)dest);
            machine.Poke((ushort)(targetAddress + 1), (byte)(dest >> 8));
            for (var i = 0; i < 160 && CameraX() != dest; i++)
            {
                walk.Frames(1, $"walking to {dest}");
            }

            walk.Frames(12, $"settled at {dest}");
            Assert.Equal(dest, CameraX());
        }

        walk.Frames(20, "boot");
        var gemColours = walk.Colours(32, GemY);
        var groundColours = walk.Colours(16, RowY); // col 1 ground colour
        Assert.False(gemColours.SequenceEqual(groundColours), "Gem and ground no longer differ in palette.");

        // Trigger SetTile on col 0 and Collect on col 34 while at X = 0 (col 34 is off-screen, col 0 is on-screen).
        machine.Poke(phaseAddress, 1);
        walk.Frames(10, "SetTile col 0");
        Assert.Equal(2, machine.Peek(phaseAddress));
        machine.Poke(phaseAddress, 3);
        walk.Frames(10, "Collect col 34");
        Assert.Equal(4, machine.Peek(phaseAddress));

        // Walk across the wrap seam so linear cols 68-69 (authored 34, collected -> gem), linear cols 70-71 (authored 0,
        // SetTile -> gem), and linear cols 72-73 (authored 1, unchanged ground) are all on screen at once!
        MoveTo(30 * 16);
        Assert.Equal(gemColours, walk.Colours(34 * 16, RowY));
        Assert.Equal(gemColours, walk.Colours(35 * 16, RowY));
        Assert.Equal(groundColours, walk.Colours(36 * 16, RowY));

        // Walk further right and back so the seam columns are re-prepared fresh from the packed runtime (exercising staged palettes).
        MoveTo(68 * 16);
        MoveTo(30 * 16);
        Assert.Equal(gemColours, walk.Colours(34 * 16, RowY));
        Assert.Equal(gemColours, walk.Colours(35 * 16, RowY));
        Assert.Equal(groundColours, walk.Colours(36 * 16, RowY));
    }

    // A walk of a palette test's camera target, whose x is game.target.x, and the 16x16 cells the screen shows.
    private sealed class PaletteWalk(Machine machine)
    {
        private int frame;

        public Machine Machine => machine;

        public void Frames(int count, string what)
        {
            for (var i = 0; i < count; i++)
            {
                machine.Frame($"frame {++frame} ({what})");
            }
        }

        // The pixels the 16x16 cell at a world pixel shows.
        public uint[] Cell(int worldX, int worldY)
        {
            var (scrollX, scrollY) = machine.ShownCamera($"frame {frame}");
            return Enumerable.Range(0, 16 * 16)
                .Select(pixel => machine.ScreenRgb((worldX + pixel % 16 - scrollX) & 511, worldY + pixel / 16 - scrollY))
                .ToArray();
        }

        // The colours a cell shows, which its palette gives: an animated cell shows two pictures of the same ones.
        public uint[] Colours(int worldX, int worldY) => Cell(worldX, worldY).Distinct().Order().ToArray();

        public void Walk(string button, Func<int, bool> until)
        {
            int TargetX() => machine.Word("game.target.x");
            machine.Held.Add(button);
            for (var i = 0; i < 900 && !until(TargetX()); i++)
            {
                machine.Frame($"frame {++frame} (walking {button})");
            }

            machine.Held.Remove(button);
            Frames(30, $"standing after walking {button}");
            Assert.True(until(TargetX()), $"Walking {button} did not take the target there: it stands at x {TargetX()}.");
        }

        // A 16x16 column on screen ahead of the camera, the right one of its attribute byte, in the right name table.
        public int RightCellAhead()
        {
            var column = (machine.Camera("TileColumn") / 2 + 6) | 1;
            Assert.True(column * 2 % 64 >= 32, $"The cell at column {column} lies in the left name table; the test does not pose the right one.");
            return column;
        }

        // Walks far right, so the name tables drop the 16x16 column, which showed `tile` at row `y`, and back to it.
        public void AwayAndBack(int column, int y, int tile)
        {
            Walk("right", x => x >= 1000);
            Assert.True(machine.ShownTile(column * 2, y / 8) != tile,
                "Far to the right the name tables still hold the cell's column, so the walk back does not stream it in again.");
            Walk("left", x => x <= 16);
            Walk("right", x => x >= 400);
        }
    }

    // The worlds of `directory`, in a copy of its own, since the worlds' directory is shared by its content, whose map
    // starts on name-table row `streamY` (its retrosharpStreamY), from its first row; `directory` itself for row 0.
    private static string StreamedFrom(int streamY, string directory)
    {
        if (streamY == 0)
        {
            return directory;
        }

        var copy = Path.Combine(Path.GetTempPath(), "retrosharp-settile", $"stream-{Guid.NewGuid():N}");
        Directory.CreateDirectory(copy);
        foreach (var file in Directory.GetFiles(directory))
        {
            File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
        }

        var map = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(copy, SetTilePrograms.MapFileName)))!;
        map["properties"] = new System.Text.Json.Nodes.JsonArray(
            new System.Text.Json.Nodes.JsonObject { ["name"] = "retrosharpStreamY", ["type"] = "int", ["value"] = streamY },
            new System.Text.Json.Nodes.JsonObject { ["name"] = "retrosharpSceneY", ["type"] = "int", ["value"] = 0 });
        File.WriteAllText(Path.Combine(copy, SetTilePrograms.MapFileName), map.ToJsonString());
        return copy;
    }

    // Tiles of `size` pixels: tile 2 takes colours 1 to 3 in stripes, tiles 3 to 5 colours 4 to 6, which need a second
    // palette; every other tile colour 0, the backdrop.
    private static string TwoPaletteArt(int size)
    {
        (byte R, byte G, byte B)?[] colours = [(0, 0, 0), (252, 252, 252), (248, 56, 0), (0, 120, 248), (0, 168, 0), (248, 184, 0), (216, 0, 204)];
        var art = Path.Combine(Path.GetTempPath(), "retrosharp-settile", $"palettes-{size}-{Guid.NewGuid():N}.png");
        Directory.CreateDirectory(Path.GetDirectoryName(art)!);
        TestPng.Write(art, 7 * size, size, (x, y) => colours[(x / size) switch { 2 => 1 + (x + y) % 3, 3 => 4 + (x + y) % 3, 4 => 4 + (x + y + 1) % 3, 5 => 4 + (x + y + 2) % 3, _ => 0 }]);
        return art;
    }

    // An animated tile Scene.SetTile draws animates through CHR banks, whose fixed tiles leave a scene 186 tiles of its
    // own; the tiles Scene.SetTile draws, which no cell places, load among them, and the error that they pass them names
    // them (#3332).
    [Fact]
    public void Tiles_set_tile_draws_count_against_the_tiles_a_scene_animated_through_chr_banks_keeps()
    {
        // Tile n shows the bits of n in black and white along its top rows, so that each is a pattern of its own.
        var art = Path.Combine(Path.GetTempPath(), "retrosharp-settile", $"bits-{Guid.NewGuid():N}.png");
        Directory.CreateDirectory(Path.GetDirectoryName(art)!);
        TestPng.Write(art, 200 * 8, 8, (x, y) =>
        {
            var bit = y switch { 0 => x % 8, 1 => 8 + (x % 8), _ => -1 };
            byte gray = bit >= 0 && ((x / 8) >> bit & 1) != 0 ? (byte)0 : (byte)255;
            return (gray, gray, gray);
        });
        object[] tiles =
        [
            new { id = 195, properties = new[] { new { name = "name", type = "string", value = "lamp" } }, animation = new[] { new { tileid = 195, duration = 250 }, new { tileid = 196, duration = 250 } } },
            .. Enumerable.Range(181, 6).Select(tile => new { id = tile, properties = new[] { new { name = "name", type = "string", value = $"t{tile}" } } }),
        ];
        // The map places tiles 1 to 180, the 6 tiles before them the NES's own.
        var directory = CollectiblePrograms.Worlds(art, 8, 32, 8, (SetTilePrograms.MapFileName, Enumerable.Range(0, 32 * 8).Select(cell => (cell % 180) + 1 + 1).ToArray(), tiles));
        string Source(string calls) => $$"""
            void Main()
            {
                Scene.Load("settile.tmj");
                bool set = Scene.SetTile(8, 8, "lamp");
                {{calls}}
                while (true) { }
            }
            """;

        Compile(Source(""), directory);
        var error = Assert.ThrowsAny<Exception>(() => Compile(Source(string.Concat(Enumerable.Range(181, 6).Select(tile => $"set = Scene.SetTile(8, 8, \"t{tile}\");\n"))), directory));

        Assert.Contains("Tiled map 'settile.tmj' needs more than the 186 background tiles the NES numbers for a scene that animates through CHR banks. Tiles 'lamp', 't181', 't182', 't183', 't184', 't185', 't186', which Scene.SetTile draws, load in each scene whose tilesets name them", error.Message, StringComparison.Ordinal);
    }

    // The CHR banks animate a tile through 2, 4 or 8 frames; here the pressed switch Scene.SetTile draws takes three, and
    // the refusal names it (#3332).
    [Fact]
    public void An_animated_tile_of_three_frames_is_refused_by_name()
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(TileSwitchesSampleScenario.SampleDirectory)))!;
        var (source, directory, _) = TileSwitchesSampleScenario.Variant(repository, width: 32, reactivates: true, animatedGround: false);
        var tileset = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "assets", "tilesets", "switches.tsj")))!;
        tileset["tiles"]![4]!["animation"] = new System.Text.Json.Nodes.JsonArray(
            new System.Text.Json.Nodes.JsonObject { ["tileid"] = 4, ["duration"] = 250 },
            new System.Text.Json.Nodes.JsonObject { ["tileid"] = 3, ["duration"] = 250 },
            new System.Text.Json.Nodes.JsonObject { ["tileid"] = 0, ["duration"] = 250 });
        File.WriteAllText(Path.Combine(directory, "assets", "tilesets", "switches.tsj"), tileset.ToJsonString());
        var error = Assert.ThrowsAny<Exception>(() => Compile(source, directory));
        Assert.Contains("Tiled map 'level.tmj' animates tile 4 of tileset 'switches' through 3 frames; the NES animates a scene through CHR banks with a power of two of frames to a tile, so give the animation 2 or 4 frames.", error.Message, StringComparison.Ordinal);
    }

    // The NES queue redraws four 8x8 tiles a vertical blank.
    [Theory]
    [InlineData(16, 32, "Scene.SetTile draws tiles of 16x32 pixels, 8 NES tiles to redraw in one vertical blank; it redraws at most 4, so draw the scene with tiles of at most 16x16 pixels.")]
    public void Tiles_larger_than_a_vertical_blank_redraws_are_refused(int width, int height, string message)
    {
        var rgba = new byte[width * 3 * height * 4];
        for (var pixel = 0; pixel < width * 3 * height; pixel++)
        {
            rgba[pixel * 4 + 3] = 255;
            rgba[pixel * 4] = (byte)(pixel % (width * 3) / width * 100);
        }

        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-settile", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "tiles.png"), TestPng.EncodeRgba(width * 3, height, rgba));
        File.WriteAllText(Path.Combine(directory, SetTilePrograms.MapFileName), System.Text.Json.JsonSerializer.Serialize(new
        {
            type = "map",
            version = "1.10",
            orientation = "orthogonal",
            renderorder = "right-down",
            infinite = false,
            width = 4,
            height = 2,
            tilewidth = width,
            tileheight = height,
            properties = new[] { new { name = "retrosharpStreamY", type = "int", value = 0 } },
            tilesets = new[] { new { firstgid = 1, name = "tiles", tilewidth = width, tileheight = height, tilecount = 3, columns = 3, image = "tiles.png", imagewidth = width * 3, imageheight = height, tiles = new[] { Tile(0, ("name", "sky")), Tile(1, ("name", "wall")) } } },
            layers = new[] { new { id = 1, name = "scene", type = "tilelayer", width = 4, height = 2, x = 0, y = 0, opacity = 1, visible = true, data = new[] { 1, 2, 1, 1, 1, 1, 1, 1 } } },
        }));
        var error = Assert.ThrowsAny<Exception>(() => Compile("void Main() { Scene.Load(\"settile.tmj\"); bool set = Scene.SetTile(0, 0, \"wall\"); while (true) { } }", directory));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    private static object Tile(int id, params (string Name, string Value)[] properties) =>
        new { id, properties = properties.Select(property => new { name = property.Name, type = "string", value = property.Value }).ToArray() };

    public static TheoryData<string> RedrawCases => WorldRedrawConformanceCases.Names;

    // What Scene.SetTile and Scene.Collect do not redraw is refused as on every other target, and what the NES redraws though another target does not builds.
    [Theory]
    [MemberData(nameof(RedrawCases))]
    public void What_the_nes_does_not_redraw_is_refused_alike_and_what_it_redraws_builds(string name) =>
        WorldRedrawConformanceCases.Assert(WorldRedrawConformanceCases.Named(name), "NES", (source, directory) => Compile(source, directory));

    [Fact]
    public void A_constant_row_of_the_partial_last_grid_row_of_32x32_tiles_builds_in_setup_and_at_run_time()
    {
        // The NES shows 30 rows: 8 rows of 32x32 tiles, the last one half.
        var source = """
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                Scene.Load("level.tmj");
                Tilemap.Set(1, 7, 2);
                u8 tile = 3;
                Tilemap.Set(2, 7, tile);
                while (true) { Video.WaitVBlank(); }
            }
            """;

        Assert.True(Compile(source, RuntimeTilemapSetCases.LargestTilesDirectory).Rom.Length > 0);
    }

    // In a scene of 16x16 tiles the grid has 16 columns (#2373): a constant x of 16 is past it, though the screen has 32.
    [Theory]
    [InlineData(15, null)]
    [InlineData(16, "'Tilemap.Set' argument 1 must be between 0 and 15 on NES.")]
    public void A_constant_column_past_the_grid_of_larger_tiles_fails_the_build(int column, string? message)
    {
        var directory = CollectiblePrograms.Worlds("collectibles", 16, 16, 15, (CollectiblePrograms.MapFileName, Enumerable.Repeat(1, 16 * 15).ToArray(), null));
        var source = $$"""
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                Scene.Load("{{CollectiblePrograms.MapFileName}}");
                u8 tile = 1;
                Tilemap.Set({{column}}, 0, tile);
                while (true) { Video.WaitVBlank(); }
            }
            """;

        if (message is null)
        {
            Assert.True(Compile(source, directory).Rom.Length > 0);
            return;
        }

        var error = DiagnosticAssert.ThrowsAt(() => Compile(source, directory), DiagnosticCodes.SdkArgumentOutOfRange, "16");
        Assert.Equal(message, error.Message);
    }

    // A column a camera streams is prepared in RAM and takes its changed cells from the change list (#4714, #4717), so
    // what a vertical blank's writes beside the column once bounded builds: four Coins of 16x16 in one column of a
    // program that sets tiles, all the collected tiles a column's list holds, where two left no room for the changed
    // ones (#3712), and four remembered cells in one column, one more than a column redrew. With a ground that
    // animates through CHR banks the packed camera streams the scene, and without it the plain one.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_streamed_column_has_no_build_limit_for_its_changed_cells(bool packed, bool remembered)
    {
        object Property(string name, string value) => new { name, type = "string", value };
        object marked = remembered
            ? new { id = 2, properties = new[] { new { name = "remembered", type = "bool", value = true } } }
            : new { id = 2, properties = new[] { Property("kind", "Coin"), Property("collected", "sky") } };
        object ground = packed
            ? new { id = 1, properties = new[] { Property("retrosharpCollision", "Solid") }, animation = new[] { new { tileid = 1, duration = 250 }, new { tileid = 0, duration = 250 } } }
            : new { id = 1, properties = new[] { Property("retrosharpCollision", "Solid") } };
        var directory = CollectiblePrograms.Worlds(
            "collectibles", 16, 48, 15,
            (CollectiblePrograms.MapFileName, Enumerable.Range(0, 48 * 15).Select(cell => (Column: cell % 48, Row: cell / 48) switch
            {
                { Row: 14 } => 2,
                { Column: 3, Row: < 4 } => 3,
                _ => 1,
            }).ToArray(),
            [new { id = 0, properties = new[] { Property("name", "sky") } }, ground, marked]));

        var build = Compile(WorldRedrawConformanceCases.CollectAndSetTileUnderCamera, directory);

        Assert.True(build.Report.CodeSymbols.ContainsKey("nes_collect_patch_slots") == packed,
            $"The scene no longer streams through the {(packed ? "packed" : "plain")} camera; the test does not exercise it.");
    }

    public static TheoryData<string> RuntimeSetCases => RuntimeTilemapSetCases.NesNames;

    // Tilemap.Set with run-time arguments waits for the frame boundary, as on every other target (#1806).
    [Theory]
    [MemberData(nameof(RuntimeSetCases))]
    public void A_runtime_tilemap_set_is_written_at_the_frame_boundary_as_on_every_target(string name) =>
        RuntimeTilemapSetCases.Assert(name, new Machine(Compile(RuntimeTilemapSetCases.Source(name, NesTarget.Capabilities.TilemapQueueCapacity), RuntimeTilemapSetCases.Directory(name))));

    // Run-time prints of the 256 cells the NES keeps at most, 8 rows of 32, which its frame boundaries write over 32
    // frames; then, once they are all written, a print to the first kept cell and one to the last shows on the next
    // frame, the walk going past the last to the first, while the game steps on every frame (#3263).
    [Fact]
    public void A_print_after_256_kept_cells_are_written_shows_on_the_next_frame()
    {
        var rows = string.Concat(Enumerable.Range(0, 8).Select(row => $"Text.Print(Ui, 0, {row}, \"ABCDEFGHIJKLMNOPQRSTUVWXYZ!?ABCD\");"));
        var machine = new Machine(Compile(
            $$"""
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");

            void Main()
            {
                Video.Init();
                u8 steps = 0;
                while (true)
                {
                    if (steps == 10) { {{rows}} }
                    if (steps == 60) { Text.Print(Ui, 0, 0, "Z"); Text.Print(Ui, 31, 7, "Z"); }
                    steps += 1;
                    Video.WaitVBlank();
                }
            }
            """,
            TestRepository.Path("samples/text-print/assets/fonts")));
        for (var frame = 0; machine.Byte("steps") <= 60; frame++)
        {
            Assert.True(frame < 120, "the program took more than 120 frames to print at its step 60.");
            machine.Frame($"frame {frame}");
        }

        var z = machine.ShownTile(25, 0);
        Assert.NotEqual(z, machine.ShownTile(0, 0));
        Assert.NotEqual(z, machine.ShownTile(31, 7));
        machine.Frame("the frame after the prints");
        machine.Frame("the next frame");

        Assert.Equal((z, z, 63), (machine.ShownTile(0, 0), machine.ShownTile(31, 7), machine.Byte("steps")));
    }

    // A glyph of black, gray, red and one pixel of dark gray at its top-left corner has one color more than the three
    // entries palette 0 leaves beside the white backdrop: the dark gray, the least used, shows as the nearest color the
    // palette holds, the gray of the stripe below it, not the black beside it (#3253).
    [Fact]
    public void A_glyph_color_the_palette_has_no_room_for_shows_as_the_nearest_kept_color()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-font-colors-").FullName;
        TestPng.Write(Path.Combine(directory, "font.png"), 8, 8, (x, y) => (x, y) switch
        {
            (0, 0) => ((byte R, byte G, byte B)?)((byte)0x75, (byte)0x75, (byte)0x75),
            (_, < 3) => ((byte)0, (byte)0, (byte)0),
            (_, < 6) => ((byte)0xAA, (byte)0xAA, (byte)0xAA),
            _ => ((byte)0xD8, (byte)0x28, (byte)0),
        });
        var machine = new Machine(Compile(
            """
            FontAsset Ui = Font.Asset("font.png", "A");
            void Main() { Video.Init(); Text.Print(Ui, 2, 2, "A"); while (true) { Video.WaitVBlank(); } }
            """,
            directory));
        for (var frame = 0; frame < 30; frame++)
        {
            machine.Frame($"frame {frame}");
        }

        Assert.Equal(machine.ScreenPixel(16, 19), machine.ScreenPixel(16, 16));
        Assert.NotEqual(machine.ScreenPixel(16, 19), machine.ScreenPixel(17, 16));
    }

    // A run-time cell in the attribute table's rows or past the name table is dropped, and a column past 31 wraps in
    // its row (#1806): the name tables and their attributes hold what the same loop leaves without those cells.
    [Fact]
    public void Runtime_cells_outside_the_name_table_stay_out_of_the_attributes_and_the_next_name_table()
    {
        static string Program(string outside) => $$"""
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                u8 y = 30;
                u8 x = 33;
                while (true)
                {
                    Video.WaitVBlank();
                    {{outside}}
                    y += 1;
                    if (y > 70) { y = 30; }
                    Tilemap.Set(x, 4, 1);
                }
            }
            """;
        int[] Run(string outside)
        {
            var machine = new Machine(Compile(Program(outside), directory: null));
            for (var frame = 0; frame < 50; frame++)
            {
                machine.Frame($"frame {frame}");
            }

            Assert.Equal(1, machine.ShownTile(1, 4));
            return Enumerable.Range(0x2000, 0x1000).Select(machine.PpuVram).ToArray();
        }

        Assert.Equal(Run("Tilemap.Set(3, 4, 0);"), Run("Tilemap.Set(3, y, 7);"));
        Assert.Equal(Run("Tilemap.Set(x, 2, 1);"), Run("Tilemap.Set(tile: 1, x: x, y: 2);"));
    }

    private static NesRomBuildResult Compile(string source, string? directory) =>
        ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);

    // The machine powers on with its RAM full of $99, as a NES's RAM holds whatever it powers on with, so a program that
    // reads state it never wrote fails here (#3270): a queued tilemap write or a changed text cell read from that fill
    // lands in the name table, where the frame's checks see it. It shows its first frame before a test reads its
    // variables, which hold the fill until boot clears the RAM in that frame.
    private sealed class Machine : TileChangeMachine
    {
        private readonly NesTestCpu cpu;
        private readonly Dictionary<string, ushort> variables;
        private int checkedPpuWrites;
        private int checkedOamWrites;

        // The scene row the name tables' row 0 shows: the start above a scene shorter than the playfield where the image
        // holds it (#3666), else 0.
        private readonly int imageStartRow;

        private readonly NesRomBuildReport report;

        public Machine(NesRomBuildResult build)
        {
            report = build.Report;
            imageStartRow = build.Report.ImageStartRow;
            cpu = new NesTestCpu(build.Rom);
            cpu.FillRamAtPowerOn(0x99);
            variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
            Frame("power-on");
        }

        public override int RingColumns => 64;

        public override int TilemapQueueCapacity => NesTarget.Capabilities.TilemapQueueCapacity;

        public override (int Columns, int Rows) ScreenCells => (32, 30);

        // Row 29 may fall in the bottom overscan a television crops, so the HUD ends on row 28 (#3477).
        public override int HudBottom => 28;

        public void Poke(int address, int value) => cpu.SetRam((ushort)address, (byte)value);

        public int Peek(int address) => cpu.Ram((ushort)address);

        /// <summary>A byte of the camera's state, by its field name.</summary>
        public int Camera(string field) => cpu.Ram(report.RamAddress($"camera.{field}"));

        public int PpuVram(int address) => cpu.PpuVram((ushort)address);

        public override ISet<string> Held => cpu.Held;

        public override int Byte(string variable) => cpu.Ram(variables[variable]);

        public override int Word(string variable) => (short)(cpu.Ram(variables[variable]) | cpu.Ram((ushort)(variables[variable] + 1)) << 8);

        // World column c lives in ring column c mod 64 of the two horizontal name tables, its rows from the
        // band's stream row, here the top, or below it where the image shows the scene from its camera's start.
        public override int ShownTile(int column, int row) =>
            cpu.PpuVram((ushort)(0x2000 + ((column & 32) != 0 ? 0x400 : 0) + (row - imageStartRow) * 32 + (column & 31)));

        public override uint ScreenPixel(int x, int y) => cpu.BackgroundColor(x, y);

        public override bool ShowsPicture => cpu.RenderingEnabled;

        // The picture's first line's scroll, in the name tables, which hold the world from their top-left corner, or
        // from the row its image starts at.
        public override (int X, int Y) ShownCamera(string context) => (cpu.ShownScroll(0).X, cpu.ShownScroll(0).Y + (imageStartRow * 8));

        // The audio player's count of its music updates, none in a program that plays no audio.
        public override int MusicServices =>
            LibraryRamLookup.TryAddress(report.Libraries.RamSymbols, "audio.TickCount", out var tickCount) ? cpu.Ram(tickCount) : 0;

        public override uint ScreenRgb(int x, int y) => (uint)NesPalette.Rgb((byte)cpu.BackgroundColor(x, y)).Key;

        // Runs to the end of the next frame's picture, line 240, so the picture is the one it drew, a split's too (#1226).
        public override void Frame(string context)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            cpu.RunUntilScanline(240);
            Assert.True(cpu.ResetCount == 1, $"{context}: the game reset.");
            var unsafeWrites = cpu.PpuWrites.Skip(checkedPpuWrites)
                .Where(cpu.IsUnsafe)
                .ToArray();
            Assert.True(unsafeWrites.Length == 0, $"{context}: a PPU write reached the picture while it was drawn: {string.Join(", ", unsafeWrites.Take(4))}.");
            Assert.False(cpu.OamWrites.Skip(checkedOamWrites).Any(cpu.IsUnsafe),
                $"{context}: an OAM write reached the picture while it was drawn.");
            checkedPpuWrites = cpu.PpuWrites.Count;
            checkedOamWrites = cpu.OamWrites.Count;
        }
    }
}
