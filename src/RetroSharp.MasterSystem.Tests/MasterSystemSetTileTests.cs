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
/// Scene.SetTile on the Master System and the Game Gear (#1502): samples/tile-switches as
/// <see cref="TileSwitchesSampleScenario"/> plays it; the values every target leaves (<see cref="SetTilePrograms"/>),
/// over one world and over two it activates in turn; the redraw queue; and the capacity report.
/// </summary>
[LongRunning]
public sealed class MasterSystemSetTileTests
{
    public static TheoryData<string> Cases => SetTilePrograms.Names;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_switch_opens_the_gate_which_stays_open_while_the_camera_scrolls_and_closes_with_the_level(bool gameGear)
    {
        var path = TestRepository.Path($"{TileSwitchesSampleScenario.SampleDirectory}/{TileSwitchesSampleScenario.SourcePath}");
        var compiled = Compile(File.ReadAllText(path), Path.GetDirectoryName(path)!, gameGear);
        TileSwitchesSampleScenario.Run(new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_gate_stays_open_while_the_camera_streams_a_wide_world(bool gameGear)
    {
        var repository = Path.GetDirectoryName(Path.GetDirectoryName(TestRepository.Path(TileSwitchesSampleScenario.SampleDirectory)))!;
        var (source, directory, lastX) = TileSwitchesSampleScenario.Variant(repository, width: 48, reactivates: false, animatedGround: false);
        var compiled = Compile(source, directory, gameGear);
        TileSwitchesSampleScenario.Run(new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled)), lastX, reactivates: false);
    }

    // A program that sets tiles pays a count test on each box query while no change is kept, and a test of the rows
    // the changes cover while some are, none on the box's rows (#3933). The baseline is the same query in a program
    // without Scene.SetTile; the bounds hold the count test, about 30 T-states, and with it the rows test, under 150 more.
    [Fact]
    public void A_box_query_costs_a_count_test_while_no_change_is_kept_and_a_rows_test_while_none_is_on_its_rows()
    {
        var with = MasterSystemCodegenRun.Run(Compile("import RetroSharp.Portable2D;\n" + SetTilePrograms.CostProgram, SetTilePrograms.ValueWorldDirectory, gameGear: false));
        var without = MasterSystemCodegenRun.Run(Compile("import RetroSharp.Portable2D;\n" + SetTilePrograms.CostBaseline, SetTilePrograms.ValueWorldDirectory, gameGear: false));
        with.AssertValues("far=1 near=1");
        var baseline = without.SpanCycles(1);
        with.AssertSpanWithin(baseline + 50, "a 16x16 Scene.AabbTiles with no change kept", from: 1);
        with.AssertSpanWithin(baseline + 200, "a 16x16 Scene.AabbTiles with a change kept off its rows", from: 3);
    }

    [Fact]
    public void Two_worlds_without_queries_build_and_change_tiles() =>
        MasterSystemCodegenRun.Run(Compile("import RetroSharp.Portable2D;\n" + SetTilePrograms.TwoWorldsWithoutQueriesProgram, SetTilePrograms.TwoWorldDirectory, gameGear: false), maxFrames: 1200)
            .AssertValues(SetTilePrograms.TwoWorldsWithoutQueriesValues);

    // A managed game that changes a tile, or collects, after Scene.Activate in the same Update stops the build.
    [Theory]
    [InlineData("Scene.SetTile(16, 0, \"wall\");", "Scene.SetTile")]
    [InlineData("coins += (u8)Scene.Collect(0, 0, 8, 8, TileKind.Coin);", "Scene.Collect")]
    public void A_change_after_world_activate_in_the_same_update_is_refused(string change, string call)
    {
        var error = Assert.ThrowsAny<Exception>(() => Compile(SetTilePrograms.ActivateThenChangeGame(change), SetTilePrograms.ValueWorldDirectory, gameGear: false));
        Assert.Contains(SetTilePrograms.ActivateThenChangeMessage(call), error.Message, StringComparison.Ordinal);
    }

    // A column the camera streams is staged in RAM when the camera's step queues it, with its collected and changed
    // cells, and the vertical blank copies it (#4715), as it copies a staged row: nine changed cells of one authored
    // column and five of one authored row all take, and show once the camera streams them in.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_streamed_column_and_a_streamed_row_show_every_changed_cell_they_hold(bool gameGear) =>
        SetTilePrograms.AssertCrowdedEdges(Run(SetTilePrograms.CrowdedEdgesGame, SetTilePrograms.CrowdedEdgesWorldsDirectory, gameGear));

    // A row a camera streams over a tall world is staged outside the VBlank and its list holds a name-table address
    // once, so it takes a change in every cell it shows: four cells of one authored row, one of the next row and one
    // far away all take (#2232).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_streamed_row_takes_a_change_in_every_cell_it_holds(bool gameGear) =>
        SetTilePrograms.AssertRowCap(Run(SetTilePrograms.RowCapGame, SetTilePrograms.RowWorldDirectory, gameGear), cellsPerRow: 4);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_world_no_camera_streams_takes_a_change_in_every_cell_of_a_column(bool gameGear) =>
        SetTilePrograms.AssertUnstreamedColumn(Run(SetTilePrograms.UnstreamedColumnGame, SetTilePrograms.QueueWorldDirectory, gameGear));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Camera_queries_read_the_changed_cells_under_a_scrolled_camera(bool gameGear) =>
        SetTilePrograms.AssertScrolledCamera(Run(SetTilePrograms.ScrolledCameraGame, SetTilePrograms.ColumnWorldDirectory, gameGear));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_change_past_256_columns_is_not_held_back_by_the_queued_column_that_shares_its_low_byte(bool gameGear)
    {
        var compiled = Compile(SetTilePrograms.FarQueuedGame, SetTilePrograms.FarWorldDirectory, gameGear);
        var machine = new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled));
        SetTilePrograms.AssertFarQueued(machine, machine.Peek, compiled.RamAddress("column list.List"));
    }

    public static TheoryData<bool, string> RuntimeSetCases
    {
        get
        {
            var data = new TheoryData<bool, string>();
            foreach (var gameGear in new[] { false, true })
            {
                foreach (var name in RuntimeTilemapSetCases.MasterSystemNames)
                {
                    data.Add(gameGear, name);
                }
            }

            return data;
        }
    }

    // Tilemap.Set with run-time arguments waits for the frame boundary, as on every other target (#1806).
    [Theory]
    [MemberData(nameof(RuntimeSetCases))]
    public void A_runtime_tilemap_set_is_written_at_the_frame_boundary_as_on_every_target(bool gameGear, string name) =>
        RuntimeTilemapSetCases.Assert(name, Run(RuntimeTilemapSetCases.Source(name, MasterSystemTarget.Capabilities.TilemapQueueCapacity), RuntimeTilemapSetCases.Directory(name), gameGear));

    // A glyph's cell takes the background palette and a cell of a sprite's tile drawn as background the sprite palette,
    // by the name table's attribute bit 3 (#3232): the screen's colors do not tell the palettes apart when they differ
    // only by order.
    [Fact]
    public void A_glyph_takes_the_background_palette_beside_a_sprite_tile_drawn_as_background()
    {
        var compiled = Compile(
            RuntimeTilemapSetCases.Source(RuntimeTilemapSetCases.PrintBesideSpriteCase, MasterSystemTarget.Capabilities.TilemapQueueCapacity),
            RuntimeTilemapSetCases.Directory(RuntimeTilemapSetCases.PrintBesideSpriteCase),
            gameGear: false);
        var machine = NewMachine(compiled, gameGear: false)!;
        for (var frame = 0; frame < 60; frame++)
        {
            machine.RunFrame();
        }

        int Palette(int column, int row) => machine.Vram(MasterSystemVram.NameTable + (((row * 32) + column) * 2) + 1, 1)[0] & 0x08;
        Assert.Equal((0x08, 0), (Palette(1, 1), Palette(4, 7)));
    }

    // A glyph color the blank cell shows, white at entry 0 before any Palette.Set, shares entry 0, so a font of white and
    // fifteen other colors fits the fifteen entries left, and no color of it is lost.
    [Fact]
    public void A_glyph_color_of_the_blank_cell_shares_entry_0()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-font-blank-").FullName;
        TestPng.Write(Path.Combine(directory, "font.png"), 8, 8, (x, y) =>
        {
            var level = ((y * 8) + x) % 16;
            return level == 0
                ? ((byte R, byte G, byte B)?)(255, 255, 255)
                : ((byte)((level & 3) * 0x55), (byte)(((level >> 2) & 3) * 0x55), 0);
        });

        var compiled = Compile(
            """
            import RetroSharp.Portable2D;
            FontAsset Ui = Font.Asset("font.png", "A");
            void Main() { Video.Init(); Text.Print(Ui, 2, 2, "A"); while (true) { Video.WaitVBlank(); } }
            """,
            directory,
            gameGear: false);

        Assert.DoesNotContain(compiled.Warnings, warning => warning.Message.StartsWith("Font 'Ui'", StringComparison.Ordinal));
    }

    // A glyph color shows in the entry of its identity, its perceptual level on the machine, before an entry nearer in RGB (#3253):
    // Palette.Set fixes entry 1 to #550000, whose perceptual red level #7D0000 has, while #7E0000, a level above, takes a free
    // entry. The glyph's upper half, #7D0000, shows #550000, not the #AA0000 of its lower half one step away in RGB.
    [Fact]
    public void A_glyph_color_takes_the_entry_of_its_level_before_a_nearer_one()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-font-levels-").FullName;
        TestPng.Write(Path.Combine(directory, "font.png"), 8, 8, (_, y) => ((byte R, byte G, byte B)?)((byte)(y < 4 ? 0x7D : 0x7E), (byte)0, (byte)0));
        var machine = Run(
            """
            import RetroSharp.Portable2D;
            FontAsset Ui = Font.Asset("font.png", "A");
            void Main() { Video.Init(); Palette.Set(1, 0x01); Text.Print(Ui, 2, 2, "A"); while (true) { Video.WaitVBlank(); } }
            """,
            directory,
            gameGear: false);
        for (var frame = 0; frame < 60; frame++)
        {
            machine.Frame($"frame {frame}");
        }

        Assert.Equal((0x550000u, 0xAA0000u), (machine.ScreenPixel(16, 16), machine.ScreenPixel(16, 20)));
    }

    private const string ApplyThenChangeProgram = """
        import RetroSharp.Portable2D;

        void Main()
        {
            Video.Init();
            Scene.Load("settile.tmj");
            Camera.Init(96, 0, 30);
            Camera.SetPosition(16, 8);
            Camera.Apply();
            u8 frames = 0;
            while (true)
            {
                Video.WaitVBlank();
                if (frames == 2)
                {
                    Camera.SetPosition(16, 16);
                    Camera.Apply();
                    Scene.SetTile(64, 208, "coin");
                }

                if (frames < 200) { frames += 1; }
            }
        }
        """;

    // A program that applies its own camera and changes a cell on a diagonal step right after: the cells that step's
    // column and its row share are in the column's list, which the change fills, and the row's list filled when the step
    // queued the row does not hold them, so the change joins the row's list too, or the staged row, written after the
    // column, would show the cell unchanged.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_cell_changed_right_after_an_explicit_camera_apply_shows_with_the_column_and_the_row_it_queued(bool gameGear)
    {
        // The cell of the leading column of the step and of the bottom row it brings into view: world column 34 and row
        // 26 on the Master System, column 22 and row 20 on the Game Gear.
        var (column, row, y) = gameGear ? (22, 20, 160) : (34, 26, 208);
        var compiled = Compile(ApplyThenChangeProgram
            .Replace("Camera.SetPosition(16, 16);", "Camera.SetPosition(24, 16);")
            .Replace("Scene.SetTile(64, 208, \"coin\");", $"Scene.SetTile({column * 8}, {y}, \"coin\");"), SetTilePrograms.RowWorldDirectory, gameGear);
        var machine = NewMachine(compiled, gameGear)!;
        for (var frame = 0; frame < 40; frame++)
        {
            machine.RunFrame();
        }

        int Tile(int column) => machine!.Vram(MasterSystemVram.NameTable + ((row * 32) + column) * 2, 1)[0];
        Assert.NotEqual(Tile(12), Tile(column % 32));
    }

    // A cell of the column a step queued, above the row it queued, changed twice right after the camera's application:
    // both changes go into the staged column, which the commit copies, so the cell shows the last one (#4715).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_cell_changed_twice_right_after_an_explicit_camera_apply_shows_its_last_tile_with_the_column(bool gameGear)
    {
        const int Row = 10;
        var column = gameGear ? 22 : 34;
        var compiled = Compile(ApplyThenChangeProgram
            .Replace("Camera.SetPosition(16, 8);", "Camera.SetPosition(16, 8);\n    Scene.SetTile(64, 80, \"ground\");\n    Scene.SetTile(96, 80, \"coin\");")
            .Replace("Camera.SetPosition(16, 16);", "Camera.SetPosition(24, 16);")
            .Replace("Scene.SetTile(64, 208, \"coin\");", $"Scene.SetTile({column * 8}, 80, \"coin\");\n            Scene.SetTile({column * 8}, 80, \"ground\");"), SetTilePrograms.RowWorldDirectory, gameGear);
        var machine = NewMachine(compiled, gameGear)!;
        for (var frame = 0; frame < 40; frame++)
        {
            machine.RunFrame();
        }

        int Tile(int column) => machine!.Vram(MasterSystemVram.NameTable + ((Row * 32) + column) * 2, 1)[0];
        // The cells the program changed while the camera stood still: ground at column 8, a coin at column 12. The
        // cell changed twice has its left half in the column the step queued, as the test above says, and its right
        // half in none the name table holds yet.
        Assert.NotEqual(Tile(8), Tile(12));
        Assert.Equal(Tile(8), Tile(column % 32));
    }

    // A program that walks its camera 19 rows down a deep world, changes a cell right of the screen on rows the name
    // table holds past its wrap, steps three columns right, over the cell's two, and then changes a cell of those columns
    // on the screen.
    private const string WrappedColumnProgram = """
        import RetroSharp.Portable2D;

        void Main()
        {
            Video.Init();
            Scene.Load("settile.tmj");
            Camera.Init(96, 0, 30);
            Camera.SetPosition(16, 8);
            Camera.Apply();
            Scene.SetTile(64, 176, "coin");
            u8 frames = 0;
            i16 x = 16;
            i16 y = 8;
            while (true)
            {
                Video.WaitVBlank();
                if (frames >= 2 && y < 160)
                {
                    y += 8;
                    Camera.SetPosition(16, y);
                    Camera.Apply();
                }

                if (frames == 30) { Scene.SetTile(COLUMN, 240, "coin"); }
                if (frames >= 32 && frames < 35)
                {
                    x += 8;
                    Camera.SetPosition(x, 160);
                    Camera.Apply();
                }

                if (frames == 40) { Scene.SetTile(COLUMN, 208, "coin"); }
                if (frames < 200) { frames += 1; }
            }
        }
        """;

    // The staged column holds a tile for each name-table row, so a column the camera brings in 20 rows down wraps in it
    // as it wraps in the name table: a cell changed on the rows past the wrap shows with the column. The commit frees
    // the column's list, so a later change of the last column written, on the screen by then, is drawn through the queue
    // (#4715).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_column_staged_across_the_name_tables_wrap_shows_its_changed_cells_and_takes_a_change_once_written(bool gameGear)
    {
        // The second column the steps bring into view, the left one of the cells the program changes there; the third,
        // the last the camera commits, is their right one.
        var column = gameGear ? 24 : 36;
        var compiled = Compile(WrappedColumnProgram.Replace("COLUMN", $"{column * 8}"), SetTilePrograms.DeepRowWorldDirectory, gameGear);
        var machine = NewMachine(compiled, gameGear)!;
        for (var frame = 0; frame < 60; frame++)
        {
            machine.RunFrame();
        }

        // World row 30 lies at name-table row 2, past the wrap; rows 22 and 26 at their own.
        int Tile(int row, int column) => machine!.Vram(MasterSystemVram.NameTable + ((row * 32) + column) * 2, 1)[0];
        var (left, right) = (Tile(22, 8), Tile(22, 9));
        Assert.NotEqual(left, Tile(22, 12));
        Assert.Equal(
            (left, right, left, right),
            (Tile(2, column % 32), Tile(2, (column + 1) % 32), Tile(26, column % 32), Tile(26, (column + 1) % 32)));
    }

    private static Machine Run(string source, string? directory, bool gameGear)
    {
        var compiled = Compile(source, directory, gameGear);
        return new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled));
    }

    // A program whose queries read no flags, as a kind read over a world without kinds, keeps no routine that reads
    // changed cells, and its kind reads answer None.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_kind_read_over_a_world_without_kinds_answers_none(bool gameGear) =>
        MasterSystemCodegenRun.Run(Compile("import RetroSharp.Portable2D;\n" + SetTilePrograms.NoKindsProgram, SetTilePrograms.QueueWorldDirectory, gameGear), gameGear: gameGear)
            .AssertValues(SetTilePrograms.NoKindsValues);

    public static TheoryData<bool, string> RedrawCases
    {
        get
        {
            var data = new TheoryData<bool, string>();
            foreach (var gameGear in new[] { false, true })
            {
                foreach (var name in WorldRedrawConformanceCases.All.Select(conformanceCase => conformanceCase.Name))
                {
                    data.Add(gameGear, name);
                }
            }

            return data;
        }
    }

    // What Scene.SetTile and Scene.Collect do not redraw on any target stops the build on the Master System and the Game Gear as on every other target, while what they redraw though
    // another target does not builds.
    [Theory]
    [MemberData(nameof(RedrawCases))]
    public void What_the_target_does_not_redraw_is_refused_alike_and_what_it_redraws_builds(bool gameGear, string name) =>
        WorldRedrawConformanceCases.Assert(
            WorldRedrawConformanceCases.Named(name),
            gameGear ? "Game Gear" : "Master System",
            (source, directory) => Compile("import RetroSharp.Portable2D;\n" + source, directory, gameGear));

    // The VBlank of a frame that streams a column holding four collected coins (the most a column redraws) and three
    // changed cells (the most Scene.SetTile allows), beside a full sprite table of 64 hardware sprites and the animated
    // ground's tile upload, a full queue of 8 tilemap writes from cells changed the frame before, or both, in a world as
    // tall as the screen: every video write lands where the VDP takes it, and the column shows its coins taken and its
    // cells changed. The camera walks over the column again and again, so some of its redraws fall on a frame whose
    // animated tiles are due, and every one on a frame whose queue is full; the drain and the upload that the VBlank's
    // budget has no job left for wait for the next one (#1514).
    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void A_column_with_collected_and_changed_cells_streams_within_a_busy_vblank(bool gameGear, bool animated, bool fullQueue)
    {
        // The Game Gear shows nine rows of 16x16 cells, which it must not scroll vertically.
        var rows = gameGear ? 9 : 12;
        var directory = CollectiblePrograms.Worlds("collectibles", 16, 48, rows,
            (SetTilePrograms.MapFileName, Enumerable.Range(0, 48 * rows).Select(cell => (Column: cell % 48, Row: cell / 48) switch
            {
                { Row: var row } when row == rows - 1 => 2,
                { Column: 20, Row: >= 1 and <= 4 } => 3,
                { Column: 47, Row: 0 } => 2,
                _ => 1,
            }).ToArray(),
            [
                new { id = 0, properties = new object[] { new { name = "name", type = "string", value = "sky" } } },
                !animated
                    ? new { id = 1, properties = new object[] { new { name = "retrosharpCollision", type = "string", value = "Solid" }, new { name = "name", type = "string", value = "ground" } } }
                    : (object)new { id = 1, properties = new object[] { new { name = "retrosharpCollision", type = "string", value = "Solid" }, new { name = "name", type = "string", value = "ground" } }, animation = new[] { new { tileid = 1, duration = 100 }, new { tileid = 0, duration = 100 } } },
                new { id = 2, properties = new object[] { new { name = "kind", type = "string", value = "Coin" }, new { name = "collected", type = "string", value = "sky" } } },
            ]));
        // Two cells the screen shows whenever column 20 streams in, from either side, change every frame, so the queue
        // holds its 8 writes when the column's VBlank comes.
        var queueFill = fullQueue
            ? """
                    else
                    {
                        attempts += 1;
                        bool odd = (frames & 1) != 0;
                        if (odd)
                        {
                            if (Scene.SetTile(200, 16, "ground")) { toggles += 1; }
                            Scene.SetTile(200, 32, "ground");
                            Scene.SetTile(440, 16, "ground");
                            Scene.SetTile(440, 32, "ground");
                        }
                        else
                        {
                            if (Scene.SetTile(200, 16, "sky")) { toggles += 1; }
                            Scene.SetTile(200, 32, "sky");
                            Scene.SetTile(440, 16, "sky");
                            Scene.SetTile(440, 32, "sky");
                        }
                    }
              """
            : "";
        var hero = Path.Combine(TestRepository.Path("samples/shared/managed-world"), "hero.png");
        var source = $$"""
            import RetroSharp.Portable2D;

            SpriteAsset Hero = Sprite.Asset("{{hero}}", 16, 16);
            SceneAsset Level = Scene.Load("settile.tmj");

            enum TileKind { None, Coin }

            class Target : ICameraTarget
            {
                i16 x;
                i16 y;

                pure i16 X() => x;
                pure i16 Y() => y;
            }

            class BusyGame : IGame
            {
                Target target;
                u8 frames;
                u8 coins;
                u8 changes;
                u16 toggles;
                u16 attempts;
                i16 step;

                void Start()
                {
                    target.x = 16;
                    target.y = 96;
                    step = 4;
                    Camera.Follow(target);
                }

                void Update()
                {
                    if (frames < 3)
                    {
                        coins += (u8)Scene.Collect(320, 16 + frames * 16, 16, 16, TileKind.Coin);
                        if (frames == 2) { coins += (u8)Scene.Collect(320, 64, 16, 16, TileKind.Coin); }
                        i16 y = 80 + frames * 16;
                        if (Scene.SetTile(320, y, "ground")) { changes += 1; }
                    }
            {{queueFill}}
                    target.x += step;
                    if (target.x > 700) { step = -4; }
                    if (target.x < 16) { step = 4; }
                    frames += 1;
                    if (frames == 0) { frames = 4; }
                }

                void Draw()
                {
                    Sprite.DrawWorld(Hero, target.x - 64 + 0, target.y - 32 + 0, 0);
                    Sprite.DrawWorld(Hero, target.x - 64 + 8, target.y - 32 + 16, 0);
                    Sprite.DrawWorld(Hero, target.x - 64 + 16, target.y - 32 + 32, 0);
                    Sprite.DrawWorld(Hero, target.x - 64 + 24, target.y - 32 + 48, 0);
                    Sprite.DrawWorld(Hero, target.x - 64 + 32, target.y - 32 + 0, 0);
                    Sprite.DrawWorld(Hero, target.x - 64 + 40, target.y - 32 + 16, 0);
                    Sprite.DrawWorld(Hero, target.x - 64 + 48, target.y - 32 + 32, 0);
                    Sprite.DrawWorld(Hero, target.x - 64 + 56, target.y - 32 + 48, 0);
                    Sprite.DrawWorld(Hero, target.x - 64 + 64, target.y - 32 + 0, 0);
                    Sprite.DrawWorld(Hero, target.x - 64 + 72, target.y - 32 + 16, 0);
                    Sprite.DrawWorld(Hero, target.x - 64 + 80, target.y - 32 + 32, 0);
                    Sprite.DrawWorld(Hero, target.x - 64 + 88, target.y - 32 + 48, 0);
                    Sprite.DrawWorld(Hero, target.x - 64 + 96, target.y - 32 + 0, 0);
                    Sprite.DrawWorld(Hero, target.x - 64 + 104, target.y - 32 + 16, 0);
                    Sprite.DrawWorld(Hero, target.x - 64 + 112, target.y - 32 + 32, 0);
                    Sprite.DrawWorld(Hero, target.x - 64 + 120, target.y - 32 + 48, 0);
                }
            }

            void Main()
            {
                BusyGame game;
                Game.Run(ref game);
            }
            """;
        var compiled = Compile(source, directory, gameGear);
        var machine = new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled));
        var sawColumn = false;
        for (var i = 0; i < 900; i++)
        {
            machine.Frame($"frame {i + 1}");
            // Every coin's top row shows sky and every changed cell's top row shows ground.
            if (machine.Byte("game.frames") >= 3
                && new[] { 2, 4, 6, 8 }.All(row => machine.ShownTile(40, row) == machine.ShownTile(0, 0))
                && new[] { 10, 12, 14 }.All(row => machine.ShownTile(40, row) == machine.ShownTile(0, (rows - 1) * 2)))
            {
                sawColumn = true;
            }
        }

        Assert.Equal(4, machine.Byte("game.coins"));
        if (fullQueue)
        {
            // The queue drains on every frame but those whose column wrote its edge list, so the changes keep going:
            // the run tries a change on hundreds of frames and the queue refuses only a few of them. How many frames
            // the loop runs depends on the frame's cost, not on the drain, so only a loose floor bounds it.
            var attempts = machine.Word("game.attempts");
            Assert.True(attempts >= 400, $"The loop tried only {attempts} changes.");
            Assert.InRange(attempts - machine.Word("game.toggles"), 0, 32);
        }

        Assert.Equal(3, machine.Byte("game.changes"));
        Assert.True(sawColumn, "The column with the taken coins and the changed cells never showed them; the test no longer streams it.");
    }

    // A camera over a world whose coins it collects walks diagonally at its full step. A step that crosses a tile edge
    // on both axes queues a column and a row, and the next vertical blank writes the column with its list and copies
    // the row the frame wait staged: both axes walk to the stop, and every video write lands where the VDP takes it
    // (#1791).
    [Fact]
    public void A_camera_walking_diagonally_at_its_full_step_over_a_world_with_coins_walks_both_axes()
    {
        var directory = CollectiblePrograms.Worlds("collectibles", 16, 64, 40,
            (SetTilePrograms.MapFileName, Enumerable.Range(0, 64 * 40).Select(cell => cell == 5 * 64 + 5 ? 2 : 1).ToArray(),
            [
                new { id = 0, properties = new object[] { new { name = "name", type = "string", value = "sky" } } },
                new { id = 1, properties = new object[] { new { name = "kind", type = "string", value = "Coin" }, new { name = "collected", type = "string", value = "sky" } } },
            ]));
        var source = $$"""
            import RetroSharp.Portable2D;

            SceneAsset Level = Scene.Load("settile.tmj");

            enum TileKind { None, Coin }

            class WalkGame : IGame
            {
                i16 x;
                i16 y;
                u8 coins;

                void Start() { Camera.Init(128, 0, 80); }

                void Update()
                {
                    if (x == 0) { coins += (u8)Scene.Collect(80, 80, 16, 16, TileKind.Coin); }
                    if (x < {{DiagonalCameraWalkProgram.StopX}}) { x += 8; }
                    if (y < {{DiagonalCameraWalkProgram.StopY}}) { y += 8; }
                    Camera.SetPosition(x, y);
                }

                void Draw() { }
            }

            void Main()
            {
                WalkGame game;
                Game.Run(ref game);
            }
            """;
        var compiled = Compile(source, directory, gameGear: false);
        var machine = new Machine(NewMachine(compiled, gameGear: false), compiled, Variables(compiled));
        var cameras = new List<(int X, int Y)>();
        for (var frame = 0; frame < 200; frame++)
        {
            machine.Frame($"frame {frame + 1}");
            cameras.Add(machine.Camera);
        }

        Assert.Equal(1, machine.Byte("game.coins"));
        DiagonalCameraWalkProgram.AssertBothAxesWalk(cameras, "Master System");
    }

    // The VBlank of a diagonal step over a world taller than the screen (#1503): the camera moves to and fro along the
    // diagonal on which a column holding three collected coins and a changed cell (the most a column of such a world
    // redraws) and a row holding three collected coins and a changed cell come into view together, beside a full sprite
    // table of 64 hardware sprites and a full queue of 8 tilemap writes from cells changed the frame before. One vertical
    // blank writes the column with its list and copies the row the frame wait staged, after the column: every video write
    // lands where the VDP takes it, both show their coins taken and their cells changed, and the queue keeps draining on
    // the VBlanks that redraw no cell.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_diagonal_step_with_collected_and_changed_cells_in_its_column_and_row_streams_within_a_busy_vblank(bool gameGear)
    {
        // Column 40 (world columns 80 and 81) and row 13 (world rows 26 and 27) come into view together at camera X 384
        // and Y 16 on the Master System, 472 and 64 on the Game Gear.
        var (x, y) = gameGear ? (472, 64) : (384, 16);
        var directory = CollectiblePrograms.Worlds("collectibles", 16, 48, 15,
            (SetTilePrograms.MapFileName, Enumerable.Range(0, 48 * 15).Select(cell => (Column: cell % 48, Row: cell / 48) switch
            {
                { Row: 14 } => 2,
                { Column: 40, Row: >= 5 and <= 8 } => 3,
                { Column: >= 32 and <= 33, Row: 13 } => 3,
                { Column: 47, Row: 0 } => 2,
                _ => 1,
            }).ToArray(),
            [
                new { id = 0, properties = new object[] { new { name = "name", type = "string", value = "sky" } } },
                new { id = 1, properties = new object[] { new { name = "retrosharpCollision", type = "string", value = "Solid" }, new { name = "name", type = "string", value = "ground" } } },
                new { id = 2, properties = new object[] { new { name = "kind", type = "string", value = "Coin" }, new { name = "collected", type = "string", value = "sky" } } },
            ]));
        var hero = Path.Combine(TestRepository.Path("samples/shared/managed-world"), "hero.png");
        var source = $$"""
            import RetroSharp.Portable2D;

            SpriteAsset Hero = Sprite.Asset("{{hero}}", 16, 16);
            SceneAsset Level = Scene.Load("settile.tmj");

            enum TileKind { None, Coin }

            class Target : ICameraTarget
            {
                i16 x;
                i16 y;

                pure i16 X() => x;
                pure i16 Y() => y;
            }

            class BusyGame : IGame
            {
                Target target;
                u8 frames;
                u8 coins;
                u8 changes;
                u16 toggles;
                i16 cameraX;
                i16 cameraY;
                i16 step;
                bool arrived;

                void Start()
                {
                    target.x = 16;
                    target.y = 16;
                    cameraX = {{x - 16}};
                    cameraY = {{y - 16}};
                    step = 2;
                    Camera.Follow(target);
                }

                void Update()
                {
                    if (frames < 4)
                    {
                        if (frames < 4) { coins += (u8)Scene.Collect(640, 80 + frames * 16, 16, 16, TileKind.Coin); }
                        if (frames == 0) { coins += (u8)Scene.Collect(512, 208, 16, 16, TileKind.Coin); }
                        if (frames == 1) { coins += (u8)Scene.Collect(528, 208, 16, 16, TileKind.Coin); }
                        if (frames == 0)
                        {
                            if (Scene.SetTile(640, 144, "ground")) { changes += 1; }
                        }
                        else if (frames == 1)
                        {
                            if (Scene.SetTile(640, 160, "ground")) { changes += 1; }
                        }
                        else if (frames == 2)
                        {
                            if (Scene.SetTile(576, 208, "ground")) { changes += 1; }
                        }
                        else
                        {
                            if (Scene.SetTile(640, 176, "ground")) { changes += 1; }
                        }
                    }
                    else
                    {
                        // Two cells the screen always shows change every frame, so the queue holds its 8 writes.
                        bool odd = (frames & 1) != 0;
                        if (odd)
                        {
                            if (Scene.SetTile(544, 96, "ground")) { toggles += 1; }
                            Scene.SetTile(544, 112, "ground");
                        }
                        else
                        {
                            if (Scene.SetTile(544, 96, "sky")) { toggles += 1; }
                            Scene.SetTile(544, 112, "sky");
                        }

                        // The camera reaches the diagonal's near end first, then moves to and fro along it.
                        if (Camera.X() == cameraX && Camera.Y() == cameraY)
                        {
                            arrived = true;
                        }

                        if (arrived)
                        {
                            cameraX += step;
                            cameraY += step;
                            if (cameraX >= {{x + 16}}) { step = -2; }
                            if (cameraX <= {{x - 16}}) { step = 2; }
                        }
                    }

                    Camera.SetPosition(cameraX, cameraY);
                    frames += 1;
                    if (frames == 0) { frames = 4; }
                }

                void Draw()
                {
                    Sprite.DrawWorld(Hero, cameraX + 8, cameraY + 8, 0);
                    Sprite.DrawWorld(Hero, cameraX + 16, cameraY + 24, 0);
                    Sprite.DrawWorld(Hero, cameraX + 24, cameraY + 40, 0);
                    Sprite.DrawWorld(Hero, cameraX + 32, cameraY + 56, 0);
                    Sprite.DrawWorld(Hero, cameraX + 40, cameraY + 8, 0);
                    Sprite.DrawWorld(Hero, cameraX + 48, cameraY + 24, 0);
                    Sprite.DrawWorld(Hero, cameraX + 56, cameraY + 40, 0);
                    Sprite.DrawWorld(Hero, cameraX + 64, cameraY + 56, 0);
                    Sprite.DrawWorld(Hero, cameraX + 72, cameraY + 8, 0);
                    Sprite.DrawWorld(Hero, cameraX + 80, cameraY + 24, 0);
                    Sprite.DrawWorld(Hero, cameraX + 88, cameraY + 40, 0);
                    Sprite.DrawWorld(Hero, cameraX + 96, cameraY + 56, 0);
                    Sprite.DrawWorld(Hero, cameraX + 104, cameraY + 8, 0);
                    Sprite.DrawWorld(Hero, cameraX + 112, cameraY + 24, 0);
                    Sprite.DrawWorld(Hero, cameraX + 120, cameraY + 40, 0);
                    Sprite.DrawWorld(Hero, cameraX + 128, cameraY + 56, 0);
                }
            }

            void Main()
            {
                BusyGame game;
                Game.Run(ref game);
            }
            """;
        var compiled = Compile(source, directory, gameGear);
        var machine = new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled));
        var sawBoth = false;
        for (var i = 0; i < 600; i++)
        {
            machine.Frame($"frame {i + 1}");

            // At the far end of the diagonal the screen shows the column's coins taken (sky) and its cells changed
            // (ground, which is no sky), and the row's.
            var sky = machine.ShownTile(0, 0);
            if (machine.Byte("game.frames") >= 4
                && machine.Word("game.cameraX") >= x + 8 && machine.Word("game.cameraY") >= y + 8
                && new[] { 10, 11, 12, 13, 14, 15, 16, 17 }.All(row => machine.ShownTile(80, row) == sky)
                && new[] { 18, 19, 20, 21, 22, 23 }.All(row => machine.ShownTile(80, row) != sky)
                && new[] { 64, 65, 66, 67 }.All(column => machine.ShownTile(column, 27) == sky)
                && new[] { 72, 73 }.All(column => machine.ShownTile(column, 27) != sky))
            {
                sawBoth = true;
            }
        }

        Assert.Equal((6, 4), (machine.Byte("game.coins"), machine.Byte("game.changes")));
        Assert.InRange(machine.Word("game.toggles"), 300, 600);
        Assert.True(sawBoth, "The column and the row with the taken coins and the changed cells never showed them; the test no longer streams them.");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_program_that_sets_tiles_leaves_its_values(string name) =>
        SetTilePrograms.Assert(SetTilePrograms.Named(name), (source, directory) => MasterSystemCodegenRun.Run(Compile("import RetroSharp.Portable2D;\n" + source, directory, gameGear: false)));

    [Fact]
    public void Removing_a_change_compacts_the_list_on_Game_Gear() =>
        SetTilePrograms.Assert(SetTilePrograms.Erase,
            (source, directory) => MasterSystemCodegenRun.Run(Compile("import RetroSharp.Portable2D;\n" + source, directory, gameGear: true), gameGear: true));

    // The kind read takes a word row, so it is not held to the 256 rows of a collected or changed cell.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_kind_read_reaches_a_cell_past_the_256th_8x8_row(bool gameGear) =>
        SetTilePrograms.Assert(
            SetTilePrograms.OverTallKind,
            (source, directory) => MasterSystemCodegenRun.Run(Compile("import RetroSharp.Portable2D;\n" + source, directory, gameGear), gameGear: gameGear));

    // Scene.Collect beside Scene.SetTile in a world wider than 256 8x8 columns.
    [Fact]
    public void Collect_and_changes_reach_their_far_cells_and_none_of_the_near_ones() =>
        SetTilePrograms.Assert(
            SetTilePrograms.FarCollect,
            (source, directory) => MasterSystemCodegenRun.Run(Compile("import RetroSharp.Portable2D;\n" + source, directory, gameGear: false)));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Each_activation_starts_its_world_with_no_tile_changed(bool gameGear) =>
        MasterSystemCodegenRun.Run(Compile("import RetroSharp.Portable2D;\n" + SetTilePrograms.TwoWorldsProgram, SetTilePrograms.TwoWorldDirectory, gameGear), maxFrames: 1200, gameGear: gameGear)
            .AssertValues(SetTilePrograms.TwoWorldValues);

    // Guards that an activation empties the redraw queue at all in a program that only changes tiles (#1698): the
    // queue is emptied twice, as the display goes off (gated on the queue being used, not on collecting) and at the
    // commit, and neither alone shows here, so the change taken as the activation began reaches the new world only
    // when both are missing.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_change_queued_as_an_activation_begins_does_not_reach_the_new_world(bool gameGear)
    {
        var compiled = Compile("import RetroSharp.Portable2D;\n" + CollectiblePrograms.PendingActivationChangesProgram, CollectiblePrograms.TwoWorldDirectory, gameGear);
        CollectiblePrograms.AssertChangeStaysInItsWorld(new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_activation_keeps_the_remembered_cells_as_the_game_left_them(bool gameGear) =>
        MasterSystemCodegenRun.Run(Compile("import RetroSharp.Portable2D;\n" + SetTilePrograms.RememberedProgram, SetTilePrograms.RememberedWorldDirectory, gameGear), maxFrames: 1600, gameGear: gameGear)
            .AssertValues(SetTilePrograms.RememberedValues);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_activation_keeps_the_remembered_collectibles_taken(bool gameGear) =>
        MasterSystemCodegenRun.Run(Compile("import RetroSharp.Portable2D;\n" + SetTilePrograms.RememberedCollectibleProgram, SetTilePrograms.RememberedCollectibleDirectory, gameGear), maxFrames: 1600, gameGear: gameGear)
            .AssertValues(SetTilePrograms.RememberedCollectibleValues);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_activation_keeps_the_remembered_collectibles_taken_across_scenes_of_different_tile_sizes(bool gameGear) =>
        MasterSystemCodegenRun.Run(Compile("import RetroSharp.Portable2D;\n" + SetTilePrograms.RememberedMixedCellSizesProgram, SetTilePrograms.RememberedMixedCellSizesDirectory, gameGear), maxFrames: 1600, gameGear: gameGear)
            .AssertValues(SetTilePrograms.RememberedMixedCellSizesValues);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_remembered_cell_shows_as_the_game_left_it_when_its_world_comes_back(bool gameGear, bool follows)
    {
        var compiled = Compile(SetTilePrograms.RememberedGame(follows), SetTilePrograms.RememberedWorldDirectory, gameGear);
        SetTilePrograms.AssertOneActivationACall(compiled.CodeMap?.FunctionCosts());
        SetTilePrograms.AssertRemembered(new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled)));
    }

    // A 16x16 tile is four name-table writes; the queue holds eight a VBlank.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Changes_past_what_one_vblank_redraws_are_refused_until_the_queue_drains(bool gameGear)
    {
        var compiled = Compile(SetTilePrograms.QueueGame, SetTilePrograms.QueueWorldDirectory, gameGear);
        SetTilePrograms.AssertQueue(new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled)), changesPerFrame: 2);
    }

    // Every place of the change list, against an independent model (#184).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_change_list_keeps_replaces_refuses_and_redraws_as_its_model(bool gameGear)
    {
        var compiled = Compile(SetTilePrograms.ListProgram, SetTilePrograms.QueueWorldDirectory, gameGear);
        SetTilePrograms.AssertList(new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_coin_set_tile_draws_shows_and_once_collected_shows_its_collected_tile(bool gameGear)
    {
        var compiled = Compile(SetTilePrograms.DropGame, SetTilePrograms.DropWorldDirectory, gameGear);
        SetTilePrograms.AssertDrop(new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled)));
    }

    // RetroSharp.Kinematics asks Camera queries, which read the changed cells too.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Camera_queries_read_the_changed_cells(bool gameGear)
    {
        var compiled = Compile(SetTilePrograms.CameraGame, SetTilePrograms.QueueWorldDirectory, gameGear);
        SetTilePrograms.AssertCamera(new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled)));
    }

    // A game that changes a cell at the right of the row world in Start, and one at the left, which the boot's camera
    // holds, then follows a target at the right: the boot holds the display while Camera.Follow places the camera on the
    // target, its left column in name-table column 28 on the Master System, and writes every column it holds from there,
    // and the right cell shows the coin in its place, four tiles other than the sky, while the left one's write shows
    // nowhere, though the place of its column holds another (#3389).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_cell_changed_before_the_camera_is_placed_on_its_target_shows_in_the_columns_the_place_writes(bool gameGear)
    {
        var source = """
            import RetroSharp.Portable2D;

            SceneAsset Level = Scene.Load("settile.tmj");

            class Target : ICameraTarget
            {
                i16 x;
                i16 y;

                pure i16 X() => x;
                pure i16 Y() => y;
            }

            class PlacedGame : IGame
            {
                Target target;
                u8 changes;

                void Start()
                {
                    if (Scene.SetTile(640, 0, "coin")) { changes += 1; }
                    if (Scene.SetTile(96, 0, "coin")) { changes += 1; }
                    target.x = 608;
                    target.y = 0;
                    Camera.Follow(target);
                }

                void Update() { }

                void Draw() { }
            }

            void Main()
            {
                PlacedGame game;
                Game.Run(ref game);
            }
            """;
        var compiled = Compile(source, SetTilePrograms.RowWorldDirectory, gameGear);
        var machine = new Machine(NewMachine(compiled, gameGear), compiled, Variables(compiled));
        for (var i = 0; i < 30; i++)
        {
            machine.Frame($"frame {i + 1}");
        }

        Assert.Equal(2, machine.Byte("game.changes"));
        int[] coin = [machine.ShownTile(80, 0), machine.ShownTile(81, 0), machine.ShownTile(80, 1), machine.ShownTile(81, 1)];
        Assert.Equal(4, coin.Distinct().Count());
        Assert.DoesNotContain(machine.ShownTile(82, 0), coin);
        Assert.Equal(
            [machine.ShownTile(82, 0), machine.ShownTile(82, 0), machine.ShownTile(82, 1), machine.ShownTile(82, 1)],
            [machine.ShownTile(76, 0), machine.ShownTile(77, 0), machine.ShownTile(76, 1), machine.ShownTile(77, 1)]);
    }

    [Fact]
    public void The_capacity_report_shows_the_tiles_world_set_tile_names_and_what_its_changes_cost()
    {
        var path = TestRepository.Path($"{TileSwitchesSampleScenario.SampleDirectory}/{TileSwitchesSampleScenario.SourcePath}");
        var compiled = Compile(File.ReadAllText(path), Path.GetDirectoryName(path)!, gameGear: false);
        var report = MasterSystemCapacityReportProjection.Create(compiled, MasterSystemProfile.MasterSystem);
        var changes = Assert.Single(report.Resources, resource => resource.Name == "tile-changes");
        Assert.Equal((2L, 32L, "tiles"), (changes.Used, changes.Capacity, changes.Unit));
        Assert.Matches(@"^Name fewer different tiles .* names at most 32\.$", changes.Remedy);
        Assert.Contains(report.Notes, note => note.StartsWith("tile-changes counts the tiles Scene.SetTile names, of at most 32.", StringComparison.Ordinal) && note.Contains($"keeps at most 25 changes, 76 bytes of RAM with their count, from ${compiled.RamBlock("tile_changes").Address:X4} among 76 bytes in the change list, beside", StringComparison.Ordinal));

        Assert.Contains($"camera columns: the camera streams columns over tiles the program collects or changes, so it stages the column it brings into view in 28 bytes of RAM at ${compiled.RamBlock("camera_staged_column").Address:X4}, outside the vertical blank.", report.Notes);

        var coins = TestRepository.Path($"{CollectiblesSampleScenario.SampleDirectory}/{CollectiblesSampleScenario.SourcePath}");
        var plain = MasterSystemCapacityReportProjection.Create(Compile(File.ReadAllText(coins), Path.GetDirectoryName(coins)!, gameGear: false), MasterSystemProfile.MasterSystem);
        Assert.DoesNotContain(plain.Resources, resource => resource.Name == "tile-changes");
    }

    [Fact]
    public void Tilemap_set_on_a_non_square_scene_refuses_at_the_call()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-sms-placed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            TestPng.Write(Path.Combine(directory, "rect.png"), 32, 8, (x, _) => x < 16 ? ((byte)0, (byte)0, (byte)0, (byte)255) : ((byte)255, (byte)255, (byte)255, (byte)255));
            File.WriteAllText(Path.Combine(directory, "rect.tmj"), """
                {
                  "type": "map",
                  "orientation": "orthogonal",
                  "infinite": false,
                  "width": 2,
                  "height": 2,
                  "tilewidth": 16,
                  "tileheight": 8,
                  "properties": [ { "name": "retrosharpStreamY", "type": "int", "value": 0 } ],
                  "tilesets": [ { "firstgid": 1, "name": "rect", "tilewidth": 16, "tileheight": 8, "tilecount": 2, "columns": 2, "image": "rect.png", "imagewidth": 32, "imageheight": 8 } ],
                  "layers": [ { "type": "tilelayer", "name": "scene", "width": 2, "height": 2, "data": [1, 2, 1, 2] } ]
                }
                """);
            const string source = """
                import RetroSharp.Portable2D;
                void Main()
                {
                    Video.Init();
                    Scene.Load("rect.tmj");
                    Tilemap.Set(0, 0, 1);
                    while (true) { Video.WaitVBlank(); }
                }
                """;
            var error = DiagnosticAssert.ThrowsAt(
                () => Compile(source, directory, gameGear: false),
                RetroSharp.Core.DiagnosticCodes.SdkOperationTarget,
                "Tilemap.Set(0, 0, 1)");
            Assert.Contains("places square tiles, and scene 'rect.tmj' is drawn with 16x8-pixel tiles", error.Message, StringComparison.Ordinal);
            Assert.Contains(error.Diagnostics[0].Notes, note => Path.GetFileName(note.Location.Document?.Path) == "rect.tmj");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static MasterSystemCompileResult Compile(string source, string? directory, bool gameGear) =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            source,
            directory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
            profile: gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem);

    private sealed class Machine(MasterSystemTestMachine machine, MasterSystemCompileResult build, IReadOnlyDictionary<string, ushort> variables) : TileChangeMachine
    {
        public override int RingColumns => 32;

        public override int TilemapQueueCapacity => MasterSystemTarget.Capabilities.TilemapQueueCapacity;

        public override (int Columns, int Rows) ScreenCells => machine.GameGear ? (20, 18) : (32, 24);

        public override int HudBottom => ScreenCells.Rows - 1;

        public override ISet<string> Held => machine.Held;

        // Button.A is the controller's button 2, Button.B its button 1, and Button.Start the console's Pause.
        public override string ButtonA => "2";

        public override string ButtonB => "1";

        public override string ButtonStart => "pause";

        public override int Byte(string variable) => machine.Peek(variables[variable]);

        public int Peek(int address) => machine.Peek((ushort)address);

        public void Poke(int address, int value) => machine.Poke((ushort)address, (byte)value);

        public override int Word(string variable) => SignedWord(machine, variables[variable]);

        // The world cell where the name table holds it (MasterSystemCameraTests.WorldCellTile).
        public override int ShownTile(int column, int row) => MasterSystemCameraTests.WorldCellTile(machine, build, column, row);

        // The picture of the last frame, read once a frame.
        private uint[]? screen;

        public override uint ScreenPixel(int x, int y) => (screen ??= machine.ScreenPixels())[y * (machine.GameGear ? 160 : 256) + x];

        public (int X, int Y) Camera => MasterSystemCameraTests.AppliedCamera(machine, build);

        public override (int X, int Y) ShownCamera(string context) =>
            MasterSystemCameraTests.ShownCamera(machine, build, context, imageStartY: MasterSystemCameraTests.ImageStartY(machine, build));

        public override void Frame(string context)
        {
            screen = null;
            AssertSafe(Step(machine, QuietLine), context);
        }
    }
}
