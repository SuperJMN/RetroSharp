namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;
using static RetroSharp.MasterSystem.Tests.MasterSystemManagedGame;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;

/// <summary>
/// Scene.Collect on the Master System and the Game Gear (#1444): samples/collectibles as
/// <see cref="CollectiblesSampleScenario"/> plays it, over the activated world it declares and over a wider
/// world without activation; a coin and a cell at a level's right end; the values every target leaves (<see cref="CollectiblePrograms"/>), over one
/// world and over two it activates in turn; and the redraw queue.
/// </summary>
[LongRunning]
public sealed class MasterSystemCollectibleTests
{
    public static TheoryData<string> Cases => CollectiblePrograms.Names;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Coins_turn_into_sky_stay_taken_while_the_camera_scrolls_and_come_back_with_the_level(bool gameGear)
    {
        var path = TestRepository.Path($"{CollectiblesSampleScenario.SampleDirectory}/{CollectiblesSampleScenario.SourcePath}");
        var compiled = Compile(File.ReadAllText(path), Path.GetDirectoryName(path)!, gameGear);
        CollectiblesSampleScenario.Run(new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Coins_stay_taken_while_the_camera_streams_a_wide_world(bool gameGear)
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Path(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory, lastX) = CollectiblesSampleScenario.Variant(repository, width: 48, reactivates: false, animatedGround: false);
        var compiled = Compile(source, directory, gameGear);
        CollectiblesSampleScenario.Run(new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled)), lastX, reactivates: false);
    }

    // At the level's right end the camera's right cursor has wrapped to the level's first columns, so the redraw of a coin
    // taken or a cell changed there must count the columns from the left cursor as held, whether or not the camera
    // streams rows: over a level of 40 tiles, which Start activates before Camera.Follow or not (#1554), and over one
    // as wide activated after a first world, by A or in Start. Back at the left end, a cell changed and a coin taken
    // there show as soon (#1561).
    [Theory]
    [InlineData(false, 0, false)]
    [InlineData(true, 0, false)]
    [InlineData(false, 0, true)]
    [InlineData(true, 0, true)]
    [InlineData(false, 40, false)]
    [InlineData(false, 40, true)]
    public void A_coin_taken_and_a_cell_changed_at_the_right_end_of_a_level_show_at_once(bool gameGear, int firstWorldWidth, bool activatesInStart)
    {
        const int width = 40;
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Path(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory) = CollectiblesSampleScenario.RightEndVariant(repository, width, firstWorldWidth, activatesInStart);
        var compiled = Compile(source, directory, gameGear);
        CollectiblesSampleScenario.RunRightEnd(
            new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled)),
            width,
            screenWidth: gameGear ? 160 : 256,
            activatesLevel: firstWorldWidth != 0 && !activatesInStart);
    }

    // A level as tall as runner-lift's (#1503): the camera that follows the runner streams rows as well as columns.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Coins_and_changed_cells_stay_while_the_camera_streams_the_rows_of_a_tall_world(bool gameGear)
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Path(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory) = CollectiblesSampleScenario.TallVariant(repository);
        var compiled = Compile(source, directory, gameGear);
        CollectiblesSampleScenario.RunTall(new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled)));
    }

    // The camera streams the tall level's bottom right corner in diagonally (#1503): one Camera.Apply writes the corner's
    // column and its row, and the row's patch redraws the cell the column wrote. The Master System brings column 76 into
    // view at camera X 352 and row 26 at camera Y 16, column 72 at X 320; the Game Gear at 440, 64 and 408.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_corner_the_camera_streams_in_diagonally_keeps_its_coin_taken_and_its_cell_changed(bool gameGear)
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Path(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory) = CollectiblesSampleScenario.TallVariant(repository);
        var compiled = Compile(source, directory, gameGear);
        CollectiblesSampleScenario.RunDiagonalCorner(
            new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled)),
            gameGear ? [(440, 64), (408, 64)] : [(352, 16), (320, 16)]);
    }

    // Thirteen adjacent coins, five on the Game Gear, whose row is narrower, are a row of twenty-six tiles taken, and a
    // cell changed beside them: the row the camera streams in shows them taken and changed, and a change asked for the
    // row above goes to its own cell (#1728).
    // The bottom row's 8x8 rows, 28 and 29, wrap to the top of the 28 name-table rows, and the camera queues the first
    // at camera Y 32 on the Master System, 80 on the Game Gear.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_row_of_adjacent_coins_and_a_changed_cell_stream_in_taken_and_changed(bool gameGear)
    {
        var coins = gameGear ? 5 : 13;
        const int row = 14;
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Path(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory) = CollectiblesSampleScenario.QueuedRowVariant(repository, coins, row);
        var compiled = Compile(source, directory, gameGear);
        CollectiblesSampleScenario.RunQueuedRow(new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled)), coins, row, rowY: gameGear ? 80 : 32);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_taken_animated_coin_stays_sky_while_the_animation_runs(bool gameGear)
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Path(CollectiblesSampleScenario.SampleDirectory)))!;
        var (source, directory, _) = CollectiblesSampleScenario.Variant(repository, width: 32, reactivates: true, animatedGround: false, animatedCoin: true);
        var compiled = Compile(source, directory, gameGear);
        CollectiblesSampleScenario.RunAnimatedCoins(new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled)));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_collectible_program_leaves_its_values(string name) =>
        CollectiblePrograms.Assert(CollectiblePrograms.Named(name), (source, directory) => MasterSystemCodegenRun.Run(Compile("import RetroSharp.Portable2D;\n" + source, directory, gameGear: false)));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Each_world_collects_from_its_own_tables_and_activation_brings_every_collectible_back(bool gameGear) =>
        MasterSystemCodegenRun.Run(Compile("import RetroSharp.Portable2D;\n" + CollectiblePrograms.TwoWorldsProgram, CollectiblePrograms.TwoWorldDirectory, gameGear), maxFrames: 1200, gameGear: gameGear)
            .AssertValues(CollectiblePrograms.TwoWorldValues);

    // The program's selection keeps what Pick does, which the Game Boy emits Pick for once with `on` in a slot, while the
    // Master System inlines Pick and removes its arm: the routines that read the world's cells one at a time, Scene.Collect's
    // and, beside a query that reads the flags, Scene.SetTile's, still call the kind probe, which the build emits with
    // them, and with it the flag rows it reads, which a world the program activates holds as its own data (#2934).
    [Theory]
    [InlineData("", "u8 got = Scene.Collect(0, 0, 8, 8, TileKind.Coin);", "", "done=1", false)]
    [InlineData("", "u8 got = Scene.Collect(0, 0, 8, 8, TileKind.Coin);", "", "done=1", true)]
    [InlineData("Scene.BeginActivate(Level); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }", "u8 got = Scene.Collect(0, 0, 8, 8, TileKind.Coin);", "", "done=1", false)]
    [InlineData("Scene.BeginActivate(Level); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }", "u8 got = Scene.Collect(0, 0, 8, 8, TileKind.Coin);", "", "done=1", true)]
    [InlineData("", "bool set = Scene.SetTile(0, 0, \"sky\");", "u8 floor = Scene.AabbTiles(512, 24, 8, 8, 1);", "floor=1 done=1", false)]
    [InlineData("", "bool set = Scene.SetTile(0, 0, \"sky\");", "u8 floor = Scene.AabbTiles(512, 24, 8, 8, 1);", "floor=1 done=1", true)]
    public void A_tile_change_only_an_inlined_argument_removes_still_builds_and_runs(string start, string removed, string kept, string values, bool gameGear)
    {
        var source = $$"""
            import RetroSharp.Portable2D;
            SceneAsset Level = Scene.Load("collectibles.tmj");
            enum TileKind { None, Coin, Gem, Dust }
            void Pick(bool on)
            {
                if (on) { {{removed}} }
            }
            void Main()
            {
                Video.Init();
                {{start}}
                Video.WaitVBlank();
                Pick(false);
                Pick(false);
                {{kept}}
                u8 done = 1;
                while (true) { Video.WaitVBlank(); Pick(false); Pick(false); }
            }
            """;
        MasterSystemCodegenRun.Run(Compile(source, CollectiblePrograms.ValueWorldDirectory, gameGear), gameGear: gameGear).AssertValues(values);
    }

    // While a world activation is pending a collect takes nothing and a change is refused, so neither reaches the
    // new world, which the Master System and the Game Gear copy over several frames (#1694).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void While_an_activation_is_pending_a_collect_takes_nothing_and_a_change_is_refused(bool gameGear)
    {
        var compiled = Compile("import RetroSharp.Portable2D;\n" + CollectiblePrograms.PendingActivationProgram, CollectiblePrograms.TwoWorldDirectory, gameGear);
        CollectiblePrograms.AssertPendingActivation(new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled)));
    }

    // A 16x16 coin is four name-table writes; the queue holds eight a VBlank.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_box_over_more_coins_than_one_vblank_redraws_takes_the_rest_next(bool gameGear)
    {
        var compiled = Compile(CollectiblePrograms.QueueGame, CollectiblePrograms.QueueWorldDirectory, gameGear);
        CollectiblePrograms.AssertQueue(new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled)), coinsPerFrame: 2);
    }

    // A program that never waits drains the coin queue where it applies its camera, inside a VBlank (#1807), beside
    // the animated tiles' upload when its ground is animated.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_program_that_never_waits_drains_the_coin_queue_inside_a_vblank(bool gameGear, bool animatedGround)
    {
        // Both worlds 16 tiles of 16 wide, as the queue world is, as wide as the screen (#3604).
        var directory = animatedGround ? CollectiblePrograms.AnimatedQueueWorld(16) : CollectiblePrograms.QueueWorldDirectory;
        var compiled = Compile(CollectiblePrograms.NoWaitGame(columns: 32), directory, gameGear);
        CollectiblePrograms.AssertNoWaitQueue(new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled)));
    }

    // A game without Scene.SetTile whose camera steps right a column each game frame (#1514): every step streams a
    // column, the animated ground is due every frame, 16 draws fill the 64 hardware sprites and a box on the screen
    // takes two coins each step, a full queue of 8 writes; from the 24th world column on, every column the camera brings
    // in holds four coins the first frames took off the screen, so its commit redraws them too. Every video write lands
    // where the VDP takes it: the drain and the upload that the VBlank's budget has no job left for wait for the next one.
    // Streamed, 64 8x8 draws change frame every game frame, so the sprites' tiles upload in every frame wait too; the
    // (u8) keeps each frame number the byte sum the test measured before #1523: at the i16 the draw takes, 64 word
    // divisions a frame slow the walk.
    [Theory]
    [InlineData(false, false, 12)]
    [InlineData(true, false, 12)]
    [InlineData(false, true, 2)]
    public void Columns_with_taken_coins_stream_within_a_vblank_with_a_full_queue_an_upload_and_64_sprites(bool gameGear, bool streamed, int filledSteps)
    {
        // Coins down the top four rows of every column, ground animated every tick along the bottom row. The Game Gear
        // shows nine rows of 16x16 cells, which it must not scroll vertically.
        var rows = gameGear ? 9 : 12;
        var directory = CollectiblePrograms.Worlds("collectibles", 16, 48, rows,
            (CollectiblePrograms.MapFileName, Enumerable.Range(0, 48 * rows).Select(cell => (cell / 48) switch
            {
                var row when row == rows - 1 => 2,
                < 4 => 3,
                _ => 1,
            }).ToArray(),
            [
                new { id = 0, properties = new object[] { new { name = "name", type = "string", value = "sky" } } },
                new { id = 1, properties = new object[] { new { name = "retrosharpCollision", type = "string", value = "Solid" } }, animation = new[] { new { tileid = 1, duration = 16 }, new { tileid = 0, duration = 16 } } },
                new { id = 2, properties = new object[] { new { name = "kind", type = "string", value = "Coin" }, new { name = "collected", type = "string", value = "sky" } } },
            ]));
        // Streamed, 200 frames after an empty one, too many to keep in the video memory: each a dot, then its number in
        // the bits of the next eight pixels.
        var asset = streamed
            ? $"SpriteAsset Hero = Sprite.Asset(\"{Path.Combine(MasterSystemSpriteAssetTests.WritePng("dots.png", 201 * 8, 8, Dot), "dots.png")}\", 8, 8, 1);"
            : $"SpriteAsset Hero = Sprite.Asset(\"{Path.Combine(TestRepository.Path("samples/shared/managed-world"), "hero.png")}\", 16, 16);";
        var draws = streamed
            ? string.Concat(Enumerable.Range(0, 64).Select(draw =>
                $"            Sprite.DrawWorld(Hero, cameraX + {16 + draw % 8 * 24}, {32 + draw / 8 * 16}, (u8)(1 + (spin + {draw * 3}) % 200));\n"))
            : string.Concat(Enumerable.Range(0, 16).Select(draw =>
                $"            Sprite.DrawWorld(Hero, cameraX + {16 + draw * 8}, {32 + draw % 4 * 16}, 0);\n"));
        var source = $$"""
            import RetroSharp.Portable2D;

            {{asset}}
            SceneAsset Level = Scene.Load("{{CollectiblePrograms.MapFileName}}");

            enum TileKind { None, Coin }

            struct WalkGame : IGame
            {
                i16 cameraX;
                u8 column;
                u8 ahead;
                u8 full;
                u8 spin;

                void Start() { Camera.Init(96, 0, {{rows * 2}}); }

                void Update()
                {
                    spin += 1;
                    // First the coins of world columns 24 to 47, a column a frame, off the screen, which queue no write.
                    if (column < 24)
                    {
                        i16 x = 384 + (i16)column * 16;
                        ahead += (u8)Scene.Collect(x, 0, 16, 32, TileKind.Coin);
                        ahead += (u8)Scene.Collect(x, 32, 16, 32, TileKind.Coin);
                        column += 1;
                    }
                    else if (cameraX < 504)
                    {
                        u8 taken = (u8)Scene.Collect(cameraX + 96, 0, 16, 32, TileKind.Coin);
                        taken += (u8)Scene.Collect(cameraX + 96, 32, 16, 32, TileKind.Coin);
                        if (taken == 2) { full += 1; }
                        cameraX += 8;
                        Camera.SetPosition(cameraX, 0);
                    }
                }

                void Draw()
                {
            {{draws}}    }
            }

            void Main()
            {
                WalkGame game;
                Game.Run(ref game);
            }
            """;
        var compiled = Compile(source, directory, gameGear);
        var machine = new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled));
        // 87 game frames; one that draws 64 streamed sprites takes about four frames.
        for (var i = 0; i < 480; i++)
        {
            machine.Frame($"frame {i + 1}");
        }

        Assert.Equal(96, machine.Byte("game.ahead"));
        Assert.Equal(504, machine.Word("game.cameraX"));
        // The box fills the queue on every step until the camera brings in the columns of taken coins, whose redraws
        // leave the queue for the steps after the walk; on the way, at least a dozen steps fill it. Streamed, the
        // sprites' upload and the column take both jobs of every step, so the queue the first steps filled stays full.
        Assert.True(machine.Byte("game.full") >= filledSteps, $"Only {machine.Byte("game.full")} steps filled the queue; the test no longer loads the VBlank.");
        // A column the camera brought in shows its coins taken: its top rows show the sky of the row below them.
        Assert.All(Enumerable.Range(0, 8), row => Assert.Equal(machine.ShownTile(80, 8), machine.ShownTile(80, row)));

        static (byte R, byte G, byte B)? Dot(int x, int y)
        {
            var frame = x / 8;
            var bit = (y * 8) + (x % 8) - 1;
            return frame != 0 && (bit < 0 || (bit < 8 && ((frame >> bit) & 1) != 0)) ? (255, 0, 0) : null;
        }
    }

    // The sample's eight coins take one byte of the 32 the bits keep; its camera follows the runner over a scene no taller
    // than the screen, so it streams no row and takes no row RAM (#3654), while one that streams rows over a tall world
    // takes the RAM of its row runtime too (#1503, #3389); a game that never collects has no such resource.
    [Fact]
    public void The_capacity_report_shows_the_ram_the_collectibles_take()
    {
        var path = TestRepository.Path($"{CollectiblesSampleScenario.SampleDirectory}/{CollectiblesSampleScenario.SourcePath}");
        var report = MasterSystemCapacityReportProjection.Create(Compile(File.ReadAllText(path), Path.GetDirectoryName(path)!, gameGear: false), MasterSystemProfile.MasterSystem);
        var collectibles = Assert.Single(report.Resources, resource => resource.Name == "collectibles");
        Assert.Equal((1L, 32L, "bytes"), (collectibles.Used, collectibles.Capacity, collectibles.Unit));
        Assert.Matches(@"^Place fewer collectibles .* a scene holds at most 255\.$", collectibles.Remedy);
        Assert.Contains(report.Notes, note => note.StartsWith("collectibles is the RAM Scene.Collect", StringComparison.Ordinal) && note.Contains("of a fixed reserve of 32 bytes (255 collectibles)", StringComparison.Ordinal));
        Assert.DoesNotContain(report.Notes, note => note.StartsWith("collectible rows", StringComparison.Ordinal));

        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Path(CollectiblesSampleScenario.SampleDirectory)))!;
        var (tallSource, tallDirectory) = CollectiblesSampleScenario.TallVariant(repository);
        var tallBuild = Compile(tallSource, tallDirectory, gameGear: false);
        var tall = MasterSystemCapacityReportProjection.Create(tallBuild, MasterSystemProfile.MasterSystem);
        var rows = tallBuild.RamBlock("collectible_rows");
        Assert.Contains(tall.Notes, note => note.StartsWith("collectible rows:", StringComparison.Ordinal) && note.Contains($"{rows.Bytes} bytes of RAM from ${rows.Address:X4}", StringComparison.Ordinal));

        var kinds = TestRepository.Path("samples/tile-kinds/kinds.rcs");
        var plain = MasterSystemCapacityReportProjection.Create(Compile(File.ReadAllText(kinds), Path.GetDirectoryName(kinds)!, gameGear: false), MasterSystemProfile.MasterSystem);
        Assert.DoesNotContain(plain.Resources, resource => resource.Name == "collectibles");
    }

    // The row list is RAM only a camera that may write the scene's rows keeps (#4868). The sample's follow holds the
    // display while it places the camera over the level it activates, then writes the scene whole, row by row, so its
    // collected cells take the row list; a camera a program only steps over columns never writes a row and keeps none.
    [Fact]
    public void Only_a_camera_that_writes_the_scenes_rows_keeps_the_row_list()
    {
        var path = TestRepository.Path($"{CollectiblesSampleScenario.SampleDirectory}/{CollectiblesSampleScenario.SourcePath}");
        var follows = Compile(File.ReadAllText(path), Path.GetDirectoryName(path)!, gameGear: false);
        Assert.Contains(follows.LibraryRam, block => block.Name == "collectible_rows");

        var directory = CollectiblePrograms.Worlds("collectibles", 16, 48, 12,
            (CollectiblePrograms.MapFileName, Enumerable.Range(0, 48 * 12).Select(cell => cell / 48 < 4 ? 3 : 1).ToArray(),
            [
                new { id = 0, properties = new object[] { new { name = "name", type = "string", value = "sky" } } },
                new { id = 1, properties = new object[] { new { name = "retrosharpCollision", type = "string", value = "Solid" } } },
                new { id = 2, properties = new object[] { new { name = "kind", type = "string", value = "Coin" }, new { name = "collected", type = "string", value = "sky" } } },
            ]));
        var steps = Compile(
            $$"""
            import RetroSharp.Portable2D;

            SceneAsset Level = Scene.Load("{{CollectiblePrograms.MapFileName}}");

            enum TileKind { None, Coin }

            struct WalkGame : IGame
            {
                i16 cameraX;
                u8 taken;

                void Start() { Camera.Init(96, 0, 24); }

                void Update()
                {
                    taken += (u8)Scene.Collect(cameraX + 96, 0, 16, 32, TileKind.Coin);
                    cameraX += 8;
                    Camera.SetPosition(cameraX, 0);
                }

                void Draw() { }
            }

            void Main()
            {
                WalkGame game;
                Game.Run(ref game);
            }
            """,
            directory,
            gameGear: false);
        Assert.Contains(steps.LibraryRam, block => block.Name == "redraw_queue");
        Assert.DoesNotContain(steps.LibraryRam, block => block.Name == "collectible_rows");
    }

    private static MasterSystemCompileResult Compile(string source, string directory, bool gameGear) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem);

    private sealed class Machine(MasterSystemTestMachine machine, MasterSystemCompileResult build, IReadOnlyDictionary<string, ushort> variables) : TileChangeMachine
    {
        public override int RingColumns => 32;

        public override ISet<string> Held => machine.Held;

        // Button.A is the controller's button 2, Button.B its button 1, and Button.Start the console's Pause.
        public override string ButtonA => "2";

        public override string ButtonB => "1";

        public override string ButtonStart => "pause";

        public override int Byte(string variable) => machine.Peek(variables[variable]);

        public override int Word(string variable) => SignedWord(machine, variables[variable]);

        // The world cell where the name table holds it (MasterSystemCameraTests.WorldCellTile).
        public override int ShownTile(int column, int row) => MasterSystemCameraTests.WorldCellTile(machine, build, column, row);

        public override void Frame(string context) => AssertSafe(Step(machine, QuietLine), context);
    }
}
