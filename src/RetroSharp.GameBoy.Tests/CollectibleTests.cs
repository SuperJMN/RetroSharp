namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Scene.Collect on the Game Boy (#1444): samples/collectibles as <see cref="CollectiblesSampleScenario"/> plays
/// it, over the activated world it declares, over a wider world without activation, whose camera streams
/// it from the tilemap columns of a plain world, and over one whose animated ground the packed camera
/// streams; the values every target leaves (<see cref="CollectiblePrograms"/>), over one world and over two it
/// activates in turn; and the redraw queue.
/// </summary>
[LongRunning]
public sealed class CollectibleTests
{
    public static TheoryData<string> Cases => CollectiblePrograms.Names;

    [Fact]
    public void Coins_turn_into_sky_stay_taken_while_the_camera_scrolls_and_come_back_with_the_level()
    {
        var directory = TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory);
        var build = Compile(File.ReadAllText(Path.Combine(directory, CollectiblesSampleScenario.SourcePath)), directory);
        CollectiblesSampleScenario.Run(new Machine(build));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Coins_stay_taken_while_the_camera_streams_a_wide_world(bool animatedGround)
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory, lastX) = CollectiblesSampleScenario.Variant(repository, width: 48, reactivates: false, animatedGround);
        var build = Compile(source, directory);
        Assert.True(
            build.Report.CodeSymbols.Any(symbol => symbol.Name == GameBoyWorldPackRuntimeEmitter.WorldPackPrepareEdgeLabel) == animatedGround,
            animatedGround
                ? "The scene with an animated ground is no longer streamed by the packed camera, so the test does not exercise it."
                : "The plain wide scene is streamed by the packed camera, so the test no longer exercises the plain one.");
        CollectiblesSampleScenario.Run(new Machine(build), lastX, reactivates: false);
    }

    // A level as tall as runner-lift's (#1503): the camera that follows the runner streams rows as well as columns, from
    // the tilemap rows of a plain world, or through the packed camera when the ground is animated.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Coins_and_changed_cells_stay_while_the_camera_streams_the_rows_of_a_tall_world(bool animatedGround)
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory) = CollectiblesSampleScenario.TallVariant(repository, animatedGround: animatedGround);
        var build = Compile(source, directory);
        Assert.True(
            build.Report.CodeSymbols.Any(symbol => symbol.Name == GameBoyWorldPackRuntimeEmitter.WorldPackPrepareEdgeLabel) == animatedGround,
            animatedGround
                ? "The tall scene with an animated ground is no longer streamed by the packed camera, so the test does not exercise it."
                : "The plain tall scene is streamed by the packed camera, so the test no longer exercises the plain one.");
        Assert.Contains(build.Report.CodeSymbols, symbol => symbol.Name == "collect_row_list");
        CollectiblesSampleScenario.RunTall(new Machine(build));
    }

    // The camera streams the tall level's bottom right corner in diagonally (#1503). Over the plain world the corner
    // coin's column and row come into view on one frame and the row commits first: the column then writes the shared
    // cell last, so its list must hold what the row's took. The packed camera stages both with a row of slack. A game
    // that places the camera with Camera.SetPosition before it changes cells changes one while both wait (#1778).
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_corner_the_camera_streams_in_diagonally_keeps_its_coin_taken_and_its_cell_changed(bool animatedGround, bool placesCamera)
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory) = CollectiblesSampleScenario.TallVariant(repository, animatedGround: animatedGround, placedScreen: placesCamera ? (160, 144) : null);
        var build = Compile(source, directory);
        var machine = new Machine(build);

        // The corner coin covers world columns 76 and 77 and the changed cell 72 and 73, both on rows 26 and 27; the
        // camera brings column 76 and row 26 into view at camera 448, 64 and column 72 at 416.
        bool ColumnWaitsBehindItsRow()
        {
            var queued = machine.Peek(build.RamAddress("camera.PendingDiagonalColumnKind")) != 0;
            var columns = new[] { machine.Peek(build.RamAddress("camera.PendingDiagonalColumnSource")), machine.Peek(build.RamAddress("camera.PendingDiagonalColumnSecondSource")) }
                .Take(machine.Peek(build.RamAddress("camera.PendingDiagonalColumnCount")));
            return queued
                && columns.Any(column => column is 72 or 73 or 76 or 77)
                && machine.Peek(build.RamAddress("camera.TopSourceRow")) + VisibleRows >= 26;
        }

        // The other order: the corner's column committed while its row still waits, which then writes the shared cell
        // last, so the row's list must hold what the column's took.
        bool RowWaitsBehindItsColumn()
        {
            var rows = new[] { machine.Peek(build.RamAddress("camera.PendingDiagonalRowSource")), machine.Peek(build.RamAddress("camera.PendingDiagonalRowSecondSource")) }
                .Take(machine.Peek(build.RamAddress("camera.PendingDiagonalRowCount")));
            return machine.Peek(build.RamAddress("camera.PendingDiagonalRowKind")) != 0
                && rows.Any(row => row is 26 or 27)
                && machine.Peek(build.RamAddress("camera.PendingDiagonalColumnKind")) == 0
                && machine.Word("game.cameraX") >= 416;
        }

        // Where the game places the camera, last, B changes the corner coin's cell on the frame whose camera step, at
        // 448, 64, queues its column and its row, after the step: the write joins both lists.
        CollectiblesSampleScenario.RunDiagonalCorner(
            machine,
            [(448, 64), (416, 64)],
            animatedGround ? null : [("a column waiting behind its row", ColumnWaitsBehindItsRow), ("a row waiting behind its column", RowWaitsBehindItsColumn)],
            changeWhileBothWait: placesCamera ? (448, 64, ColumnWaitsBehindItsRow) : null);
    }

    // At the right end of a non-repeating level the camera's right cursor sits at width + 1 without wrapping (#3901; the
    // wrapped-cursor case from #1521 is covered by A_coin_taken_and_a_cell_changed_at_the_right_end_of_a_repeating_level_show_at_once):
    // the redraw of a coin taken or a cell changed there must still find its column over a level narrower than 256
    // columns of 8x8 cells, over one of 256, over one of 312 columns (as runner's stage), which Scene.Collect takes as
    // the columns are a word, and over a level of 200 activated after a world of 64, whose camera map of 264 columns
    // takes two bytes for its width and cursors. Over the 312, the runner flies right again at the end, to the columns
    // above 255 that the camera scrolled out and streams again, where the coin taken and the cell changed stay so
    // (#2294). A level that Start activates before Camera.Follow, alone or after the world of 64, commits before the
    // camera's initialization would run, which the follow then skips: the commit tells the redraw how the camera holds
    // the map (#1554). Back at the left end the cursors hold the level's first columns again, where a coin taken and a
    // cell changed show as soon (#1561).
    [Theory]
    [InlineData(0, 40, false)]
    [InlineData(0, 128, false)]
    [InlineData(0, 156, false)]
    [InlineData(32, 100, false)]
    [InlineData(0, 40, true)]
    [InlineData(32, 100, true)]
    public void A_coin_taken_and_a_cell_changed_at_the_right_end_of_a_level_show_at_once(int firstWorldWidth, int width, bool activatesInStart)
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory) = CollectiblesSampleScenario.RightEndVariant(repository, width, firstWorldWidth, activatesInStart);
        var build = Compile(source, directory);
        Assert.False(
            build.Report.CodeSymbols.Any(symbol => symbol.Name == "collect_row_list"),
            "The camera streams the level's rows, so the test no longer exercises the redraw of a camera that streams only columns.");
        var machine = new Machine(build);

        // At the right end, the low bytes of the cursors: the screen's left column, 20 from the end of the camera's map,
        // which holds the first world before the level, and the right cursor one column past the level's right edge
        // (signed word, no longer wrapping now that non-repeating scenes show once, #3901).
        var columns = (firstWorldWidth + width) * 2;
        void AtRightEnd()
        {
            var widthHigh = machine.Peek(build.RamAddress("collectibles.MapWidthHigh"));
            var left = machine.Peek(build.RamAddress("camera.ScreenLeftColumn"));
            var right = machine.Peek(build.RamAddress("camera.RightSourceColumn"))
                        | (machine.Peek(build.RamAddress("camera.RightSourceColumnHigh")) << 8);
            Assert.True(
                (widthHigh, left, right) == (columns >> 8, (columns - 20) % 256, columns + 1),
                $"At the right end the level of {columns} columns has width high byte {widthHigh}, left cursor {left} and right cursor {right}; expected right cursor {columns + 1}.");
        }

        CollectiblesSampleScenario.RunRightEnd(machine, width, screenWidth: 160, activatesLevel: firstWorldWidth != 0 && !activatesInStart, atRightEnd: AtRightEnd, returnsToRightEnd: width > 128);
    }

    // Over a level that declares Scene.RepeatHorizontally(Level) with a placed camera stopped at the right edge (#1521),
    // the right cursor wraps past the width (both byte width 80 and word width 312), exercising the wrapped cursor
    // redraw (EmitWrappedCursorDistance / EmitAddWrapWidth) when a coin is taken and a cell changed at the right end.
    [Theory]
    [InlineData(40)]
    [InlineData(156)]
    public void A_coin_taken_and_a_cell_changed_at_the_right_end_of_a_repeating_level_show_at_once(int width)
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory) = CollectiblesSampleScenario.RightEndRepeatingVariant(repository, width, placedScreen: (160, 144));
        var build = Compile(source, directory);
        Assert.False(
            build.Report.CodeSymbols.Any(symbol => symbol.Name == "collect_row_list"),
            "The camera streams the level's rows, so the test no longer exercises the redraw of a camera that streams only columns.");
        var machine = new Machine(build);

        var columns = width * 2;
        void AtRightEnd()
        {
            var widthHigh = machine.Peek(build.RamAddress("collectibles.MapWidthHigh"));
            var left = machine.Peek(build.RamAddress("camera.ScreenLeftColumn"));
            var right = machine.Peek(build.RamAddress("camera.RightSourceColumn"));
            Assert.True(
                (widthHigh, left, right < left) == (columns >> 8, (columns - 20) % 256, true),
                $"At the right end the repeating level of {columns} columns has width high byte {widthHigh}, left cursor {left} and right cursor {right}; the right cursor has not wrapped past the width, so the test no longer exercises the wrap.");
        }

        CollectiblesSampleScenario.RunRightEnd(machine, width, screenWidth: 160, activatesLevel: false, atRightEnd: AtRightEnd, returnsToRightEnd: width > 128);
    }

    // A camera placed on a runner that flies at 8 pixels a frame over the packed camera's world crosses a column every
    // frame, so every frame wait commits an edge in its vertical blank; at 4 pixels, the guaranteed speed, a column
    // commits every other frame. The frame wait draws the coin's redraw after the edge (#1714, #2089), over ground that
    // may animate; above 4 pixels a frame the picture may stutter (#1821). Over a
    // taller level the runner takes a coin while the camera also crosses a row, so a column and a row commit together,
    // and the cell Scene.SetTile changes on that frame shows the world's tile within the same bound (#1825).
    [Theory]
    [InlineData(false, false, 8)]
    [InlineData(true, false, 8)]
    [InlineData(true, true, 8)]
    [InlineData(true, true, 4)]
    public void A_coin_taken_and_a_cell_changed_while_the_camera_scrolls_show_at_once(bool diagonal, bool animatedGround, int speed)
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory) = CollectiblesSampleScenario.TallVariant(repository, width: diagonal ? 64 : 128, height: diagonal ? 20 : 15, animatedGround: animatedGround, placedScreen: (160, 144), speed: speed);
        var build = Compile(source, directory);
        Assert.True(
            build.Report.CodeSymbols.Any(symbol => symbol.Name == Portable2DGameBoyCamera.PackedCommitLabel),
            "The program's frame waits never commit the packed camera's edges, so the test no longer exercises the packed camera.");
        CollectiblesSampleScenario.RunTakenWhileScrolling(new Machine(build), speed, diagonal);
    }

    // A world that starts at background row 4 (its map rows from the 4th), wider than the screen and taller than the
    // rows the tilemap holds below its start, so the camera streams columns and rows: a coin Scene.Collect takes on the
    // screen turns into the sky where the world is drawn, and the ones it takes below the screen are sky when
    // the camera streams them in (#1900).
    [Fact]
    public void A_coin_taken_over_a_world_that_starts_below_the_top_turns_into_sky_where_it_is_drawn()
    {
        const int streamY = 4;
        var data = Enumerable.Range(0, 32 * 24).Select(cell => cell / 32 == 23 ? 2 : cell == 6 * 32 + 9 || (cell / 32 is >= 16 and <= 21 && cell % 32 >= 24) ? 3 : 1).ToArray();
        var worlds = CollectiblePrograms.Worlds("collectibles", 16, 32, 24, (CollectiblePrograms.MapFileName, data, null));
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-collectibles-offset", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        foreach (var art in Directory.GetFiles(worlds, "*.png"))
        {
            File.Copy(art, Path.Combine(directory, Path.GetFileName(art)));
        }

        foreach (var file in Directory.GetFiles(worlds, "*.tmj"))
        {
            File.WriteAllText(Path.Combine(directory, Path.GetFileName(file)), File.ReadAllText(file).Replace("\"name\":\"retrosharpStreamY\",\"type\":\"int\",\"value\":0", $"\"name\":\"retrosharpStreamY\",\"type\":\"int\",\"value\":{streamY}", StringComparison.Ordinal));
        }

        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Level = Scene.Load("collectibles.tmj");

            enum TileKind { None, Coin }

            struct Runner : ICameraTarget
            {
                i16 x;
                i16 y;
                pure i16 X() => x;
                pure i16 Y() => y;
            }

            struct Offset : IGame
            {
                Runner runner;
                u8 frames;

                void Start()
                {
                    runner.x = 16;
                    runner.y = 32;
                    Camera.Follow(runner);
                }

                void Update()
                {
                    frames++;
                    if (frames == 30)
                    {
                        Scene.Collect(144, 32, 16, 16, TileKind.Coin);
                    }

                    // From frame 60 the runner walks right and then down, 4 pixels a frame, and each frame takes the coins of
                    // the band below the screen that lie just past its right edge, where the camera streams columns.
                    if (frames >= 60)
                    {
                        Scene.Collect(runner.x + 64, 192, 32, 32, TileKind.Coin);
                        Scene.Collect(runner.x + 64, 224, 32, 32, TileKind.Coin);
                        Scene.Collect(runner.x + 64, 256, 32, 32, TileKind.Coin);
                        if (runner.x < 464) { runner.x += 4; }
                        else if (runner.y < 288) { runner.y += 4; }
                    }
                }

                void Draw() { }
            }

            void Main()
            {
                Offset game;
                Game.Run(ref game);
            }
            """;
        var machine = new Machine(Compile(source, directory)) { StreamY = streamY };
        for (var frame = 0; frame < 25; frame++)
        {
            machine.Frame($"frame {frame}");
        }

        var sky = machine.ShownTile(0, 0);
        (int Column, int Row)[] near = [(18, 4), (19, 4), (18, 5), (19, 5)];
        Assert.All(near, cell => Assert.NotEqual(sky, machine.ShownTile(cell.Column, cell.Row)));
        for (var frame = 25; frame < 45; frame++)
        {
            machine.Frame($"frame {frame}");
        }

        Assert.All(near, cell => Assert.True(machine.ShownTile(cell.Column, cell.Row) == sky, $"World cell {cell} shows tile {machine.ShownTile(cell.Column, cell.Row)}, not the sky's {sky}, after its coin was taken."));
        for (var frame = 45; frame < 400; frame++)
        {
            machine.Frame($"frame {frame}");
        }

        var band = Enumerable.Range(48, 16).SelectMany(column => Enumerable.Range(24, 12).Select(row => (Column: column, Row: row)));
        Assert.All(band, cell => Assert.True(machine.ShownTile(cell.Column, cell.Row) == sky, $"World cell {cell} shows tile {machine.ShownTile(cell.Column, cell.Row)}, not the sky's {sky}, after the camera streamed it in."));
    }

    [Fact]
    public void A_taken_animated_coin_stays_sky_while_the_animation_runs()
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory, _) = CollectiblesSampleScenario.Variant(repository, width: 32, reactivates: true, animatedGround: false, animatedCoin: true);
        CollectiblesSampleScenario.RunAnimatedCoins(new Machine(Compile(source, directory)));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_collectible_program_leaves_its_values(string name) =>
        CollectiblePrograms.Assert(CollectiblePrograms.Named(name), (source, directory) => GameBoyCodegenRun.Run(Compile(source, directory)));

    // A project with namespaceMode "physical" spells the game's enum Game_TileKind, which Scene.Collect names all the same.
    [Fact]
    public void A_collectible_program_leaves_its_values_under_physical_namespaces() =>
        CollectiblePrograms.Assert(
            CollectiblePrograms.Named("Scene.Collect takes the collectibles of its kind under its box once, and a taken cell reads as its replacement's kind"),
            (source, directory) =>
                GameBoyCodegenRun.Run(ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
                    PhysicalSource.Compose(directory, source), directory, sdkLibraryImports: [Portable2DTestLibrary.Import])));

    [Fact]
    public void Each_world_collects_from_its_own_tables_and_activation_brings_every_collectible_back() =>
        GameBoyCodegenRun.Run(Compile(CollectiblePrograms.TwoWorldsProgram, CollectiblePrograms.TwoWorldDirectory), maxInstructions: 50_000_000, displayTimed: true)
            .AssertValues(CollectiblePrograms.TwoWorldValues);

    // Inlining removed the last Scene.Collect, while its routines, which the program's selection still emits, read the
    // activated world's flags (#3871).
    [Fact]
    public void A_collect_only_an_inlined_argument_removes_still_builds_and_runs_over_an_activated_world()
    {
        const string source = """
            SceneAsset Level = Scene.Load("assets/maps/level.tmj");
            enum TileKind { None, Coin }
            void Pick(bool on)
            {
                u8 got = 0;
                if (on) { got = Scene.Collect(0, 0, 8, 8, TileKind.Coin); }
            }
            void Main()
            {
                Video.Init();
                Scene.BeginActivate(Level);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                Pick(false);
                u8 done = 1;
                while (true) { Video.WaitVBlank(); Pick(false); Pick(false); }
            }
            """;
        GameBoyCodegenRun.Run(Compile(source, TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory))).AssertValues("done=1");
    }

    // While a world activation is pending a collect takes nothing and a change is refused, so neither reaches the
    // new world (#1694). The worlds, 4 rows high, show centred, the image drawing them from tilemap row 7, as each
    // activation starts the camera there (#3662).
    [Fact]
    public void While_an_activation_is_pending_a_collect_takes_nothing_and_a_change_is_refused() =>
        CollectiblePrograms.AssertPendingActivation(new Machine(Compile(CollectiblePrograms.PendingActivationProgram, CollectiblePrograms.TwoWorldDirectory)) { StreamY = 7 });

    // A 16x16 coin is four tilemap writes; the queue holds eight a vertical blank. The queue world, 8 rows high, shows
    // centred under a camera no call moves, the image drawing it from tilemap row 5 (#3636).
    [Fact]
    public void A_box_over_more_coins_than_one_vertical_blank_redraws_takes_the_rest_next() =>
        CollectiblePrograms.AssertQueue(new Machine(Compile(CollectiblePrograms.QueueGame, CollectiblePrograms.QueueWorldDirectory)) { StreamY = 5 }, coinsPerFrame: 2);

    // A program that never waits drains the coin queue where it applies its camera, inside a vertical blank (#1807):
    // over the queue world, and over it packed, its ground animated, beside the animated tiles' upload.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_program_that_never_waits_drains_the_coin_queue_inside_a_vertical_blank(bool animatedGround) =>
        CollectiblePrograms.AssertNoWaitQueue(new Machine(Compile(
            CollectiblePrograms.NoWaitGame(),
            animatedGround ? CollectiblePrograms.AnimatedQueueWorld(8) : CollectiblePrograms.QueueWorldDirectory)));

    // The sample's eight coins take one byte of the 32 the bits keep; a game that never collects has no such resource.
    [Fact]
    public void The_capacity_report_shows_the_ram_the_collectibles_take()
    {
        var directory = TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory);
        var report = GameBoyCapacityReportProjection.Create(Compile(File.ReadAllText(Path.Combine(directory, CollectiblesSampleScenario.SourcePath)), directory));
        var collectibles = Assert.Single(report.Resources, resource => resource.Name == "collectibles");
        Assert.Equal((1L, 32L, "bytes"), (collectibles.Used, collectibles.Capacity, collectibles.Unit));
        Assert.Matches(@"^Place fewer collectibles .* a scene holds at most 255\.$", collectibles.Remedy);
        Assert.Contains(report.Notes, note => note.StartsWith("collectibles is the RAM Scene.Collect", StringComparison.Ordinal) && note.Contains("of a fixed reserve of 32 bytes (255 collectibles)", StringComparison.Ordinal));
        Assert.DoesNotContain(report.Notes, note => note.StartsWith("collectible rows", StringComparison.Ordinal));

        // A camera that streams rows over a tall world takes the RAM of its row lists too (#1503).
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(directory))!;
        var (tallSource, tallDirectory) = CollectiblesSampleScenario.TallVariant(repository);
        var tallBuild = Compile(tallSource, tallDirectory);
        var tall = GameBoyCapacityReportProjection.Create(tallBuild);
        var rows = tallBuild.RamBlock("collectible_rows");
        Assert.Contains(tall.Notes, note => note.StartsWith("collectible rows:", StringComparison.Ordinal) && note.Contains($"{rows.Bytes} bytes of RAM from ${rows.Address:X4}", StringComparison.Ordinal));

        var kinds = TestRepository.Directory("samples/tile-kinds");
        var plain = GameBoyCapacityReportProjection.Create(Compile(File.ReadAllText(Path.Combine(kinds, "kinds.rcs")), kinds));
        Assert.DoesNotContain(plain.Resources, resource => resource.Name == "collectibles");
    }

    // The packed camera writes a column's list into the column it stages, outside the vertical blank, so the list has
    // room for the 16 collected tiles a column redraws beside a changed tile in every row it holds (#4712): seven coins
    // of 16x16 in one column, 14 tiles, build in a program that sets tiles.
    [Fact]
    public void A_column_the_packed_camera_streams_keeps_its_collected_tiles_in_a_program_that_sets_tiles()
    {
        static int[] Cells(int columns, int rows) =>
            Enumerable.Range(0, columns * rows).Select(cell => cell % columns == 3 && cell / columns < 7 ? 3 : cell / columns == rows - 1 ? 2 : 1).ToArray();
        var directory = CollectiblePrograms.Worlds(
            "collectibles", 16,
            ("hall.tmj", 150, 16, Cells(150, 16), null),
            ("field.tmj", 150, 16, Cells(150, 16), null));

        var build = Compile(RowsGame("Camera.Follow(target);", "", """if (taken == 1) { Scene.SetTile(target.x, target.y, "sky"); }"""), directory);

        Assert.True(
            build.Report.CodeSymbols.Any(symbol => symbol.Name == GameBoyWorldPackRuntimeEmitter.WorldPackPrepareEdgeLabel),
            "The packed camera no longer streams scenes that together pass 255 columns, so the test does not exercise it.");
    }

    // A game over the hall and then the field, which collects under its target, with the camera calls of `start` and
    // `update` and the tile calls of `tiles`.
    private static string RowsGame(string start, string update, string tiles) => $$"""
        import RetroSharp.Portable2D;

        enum TileKind { None, Coin }

        SceneAsset Hall = Scene.Load("hall.tmj");
        SceneAsset Field = Scene.Load("field.tmj");

        struct Target : ICameraTarget
        {
            i16 x;
            i16 y;
            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct RowsGame : IGame
        {
            Target target;
            u8 taken;

            void Start()
            {
                Scene.Activate(Hall);
                {{start}}
            }

            void Draw() { }

            void Update()
            {
                {{update}}
                taken += Scene.Collect(target.x, target.y, 16, 16, TileKind.Coin);
                {{tiles}}
                if (taken == 12) { Scene.Activate(Field); }
            }
        }

        void Main()
        {
            RowsGame game;
            Game.Run(ref game);
        }
        """;

    // The rows of 8x8 tiles from the camera's top one a column holds besides it.
    private const int VisibleRows = 18;

    private static GameBoyRomBuildResult Compile(string source, string directory) =>
        ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);

    private sealed class Machine(GameBoyRomBuildResult build) : TileChangeMachine
    {
        private readonly GameBoyTestCpu cpu = new(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        private readonly Dictionary<string, ushort> variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);

        public override int RingColumns => 32;

        public int Peek(int address) => cpu.Wram((ushort)address);

        public override ISet<string> Held => cpu.Held;

        public override int Byte(string variable) => cpu.Wram(variables[variable]);

        public override int Word(string variable) => (short)(cpu.Wram(variables[variable]) | cpu.Wram((ushort)(variables[variable] + 1)) << 8);

        // The background row the world starts at.
        public int StreamY { get; init; }

        // The camera streams world column c into tilemap column c mod 32, and the world's rows from its
        // stream row.
        public override int ShownTile(int column, int row) => cpu.Vram((ushort)(0x9800 + ((StreamY + row) % 32) * 32 + column % 32));

        public override (int X, int Y) ShownCamera(string context) => GameBoyShownCamera.Read(cpu, build, context);

        public override void Frame(string context)
        {
            cpu.RunPhysicalFrame();
            Assert.True(cpu.ResetCount <= 1, $"{context}: the game reset.");
            Assert.False(cpu.VramWrites.Any(write => write.Unsafe), $"{context}: a VRAM write reached the picture while it was drawn: {string.Join(", ", cpu.VramWrites.Where(write => write.Unsafe).Take(6).Select(write => $"{write.Address:X4}={write.Value:X2} ly {write.Ly}"))}.");
            Assert.False(cpu.OamWrites.Any(write => write.Unsafe), $"{context}: an OAM write reached the picture while it was drawn.");
        }
    }
}
