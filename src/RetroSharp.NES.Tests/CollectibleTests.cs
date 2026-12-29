namespace RetroSharp.NES.Tests;

using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Scene.Collect on the NES (#1444): samples/collectibles as <see cref="CollectiblesSampleScenario"/> plays it,
/// over the activated world it declares, which the two name tables hold whole, and over a wider world without
/// activation, which the plain or the packed camera streams column by column (#1504); the values every target
/// leaves (<see cref="CollectiblePrograms"/>), over one world and over two it activates in turn; the redraw queue; and what it refuses:
/// worlds that collect a kind into replacements of different kinds (a replacement drawn with another palette: SetTileTests).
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

    [Fact]
    public void Coins_stay_taken_while_the_camera_streams_a_wide_world()
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory, lastX) = CollectiblesSampleScenario.Variant(repository, width: 48, reactivates: false, animatedGround: false);
        var build = Compile(source, directory);
        CollectiblesSampleScenario.Run(new Machine(build), lastX, reactivates: false);
    }

    // At the level's right end the window of columns the packed camera has committed must keep the columns it shows,
    // where a coin taken or a cell changed is redrawn (#1557). A still non-repeating level of 40 tiles under a pure
    // Camera.Follow (no free Camera.SetX steering), its ground animated, streams through a packed camera that counts
    // its 80 columns in bytes and keeps a lead, whose window stops at the level's last column. Back at the left end, a
    // cell changed and a coin taken there show as soon (#1561).
    [Fact]
    public void A_coin_taken_and_a_cell_changed_at_the_right_end_of_a_level_show_at_once()
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory)))!;
        const int width = 40;
        var (source, directory) = CollectiblesSampleScenario.RightEndVariant(repository, width, stillLevel: true);
        source = source.Replace("Camera.SetX(steerX);", "", StringComparison.Ordinal);
        var build = Compile(source, directory);
        AssertPackedCamera(build);
        Assert.True(
            build.Report.CodeSymbols.ContainsKey("nes_packed_lead_fill"),
            "The level's packed camera no longer keeps a lead; the test no longer exercises a camera that walks inside its window.");
        var machine = new Machine(build);
        var columns = width * 2;
        int WindowLow() => machine.PackedCamera("ColumnWindowLow");
        int WindowWidth() => machine.PackedCamera("ColumnWindowWidth");
        int WindowEnd() => (WindowLow() + WindowWidth()) & 0xFF;
        int CameraColumn() => machine.Camera("TileColumn");
        CollectiblesSampleScenario.RunRightEnd(
            machine,
            width,
            screenWidth: 256,
            atRightEnd: () => Assert.True(
                CameraColumn() == columns - 32 && ((CameraColumn() - WindowLow()) & 0xFF) + 32 <= WindowWidth() &&
                WindowEnd() == (columns & 0xFF),
                $"At the right end the camera is at column {CameraColumn()} and its window holds {WindowWidth()} columns from column {WindowLow()}, not the screen's, or it ends before column {WindowEnd()}, not at the level's last column."));
    }

    // Without Scene.RepeatHorizontally(), a free camera's lead stages blank columns past the right end (#3902), so its
    // window slides past the level's last column; the window must still keep every column the screen shows so a coin
    // taken or a cell changed at the right end (and back at the left end) redraws at once (#1557, #1561).
    [Fact]
    public void A_coin_taken_and_a_cell_changed_at_the_right_end_of_a_non_repeating_level_show_at_once()
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory)))!;
        const int width = 40;
        var (source, directory) = CollectiblesSampleScenario.RightEndVariant(repository, width, stillLevel: true);
        var build = Compile(source, directory);
        AssertPackedCamera(build);
        Assert.True(
            build.Report.CodeSymbols.ContainsKey("nes_packed_lead_fill"),
            "The level's packed camera no longer keeps a lead; the test no longer exercises a camera that walks inside its window.");
        var machine = new Machine(build);
        var columns = width * 2;
        int WindowLow() => machine.PackedCamera("ColumnWindowLow");
        int WindowWidth() => machine.PackedCamera("ColumnWindowWidth");
        int CameraColumn() => machine.Camera("TileColumn");
        CollectiblesSampleScenario.RunRightEnd(
            machine,
            width,
            screenWidth: 256,
            atRightEnd: () => Assert.True(
                CameraColumn() == columns - 32 && ((CameraColumn() - WindowLow()) & 0xFF) + 32 <= WindowWidth(),
                $"At the right end the camera is at column {CameraColumn()} and its window holds {WindowWidth()} columns from column {WindowLow()}, not covering the screen."));
    }

    // The NES animates a coin by rewriting its name-table cells, which must not draw a taken coin again.
    [Fact]
    public void A_taken_animated_coin_stays_sky_while_the_animation_runs()
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory, _) = CollectiblesSampleScenario.Variant(repository, width: 32, reactivates: true, animatedGround: false, animatedCoin: true);
        CollectiblesSampleScenario.RunAnimatedCoins(new Machine(Compile(source, directory)));
    }

    // Without a camera, a frame that commits the animation leaves the collectible queue to the next frame.
    [Fact]
    public void A_taken_animated_coin_stays_sky_without_a_camera()
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory, _) = CollectiblesSampleScenario.Variant(repository, width: 32, reactivates: true, animatedGround: false, animatedCoin: true);
        source = source.Replace("Camera.Follow(runner);", "", StringComparison.Ordinal);
        CollectiblesSampleScenario.RunAnimatedCoins(new Machine(Compile(source, directory)));
    }

    // A frame's vertical blank either commits the tile animation or drains the collectible queue, never both,
    // with a camera or without, so the window holds the larger of the two. The runner takes the second coin on
    // a frame whose vertical blank commits the animation: the queue keeps its writes through that blank and
    // drains in the next. The commits are told by the writes to the air coin's cells, which only the animation
    // rewrites; they come every six frames.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_frame_commits_the_tile_animation_or_drains_the_coin_queue_never_both(bool camera)
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory, _) = CollectiblesSampleScenario.Variant(repository, width: 32, reactivates: true, animatedGround: false, animatedCoin: true);
        if (!camera)
        {
            source = source.Replace("Camera.Follow(runner);", "", StringComparison.Ordinal);
        }

        var machine = new Machine(Compile(source, directory));
        var airCoin = new HashSet<ushort>(
            from y in new[] { 10, 11 }
            from x in Enumerable.Range(18, 4)
            select (ushort)(0x2000 + (y - machine.ImageStartRow) * 32 + x));
        var frame = 0;
        var commits = new List<int>();
        void Step(string what)
        {
            machine.Frame($"frame {++frame} ({what})");
            if (machine.LastFrameVramWrites.Any(airCoin.Contains))
            {
                commits.Add(frame);
            }
        }

        int X() => machine.Word("game.runner.x");
        for (var i = 0; i < 60; i++)
        {
            Step("start");
        }

        // Walk to x 50, short of the first coin, which a box from x 66 reaches, and stand.
        machine.Held.Add("right");
        for (var i = 0; i < 60 && X() < 50; i++)
        {
            Step("walking right");
        }

        machine.Held.Remove("right");
        for (var i = 0; i < 20; i++)
        {
            Step("standing");
        }

        // The first coin, which a box from x 66 reaches, measures how many frames after the button goes down a
        // coin is taken, beyond the runner's steps to it.
        var x0 = X();
        Assert.True(x0 < 66 && x0 % 2 == 0, $"The runner stands at x {x0}, not short of the first coin.");
        var press = frame + 1;
        machine.Held.Add("right");
        while (machine.Byte("game.coins") == 0 && frame < press + 40)
        {
            Step("walking onto the first coin");
        }

        machine.Held.Remove("right");
        var delay = frame - press - ((66 - x0) / 2 - 1);
        for (var i = 0; i < 20; i++)
        {
            Step("standing past the first coin");
        }

        Assert.True(commits.Count >= 2 && commits[^1] - commits[^2] == 6, $"The animation commits on frames {string.Join(", ", commits)}, not every six frames.");
        Assert.Equal(1, machine.Byte("game.coins"));
        Assert.Equal(0, machine.QueuedWrites);

        // The second coin, which a box from x 82 reaches, is taken on a frame whose vertical blank, which
        // follows the game's update, commits the animation.
        x0 = X();
        Assert.True(x0 < 82 && x0 % 2 == 0, $"The runner stands at x {x0}, not short of the second coin.");
        var moves = (82 - x0) / 2;
        press = frame + 1;
        while ((press + moves - 1 + delay - commits[^1]) % 6 != 0)
        {
            press++;
        }

        while (frame + 1 < press)
        {
            Step("waiting for the frame to press");
        }

        machine.Held.Add("right");
        while (machine.Byte("game.coins") == 1 && frame < press + 40)
        {
            Step("walking onto the second coin");
        }

        machine.Held.Remove("right");
        var taken = frame;
        Assert.True(commits[^1] == taken, $"The second coin was taken on frame {taken}, and the animation last committed on frame {commits[^1]}; the test cannot see the two meet.");
        Assert.True(machine.Byte("game.coins") == 2 && machine.QueuedWrites > 0, $"Frame {taken} took the second coin and committed the animation, and drained the coin queue in the same vertical blank: {machine.QueuedWrites} writes are left, with {machine.Byte("game.coins")} coins taken.");

        Step("the frame after the commit");
        Assert.Equal(0, machine.QueuedWrites);
        Assert.DoesNotContain(frame, commits);
    }

    // While a world activation is pending a collect takes nothing and a change is refused, in resident worlds too
    // (#1694).
    [Fact]
    public void While_an_activation_is_pending_a_collect_takes_nothing_and_a_change_is_refused() =>
        CollectiblePrograms.AssertPendingActivation(new Machine(Compile(CollectiblePrograms.PendingActivationProgram, CollectiblePrograms.TwoWorldDirectory)));

    // The packed camera's animation prepares which of its runs the camera shows in the selected tiles, whose last
    // bytes hold Scene.Collect's state (#1504): 45 animated coins of 16x16 are 90 runs, whose flags and 4 current
    // tiles fill more than the bytes left, so the program that collects them is refused.
    [Fact]
    public void A_packed_camera_animation_whose_visibility_flags_do_not_fit_beside_the_collectibles_is_refused()
    {
        var (game, directory) = NinetyAnimatedRuns();
        var pack = PackedWorldOf(game(""), directory);
        Assert.True(!pack.Animations.UsesChrBanks && pack.Animations.Runs.Count == 90,
            $"The coins' animation is {pack.Animations.Runs.Count} runs{(pack.Animations.UsesChrBanks ? " in CHR banks" : "")}, not 90 rewritten runs; the test does not exercise the selected tiles' limit.");
        var error = DiagnosticAssert.ThrowsProgram(
            () => Compile(game("coins += (u8)Scene.Collect(runner.x, runner.y, 16, 16, TileKind.Coin);"), directory),
            RetroSharp.Core.DiagnosticCodes.TargetCapacityExceeded);
        Assert.Contains("rewriting 90 runs of name-table cells", error.Message, StringComparison.Ordinal);
        Assert.Contains("A program that calls Scene.Collect, Scene.SetTile or Tilemap.Set at run time keeps their state in the last 226 of them, which leaves 30; animate fewer placements, at most 26 runs of 8x8 cells.", error.Message, StringComparison.Ordinal);
    }

    // The same animation beside a program that only reads the coins' kind (#4884): the read's scratch lies past the
    // animation's 4 current tiles and 90 flags, in the bytes before the packed world's staging, so the coins animate
    // and the read answers.
    [Fact]
    public void A_tile_kind_read_keeps_its_scratch_out_of_the_animation_s_selected_tiles()
    {
        var (game, directory) = NinetyAnimatedRuns();
        var build = Compile(game("coins = (u8)Scene.TileKindAt(40, 40);"), directory);

        var scratch = build.RamBlock("tile_change_scratch");
        Assert.InRange(scratch.Address, NesRuntimeMemoryLayout.TransferScratch.SelectedTilesBase + 4 + 90,
            build.RamBlock("world_pack_staging").Address - scratch.Bytes);
        var machine = new Machine(build);
        var shown = new HashSet<int>();
        for (var frame = 1; frame <= 70; frame++)
        {
            machine.Frame($"frame {frame}");
            if (frame > 10)
            {
                shown.Add(machine.ShownTile(16, 4));
            }
        }

        Assert.Equal(1, machine.Byte("game.coins"));
        Assert.Equal(2, shown.Count);
    }

    // A level whose 45 animated coins of 16x16 the NES rewrites as 90 runs of name-table cells, and a game that walks
    // over it and runs `update` on every frame.
    private static (Func<string, string> Game, string Directory) NinetyAnimatedRuns()
    {
        object Property(string name, string value) => new { name, type = "string", value };
        var directory = CollectiblePrograms.Worlds(
            "collectibles", 16, 140, 9,
            (CollectiblePrograms.MapFileName, Enumerable.Range(0, 140 * 9).Select(cell => (Column: cell % 140, Row: cell / 140) switch
            {
                { Row: 8 } => 2,
                { Row: 2, Column: var column } when column % 3 == 2 && column < 137 => 3,
                _ => 1,
            }).ToArray(),
            [
                new { id = 0, properties = new[] { Property("name", "sky") } },
                new { id = 1, properties = new[] { Property("retrosharpCollision", "Solid") } },
                new
                {
                    id = 2,
                    properties = new[] { Property("kind", "Coin"), Property("collected", "sky") },
                    animation = new[] { new { tileid = 2, duration = 100 }, new { tileid = 1, duration = 100 } },
                },
            ]));
        string Game(string update) => $$"""
            import RetroSharp.Portable2D;

            SceneAsset Level = Scene.Load("{{CollectiblePrograms.MapFileName}}");

            enum TileKind { None, Coin }

            struct Runner : ICameraTarget
            {
                i16 x;
                i16 y;

                pure i16 X() => x;
                pure i16 Y() => y;
            }

            struct CoinGame : IGame
            {
                Runner runner;
                u8 coins;

                void Start()
                {
                    runner.x = 16;
                    runner.y = 32;
                    Camera.Follow(runner);
                }

                void Update()
                {
                    runner.x += 1;
                    {{update}}
                }

                void Draw()
                {
                }
            }

            void Main()
            {
                CoinGame game;
                Game.Run(ref game);
            }
            """;
        return (Game, directory);
    }

    // A collected NES cell shows the replacement's first frame where the NES animates by rewriting runs, so an
    // animated replacement is refused. Here the replacement, tile 3, is placed once, at column 4 of row 2, and
    // the coin at column 1 of row 2 of an activated world of 8x8 tiles.
    [Fact]
    public void An_animated_replacement_is_refused()
    {
        var data = Enumerable.Range(0, 8 * 4).Select(cell => (Column: cell % 8, Row: cell / 8) switch
        {
            { Row: 3 } => 2,
            { Row: 2, Column: 1 } => 3,
            { Row: 2, Column: 4 } => 4,
            _ => 1,
        }).ToArray();
        object[] tiles =
        [
            Tile(0, ("name", "sky")),
            Tile(1, ("retrosharpCollision", "Solid")),
            Tile(2, ("kind", "Coin"), ("collected", "plain")),
            new
            {
                id = 3,
                properties = new[] { new { name = "name", type = "string", value = "plain" } },
                animation = new[] { new { tileid = 3, duration = 100 }, new { tileid = 5, duration = 100 } },
            },
        ];
        var directory = CollectiblePrograms.Worlds("tile-pieces", 8, 8, 4, (CollectiblePrograms.MapFileName, data, tiles));
        const string source = """
            enum TileKind { None, Coin }

            SceneAsset Level = Scene.Load("collectibles.tmj");

            void Main()
            {
                Scene.BeginActivate(Level);
                while (!Scene.AdvanceActivation()) { }
                i16 taken = Scene.Collect(8, 16, 8, 8, TileKind.Coin);
                while (true) { }
            }
            """;
        var error = DiagnosticAssert.ThrowsAt(() => Compile(source, directory), RetroSharp.Core.DiagnosticCodes.ResourceContentInvalid,
            "Scene.Collect(8, 16, 8, 8, TileKind.Coin)");
        Assert.Contains(error.Diagnostics[0].Notes, note => Path.GetFileName(note.Location.Document?.Path) == CollectiblePrograms.MapFileName);
        Assert.Contains("Scene.Collect collects tile kind Coin into a tile that Tiled animates; a NES cell is drawn with the replacement's first frame once collected, so give the replacement tile no animation.", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_collectible_program_leaves_its_values(string name) =>
        CollectiblePrograms.Assert(CollectiblePrograms.Named(name), (source, directory) => NesCodegenRun.Run(Compile(source, directory)));

    [Fact]
    public void Each_world_collects_from_its_own_tables_and_activation_brings_every_collectible_back() =>
        NesCodegenRun.Run(Compile(CollectiblePrograms.TwoWorldsProgram, CollectiblePrograms.TwoWorldDirectory), maxInstructions: 50_000_000)
            .AssertValues(CollectiblePrograms.TwoWorldValues);

    // A 16x16 coin is four name-table writes; the queue holds four a vertical blank. The drain's name-table
    // addresses overwrite the scroll, and this world without a camera goes on showing from its origin (#1713).
    [Fact]
    public void A_box_over_more_coins_than_one_vertical_blank_redraws_takes_the_rest_next()
    {
        var machine = new Machine(Compile(CollectiblePrograms.QueueGame, CollectiblePrograms.QueueWorldDirectory));
        CollectiblePrograms.AssertQueue(machine, coinsPerFrame: 1);
        var cpu = machine.Cpu;
        Assert.True(
            cpu.ScrollX == 0 && cpu.ScrollY == 0 && (cpu.PpuControl & 0x03) == 0,
            $"Once the coins are drawn as sky, the scene shows from scroll ({cpu.ScrollX}, {cpu.ScrollY}) of name table {cpu.PpuControl & 0x03}, not from its origin.");
    }

    // A program that never waits drains the coin queue where it applies its camera, inside a vertical blank (#1807),
    // through each camera: the plain one over the queue world, the packed one when its ground is animated, and the
    // packed camera's static band when that world is also wider than the two name tables.
    [Theory]
    [InlineData(false, 8)]
    [InlineData(true, 8)]
    [InlineData(true, 48)]
    public void A_program_that_never_waits_drains_the_coin_queue_inside_a_vertical_blank(bool animatedGround, int width)
    {
        var directory = animatedGround ? CollectiblePrograms.AnimatedQueueWorld(width) : CollectiblePrograms.QueueWorldDirectory;
        var source = CollectiblePrograms.NoWaitGame(columns: width * 2);
        var build = Compile(source, directory);
        var symbols = build.Report.CodeSymbols;
        Assert.True(
            (symbols.ContainsKey(NesPackedCameraRuntimeEmitter.WorldPackCommitEdgeLabel), symbols.ContainsKey(NesPackedCameraRuntimeEmitter.StageStaticColumnsLabel)) == (animatedGround, width > 32),
            "The camera is no longer the packed one exactly when the ground is animated, with a static band exactly when the scene is wider than the name tables; the test does not exercise the three cameras.");

        CollectiblePrograms.AssertNoWaitQueue(new Machine(build));
    }

    // Background animation streams a NES world through the packed camera (#1504), which writes the collected cells
    // into the columns it prepares; the ground's animation switches CHR banks.
    [Fact]
    public void Coins_stay_taken_while_the_packed_camera_streams_a_wide_world()
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory, lastX) = CollectiblesSampleScenario.Variant(repository, width: 48, reactivates: false, animatedGround: true);
        var build = Compile(source, directory);
        AssertPackedCamera(build);
        CollectiblesSampleScenario.Run(new Machine(build), lastX, reactivates: false);
    }

    // An animated coin makes the packed camera's world rewrite its animated cells (#1504), whose commit keeps a taken
    // coin sky.
    [Fact]
    public void A_taken_animated_coin_stays_sky_in_a_world_the_packed_camera_streams()
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory, _) = CollectiblesSampleScenario.Variant(repository, width: 48, reactivates: false, animatedGround: false, animatedCoin: true);
        var build = Compile(source, directory);
        AssertPackedCamera(build);
        var pack = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source, directory, sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null).VideoProgram.RuntimeBackground.PackedMap!;
        Assert.True(!pack.Animations.UsesChrBanks && pack.AnimatedCollectibles is not null,
            "The coin's animation no longer rewrites its cells; the test does not exercise the commit's collectible check.");
        CollectiblesSampleScenario.RunAnimatedCoins(new Machine(build), reactivates: false);
    }

    // The commit of an animated coin draws each 8x8 cell of a taken coin with the tile its replacement shows there,
    // read from the Scene.Collect plan's replacement tiles (#1658): a sky of four different quarters tells a tile read
    // across from one read down.
    [Fact]
    public void An_animated_coin_cell_is_drawn_once_taken_with_the_quarter_of_the_replacement_it_covers()
    {
        var art = Path.Combine(TestTemp.Directory("collectibles"), "quartered-sky.png");
        var written = Path.Combine(Path.GetDirectoryName(art)!, $"{Guid.NewGuid():N}.tmp");
        TestPng.Write(written, 48, 16, (x, y) =>
        {
            // Sky: a grey of its own in each quarter; ground: white; coin: black and white stripes.
            var grey = x switch
            {
                < 16 => (byte)((x / 8 + y / 8 * 2) * 85),
                < 32 => (byte)255,
                _ => (byte)(x % 2 == 0 ? 0 : 255),
            };
            return (grey, grey, grey, 255);
        });
        File.Move(written, art, overwrite: true);
        object Property(string name, string value) => new { name, type = "string", value };
        var directory = CollectiblePrograms.Worlds(
            art, 16, 40, 10,
            (CollectiblePrograms.MapFileName, Enumerable.Range(0, 40 * 10).Select(cell => (Column: cell % 40, Row: cell / 40) switch
            {
                { Row: 9 } => 2,
                { Column: 5, Row: 6 } => 3,
                _ => 1,
            }).ToArray(),
            [
                new { id = 0, properties = new[] { Property("name", "sky") } },
                new { id = 1, properties = new[] { Property("retrosharpCollision", "Solid") } },
                new
                {
                    id = 2,
                    properties = new[] { Property("kind", "Coin"), Property("collected", "sky") },
                    animation = new[] { new { tileid = 2, duration = 100 }, new { tileid = 1, duration = 100 } },
                },
            ]));
        var source = $$"""
            enum TileKind { None, Coin }

            SceneAsset Level = Scene.Load("{{CollectiblePrograms.MapFileName}}");

            struct Target : ICameraTarget
            {
                i16 x;
                i16 y;

                pure i16 X() => x;
                pure i16 Y() => y;
            }

            struct CollectGame : IGame
            {
                Target target;
                u8 coins;

                void Start()
                {
                    target.x = 32;
                    target.y = 16;
                    Camera.Follow(target);
                }

                void Draw() { }

                void Update()
                {
                    coins = (u8)Scene.Collect(80, 96, 16, 16, TileKind.Coin);
                }
            }

            void Main()
            {
                CollectGame game;
                Game.Run(ref game);
            }
            """;
        var program = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source, directory, sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null).VideoProgram;
        var pack = program.LibraryMap()!;
        var world = pack.LoweredWorld;
        // The sky is placed first at authored (0, 0): its four 8x8 tiles, row by row.
        int[] sky = [world.WorldTileIds[0], world.WorldTileIds[1], world.WorldTileIds[world.Width], world.WorldTileIds[world.Width + 1]];
        Assert.True(sky.Distinct().Count() == 4, "The sky's quarters are no longer four different tiles; the test cannot tell them apart.");

        var animated = program.RuntimeBackground.PackedMap!.AnimatedCollectibles;
        Assert.NotNull(animated);
        var shown = new List<(int X, int Y, int Tile)>();
        for (var index = 0; index < pack.Animations.Runs.Count; index++)
        {
            var run = pack.Animations.Runs[index];
            shown.AddRange(animated.Run(index).Select((cell, offset) => (X: (run.HardwareX + offset) % pack.Animations.MapWidth, Y: run.HardwareY, Cell: cell))
                .Where(item => item.Cell is not null)
                .Select(item => (item.X, item.Y, (int)item.Cell!.ReplacementTile)));
        }

        // The coin covers the 8x8 cells (10, 12) to (11, 13); each shows the sky's quarter at the same place in its cell.
        Assert.Equal(
            new[] { (10, 12, sky[0]), (11, 12, sky[1]), (10, 13, sky[2]), (11, 13, sky[3]) },
            shown.OrderBy(item => item.Y).ThenBy(item => item.X).ToArray());
    }

    // Background animation runs through the packed WorldPack runtime also without a camera, whose staging no
    // longer holds Scene.Collect's state (#1504). The level is cut to the screen's 16 tiles, which keeps its flags
    // resident: its coins at columns 5, 6, 7 and 12 of the ground row, and 9 in the air, which stays.
    [Fact]
    public void Coins_turn_into_sky_in_a_world_with_tile_animation_and_no_camera()
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory, lastX) = CollectiblesSampleScenario.Variant(repository, width: 16, reactivates: false, animatedGround: true);
        source = source.Replace("Camera.Follow(runner);", "", StringComparison.Ordinal);
        var build = Compile(source, directory);
        Assert.True(build.Report.CodeSymbols.ContainsKey(NesWorldPackRuntimeEmitter.WorldPackInitializeLabel),
            "The scene no longer runs the packed WorldPack runtime; the test does not exercise it.");
        var machine = new Machine(build);
        int[] Coin(int column, int row) =>
            [machine.ShownTile(column * 2, row * 2), machine.ShownTile(column * 2 + 1, row * 2), machine.ShownTile(column * 2, row * 2 + 1), machine.ShownTile(column * 2 + 1, row * 2 + 1)];
        var frame = 0;
        for (var i = 0; i < 60; i++)
        {
            machine.Frame($"frame {++frame} (start)");
        }

        var sky = machine.ShownTile(0, 0);
        var coin = Coin(5, 7);
        Assert.True(coin.All(tile => tile != sky) && Coin(9, 5).SequenceEqual(coin), "The level's coins are not told from the sky; the test cannot see them taken.");
        machine.Held.Add("right");
        for (var i = 0; i < 300 && machine.Word("game.runner.x") < lastX; i++)
        {
            machine.Frame($"frame {++frame} (walking right)");
        }

        machine.Held.Remove("right");
        for (var i = 0; i < 4; i++)
        {
            machine.Frame($"frame {++frame} (at the end)");
        }

        Assert.Equal(lastX, machine.Word("game.runner.x"));
        Assert.Equal(4, machine.Byte("game.coins"));
        foreach (var column in new[] { 5, 6, 7, 12 })
        {
            Assert.True(Coin(column, 7).All(tile => tile == sky), $"The coin at column {column} shows {string.Join(", ", Coin(column, 7))} once taken, not the sky's {sky}.");
        }

        Assert.Equal(coin, Coin(9, 5));
    }

    // runner-lift's 320-column level, whose CHR-bank animation streams it through the packed camera, with three coins
    // past column 255 (#1504).
    [Fact]
    public void Coins_past_column_255_of_runner_lifts_level_stay_taken_while_the_packed_camera_scrolls_away_and_back()
    {
        var directory = RunnerLiftCoinDirectory();
        var source = CoinRunnerGame("Part2.tmx", startX: 2200, leftX: 1600, rightX: 2336);
        var build = Compile(source, directory);
        var pack = PackedWorldOf(source, directory);
        Assert.True(pack.LoweredWorld.Width == 320 && pack.Animations.UsesChrBanks,
            "The level is no longer runner-lift's 320 columns animated through CHR banks; the test does not exercise it.");
        AssertPackedCamera(build);
        AssertCoinsPastColumn255StayTaken(new Machine(build), pack, [141, 143, 144], packed: true, startX: 2200, leftX: 1600, rightX: 2336);
    }

    // A still level of 140 tiles of 16x16, which the plain camera streams, with coins on both sides of column 256
    // (#1504).
    [Fact]
    public void Coins_on_both_sides_of_column_256_stay_taken_while_the_plain_camera_scrolls_away_and_back()
    {
        var directory = CollectiblePrograms.Worlds(
            "collectibles", 16, 140, 9,
            (CollectiblePrograms.MapFileName, Enumerable.Range(0, 140 * 9).Select(cell => (Column: cell % 140, Row: cell / 140) switch
            {
                { Row: 8 } => 2,
                { Row: 3, Column: 125 or 127 or 128 } => 3,
                _ => 1,
            }).ToArray(), null));
        var source = CoinRunnerGame(CollectiblePrograms.MapFileName, startX: 1900, leftX: 1400, rightX: 2150);
        var build = Compile(source, directory);
        var pack = PackedWorldOf(source, directory);
        Assert.True(pack.LoweredWorld.Width == 280 && !build.Report.CodeSymbols.ContainsKey("nes_collect_patch_slots"),
            "The level no longer streams 280 columns through the plain camera; the test does not exercise it.");
        AssertCoinsPastColumn255StayTaken(new Machine(build), pack, [125, 127, 128], packed: false, startX: 1900, leftX: 1400, rightX: 2150);
    }

    // The plain camera stages a column it queued, with its edge list, before the vertical blank that commits it, and the
    // list goes free there (#4717): a coin taken on the frame its column is queued, or on the frames around it, shows
    // the sky once the column is in, whether its write joined the column's list or, after the commit, the queue, and the
    // ground cell above it that the game changed to sky before the walk shows the sky beside it. A first
    // run finds the frame after which the camera has queued the coin's first column of 8x8 cells, 82; then the game
    // takes the coin on each frame around it, in a run of its own.
    [Fact]
    public void A_coin_taken_on_the_frames_the_plain_camera_streams_its_column_shows_the_sky()
    {
        var directory = CollectiblePrograms.Worlds(
            "collectibles", 16, 48, 9,
            (CollectiblePrograms.MapFileName, Enumerable.Range(0, 48 * 9).Select(cell => (Column: cell % 48, Row: cell / 48) switch
            {
                { Row: 8 } => 2,
                { Row: 6, Column: 41 } => 3,
                { Row: 2, Column: 41 } => 2,
                _ => 1,
            }).ToArray(), null));
        var source = $$"""
            import RetroSharp.Portable2D;

            SceneAsset Level = Scene.Load("{{CollectiblePrograms.MapFileName}}");

            enum TileKind { None, Coin }

            struct Target : ICameraTarget
            {
                i16 x;
                i16 y;

                pure i16 X() => x;
                pure i16 Y() => y;
            }

            struct TakeGame : IGame
            {
                Target target;
                bool take;
                bool cleared;
                u8 coins;

                void Start()
                {
                    target.x = 16;
                    target.y = 16;
                    Camera.Follow(target);
                }

                void Draw() { }

                void Update()
                {
                    if (!cleared) { cleared = Scene.SetTile(656, 32, "sky"); }
                    if (target.x < 700) { target.x += 2; }
                    if (take) { coins += (u8)Scene.Collect(656, 96, 16, 16, TileKind.Coin); }
                }
            }

            void Main()
            {
                TakeGame game;
                Game.Run(ref game);
            }
            """;
        var build = Compile(source, directory);
        Assert.False(build.Report.CodeSymbols.ContainsKey("nes_collect_patch_slots"),
            "The scene streams through the packed camera; the test does not exercise the plain one.");
        var take = build.Report.UserVariables.Single(variable => variable.Name == "game.take").Address;
        int[] Cell(Machine machine, int column, int row = 6) =>
            [machine.ShownTile(column * 2, row * 2), machine.ShownTile(column * 2 + 1, row * 2), machine.ShownTile(column * 2, row * 2 + 1), machine.ShownTile(column * 2 + 1, row * 2 + 1)];
        void WalkToTheEnd(Machine machine, string what)
        {
            for (var frame = 1; frame <= 400 && machine.Word("game.target.x") < 700; frame++)
            {
                machine.Frame($"frame {frame} {what}");
            }

            Assert.Equal(700, machine.Word("game.target.x"));
            for (var frame = 1; frame <= 8; frame++)
            {
                machine.Frame($"frame {frame} at the end {what}");
            }
        }

        var probe = new Machine(build);
        var queuedOn = 0;
        for (var frame = 1; frame <= 400 && queuedOn == 0; frame++)
        {
            probe.Frame($"frame {frame} of the approach");
            queuedOn = probe.Camera("PendingColumnSource") == 82 ? frame : 0;
        }

        Assert.True(queuedOn > 4, "The camera never queued the coin's column; the test does not exercise it.");
        WalkToTheEnd(probe, "with the coin left");
        Assert.False(Cell(probe, 41).SequenceEqual(Cell(probe, 40)), "The level's coin is not told from its sky; the test cannot see it taken.");
        Assert.False(Cell(probe, 41, 8).SequenceEqual(Cell(probe, 40)), "The level's ground is not told from its sky; the test cannot see it changed.");
        for (var taken = queuedOn - 4; taken <= queuedOn + 8; taken++)
        {
            var machine = new Machine(build);
            for (var frame = 1; frame <= taken; frame++)
            {
                machine.Frame($"frame {frame} of the approach, taking the coin after frame {taken}");
            }

            machine.Poke(take, 1);
            WalkToTheEnd(machine, $"after taking the coin past frame {taken}");
            Assert.Equal(1, machine.Byte("game.coins"));
            Assert.True(
                Cell(machine, 41, 2).SequenceEqual(Cell(machine, 40)),
                $"The ground cell changed to sky shows {string.Join(",", Cell(machine, 41, 2))} once its column streamed in with the coin taken after frame {taken}, not the sky's {string.Join(",", Cell(machine, 40))}.");
            Assert.True(
                Cell(machine, 41).SequenceEqual(Cell(machine, 40)),
                $"The coin taken after frame {taken} shows {string.Join(",", Cell(machine, 41))} once its column streamed in (queued by frame {queuedOn}), not the sky's {string.Join(",", Cell(machine, 40))}.");
        }
    }

    private static NesTiledWorldPack PackedWorldOf(string source, string directory) =>
        ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source, directory, sdkLibraryRegistry: null,
            sdkLibraryImports: [Portable2DTestLibrary.Import], sdkPluginRegistry: null).VideoProgram.LibraryMap()!;

    // The runner of CoinRunnerGame on row 3 of a level, its coins at authored 16x16 `columns`: once the camera has
    // reached the runner, the first coin shows; walking right to `rightX` takes the three, which turn into sky; walking
    // left to `leftX` streams the first coin's column out, its ring column then holding the column 64 to its left; and
    // walking back right to `rightX` streams the coins' columns in again as sky.
    private static void AssertCoinsPastColumn255StayTaken(Machine machine, NesTiledWorldPack pack, int[] columns, bool packed, int startX, int leftX, int rightX)
    {
        var width = pack.LoweredWorld.Width;
        var frame = 0;
        void Step(string what) => machine.Frame($"frame {++frame} ({what})");
        int[] Coin(int column) =>
            [machine.ShownTile(column * 2, 6), machine.ShownTile(column * 2 + 1, 6), machine.ShownTile(column * 2, 7), machine.ShownTile(column * 2 + 1, 7)];
        int[] Shown(int column) => Enumerable.Range(0, 18).Select(row => machine.ShownTile(column, row)).ToArray();
        int[] Authored(int column) => Enumerable.Range(0, 18).Select(row => pack.LoweredWorld.WorldTileIds[row * width + column]).ToArray();
        int CameraX() => packed
            ? machine.PackedCamera("VisibleCameraXLow") | machine.PackedCamera("VisibleCameraXHigh") << 8
            : machine.Camera("X") | machine.Camera("XHigh") << 8;
        void Walk(string button, Func<int, bool> until)
        {
            machine.Held.Add(button);
            for (var i = 0; i < 900 && !until(machine.Word("game.runner.x")); i++)
            {
                Step($"walking {button}");
            }

            machine.Held.Remove(button);
            for (var i = 0; i < 30; i++)
            {
                Step($"standing after walking {button}");
            }

            Assert.True(until(machine.Word("game.runner.x")), $"Walking {button} did not get the runner there: it is at x {machine.Word("game.runner.x")}.");
        }

        for (var i = 0; i < 1500 && CameraX() < startX - 128; i++)
        {
            Step("the camera reaching the runner");
        }

        Assert.True(CameraX() >= startX - 128, $"The camera stopped at x {CameraX()}, short of the runner.");
        for (var i = 0; i < 60; i++)
        {
            Step("the camera at the runner");
        }

        var sky = Authored(0)[0];
        var coin = Coin(columns[0]);
        int[] AuthoredCoin(int column) =>
            [Authored(column * 2)[6], Authored(column * 2 + 1)[6], Authored(column * 2)[7], Authored(column * 2 + 1)[7]];
        Assert.True(coin.All(tile => tile != sky) && coin.SequenceEqual(AuthoredCoin(columns[0])),
            $"The first coin shows {string.Join(", ", coin)} once the camera reached it, not its own tiles told from the sky's {sky}; the test cannot see it taken.");

        Walk("right", x => x >= rightX);
        Assert.Equal(columns.Length, machine.Byte("game.coins"));
        foreach (var column in columns)
        {
            Assert.True(Coin(column).All(tile => tile == sky), $"The coin at column {column} shows {string.Join(", ", Coin(column))} just after the runner took it, not the sky's {sky}.");
        }

        Walk("left", x => x <= leftX);
        var first = columns[0] * 2;
        Assert.True(Shown(first).SequenceEqual(Authored(first - 64)) && !Authored(first - 64).SequenceEqual(Authored(first)),
            "Far to the left the name tables still hold the coins' columns, so the walk back does not stream them in again.");
        Walk("right", x => x >= rightX);
        Assert.Equal(columns.Length, machine.Byte("game.coins"));
        foreach (var column in columns)
        {
            Assert.True(Coin(column).All(tile => tile == sky), $"The coin at column {column} shows {string.Join(", ", Coin(column))} after the camera scrolled away and back, not the sky's {sky}.");
        }
    }

    // A copy of runner-lift's benchmark level: tile 41 a Coin collected into the blank tile 44, "sky", which stands
    // once at column 150 of row 0; coins at columns 141, 143 and 144 of row 3, which the level leaves empty.
    // runner-lift's level with coins on row 3 at columns 141, 143 and 144 and at `extraColumns`.
    internal static string RunnerLiftCoinDirectory(params int[] extraColumns)
    {
        var maps = TestRepository.Directory("benchmarks/runner-lift/assets/maps");
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-runner-lift-coins", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        File.Copy(Path.Combine(maps, "Part2_tiles.png"), Path.Combine(directory, "Part2_tiles.png"));
        var tileset = File.ReadAllText(Path.Combine(maps, "Part2.tsx"));
        Assert.Contains(" <tile id=\"41\"/>", tileset, StringComparison.Ordinal);
        File.WriteAllText(
            Path.Combine(directory, "Part2.tsx"),
            tileset
                .Replace(" <tile id=\"41\"/>", " <tile id=\"41\">\n  <properties>\n   <property name=\"kind\" value=\"Coin\"/>\n   <property name=\"collected\" value=\"sky\"/>\n  </properties>\n </tile>", StringComparison.Ordinal)
                .Replace(" <tile id=\"44\"/>", " <tile id=\"44\">\n  <properties>\n   <property name=\"name\" value=\"sky\"/>\n  </properties>\n </tile>", StringComparison.Ordinal));
        var level = File.ReadAllText(Path.Combine(maps, "Part2.tmx"));
        var start = level.IndexOf("<data encoding=\"csv\">", StringComparison.Ordinal) + "<data encoding=\"csv\">".Length;
        var end = level.IndexOf("</data>", start, StringComparison.Ordinal);
        var cells = level[start..end].Split(',').Select(cell => int.Parse(cell.Trim(), System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(160 * 15, cells.Length);
        foreach (var column in new[] { 141, 143, 144 }.Concat(extraColumns))
        {
            Assert.Equal(0, cells[3 * 160 + column]);
            cells[3 * 160 + column] = 42;
        }

        Assert.Equal(0, cells[150]);
        cells[150] = 45;
        var rows = Enumerable.Range(0, 15).Select(row => string.Join(",", cells.Skip(row * 160).Take(160)));
        File.WriteAllText(Path.Combine(directory, "Part2.tmx"), level[..start] + "\n" + string.Join(",\n", rows) + "\n" + level[end..]);
        return directory;
    }

    // A runner that starts at `startX` on row 3 of the level in `map` and walks with the pad between `leftX` and
    // `rightX`, taking the coins its box covers.
    internal static string CoinRunnerGame(string map, int startX, int leftX, int rightX) => $$"""
        import RetroSharp.Portable2D;

        SceneAsset Level = Scene.Load("{{map}}");

        enum TileKind { None, Coin }

        struct Runner : ICameraTarget
        {
            i16 x;
            i16 y;

            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct CoinGame : IGame
        {
            Runner runner;
            u8 coins;

            void Start()
            {
                runner.x = {{startX}};
                runner.y = 48;
                Camera.Follow(runner);
            }

            void Update()
            {
                if (Input.IsDown(Button.Right) && runner.x < {{rightX}})
                {
                    runner.x += 2;
                }

                if (Input.IsDown(Button.Left) && runner.x > {{leftX - 100}})
                {
                    runner.x -= 2;
                }

                coins += (u8)Scene.Collect(runner.x, runner.y, 16, 16, TileKind.Coin);
            }

            void Draw()
            {
            }
        }

        void Main()
        {
            CoinGame game;
            Game.Run(ref game);
        }
        """;

    // Without a camera a packed world keeps its collision flags only as a resident grid of at most 1024 cells, which
    // Scene.Collect reads; a larger one is refused by name (#1504). The level of 32 tiles of 16x16 is 64x18 cells.
    [Fact]
    public void A_packed_world_without_a_camera_larger_than_the_resident_flag_grid_is_refused()
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory, _) = CollectiblesSampleScenario.Variant(repository, width: 32, reactivates: false, animatedGround: true);
        source = source.Replace("Camera.Follow(runner);", "", StringComparison.Ordinal);
        var error = DiagnosticAssert.ThrowsAt(
            () => Compile(source, directory),
            RetroSharp.Core.DiagnosticCodes.SdkOperationTarget,
            "Scene.Collect(runner.x, runner.y, 16, 16, TileKind.Coin)");
        Assert.Contains(error.Diagnostics[0].Notes, note => note.Location.Document?.Path == Path.Combine(directory, "assets", "maps", "level.tmj"));
        Assert.Contains("Scene.Collect collects tiles of a scene the NES reads through its packed scene runtime without a camera", error.Message, StringComparison.Ordinal);
        Assert.Contains("only from a resident grid of at most 1024 cells of 8x8, and this scene is 64x18, 1152 cells.", error.Message, StringComparison.Ordinal);
    }

    // A world as tall as the screen whose rows start four rows below background row 0 (#1615) reaches background rows
    // 30 to 33, which the camera scrolls to vertically through four-screen name tables: they are the lower name
    // tables' rows 0 to 3, from $2800. The level is 15 tiles of 16x16, 30 rows of 8x8, from row 4, so its bottom
    // coins, at authored row 13, are on background rows 30 and 31. The runner flies down and right over them, which
    // scrolls the camera only vertically, takes them and changes the second's cell to ground: both show at once, and
    // no write reaches an attribute table, where the upper name tables' rows 30 and 31 would be. It then flies to the
    // right end and back, so the camera streams the cells' columns in again: they stay as left. The whole-ROM camera
    // reads them from the world's map; with an animated ground, the packed one from its prepared payload, which the
    // collectible runtime patches.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cells_a_world_from_below_row_0_collects_and_changes_past_row_29_show_in_the_lower_name_tables(bool packed)
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory)))!;
        const int width = 40;
        var (source, directory) = CollectiblesSampleScenario.TallVariant(repository, width, height: 15, animatedGround: packed);
        source = source.Replace("Scene.Activate(Level);", "", StringComparison.Ordinal);
        var level = Path.Combine(directory, "assets", "maps", "level.tmj");
        var map = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(level))!;
        var properties = map["properties"]!.AsArray();
        properties.Single(property => (string?)property!["name"] == "retrosharpStreamY")!["value"] = 4;
        properties.Add(new System.Text.Json.Nodes.JsonObject { ["name"] = "retrosharpSceneY", ["type"] = "int", ["value"] = 0 });

        // The top row's coins turn into sky, which leaves a column of the bottom coins room for the cells SetTile changes.
        var data = map["layers"]![0]!["data"]!.AsArray();
        for (var column = 0; column < width; column++)
        {
            data[column] = 1;
        }

        File.WriteAllText(level, map.ToJsonString());

        var build = Compile(source, directory);
        if (packed)
        {
            AssertPackedCamera(build);
        }
        else
        {
            Assert.False(build.Report.CodeSymbols.ContainsKey("nes_collect_patch_slots"),
                "The build now streams its scene through the packed camera; the test no longer exercises the whole-ROM camera.");
        }

        Assert.True((build.Rom[6] & 0x08) != 0, "The build no longer takes four-screen name tables; the test does not exercise their lower half.");
        var machine = new Machine(build);
        var writes = new List<ushort>();
        void Step(string what)
        {
            machine.Frame(what);
            writes.AddRange(machine.LastFrameVramWrites);
        }

        void Fly(string what, Func<int, int, bool> until, string button)
        {
            machine.Held.Add(button);
            for (var i = 0; i < 600 && !until(machine.Word("game.runner.x"), machine.Word("game.runner.y")); i++)
            {
                Step($"flying {what}");
            }

            machine.Held.Remove(button);
            Assert.True(until(machine.Word("game.runner.x"), machine.Word("game.runner.y")), $"Flying {what} did not get the runner there.");
            for (var i = 0; i < 4; i++)
            {
                Step($"after flying {what}");
            }
        }

        for (var i = 0; i < 60; i++)
        {
            Step("start");
        }

        // The bottom coins are at authored columns 4 and 5, 8x8 columns 8 to 11, rows 30 and 31; the ground row below,
        // whose 16x16 cell is four different tiles.
        var sky = machine.ShownTile(0, 4);
        int[] ground = [machine.ShownTile(0, 32), machine.ShownTile(1, 32), machine.ShownTile(0, 33), machine.ShownTile(1, 33)];
        var coin = machine.ShownTile(8, 30);
        Assert.True(coin != sky && !ground.Contains(coin) && !ground.Contains(sky),
            $"The coin's tile {coin}, the sky's {sky} and the ground's {ground} are not told apart; the test cannot see a coin taken or a cell changed.");
        writes.Clear();
        Fly("down", (_, y) => y >= 13 * 16, "down");
        Fly("right over the bottom coins", (x, _) => x >= 5 * 16, "right");
        Assert.Equal(2, machine.Byte("game.coins"));
        machine.Held.Add(machine.ButtonB);
        Step("pressing B");
        Step("pressing B");
        machine.Held.Remove(machine.ButtonB);
        for (var i = 0; i < 4; i++)
        {
            Step("after pressing B");
        }

        Assert.Equal(1, machine.Byte("game.changes"));
        Assert.Equal(0, machine.Camera("TileColumn"));
        var attributeWrites = writes.Where(address => (address & 0x3FF) >= 0x3C0).Distinct().ToArray();
        Assert.True(attributeWrites.Length == 0,
            $"Taking the coins and changing a cell, with the camera at column 0, wrote attribute bytes {string.Join(", ", attributeWrites.Select(address => $"${address:X4}"))}.");
        void AssertCells(string when)
        {
            int[] taken = [machine.ShownTile(8, 30), machine.ShownTile(9, 30), machine.ShownTile(8, 31), machine.ShownTile(9, 31)];
            Assert.True(taken.All(tile => tile == sky), $"The first bottom coin shows tiles {string.Join(", ", taken)} {when}, not the sky's {sky}.");
            int[] changed = [machine.ShownTile(10, 30), machine.ShownTile(11, 30), machine.ShownTile(10, 31), machine.ShownTile(11, 31)];
            Assert.True(changed.SequenceEqual(ground), $"The changed cell shows tiles {string.Join(", ", changed)} {when}, not the ground's {string.Join(", ", ground)}.");
        }

        AssertCells("just after the runner took the coins and changed it");
        Fly("to the right end", (x, _) => x >= 38 * 16, "right");
        Fly("back to the start", (x, _) => x <= 16, "left");
        AssertCells("after the camera scrolled to the right end and back");
    }

    // A world of 40 rows, taller than the 30 of one name table, from row 0, through the four-screen name tables
    // (#1520). The camera streams only columns, each over the world's whole height, so a vertical scroll redraws
    // nothing and a cell comes back only when its column streams in again. The runner takes a pair of coins at
    // background rows 4 and 5, which turn into sky, and changes a sky cell to ground, flies down and does the same at
    // rows 34 and 35, which are the lower name tables' rows 4 and 5, then flies away and back vertically, diagonally and
    // far to the right, where the columns of the cells stream out of the ring and in again: the six cells it checks
    // stay as left, and the camera is back at the left edge before the last check. A program that activates a world
    // keeps it whole in two name tables, at most 30 rows, so this one never activates and has no reactivation to bring
    // the cells back. Every frame is checked for video writes outside the vertical blank (Machine.Frame). Every NES
    // world taller than 32 rows under a camera takes the packed camera, which the test asserts.
    [Fact]
    public void Cells_of_a_world_taller_than_one_name_table_stay_as_left_when_the_camera_scrolls_vertically()
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory)))!;
        const int width = 48;
        var (source, directory) = CollectiblesSampleScenario.TallVariant(repository, width, height: 20, animatedGround: false, speed: 4);
        var level = Path.Combine(directory, "assets", "maps", "level.tmj");
        var map = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(level))!;

        // Sky over ground, with the coins of authored cells (4, 2) and (5, 2), and (6, 17) and (7, 17): one per authored
        // column, as a streamed column redraws no more collected tiles beside the 6 it makes room for changed ones.
        var data = map["layers"]![0]!["data"]!.AsArray();
        for (var cell = 0; cell < width * 20; cell++)
        {
            var (column, row) = (cell % width, cell / width);
            data[cell] = row == 19 ? 2 : (row, column) is (2, 4 or 5) or (17, 6 or 7) ? 3 : 1;
        }

        File.WriteAllText(level, map.ToJsonString());
        var build = Compile(source.Replace("Scene.Activate(Level);", "", StringComparison.Ordinal), directory);
        AssertPackedCamera(build);
        Assert.True((build.Rom[6] & 0x08) != 0, "The build no longer takes four-screen name tables; the test does not exercise their lower half.");
        var machine = new Machine(build);
        void Fly(string what, Func<int, int, bool> until, params string[] buttons)
        {
            foreach (var button in buttons)
            {
                machine.Held.Add(button);
            }

            for (var i = 0; i < 600 && !until(machine.Word("game.runner.x"), machine.Word("game.runner.y")); i++)
            {
                machine.Frame($"flying {what}");
            }

            machine.Held.Clear();
            Assert.True(until(machine.Word("game.runner.x"), machine.Word("game.runner.y")), $"Flying {what} did not get the runner there.");
            for (var i = 0; i < 4; i++)
            {
                machine.Frame($"after flying {what}");
            }
        }

        void PressB()
        {
            machine.Held.Add(machine.ButtonB);
            machine.Frame("pressing B");
            machine.Frame("pressing B");
            machine.Held.Remove(machine.ButtonB);
            for (var i = 0; i < 4; i++)
            {
                machine.Frame("after pressing B");
            }
        }

        int CameraX() => machine.PackedCamera("VisibleCameraXLow") | machine.PackedCamera("VisibleCameraXHigh") << 8;
        int[] Cell(int column, int row) => [machine.ShownTile(column, row), machine.ShownTile(column + 1, row), machine.ShownTile(column, row + 1), machine.ShownTile(column + 1, row + 1)];
        for (var i = 0; i < 60; i++)
        {
            machine.Frame("start");
        }

        // The coins' cells, taken, and the cells B changes, to ground, at the top and the bottom.
        (int Column, int Row, bool Changed)[] cells = [(8, 4, false), (10, 4, false), (18, 4, true), (12, 34, false), (14, 34, false), (20, 34, true)];
        var sky = machine.ShownTile(0, 4);
        var ground = Cell(0, 38);
        Assert.True(cells.Where(cell => !cell.Changed).All(cell => Cell(cell.Column, cell.Row) is var coin && !coin.Contains(sky) && coin.All(tile => !ground.Contains(tile))) && !ground.Contains(sky),
            "The coin's, the sky's and the ground's tiles are not told apart; the test cannot see a coin taken or a cell changed.");
        void AssertCells(string when, int done)
        {
            var wrong = cells.Take(done)
                .Where(cell => !Cell(cell.Column, cell.Row).SequenceEqual(cell.Changed ? ground : Enumerable.Repeat(sky, 4)))
                .Select(cell => $"the cell at background column {cell.Column}, row {cell.Row} shows tiles {string.Join(", ", Cell(cell.Column, cell.Row))}");
            Assert.True(!wrong.Any(), $"{when}, {string.Join("; ", wrong)}.");
        }

        Fly("down to the first coins", (_, y) => y >= 32, "down");
        Fly("right over the first coins", (x, _) => x >= 5 * 16, "right");
        Assert.Equal(2, machine.Byte("game.coins"));
        Fly("right to the first cell", (x, _) => x >= 9 * 16, "right");
        PressB();
        Assert.Equal(1, machine.Byte("game.changes"));
        AssertCells("after the first coins and cell", 3);

        Fly("back to the left edge", (x, _) => x <= 16, "left");
        Fly("down to the last rows", (_, y) => y >= 17 * 16, "down");
        AssertCells("after the camera scrolled down", 3);
        Fly("right over the last coins", (x, _) => x >= 7 * 16, "right");
        Assert.Equal(4, machine.Byte("game.coins"));
        Fly("right to the last cell", (x, _) => x >= 10 * 16, "right");
        PressB();
        Assert.Equal(2, machine.Byte("game.changes"));
        AssertCells("after the last coins and cell", 6);

        Fly("up", (_, y) => y <= 16, "up");
        AssertCells("after the camera scrolled up again", 6);
        Fly("diagonally away", (x, y) => x >= 20 * 16 && y >= 12 * 16, "right", "down");
        Fly("diagonally back", (x, y) => x <= 16 && y <= 16, "left", "up");
        AssertCells("after the camera scrolled diagonally away and back", 6);
        Fly("to the right end", (x, _) => x >= (width - 2) * 16, "right");
        Fly("down at the right end", (_, y) => y >= 17 * 16, "down");
        Fly("back to the left edge", (x, _) => x <= 16, "left");
        Fly("back to the top", (_, y) => y <= 16, "up");
        for (var i = 0; i < 600 && CameraX() != 0; i++)
        {
            machine.Frame("waiting for the camera");
        }

        Assert.Equal(0, CameraX());
        AssertCells("after the camera scrolled to the right end and back", 6);
    }

    // The packed camera's frame boundary frees an edge list whose column is no longer pending, so the next write to
    // that column, which the name tables now hold, joins the queue instead of a list no commit reads. The test poses
    // the list a commit leaves for the first coin's column; the runner then takes the coin, which turns into sky.
    [Fact]
    public void A_packed_camera_frees_the_edge_list_of_a_committed_column()
    {
        var machine = PackedCoinMachine();
        var list = machine.EdgeList0;
        Assert.Equal(0, machine.PackedCamera("PendingAxes"));
        machine.Poke(list, 10);
        machine.Poke(list + 1, 0);
        machine.Poke(list + 2, 10);
        machine.Poke(list + 3, 0);
        machine.Frame("the frame after the list");
        Assert.Equal(Portable2DNesRam.RedrawQueueBlock.FreeEdgeList, machine.Ram((ushort)(list + 3)));
        WalkOntoTheFirstCoin(machine);
        Assert.True(Enumerable.Range(10, 2).All(column => machine.ShownTile(column, 14) == machine.ShownTile(0, 0) && machine.ShownTile(column, 15) == machine.ShownTile(0, 0)),
            "The first coin does not show sky once taken: its write joined the list of a column already committed.");
    }

    // A write reaches the name tables only in a column of the packed camera's committed window (#1504), which the
    // camera keeps as it commits columns. The test starts the window at column 11, past the first coin's left column,
    // and ends it past the lead, so the fill, which extends the window on the right, leaves column 10 out; the camera
    // stands while the runner takes the first coin, whose write to column 10 is then dropped, and the coin's left half
    // still shows until its column streams in again.
    [Fact]
    public void A_packed_camera_queues_no_write_outside_its_committed_window()
    {
        var machine = PackedCoinMachine();
        machine.Poke(machine.PackedCameraAddress("ColumnWindowLow"), 11);
        machine.Poke(machine.PackedCameraAddress("ColumnWindowWidth"), 50);
        var coin = machine.ShownTile(10, 14);
        WalkOntoTheFirstCoin(machine);
        Assert.True(
            machine.PackedCamera("ColumnWindowLow") == 11 && machine.Camera("TileColumn") == 0,
            "The window no longer starts past the first coin's left column, or the camera moved; the test does not exercise a write outside the window.");
        Assert.True(machine.ShownTile(10, 14) == coin && machine.ShownTile(10, 14) != machine.ShownTile(0, 0),
            "The first coin's column lay outside the committed window, and its write still reached the name tables.");
    }

    // The packed camera's coins variant, 60 frames in, the runner standing at the start.
    private static Machine PackedCoinMachine()
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory, _) = CollectiblesSampleScenario.Variant(repository, width: 48, reactivates: false, animatedGround: true);
        var build = Compile(source, directory);
        AssertPackedCamera(build);
        var machine = new Machine(build);
        for (var frame = 0; frame < 60; frame++)
        {
            machine.Frame($"frame {frame + 1} (start)");
        }

        return machine;
    }

    // Right until the first coin, at authored column 5, is taken, then three frames for its redraw.
    private static void WalkOntoTheFirstCoin(Machine machine)
    {
        machine.Held.Add("right");
        for (var i = 0; i < 60 && machine.Byte("game.coins") == 0; i++)
        {
            machine.Frame("walking onto the first coin");
        }

        machine.Held.Remove("right");
        Assert.Equal(1, machine.Byte("game.coins"));
        for (var i = 0; i < 3; i++)
        {
            machine.Frame("standing on the first coin");
        }
    }

    // The packed camera commits a column's collected cells with the column, and a static band's vertical blank drains
    // the queue when no column is ready, or once the queue has waited NesPackedCameraRuntime.DrainWaitFrames frame
    // waits, before the column it commits beside the drain (ADR 0015, migration step 5). The runner walks right over
    // the coins, so the camera streams columns while coins are taken; a frame that commits a column writes 18 rows of
    // one ring column, every other tile write is the queue's, and those come first. The queue never keeps writes
    // through more frames than it waits.
    [Fact]
    public void A_packed_camera_frame_drains_the_coin_queue_before_any_column_it_commits()
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory, _) = CollectiblesSampleScenario.Variant(repository, width: 48, reactivates: false, animatedGround: true);
        var build = Compile(source, directory);
        AssertPackedCamera(build);
        var machine = new Machine(build);
        for (var frame = 0; frame < 60; frame++)
        {
            machine.Frame($"frame {frame + 1} (start)");
        }

        machine.Held.Add("right");
        var commits = 0;
        var drains = 0;
        var queuedFrames = 0;
        for (var frame = 0; frame < 240 && machine.Word("game.runner.x") < 400; frame++)
        {
            machine.Frame($"frame {frame + 61} (walking right)");
            var tiles = machine.LastFrameVramWrites.Where(address => (address & 0x3FF) < 0x3C0).ToArray();
            int Column(ushort address) => (address & 0x400) >> 5 | address & 0x1F;
            var committed = tiles.GroupBy(Column).Where(column => column.Count() >= 18).Select(column => column.Key).ToArray();
            var queued = tiles.Select((address, index) => (Column: Column(address), Index: index)).Where(write => !committed.Contains(write.Column)).ToArray();
            var firstColumnWrite = tiles.Select((address, index) => (Column: Column(address), Index: index)).Where(write => committed.Contains(write.Column)).Select(write => write.Index).DefaultIfEmpty(int.MaxValue).Min();
            Assert.True(queued.All(write => write.Index < firstColumnWrite),
                $"Frame {frame + 61} wrote queued tiles after the column it committed, ring column {string.Join(", ", committed)}.");
            commits += committed.Length;
            drains += queued.Length > 0 ? 1 : 0;
            queuedFrames = machine.QueuedWrites > 0 ? queuedFrames + 1 : 0;
            Assert.True(queuedFrames <= NesPackedCameraRuntime.DrainWaitFrames, $"The queue kept its writes through {queuedFrames} frames by frame {frame + 61}.");
        }

        Assert.True(commits > 10 && drains > 0, $"The walk committed {commits} columns and drained the queue on {drains} frames; the test does not see both.");
        Assert.Equal(6, machine.Byte("game.coins"));
    }

    // A static band's vertical blank drains the coin queue once it has waited NesPackedCameraRuntime.DrainWaitFrames
    // frame waits, even while the camera keeps a column ready for every one (ADR 0015, migration step 5). The camera
    // scrolls right at 8 pixels a frame, its walk cap, over runner-lift's level with coins, and the program takes the
    // first coin of row 3 that reaches 64 pixels into the screen, at column 80 in the middle of the level, where the
    // lead takes a column for every frame wait (step 6). Every frame wait from the take to the redraw finds a
    // column ready, so the queue waits, and the coin shows sky within 5 frames that commit no animation (runner-lift's
    // animation switches CHR pages, and a frame that commits it leaves the queue to the next), drained in a vertical
    // blank that also commits a column, the queue's writes first. The next coin, at column 82, taken in the update
    // right after that drain, waits its own frame waits too: the drain starts the count again.
    [Fact]
    public void A_coin_taken_while_the_packed_camera_commits_a_column_every_frame_is_redrawn_within_five_frames()
    {
        var build = Compile(RunningCoinGame, RunnerLiftCoinDirectory(80, 82));
        AssertPackedCamera(build);
        var machine = new Machine(build);
        var cpu = machine.Cpu;
        cpu.TracedRamBytes.Add(build.RamAddress("packed camera.ReadyColumns"));
        var frame = 0;
        var readyFrames = new List<bool>();
        var animationFrames = new List<bool>();
        var frameWrites = new List<IReadOnlyList<ushort>>();
        void Step()
        {
            var traced = cpu.RamByteWrites.Count;
            var chrWrites = cpu.ChrBankWrites.Count;
            machine.Frame($"frame {++frame}");
            readyFrames.Add(cpu.RamByteWrites.Skip(traced).Any(write => write.Value != 0));
            animationFrames.Add(cpu.ChrBankWrites.Count != chrWrites);
            frameWrites.Add(machine.LastFrameVramWrites);
        }

        while (frame < 900 && machine.Byte("coins") == 0)
        {
            Step();
        }

        var taken = frame;
        Assert.True(machine.Byte("coins") == 1, $"The runner took {machine.Byte("coins")} coins by frame {frame}, not 1.");
        var coinColumn = machine.Word("coinX") / 16 * 2;
        int[] Coin() => [machine.ShownTile(coinColumn, 6), machine.ShownTile(coinColumn + 1, 6), machine.ShownTile(coinColumn, 7), machine.ShownTile(coinColumn + 1, 7)];
        var sky = machine.ShownTile(150 * 2, 0);
        Assert.True(Coin().All(tile => tile != sky), "The coin shows sky in the frame that took it: its write did not wait while a column was ready.");

        // The program takes the coin at column 82 in the update right after the first coin's drain, which the test
        // asks for as the drain starts.
        var drain = Assert.Single(build.Report.CodeSymbols, symbol => symbol.Key == "nes_collect_drain").Value.CpuAddress;
        var takeSecond = build.Report.UserVariables.Single(variable => variable.Name == "takeSecond").Address;
        var queueCount = build.RamAddress("collectibles.QueueCount");
        cpu.OnStep = step =>
        {
            if (step.ProgramCounter == drain && !cpu.InNmi && cpu.Ram(queueCount) != 0)
            {
                cpu.SetRam(takeSecond, 1);
            }
        };
        var redrawn = 0;
        for (var after = 1; after <= 12 && redrawn == 0; after++)
        {
            Step();
            if (Coin().All(tile => tile == sky))
            {
                redrawn = after;
            }
        }

        var window = Enumerable.Range(taken, redrawn).ToArray();
        Assert.True(
            readyFrames[taken - 1] && window.All(index => readyFrames[index]),
            $"A frame wait between frames {taken} and {taken + redrawn} found no column ready; the camera no longer keeps a column ready every frame.");
        var withoutAnimation = window.Count(index => !animationFrames[index]);
        Assert.True(redrawn > 1 && withoutAnimation <= 5, redrawn == 0
            ? $"The coin taken on frame {taken} still shows 12 frames later."
            : $"The coin taken on frame {taken} shows sky {redrawn} frames later, {withoutAnimation} of them without an animation commit, not within 2 to 5 such frames.");

        // The drain shares its vertical blank with a column, and writes the coin's cells first.
        var drained = frameWrites[taken - 1 + redrawn];
        int Column(ushort address) => (address & 0x400) >> 5 | address & 0x1F;
        var tiles = drained.Where(address => (address & 0x3FF) < 0x3C0).Select((address, index) => (Column: Column(address), Index: index)).ToArray();
        var committed = tiles.GroupBy(write => write.Column).Where(column => column.Count() >= 30).Select(column => column.Key).ToArray();
        var coinWrites = tiles.Where(write => write.Column == (coinColumn & 63) || write.Column == (coinColumn + 1 & 63)).ToArray();
        Assert.True(committed.Length == 1 && coinWrites.Length == 4, $"The frame that drew the coin committed ring columns [{string.Join(", ", committed)}] and wrote the coin's cells {coinWrites.Length} times; it no longer shares its vertical blank between the drain and a column.");
        Assert.True(coinWrites.Max(write => write.Index) < tiles.Where(write => write.Column == committed[0]).Min(write => write.Index),
            "The vertical blank wrote the column before the queue's drain.");

        // The next coin, taken in the update right after that drain, waits its own frame waits again.
        cpu.OnStep = null;
        Step();
        var second = frame;
        Assert.True(machine.Byte("coins") == 2, "The coin at column 82 was not taken in the update right after the first one's drain; the test does not see the queue wait again.");
        int[] SecondCoin() => [machine.ShownTile(164, 6), machine.ShownTile(165, 6), machine.ShownTile(164, 7), machine.ShownTile(165, 7)];
        var secondRedrawn = 0;
        for (var after = 1; after <= 12 && secondRedrawn == 0; after++)
        {
            Step();
            if (SecondCoin().All(tile => tile == sky))
            {
                secondRedrawn = after;
            }
        }

        var secondWithoutAnimation = Enumerable.Range(second, secondRedrawn).Count(index => !animationFrames[index]);
        Assert.True(secondRedrawn > 1 && secondWithoutAnimation <= 5, $"The coin taken on frame {second}, right after the first one's drain, shows sky {secondRedrawn} frames later, {secondWithoutAnimation} of them without an animation commit, not within 2 to 5 such frames.");
    }

    // A camera that scrolls right at 8 pixels a frame over runner-lift's level with coins, and a program that takes
    // the first coin of row 3 that comes 64 pixels into the screen, then the coin at column 82 once the test sets
    // takeSecond.
    private const string RunningCoinGame = """
        import RetroSharp.Portable2D;

        SceneAsset Level = Scene.Load("Part2.tmx");

        enum TileKind { None, Coin }

        void Main()
        {
            Video.Init();
            Camera.Init(320, 0, 30);
            u8 coins = 0;
            u8 takeSecond = 0;
            i16 coinX = 0;
            i16 x = 0;
            while (true)
            {
                if (x < 2400)
                {
                    x = x + 8;
                }

                Camera.SetPosition(x, 0);
                if (coins == 0)
                {
                    coins = coins + (u8)Scene.Collect(x + 64, 48, 8, 8, TileKind.Coin);
                    coinX = x + 64;
                }
                else if (coins == 1 && takeSecond == 1)
                {
                    coins = coins + (u8)Scene.Collect(1312, 48, 8, 8, TileKind.Coin);
                }

                Video.WaitVBlank();
                Camera.Apply();
            }
        }
        """;

    public static TheoryData<string, object[], object[], string> RefusedWorlds => new()
    {
        {
            "a Coin collected into sky in one scene and into a Gem in the other",
            [Tile(0, ("name", "sky")), Tile(1, ("retrosharpCollision", "Solid")), Tile(2, ("kind", "Coin"), ("collected", "sky"))],
            [Tile(0, ("name", "sky")), Tile(1, ("retrosharpCollision", "Solid")), Tile(2, ("kind", "Coin"), ("collected", "gem")), Tile(3, ("kind", "Gem"), ("name", "gem"))],
            "The scenes collect tile kind Coin into replacement tiles of different kinds; give the replacement tiles one kind, or none, in every scene."
        },
    };

    // Worlds of 8x8 tile-pieces tiles, 8x4, ground on row 3, a Coin at column 1 of row 2 and tile 3 at column 4.
    [Theory]
    [MemberData(nameof(RefusedWorlds))]
    public void Collectible_worlds_the_nes_cannot_redraw_are_refused(string what, object[] first, object[] second, string message)
    {
        var data = Enumerable.Range(0, 8 * 4).Select(cell => (Column: cell % 8, Row: cell / 8) switch
        {
            { Row: 3 } => 2,
            { Row: 2, Column: 1 } => 3,
            { Row: 2, Column: 4 } => 4,
            _ => 1,
        }).ToArray();
        var directory = CollectiblePrograms.Worlds("tile-pieces", 8, 8, 4, (CollectiblePrograms.MapFileName, data, first), (CollectiblePrograms.SecondMapFileName, data, second));
        var source = """
            enum TileKind { None, Coin, Gem }

            SceneAsset First = Scene.Load("collectibles.tmj");
            SceneAsset Second = Scene.Load("second.tmj");

            void Main()
            {
                Scene.BeginActivate(First);
                while (!Scene.AdvanceActivation()) { }
                i16 taken = Scene.Collect(8, 16, 8, 8, TileKind.Coin);
                Scene.BeginActivate(Second);
                while (!Scene.AdvanceActivation()) { }
                while (true) { }
            }
            """;
        var error = DiagnosticAssert.ThrowsAt(
            () => Compile(source, directory),
            RetroSharp.Core.DiagnosticCodes.SdkOperationTarget,
            "Scene.Collect(8, 16, 8, 8, TileKind.Coin)");
        Assert.True(error.Message.Contains(message, StringComparison.Ordinal), $"{what}: {error.Message}");
    }

    private static object Tile(int id, params (string Name, string Value)[] properties) =>
        new { id, properties = properties.Select(property => new { name = property.Name, type = "string", value = property.Value }).ToArray() };

    // The sample's eight coins take one byte of the 32 the bits keep; a game that never collects has no such resource.
    [Fact]
    public void The_capacity_report_shows_the_ram_the_collectibles_take()
    {
        var directory = TestRepository.Directory(CollectiblesSampleScenario.SampleDirectory);
        var report = NesCapacityReportProjection.Create(Compile(File.ReadAllText(Path.Combine(directory, CollectiblesSampleScenario.SourcePath)), directory));
        var collectibles = Assert.Single(report.Resources, resource => resource.Name == "collectibles");
        Assert.Equal((1L, 32L, "bytes"), (collectibles.Used, collectibles.Capacity, collectibles.Unit));
        Assert.Matches(@"^Place fewer collectibles .* a scene holds at most 255\.$", collectibles.Remedy);
        Assert.Contains(report.Notes, note => note.StartsWith("collectibles is the RAM Scene.Collect", StringComparison.Ordinal) && note.Contains("of a fixed reserve of 32 bytes (255 collectibles)", StringComparison.Ordinal));

        var kinds = TestRepository.Directory("samples/tile-kinds");
        var plain = NesCapacityReportProjection.Create(Compile(File.ReadAllText(Path.Combine(kinds, "kinds.rcs")), kinds));
        Assert.DoesNotContain(plain.Resources, resource => resource.Name == "collectibles");
        Assert.DoesNotContain(plain.Notes, note => note.StartsWith("collectibles is", StringComparison.Ordinal));
    }

    // Whether the build streams its world through the packed camera, whose prepared columns the collectible
    // runtime patches.
    private static void AssertPackedCamera(NesRomBuildResult build)
    {
        Assert.True(build.Report.CodeSymbols.ContainsKey("nes_collect_patch_slots"),
            "The build no longer streams its scene through the packed camera; the test does not exercise it.");
    }

    private static NesRomBuildResult Compile(string source, string directory) =>
        ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory, sdkLibraryImports: [Portable2DTestLibrary.Import]);

    private sealed class Machine(NesRomBuildResult build) : TileChangeMachine
    {
        private readonly NesTestCpu cpu = new(build.Rom);
        private readonly Dictionary<string, ushort> variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
        private int checkedPpuWrites;
        private int checkedOamWrites;

        public override int RingColumns => 64;

        public override bool AnimatesShownTiles => true;

        /// <summary>The video memory addresses the last frame wrote through PPUDATA.</summary>
        public IReadOnlyList<ushort> LastFrameVramWrites { get; private set; } = [];

        /// <summary>A byte of CPU RAM.</summary>
        public int Ram(ushort address) => cpu.Ram(address);

        public void Poke(int address, int value) => cpu.SetRam((ushort)address, (byte)value);

        /// <summary>The test CPU, to trace what the frame boundary does.</summary>
        public NesTestCpu Cpu => cpu;

        /// <summary>The name-table writes the collectible queue holds.</summary>
        public int QueuedWrites => cpu.Ram(build.RamAddress("collectibles.QueueCount"));

        /// <summary>The address of the first edge list.</summary>
        public ushort EdgeList0 => build.RamAddress("collectibles.EdgeList0");

        /// <summary>A byte of the camera's state, by its field name.</summary>
        public int Camera(string field) => cpu.Ram(build.RamAddress($"camera.{field}"));

        /// <summary>The address of a byte of the packed camera's state, by its field name.</summary>
        public ushort PackedCameraAddress(string field) => build.RamAddress($"packed camera.{field}");

        /// <summary>A byte of the packed camera's state, by its field name.</summary>
        public int PackedCamera(string field) => cpu.Ram(PackedCameraAddress(field));

        public override ISet<string> Held => cpu.Held;

        public override int Byte(string variable) => cpu.Ram(variables[variable]);

        public override int Word(string variable) => (short)(cpu.Ram(variables[variable]) | cpu.Ram((ushort)(variables[variable] + 1)) << 8);

        // World column c lives in ring column c mod 64 of the two horizontal name tables, its rows from the
        // band's stream row, here the top, or below it where the image shows a scene shorter than the playfield from
        // its camera's start (#3666); rows from 30 are those of the lower four-screen name tables.
        public override int ShownTile(int column, int row) =>
            Cell(column, row - ImageStartRow);

        /// <summary>The scene row the name tables' row 0 shows: 0, or the start above a scene shorter than the playfield.</summary>
        public int ImageStartRow => build.Report.ImageStartRow;

        private int Cell(int column, int row) =>
            cpu.PpuVram((ushort)((row < 30 ? 0x2000 + row * 32 : 0x2800 + (row - 30) * 32) + ((column & 32) != 0 ? 0x400 : 0) + (column & 31)));

        public override void Frame(string context)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            Assert.True(cpu.ResetCount == 1, $"{context}: the game reset.");
            var unsafeWrites = cpu.PpuWrites.Skip(checkedPpuWrites)
                .Where(cpu.IsUnsafe)
                .ToArray();
            Assert.True(unsafeWrites.Length == 0, $"{context}: a PPU write reached the picture while it was drawn: {string.Join(", ", unsafeWrites.Take(4))}.");
            Assert.False(cpu.OamWrites.Skip(checkedOamWrites).Any(cpu.IsUnsafe),
                $"{context}: an OAM write reached the picture while it was drawn.");
            LastFrameVramWrites = cpu.PpuWrites.Skip(checkedPpuWrites)
                .Where(write => write.Register == 0x2007 && write.VramAddress is not null)
                .Select(write => write.VramAddress!.Value)
                .ToArray();
            checkedPpuWrites = cpu.PpuWrites.Count;
            checkedOamWrites = cpu.OamWrites.Count;
        }
    }
}
