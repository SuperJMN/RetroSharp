namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Scene.SetTile on the Game Boy (#1502): samples/tile-switches as <see cref="TileSwitchesSampleScenario"/> plays it;
/// the values every target leaves (<see cref="SetTilePrograms"/>), over one world, beside collectibles and over two
/// worlds it activates in turn; the redraw queue; and the capacity report.
/// </summary>
[LongRunning]
public sealed class SetTileTests
{
    public static TheoryData<string> Cases => SetTilePrograms.Names;

    [Fact]
    public void A_default_writes_the_parameter_and_neither_local_of_the_caller()
    {
        const string source = """
            import RetroSharp.Portable2D;
            inline [resource("tilemap_set")] void Paint(i16 column = 1, i16 row = (column = column + 1), i16 tile = 3) { }
            void Main()
            {
                Video.Init();
                i16 column = 8;
                i16 i = 1;
                Paint(column: i);
                Paint(column: 3, tile: 5);
                while (true) { Video.WaitVBlank(); }
            }
            """;
        var build = Compile(source, null);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        cpu.RunFrames(4);
        Assert.Equal(8, cpu.Wram(build.Report.UserVariables.Single(variable => variable.Name == "column").Address));
        Assert.Equal(1, cpu.Wram(build.Report.UserVariables.Single(variable => variable.Name == "i").Address));
        Assert.Equal(3, cpu.Vram(0x9842));
        Assert.Equal(5, cpu.Vram(0x9884));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    [Fact]
    public void Runtime_resource_defaults_read_the_written_argument_once()
    {
        const string source = """
            import RetroSharp.Portable2D;
            static class Counter {
                static u8 calls;
                static u8 Next() { calls += 1; return calls; }
            }
            inline [resource("tilemap_set")] void Paint(i16 column = 1, i16 row = column + 1, i16 tile = 3) { }
            void Main()
            {
                Video.Init();
                Paint(tile: 3);
                Paint(tile: 5, column: Counter.Next() + 2);
                u8 calls = Counter.calls;
                while (true) { Video.WaitVBlank(); }
            }
            """;
        var build = Compile(source, null);
        var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        cpu.RunFrames(4);
        Assert.Equal(1, cpu.Wram(build.Report.UserVariables.Single(variable => variable.Name == "calls").Address));
        Assert.Equal(3, cpu.Vram(0x9841));
        Assert.Equal(5, cpu.Vram(0x9883));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
    }

    [Fact]
    public void A_switch_opens_the_gate_which_stays_open_while_the_camera_scrolls_and_closes_with_the_level()
    {
        var directory = TestRepository.Directory(TileSwitchesSampleScenario.SampleDirectory);
        var build = Compile(File.ReadAllText(Path.Combine(directory, TileSwitchesSampleScenario.SourcePath)), directory);
        TileSwitchesSampleScenario.Run(new Machine(build));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_gate_stays_open_while_the_camera_streams_a_wide_world(bool animatedGround)
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(TileSwitchesSampleScenario.SampleDirectory)))!;
        var (source, directory, lastX) = TileSwitchesSampleScenario.Variant(repository, width: 48, reactivates: false, animatedGround);
        var build = Compile(source, directory);
        Assert.True(
            build.Report.CodeSymbols.Any(symbol => symbol.Name == GameBoyWorldPackRuntimeEmitter.WorldPackPrepareEdgeLabel) == animatedGround,
            animatedGround
                ? "The scene with an animated ground is no longer streamed by the packed camera, so the test does not exercise it."
                : "The plain wide scene is streamed by the packed camera, so the test no longer exercises the plain one.");
        TileSwitchesSampleScenario.Run(new Machine(build), lastX, reactivates: false);
    }

    // A program that sets tiles pays a count test on each box query while no change is kept, and a test of the rows
    // the changes cover while some are, none on the box's rows (#3933). The baseline is the same query in a program
    // without Scene.SetTile; the bounds hold the count test with its jump past the change path, 36 T-cycles, and the
    // rows test, under 150, with headroom.
    // Each probe's packed collision read first waits out a vertical blank, and the test CPU's LY follows the instruction
    // count, so one of the four probes may land in it in either program: up to 136 more T-cycles in that span.
    [Fact]
    public void A_box_query_costs_a_count_test_while_no_change_is_kept_and_a_rows_test_while_none_is_on_its_rows()
    {
        var with = GameBoyCodegenRun.Run(Compile(SetTilePrograms.CostProgram, SetTilePrograms.ValueWorldDirectory));
        var without = GameBoyCodegenRun.Run(Compile(SetTilePrograms.CostBaseline, SetTilePrograms.ValueWorldDirectory));
        with.AssertValues("far=1 near=1");
        var baseline = without.SpanCycles(1);
        with.AssertSpanWithin(baseline + 200, "a 16x16 Scene.AabbTiles with no change kept", from: 1);
        with.AssertSpanWithin(baseline + 300, "a 16x16 Scene.AabbTiles with a change kept off its rows", from: 3);
    }

    [Fact]
    public void Two_worlds_without_queries_build_and_change_tiles() =>
        GameBoyCodegenRun.Run(Compile(SetTilePrograms.TwoWorldsWithoutQueriesProgram, SetTilePrograms.TwoWorldDirectory), maxInstructions: 50_000_000, displayTimed: true)
            .AssertValues(SetTilePrograms.TwoWorldsWithoutQueriesValues);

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

    // The packed camera builds a column and a row in WRAM before the vertical blank and writes their changed cells into
    // them there, so neither refuses a change for the changed cells it already holds (#4712).
    [Fact]
    public void A_column_and_a_row_the_packed_camera_streams_take_every_changed_cell_they_hold()
    {
        var build = Compile(SetTilePrograms.CrowdedEdgesGame, SetTilePrograms.CrowdedEdgesWorldsDirectory);
        Assert.True(
            build.Report.CodeSymbols.Any(symbol => symbol.Name == GameBoyWorldPackRuntimeEmitter.WorldPackPrepareEdgeLabel)
                && build.Report.CodeSymbols.Any(symbol => symbol.Name == Z80FamilyRowLists.ListLabel),
            "The packed camera no longer streams the columns and rows of the activated worlds, so the test does not exercise it.");
        SetTilePrograms.AssertCrowdedEdges(new Machine(build));
    }

    // The plain camera stages a column and a row it queued in WRAM too, in a program that changes tiles, with their
    // changed cells, and its vertical blank copies them (#4716): over a scene the screen shows once, over one that
    // repeats, whose rows it reads round the scene's width, and with the map in a switchable bank. It stages each edge
    // in the 32 bytes of its slot and writes nothing past the two slots.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void A_column_and_a_row_the_plain_camera_streams_take_every_changed_cell_they_hold(bool repeats, bool banked)
    {
        const string activate = "Scene.Activate(Level);";
        Assert.Contains(activate, SetTilePrograms.CrowdedEdgesGame, StringComparison.Ordinal);
        var source = repeats ? SetTilePrograms.CrowdedEdgesGame.Replace(activate, activate + " Scene.RepeatHorizontally(Level);", StringComparison.Ordinal) : SetTilePrograms.CrowdedEdgesGame;
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            SetTilePrograms.CrowdedEdgesNarrowWorldsDirectory,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            programCapacity: banked ? GameBoyBankCrossing.DataBanks : null);
        Assert.True(
            build.Report.CodeSymbols.All(symbol => symbol.Name != GameBoyWorldPackRuntimeEmitter.WorldPackPrepareEdgeLabel)
                && build.Report.CodeSymbols.Any(symbol => symbol.Name == Portable2DGameBoyCamera.CommitLabel)
                && build.Report.CodeSymbols.Any(symbol => symbol.Name == Z80FamilyRowLists.ListLabel),
            "The plain camera no longer streams the columns and rows of the activated worlds, so the test does not exercise it.");
        if (banked)
        {
            GameBoyBankCrossing.AssertDataBankedApartFromProgram(build, "read-only:map_data");
        }

        var machine = new Machine(build);
        Assert.DoesNotContain(build.Report.LibraryRam, block => block.Name == "world_pack_staging");
        Assert.Equal(84, build.RamBlock("camera_staged_edges").Bytes);

        SetTilePrograms.AssertCrowdedEdges(machine);

        // The rows the camera streamed in on its way down show whole: the ground, the scene's last row of 16x16, in
        // every column the screen shows, which the row above, the sky and the changed cells, does not look like.
        string Cell(int column, int row) => string.Join(
            ",",
            new[] { (0, 0), (1, 0), (0, 1), (1, 1) }.Select(tile => machine.ShownTile(column * 2 + tile.Item1, row * 2 + tile.Item2)));
        Assert.NotEqual(Cell(0, 13), Cell(0, 14));
        Assert.Equal(Enumerable.Repeat(Cell(0, 14), 10), Enumerable.Range(0, 10).Select(column => Cell(column, 14)));
    }

    // The vertical blank only copies a staged edge, so its LY guard admits it later than it admitted an edge streamed
    // from the map with its list after it, which a column of this scene's 19 rows fitted from line 146 at the latest:
    // each time a commit reads LY to check its room, the test makes that read fall on the last cycle of a line of the
    // vertical blank, each in turn. No tile reaches VRAM while the LCD draws (the machine checks every frame), the
    // crowded column and row still show every changed cell, and a column read on line 149 and a row read on line 150
    // are written in that vertical blank.
    [Fact]
    public void A_staged_edge_s_commit_read_at_the_end_of_any_vertical_blank_line_writes_no_tile_while_the_lcd_draws()
    {
        const int frameCycles = 154 * 456;
        const int columnLine = 149;
        const int rowLine = 150;
        var build = Compile(SetTilePrograms.CrowdedEdgesGame, SetTilePrograms.CrowdedEdgesNarrowWorldsDirectory);
        // EmitRequireVBlankRoom's LDH A,(LY), SUB n, CP n and JP NC lie just before each room label.
        var guards = build.Report.CodeSymbols
            .Where(symbol => symbol.Name.StartsWith("transfer_vblank_room", StringComparison.Ordinal))
            .Select(symbol => symbol.Address - 9)
            .ToHashSet();
        var machine = new Machine(build);
        var cpu = machine.Cpu;
        var reads = new List<(long Cycle, int Line, bool Row)>();
        cpu.OnStep = step =>
        {
            if (!guards.Contains(step.ProgramCounter))
            {
                return;
            }

            // LDH A,(LY) reads LY at its end, 12 cycles on. The camera streams columns until the game's last phase.
            var line = 144 + reads.Count % 10;
            var read = (line + 1) * 456L - 1;
            cpu.Idle(((read - 12 - step.Cycle % frameCycles) % frameCycles + frameCycles) % frameCycles);
            reads.Add((cpu.Cycles + 12, line, machine.Byte("game.phase") == 2));
        };

        SetTilePrograms.AssertCrowdedEdges(machine);

        var tilemapWrites = cpu.VramWrites.Where(write => write.Address >= 0x9800).Select(write => write.Cycles).ToArray();
        var admitted = reads.Where(read => tilemapWrites.Any(cycle => cycle > read.Cycle && cycle < (read.Cycle / frameCycles + 1) * frameCycles)).ToArray();
        Assert.True(
            admitted.Any(read => !read.Row && read.Line == columnLine),
            $"Column commits read on lines {string.Join(", ", admitted.Where(read => !read.Row).Select(read => read.Line).Distinct().Order())} wrote their column in that vertical blank; none read on line {columnLine} did.");
        Assert.True(
            admitted.Any(read => read.Row && read.Line == rowLine),
            $"Row commits read on lines {string.Join(", ", admitted.Where(read => read.Row).Select(read => read.Line).Distinct().Order())} wrote their row in that vertical blank; none read on line {rowLine} did.");
    }

    [Fact]
    public void A_world_no_camera_streams_takes_a_change_in_every_cell_of_a_column() =>
        SetTilePrograms.AssertUnstreamedColumn(new Machine(Compile(SetTilePrograms.UnstreamedColumnGame, SetTilePrograms.QueueWorldDirectory)));

    [Fact]
    public void Camera_queries_read_the_changed_cells_under_a_scrolled_camera() =>
        SetTilePrograms.AssertScrolledCamera(new Machine(Compile(SetTilePrograms.ScrolledCameraGame, SetTilePrograms.ColumnWorldDirectory)));

    // A queued column's edge list without room for a change's tiles refuses the change; the test poses a full list,
    // which no column fills: the list has room for a changed tile in every row a staged column holds at most.
    [Fact]
    public void A_change_finds_no_room_in_a_queued_column_whose_edge_list_is_full()
    {
        var build = Compile(SetTilePrograms.RoomGame, SetTilePrograms.ColumnWorldDirectory);
        var machine = new Machine(build);
        SetTilePrograms.AssertRoom(machine, machine.Peek, machine.Poke, build.RamAddress("collectibles.EdgeList0"), GameBoyWorldPackRuntimeEmitter.MaximumColumnPayloadTiles);
    }

    [Fact]
    public void A_kind_read_over_a_world_without_kinds_answers_none() =>
        GameBoyCodegenRun.Run(Compile(SetTilePrograms.NoKindsProgram, SetTilePrograms.QueueWorldDirectory)).AssertValues(SetTilePrograms.NoKindsValues);

    // Display-timed, so a case that waits for frames, as one that activates a world does, finishes.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_program_that_sets_tiles_leaves_its_values(string name) =>
        SetTilePrograms.Assert(SetTilePrograms.Named(name), (source, directory) => GameBoyCodegenRun.Run(Compile(source, directory), displayTimed: true));

    // Scene.TileFlagsAt, the Game Boy's own flags read, answers a changed cell's collision flags, without its kind.
    [Fact]
    public void World_tile_flags_at_reads_a_changed_cell() =>
        GameBoyCodegenRun.Run(Compile(
            """
            enum TileKind { None, Coin, Spring }

            void Main()
            {
                Scene.Load("settile.tmj");
                i16 before = Scene.TileFlagsAt(164, 20);
                bool wall = Scene.SetTile(164, 20, "wall");
                i16 after = Scene.TileFlagsAt(164, 20);
                bool spring = Scene.SetTile(172, 20, "spring");
                i16 springFlags = Scene.TileFlagsAt(172, 20);
                bool ledge = Scene.SetTile(180, 20, "ledge");
                i16 ledgeFlags = Scene.TileFlagsAt(180, 20);
                u8 done = 1;
                while (true) { }
            }
            """,
            SetTilePrograms.ValueWorldDirectory))
            .AssertValues("before=0 wall=1 after=1 spring=1 springFlags=0 ledge=1 ledgeFlags=4");

    // In a world whose collision layer gives no cell a flag (ground), Scene.TileFlagsAt still answers the flag of a
    // tile Scene.SetTile draws (#1772), as the box queries do (#1769).
    [Fact]
    public void World_tile_flags_at_reads_a_flag_only_a_changed_cell_carries() =>
        GameBoyCodegenRun.Run(Compile(
            """
            enum TileKind { None, Coin, Spring }

            void Main()
            {
                Scene.Load("settile.tmj");
                i16 ground = Scene.TileFlagsAt(0, 24);
                i16 before = Scene.TileFlagsAt(200, 8);
                bool ledge = Scene.SetTile(200, 8, "ledge");
                i16 platform = Scene.TileFlagsAt(200, 8);
                u8 done = 1;
                while (true) { }
            }
            """,
            SetTilePrograms.CollisionLayerWorldDirectory))
            .AssertValues("ground=0 before=0 ledge=1 platform=4");

    // Scene.TileFlagsAt reads byte pixels, so it reaches no tile past column 31 and reads the first columns of a world
    // wider than the 256 tiles the Game Boy's box queries are held to (#1772): its ground, to the last byte column,
    // its sky, and nothing below its last row.
    [Fact]
    public void World_tile_flags_at_reads_the_first_columns_of_a_world_wider_than_256_tiles() =>
        GameBoyCodegenRun.Run(Compile(
            """
            void Main()
            {
                Scene.Load("settile.tmj");
                u8 x = 16;
                i16 ground = Scene.TileFlagsAt(x, 56);
                i16 edge = Scene.TileFlagsAt(255, 48);
                i16 sky = Scene.TileFlagsAt(x, 8);
                i16 below = Scene.TileFlagsAt(x, 64);
                u8 done = 1;
                while (true) { }
            }
            """,
            SetTilePrograms.FarWorldDirectory))
            .AssertValues("ground=1 edge=1 sky=0 below=0");

    [Fact]
    public void Each_activation_starts_its_world_with_no_tile_changed() =>
        GameBoyCodegenRun.Run(Compile(SetTilePrograms.TwoWorldsProgram, SetTilePrograms.TwoWorldDirectory), maxInstructions: 50_000_000, displayTimed: true)
            .AssertValues(SetTilePrograms.TwoWorldValues);

    // The scenes' memory is the Portable2D plugin's, alike on every target (#3329): a remembered cell past column 255 of
    // a scene Scene.SetTile does not change builds, 64 remembered cells in all build, and more stop the build. A
    // program that changes no tile remembers only its collectibles (#3480): none of those 72 cells, which hold none, so
    // the kind of its collect, a constant, need not be read.
    [Fact]
    public void A_remembered_cell_past_column_255_builds_and_more_than_64_stop_the_build()
    {
        Compile(SetTilePrograms.RememberedLimitsProgram(7), SetTilePrograms.RememberedLimitsDirectory);
        Compile(SetTilePrograms.RememberedLimitsProgram(8, collects: true), SetTilePrograms.RememberedLimitsDirectory);

        var error = Assert.ThrowsAny<Exception>(() => Compile(SetTilePrograms.RememberedLimitsProgram(8), SetTilePrograms.RememberedLimitsDirectory));

        Assert.Contains(
            "Portable2D scene memory: the scenes' maps mark 72 remembered cells (Room0 8, Room1 8, Room2 8, Room3 8, Room4 8, Room5 8, Room6 8, Room7 8, Wide 8), "
            + "and a program remembers at most 64, one byte each of the RAM its globals share; mark fewer tiles 'remembered' in Tiled.",
            error.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void An_activation_keeps_the_remembered_cells_as_the_game_left_them() =>
        GameBoyCodegenRun.Run(Compile(SetTilePrograms.RememberedProgram, SetTilePrograms.RememberedWorldDirectory), maxInstructions: 80_000_000, displayTimed: true)
            .AssertValues(SetTilePrograms.RememberedValues);

    [Fact]
    public void An_activation_keeps_the_remembered_collectibles_taken() =>
        GameBoyCodegenRun.Run(Compile(SetTilePrograms.RememberedCollectibleProgram, SetTilePrograms.RememberedCollectibleDirectory), maxInstructions: 80_000_000, displayTimed: true)
            .AssertValues(SetTilePrograms.RememberedCollectibleValues);

    [Fact]
    public void An_activation_keeps_the_remembered_collectibles_taken_across_scenes_of_different_tile_sizes() =>
        GameBoyCodegenRun.Run(Compile(SetTilePrograms.RememberedMixedCellSizesProgram, SetTilePrograms.RememberedMixedCellSizesDirectory), maxInstructions: 80_000_000, displayTimed: true)
            .AssertValues(SetTilePrograms.RememberedMixedCellSizesValues);

    // The scenes' memory reads each Scene.Collect's kind as the member written in the call or passed down to it unchanged
    // (#3480): a constant kind, which Scene.Collect accepts, a const or a literal, stops the build of a program whose
    // scenes mark a collectible, at the first such kind, though they also mark cells that are none.
    [Theory]
    [InlineData("const i16 GemKind = 2; const i16 StarKind = 4;", "u8 gem = Scene.Collect(96, 8, 8, 8, GemKind); u8 star = Scene.Collect(224, 8, 8, 8, StarKind);", "GemKind);")]
    [InlineData("", "u8 gem = Scene.Collect(96, 8, 8, 8, 2);", "2);")]
    public void A_collect_whose_kind_is_no_member_stops_the_build_of_a_program_that_remembers_collectibles(string helpers, string collects, string kind)
    {
        var source = $$"""
            enum TileKind { None, Coin, Gem, Key, Star }

            SceneAsset First = Scene.Load("settile.tmj");
            SceneAsset Second = Scene.Load("settile-second.tmj");

            {{helpers}}

            void Main()
            {
                Video.Init();
                Scene.BeginActivate(First);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                {{collects}}
                while (true) { }
            }
            """;

        var failure = Assert.Single(Assert.ThrowsAny<CompilerDiagnosticException>(() => Compile(source, SetTilePrograms.RememberedCollectibleDirectory)).Diagnostics);

        Assert.Equal(
            ("Portable2D scene memory: the scenes' maps mark collectibles 'remembered', and the kind this Scene.Collect takes is a number, not a TileKind member written in the call or passed down to it, so the build cannot tell which remembered collectibles it takes; write the member, such as TileKind.Coin.",
                source.IndexOf(kind, StringComparison.Ordinal)),
            (failure.Message, failure.Location.Start));
    }

    // Its scenes, 8 rows high, show centred, the image drawing them from 5 rows above their first, as each activation
    // starts the camera there (#3662).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_remembered_cell_shows_as_the_game_left_it_when_its_world_comes_back(bool follows)
    {
        var build = Compile(SetTilePrograms.RememberedGame(follows), SetTilePrograms.RememberedWorldDirectory);
        SetTilePrograms.AssertOneActivationACall(build.Report.Functions);
        SetTilePrograms.AssertRemembered(new Machine(build) { ImageStartRow = -5 });
    }

    // A 16x16 tile is four tilemap writes; the queue holds eight a vertical blank.
    [Fact]
    public void Changes_past_what_one_vertical_blank_redraws_are_refused_until_the_queue_drains() =>
        SetTilePrograms.AssertQueue(new Machine(Compile(SetTilePrograms.QueueGame, SetTilePrograms.QueueWorldDirectory)) { StreamY = 5 }, changesPerFrame: 2);

    // Every place of the change list, against an independent model (#184).
    [Fact]
    public void A_change_list_keeps_replaces_refuses_and_redraws_as_its_model() =>
        SetTilePrograms.AssertList(new Machine(Compile(SetTilePrograms.ListProgram, SetTilePrograms.QueueWorldDirectory)) { StreamY = 5 });

    [Fact]
    public void A_coin_set_tile_draws_shows_and_once_collected_shows_its_collected_tile() =>
        SetTilePrograms.AssertDrop(new Machine(Compile(SetTilePrograms.DropGame, SetTilePrograms.DropWorldDirectory)) { StreamY = 5 });

    // RetroSharp.Kinematics asks Camera queries, which read the changed cells too.
    [Fact]
    public void Camera_queries_read_the_changed_cells() =>
        SetTilePrograms.AssertCamera(new Machine(Compile(SetTilePrograms.CameraGame, SetTilePrograms.QueueWorldDirectory)));

    [Fact]
    public void The_capacity_report_shows_the_tiles_world_set_tile_names_and_what_its_changes_cost()
    {
        var directory = TestRepository.Directory(TileSwitchesSampleScenario.SampleDirectory);
        var build = Compile(File.ReadAllText(Path.Combine(directory, TileSwitchesSampleScenario.SourcePath)), directory);
        var report = GameBoyCapacityReportProjection.Create(build);
        var changes = Assert.Single(report.Resources, resource => resource.Name == "tile-changes");
        Assert.Equal((2L, 32L, "tiles", "tile"), (changes.Used, changes.Capacity, changes.Unit, changes.NextUnit));
        Assert.Matches(@"^Name fewer different tiles .* names at most 32\.$", changes.Remedy);
        var tileChangesStart = build.RamBlock("tile_changes").Address;
        Assert.Contains(report.Notes, note => note.StartsWith("tile-changes counts the tiles Scene.SetTile names, of at most 32.", StringComparison.Ordinal) && note.Contains($"keeps at most 25 changes, 76 bytes of RAM with their count, from ${tileChangesStart:X4} among 89 bytes with its scratch, beside", StringComparison.Ordinal));

        var coins = TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory);
        var plain = GameBoyCapacityReportProjection.Create(Compile(File.ReadAllText(Path.Combine(coins, CollectiblesSampleScenario.SourcePath)), coins));
        Assert.DoesNotContain(plain.Resources, resource => resource.Name == "tile-changes");
    }

    // A change past 256 8x8 columns redraws its cell when the background holds that column, which here it does not:
    // the near column that shares its column's low byte keeps its ground.
    [Fact]
    public void A_change_past_256_columns_shows_on_no_near_column()
    {
        var far = SetTilePrograms.Named(SetTilePrograms.FarChange);
        var machine = new Machine(Compile(far.Source, far.World!.Value));
        for (var frame = 0; frame < 3; frame++)
        {
            machine.Frame($"frame {frame + 1}");
        }

        Assert.Equal(1, machine.Byte("far"));
        foreach (var (column, row) in new[] { (286, 6), (287, 6), (286, 7), (287, 7) })
        {
            Assert.Equal(machine.ShownTile(28, row), machine.ShownTile(column, row));
        }
    }

    // A row that streams in redraws a change past 256 8x8 columns only where its span holds that column, which here it
    // does not: the near column that shares the changed column's low byte keeps its sky.
    [Fact]
    public void A_streamed_row_shows_a_change_past_256_columns_on_no_near_column()
    {
        var machine = new Machine(Compile(SetTilePrograms.FarRowGame, SetTilePrograms.FarRowWorldDirectory));
        for (var i = 0; i < 240 && machine.Byte("game.frames") < 200; i++)
        {
            machine.Frame($"frame {i + 1}");
        }

        Assert.Equal(1, machine.Byte("game.far"));
        Assert.NotEqual(machine.ShownTile(4, 26), machine.ShownTile(4, 28)); // the rows of authored rows 13 and 14 streamed in
        foreach (var (column, row) in new[] { (6, 26), (7, 26), (6, 27), (7, 27) })
        {
            Assert.Equal(machine.ShownTile(4, row), machine.ShownTile(column, row));
        }
    }

    // A change past the first 256 8x8 columns of an activated world shows in its cell as soon as the camera that holds
    // it redraws it, and in none beside it (#1723): the redraw finds the cell's column in the camera's map by the whole
    // local column, both bytes, added to the world's origin. Over a level as tall as the screen the camera streams only
    // columns; over a taller one it streams rows too. Scene.Collect, whose queries the Game Boy keeps to worlds of 256
    // 8x8 columns, never reaches such a column. Levels 16 cells tall or more used to overflow the fixed bank (#1765);
    // at 24 the worlds' chunk directory alone would overflow it.
    [Theory]
    [InlineData(9, false)]
    [InlineData(10, true)]
    [InlineData(24, true)]
    public void A_change_past_256_columns_of_an_activated_world_shows_in_its_cell(int height, bool streamsRows)
    {
        var build = Compile(SetTilePrograms.FarActivatedGame, SetTilePrograms.FarActivatedWorldsDirectory(height));
        Assert.True(
            build.Report.CodeSymbols.Any(symbol => symbol.Name == "collect_row_list") == streamsRows,
            $"The camera {(streamsRows ? "streams no" : "streams the")} rows of a level {height} cells tall, so the test no longer exercises the redraw it names.");
        var machine = new Machine(build);
        for (var frame = 1; frame <= 1500 && machine.Byte("game.far") == 0; frame++)
        {
            machine.Frame($"frame {frame}");
        }

        Assert.True(machine.Byte("game.far") == 1, "The game did not change the far cell.");
        int[] Cell(int column, int row) =>
            [machine.ShownTile(column * 2, row * 2), machine.ShownTile(column * 2 + 1, row * 2),
             machine.ShownTile(column * 2, row * 2 + 1), machine.ShownTile(column * 2 + 1, row * 2 + 1)];
        var coin = Cell(143, 0);
        var sky = Cell(135, 2);
        Assert.False(coin.SequenceEqual(sky), "The level's coin is not told from its sky; the test cannot see the change.");
        for (var frame = 1; frame <= 2 && !Cell(136, 2).SequenceEqual(coin); frame++)
        {
            machine.Frame($"frame {frame} after the change");
        }

        Assert.True(Cell(136, 2).SequenceEqual(coin), $"The changed cell shows tiles {string.Join(", ", Cell(136, 2))} two frames after the change, not the coin's {string.Join(", ", coin)}.");
        Assert.Equal(sky, Cell(135, 2));
        Assert.Equal(sky, Cell(137, 2));
    }

    // A world that starts at background row 4 shows a cell Scene.SetTile changed in a column ahead of the camera in the
    // cell itself when the camera arrives (#1900): the edge lists fill a column with its changed cells by the rows of
    // the camera's map, which holds the rows above the world. The Game Boy keeps 8 changes, so the walk is short.
    [Fact]
    public void A_change_ahead_of_the_camera_shows_in_its_cell_over_a_world_that_starts_below_the_top()
    {
        const int streamY = 4;
        const int width = 48;
        const int height = 13;
        object Named(int id, string name) => new { id, properties = new[] { new { name = "name", type = "string", value = name } } };
        var data = Enumerable.Range(0, width * height).Select(cell => (Column: cell % width, Row: cell / width) switch
        {
            { Row: 6, Column: 28 } => 3,
            _ => 1,
        }).ToArray();
        var world = CollectiblePrograms.Worlds("collectibles", 16, width, height, (SetTilePrograms.MapFileName, data, [Named(0, "sky"), Named(1, "ground"), Named(2, "coin")]));
        var directory = TestTemp.NewDirectory("settile-offset").FullName;
        foreach (var art in Directory.GetFiles(world, "*.png"))
        {
            File.Copy(art, Path.Combine(directory, Path.GetFileName(art)));
        }

        foreach (var file in Directory.GetFiles(world, "*.tmj"))
        {
            File.WriteAllText(Path.Combine(directory, Path.GetFileName(file)), File.ReadAllText(file).Replace("\"name\":\"retrosharpStreamY\",\"type\":\"int\",\"value\":0", $"\"name\":\"retrosharpStreamY\",\"type\":\"int\",\"value\":{streamY}", StringComparison.Ordinal));
        }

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

            struct Offset : IGame
            {
                Target target;
                u8 frames;

                void Start()
                {
                    target.x = 320;
                    target.y = 16;
                    Camera.Follow(target);
                }

                void Draw() { }

                void Update()
                {
                    // From frame 11 the target walks right, 2 pixels a frame, and each frame the cells 8 pixels past the
                    // screen's right edge change: the camera has queued their column or queues it at the next step. The
                    // camera keeps the target at the right edge of its dead zone, 100 pixels into the screen (#4163).
                    if (frames > 10 && target.x < 460)
                    {
                        target.x += 2;
                        if ((target.x & 15) == 0) { Scene.SetTile(target.x + 68, 48, "coin"); }
                    }

                    if (frames < 250)
                    {
                        frames += 1;
                    }
                }
            }

            void Main()
            {
                Offset game;
                Game.Run(ref game);
            }
            """;
        var machine = new Machine(Compile(source, directory)) { StreamY = streamY };
        int[] Cell(int column, int row) =>
            [machine.ShownTile(column, row), machine.ShownTile(column + 1, row), machine.ShownTile(column, row + 1), machine.ShownTile(column + 1, row + 1)];
        for (var frame = 0; frame < 400; frame++)
        {
            machine.Frame($"frame {frame}");
        }

        var coin = Cell(56, 4);
        var sky = Cell(50, 4);
        Assert.False(coin.SequenceEqual(sky), "The coin is not told from the sky; the test cannot see the change.");
        for (var column = 52; column <= 62; column += 2)
        {
            Assert.True(coin.SequenceEqual(Cell(column, 6)), $"The cell at tile column {column} does not show the coin it was changed to.");
        }
    }

    public static TheoryData<string> RedrawCases => WorldRedrawConformanceCases.Names;

    // What Scene.SetTile and Scene.Collect do not redraw is refused as on every other target, and what the Game Boy redraws though another target does not builds.
    [Theory]
    [MemberData(nameof(RedrawCases))]
    public void What_the_game_boy_does_not_redraw_is_refused_alike_and_what_it_redraws_builds(string name) =>
        WorldRedrawConformanceCases.Assert(WorldRedrawConformanceCases.Named(name), "Game Boy", (source, directory) => Compile(source, directory));

    // The limit of animated pattern bytes for one tile binds only animated tiles, so a world of 32x32 tiles with none
    // loads and shows its tiles (#1663).
    [Fact]
    public void A_world_of_tiles_larger_than_an_animated_tile_loads_when_none_is_animated()
    {
        var large = WorldRedrawConformanceCases.Named("Scene.SetTile of a tile larger than one vertical blank redraws");
        var machine = new Machine(Compile($$"""
            void Main()
            {
                Scene.Load("{{SetTilePrograms.MapFileName}}");
                while (true) { Video.WaitVBlank(); }
            }
            """, large.Directory()));

        machine.Frame("first frame");

        // The scene, 4x2 tiles of 32x32 smaller than the screen, shows the sky (the darkest shade, 3) in every tile but
        // the wall (the lightest, 0) at column 1 of row 0, wherever on the screen it is placed: each tile is the shades
        // its 32x32 pixels show.
        Assert.True(machine.ShowsPicture, "The world does not show.");
        var top = Enumerable.Range(0, 144).First(y => Enumerable.Range(0, 160).Any(x => machine.ScreenPixel(x, y) == 3));
        var left = Enumerable.Range(0, 160).First(x => machine.ScreenPixel(x, top) == 3);
        string Tile(int column, int row) => string.Concat(Enumerable.Range(0, 32 * 32)
            .Select(pixel => machine.ScreenPixel(left + column * 32 + pixel % 32, top + row * 32 + pixel / 32))
            .Distinct());
        Assert.Equal("3033/3333", string.Join("/", Enumerable.Range(0, 2).Select(row => string.Concat(Enumerable.Range(0, 4).Select(column => Tile(column, row))))));
    }

    public static TheoryData<string> RuntimeSetCases => RuntimeTilemapSetCases.AllNames;

    // Tilemap.Set with run-time arguments waits for the frame boundary, as on every other target (#1806).
    [Theory]
    [MemberData(nameof(RuntimeSetCases))]
    public void A_runtime_tilemap_set_is_written_at_the_frame_boundary_as_on_every_target(string name) =>
        RuntimeTilemapSetCases.Assert(name, new Machine(Compile(RuntimeTilemapSetCases.Source(name, GameBoyTarget.Capabilities.TilemapQueueCapacity), RuntimeTilemapSetCases.Directory(name))));

    // An 8x8 sprite is one 8x16 piece of tiles 6 and 7, whose blank lower tile shows under the sprite: the glyphs
    // follow it and leave it blank (#3232).
    [Fact]
    public void The_glyphs_leave_a_sprite_the_lower_tile_of_its_piece()
    {
        const string name = RuntimeTilemapSetCases.PrintBesideDrawnSpriteCase;
        var cpu = new GameBoyTestCpu(Compile(RuntimeTilemapSetCases.Source(name, GameBoyTarget.Capabilities.TilemapQueueCapacity), RuntimeTilemapSetCases.Directory(name)).Rom);

        for (var frame = 0; frame < 60; frame++)
        {
            cpu.RunPhysicalFrame();
        }

        Assert.All(Enumerable.Range(0x8000 + (7 * 16), 16), address => Assert.Equal(0, cpu.Vram((ushort)address)));
    }

    // Each scene loads the tiles a Tilemap.Set may place (#2368): one that computes its tile loads every tile of two
    // scenes' tilesets of 150 tiles each, which pass the 131 the background keeps beside 252 sprite tiles, and the build
    // says why. Without that call each scene loads the one tile its map draws.
    [Fact]
    public void Scenes_whose_placed_tiles_pass_the_background_region_fail_the_build_saying_what_loads_them()
    {
        var map = Enumerable.Repeat(1, 32 * 4).ToArray();
        var directory = CollectiblePrograms.Worlds(
            ("one.tmj", BitTiles(first: 0), 8, 32, 4, map, []),
            ("two.tmj", BitTiles(first: 150), 8, 32, 4, map, []));
        GameBoyTypedSpriteResourceDeclarationTests.CreateSpriteFrames(directory, "hero", tileCount: 252);
        string Source(string calls) => $$"""
            import RetroSharp.Portable2D;

            SceneAsset One = Scene.Load("one.tmj");
            SceneAsset Two = Scene.Load("two.tmj");
            SpriteAsset Hero = Sprite.Asset("hero.aseprite");

            void Main()
            {
                Video.Init();
                Scene.BeginActivate(One);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                {{calls}}
                while (true)
                {
                    Video.WaitVBlank();
                    // Seven instances keep the sheet resident for the VRAM limit check.
                    for (u8 actor in 0..7) { Sprite.Draw(Hero, actor * 16, 16, 0); }
                }
            }
            """;

        Compile(Source(""), directory);
        var error = Assert.ThrowsAny<Exception>(() => Compile(Source("for (u8 i = 0; i < 8; i += 1) { Tilemap.Set(i, 2, i); }"), directory));

        Assert.Contains("Game Boy scenes 'One', 'Two' each draw with more than the 131 background tiles the Game Boy holds beside 252 sprite tiles", error.Message, StringComparison.Ordinal);
        Assert.Contains("A Tilemap.Set or Tilemap.Fill call computes its tile at run time", error.Message, StringComparison.Ordinal);
    }

    // A scene the program loads in a statement is numbered in its import, which says the same room beside 252 sprite
    // tiles when a Tilemap.Set that computes its tile loads its tileset of 150 tiles (#4485).
    [Fact]
    public void A_scene_loaded_in_a_statement_whose_placed_tiles_pass_the_room_beside_the_sprites_fails_the_build_saying_it()
    {
        var directory = CollectiblePrograms.Worlds(("one.tmj", BitTiles(first: 0), 8, 32, 4, Enumerable.Repeat(1, 32 * 4).ToArray(), []));
        GameBoyTypedSpriteResourceDeclarationTests.CreateSpriteFrames(directory, "hero", tileCount: 252);
        var source = """
            import RetroSharp.Portable2D;

            SpriteAsset Hero = Sprite.Asset("hero.aseprite");

            void Main()
            {
                Video.Init();
                Scene.Load("one.tmj");
                // Seven instances keep the sheet resident for the VRAM limit check.
                for (u8 actor in 0..7) { Sprite.Draw(Hero, actor * 16, 16, 0); }
                for (u8 i = 0; i < 8; i += 1) { Tilemap.Set(i, 2, i); }
                while (true)
                {
                    Video.WaitVBlank();
                }
            }
            """;

        // A named constant still selects a single tile, even with a runtime column.
        Compile(source.Replace("Tilemap.Set(i, 2, i)", "Tilemap.Set(tile: 1, x: i, y: 2)"), directory);

        var error = DiagnosticAssert.ThrowsAt(
            () => Compile(source, directory),
            DiagnosticCodes.ResourceLimitExceeded,
            "Tilemap.Set(i, 2, i)");

        Assert.Contains("they pass the 131 background tiles the Game Boy holds beside 252 sprite tiles.", error.Message, StringComparison.Ordinal);
        Assert.Contains(error.Diagnostics[0].Notes, note => Path.GetFileName(note.Location.Document?.Path) == "one.tmj");

        // Constant Tilemap.Set calls locate the refusal at the call that places the first overflowing tile.
        var fullMap = Enumerable.Range(0, 32 * 4).Select(cell => cell + 1).ToArray();
        var fullDirectory = CollectiblePrograms.Worlds(("one.tmj", BitTiles(first: 0), 8, 32, 4, fullMap, []));
        GameBoyTypedSpriteResourceDeclarationTests.CreateSpriteFrames(fullDirectory, "hero", tileCount: 252);
        var constantSource = """
            import RetroSharp.Portable2D;

            SpriteAsset Hero = Sprite.Asset("hero.aseprite");

            void Main()
            {
                Video.Init();
                Scene.Load("one.tmj");
                // Seven instances keep the sheet resident for the VRAM limit check.
                for (u8 actor in 0..7) { Sprite.Draw(Hero, actor * 16, 16, 0); }
                Tilemap.Set(0, 2, 0);
                Tilemap.Set(1, 2, 135);
                Tilemap.Set(2, 2, 136);
                Tilemap.Set(3, 2, 137);
                Tilemap.Set(4, 2, 138);
                Tilemap.Set(5, 2, 139);
                while (true)
                {
                    Video.WaitVBlank();
                }
            }
            """;
        var constantError = DiagnosticAssert.ThrowsAt(
            () => Compile(constantSource, fullDirectory),
            DiagnosticCodes.ResourceLimitExceeded,
            "Tilemap.Set(5, 2, 139)");
        Assert.Contains("Scene 'one.tmj' has no room for tiles 139", constantError.Message, StringComparison.Ordinal);
    }

    // The tiles Scene.SetTile draws load in every scene whose tilesets name them, also where no map places them (#3332):
    // beside 252 sprite tiles a scene whose map draws 128 tiles fits the background's 131, and with five named tiles,
    // which its map places nowhere, it passes them, and the build names the scene and the tiles. The other scene, whose
    // map draws fewer, still fits with them.
    [Fact]
    public void Tiles_set_tile_draws_count_against_the_room_of_each_scene()
    {
        int[] Map(int tiles) => Enumerable.Range(0, 32 * 4).Select(cell => (cell % tiles) + 1).ToArray();
        object[] named = [.. Enumerable.Range(145, 5).Select(tile => new { id = tile, properties = new[] { new { name = "name", type = "string", value = $"t{tile}" } } })];
        string Source(string calls) => $$"""
            import RetroSharp.Portable2D;

            SceneAsset One = Scene.Load("one.tmj");
            SceneAsset Two = Scene.Load("two.tmj");
            SpriteAsset Hero = Sprite.Asset("hero.aseprite");

            void Main()
            {
                Video.Init();
                Scene.BeginActivate(One);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                {{calls}}
                while (true)
                {
                    Video.WaitVBlank();
                    // Seven instances keep the sheet resident for the VRAM limit check.
                    for (u8 actor in 0..7) { Sprite.Draw(Hero, actor * 16, 16, 0); }
                }
            }
            """;
        // Scene one draws its tiles 0 to 99, the first blank, scene two its tiles 0 to 127.
        var directory = CollectiblePrograms.Worlds(
            ("one.tmj", BitTiles(first: 0), 8, 32, 4, Map(100), named),
            ("two.tmj", BitTiles(first: 150), 8, 32, 4, Map(128), named));
        GameBoyTypedSpriteResourceDeclarationTests.CreateSpriteFrames(directory, "hero", tileCount: 252);

        Compile(Source(""), directory);
        var error = Assert.ThrowsAny<Exception>(() => Compile(Source(string.Concat(Enumerable.Range(145, 5).Select(tile => $"Scene.SetTile(0, 0, \"t{tile}\");\n"))), directory));

        Assert.Contains("Game Boy scene 'Two' draws with more than the 131 background tiles the Game Boy holds beside 252 sprite tiles", error.Message, StringComparison.Ordinal);
        Assert.Contains("Tiles 't145', 't146', 't147', 't148', 't149', which Scene.SetTile draws, load in each scene whose tilesets name them", error.Message, StringComparison.Ordinal);
    }

    // 150 tiles, each of its own pattern: tile n shows the bits of first + n in black and white along its top rows.
    private static string BitTiles(int first)
    {
        var directory = TestTemp.Directory("collectibles");
        var written = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        TestPng.Write(written, 150 * 8, 8, (x, y) =>
        {
            var bit = y switch { 0 => x % 8, 1 => 8 + (x % 8), _ => -1 };
            byte gray = bit >= 0 && ((first + (x / 8)) >> bit & 1) != 0 ? (byte)0 : (byte)255;
            return (gray, gray, gray);
        });
        var path = Path.Combine(directory, $"bit-tiles-{first}.png");
        File.Move(written, path, overwrite: true);
        return path;
    }

    private static GameBoyRomBuildResult Compile(string source, string? directory) =>
        ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);

    // The machine powers on with its RAM full of $99, as a DMG's RAM holds whatever it powers on with, so a program that
    // reads state it never wrote fails here (#3265): a queued tilemap write read from that fill lands in the tilemap,
    // where the frame's checks see it, as $FF's write to $FFFF would not. It shows its first frame before a test reads
    // its variables, which hold the fill until the program has run.
    private sealed class Machine : TileChangeMachine
    {
        private readonly GameBoyRomBuildResult build;
        private readonly GameBoyTestCpu cpu;
        private readonly Dictionary<string, ushort> variables;

        public Machine(GameBoyRomBuildResult build)
        {
            this.build = build;
            cpu = new GameBoyTestCpu(build.Rom) { AudioUpdateAddress = build.AudioUpdateAddress(), CycleAccurateLy = true, EnforceVblankVramWrites = true };
            cpu.FillRamAtPowerOn(0x99);
            variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
            Frame("power-on");
        }

        public override int RingColumns => 32;

        public override int TilemapQueueCapacity => GameBoyTarget.Capabilities.TilemapQueueCapacity;

        public override (int Columns, int Rows) ScreenCells => (20, 18);

        public override int HudBottom => 17;

        public GameBoyTestCpu Cpu => cpu;

        public void Poke(int address, int value) => cpu.SetWram((ushort)address, (byte)value);

        public int Peek(int address) => cpu.Wram((ushort)address);

        public override ISet<string> Held => cpu.Held;

        public override int Byte(string variable) => cpu.Wram(variables[variable]);

        public override int Word(string variable) => (short)(cpu.Wram(variables[variable]) | cpu.Wram((ushort)(variables[variable] + 1)) << 8);

        // The background row the world starts at.
        public int StreamY { get; init; }

        // The scene row tilemap row 0 shows where the image holds the camera's start above a scene shorter than the
        // playfield (#3636, #3662), which SCY 0 shows; else 0.
        public int ImageStartRow { get; init; }

        // The camera streams world column c into tilemap column c mod 32, and the world's rows from its
        // stream row, or below it where the image shows the scene from its camera's start.
        public override int ShownTile(int column, int row) => cpu.Vram((ushort)(0x9800 + ((StreamY - ImageStartRow + row) % 32) * 32 + column % 32));

        public override uint ScreenPixel(int x, int y) => cpu.BackgroundShade(x, y);

        public override (int X, int Y) ShownCamera(string context) => GameBoyShownCamera.Read(cpu, build, context, image: (0, ImageStartRow * 8));

        // The LCD shows the picture while LCDC's bit 7 is set.
        public override bool ShowsPicture => (cpu.IoRegister(0xFF40) & 0x80) != 0;

        // Each music update reads whether the music plays once.
        public override int MusicServices => (int)cpu.AudioUpdateCalls;

        // The four shades, from the lightest, as the gray of the same lightness.
        public override uint ScreenRgb(int x, int y) => (3 - cpu.BackgroundShade(x, y)) * 0x555555;

        public override void Frame(string context)
        {
            cpu.RunPhysicalFrame();
            Assert.True(cpu.ResetCount <= 1, $"{context}: the game reset.");
            Assert.False(cpu.VramWrites.Any(write => write.Unsafe), $"{context}: a VRAM write reached the picture while it was drawn: {string.Join(", ", cpu.VramWrites.Where(write => write.Unsafe).Take(6).Select(write => $"{write.Address:X4}={write.Value:X2} ly {write.Ly}"))}.");
            Assert.False(cpu.OamWrites.Any(write => write.Unsafe), $"{context}: an OAM write reached the picture while it was drawn.");
        }
    }
}
