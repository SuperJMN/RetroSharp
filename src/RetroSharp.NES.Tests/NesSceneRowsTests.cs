namespace RetroSharp.NES.Tests;

using System.Text.Json.Nodes;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The scene's rows as Scene.Uncover gives them back from under a box on the NES (#3983, #3996, #4013): a column of the
/// screen in each vertical blank, with rendering on, each as its scene holds it then, under every kind of camera and
/// scene. The tests write over the cells the screen shows in the box's rows while it shows, so a column given back is
/// told from one still to come.
/// </summary>
public sealed class NesSceneRowsTests
{
    // A tile no cell of the scenes shows.
    private const byte Scribbled = 0xFD;

    // The box's first screen row: the box covers every row of the playfield but the first, the most a box may.
    private const int BoxTop = 1;

    // <ASSETS> declares the scenes, <START> places the game in one, <SET>, <TAKE> and <PRINT> change its cells a frame
    // apart (the queue of name-table writes takes one 16x16 cell a frame) before the box opens, and <WALK> moves the
    // camera's target in the step that closes it.
    private const string Program = """
        import RetroSharp.Portable2D;

        <ASSETS>

        // The rooms' tileset names its tiles' kinds.
        enum TileKind { None, Chest, Bush, Heart, Gem }

        struct Walker : ICameraTarget
        {
            i16 x;
            i16 y;
            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct Probe : IGame
        {
            Walker walker;
            u8 frame;

            void Start()
            {
                <START>
            }

            void Update()
            {
                frame += 1;
                if (frame == 20) { <SET> }
                if (frame == 21) { <TAKE> }
                if (frame == 22) { <PRINT> }
                if (frame == 40) { Scene.Cover(rows: Viewport.Height / 8 - 1); }
                if (frame == 80) { Scene.Uncover(); <WALK> }
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    private const string Font = "\"ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>\"";

    // Past the follow's dead zone, an eighth of the screen right of its middle, by six pixels.
    private const string WalkRight = "walker.x += Viewport.Width / 8 + 6;";

    /// <summary>
    /// The scenes, by the reader of their cells, each with the cells of 8 pixels &lt;SET&gt;, &lt;TAKE&gt; and &lt;PRINT&gt;
    /// change on the screen, the columns of the screen the box's band writes, and whether the camera stands off the cell
    /// grid, so the screen shows a column in part.
    /// </summary>
    public static TheoryData<string, int, int, bool> Scenes() => new()
    {
        { "lead, scrolled on both axes off the cell grid", 12, 33, true },
        { "lead, over a scene the bottom overscan's row insets", 0, 33, true },
        { "lead, with a word printed below a short scene", 4, 33, true },
        { "plain columns, off the cell grid", 8, 33, true },
        { "fixed", 8, 32, false },
        { "fixed, over an activated scene", 8, 32, false },
    };

    [Theory]
    [MemberData(nameof(Scenes))]
    public void A_box_that_closes_gives_the_scene_back_a_column_a_frame_with_its_collected_changed_and_printed_cells(string scene, int changed, int columns, bool offGrid)
    {
        InScene(scene, (rows, walked) =>
        {
            var boxRows = Enumerable.Range(BoxTop, RowsRun.ScreenRows - BoxTop).ToArray();
            rows.FramesUntil(19);
            var untouched = rows.Rows();
            rows.FramesUntil(39);
            var before = rows.Rows();
            Assert.Equal(changed, before.Zip(untouched).Sum(row => row.First.Take(columns).Zip(row.Second).Count(cell => cell.First != cell.Second)));
            var camera = rows.Camera;
            Assert.Equal(offGrid, camera.X % 8 != 0);

            // The box shows: its rows are blank. Something writes over them.
            rows.FramesUntil(79);
            Assert.All(boxRows, row => Assert.All(rows.Row(row).Take(columns), tile => Assert.Equal(0, tile)));
            foreach (var row in boxRows)
            {
                rows.Scribble(row, columns);
            }

            // The close: the scene's columns come back from the left, a column of the box's rows a frame at most, rendering
            // on and a step of the game on every frame, the camera standing meanwhile though its target moved.
            var back = 0;
            var called = rows.Frames;
            bool Holds(byte[][] shown, int column, byte tile) => boxRows.All(row => shown[row][column] == tile);
            for (var frame = 80; back < columns; frame++)
            {
                Assert.True(frame < 80 + columns + 4, $"The box's columns are not back {frame - 80} frames after the uncover: {back} of {columns} are.");
                rows.FramesUntil(frame);
                Assert.Equal(frame - 79, rows.Frames - called); // no frame without a step of the game
                Assert.True(rows.Run.DisplayOn, $"Frame {frame} shows no picture.");
                var shown = rows.Rows();
                var now = Enumerable.Range(0, columns).TakeWhile(column => boxRows.All(row => shown[row][column] == before[row][column])).Count();
                Assert.True(Enumerable.Range(now, columns - now).All(column => Holds(shown, column, Scribbled)),
                    $"Frame {frame}: the box's columns past the {now} back from the left are not all still written over.");
                Assert.InRange(now - back, 0, 1);
                // The camera stands until the vertical blank that writes the last column, and steps in the loop after it.
                Assert.True(now == columns || rows.Camera == camera, $"Frame {frame}: the camera moved to {rows.Camera} with {columns - now} columns of the box left.");
                back = now;
            }

            // Every row is as it was, and the camera walks on.
            var after = rows.Rows();
            for (var row = 0; row < RowsRun.ScreenRows; row++)
            {
                Assert.True(after[row].Take(columns).SequenceEqual(before[row].Take(columns)), $"Screen row {row} is not as it was before the box.");
            }

            rows.FramesUntil(rows.Run.Byte("game.frame") + 20);
            Assert.Equal((camera.X + walked, camera.Y), rows.Camera);
            rows.AssertSafe();
        });
    }

    // A program that changes a cell far right in the step that uncovers, whose write keeps the next vertical blanks for
    // the queue's drain, and one in the box's first column the step after, already staged by then; <COVER> and
    // <UNCOVER> are the box's, none in the run the other is compared with.
    private const string ChangedProgram = """
        import RetroSharp.Portable2D;

        SceneAsset Zone = Scene.Load("assets/maps/zone.tmj");

        // The zone's tileset names its tiles' kinds.
        enum TileKind { None, Chest, Bush, Heart, Gem }

        struct Walker : ICameraTarget
        {
            i16 x;
            i16 y;
            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct Probe : IGame
        {
            Walker walker;
            u8 frame;
            u8 far;
            u8 near;

            void Start()
            {
                walker.x = 290;
                walker.y = 226;
                Camera.Follow(walker);
            }

            void Update()
            {
                frame += 1;
                if (frame == 20) { <COVER> }
                if (frame == 60)
                {
                    <UNCOVER>
                    far = Scene.SetTile(Camera.X() + 128, Camera.Y() + 64, "chest-open") ? 2 : 1;
                }
                if (frame == 61) { near = Scene.SetTile(Camera.X() + 4, Camera.Y() + 64, "chest-open") ? 2 : 1; }
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    // A cell changed after the box's close staged its column shows changed once the box is gone, as in the program that
    // shows no box: the column is patched on every frame wait until its vertical blank, as the lead's are.
    [Fact]
    public void A_cell_changed_in_a_column_the_closing_box_staged_shows_changed_after_the_box()
    {
        var boxed = RowsRun.Start(ChangedProgram
            .Replace("<COVER>", "Scene.Cover(rows: Viewport.Height / 8 - 1);", StringComparison.Ordinal)
            .Replace("<UNCOVER>", "Scene.Uncover();", StringComparison.Ordinal));
        var plain = RowsRun.Start(ChangedProgram.Replace("<COVER>", "", StringComparison.Ordinal).Replace("<UNCOVER>", "", StringComparison.Ordinal));
        boxed.FramesUntil(19);
        plain.FramesUntil(19);
        var before = plain.Rows();
        boxed.FramesUntil(60 + 33 + 10);
        plain.FramesUntil(60 + 33 + 10);
        Assert.Equal((2, 2), (boxed.Run.Byte("game.far"), boxed.Run.Byte("game.near")));
        Assert.NotEqual(before, plain.Rows());
        Assert.Equal(plain.Rows(), boxed.Rows());
        boxed.AssertSafe();
    }

    // Over samples/top-down-rooms's files, a game that activates its scenes, covers its rows with a box and, before the
    // box has opened, uncovers in the step that requests another scene, and covers the new scene's rows a few frames
    // later; <COVER> is the first box's, none in the run the other is compared with, and <FOLLOW> the camera's.
    private const string RoomsProgram = """
        import RetroSharp.Portable2D;

        SceneAsset Field = Scene.Load("field.tmj");
        SceneAsset Tower = Scene.Load("tower.tmj");

        // The rooms' tileset names its tiles' kinds.
        enum TileKind { None, Chest, Bush, Heart, Gem }

        struct Walker : ICameraTarget
        {
            i16 x;
            i16 y;
            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct Probe : IGame
        {
            Walker walker;
            u8 frame;

            void Start()
            {
                walker.x = 290;
                walker.y = 226;
                Scene.Activate(Field);
                <FOLLOW>
            }

            void Update()
            {
                frame += 1;
                if (frame == 20) { <COVER> }
                if (frame == 30) { walker.x = 130; walker.y = 250; Scene.Uncover(); Scene.Activate(Tower); }
                if (frame > 30 && frame < 60) { walker.y -= 3; }
                if (frame == 35) { Scene.Cover(rows: Viewport.Height / 8 - 1); }
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    // A scene requested in the step that uncovers a box still opening: the activation drops the box's band, and from the
    // frame after the request on, the new scene shows, its camera walks and the box asked for over it opens at once, as
    // in the game that showed no box before, under a camera, whose restart after the activation writes the name tables
    // again, and over scenes of a screen without one.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_scene_requested_as_an_opening_box_uncovers_shows_and_walks_as_without_the_box(bool follows)
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-box-activation-").FullName;
        try
        {
            TopDownRoomsReference.CopyTo(directory);
            foreach (var map in follows ? [] : new[] { "field.tmj", "tower.tmj" })
            {
                CropMap(Path.Combine(directory, map), 16, 15);
            }

            var program = RoomsProgram.Replace("<FOLLOW>", follows ? "Camera.Follow(walker);" : "", StringComparison.Ordinal);
            var boxed = RowsRun.Start(program.Replace("<COVER>", "Scene.Cover(rows: Viewport.Height / 8 - 1);", StringComparison.Ordinal), directory);
            var plain = RowsRun.Start(program.Replace("<COVER>", "", StringComparison.Ordinal), directory);
            boxed.FramesUntil(29);
            plain.FramesUntil(29);
            var field = plain.Background();
            Assert.NotEqual(field, boxed.Background());
            var start = boxed.Camera;
            boxed.FramesUntil(30);
            plain.FramesUntil(30);
            AssertSamePictures(boxed, plain, 100);
            Assert.NotEqual(field, boxed.Background());
            Assert.Equal(plain.Camera, boxed.Camera);
            Assert.Equal(follows, boxed.Camera != start);
            boxed.AssertSafe();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Band-only attribute writes (#4531): a 54-row map over a 60-row four-screen ring with a 2-row split HUD has 14
    // covered attribute groups (rows 0..53) and a 6-row uncovered gap (rows 54..59). A box's band, from the upper row of
    // its first row's colour pair to the row under the playfield, commits only the attribute groups it overlaps, as it
    // opens and as it closes: one that crosses the upper name tables' last row into the lower ones touches groups 7 and
    // 8 and none of the gap's, and one at the map's bottom that reaches into the gap group 13 and only the gap's first
    // attribute byte, which it writes as the split's HUD rows there hold it (#4293).
    [Fact]
    public void A_box_s_band_writes_only_the_attribute_groups_it_overlaps_across_the_nametable_boundary_and_into_the_gap()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-band-attr-ranges-").FullName;
        try
        {
            TopDownRoomsReference.CopyTo(directory);
            File.Copy(TestRepository.File("samples/shared/emberwick/assets/fonts/font.png"), Path.Combine(directory, "font.png"));
            CropMap(Path.Combine(directory, "field.tmj"), columns: null, rows: 27);
            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset World = Scene.Load("field.tmj");
                FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

                enum TileKind { None, Chest, Bush, Heart, Gem }

                void Main()
                {
                    Video.Init();
                    u8 frame = 0;
                    i16 camY = 24;
                    Camera.Init(80, 0, 54);
                    while (true)
                    {
                        if (frame < 250) { frame += 1; }
                        if (frame == 2)
                        {
                            Hud.Print(Ui, 0, 0, "HP3");
                            Hud.Print(Ui, 0, 1, "BARK");
                        }
                        if (frame == 20) { Scene.Cover(rows: 2); }
                        if (frame == 60) { Scene.Uncover(); }
                        if (frame == 110) { camY = 216; }
                        if (frame == 150) { Scene.Cover(rows: 1); }
                        if (frame == 190) { Scene.Uncover(); }
                        Camera.SetPosition(0, camY);
                        Video.WaitVBlank();
                        Camera.Apply();
                    }
                }
                """;

            var run = NesUnderTest.Instance.Run(NesUnderTest.Of(ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                source,
                directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import])));
            var cpu = NesUnderTest.Cpu(run);

            // Column 0's attribute rows: the 14 covered groups' (0..7 at $23C0..$23F8, 8..13 at $2BC0..$2BE8) and the
            // gap's two (14 and 15 at $2BF0 and $2BF8).
            var attributes = new AttributeRows(cpu, [.. Enumerable.Range(0, 16).Select(row => (ushort)((row < 8 ? 0x23C0 : 0x2BC0 - 64) + (row * 8)))]);

            // The playfield is the screen's 27 rows above the HUD's. At camera row 3, the box's screen rows 25 and 26
            // and the row under the playfield are ring rows 28..30, crossing the upper name tables' last row into the
            // lower ones: groups 7 and 8 only.
            run.RunUntil("frame", 18);
            Assert.Equal(28, ((cpu.ShownScroll(0).Y / 8) + 25) % 60);
            attributes.Scribble();
            run.RunUntil("frame", 105);
            attributes.AssertTouched("crossing", [7, 8]);
            attributes.Restore();

            // At camera row 27, the map's last, the box's screen row 26 is ring row 53, the lower of its pair, and the
            // row under the playfield ring row 54, the gap's first, where the split shows the HUD's rows: group 13, and
            // the gap's first attribute byte as the HUD's rows hold it.
            run.RunUntil("frame", 145);
            Assert.Equal(216, NesUnderTest.Camera(run).Y);
            Assert.Equal(53, ((cpu.ShownScroll(0).Y / 8) + 26) % 60);
            attributes.Scribble();
            run.RunUntil("frame", 235);
            attributes.AssertTouched("into the gap", [13, 14]);

            Assert.Equal(0, run.Resets);
            run.AssertVideoSafe();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // A short scene's band of the ring leaves the rest of the ring's rows a gap no attribute group covers (#4531): the
    // field cut to 9 rows of cells, 18 of the screen's 30, shows in the ring's rows 6..23, its attribute groups in the
    // upper name tables' attribute rows 1..5. A box at the playfield's bottom, wholly in the gap, writes no attribute
    // byte, and the largest box, whose band starts in the gap and wraps into the scene's first group, writes only the
    // scene's.
    private const string ShortSceneProgram = """
        import RetroSharp.Portable2D;

        SceneAsset Field = Scene.Load("field.tmj");
        SceneAsset Tower = Scene.Load("tower.tmj");

        enum TileKind { None, Chest, Bush, Heart, Gem }

        struct Walker : ICameraTarget
        {
            i16 x;
            i16 y;
            pure i16 X() => x;
            pure i16 Y() => y;
        }

        struct Probe : IGame
        {
            Walker walker;
            u8 frame;

            void Start()
            {
                walker.x = 290;
                walker.y = 100;
                Scene.Activate(Field);
                Camera.Follow(walker);
            }

            void Update()
            {
                frame += 1;
                if (frame == 20) { Scene.Cover(rows: 2); }
                if (frame == 60) { Scene.Uncover(); }
                if (frame == 100) { Scene.Cover(rows: Viewport.Height / 8 - 1); }
                if (frame == 140) { Scene.Uncover(); }
            }

            void Draw() { }
        }

        void Main()
        {
            Probe game;
            Game.Run(ref game);
        }
        """;

    [Fact]
    public void A_box_s_band_over_a_short_scene_writes_no_attribute_group_of_the_gap()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-band-attr-gap-").FullName;
        try
        {
            TopDownRoomsReference.CopyTo(directory);
            CropMap(Path.Combine(directory, "field.tmj"), columns: null, rows: 9);
            CropMap(Path.Combine(directory, "tower.tmj"), columns: null, rows: 9);
            var rows = RowsRun.Start(ShortSceneProgram, directory);
            var cpu = NesUnderTest.Cpu(rows.Run);
            rows.FramesUntil(18);

            // The 16 attribute rows of the ring, the upper name tables' 8 and the lower ones', in a column the screen
            // shows: screen row 0 shows the ring's row 0, so the 2-row box's rows 28 and 29 are the gap's.
            var (x, y) = cpu.ShownScroll(0);
            Assert.Equal(0, y / 8 % 60);
            var ringColumn = ((x / 8) + 16) % 64;
            var attributes = new AttributeRows(cpu, [.. Enumerable.Range(0, 16).Select(row =>
                (ushort)(0x23C0 + ((row / 8 * 2) + (ringColumn / 32)) * 0x400 + (row % 8 * 8) + (ringColumn % 32 / 4)))]);

            attributes.Scribble();
            rows.FramesUntil(95);
            attributes.AssertTouched("a box wholly in the gap", []);
            attributes.Restore();

            attributes.Scribble();
            rows.FramesUntil(190);
            attributes.AssertTouched("the largest box", [1, 2, 3, 4, 5]);
            rows.AssertSafe();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // The program of the case `scene` (Scenes()), run where it builds, and how far its camera's target walks right as the
    // box closes. A case without a directory builds in samples/top-down-rooms's files with the field and the tower cut
    // to `crop`'s cells.
    private static void InScene(string scene, Action<RowsRun, int> test)
    {
        const string Follow = "Camera.Follow(walker);";
        const string ChestAndGem = "Scene.SetTile(128, 208, \"chest-open\");|Scene.Collect(112, 208, 16, 16, TileKind.Gem);";
        const string Rooms = "SceneAsset Field = Scene.Load(\"field.tmj\"); SceneAsset Tower = Scene.Load(\"tower.tmj\");";
        var (directory, crop, assets, start, changes, print, walk) = scene switch
        {
            // samples/pause-screen's zone, scrolled on both axes to its middle, off the cell grid, which a lead streams. The
            // gem lies at the zone's cell (22, 12); the program opens a chest in the cell left of it, takes the gem, and
            // prints a word in the first name table's row 20.
            "lead, scrolled on both axes off the cell grid" => (
                "samples/pause-screen",
                default((int?, int)),
                $"SceneAsset Zone = Scene.Load(\"assets/maps/zone.tmj\"); FontAsset Ui = Font.Asset(\"../shared/emberwick/assets/fonts/font.png\", {Font});",
                $"walker.x = 290; walker.y = 226; {Follow}",
                "Scene.SetTile(336, 192, \"chest-open\");|Scene.Collect(352, 192, 16, 16, TileKind.Gem);",
                "Text.Print(Ui, 22, 20, \"SIGN\");",
                WalkRight),
            // A packed scene 30 rows tall that the camera scrolls sideways: the picture moves down by the row the bottom
            // overscan crops, so screen row 0 shows the ring's row 1.
            "lead, over a scene the bottom overscan's row insets" => (
                null,
                (null, 15),
                Rooms,
                $"walker.x = 290; walker.y = 100; Scene.Activate(Field); {Follow}",
                "|",
                "",
                ""),
            // The field and the tower cut to 9 rows of cells, 18 of the screen's 30, so the ring holds rows outside the
            // scene's band; the program prints a word in one of them below the scene, in columns the screen shows, which
            // goes into the payload of the staged column that holds it, past the scene's rows.
            "lead, with a word printed below a short scene" => (
                null,
                (null, 9),
                $"{Rooms} FontAsset Ui = Font.Asset(\"font.png\", {Font});",
                $"walker.x = 290; walker.y = 100; Scene.Activate(Field); {Follow}",
                "|",
                "Text.Print(Ui, 24, 27, \"SIGN\");",
                ""),
            // The field alone cut to 15 rows of cells, whose columns the plain camera streams.
            "plain columns, off the cell grid" => (
                null,
                (null, 15),
                "SceneAsset Field = Scene.Load(\"field.tmj\");",
                $"walker.x = 180; walker.y = 100; {Follow}",
                ChestAndGem,
                "",
                WalkRight),
            // No camera: the field's boot image.
            "fixed" => (
                "samples/top-down-rooms",
                default((int?, int)),
                "SceneAsset Field = Scene.Load(\"assets/maps/field.tmj\");",
                "",
                ChestAndGem,
                "",
                ""),
            // No camera: the field and the tower cut to a screen, 16 by 15 cells, and the field activated.
            _ => (
                null,
                (16, 15),
                Rooms,
                "Scene.Activate(Field);",
                ChestAndGem,
                "",
                ""),
        };
        var (set, take) = (changes.Split('|')[0], changes.Split('|')[1]);
        var source = Program
            .Replace("<ASSETS>", assets, StringComparison.Ordinal)
            .Replace("<START>", start, StringComparison.Ordinal)
            .Replace("<SET>", set, StringComparison.Ordinal)
            .Replace("<TAKE>", take, StringComparison.Ordinal)
            .Replace("<PRINT>", print, StringComparison.Ordinal)
            .Replace("<WALK>", walk, StringComparison.Ordinal);
        var walked = walk.Length == 0 ? 0 : 6;
        if (directory is not null)
        {
            test(RowsRun.Start(source, directory), walked);
            return;
        }

        var rooms = Directory.CreateTempSubdirectory("retrosharp-nes-scene-rows-").FullName;
        try
        {
            TopDownRoomsReference.CopyTo(rooms);
            File.Copy(TestRepository.File("samples/shared/emberwick/assets/fonts/font.png"), Path.Combine(rooms, "font.png"));
            CropMap(Path.Combine(rooms, "field.tmj"), crop.Item1, crop.Item2);
            CropMap(Path.Combine(rooms, "tower.tmj"), crop.Item1, crop.Item2);
            test(RowsRun.Start(source, rooms), walked);
        }
        finally
        {
            Directory.Delete(rooms, recursive: true);
        }
    }

    // Keeps a map's first `columns` (or all) by `rows` cells.
    internal static void CropMap(string file, int? columns, int rows)
    {
        var map = JsonNode.Parse(File.ReadAllText(file))!;
        var scene = map["layers"]!.AsArray().Single(layer => (string?)layer!["name"] == "scene")!;
        var width = (int)scene["width"]!;
        var targetWidth = columns ?? width;
        var source = scene["data"]!.AsArray();
        scene["data"] = new JsonArray([.. Enumerable.Range(0, rows).SelectMany(r => Enumerable.Range(0, targetWidth).Select(c => JsonValue.Create((int)source[r * width + c]!)))]);
        scene["width"] = targetWidth;
        scene["height"] = rows;
        map["width"] = targetWidth;
        map["height"] = rows;
        File.WriteAllText(file, map.ToJsonString());
    }

    // Both programs frame by frame from where they stand until the program's frame `last`: the same pictures.
    private static void AssertSamePictures(RowsRun boxed, RowsRun plain, int last)
    {
        while (boxed.Run.Byte("game.frame") < last)
        {
            var frame = boxed.Run.Byte("game.frame") + 1;
            boxed.FramesUntil(frame);
            plain.FramesUntil(frame);
            Assert.True(boxed.Run.DisplayOn == plain.Run.DisplayOn && boxed.Background() == plain.Background(), $"Frame {frame} differs from the program that shows no box.");
        }
    }

    // Attribute bytes of the name tables, written over so the bytes a box's band writes back are told from the rest.
    private sealed class AttributeRows(NesTestCpu cpu, ushort[] addresses)
    {
        private byte[] held = [];

        // Writes over every byte, after taking the bytes the scene holds.
        public void Scribble()
        {
            held = [.. addresses.Select(cpu.PpuVram)];
            for (var i = 0; i < addresses.Length; i++)
            {
                cpu.SetPpuVram(addresses[i], (byte)(held[i] ^ 0xFF));
            }
        }

        // The bytes the scene holds again, for the next phase.
        public void Restore()
        {
            for (var i = 0; i < addresses.Length; i++)
            {
                cpu.SetPpuVram(addresses[i], held[i]);
            }
        }

        // The bytes at the indexes `touched` hold the scene's again, and the rest are still written over.
        public void AssertTouched(string phase, int[] touched)
        {
            for (var i = 0; i < addresses.Length; i++)
            {
                var expected = touched.Contains(i) ? held[i] : (byte)(held[i] ^ 0xFF);
                var actual = cpu.PpuVram(addresses[i]);
                Assert.True(expected == actual, $"{phase}: attribute row {i} (${addresses[i]:X4}) holds 0x{actual:X2}, not 0x{expected:X2}.");
            }
        }
    }

    private sealed class RowsRun
    {
        // The screen rows of these programs, which print no HUD: the playfield's, but the row the bottom overscan crops.
        public const int ScreenRows = 29;

        private readonly NesTestCpu cpu;

        private RowsRun(ProgramRun run)
        {
            Run = run;
            cpu = NesUnderTest.Cpu(run);
        }

        public ProgramRun Run { get; }

        // The camera's position.
        public (int X, int Y) Camera =>
            NesUnderTest.Camera(Run);

        // The frames run.
        public int Frames { get; private set; }

        public static RowsRun Start(string source, string directory = "samples/pause-screen") =>
            new(((ITargetUnderTest)NesUnderTest.Instance).Run(source, TestRepository.Directory(directory)));

        // The tiles of each screen row's cells.
        public byte[][] Rows() => [.. Enumerable.Range(0, ScreenRows).Select(Row)];

        // The tiles of the cells a screen row shows, the one the screen shows in part included, from the name tables at
        // the scroll its first line shows.
        public byte[] Row(int row) => [.. Cells(row).Select(cpu.PpuVram)];

        // The playfield's background, a color a pixel.
        public string Background() =>
            string.Concat(from y in Enumerable.Range(0, ScreenRows * 8) from x in Enumerable.Range(0, 256) select (char)('0' + cpu.BackgroundColor(x, y)));

        // Writes over the first `columns` cells a screen row shows.
        public void Scribble(int row, int columns)
        {
            foreach (var cell in Cells(row).Take(columns))
            {
                cpu.SetPpuVram(cell, Scribbled);
            }
        }

        // Runs frame by frame, each to its picture's last line, until the program's frame reaches `last`.
        public void FramesUntil(int last)
        {
            for (var waited = 0; Run.Byte("game.frame") < last; waited++)
            {
                Assert.True(waited < 600, $"The program's frame did not reach {last} in 600 frames: it is {Run.Byte("game.frame")}.");
                Run.RunFrames(++Frames);
                cpu.RunUntilScanline(240);
            }
        }

        public void AssertSafe()
        {
            Assert.Equal(0, Run.Resets);
            Run.AssertVideoSafe();
        }

        // The name-table addresses of the 33 cells a screen row shows, at the scroll its first line shows.
        private IEnumerable<ushort> Cells(int row)
        {
            var (x, y) = cpu.ShownScroll(row * 8);
            var ringRow = y / 8 % 60;
            return
                from cell in Enumerable.Range(0, 33)
                let ringColumn = ((x / 8) + cell) % 64
                let table = (ringRow / 30 * 2) + (ringColumn / 32)
                select (ushort)(0x2000 + (table * 0x400) + (ringRow % 30 * 32) + (ringColumn % 32));
        }
    }
}
