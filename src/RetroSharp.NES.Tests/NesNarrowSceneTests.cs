namespace RetroSharp.NES.Tests;

using System.Text.Json.Nodes;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;

// A scene narrower than the screen's 32 columns shows once: every column the camera shows outside it holds the blank
// tile, never the scene's columns again (#3522).
[LongRunning]
public sealed class NesNarrowSceneTests
{
    // The hall of samples/top-down-rooms: 10x9 cells of 16 pixels, 160 pixels wide, its walls solid.
    private const int HallPixels = 160;

    // The camera's start over the hall: left of it by half the 12 columns it leaves free of the screen's 32 (#3524).
    private const int Start = -(32 - HallPixels / 8) / 2 * 8;

    // The hall's height: 9 cells of 16 pixels, 18 rows.
    private const int HallLines = 144;

    // The camera's start above the hall: above it by half the 12 rows it leaves free of the playfield's 30, where the
    // scroll shows it (#3637) and where the image holds it (#3666).
    private const int Top = -(30 - HallLines / 8) / 2 * 8;

    // The tileset's heart, which Scene.Collect turns into the floor.
    private const int HeartGid = 7;

    // A program that shows the hall and that the test places at each X: at its start, left of the hall, right of it, and
    // back. The camera starts centred over the hall, at boot and at the hall's activation, from the first picture (#3602,
    // #3612). The hall loads alone, or activates among packed scenes beside the sample's field, cut to 20 columns, as
    // narrow as the hall, so that both start at one column the program knows when it compiles, to 40 or 64 columns, whose
    // camera streams none, or to 80, whose camera keeps a lead (#3540). A camera that streams no columns stops past either
    // end of the range its name tables show the hall from, which the widest scene shown once sets, and over the field of
    // 40 or 64 columns, which repeats, at 0 on the left (#3612); one that keeps a lead stands wherever it is asked, past
    // the field's 80 columns and far left of the hall included. The camera reads back where it stands, a negative X
    // included; the picture shows the hall where the camera puts it and the screen colour on every other column; the
    // camera's boxes find the hall's walls and nothing beside them, at a row known when the program compiles and at one it
    // reads from a variable; a cell the program changes or collects left of the screen's middle shows its new tile there;
    // and a Camera.Init that runs then puts the camera back at its start, where its boxes find the left wall. Among packed
    // scenes, the field's activation then starts the camera at the field's start, and the hall's again at its start, which
    // the first picture after the commit shows with the screen on. The hall holds a heart at cell (3, 2) for it. A camera whose band Camera.Init names narrower than the
    // hall answers the same: the hall's own width decides. No call moves the camera vertically, so the image holds its
    // vertical start (#3666): the hall alone shows centred vertically too, Camera.Y reads that start, the boxes find the
    // walls at the world rows they name, and the changed cell and the collected one are where the screen shows them;
    // packed beside the field, 30 rows tall, it shows from the start of the shape they stream as, row 0.
    [Theory]
    [InlineData("", 0)]
    [InlineData("Camera.Init(10, 0, 18);", 0)]
    [InlineData("", 40)]
    [InlineData("", 20)]
    [InlineData("", 32)]
    [InlineData("", 10)]
    public void Columns_outside_a_scene_narrower_than_the_screen_show_the_backdrop_wherever_the_camera_stands(string cameraInit, int fieldCells)
    {
        var directory = WriteScenes(fieldCells);
        try
        {
            ShowsTheHallOnceWhereverTheCameraStands(directory.FullName, cameraInit, fieldCells);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // A scene activated while the program runs past the frame its activation's commit ends, after the field, under a
    // camera that a call moves: the first picture after the commit, which the commit's own writes show, shows the
    // camera at the scene's start and top, with the pattern tables and the rest of the control the program shows once it
    // waits for frames again.
    // The hall starts centred after the field cut to 16 columns, both narrower than the screen (#3602); a copy of the
    // field's 80 columns starts at 0 after the field. The camera that a call moves vertically starts above the hall too
    // (#3637), and its first picture shows the scroll and name tables the camera writes once it stands there: over the
    // hall after the field, over the field, whose band reaches the screen's last row, after the hall, and the same over
    // the field cut to its first 9 rows of cells, as short as the hall and wider than the screen, which starts the
    // camera above it and not left of it. The field's band reaches the screen's last row, so the camera of every
    // program that shows it moves its picture down a row to clear the bottom overscan (#3671), the first picture's too.
    [Theory]
    [InlineData(8, "field.tmj", "hall.tmj", -64, Start, 0, false)]
    [InlineData(40, "field.tmj", "copy.tmj", 0, 0, 0, false)]
    [InlineData(8, "field.tmj", "hall.tmj", -64, Start, Top, true)]
    [InlineData(8, "hall.tmj", "field.tmj", Start, -64, 0, true)]
    [InlineData(40, "field.tmj", "low.tmj", 0, 0, Top, true)]
    [InlineData(40, "low.tmj", "field.tmj", 0, 0, 0, true)]
    public void A_scene_activated_while_the_program_is_busy_shows_its_start_from_the_first_picture(int fieldCells, string before, string scene, int fieldStart, int sceneStart, int sceneTop, bool vertical)
    {
        // The camera keeps the Y it reads after each activation; a program whose camera no call moves vertically sets only X.
        var place = vertical ? "Camera.SetPosition(target, top);" : "Camera.SetX(target);";
        var directory = WriteScenes(fieldCells);
        try
        {
            File.Copy(Path.Combine(directory.FullName, "field.tmj"), Path.Combine(directory.FullName, "copy.tmj"));
            var low = JsonNode.Parse(File.ReadAllText(Path.Combine(directory.FullName, "field.tmj")))!;
            var lowLayer = low["layers"]![0]!;
            lowLayer["data"] = new JsonArray([.. lowLayer["data"]!.AsArray().Take(9 * fieldCells).Select(cell => (JsonNode)(int)cell!)]);
            lowLayer["height"] = 9;
            low["height"] = 9;
            File.WriteAllText(Path.Combine(directory.FullName, "low.tmj"), low.ToJsonString());
            var source = $$"""
                import RetroSharp.Portable2D;

                enum TileKind { None, Chest, Bush, Heart, Gem }

                SceneAsset Next = Scene.Load("{{scene}}");
                SceneAsset Field = Scene.Load("{{before}}");

                void Main()
                {
                    Video.Init();
                    Scene.BeginActivate(Field);
                    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                    i16 target = {{fieldStart}};
                    i16 top = Camera.Y();
                    u8 frames = 0;
                    u8 done = 0;
                    u16 spin = 0;
                    while (frames < 30) { {{place}} Video.WaitVBlank(); Camera.Apply(); frames += 1; }
                    target = {{sceneStart}};
                    Scene.BeginActivate(Next);
                    while (!Scene.AdvanceActivation()) { spin = 0; while (spin < 1200) { spin += 1; } }
                    spin = 0;
                    while (spin < 1200) { spin += 1; }
                    top = Camera.Y();
                    done = 1;
                    while (true) { {{place}} Video.WaitVBlank(); Camera.Apply(); }
                }
                """;
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory.FullName);
            ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
            var cpu = new NesTestCpu(build.Rom);
            var frame = 0;
            var frames = new List<(bool Activating, (int X, int Y) Camera, (int X, int Y) Shown, bool Shows, int Control)>();
            while (cpu.Ram(Address("done")) == 0 && frame < 600)
            {
                cpu.RunFrames(++frame);
                frames.Add((
                    cpu.Ram(Address("frames")) == 30,
                    ((short)(cpu.Ram(build.RamAddress("camera.X")) | (cpu.Ram(build.RamAddress("camera.XHigh")) << 8)), CameraY()),
                    ((cpu.PpuControl & 1) * 256 + cpu.ScrollX, cpu.ScrollY),
                    (cpu.PpuMask & 0x08) != 0,
                    cpu.PpuControl));
            }

            // The camera's Y, a signed word where a call moves it vertically, else a byte.
            int CameraY() => vertical
                ? (short)(cpu.Ram(build.RamAddress("camera.Y")) | (cpu.Ram(build.RamAddress("camera.YHigh")) << 8))
                : cpu.Ram(build.RamAddress("camera.Y"));

            Assert.Equal(1, cpu.Ram(Address("done")));
            cpu.RunFrames(frame + 10);
            // The camera then stands where the commit started it, and the frames show its scroll and name tables.
            var settled = ((sceneStart, sceneTop), ((cpu.PpuControl & 1) * 256 + cpu.ScrollX, cpu.ScrollY), cpu.PpuControl);
            Assert.Equal(settled.Item1, ((int)(short)(cpu.Ram(build.RamAddress("camera.X")) | (cpu.Ram(build.RamAddress("camera.XHigh")) << 8)), CameraY()));
            // The frames from the activation's first, which turns the screen off, that show a picture.
            var started = frames.Where(shown => shown.Activating).SkipWhile(shown => shown.Shows).Where(shown => shown.Shows).ToArray();
            Assert.NotEmpty(started);
            Assert.All(started, shown => Assert.Equal(settled, (shown.Camera, shown.Shown, shown.Control)));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // The hall, with a heart at cell (3, 2), widened to hallCells columns of cells by repeating its last column of floor,
    // and the sample's field cut to its first fieldCells columns of cells and 15 rows, 30 tile rows, which the nametables
    // hold under a camera that moves only horizontally.
    private static DirectoryInfo WriteScenes(int fieldCells, int hallCells = 10)
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-narrow-hall-");
        var sample = Path.Combine(TestRepository.Directory("samples/top-down-rooms"), "assets", "maps");
        var hall = JsonNode.Parse(File.ReadAllText(Path.Combine(sample, "hall.tmj")))!;
        TopDownRoomsReference.PlaceOpenChest(hall);
        var hallLayer = hall["layers"]![0]!;
        hallLayer["data"]![2 * 10 + 3] = HeartGid;
        var hallData = hallLayer["data"]!.AsArray().Select(cell => (int)cell!).ToArray();
        hallLayer["data"] = new JsonArray([.. Enumerable.Range(0, 9 * hallCells).Select(index => (JsonNode)hallData[(index / hallCells * 10) + Math.Min(index % hallCells, 8) + (index % hallCells == hallCells - 1 ? 1 : 0)])]);
        hallLayer["width"] = hallCells;
        hall["width"] = hallCells;
        var field = JsonNode.Parse(File.ReadAllText(Path.Combine(sample, "field.tmj")))!;
        var fieldLayer = field["layers"]![0]!;
        fieldLayer["data"] = new JsonArray([.. fieldLayer["data"]!.AsArray().Select((cell, index) => (cell, index)).Where(pair => pair.index < 40 * 15 && pair.index % 40 < fieldCells).Select(pair => (JsonNode)(int)pair.cell!)]);
        fieldLayer["height"] = 15;
        fieldLayer["width"] = fieldCells;
        field["width"] = fieldCells;
        field["height"] = 15;
        field["layers"] = new JsonArray(fieldLayer.DeepClone());
        foreach (var (name, map) in new[] { ("hall.tmj", hall), ("field.tmj", field) })
        {
            var tileset = map["tilesets"]![0]!;
            tileset["source"] = Path.GetFullPath(Path.Combine(sample, (string)tileset["source"]!));
            File.WriteAllText(Path.Combine(directory.FullName, name), map.ToJsonString());
        }

        return directory;
    }

    private static void ShowsTheHallOnceWhereverTheCameraStands(string directory, string cameraInit, int fieldCells)
    {
        var packed = fieldCells > 0;
        var top = packed ? 0 : Top;
        var restartInit = cameraInit == "" ? "Camera.Init(20, 0, 18);" : cameraInit;
        // The field comes first, so that the camera's start reads every packed scene's width, not the first one's.
        var scenes = packed
            ? """
              SceneAsset Field = Scene.Load("field.tmj");
              SceneAsset Hall = Scene.Load("hall.tmj");
              """
            : "";
        var repeatField = fieldCells >= 16 ? "Scene.RepeatHorizontally(Field);" : "";
        var show = packed
            ? "Scene.BeginActivate(Hall); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }"
            : """Scene.Load("hall.tmj");""";
        var reactivation = packed
            ? """
              if (reactivate == 1) { Scene.BeginActivate(Field); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } activatedX = Camera.X(); reactivate = 2; }
              if (reactivate == 3) { Scene.BeginActivate(Hall); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } activatedX = Camera.X(); reactivate = 4; }
              """
            : "";
        var source = $$"""
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            {{scenes}}

            void Main()
            {
                Video.Init();
                {{repeatField}}
                {{show}}
                {{cameraInit}}
                i16 startX = Camera.X();
                i16 startY = Camera.Y();
                i16 target = 0;
                u8 probe = 0;
                u8 change = 0;
                u8 collect = 0;
                i16 shownX = 0;
                i16 found = 0;
                i16 row = 16;
                i16 foundAtRow = 0;
                u8 restart = 0;
                i16 restartX = 1;
                u8 go = 0;
                u8 reactivate = 0;
                i16 activatedX = 1;
                while (go == 0) { Video.WaitVBlank(); Camera.Apply(); }
                while (true)
                {
                    Camera.SetX(target);
                    Video.WaitVBlank();
                    Camera.Apply();
                    shownX = Camera.X();
                    found = Camera.AabbTiles(probe, 16, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                    foundAtRow = Camera.AabbTiles(probe, row, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                    if (restart == 1) { {{restartInit}} restartX = Camera.X(); restart = 2; }
                    if (change == 1) { Scene.SetTile(32, 32, "chest-open"); change = 2; }
                    if (collect == 1) { Scene.Collect(48, 32, 8, 8, TileKind.Heart); collect = 2; }
                    {{reactivation}}
                }
            }
            """;
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
        var cpu = new NesTestCpu(build.Rom);
        var frame = 0;
        void Run(int frames)
        {
            for (var end = frame + frames; frame < end;)
            {
                cpu.RunFrames(++frame);
            }
        }

        short Word(string name) => (short)(cpu.Ram(Address(name)) | (cpu.Ram((ushort)(Address(name) + 1)) << 8));
        void SetWord(string name, int value)
        {
            cpu.SetRam(Address(name), (byte)value);
            cpu.SetRam((ushort)(Address(name) + 1), (byte)(value >> 8));
        }

        // The camera X the name tables show the hall from 64 columns, for a camera that streams no columns: from the
        // hall's width less 64 columns, in pixels, to the 32 columns past the screen's: (20 - 64) * 8 = -352 to 256. -300
        // and -400 share -352's high byte, -1000 does not; beside the field's 40 or 64 columns, which repeats, the same while
        // the hall is active (#3612). A camera that keeps a lead stands wherever it is asked.
        const int start = Start;
        (int Requested, int Stands)[] stops = fieldCells switch
        {
            40 => [(start, start), (0, 0), (-64, -64), (96, 96), (-400, -400), (-300, -300), (400, 400), (900, 900), (-1000, -1000), (-24, -24)],
            _ => [(start, start), (0, 0), (-64, -64), (96, 96), (-400, -352), (-300, -300), (400, 256), (-1000, -352), (-24, -24)],
        };

        // The camera starts centred over the hall, at boot or at its activation's commit, and the first picture shows it
        // so from its first picture, the boot's and the activation's, before any call places the camera.
        for (var shown = 0; shown < 60; shown++)
        {
            Run(1);
            Assert.True(
                (cpu.PpuMask & 0x08) == 0 || (cpu.PpuControl & 1) * 256 + cpu.ScrollX == (start & 511),
                $"Frame {frame}'s name table bit and scroll show X {(cpu.PpuControl & 1) * 256 + cpu.ScrollX}, not X {start}.");
        }

        Assert.Equal((start, top), (Word("startX"), Word("startY")));
        Assert.True(
            (cpu.PpuControl & 1) * 256 + cpu.ScrollX == (start & 511),
            $"At the start the name table bit and scroll show X {(cpu.PpuControl & 1) * 256 + cpu.ScrollX}, not X {start}.");
        AssertShowsTheHallOnce(cpu, start, "at the start", cameraY: top);

        // Then the camera stays there while its boxes look inside the hall: the first lookup of packed scenes after their
        // activation checks their pack, which takes frames.
        SetWord("target", start);
        cpu.SetRam(Address("probe"), (byte)-start);
        cpu.SetRam(Address("go"), 1);
        Run(60);
        foreach (var (requested, stands) in stops)
        {
            SetWord("target", requested);
            for (var walked = 0; walked < 600 && Word("shownX") != stands; walked++)
            {
                Run(1);
            }

            Run(3);
            var context = $"camera asked for X {requested}";
            Assert.Equal(stands, Word("shownX"));
            Assert.True(
                (cpu.PpuControl & 1) * 256 + cpu.ScrollX == (stands & 511),
                $"{context}: the name table bit and scroll show X {(cpu.PpuControl & 1) * 256 + cpu.ScrollX}, not X {stands} counted round the 512 pixels of the name tables.");
            AssertShowsTheHallOnce(cpu, stands, context, cameraY: top);

            // The camera's boxes at row 1: the left wall at world X 0, the right one at 152, and nothing at -8, 160 and 312,
            // where a column that counted round at the hall's width would find its left wall.
            foreach (var (worldX, wall) in new[] { (-8, 0), (0, 1), (152, 1), (160, 0), (312, 0) })
            {
                var screenX = worldX - stands;
                if (screenX is < 0 or > 248)
                {
                    continue;
                }

                cpu.SetRam(Address("probe"), (byte)screenX);
                Run(2);
                Assert.True(wall == Word("found"), $"{context}: a camera box at world X {worldX} finds {Word("found")}, not {wall}.");
                Assert.True(wall == Word("foundAtRow"), $"{context}: a camera box at world X {worldX} and a variable row finds {Word("foundAtRow")}, not {wall}.");
            }
        }

        // At X -64 the program turns the floor at cell (2, 2) into the open chest, which shows where the screen shows that
        // cell, as the chest at cell (1, 1) does beside it, and nowhere else.
        const int editX = -64;
        SetWord("target", editX);
        for (var walked = 0; walked < 600 && Word("shownX") != editX; walked++)
        {
            Run(1);
        }

        Run(3);
        cpu.SetRam(Address("change"), 1);
        Run(6);
        Assert.Equal(2, cpu.Ram(Address("change")));
        var backdrop = cpu.PpuVram(0x3F00);
        var cell = Enumerable.Range(0, 256).Select(pixel => cpu.BackgroundColor(-editX + 32 + pixel % 16, 32 - top + pixel / 16)).ToArray();
        var chest = Enumerable.Range(0, 256).Select(pixel => cpu.BackgroundColor(-editX + 16 + pixel % 16, 16 - top + pixel / 16)).ToArray();
        Assert.Contains(chest, color => color != backdrop);
        Assert.Equal(chest, cell);
        AssertShowsTheHallOnce(cpu, editX, "after the change", cameraY: top);

        // Then it collects the heart at cell (3, 2), which turns into the floor of cell (3, 3) below it there.
        uint[] Cell(int column, int row) =>
            Enumerable.Range(0, 256).Select(pixel => cpu.BackgroundColor(-editX + column * 16 + pixel % 16, row * 16 - top + pixel / 16)).ToArray();
        Assert.NotEqual(Cell(3, 3), Cell(3, 2));
        cpu.SetRam(Address("collect"), 1);
        Run(6);
        Assert.Equal(2, cpu.Ram(Address("collect")));
        Assert.Equal(Cell(3, 3), Cell(3, 2));
        AssertShowsTheHallOnce(cpu, editX, "after the collect", cameraY: top);

        // Camera.Init puts the camera back at its centred start, its high byte and its column's included: a box finds the
        // left wall at the screen X that shows world X 0.
        SetWord("target", start);
        cpu.SetRam(Address("restart"), 1);
        Run(6);
        Assert.Equal(2, cpu.Ram(Address("restart")));
        Assert.Equal(start, Word("restartX"));
        cpu.SetRam(Address("probe"), (byte)-start);
        Run(2);
        Assert.True(1 == Word("found"), $"after Camera.Init a camera box at world X 0 finds {Word("found")}, not the wall.");
        if (!packed)
        {
            return;
        }

        // The field's activation starts the camera at the field's start: 0, or the hall's where the field is as narrow.
        var fieldStart = fieldCells == 10 ? start : 0;
        SetWord("target", fieldStart);
        cpu.SetRam(Address("reactivate"), 1);
        for (var waited = 0; waited < 600 && cpu.Ram(Address("reactivate")) != 2; waited++)
        {
            Run(1);
        }

        Assert.Equal(2, cpu.Ram(Address("reactivate")));
        Assert.Equal(fieldStart, Word("activatedX"));

        // Over the field, a still-ring camera asked for X 400 stops at 256, where the field of 64 columns shows its last
        // column, while a packed column lead over the repeating 80-column field wraps past both ends to 400 and -64
        // (#4035). Over the still-ring repeating field (40 or 64 columns), the camera asked for X -64 stops at 0 (#3612);
        // over the field as narrow as the hall it stands at -64.
        var (fieldLeft, fieldRight) = (fieldCells is 10 or 40 ? -64 : 0, fieldCells == 40 ? 400 : 256);
        SetWord("target", 400);
        for (var walked = 0; walked < 600 && Word("shownX") != fieldRight; walked++)
        {
            Run(1);
        }

        Run(3);
        Assert.Equal(fieldRight, Word("shownX"));
        SetWord("target", -64);
        Run(60);
        Assert.Equal(fieldLeft, Word("shownX"));
        Assert.Equal(fieldLeft & 511, (cpu.PpuControl & 1) * 256 + cpu.ScrollX);

        // The hall's activation, the screen on, starts the camera at its centred start again, which the first picture
        // after the commit shows.
        SetWord("target", start);
        cpu.SetRam(Address("reactivate"), 3);
        var frames = new List<(int CameraX, int ShownX, bool Shows)>();
        for (var waited = 0; waited < 600 && cpu.Ram(Address("reactivate")) != 4; waited++)
        {
            Run(1);
            frames.Add((
                (short)(cpu.Ram(build.RamAddress("camera.X")) | (cpu.Ram(build.RamAddress("camera.XHigh")) << 8)),
                (cpu.PpuControl & 1) * 256 + cpu.ScrollX,
                (cpu.PpuMask & 0x08) != 0));
        }

        Assert.Equal(4, cpu.Ram(Address("reactivate")));
        Assert.Equal(start, Word("activatedX"));
        var started = frames.Where(shown => shown.CameraX == start && shown.Shows).ToArray();
        Assert.NotEmpty(started);
        Assert.All(started, shown => Assert.Equal(start & 511, shown.ShownX));
        Run(3);
        AssertShowsTheHallOnce(cpu, start, "after the hall's activation", cameraY: top);
    }

    // A camera that no call moves horizontally, one that only applies or sets its Y, and a program with no camera call,
    // show the hall centred, at boot or from its activation's first picture, with the scroll at 0 (#3611): the name tables
    // hold the hall from the start column, so a print stays at the screen column it names. Camera.X reads the start, a
    // sprite drawn at world X 0 shows at the hall's left edge, a camera box finds the hall's left wall there, and a cell
    // the program changes or collects shows where the screen shows the hall's cell. The hall loads alone, or activates
    // beside the sample's field cut to 40 columns, which starts at 0, or, in a program without a camera, whose scenes
    // share one shape, beside a copy of itself. The start is the even column nearest the centre, as
    // the attributes give a 16-pixel cell one palette only there: the hall widened to 11 cells, 22 columns, starts 4
    // columns left of the screen, not 5, and shows as a scrolling camera shows it from there, its colours included.
    // A Camera.Init that runs then shows the hall centred again, with the changed and collected cells in place, and
    // Camera.X reads the start; activating the scene beside again, Camera.X reads its own start.
    // Where no call moves the camera vertically either, the image holds the vertical start too (#3666): the hall shows
    // centred vertically, the print keeps its name-table row, Camera.Y reads the start and the sprite drawn at world Y 64
    // shows 64 lines below the hall's top. Beside the field, 30 rows tall, the packed scenes show from row 0, the start
    // of the shape they stream as; the camera whose Y a call sets starts above the hall and walks to the Y 0 it asks for.
    [Theory]
    [InlineData("", "", 10)]
    [InlineData("Camera.Apply();", "", 10)]
    [InlineData("Camera.SetY(0); Camera.Apply();", "", 10)]
    [InlineData("", "copy.tmj", 10)]
    [InlineData("Camera.Apply();", "field.tmj", 10)]
    [InlineData("Camera.Apply();", "", 11)]
    public void A_camera_that_does_not_move_horizontally_shows_a_narrow_scene_centred(string camera, string beside, int hallCells)
    {
        var directory = WriteScenes(20, hallCells);
        try
        {
            var start = hallCells == 10 ? Start : -32;
            var startTop = beside == "field.tmj" ? 0 : Top;
            var top = camera.Contains("SetY") ? 0 : startTop;
            var hallPixels = hallCells * 16;
            File.Copy(TestRepository.Path("samples/text-print/assets/fonts/font.png"), Path.Combine(directory.FullName, "font.png"));
            TestPng.Write(Path.Combine(directory.FullName, "hero.png"), 8, 8, (_, _) => ((byte R, byte G, byte B)?)(255, 0, 255));
            File.Copy(Path.Combine(directory.FullName, "hall.tmj"), Path.Combine(directory.FullName, "copy.tmj"));
            var still = StillHall(directory.FullName, camera, beside, hallCells * 2);
            for (var frame = 1; frame <= 90; frame++)
            {
                still.Cpu.RunFrames(frame);
                Assert.True(
                    (still.Cpu.PpuMask & 0x08) == 0 || (still.Cpu.PpuControl & 1) * 256 + still.Cpu.ScrollX == 0,
                    $"Frame {frame}'s name table bit and scroll show X {(still.Cpu.PpuControl & 1) * 256 + still.Cpu.ScrollX}, not 0.");
            }

            short Word(string name) => (short)(still.Cpu.Ram(still.Address(name)) | (still.Cpu.Ram((ushort)(still.Address(name) + 1)) << 8));
            Assert.Equal(1, still.Cpu.Ram(still.Address("ready")));
            Assert.Equal((start, startTop), (Word("startX"), Word("startY")));
            AssertShowsTheHallOnce(still.Cpu, start, "at the start", hallPixels, top);
            // Beside the field, whose band reaches the screen's last row, the picture shows a row higher to clear the bottom
            // overscan (NesCameraConfig.InsetsBottomOverscan), the sprite with it.
            var inset = beside == "field.tmj" ? 8 : 0;
            Assert.Equal((-start, 64 - top - 1 - inset), (still.Cpu.Oam(3), still.Cpu.Oam(0)));
            var backdrop = still.Cpu.PpuVram(0x3F00);
            // The print's two glyphs in row 29 of the left name table, below the hall, which the scroll of 0 shows from
            // screen column 0.
            var printed = Enumerable.Range(0, 32).Where(column => still.Cpu.PpuVram((ushort)(0x2000 + 29 * 32 + column)) != 0).ToArray();
            Assert.Equal(new[] { 8, 9 }, printed);

            if (camera != "")
            {
                still.Cpu.SetRam(still.Address("probe"), (byte)-start);
                still.Cpu.RunFrames(150);
                Assert.Equal(1, Word("found"));
                still.Cpu.SetRam(still.Address("probe"), (byte)(-start - 8));
                still.Cpu.RunFrames(152);
                Assert.Equal(0, Word("found"));
            }

            if (beside == "")
            {
                // The picture a camera that scrolls to the start shows, cell by cell above the print. That camera starts
                // at the same column (#3666), and is placed at the row the hall shows from.
                var scrolledBuild = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                    $$"""
                    import RetroSharp.Portable2D;

                    enum TileKind { None, Chest, Bush, Heart, Gem }

                    void Main()
                    {
                        Video.Init();
                        Scene.Load("hall.tmj");
                        i16 scrolledStart = Camera.X();
                        i16 target = {{start}};
                        while (true) { Camera.SetPosition(target, {{top}}); Video.WaitVBlank(); Camera.Apply(); }
                    }
                    """,
                    directory.FullName);
                var scrolled = new NesTestCpu(scrolledBuild.Rom);
                scrolled.RunFrames(90);
                var scrolledStart = scrolledBuild.Report.UserVariables.Single(variable => variable.Name == "scrolledStart").Address;
                Assert.Equal(start, (short)(scrolled.Ram(scrolledStart) | (scrolled.Ram((ushort)(scrolledStart + 1)) << 8)));
                Assert.Equal(start & 511, (scrolled.PpuControl & 1) * 256 + scrolled.ScrollX);
                var differing = (
                    from y in Enumerable.Range(8, 192)
                    from x in Enumerable.Range(0, 256)
                    where still.Cpu.BackgroundColor(x, y) != scrolled.BackgroundColor(x, y)
                    select $"{x},{y}").ToArray();
                Assert.True(differing.Length == 0, $"{differing.Length} pixels differ from the scrolling camera's picture, first {string.Join(' ', differing.Take(8))}.");
            }

            // The floor at cell (2, 2) turns into the open chest, which shows as the chest at cell (1, 1) beside it does;
            // the heart at cell (3, 2) turns into the floor of cell (3, 3) below it.
            uint[] Cell(int column, int row) =>
                Enumerable.Range(0, 256).Select(pixel => still.Cpu.BackgroundColor(-start + column * 16 + pixel % 16, row * 16 - top + pixel / 16)).ToArray();
            still.Cpu.SetRam(still.Address("change"), 1);
            still.Cpu.RunFrames(158);
            still.Cpu.SetRam(still.Address("collect"), 1);
            still.Cpu.RunFrames(164);
            Assert.Equal((2, 2), (still.Cpu.Ram(still.Address("change")), still.Cpu.Ram(still.Address("collect"))));
            Assert.Contains(Cell(1, 1), color => color != backdrop);
            Assert.Equal(Cell(1, 1), Cell(2, 2));
            Assert.Equal(Cell(3, 3), Cell(3, 2));
            AssertShowsTheHallOnce(still.Cpu, start, "after the change and the collect", hallPixels, top);

            if (camera != "" && beside == "")
            {
                still.Cpu.SetRam(still.Address("restart"), 1);
                still.Cpu.RunFrames(190);
                Assert.Equal(2, still.Cpu.Ram(still.Address("restart")));
                Assert.Equal(start, Word("restartX"));
                Assert.Equal(Cell(1, 1), Cell(2, 2));
                Assert.Equal(Cell(3, 3), Cell(3, 2));
                AssertShowsTheHallOnce(still.Cpu, start, "after Camera.Init", hallPixels, top);
            }

            if (beside != "")
            {
                still.Cpu.SetRam(still.Address("restart"), 1);
                for (var frame = 165; frame <= 400 && still.Cpu.Ram(still.Address("restart")) != 2; frame++)
                {
                    still.Cpu.RunFrames(frame);
                }

                Assert.Equal(beside == "field.tmj" ? 0 : start, Word("restartX"));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // The hall, loaded alone or activated beside the scene beside names, under camera: it prints AB at screen cell (8, 29), draws a
    // sprite at world (0, 64) and reads Camera.X and Camera.Y once it shows; a camera box looks at screen X probe and
    // world Y 16, and the program changes
    // and collects a cell when the test asks. Asked to restart, it runs Camera.Init again over the hall alone, which
    // restarts the camera it initialized at boot, or activates the scene beside, and reads Camera.X again.
    private static (NesTestCpu Cpu, Func<string, ushort> Address) StillHall(string directory, string camera, string beside, int hallColumns)
    {
        var (scenes, show) = beside != ""
            ? ($"SceneAsset Beside = Scene.Load(\"{beside}\");\nSceneAsset Hall = Scene.Load(\"hall.tmj\");",
                "Scene.BeginActivate(Hall); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }")
            : ("", "Scene.Load(\"hall.tmj\");");
        var box = camera == "" ? "" : "found = Camera.AabbTiles(probe, 16, 8, 8, CollisionFlag.Solid) ? 1 : 0;";
        // The hall alone with a camera initializes it at boot, so the later Camera.Init restarts it.
        var init = camera != "" && beside == "" ? $"Camera.Init({hallColumns}, 0, 18);" : "";
        var restart = beside != "" ? "Scene.BeginActivate(Beside); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }" : init;
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            $$"""
            import RetroSharp.Portable2D;

            enum TileKind { None, Chest, Bush, Heart, Gem }

            SpriteAsset Hero = Sprite.Asset("hero.png", 8, 8);
            FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");
            {{scenes}}

            void Main()
            {
                Video.Init();
                {{show}}
                {{init}}
                i16 startX = Camera.X();
                i16 startY = Camera.Y();
                u8 probe = 0;
                i16 found = 0;
                u8 change = 0;
                u8 collect = 0;
                u8 ready = 0;
                u8 restart = 0;
                i16 restartX = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    {{camera}}
                    {{box}}
                    Sprite.DrawWorld(Hero, 0, 64, 0);
                    if (change == 1) { Scene.SetTile(32, 32, "chest-open"); change = 2; }
                    if (collect == 1) { Scene.Collect(48, 32, 8, 8, TileKind.Heart); collect = 2; }
                    if (ready == 0) { Text.Print(Ui, 8, 29, "AB"); } ready = 1;
                    if (restart == 1) { {{restart}} restartX = Camera.X(); restart = 2; }
                }
            }
            """,
            directory);
        return (new NesTestCpu(build.Rom), name => build.Report.UserVariables.Single(variable => variable.Name == name).Address);
    }

    // A room of 9 rows of 16-pixel cells, 18 rows, and 80 cells, 160 columns, whose columns a camera streams and no call
    // moves vertically, shows centred vertically (#3666), and the columns the camera streams show on the lines, and with
    // the palettes, the boot's image gave the same cells: the picture at X 640, all of streamed columns, is the picture
    // the boot's image shows at X 128. Its floor, its walls and the gem on every fourth cell of one row have three
    // colours each and none in common, so each takes a palette of its own and the attributes show. Widened to 130 cells,
    // past 255 columns, and with a tile that animates, at cell (1, 1), which neither picture shows, its columns come
    // from its pack, whose attribute rows count from the same band row.
    [Theory]
    [InlineData(80, false)]
    [InlineData(130, false)]
    [InlineData(80, true)]
    public void Streamed_columns_of_a_short_scene_show_where_and_as_its_image_shows_them(int hallCells, bool animated)
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-short-room-");
        try
        {
            // Four tiles side by side: floor, wall, gem and the animated one, each three shades of its own hue.
            TestPng.Write(Path.Combine(directory.FullName, "tiles.png"), 64, 16, (x, y) =>
            {
                var shade = (byte)(80 + (((x + y) % 3) * 80));
                return (x / 16) switch
                {
                    0 => (shade, (byte)0, (byte)0),
                    1 => ((byte)0, (byte)0, shade),
                    2 => ((byte)0, shade, (byte)0),
                    _ => (shade, shade, (byte)0),
                };
            });
            var animation = animated ? """, "tiles": [{ "id": 3, "animation": [{ "tileid": 3, "duration": 500 }, { "tileid": 0, "duration": 500 }] }]""" : "";
            var cells =
                from row in Enumerable.Range(0, 9)
                from cell in Enumerable.Range(0, hallCells)
                select row is 0 or 8 ? 2
                    : animated && (cell, row) == (1, 1) ? 4
                    : row == 3 && cell >= 8 && cell % 4 == 0 ? 3
                    : 1;
            File.WriteAllText(Path.Combine(directory.FullName, "hall.tmj"), $$"""
                {
                  "type": "map", "orientation": "orthogonal", "infinite": false,
                  "width": {{hallCells}}, "height": 9, "tilewidth": 16, "tileheight": 16,
                  "properties": [{ "name": "retrosharpStreamY", "type": "int", "value": 0 }],
                  "tilesets": [{ "firstgid": 1, "name": "tiles", "tilewidth": 16, "tileheight": 16, "tilecount": 4, "columns": 4, "image": "tiles.png", "imagewidth": 64, "imageheight": 16{{animation}} }],
                  "layers": [{ "type": "tilelayer", "name": "scene", "width": {{hallCells}}, "height": 9, "data": [{{string.Join(",", cells)}}] }]
                }
                """);
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                """
                import RetroSharp.Portable2D;

                void Main()
                {
                    Video.Init();
                    Scene.Load("hall.tmj");
                    i16 target = 128;
                    i16 shownX = 0;
                    i16 shownY = 1;
                    while (true)
                    {
                        Camera.SetX(target);
                        Video.WaitVBlank();
                        Camera.Apply();
                        shownX = Camera.X();
                        shownY = Camera.Y();
                    }
                }
                """,
                directory.FullName);
            ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
            var cpu = new NesTestCpu(build.Rom);
            var frame = 0;
            short Word(string name) => (short)(cpu.Ram(Address(name)) | (cpu.Ram((ushort)(Address(name) + 1)) << 8));
            uint[] PictureAt(int x)
            {
                cpu.SetRam(Address("target"), (byte)x);
                cpu.SetRam((ushort)(Address("target") + 1), (byte)(x >> 8));
                for (var walked = 0; walked < 600 && Word("shownX") != x; walked++)
                {
                    cpu.RunFrames(++frame);
                }

                cpu.RunFrames(frame += 3);
                Assert.Equal((x, Top), (Word("shownX"), Word("shownY")));
                return [.. from y in Enumerable.Range(8, 224) from column in Enumerable.Range(8, 240) select cpu.BackgroundColor(column, y)];
            }

            var seeded = PictureAt(128);
            var backdrop = cpu.PpuVram(0x3F00);
            var lines = Enumerable.Range(0, 224).Where(line => seeded.Skip(line * 240).Take(240).Any(color => color != backdrop)).ToArray();
            Assert.Equal((-Top, -Top + HallLines - 1), (lines[0] + 8, lines[^1] + 8));
            Assert.Equal(seeded, PictureAt(640));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // A world declared column by column, 4 rows tall, shows centred vertically too, without a camera (#3666): the
    // name tables hold its rows from row 12, the even row nearest the 13 that half the 26 free rows give, and no row
    // above or below them, and Camera.Y reads the start.
    [Fact]
    public void A_declared_map_shorter_than_the_screen_shows_centred_vertically()
    {
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
            $$"""
            void Main()
            {
                Video.Init();
                {{string.Join("\n    ", Enumerable.Range(0, 32).Select(column => $"Scene.Column({column}, 1, 2, 3, 4);"))}}
                Scene.Map(32, 0, 4);
                i16 cameraY = Camera.Y();
                while (true) { Video.WaitVBlank(); }
            }
            """);
        var cpu = new NesTestCpu(build.Rom);
        cpu.RunFrames(30);
        var cameraY = build.Report.UserVariables.Single(variable => variable.Name == "cameraY").Address;
        Assert.Equal(-96, (short)(cpu.Ram(cameraY) | (cpu.Ram((ushort)(cameraY + 1)) << 8)));
        Assert.Equal(
            Enumerable.Range(0, 30).Select(row => row is >= 12 and < 16 ? row - 11 : 0),
            Enumerable.Range(0, 30).Select(row => (int)cpu.PpuVram((ushort)(0x2000 + (row * 32) + 5))));
    }

    // A camera that a call puts above the hall, 144 pixels tall, shorter than the screen, shows the screen colour on the
    // lines above the hall and the hall's lines below them where the camera at Y 0 shows them, never the hall's rows
    // again (#3601): it reads back the Y it stands at, negative included, and its boxes find the hall's top wall at world
    // Y 0 and nothing above it. Far above
    // or below the hall it stops where the screen shows the screen colour only, and short of a HUD's rows. The camera sets
    // its Y alone, which leaves its X at the hall's start, or both axes from variables; the hall loads alone, or activates
    // beside the sample's field cut to 10 columns of cells, as narrow; a HUD prints on the screen's last two rows.
    [Theory]
    [InlineData("Camera.SetY(targetY);", 0, false)]
    [InlineData("Camera.SetPosition(targetX, targetY);", 0, false)]
    [InlineData("Camera.SetY(targetY);", 10, false)]
    [InlineData("Camera.SetPosition(targetX, targetY);", 10, false)]
    [InlineData("Camera.SetPosition(targetX, targetY);", 0, true)]
    public void Rows_above_a_scene_shorter_than_the_screen_show_the_backdrop(string placement, int fieldCells, bool hud)
    {
        var directory = WriteScenes(fieldCells);
        try
        {
            File.Copy(TestRepository.Path("samples/text-print/assets/fonts/font.png"), Path.Combine(directory.FullName, "font.png"));
            var (scenes, show) = fieldCells > 0
                ? ("SceneAsset Field = Scene.Load(\"field.tmj\");\nSceneAsset Hall = Scene.Load(\"hall.tmj\");",
                    "Scene.BeginActivate(Hall); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }")
                : ("", "Scene.Load(\"hall.tmj\");");
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                $$"""
                import RetroSharp.Portable2D;

                enum TileKind { None, Chest, Bush, Heart, Gem }

                FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");
                {{scenes}}

                void Main()
                {
                    Video.Init();
                    {{show}}
                    {{(hud ? "Hud.Print(Ui, 1, 0, \"AB\");" : "")}}
                    i16 targetX = Camera.X();
                    i16 targetY = Camera.Y();
                    i16 shownY = 99;
                    i16 worldProbe = 0;
                    i16 found = 0;
                    u8 ready = 1;
                    while (true)
                    {
                        {{placement}}
                        Video.WaitVBlank();
                        Camera.Apply();
                        shownY = Camera.Y();
                        found = Camera.AabbTiles(80, worldProbe, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                    }
                }
                """,
                directory.FullName);
            ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
            var cpu = new NesTestCpu(build.Rom);
            var frame = 0;
            void Run(int frames)
            {
                for (var end = frame + frames; frame < end;)
                {
                    cpu.RunFrames(++frame);
                }
            }

            short Word(string name) => (short)(cpu.Ram(Address(name)) | (cpu.Ram((ushort)(Address(name) + 1)) << 8));
            void SetWord(string name, int value)
            {
                cpu.SetRam(Address(name), (byte)value);
                cpu.SetRam((ushort)(Address(name) + 1), (byte)(value >> 8));
            }

            // The hall shows once the activation's frames end.
            for (var waited = 0; waited < 600 && cpu.Ram(Address("ready")) == 0; waited++)
            {
                Run(1);
            }

            // The camera starts above the hall, by half the rows it leaves free of the playfield, the screen's 30 less the
            // HUD's two (#3637), at the even row nearest it (#3666), and reads that Y back; then it walks to Y 0.
            Run(3);
            Assert.Equal(hud ? -32 : Top, Word("shownY"));
            SetWord("targetY", 0);
            for (var walked = 0; walked < 600 && Word("shownY") != 0; walked++)
            {
                Run(1);
            }

            Run(3);
            Assert.Equal(0, Word("shownY"));
            var backdrop = cpu.PpuVram(0x3F00);
            // The picture at Y 0, every line of it: the line a camera at Y shows L lines below its top shows that one L + Y.
            var atZero = Enumerable.Range(0, 240).Select(line => Enumerable.Range(0, 256).Select(x => cpu.BackgroundColor(x, line)).ToArray()).ToArray();
            // The four name tables' 60 rows hold the active scene, the hall's 18 rows, and the screen colour below it, where a
            // camera that moves horizontally leaves the HUD's two rows, rows 28 and 29, the first past the 28 rows a camera at
            // Y 0 shows above the HUD that start a block of 4 (NesScrollSplit.Beside, #3671). The camera stops where its top is
            // the first row below the hall, or below the HUD's rows (#3637: among packed scenes, the active one's), and where
            // the last row shown is the last above the HUD's rows, or the ring's: 28 rows, above the HUD's two, all of them;
            // with no HUD, the 29 rows above the row the bottom overscan crops, or 30 where the field's band reaches the
            // screen's last row and moves the picture down a row to clear it.
            var highest = -(60 - (hud ? 30 : 18)) * 8;
            var lowest = hud ? 0 : (60 - (fieldCells > 0 ? 30 : 29)) * 8;
            foreach (var requested in new[] { 8, -8, -24, -100, -239, -1000, -24, 400, 0 })
            {
                var stands = Math.Clamp(requested, highest, lowest);
                SetWord("targetY", requested);
                for (var walked = 0; walked < 600 && Word("shownY") != stands; walked++)
                {
                    Run(1);
                }

                Run(3);
                var context = $"camera asked for Y {requested}";
                Assert.Equal(stands, Word("shownY"));

                // The lines above the bottom overscan's, or the HUD's: those Y 0 shows, as it shows them, and the screen colour past the
                // hall's last row and above its first. A camera whose band reaches the screen's last row shows its picture one
                // row lower, by the row the bottom overscan crops (NesCameraConfig.InsetsBottomOverscan), so the 8 lines just
                // above those Y 0 shows hold the hall's top or the screen colour.
                var wrong = (
                    from line in Enumerable.Range(0, hud ? 224 : 232)
                    let atZeroLine = line + stands
                    where atZeroLine is < -8 or >= 0
                    from x in Enumerable.Range(0, 256)
                    let expected = atZeroLine is >= 0 and < 240 ? atZero[atZeroLine][x] : backdrop
                    where cpu.BackgroundColor(x, line) != expected
                    select $"{x},{line}").ToArray();
                Assert.True(wrong.Length == 0, $"{context}: {wrong.Length} pixels differ from the picture at Y 0 moved by {stands} lines, first {string.Join(' ', wrong.Take(8))}.");
                foreach (var (worldY, wall) in new[] { (-8, 0), (0, 1) })
                {
                    SetWord("worldProbe", worldY);
                    Run(2);
                    Assert.True(wall == Word("found"), $"{context}: a camera box at world Y {worldY} finds {Word("found")}, not {wall}.");
                }
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // The sample's field cut to 11 rows of cells, 22 rows, wider than the screen, under a one-row HUD, which with the
    // row the bottom overscan crops leaves a playfield of 28, and a camera a call moves horizontally (#3671): the screen
    // shows the field centred, 2 rows down, the even row nearest the 3 that half the 6 free rows give, the screen colour
    // on the playfield's rows above and below it wherever the camera stands, and the HUD's glyphs only on the HUD's row,
    // whose name-table rows no row of the playfield shows. The camera sets its X alone, which leaves its Y at the start
    // the image holds, or both axes, where the scroll shows that start.
    [Theory]
    [InlineData("Camera.SetX(targetX);")]
    [InlineData("Camera.SetPosition(targetX, top);")]
    public void Rows_around_a_short_scene_under_a_hud_show_the_backdrop(string placement)
    {
        var directory = WriteScenes(fieldCells: 40);
        try
        {
            var field = JsonNode.Parse(File.ReadAllText(Path.Combine(directory.FullName, "field.tmj")))!;
            var layer = field["layers"]![0]!;
            layer["data"] = new JsonArray([.. layer["data"]!.AsArray().Take(11 * 40).Select(cell => (JsonNode)(int)cell!)]);
            layer["height"] = 11;
            field["height"] = 11;
            File.WriteAllText(Path.Combine(directory.FullName, "short.tmj"), field.ToJsonString());
            File.Copy(TestRepository.Path("samples/text-print/assets/fonts/font.png"), Path.Combine(directory.FullName, "font.png"));
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                $$"""
                import RetroSharp.Portable2D;

                enum TileKind { None, Chest, Bush, Heart, Gem }

                FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");

                void Main()
                {
                    Video.Init();
                    Scene.Load("short.tmj");
                    Hud.Print(Ui, 1, 0, "AB");
                    i16 targetX = 0;
                    i16 top = Camera.Y();
                    i16 shownX = 99;
                    while (true)
                    {
                        {{placement}}
                        Video.WaitVBlank();
                        Camera.Apply();
                        shownX = Camera.X();
                    }
                }
                """,
                directory.FullName);
            ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
            var cpu = new NesTestCpu(build.Rom);
            short Word(string name) => (short)(cpu.Ram(Address(name)) | (cpu.Ram((ushort)(Address(name) + 1)) << 8));
            var frame = 0;
            void Run(int frames)
            {
                for (var end = frame + frames; frame < end;)
                {
                    cpu.RunFrames(++frame);
                }
            }

            Run(10);
            Assert.Equal(-16, Word("top"));
            var backdrop = cpu.PpuVram(0x3F00);
            foreach (var x in new[] { 0, 4, 100, 260, 380 })
            {
                cpu.SetRam(Address("targetX"), (byte)x);
                cpu.SetRam((ushort)(Address("targetX") + 1), (byte)(x >> 8));
                for (var walked = 0; walked < 600 && Word("shownX") != x; walked++)
                {
                    Run(1);
                }

                Run(3);
                Assert.Equal(x, Word("shownX"));
                cpu.RunUntilScanline(240);
                // The playfield's lines above the scene's 176, from line 16, and below them, down to the HUD's line 224.
                var wrong = (
                    from line in Enumerable.Range(0, 224)
                    where line is < 16 or >= 16 + 176
                    from column in Enumerable.Range(0, 256)
                    where cpu.BackgroundColor(column, line) != backdrop
                    select $"{column},{line}").ToArray();
                Assert.True(wrong.Length == 0, $"camera at X {x}: {wrong.Length} pixels around the scene are not the screen colour, first {string.Join(' ', wrong.Take(8))}.");
                Assert.True(
                    Enumerable.Range(224, 8).Any(line => Enumerable.Range(0, 256).Any(column => cpu.BackgroundColor(column, line) != backdrop)),
                    $"camera at X {x}: the HUD's row shows no glyph.");
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // A camera that a call moves vertically starts above the hall, which the screen shows centred from the first picture
    // (#3637), and reads that start back; a call puts it at Y -8, from a variable or as a constant, which a program may
    // write now that every target shows blank rows above a scene; and a Camera.Init after the first, while it stands
    // there, restarts it at its start, as the boot starts it.
    [Theory]
    [InlineData("Camera.SetY(targetY);")]
    [InlineData("Camera.SetY(-8);")]
    public void A_camera_restarted_above_a_scene_starts_at_its_start(string placement)
    {
        var directory = WriteScenes(fieldCells: 0);
        try
        {
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                $$"""
                import RetroSharp.Portable2D;

                enum TileKind { None, Chest, Bush, Heart, Gem }

                void Main()
                {
                    Video.Init();
                    Scene.Load("hall.tmj");
                    i16 targetY = Camera.Y();
                    i16 startY = targetY;
                    i16 shownY = 99;
                    u8 restart = 0;
                    u8 go = 0;
                    while (go == 0) { Video.WaitVBlank(); Camera.Apply(); }
                    while (true)
                    {
                        if (restart == 0) { {{placement}} }
                        if (restart == 1) { restart = 2; Camera.Init(20, 0, 18); }
                        Video.WaitVBlank();
                        Camera.Apply();
                        shownY = Camera.Y();
                    }
                }
                """,
                directory.FullName);
            ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
            var cpu = new NesTestCpu(build.Rom);
            short Word(string name) => (short)(cpu.Ram(Address(name)) | (cpu.Ram((ushort)(Address(name) + 1)) << 8));
            cpu.RunFrames(10);
            Assert.Equal(Top, Word("startY"));
            AssertShowsTheHallOnce(cpu, Start, "at boot", cameraY: Top);

            cpu.SetRam(Address("targetY"), unchecked((byte)-8));
            cpu.SetRam((ushort)(Address("targetY") + 1), 0xFF);
            cpu.SetRam(Address("go"), 1);
            cpu.RunFrames(40);
            Assert.Equal(-8, Word("shownY"));

            cpu.SetRam(Address("restart"), 1);
            cpu.RunFrames(100);

            Assert.Equal(Top, Word("shownY"));
            AssertShowsTheHallOnce(cpu, Start, "after Camera.Init", cameraY: Top);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // Packed scenes of different heights under a camera a call moves vertically (#3637): the hall's activation starts the
    // camera above it, which the first picture shows centred on both axes, and Camera.Y reads that start; there a call
    // takes it to Y -8. The sample's tower, 60 rows tall, starts it at its top, and a call that asks for Y -8 over it
    // leaves it at 0, where the ring holds no blank row above the tower, so the screen never shows its last rows above
    // it; it reaches Y 16 below. The field cut to 10 columns and 12 rows of cells, 24 rows, starts it two rows above,
    // and its own top, higher than the hall's, stops the camera. The hall's activation then starts it above the hall
    // again, where it stays while the program only applies it.
    [Fact]
    public void Packed_scenes_of_different_heights_start_the_camera_above_the_short_one_and_never_above_the_tall_one()
    {
        var directory = WriteScenes(fieldCells: 10);
        try
        {
            var mid = JsonNode.Parse(File.ReadAllText(Path.Combine(directory.FullName, "field.tmj")))!;
            var midLayer = mid["layers"]![0]!;
            midLayer["data"] = new JsonArray([.. midLayer["data"]!.AsArray().Take(12 * 10).Select(cell => (JsonNode)(int)cell!)]);
            midLayer["height"] = 12;
            mid["height"] = 12;
            File.WriteAllText(Path.Combine(directory.FullName, "mid.tmj"), mid.ToJsonString());
            var sample = Path.Combine(TestRepository.Directory("samples/top-down-rooms"), "assets", "maps");
            var tower = JsonNode.Parse(File.ReadAllText(Path.Combine(sample, "tower.tmj")))!;
            var tileset = tower["tilesets"]![0]!;
            tileset["source"] = Path.GetFullPath(Path.Combine(sample, (string)tileset["source"]!));
            File.WriteAllText(Path.Combine(directory.FullName, "tower.tmj"), tower.ToJsonString());
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                """
                import RetroSharp.Portable2D;

                enum TileKind { None, Chest, Bush, Heart, Gem }

                SceneAsset Hall = Scene.Load("hall.tmj");
                SceneAsset Tower = Scene.Load("tower.tmj");
                SceneAsset Mid = Scene.Load("mid.tmj");

                void Main()
                {
                    Video.Init();
                    Scene.BeginActivate(Hall);
                    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                    i16 targetX = Camera.X();
                    i16 targetY = Camera.Y();
                    i16 startY = targetY;
                    i16 shownY = 99;
                    u8 activate = 0;
                    u8 hold = 0;
                    u8 ready = 1;
                    while (true)
                    {
                        if (hold == 0) { Camera.SetPosition(targetX, targetY); }
                        Video.WaitVBlank();
                        Camera.Apply();
                        shownY = Camera.Y();
                        if (activate == 1) { Scene.BeginActivate(Tower); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } targetX = Camera.X(); targetY = Camera.Y(); startY = targetY; activate = 2; }
                        if (activate == 3) { Scene.BeginActivate(Hall); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } targetX = Camera.X(); targetY = Camera.Y(); startY = targetY; activate = 4; }
                        if (activate == 5) { Scene.BeginActivate(Mid); while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); } targetX = Camera.X(); targetY = Camera.Y(); startY = targetY; activate = 6; }
                    }
                }
                """,
                directory.FullName);
            ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
            var cpu = new NesTestCpu(build.Rom);
            var frame = 0;
            void Run(int frames)
            {
                for (var end = frame + frames; frame < end;)
                {
                    cpu.RunFrames(++frame);
                }
            }

            short Word(string name) => (short)(cpu.Ram(Address(name)) | (cpu.Ram((ushort)(Address(name) + 1)) << 8));
            void Stand(int requested, int stands, string context)
            {
                cpu.SetRam(Address("targetY"), (byte)requested);
                cpu.SetRam((ushort)(Address("targetY") + 1), (byte)(requested >> 8));
                Run(60);
                Assert.True(stands == Word("shownY"), $"{context}: the camera asked for Y {requested} stands at {Word("shownY")}, not {stands}.");
            }

            void Activate(byte request)
            {
                cpu.SetRam(Address("activate"), request);
                for (var waited = 0; waited < 600 && cpu.Ram(Address("activate")) != request + 1; waited++)
                {
                    Run(1);
                }

                Run(10);
            }

            // The hall shows once the activation's frames end.
            for (var waited = 0; waited < 600 && cpu.Ram(Address("ready")) == 0; waited++)
            {
                Run(1);
            }

            Run(10);
            Assert.Equal(Top, Word("startY"));
            Assert.Equal(Top, Word("shownY"));
            AssertShowsTheHallOnce(cpu, Start, "the hall's start", cameraY: Top);
            Stand(-8, -8, "over the hall");
            // The hall's top is the Y whose screen starts at the ring's first row below its 18: (18 - 60) * 8.
            Stand(-330, -330, "over the hall");
            Stand(-340, -336, "over the hall");
            Stand(-1000, -336, "over the hall");
            Stand(-300, -300, "over the hall");

            Activate(1);
            Assert.Equal(0, Word("startY"));
            Assert.Equal(0, Word("shownY"));
            var towerTop = Enumerable.Range(0, 256 * 232).Select(pixel => cpu.BackgroundColor(pixel % 256, 8 + pixel / 256)).ToArray();
            Stand(-8, 0, "over the tower");
            Assert.Equal(towerTop, Enumerable.Range(0, 256 * 232).Select(pixel => cpu.BackgroundColor(pixel % 256, 8 + pixel / 256)).ToArray());
            Stand(-300, 0, "over the tower");
            Stand(-1000, 0, "over the tower");
            Stand(16, 16, "over the tower");

            // The 24-row scene starts the camera 2 rows above it, the even row nearest half its 6 free rows, and its top is
            // (24 - 60) * 8.
            Activate(5);
            Assert.Equal(-16, Word("startY"));
            Assert.Equal(-16, Word("shownY"));
            Stand(-280, -280, "over the 24-row scene");
            Stand(-290, -288, "over the 24-row scene");
            Stand(-1000, -288, "over the 24-row scene");

            cpu.SetRam(Address("hold"), 1);
            Activate(3);
            Run(30);
            Assert.Equal(Top, Word("startY"));
            Assert.Equal(Top, Word("shownY"));
            AssertShowsTheHallOnce(cpu, Start, "the hall's start after the tower", cameraY: Top);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // samples/top-down-rooms on the NES, which streams its rooms of different shapes and whose follow moves the camera
    // vertically over the taller ones, starts in the hall: the screen shows it once, centred on both axes (#3637), and
    // the screen colour around it.
    [Fact]
    public void The_samples_hall_shows_once()
    {
        var directory = TestRepository.Path("samples/top-down-rooms");
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(File.ReadAllText(Path.Combine(directory, "src", "main.rcs")), directory);
        var cpu = new NesTestCpu(build.Rom);
        for (var frame = 1; frame <= 90; frame++)
        {
            cpu.RunFrames(frame);
        }

        Assert.True((cpu.PpuControl & 1) * 256 + cpu.ScrollX == (Start & 511), $"The camera over the hall does not stand at X {Start}.");
        AssertShowsTheHallOnce(cpu, Start, "the sample at boot", cameraY: Top);
    }

    // A wide packed scene (80 columns, or 280 columns >= 256) shows once when it does not declare
    // Scene.RepeatHorizontally() (#3902): a free camera walks left of column 0 and past the last column onto blank
    // backdrop columns, and Camera.AabbOverlaps finds nothing outside [0, width) while still finding solid walls
    // inside (including columns >= 256).
    [Theory]
    [InlineData(40)]
    [InlineData(140)]
    public void A_wide_packed_scene_shows_once_without_Scene_RepeatHorizontally(int fieldCells)
    {
        var widthCols = fieldCells * 2;
        var widthPx = widthCols * 8;
        RunWidePackedScene(fieldCells, repeats: false, (cpu, _, address, walkTo) =>
        {
            cpu.SetRam(address("phase"), 1);
            walkTo(-48, -48);
            Assert.Equal(0, cpu.Ram(address("leftOutsideHit")));
            Assert.Equal(1, cpu.Ram(address("leftInsideHit")));
            AssertShowsTheHallOnce(cpu, -48, $"wide({widthCols}) at -48", hallPixels: widthPx);

            cpu.SetRam(address("phase"), 2);
            walkTo(widthPx - 128, widthPx - 128);
            Assert.Equal(1, cpu.Ram(address("rightInsideHit")));
            Assert.Equal(0, cpu.Ram(address("rightOutsideHit")));
            AssertShowsTheHallOnce(cpu, widthPx - 128, $"wide({widthCols}) at right edge", hallPixels: widthPx);

            walkTo(widthPx + 32, widthPx + 32);
            AssertShowsTheHallOnce(cpu, widthPx + 32, $"wide({widthCols}) past right edge", hallPixels: widthPx);
        });
    }

    // Declaring Scene.RepeatHorizontally() on a wide packed scene (both <= 255 and > 255 columns) wraps its column lead
    // modulo width left of column 0 and past the last column, keeping picture tiles, palettes and camera AABB
    // queries aligned across both wrap seams (#4035).
    [Theory]
    [InlineData(40)]
    [InlineData(140)]
    public void A_wide_packed_scene_with_Scene_RepeatHorizontally_repeats_horizontally_across_both_seams(int fieldCells)
    {
        var widthCols = fieldCells * 2;
        var widthPx = widthCols * 8;
        RunWidePackedScene(fieldCells, repeats: true, (cpu, world, address, walkTo) =>
        {
            void AssertScreenMatchesWorld(int cameraX, string context)
            {
                var firstCol = cameraX >> 3;
                for (var col = firstCol; col < firstCol + 32; col++)
                {
                    var diff = NesNameTableRing.Difference(cpu, world, col);
                    Assert.True(diff is null, $"{context}: linear column {col} (scene {((col % widthCols) + widthCols) % widthCols}) {diff}.");
                }
            }

            cpu.SetRam(address("phase"), 1);
            walkTo(-48, -48);
            Assert.Equal(1, cpu.Ram(address("leftOutsideHit")));
            Assert.Equal(1, cpu.Ram(address("leftInsideHit")));
            AssertScreenMatchesWorld(-48, $"wide({widthCols}) at -48");

            cpu.SetRam(address("phase"), 2);
            walkTo(widthPx - 128, widthPx - 128);
            Assert.Equal(1, cpu.Ram(address("rightInsideHit")));
            Assert.Equal(1, cpu.Ram(address("rightOutsideHit")));
            AssertScreenMatchesWorld(widthPx - 128, $"wide({widthCols}) at right seam");

            walkTo(widthPx + 32, widthPx + 32);
            AssertScreenMatchesWorld(widthPx + 32, $"wide({widthCols}) past right seam");
            Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
            Assert.Equal(1, cpu.ResetCount);
        });
    }

    // Mixed activated packed scenes of different widths (80-column repeating + 40-column shown once): the repeating
    // scene wraps horizontally past both ends and survives Scene.Cover / Scene.Uncover across the wrap seam, while the
    // shown-once scene streams blank columns past its edges (#4035).
    [Fact]
    public void Mixed_activated_packed_scenes_wrap_the_repeating_scene_and_keep_the_shown_once_scene_bounded()
    {
        var directory = WriteMixedScenes(repeatingCells: 40, boundedCells: 20);
        try
        {
            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset Repeating = Scene.Load("repeating.tmj");
                SceneAsset Bounded = Scene.Load("bounded.tmj");

                enum TileKind { None, Chest, Bush, Heart, Gem }

                void Main()
                {
                    Video.Init();
                    Scene.RepeatHorizontally(Repeating);
                    Scene.BeginActivate(Repeating);
                    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                    Camera.Init(80, 0, 30);
                    i16 target = 0;
                    i16 shownX = 0;
                    u8 action = 0;
                    u8 hitWrap = 2;
                    u8 hitOutside = 2;
                    while (true)
                    {
                        if (action == 1) { Scene.Cover(rows: 4); action = 0; }
                        if (action == 2) { Scene.Uncover(); action = 0; }
                        if (action == 3)
                        {
                            Scene.BeginActivate(Bounded);
                            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                            target = 0;
                            action = 0;
                        }

                        Camera.SetX(target);
                        Video.WaitVBlank();
                        Camera.Apply();
                        shownX = Camera.X();
                        hitWrap = Camera.AabbOverlaps(40, 16, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                        hitOutside = Camera.AabbOverlaps(128, 16, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                    }
                }
                """;
            var program = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(source, directory.FullName, sdkLibraryRegistry: null, sdkLibraryImports: null, sdkPluginRegistry: null).VideoProgram;
            var repeatingWorld = program.LibraryScene(0).LoweredWorld;
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory.FullName);
            Assert.True(build.Report.CodeSymbols.ContainsKey("nes_packed_lead_fill"), "Expected packed column lead.");
            ushort Addr(string name) => build.Report.UserVariables.Single(v => v.Name == name).Address;
            var cpu = new NesTestCpu(build.Rom);
            var frame = 0;
            short Word(string name) => (short)(cpu.Ram(Addr(name)) | (cpu.Ram((ushort)(Addr(name) + 1)) << 8));
            void SetWord(string name, int value)
            {
                cpu.SetRam(Addr(name), (byte)value);
                cpu.SetRam((ushort)(Addr(name) + 1), (byte)(value >> 8));
            }

            void WalkTo(int dest)
            {
                SetWord("target", dest);
                for (var i = 0; i < 400 && Word("shownX") != dest; i++)
                {
                    cpu.RunFrames(++frame);
                }

                for (var i = 0; i < 8; i++)
                {
                    cpu.RunFrames(++frame);
                }

                Assert.Equal(dest, Word("shownX"));
            }

            for (var i = 0; i < 80; i++)
            {
                cpu.RunFrames(++frame);
            }

            // 1. On Repeating (80 cols = 640 px): wrap left to -48, check AABB hit & tiles.
            WalkTo(-48);
            Assert.Equal(1, cpu.Ram(Addr("hitWrap")));
            for (var col = -6; col < 26; col++)
            {
                Assert.Null(NesNameTableRing.Difference(cpu, repeatingWorld, col));
            }

            // 2. Wrap right across seam to X = 640 - 128 = 512, Cover(rows: 4) + Uncover (32 columns takes ~35 frames):
            // verify the seam column (80 = scene 0) is covered and then restored cleanly!
            WalkTo(512);
            Assert.Equal(1, cpu.Ram(Addr("hitOutside")));
            cpu.SetRam(Addr("action"), 1);
            for (var i = 0; i < 40; i++) cpu.RunFrames(++frame);
            Assert.NotNull(NesNameTableRing.Difference(cpu, repeatingWorld, 80));
            cpu.SetRam(Addr("action"), 2);
            for (var i = 0; i < 45; i++) cpu.RunFrames(++frame);
            for (var col = 64; col < 96; col++)
            {
                Assert.Null(NesNameTableRing.Difference(cpu, repeatingWorld, col));
            }

            // 3. Switch to Bounded (40 cols = 320 px, shown once): walking left to -48 shows blank outside [0, 320).
            cpu.SetRam(Addr("action"), 3);
            for (var i = 0; i < 160; i++) cpu.RunFrames(++frame);
            WalkTo(-48);
            Assert.Equal(0, cpu.Ram(Addr("hitWrap")));
            AssertShowsTheHallOnce(cpu, -48, "mixed bounded scene at -48", hallPixels: 320);
            Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
            Assert.Equal(1, cpu.ResetCount);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // Activating a repeating packed scene while Camera.Follow targets a position past either wrap seam (held jump,
    // EmitHeldJump + EmitWindowHoldsTheScreen, #4035) jumps directly to the wrapped screen with exact tiles and AABB hits.
    [Fact]
    public void Held_camera_follow_jump_wraps_across_both_seams_on_repeating_packed_scene()
    {
        var directory = WriteMixedScenes(repeatingCells: 40, boundedCells: 20);
        try
        {
            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset Repeating = Scene.Load("repeating.tmj");
                SceneAsset Bounded = Scene.Load("bounded.tmj");

                enum TileKind { None, Chest, Bush, Heart, Gem }

                struct Target : ICameraTarget
                {
                    i16 x;
                    pure i16 X() => x;
                    pure i16 Y() => 0;
                    pure i16 Width() => 16;
                    pure i16 Height() => 16;
                }

                struct JumpGame : IGame
                {
                    Target target;
                    i16 nextTargetX;
                    u8 action;
                    u8 done;
                    i16 shownX;
                    u8 seamHit;

                    void Start()
                    {
                        Scene.RepeatHorizontally(Repeating);
                        target.x = 1400;
                        Camera.Follow(target);
                        Scene.Activate(Repeating);
                    }

                    void Update()
                    {
                        if (action == 1)
                        {
                            target.x = nextTargetX;
                            Scene.Activate(Bounded);
                            action = 2;
                            return;
                        }

                        if (action == 3)
                        {
                            target.x = nextTargetX;
                            Scene.Activate(Repeating);
                            action = 4;
                            return;
                        }

                        if (action == 5)
                        {
                            Scene.SetTile(0, 32, "chest-open");
                            action = 6;
                        }

                        shownX = Camera.X();
                        seamHit = Camera.AabbOverlaps(0, 16, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                        done = 1;
                    }

                    void Draw() { }
                }

                void Main()
                {
                    JumpGame game;
                    Game.Run(ref game);
                }
                """;
            var program = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
                source,
                directory.FullName,
                sdkLibraryRegistry: null,
                sdkLibraryImports: [Portable2DTestLibrary.Import],
                sdkPluginRegistry: null).VideoProgram;
            var repeatingWorld = program.LibraryScene(0).LoweredWorld;
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                source,
                directory.FullName,
                sdkLibraryImports: [Portable2DTestLibrary.Import]);
            Assert.True(build.Report.CodeSymbols.ContainsKey(Portable2DNesHeldPlaceEmitter.PlaceHeldCameraLabel), "Expected held-place subroutine.");
            var vars = build.Report.UserVariables.ToDictionary(v => v.Name, v => v.Address, StringComparer.Ordinal);
            var cpu = new NesTestCpu(build.Rom);
            var frame = 0;
            short Word(string name) => (short)(cpu.Ram(vars[name]) | (cpu.Ram((ushort)(vars[name] + 1)) << 8));
            void SetWord(string name, int value)
            {
                cpu.SetRam(vars[name], (byte)value);
                cpu.SetRam((ushort)(vars[name] + 1), (byte)(value >> 8));
            }

            // Boot activates Repeating with target.x = 1400 -> camera jumps to X = 1400 - 120 = 1280 (linear col 160 = 2 * W wraps to 0!).
            for (var i = 0; i < 300 && cpu.Ram(vars["game.done"]) == 0; i++)
            {
                cpu.RunFrames(++frame);
            }

            for (var i = 0; i < 12; i++) cpu.RunFrames(++frame);
            Assert.Equal(1280, Word("game.shownX"));
            Assert.Equal(1, cpu.Ram(vars["game.seamHit"]));
            for (var col = 160; col < 192; col++)
            {
                Assert.Null(NesNameTableRing.Difference(cpu, repeatingWorld, col));
            }

            // Scene.SetTile at world (0, 32) must redraw linear col 160 on screen with the exact chest-open tile
            // (proving TileColumn wrapped 160 -> 0!).
            var chestTile = repeatingWorld.SetTilePictures.Single().Value[0];
            var beforeTile = cpu.PpuVram(NesNameTableRing.NameTableAddress(160, 4));
            Assert.NotEqual(chestTile, beforeTile);
            cpu.SetRam(vars["game.action"], 5);
            for (var i = 0; i < 20 && cpu.Ram(vars["game.action"]) != 6; i++) cpu.RunFrames(++frame);
            for (var i = 0; i < 12; i++) cpu.RunFrames(++frame);
            Assert.Equal(6, cpu.Ram(vars["game.action"]));
            Assert.Equal(chestTile, cpu.PpuVram(NesNameTableRing.NameTableAddress(160, 4)));

            // Activate Bounded, then reactivate Repeating with negative target.x = -520 -> camera jumps to X = -640 (col -80 -> 0, solid wall!).
            SetWord("game.nextTargetX", 32);
            cpu.SetRam(vars["game.action"], 1);
            for (var i = 0; i < 300 && cpu.Ram(vars["game.action"]) != 2; i++) cpu.RunFrames(++frame);
            for (var i = 0; i < 20; i++) cpu.RunFrames(++frame);

            SetWord("game.nextTargetX", -520);
            cpu.SetRam(vars["game.action"], 3);
            for (var i = 0; i < 300 && cpu.Ram(vars["game.action"]) != 4; i++) cpu.RunFrames(++frame);
            for (var i = 0; i < 200 && Word("game.shownX") != -640; i++) cpu.RunFrames(++frame);
            for (var i = 0; i < 12; i++) cpu.RunFrames(++frame);

            Assert.Equal(-640, Word("game.shownX"));
            Assert.Equal(1, cpu.Ram(vars["game.seamHit"]));
            for (var col = -80; col < -48; col++)
            {
                Assert.Null(NesNameTableRing.Difference(cpu, repeatingWorld, col));
            }

            Assert.DoesNotContain(cpu.PpuWrites, cpu.IsUnsafe);
            Assert.Equal(1, cpu.ResetCount);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void RunWidePackedScene(
        int fieldCells,
        bool repeats,
        Action<NesTestCpu, NesTiledWorld, Func<string, ushort>, Action<int, int>> verify)
    {
        var directory = WriteWideFieldScene(fieldCells);
        try
        {
            var declaration = repeats ? "Scene.RepeatHorizontally();" : "";
            var source = $$"""
                import RetroSharp.Portable2D;

                enum TileKind { None, Chest, Bush, Heart, Gem }

                void Main()
                {
                    Video.Init();
                    Scene.Load("wide.tmj");
                    {{declaration}}
                    i16 target = 0;
                    i16 shownX = 0;
                    u8 leftOutsideHit = 2;
                    u8 leftInsideHit = 2;
                    u8 rightInsideHit = 2;
                    u8 rightOutsideHit = 2;
                    u8 phase = 0;
                    u8 ready = 1;
                    while (true)
                    {
                        Camera.SetX(target);
                        Video.WaitVBlank();
                        Camera.Apply();
                        shownX = Camera.X();
                        if (phase == 1)
                        {
                            // Camera at -48: screenX 40 is worldX -8 (wraps to last solid wall column when repeating),
                            // screenX 48 is worldX 0 (first solid wall column).
                            leftOutsideHit = Camera.AabbOverlaps(40, 16, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                            leftInsideHit = Camera.AabbOverlaps(48, 16, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                        }
                        if (phase == 2)
                        {
                            // Camera at widthPx - 128: screenX 112 is last wall column, screenX 128 is column 0 when repeating.
                            rightInsideHit = Camera.AabbOverlaps(112, 16, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                            rightOutsideHit = Camera.AabbOverlaps(128, 16, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                        }
                    }
                }
                """;
            var world = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(source, directory.FullName, sdkLibraryRegistry: null, sdkLibraryImports: null, sdkPluginRegistry: null).VideoProgram.LibraryMap()!.LoweredWorld;
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory.FullName);
            Assert.True(
                build.Report.SelectedProfile.Contains("mmc3", StringComparison.Ordinal) && build.Report.PinnedR7Bytes > 0,
                $"Expected the wide scene to compile onto the packed camera runtime (profile={build.Report.SelectedProfile}, pinnedR7={build.Report.PinnedR7Bytes}).");
            ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
            var cpu = new NesTestCpu(build.Rom);
            var frame = 0;
            short Word(string name) => (short)(cpu.Ram(Address(name)) | (cpu.Ram((ushort)(Address(name) + 1)) << 8));
            void SetWord(string name, int value)
            {
                cpu.SetRam(Address(name), (byte)value);
                cpu.SetRam((ushort)(Address(name) + 1), (byte)(value >> 8));
            }

            void WalkTo(int target, int expected)
            {
                SetWord("target", target);
                for (var step = 0; step < 600 && Word("shownX") != expected; step++)
                {
                    cpu.RunFrames(++frame);
                }

                for (var settle = 0; settle < 4; settle++)
                {
                    cpu.RunFrames(++frame);
                }

                Assert.Equal(expected, Word("shownX"));
            }

            for (var wait = 0; wait < 200 && cpu.Ram(Address("ready")) == 0; wait++)
            {
                cpu.RunFrames(++frame);
            }

            Assert.Equal(1, cpu.Ram(Address("ready")));
            verify(cpu, world, Address, WalkTo);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // A raw Scene.Map kept whole in ROM (both 40 columns <= 255 and 260 columns > 255) shows once without
    // Scene.RepeatHorizontally() (#3902): a free camera walks left of column 0 and past the right edge streaming
    // blank tile 0, and Camera.AabbOverlaps finds nothing outside [0, width).
    [Theory]
    [InlineData(40)]
    [InlineData(260)]
    public void A_raw_scene_map_shows_once_without_Scene_RepeatHorizontally(int columns)
    {
        var rightCameraX = columns * 8 - 128;
        RunRawSceneMap(columns, repeats: false, rightCameraX, (cpu, address, walkTo, nameTableTile) =>
        {
            cpu.SetRam(address("phase"), 1);
            walkTo(-48);
            Assert.Equal(0, cpu.Ram(address("leftOutsideHit")));
            Assert.Equal(1, cpu.Ram(address("leftInsideHit")));
            Assert.Equal(0, nameTableTile(-1, 2));
            Assert.Equal(0, nameTableTile(-6, 2));
            Assert.Equal(1, nameTableTile(0, 2));

            cpu.SetRam(address("phase"), 2);
            walkTo(rightCameraX);
            Assert.Equal(1, cpu.Ram(address("rightInsideHit")));
            Assert.Equal(0, cpu.Ram(address("rightOutsideHit")));
            Assert.Equal(3, nameTableTile(columns - 1, 2));
            Assert.Equal(0, nameTableTile(columns, 2));
            Assert.Equal(0, nameTableTile(columns + 5, 2));
        });
    }

    // A raw Scene.Map that declares Scene.RepeatHorizontally() wraps columns modulo width (both <= 255 and > 255
    // columns) and Camera.AabbOverlaps finds column 0's solid wall past the right edge (#3902).
    [Theory]
    [InlineData(40)]
    [InlineData(260)]
    public void A_raw_scene_map_repeats_horizontally_when_it_declares_Scene_RepeatHorizontally(int columns)
    {
        var rightCameraX = columns == 40 ? 160 : columns * 8 - 128;
        RunRawSceneMap(columns, repeats: true, rightCameraX, (cpu, address, walkTo, nameTableTile) =>
        {
            cpu.SetRam(address("phase"), 2);
            walkTo(rightCameraX);
            Assert.Equal(1, cpu.Ram(address("rightInsideHit")));
            Assert.Equal(1, cpu.Ram(address("rightOutsideHit")));
            Assert.Equal(3, nameTableTile(columns - 1, 2));
            Assert.Equal(1, nameTableTile(columns, 2));
            Assert.Equal(2, nameTableTile(columns + 1, 2));
        });
    }

    // A raw two-screen repeating scene of 32, 40 (< 64) or 70 (>= 64) columns never clamps X at 255 and keeps the PPU
    // nametable bit (both even and odd XHigh), PPUSCROLL X, streamed ring columns, Camera.X() and box queries aligned
    // both past width * 8 and below 0 (#2297).
    [Theory]
    [InlineData(32, 360, 520)]
    [InlineData(40, 360, 520)]
    [InlineData(70, 808, 696)]
    public void A_raw_repeating_scene_scrolls_and_queries_past_255_and_below_zero(int columns, int oddHighX, int pastRightX)
    {
        var mapLines = new System.Text.StringBuilder();
        for (var col = 0; col < columns; col++)
        {
            var tile = 1 + (col % 60);
            var flag = col == 0 ? 1 : col == 1 ? 2 : 0;
            mapLines.AppendLine($"        Scene.Column({col}, {string.Join(", ", Enumerable.Repeat(tile, 20))});");
            mapLines.AppendLine($"        Scene.Flags({col}, {string.Join(", ", Enumerable.Repeat(flag, 20))});");
        }

        var source = $$"""
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
            {{mapLines}}
                Scene.Map({{columns}}, 0, 20);
                Scene.RepeatHorizontally();
                Camera.Init({{columns}}, 0, 20);
                i16 target = 0;
                i16 shownX = 0;
                u8 probeScreenX = 0;
                u8 solidHit = 2;
                u8 hazardHit = 2;
                u8 ready = 1;
                while (true)
                {
                    Camera.SetX(target);
                    Video.WaitVBlank();
                    Camera.Apply();
                    shownX = Camera.X();
                    solidHit = Camera.AabbOverlaps(probeScreenX, 16, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                    hazardHit = Camera.AabbOverlaps(probeScreenX, 16, 8, 8, CollisionFlag.Hazard) ? 1 : 0;
                }
            }
            """;
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source);
        Assert.False(
            build.Report.SelectedProfile.Contains("mmc3", StringComparison.Ordinal),
            $"Expected two-screen Mapper 0 for raw horizontal-only repeating scene (profile={build.Report.SelectedProfile}).");
        ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
        var cpu = new NesTestCpu(build.Rom);
        var frame = 0;
        short Word(string name) => (short)(cpu.Ram(Address(name)) | (cpu.Ram((ushort)(Address(name) + 1)) << 8));
        void SetWord(string name, int value)
        {
            cpu.SetRam(Address(name), (byte)value);
            cpu.SetRam((ushort)(Address(name) + 1), (byte)(value >> 8));
        }

        byte NameTableTile(int ringColumn, int row)
        {
            var wrapped = ((ringColumn % 64) + 64) % 64;
            var ntBase = wrapped < 32 ? 0x2000 : 0x2400;
            var ntRow = row - build.Report.ImageStartRow;
            return cpu.PpuVram((ushort)(ntBase + ntRow * 32 + (wrapped & 31)));
        }

        for (var wait = 0; wait < 200 && cpu.Ram(Address("ready")) == 0; wait++)
        {
            cpu.RunFrames(++frame);
        }

        Assert.Equal(1, cpu.Ram(Address("ready")));

        void AssertAt(int targetX)
        {
            var camCol = Math.DivRem(targetX, 8, out _);
            var wrappedCamCol = ((camCol % columns) + columns) % columns;
            var col0Screen = ((columns - wrappedCamCol) % columns) * 8;
            var col1Screen = (((1 - wrappedCamCol) % columns) + columns) % columns * 8;
            SetWord("target", targetX);
            for (var step = 0; step < 900 && Word("shownX") != targetX; step++)
            {
                cpu.RunFrames(++frame);
            }

            for (var settle = 0; settle < 4; settle++)
            {
                cpu.RunFrames(++frame);
            }

            Assert.Equal(targetX, Word("shownX"));
            Assert.Equal(targetX & 511, (cpu.PpuControl & 1) * 256 + cpu.ScrollX);
            for (var offset = 0; offset < 32; offset++)
            {
                var ringColumn = ((camCol + offset) % 64 + 64) % 64;
                var worldColumn = ((camCol + offset) % columns + columns) % columns;
                var expectedTile = (byte)(1 + (worldColumn % 60));
                Assert.Equal(expectedTile, NameTableTile(ringColumn, 2));
            }

            if (col0Screen < 256)
            {
                cpu.SetRam(Address("probeScreenX"), (byte)col0Screen);
                cpu.RunFrames(++frame);
                cpu.RunFrames(++frame);
                Assert.Equal(1, cpu.Ram(Address("solidHit")));
                Assert.Equal(0, cpu.Ram(Address("hazardHit")));
            }

            if (col1Screen < 256)
            {
                cpu.SetRam(Address("probeScreenX"), (byte)col1Screen);
                cpu.RunFrames(++frame);
                cpu.RunFrames(++frame);
                Assert.Equal(0, cpu.Ram(Address("solidHit")));
                Assert.Equal(1, cpu.Ram(Address("hazardHit")));
            }
        }

        AssertAt(oddHighX);
        AssertAt(pastRightX);
        AssertAt(-16);
    }

    // A four-screen raw repeating scene narrower than 64 columns (40x40, placing the camera at Y 16 on four-screen
    // nametables) streams columns past its right edge so both upper and lower nametables show the repeated columns (#2297).
    [Fact]
    public void A_four_screen_raw_repeating_scene_narrower_than_64_columns_streams_past_its_right_edge()
    {
        const int columns = 40;
        const int rows = 40;
        var mapLines = new System.Text.StringBuilder();
        for (var col = 0; col < columns; col++)
        {
            var tile = 1 + col;
            var flag = col == 0 ? 1 : 0;
            mapLines.AppendLine($"        Scene.Column({col}, {string.Join(", ", Enumerable.Repeat(tile, rows))});");
            mapLines.AppendLine($"        Scene.Flags({col}, {string.Join(", ", Enumerable.Repeat(flag, rows))});");
        }

        var source = $$"""
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
            {{mapLines}}
                Scene.Map({{columns}}, 0, {{rows}});
                Scene.RepeatHorizontally();
                Camera.Init({{columns}}, 0, {{rows}});
                i16 targetX = 360;
                i16 shownX = 0;
                u8 wrapSolid = 2;
                u8 ready = 1;
                while (true)
                {
                    Camera.SetPosition(targetX, 16);
                    Video.WaitVBlank();
                    Camera.Apply();
                    shownX = Camera.X();
                    // At X=520 (col 65 mod 40 = 25), screenX 120 (+15 cols) is world column 0 (solid).
                    wrapSolid = Camera.AabbOverlaps(120, 16, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                }
            }
            """;
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source);
        ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
        var cpu = new NesTestCpu(build.Rom);
        var frame = 0;
        short Word(string name) => (short)(cpu.Ram(Address(name)) | (cpu.Ram((ushort)(Address(name) + 1)) << 8));
        void SetWord(string name, int value)
        {
            cpu.SetRam(Address(name), (byte)value);
            cpu.SetRam((ushort)(Address(name) + 1), (byte)(value >> 8));
        }

        for (var wait = 0; wait < 200 && cpu.Ram(Address("ready")) == 0; wait++)
        {
            cpu.RunFrames(++frame);
        }

        // First stop at X=360 (col 45: TileColumn = 5 has bit 5 = 0 while XHigh = 1 has bit 0 = 1).
        for (var step = 0; step < 300 && Word("shownX") != 360; step++)
        {
            cpu.RunFrames(++frame);
        }

        for (var settle = 0; settle < 4; settle++)
        {
            cpu.RunFrames(++frame);
        }

        Assert.Equal(360, Word("shownX"));
        Assert.Equal(360 & 511, (cpu.PpuControl & 1) * 256 + cpu.ScrollX);

        SetWord("targetX", 520);
        for (var step = 0; step < 300 && Word("shownX") != 520; step++)
        {
            cpu.RunFrames(++frame);
        }

        for (var settle = 0; settle < 4; settle++)
        {
            cpu.RunFrames(++frame);
        }

        Assert.Equal(520, Word("shownX"));
        Assert.Equal(520 & 511, (cpu.PpuControl & 1) * 256 + cpu.ScrollX);
        Assert.Equal(1, cpu.Ram(Address("wrapSolid")));
        for (var offset = 0; offset < 32; offset++)
        {
            var ringColumn = (65 + offset) & 63;
            var expectedTile = (byte)(1 + ((65 + offset) % columns));
            var upperBase = ringColumn < 32 ? 0x2000 : 0x2400;
            var lowerBase = ringColumn < 32 ? 0x2800 : 0x2C00;
            Assert.Equal(expectedTile, cpu.PpuVram((ushort)(upperBase + 2 * 32 + (ringColumn & 31))));
            Assert.Equal(expectedTile, cpu.PpuVram((ushort)(lowerBase + 5 * 32 + (ringColumn & 31))));
        }
    }

    // Past the right edge of a 40-column raw repeating scene (X=520, TileColumn=25, ring column=1), Scene.Cover(rows),
    // Text.Print inside the box, Scene.Uncover() and Scene.SetTile on both unwrapped (col 28 -> ring 4) and wrapped
    // (col 5 -> ring 21) screen columns all address the camera's ring column rather than Camera.TileColumn (#2297).
    [Fact]
    public void A_raw_repeating_scene_covers_prints_and_sets_tiles_past_its_right_edge()
    {
        var directory = CollectiblePrograms.Worlds(
            "collectibles",
            16,
            ("level.tmj", 20, 10, AabbQueryConformanceCases.StripedWorld(20, 10), AabbQueryConformanceCases.SolidTiles));
        var fontPath = TestRepository.File("samples/shared/emberwick/assets/fonts/font.png");
        var source = $$"""
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("{{fontPath}}", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

            void Main()
            {
                Video.Init();
                Scene.Load("level.tmj");
                Scene.RepeatHorizontally();
                Camera.Init(40, 0, 20);
                i16 targetX = 520;
                i16 shownX = 0;
                u8 phase = 0;
                u8 setUnwrapped = 2;
                u8 setWrapped = 2;
                u8 setAcrossSeam = 2;
                while (true)
                {
                    if (phase == 9)
                    {
                        // At X=312 (TileColumn=39, ring col 39), queue a change on world col 2 (pixel 16, screen col 3,
                        // ring col 42) and step across the wrap seam (TileColumn 39 -> 0, ring col 39 -> 40) before
                        // the vertical blank drains the queue: the ring-column stamp must keep the write.
                        setAcrossSeam = Scene.SetTile(16, 16, "sky") ? 1 : 0;
                        targetX = 328;
                        phase = 10;
                    }

                    Camera.SetPosition(targetX, 0);
                    Video.WaitVBlank();
                    Camera.Apply();
                    shownX = Camera.X();
                    if (phase == 1)
                    {
                        Scene.Cover(rows: 2);
                        Text.Print(Ui, 2, Viewport.Height / 8 - 2, "HI");
                        phase = 2;
                    }
                    else if (phase == 3)
                    {
                        Scene.Uncover();
                        phase = 4;
                    }
                    else if (phase == 5)
                    {
                        // Camera at X=520 (TileColumn=25, ring col 1): world col 28 (tile 14, solid) is screen col 3
                        // (ring 4). One 16x16 change fills the 4-tile redraw queue per frame.
                        setUnwrapped = Scene.SetTile(224, 16, "sky") ? 1 : 0;
                        phase = 6;
                    }
                    else if (phase == 7)
                    {
                        // World col 5 (tile 2, hazard) is past the wrap seam at screen col 20 (ring 21).
                        setWrapped = Scene.SetTile(40, 16, "sky") ? 1 : 0;
                        phase = 8;
                    }
                }
            }
            """;
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
        var cpu = new NesTestCpu(build.Rom);
        var frame = 0;
        short Word(string name) => (short)(cpu.Ram(Address(name)) | (cpu.Ram((ushort)(Address(name) + 1)) << 8));
        byte RingTile(int ringCol, int row)
        {
            var wrapped = ((ringCol % 64) + 64) % 64;
            var ntBase = wrapped < 32 ? 0x2000 : 0x2400;
            return cpu.PpuVram((ushort)(ntBase + row * 32 + (wrapped & 31)));
        }

        for (var step = 0; step < 300 && Word("shownX") != 520; step++)
        {
            cpu.RunFrames(++frame);
        }

        for (var settle = 0; settle < 4; settle++)
        {
            cpu.RunFrames(++frame);
        }

        Assert.Equal(520, Word("shownX"));
        var row28Ring3Before = RingTile(3, 28);
        var row28Ring27Before = RingTile(27, 28);
        // Cover bottom 2 rows and print "HI" at screen col 2 (ring col 1 + 2 = 3, NOT 25 + 2 = 27).
        cpu.SetRam(Address("phase"), 1);
        for (var i = 0; i < 40; i++)
        {
            cpu.RunFrames(++frame);
        }

        Assert.Equal(2, cpu.Ram(Address("phase")));
        var ring3Printed = RingTile(3, 28);
        var ring27DuringCover = RingTile(27, 28);
        Assert.NotEqual(0, ring3Printed);
        Assert.NotEqual(row28Ring3Before, ring3Printed);
        // Uncover restores ring col 3 (screen col 2) back to the scene's tile.
        cpu.SetRam(Address("phase"), 3);
        for (var i = 0; i < 60; i++)
        {
            cpu.RunFrames(++frame);
        }

        Assert.Equal(4, cpu.Ram(Address("phase")));
        Assert.Equal(row28Ring3Before, RingTile(3, 28));
        Assert.Equal(row28Ring27Before, RingTile(27, 28));
        Assert.Equal(row28Ring27Before, ring27DuringCover);

        // Scene.SetTile at world col 28 (pixel 224, ring col 4) and world col 5 (pixel 40, ring col 21).
        var tileRow = 2 - build.Report.ImageStartRow;
        var skyTile = RingTile(16, tileRow); // world col 0 is sky -> ring col (1 + 15) = 16
        var ring4Before = RingTile(4, tileRow);
        var ring21Before = RingTile(21, tileRow);
        Assert.NotEqual(skyTile, ring4Before);
        Assert.NotEqual(skyTile, ring21Before);
        cpu.SetRam(Address("phase"), 5);
        for (var i = 0; i < 6; i++)
        {
            cpu.RunFrames(++frame);
        }

        Assert.Equal(6, cpu.Ram(Address("phase")));
        Assert.Equal(1, cpu.Ram(Address("setUnwrapped")));
        Assert.Equal(skyTile, RingTile(4, tileRow));

        cpu.SetRam(Address("phase"), 7);
        for (var i = 0; i < 6; i++)
        {
            cpu.RunFrames(++frame);
        }

        Assert.Equal(8, cpu.Ram(Address("phase")));
        Assert.Equal(1, cpu.Ram(Address("setWrapped")));
        Assert.Equal(skyTile, RingTile(21, tileRow));

        // Walk back to X=312 (TileColumn=39, ring col 39), then queue Scene.SetTile on world col 2 (ring col 42)
        // and cross the wrap seam (TileColumn 39 -> 0) before the drain runs.
        cpu.SetRam(Address("targetX"), 312 & 0xFF);
        cpu.SetRam((ushort)(Address("targetX") + 1), 312 >> 8);
        for (var step = 0; step < 300 && Word("shownX") != 312; step++)
        {
            cpu.RunFrames(++frame);
        }

        for (var settle = 0; settle < 4; settle++)
        {
            cpu.RunFrames(++frame);
        }

        Assert.Equal(312, Word("shownX"));
        var ring42Before = RingTile(42, tileRow);
        Assert.NotEqual(skyTile, ring42Before);
        cpu.SetRam(Address("phase"), 9);
        for (var i = 0; i < 6; i++)
        {
            cpu.RunFrames(++frame);
        }

        Assert.Equal(10, cpu.Ram(Address("phase")));
        Assert.Equal(1, cpu.Ram(Address("setAcrossSeam")));
        Assert.Equal(skyTile, RingTile(42, tileRow));
    }

    // A raw scene declaring both Scene.RepeatVertically() and Scene.RepeatHorizontally() keeps all its columns on the
    // 64-column still ring: a vertical-only camera compiles, and a width that does not divide 64 (40x60) keeps its X
    // in [0, 256] via StillRingRepeatsWithoutWrappingOf so the screen and box queries agree (#2297).
    [Fact]
    public void A_scene_repeating_both_axes_whose_width_does_not_divide_64_stays_within_the_still_ring()
    {
        const int columns = 40;
        var mapLines = new System.Text.StringBuilder();
        for (var col = 0; col < columns; col++)
        {
            var tile = 1 + col;
            var flag = col == 0 ? 1 : 0;
            mapLines.AppendLine($"        Scene.Column({col}, {string.Join(", ", Enumerable.Repeat(tile, 30))});");
            mapLines.AppendLine($"        Scene.Flags({col}, {string.Join(", ", Enumerable.Repeat(flag, 30))});");
        }

        var verticalOnlySource = $$"""
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
                Scene.Column(0, {{string.Join(", ", Enumerable.Repeat(1, 30))}});
                Scene.Map({{columns}}, 0, 30);
                Scene.RepeatHorizontally();
                Scene.RepeatVertically();
                Camera.Init({{columns}}, 0, 30);
                while (true)
                {
                    Camera.SetY(16);
                    Video.WaitVBlank();
                    Camera.Apply();
                }
            }
            """;
        Assert.NotNull(ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(verticalOnlySource));

        var source = $$"""
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
            {{mapLines}}
                Scene.Map({{columns}}, 0, 30);
                Scene.RepeatHorizontally();
                Scene.RepeatVertically();
                Camera.Init({{columns}}, 0, 30);
                u8 frames = 0;
                while (frames < 80) { Camera.SetPosition(520, 16); Video.WaitVBlank(); Camera.Apply(); frames += 1; }
                i16 shownX = Camera.X();
                // At X=256 (col 32 of 40-col map), screenX 64 (+8 cols) is world col 0 (solid), screenX 72 (+9) is col 1 (empty).
                u8 col0Solid = Camera.AabbOverlaps(64, 16, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                u8 col1Solid = Camera.AabbOverlaps(72, 16, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source);
        ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
        var cpu = new NesTestCpu(build.Rom);
        for (var frame = 1; frame <= 400 && cpu.Ram(Address("done")) != 1; frame++)
        {
            cpu.RunFrames(frame);
        }

        Assert.Equal(1, cpu.Ram(Address("done")));
        short shownX = (short)(cpu.Ram(Address("shownX")) | (cpu.Ram((ushort)(Address("shownX") + 1)) << 8));
        Assert.Equal(256, shownX);
        Assert.Equal(256, (cpu.PpuControl & 1) * 256 + cpu.ScrollX);
        Assert.Equal(1, cpu.Ram(Address("col0Solid")));
        Assert.Equal(0, cpu.Ram(Address("col1Solid")));
    }

    // Packed repeating scenes whose width does not divide 64 (48 and 40 columns on MMC3 TVROM's 64-column still ring)
    // clamp X at 256 so Camera.X(), PPUSCROLL and collision queries agree on the columns the ring holds (#2297, #4207).
    [Fact]
    public void Packed_repeating_scenes_narrower_than_64_columns_stay_within_the_still_ring()
    {
        var directory = CollectiblePrograms.Worlds(
            "collectibles",
            16,
            ("wide.tmj", 24, 10, AabbQueryConformanceCases.StripedWorld(24, 10), AabbQueryConformanceCases.SolidTiles),
            ("narrow.tmj", 20, 10, AabbQueryConformanceCases.StripedWorld(20, 10), AabbQueryConformanceCases.SolidTiles));
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Wide = Scene.Load("wide.tmj");
            SceneAsset Narrow = Scene.Load("narrow.tmj");

            void Main()
            {
                Video.Init();
                Scene.RepeatHorizontally(Wide);
                Scene.RepeatHorizontally(Narrow);
                Scene.BeginActivate(Narrow);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                u8 frames = 0;
                while (frames < 80) { Camera.SetPosition(520, 0); Video.WaitVBlank(); Camera.Apply(); frames += 1; }
                i16 shownX = Camera.X();
                // At X=256 (col 32 of 40-col Narrow), screenX 64 (+8 cols) is world col 0 (sky), screenX 80 (+10 cols) is col 2 (solid).
                u8 skySolid = Camera.AabbOverlaps(64, 0, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                u8 col2Solid = Camera.AabbOverlaps(80, 0, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
        var cpu = new NesTestCpu(build.Rom);
        for (var frame = 1; frame <= 400 && cpu.Ram(Address("done")) != 1; frame++)
        {
            cpu.RunFrames(frame);
        }

        Assert.Equal(1, cpu.Ram(Address("done")));
        short shownX = (short)(cpu.Ram(Address("shownX")) | (cpu.Ram((ushort)(Address("shownX") + 1)) << 8));
        Assert.Equal(256, shownX);
        Assert.Equal(256, (cpu.PpuControl & 1) * 256 + cpu.ScrollX);
        Assert.Equal(0, cpu.Ram(Address("skySolid")));
        Assert.Equal(1, cpu.Ram(Address("col2Solid")));
    }

    // Scene.SetTile on a packed repeating scene that streams columns without moving the camera (!KeepsColumnLead,
    // usePackedColumns == true) must keep EnqueueColumn addressing and not shift the write one column right (#2297).
    [Fact]
    public void Scene_SetTile_on_a_packed_repeating_scene_without_camera_movement_writes_the_exact_cell()
    {
        var tiles = Enumerable.Repeat(2, 35 * 10).ToArray(); // solid everywhere
        var directory = CollectiblePrograms.Worlds(
            "collectibles",
            16,
            ("wide.tmj", 35, 10, tiles, AabbQueryConformanceCases.SolidTiles),
            ("other.tmj", 20, 10, AabbQueryConformanceCases.StripedWorld(20, 10), AabbQueryConformanceCases.SolidTiles));
        const string source = """
            import RetroSharp.Portable2D;

            SceneAsset Wide = Scene.Load("wide.tmj");
            SceneAsset Other = Scene.Load("other.tmj");

            void Main()
            {
                Video.Init();
                Scene.RepeatHorizontally(Wide);
                Scene.RepeatHorizontally(Other);
                Camera.Init(70, 0, 20);
                Scene.BeginActivate(Wide);
                while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                u8 changed = Scene.SetTile(0, 16, "sky") ? 1 : 0;
                u8 frames = 0;
                while (frames < 6) { Video.WaitVBlank(); Camera.Apply(); frames += 1; }
                u8 done = 1;
                while (true) { Video.WaitVBlank(); }
            }
            """;
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
        var cpu = new NesTestCpu(build.Rom);
        for (var frame = 1; frame <= 400 && cpu.Ram(Address("done")) != 1; frame++)
        {
            cpu.RunFrames(frame);
        }

        Assert.Equal(1, cpu.Ram(Address("done")));
        Assert.Equal(1, cpu.Ram(Address("changed")));
        var tileRow = 2 - build.Report.ImageStartRow;
        var col0 = cpu.PpuVram((ushort)(0x2000 + tileRow * 32 + 0));
        var col1 = cpu.PpuVram((ushort)(0x2000 + tileRow * 32 + 1));
        var col2 = cpu.PpuVram((ushort)(0x2000 + tileRow * 32 + 2));
        Assert.Equal(col0, col1);
        Assert.NotEqual(col0, col2);
    }

    // Full-page Scene.Cover() / Scene.Uncover() on a 32-column repeating scene scrolled to the right nametable (X=256)
    // must rewrite the upper-left nametable (columns 0..31) rather than columns 32..63 (savesCameraRing, #2297).
    [Fact]
    public void Full_page_cover_on_a_32_column_repeating_scene_rewrites_the_upper_left_nametable()
    {
        var directory = CollectiblePrograms.Worlds(
            "collectibles",
            16,
            ("level.tmj", 16, 15, AabbQueryConformanceCases.StripedWorld(16, 15), AabbQueryConformanceCases.SolidTiles));
        var fontPath = TestRepository.File("samples/shared/emberwick/assets/fonts/font.png");
        var source = $$"""
            import RetroSharp.Portable2D;

            FontAsset Ui = Font.Asset("{{fontPath}}", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,!?'-:>");

            void Main()
            {
                Video.Init();
                Scene.Load("level.tmj");
                Scene.RepeatHorizontally();
                Camera.Init(32, 0, 30);
                i16 shownX = 0;
                u8 phase = 0;
                while (true)
                {
                    Camera.SetX(256);
                    Video.WaitVBlank();
                    Camera.Apply();
                    shownX = Camera.X();
                    if (phase == 1)
                    {
                        Scene.Cover();
                        Text.Print(Ui, 2, 2, "HI");
                        phase = 2;
                    }
                    else if (phase == 3)
                    {
                        Scene.Uncover();
                        phase = 4;
                    }
                }
            }
            """;
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory);
        ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
        var cpu = new NesTestCpu(build.Rom);
        var frame = 0;
        short Word(string name) => (short)(cpu.Ram(Address(name)) | (cpu.Ram((ushort)(Address(name) + 1)) << 8));
        for (var i = 0; i < 20 && Word("shownX") != 256; i++)
        {
            cpu.RunFrames(++frame);
        }

        Assert.Equal(256, Word("shownX"));
        var before = cpu.PpuVram(0x2000 + 2 * 32 + 2);
        cpu.SetRam(Address("phase"), 1);
        for (var i = 0; i < 10; i++)
        {
            cpu.RunFrames(++frame);
        }

        Assert.Equal(2, cpu.Ram(Address("phase")));
        Assert.NotEqual(before, cpu.PpuVram(0x2000 + 2 * 32 + 2));
        cpu.SetRam(Address("phase"), 3);
        for (var i = 0; i < 10; i++)
        {
            cpu.RunFrames(++frame);
        }

        Assert.Equal(4, cpu.Ram(Address("phase")));
        Assert.Equal(before, cpu.PpuVram(0x2000 + 2 * 32 + 2));
    }

    private static void RunRawSceneMap(
        int columns,
        bool repeats,
        int rightCameraX,
        Action<NesTestCpu, Func<string, ushort>, Action<int>, Func<int, int, byte>> verify)
    {
        var widthPx = columns * 8;
        var declaration = repeats ? "Scene.RepeatHorizontally();" : "";
        var mapLines = new System.Text.StringBuilder();
        for (var col = 0; col < columns; col++)
        {
            var tile = col == 0 ? 1 : col == columns - 1 ? 3 : 2;
            var flag = col == 0 || col == columns - 1 ? 1 : 0;
            mapLines.AppendLine($"        Scene.Column({col}, {string.Join(", ", Enumerable.Repeat(tile, 20))});");
            mapLines.AppendLine($"        Scene.Flags({col}, {string.Join(", ", Enumerable.Repeat(flag, 20))});");
        }

        var probeInsideScreenX = widthPx - 8 - rightCameraX;
        var probePastRightScreenX = widthPx - rightCameraX;
        var source = $$"""
            import RetroSharp.Portable2D;

            void Main()
            {
                Video.Init();
            {{mapLines}}
                Scene.Map({{columns}}, 0, 20);
                {{declaration}}
                Camera.Init({{columns}}, 0, 20);
                i16 target = 0;
                i16 shownX = 0;
                u8 leftOutsideHit = 2;
                u8 leftInsideHit = 2;
                u8 rightInsideHit = 2;
                u8 rightOutsideHit = 2;
                u8 phase = 0;
                u8 ready = 1;
                while (true)
                {
                    Camera.SetX(target);
                    Video.WaitVBlank();
                    Camera.Apply();
                    shownX = Camera.X();
                    if (phase == 1)
                    {
                        leftOutsideHit = Camera.AabbOverlaps(40, 16, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                        leftInsideHit = Camera.AabbOverlaps(48, 16, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                    }
                    if (phase == 2)
                    {
                        rightInsideHit = Camera.AabbOverlaps({{probeInsideScreenX}}, 16, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                        rightOutsideHit = Camera.AabbOverlaps({{probePastRightScreenX}}, 16, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                    }
                }
            }
            """;
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source);
        ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
        var cpu = new NesTestCpu(build.Rom);
        var frame = 0;
        short Word(string name) => (short)(cpu.Ram(Address(name)) | (cpu.Ram((ushort)(Address(name) + 1)) << 8));
        void SetWord(string name, int value)
        {
            cpu.SetRam(Address(name), (byte)value);
            cpu.SetRam((ushort)(Address(name) + 1), (byte)(value >> 8));
        }

        void WalkTo(int target)
        {
            SetWord("target", target);
            for (var step = 0; step < 900 && Word("shownX") != target; step++)
            {
                cpu.RunFrames(++frame);
            }

            for (var settle = 0; settle < 4; settle++)
            {
                cpu.RunFrames(++frame);
            }

            Assert.Equal(target, Word("shownX"));
        }

        byte NameTableTile(int worldColumn, int row)
        {
            var ringColumn = ((worldColumn % 64) + 64) % 64;
            var ntBase = ringColumn < 32 ? 0x2000 : 0x2400;
            var ntRow = row - build.Report.ImageStartRow;
            return cpu.PpuVram((ushort)(ntBase + ntRow * 32 + (ringColumn & 31)));
        }

        for (var wait = 0; wait < 200 && cpu.Ram(Address("ready")) == 0; wait++)
        {
            cpu.RunFrames(++frame);
        }

        Assert.Equal(1, cpu.Ram(Address("ready")));
        verify(cpu, Address, WalkTo, NameTableTile);
    }

    // A program that activates both a repeating scene and a non-repeating scene of the SAME resident size (32x15, so
    // !PacksWorlds) or of different packed sizes (80x15 repeating + 40x15 non-repeating) switches horizontal repeat
    // behaviour on activation commit (#3902, #4016).
    [Theory]
    [InlineData(16, 16)]
    [InlineData(40, 20)]
    public void A_program_that_mixes_repeating_and_non_repeating_scenes_switches_behaviour_on_activation(int repeatingCells, int boundedCells)
    {
        var directory = WriteMixedScenes(repeatingCells, boundedCells);
        try
        {
            var repeatingWidthPx = repeatingCells * 16;
            var boundedWidthPx = boundedCells * 16;
            var isResident = repeatingCells == 16 && boundedCells == 16;
            var source = $$"""
                import RetroSharp.Portable2D;

                enum TileKind { None, Chest, Bush, Heart, Gem }

                SceneAsset Repeating = Scene.Load("repeating.tmj");
                SceneAsset Bounded = Scene.Load("bounded.tmj");

                void Main()
                {
                    Video.Init();
                    Scene.RepeatHorizontally(Repeating);
                    Scene.BeginActivate(Repeating);
                    while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                    i16 target = 0;
                    i16 shownX = 0;
                    u8 pastRightHit = 2;
                    u8 insideHit = 2;
                    u8 stage = 0;
                    u8 probe = 0;
                    u8 ready = 1;
                    while (true)
                    {
                        if (stage == 1)
                        {
                            Scene.BeginActivate(Bounded);
                            while (!Scene.AdvanceActivation()) { Video.WaitVBlank(); }
                            stage = 2;
                        }

                        Camera.SetX(target);
                        Video.WaitVBlank();
                        Camera.Apply();
                        shownX = Camera.X();
                        if (probe == 1)
                        {
                            insideHit = Camera.AabbOverlaps(112, 16, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                            pastRightHit = Camera.AabbOverlaps(128, 16, 8, 8, CollisionFlag.Solid) ? 1 : 0;
                        }
                    }
                }
                """;
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory.FullName);
            ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
            var cpu = new NesTestCpu(build.Rom);
            var frame = 0;
            short Word(string name) => (short)(cpu.Ram(Address(name)) | (cpu.Ram((ushort)(Address(name) + 1)) << 8));
            void SetWord(string name, int value)
            {
                cpu.SetRam(Address(name), (byte)value);
                cpu.SetRam((ushort)(Address(name) + 1), (byte)(value >> 8));
            }

            void WalkTo(int target, int expected)
            {
                SetWord("target", target);
                for (var step = 0; step < 600 && Word("shownX") != expected; step++)
                {
                    cpu.RunFrames(++frame);
                }

                for (var settle = 0; settle < 4; settle++)
                {
                    cpu.RunFrames(++frame);
                }

                Assert.Equal(expected, Word("shownX"));
            }

            for (var boot = 0; boot < 400 && cpu.Ram(Address("ready")) == 0; boot++)
            {
                cpu.RunFrames(++frame);
            }

            Assert.Equal(1, cpu.Ram(Address("ready")));
            if (isResident)
            {
                // Stage 0: Repeating (32 cols resident): X -64 clamps to 0; at X = 128, screenX 128 wraps to worldX 0 (solid wall = 1).
                WalkTo(-64, 0);
                cpu.SetRam(Address("probe"), 1);
                WalkTo(128, 128);
                Assert.Equal(1, cpu.Ram(Address("insideHit")));
                Assert.Equal(1, cpu.Ram(Address("pastRightHit")));

                // Stage 1: switch to Bounded (32 cols resident): X -64 reaches -64; at X = 128, screenX 128 is past right edge (0), blank backdrop shown.
                cpu.SetRam(Address("probe"), 0);
                SetWord("target", 0);
                cpu.SetRam(Address("stage"), 1);
                for (var act = 0; act < 600 && cpu.Ram(Address("stage")) != 2; act++)
                {
                    cpu.RunFrames(++frame);
                }

                Assert.Equal(2, cpu.Ram(Address("stage")));
                WalkTo(-64, -64);
                AssertShowsTheHallOnce(cpu, -64, "resident bounded at -64", hallPixels: boundedWidthPx);
                cpu.SetRam(Address("probe"), 1);
                WalkTo(128, 128);
                Assert.Equal(1, cpu.Ram(Address("insideHit")));
                Assert.Equal(0, cpu.Ram(Address("pastRightHit")));
                AssertShowsTheHallOnce(cpu, 128, "resident bounded at 128", hallPixels: boundedWidthPx);
            }
            else
            {
                // Stage 0: Repeating (80 cols packed lead): wraps horizontally past both ends (#4035).
                WalkTo(-48, -48);
                cpu.SetRam(Address("probe"), 1);
                WalkTo(repeatingWidthPx - 128, repeatingWidthPx - 128);
                Assert.Equal(1, cpu.Ram(Address("insideHit")));
                Assert.Equal(1, cpu.Ram(Address("pastRightHit")));
                cpu.SetRam(Address("probe"), 0);

                // Stage 1: switch to Bounded (40 cols packed lead): walks freely left of 0 and past boundedWidthPx onto blank columns.
                SetWord("target", 0);
                cpu.SetRam(Address("stage"), 1);
                for (var act = 0; act < 600 && cpu.Ram(Address("stage")) != 2; act++)
                {
                    cpu.RunFrames(++frame);
                }

                Assert.Equal(2, cpu.Ram(Address("stage")));
                WalkTo(-48, -48);
                AssertShowsTheHallOnce(cpu, -48, "packed bounded at -48", hallPixels: boundedWidthPx);
                cpu.SetRam(Address("probe"), 1);
                WalkTo(boundedWidthPx - 128, boundedWidthPx - 128);
                Assert.Equal(1, cpu.Ram(Address("insideHit")));
                Assert.Equal(0, cpu.Ram(Address("pastRightHit")));
                AssertShowsTheHallOnce(cpu, boundedWidthPx - 128, "packed bounded at right edge", hallPixels: boundedWidthPx);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // Camera.AabbTiles and Camera.AabbHitTop at a negative screen X, an i16, read the columns left of the camera (#4132):
    // the camera stands at `cameraX` over a scene with a solid wall down each side, a cell of 16 pixels wide, and a box
    // 8 pixels wide at each screen X of `screenXs` finds the wall or not, as `hits` says; Camera.AabbHitTop at the first
    // finds the wall's top row at world Y `y`, and Camera.AabbTiles at the first as a constant answers as at the variable.
    //
    // Over the hall (WriteScenes), which the screen shows once, the camera stands at X 34, two pixels into a tile, so the
    // camera's fine X counts: -34 finds the left wall, at world X 0; -38 reaches into it from left of the scene; -42 lies
    // wholly left of the scene; -18 lies over the floor. At X 141, five pixels into a tile, the box at -4 reaches the
    // right wall with its last probe alone, whose pixel the probe's offset carries up from below 0; -12 lies over the
    // floor. At X -160, whose column left of column 0 the camera keeps in a byte, 300 and 304 find the right wall, at
    // world X 144, 296 the floor and 320 nothing past the scene; there no constant screen X (`constant` false) asks the
    // box, whose end would lie past the screen. A camera that never moves horizontally (`cameraX` none) stands at the
    // hall's start, -48, where the image holds it (#3611): 48 finds the left wall, and -2000, whose column lies 256 left
    // of the scene's first, -1000 and -18 find nothing.
    //
    // Over the field, 80 columns that repeat, loaded or activated, the camera stands at X 2 and the columns count round:
    // -10 finds the right wall, -6 both walls, -26 and -42 the floor. At X 368, past the screen's right edge, 272 counts
    // round to the left wall, and 249 reaches the right wall with its last probe alone, carried past 255. The wide scene
    // (WriteWideFieldScene, 260 columns), packed with a word column, answers the hall's and the field's cases shown once
    // and repeating, and at 4160 counts its 520th column round its 260 twice to the left wall; so do the mixed scenes
    // (WriteMixedScenes), of which the program activates the one shown once, 40 columns, or the one that repeats, 80.
    //
    // A screen X narrowed to its low byte read 222 for -34, a column past the camera, 246 for -10, the floor, and 16 for
    // 272, the floor. A program that opens a wall at world Y 32 with Scene.SetTile (at world X `openX`) reads the boxes
    // from their world X, the camera's X plus the signed screen X: the hall's boxes at -34 and -38 over the open cell
    // find nothing, and from world Y 24 they find the wall above it; over a repeating scene, single or activated
    // (#4136), the guard counts the box's columns round the scene's width so changes reached at a negative screen X,
    // straddling column 0, or past the right edge (byte or word screen X, and wide scenes > 255 columns) are read
    // through the guard, while mixed shown-once scenes (including centred narrow ones) and world boxes (`checkWorldBox`)
    // stay unwrapped. A program that reads the box's row from a
    // variable (`rowVariable`) shares its boxes' bodies, which read the screen X's high byte from the shared operands.
    [Theory]
    [InlineData("hall", false, false, 34, new[] { -34, -38, -42, -18 }, new[] { 1, 1, 0, 0 }, -1, false)]
    [InlineData("hall", false, false, 34, new[] { -34, -38, -42, -18 }, new[] { 1, 1, 0, 0 }, -1, true)]
    [InlineData("hall", false, false, 34, new[] { -34, -38, -42, -18 }, new[] { 1, 1, 0, 0 }, 0, false, 24)]
    [InlineData("hall", false, false, 34, new[] { -34, -38, -42, -18 }, new[] { 0, 0, 0, 0 }, 0, false)]
    [InlineData("hall", false, false, 141, new[] { -4, -12, 20, -150 }, new[] { 1, 0, 0, 0 }, -1, false)]
    [InlineData("hall", false, false, null, new[] { -2000, -1000, 48, -18 }, new[] { 0, 0, 1, 0 }, -1, false)]
    [InlineData("field", true, false, 2, new[] { -10, -6, -26, -42 }, new[] { 1, 1, 0, 0 }, -1, false)]
    [InlineData("field", true, false, 2, new[] { -10, -6, -26, -42 }, new[] { 1, 1, 0, 0 }, -1, true)]
    [InlineData("field", true, false, 368, new[] { -26, 272, 249, 200 }, new[] { 0, 1, 1, 0 }, -1, false)]
    [InlineData("field", true, false, 2, new[] { -10, -6, 1270, 1278 }, new[] { 0, 1, 0, 1 }, 624, false)]
    [InlineData("field", true, false, 368, new[] { -370, 272, 249, 200 }, new[] { 1, 0, 1, 0 }, 0, false)]
    [InlineData("field", true, false, 400, new[] { 232, 240, -402, 200 }, new[] { 1, 0, 1, 0 }, 0, false)]
    [InlineData("field", true, false, 2, new[] { -6, -10, 638, -26 }, new[] { 1, 1, 0, 0 }, 0, false, 32, true, true)]
    [InlineData("field", true, true, 2, new[] { -10, -6, -26, -42 }, new[] { 1, 1, 0, 0 }, -1, false)]
    [InlineData("wide", false, false, 34, new[] { -34, -38, -42, -18 }, new[] { 1, 1, 0, 0 }, -1, false)]
    [InlineData("wide", false, false, 34, new[] { -34, -38, -42, -18 }, new[] { 1, 1, 0, 0 }, -1, true)]
    [InlineData("wide", true, false, 2, new[] { -10, -6, -26, 4160 }, new[] { 1, 1, 0, 1 }, -1, false)]
    [InlineData("wide", true, false, 2, new[] { -6, 4160, -10, -26 }, new[] { 1, 0, 1, 0 }, 0, false)]
    [InlineData("hall", false, false, -160, new[] { 300, 304, 296, 320 }, new[] { 1, 1, 0, 0 }, -1, false, 32, false)]
    [InlineData("mixed", false, true, 34, new[] { -34, -38, -42, -18 }, new[] { 1, 1, 0, 0 }, -1, false)]
    [InlineData("mixed", true, true, 2, new[] { -10, -6, -26, -42 }, new[] { 1, 1, 0, 0 }, -1, false)]
    [InlineData("mixed", true, true, 2, new[] { -10, -6, 1270, 638 }, new[] { 0, 1, 0, 1 }, 624, false)]
    [InlineData("mixed", false, true, 34, new[] { -34, -38, -42, -18 }, new[] { 0, 0, 0, 0 }, 0, false)]
    [InlineData("mixed", false, true, 34, new[] { -42, -34, -38, -18 }, new[] { 0, 1, 1, 0 }, 0, false, 24)]
    [InlineData("mixed-narrow", false, true, null, new[] { 48, 44, 192, 0 }, new[] { 0, 0, 1, 0 }, 0, false)]
    public void A_camera_query_at_a_negative_screen_x_reads_the_columns_left_of_the_camera(
        string scene, bool repeats, bool activate, int? cameraX, int[] screenXs, int[] hits, int openX, bool rowVariable, int y = 32, bool constant = true, bool checkWorldBox = false)
    {
        var isMixed = scene is "mixed" or "mixed-narrow";
        var directory = scene switch
        {
            "wide" => WriteWideFieldScene(130),
            "mixed" => WriteMixedScenes(40, 20),
            "mixed-narrow" => WriteMixedScenes(40, 10),
            _ => WriteScenes(fieldCells: 40),
        };
        try
        {
            var map = scene == "wide" ? "wide.tmj" : $"{scene}.tmj";
            var shown = isMixed ? repeats ? "Repeating" : "Bounded" : "Shown";
            var scenes = isMixed
                ? "SceneAsset Repeating = Scene.Load(\"repeating.tmj\"); SceneAsset Bounded = Scene.Load(\"bounded.tmj\");"
                : activate ? $"SceneAsset Shown = Scene.Load(\"{map}\");" : "";
            var repeat = isMixed ? "Scene.RepeatHorizontally(Repeating);" : "Scene.RepeatHorizontally(Shown);";
            var show = activate
                ? $"{repeat} Scene.BeginActivate({shown}); while (!Scene.AdvanceActivation()) {{ Video.WaitVBlank(); }}"
                : $"Scene.Load(\"{map}\"); {(repeats ? "Scene.RepeatHorizontally();" : "")}";
            var row = rowVariable ? "row" : y.ToString();
            var source = $$"""
                import RetroSharp.Portable2D;

                enum TileKind { None, Chest, Bush, Heart, Gem }

                {{scenes}}

                void Main()
                {
                    Video.Init();
                    {{show}}
                    i16 hit0 = 9;
                    i16 hit1 = 9;
                    i16 hit2 = 9;
                    i16 hit3 = 9;
                    i16 top = 9;
                    i16 constant = 9;
                    i16 worldHit = 9;
                    i16 screenX = 0;
                    i16 row = {{y}};
                    u8 frames = 0;
                    while (true)
                    {
                        {{(cameraX is { } x ? $"Camera.SetX({x});" : "")}}
                        Video.WaitVBlank();
                        Camera.Apply();
                        if ({{(cameraX is { } at ? $"Camera.X() == {at} && " : "")}}frames < 71) { frames += 1; }
                        {{(openX >= 0 ? $"if (frames == 20) {{ Scene.SetTile({openX}, 32, \"floor\"); }}" : "")}}
                        if (frames == 70)
                        {
                            screenX = {{screenXs[0]}};
                            hit0 = Camera.AabbTiles(screenX, {{row}}, 8, 16, CollisionFlag.Solid);
                            top = Camera.AabbHitTop(screenX, {{row}}, 8, 16, CollisionFlag.Solid);
                            {{(constant ? $"constant = Camera.AabbTiles({screenXs[0]}, {row}, 8, 16, CollisionFlag.Solid);" : "")}}
                            {{(checkWorldBox ? $"worldHit = Scene.AabbTiles(-6, {row}, 8, 16, CollisionFlag.Solid);" : "")}}
                            screenX = {{screenXs[1]}};
                            hit1 = Camera.AabbTiles(screenX, {{row}}, 8, 16, CollisionFlag.Solid);
                            screenX = {{screenXs[2]}};
                            hit2 = Camera.AabbTiles(screenX, {{row}}, 8, 16, CollisionFlag.Solid);
                            screenX = {{screenXs[3]}};
                            hit3 = Camera.AabbTiles(screenX, {{row}}, 8, 16, CollisionFlag.Solid);
                        }
                    }
                }
                """;
            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory.FullName);
            ushort Address(string name) => build.Report.UserVariables.Single(variable => variable.Name == name).Address;
            var cpu = new NesTestCpu(build.Rom);
            cpu.RunFrames(400);

            (string Name, int Value)[] expected =
            [
                ("hit0", hits[0]), ("hit1", hits[1]), ("hit2", hits[2]), ("hit3", hits[3]), ("top", hits[0] == 1 ? y : -1),
                ("constant", constant ? hits[0] : 9), ("worldHit", checkWorldBox ? 0 : 9),
            ];
            Assert.Equal(
                expected,
                expected.Select(probe => (probe.Name, (int)(short)(cpu.Ram(Address(probe.Name)) | cpu.Ram((ushort)(Address(probe.Name) + 1)) << 8))));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // Writes a 16x16-cell wide scene with solid walls on its top row, first column, and last column.
    private static DirectoryInfo WriteWideFieldScene(int fieldCells)
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-wide-repeat-");
        var sample = Path.Combine(TestRepository.Directory("samples/top-down-rooms"), "assets", "maps");
        var hall = JsonNode.Parse(File.ReadAllText(Path.Combine(sample, "hall.tmj")))!;
        var hallData = hall["layers"]![0]!["data"]!.AsArray().Select(cell => (int)cell!).ToArray();
        // Hall is 10x9 cells: row 0..1 has solid walls (cols 0..9), col 0 is left wall, col 9 is right wall.
        // 17 cells tall = 34 hardware rows (> 32), which compiles onto the packed camera runtime with a column lead.
        const int rows = 17;
        var data = new JsonArray();
        for (var y = 0; y < rows; y++)
        {
            var srcY = y < 9 ? y : 4;
            for (var x = 0; x < fieldCells; x++)
            {
                var srcX = x == 0 ? 0 : x == fieldCells - 1 ? 9 : 1 + (x % 8);
                data.Add((JsonNode)hallData[srcY * 10 + srcX]);
            }
        }

        hall["width"] = fieldCells;
        hall["height"] = rows;
        hall["layers"]![0]!["width"] = fieldCells;
        hall["layers"]![0]!["height"] = rows;
        hall["layers"]![0]!["data"] = data;
        var tileset = hall["tilesets"]![0]!;
        tileset["source"] = Path.GetFullPath(Path.Combine(sample, (string)tileset["source"]!));
        File.WriteAllText(Path.Combine(directory.FullName, "wide.tmj"), hall.ToJsonString());
        return directory;
    }

    private static DirectoryInfo WriteMixedScenes(int repeatingCells, int boundedCells)
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-nes-mixed-repeat-");
        var sample = Path.Combine(TestRepository.Directory("samples/top-down-rooms"), "assets", "maps");
        void WriteMap(string fileName, int cells)
        {
            var hall = JsonNode.Parse(File.ReadAllText(Path.Combine(sample, "hall.tmj")))!;
            var hallData = hall["layers"]![0]!["data"]!.AsArray().Select(cell => (int)cell!).ToArray();
            const int rows = 15;
            var data = new JsonArray();
            for (var y = 0; y < rows; y++)
            {
                var srcY = y < 9 ? y : 4;
                for (var x = 0; x < cells; x++)
                {
                    var srcX = x == 0 ? 0 : x == cells - 1 ? 9 : 1 + (x % 8);
                    data.Add((JsonNode)hallData[srcY * 10 + srcX]);
                }
            }

            hall["width"] = cells;
            hall["height"] = rows;
            hall["layers"]![0]!["width"] = cells;
            hall["layers"]![0]!["height"] = rows;
            hall["layers"]![0]!["data"] = data;
            var tileset = hall["tilesets"]![0]!;
            tileset["source"] = Path.GetFullPath(Path.Combine(sample, (string)tileset["source"]!));
            File.WriteAllText(Path.Combine(directory.FullName, fileName), hall.ToJsonString());
        }

        WriteMap("repeating.tmj", repeatingCells);
        WriteMap("bounded.tmj", boundedCells);
        return directory;
    }

    // The picture is on, every screen pixel whose world X lies outside the hall shows the screen colour, and so does every
    // one above or below the hall where the camera stands above it (at Y 0 some tests print below it), and the hall's top
    // wall shows on every column of it the screen shows, on the lines of its lower tile row.
    private static void AssertShowsTheHallOnce(NesTestCpu cpu, int cameraX, string context, int hallPixels = HallPixels, int cameraY = 0)
    {
        Assert.True((cpu.PpuMask & 0x08) != 0, $"{context}: the screen shows no picture.");
        var backdrop = cpu.PpuVram(0x3F00);
        var outside = (
            from x in Enumerable.Range(0, 256)
            from y in Enumerable.Range(8, 224)
            where cameraX + x < 0 || cameraX + x >= hallPixels || (cameraY < 0 && (cameraY + y < 0 || cameraY + y >= HallLines))
            where cpu.BackgroundColor(x, y) != backdrop
            select $"{x},{y}").ToArray();
        Assert.True(outside.Length == 0, $"{context}: {outside.Length} pixels outside the hall are not the screen colour, first {string.Join(' ', outside.Take(8))}.");
        var wall = (
            from x in Enumerable.Range(0, 256)
            where cameraX + x >= 0 && cameraX + x < hallPixels && (cameraX + x) % 8 == 0
            where Enumerable.Range(0, 64).All(pixel => cpu.BackgroundColor(x + pixel % 8, 8 - cameraY + pixel / 8) == backdrop)
            select x).ToArray();
        Assert.True(wall.Length == 0, $"{context}: the hall's top wall does not show at screen X {string.Join(' ', wall.Take(8))}.");
    }
}

/// <summary>The follow over a narrow scene on the NES: the cases every target shares come from <see cref="NarrowSceneFollowTests"/>.</summary>
public sealed class NesNarrowSceneFollowTests : NarrowSceneFollowTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    protected override int StartCells => 2;

    /// <summary>
    /// The follow holds the camera at the start above a scene shorter than the playfield (#3666), 12 rows on the
    /// playfield's 30: 8 rows above it, the even row nearest the 9 that half the free rows give, which the image holds in
    /// the program's one scene, and the scroll shows from the scene's activation beside the 32-row one, over which the
    /// follow moves the camera vertically, down to the last Y of the 32-row scene once that one is active again, 16.
    /// The 18-row scene activated beside the 12-row one, with no scene taller than the playfield, shows from the start the
    /// image holds, 6 rows above, and so does the 12-row one beside it: the start of the shape the two stream as, not
    /// its own (#3670). The enemy walks from Y 60 to 140, below the screen's middle, so the follow's own bottom
    /// limit, the start over a short scene, is what holds the camera. The scene comes first among the program's, so
    /// that the taller one is not its first.
    /// </summary>
    [Theory]
    [InlineData(false, CameraFollowFixture.OddScene, "small.tmj", -64, null)]
    [InlineData(true, CameraFollowFixture.OddScene, "small.tmj", -64, 16)]
    [InlineData(true, "narrow.tmj", CameraFollowFixture.OddScene, -48, null)]
    [InlineData(true, CameraFollowFixture.OddScene, "narrow.tmj", -48, null)]
    public void A_followed_scene_shorter_than_the_playfield_holds_the_camera_at_its_centred_start(bool activate, string scene, string beside, int start, int? tall)
    {
        var run = Walk(activate, scene, beside, enemyY: 60, declaredFirst: true);
        Assert.Equal((start, start, tall), (run.Signed("game.startY"), run.Signed("game.walkedY"), tall is null ? null : run.Signed("game.wideY")));
    }
}

/// <summary>Camera positions on the NES: the cases every target shares come from <see cref="CameraPlacementTests"/>.</summary>
public sealed class NesCameraPlacementTests : CameraPlacementTests
{
    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    // Half the 12 rows the 18-row scene leaves free of the screen's 30 (#3666).
    protected override int NarrowTop => -48;
}
