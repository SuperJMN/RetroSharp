namespace RetroSharp.NES.Tests;

using System.Text.Json.Nodes;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// A change of scene on the NES (#3429): the cases every target shares come from <see cref="SceneChangeLengthTests"/>.
/// </summary>
public sealed class NesSceneChangeLengthTests : SceneChangeLengthTests
{
    // The closed chest in the sample's tileset, which the field remembers open, and its wall.
    private const int ChestGid = 3;
    private const int WallGid = 2;

    // The row of cells of the field the test walks, near its top: the camera that follows a player there stands at
    // the field's top, wherever it came from, and so does the camera a change of scene places.
    private const int Row = 3;

    // The cells of that row the chests go in, side by side: tile columns 68 to 73.
    private static readonly int[] ChestCells = [34, 35, 36];

    // The columns the activation's image holds, from the scene's first.
    private const int ImageColumns = 64;

    internal override ITargetUnderTest Target => NesUnderTest.Instance;

    // A quarter of a second. The sample's changes take 7 to 11 frames: the blank and the commit's vertical blanks, the
    // four-screen image in 4 calls, the follow's settle, and 4 frames more for the 16 columns the field's far right
    // adds to the image (docs/SceneActivation.md, "NES Runtime Adapter").
    protected override int MaximumDarkFrames => 15;

    // The lines every television shows, once the frame has drawn them with the writes its interrupts make: the first and
    // last 8 lie in the overscan.
    internal override IReadOnlyList<int> ShownBackground(ProgramRun run)
    {
        var cpu = NesUnderTest.Cpu(run);
        cpu.RunUntilScanline(240);
        return [.. from y in Enumerable.Range(8, 224) from x in Enumerable.Range(0, 256) select (int)cpu.BackgroundColor(x, y)];
    }

    // The sample with three chests side by side near the right end of a row of the field's top, and its doors leading
    // to that row. The hall's door arrives 368 pixels in, where the camera stands 240 pixels from the image's first
    // column, over columns the image holds: the change of scene walks it there, and no frame of the walk takes more
    // than its share. The player opens the chests on the way to the tower and comes back through the tower's door,
    // which arrives at the field's far right: the camera's screen there starts at column 48, so the change of scene
    // writes the chests' six columns itself, with rendering off, more columns than the two lists of changed cells
    // hold at once, and with no vertical walk to wait for, so the picture comes on as soon as the screen is said to be
    // written. It shows the chests open, as the field remembers them and as the screen showed them before the player
    // left. With the hall as the sample has it, narrower than the screen, the camera keeps its column in a word, which
    // goes left of 0; with wall to its right up to the screen's 32 columns, it keeps it in a byte.
    [Theory]
    [InlineData(10)]
    [InlineData(16)]
    public void Cells_the_game_changed_show_changed_in_the_columns_a_change_of_scene_writes(int hallCells)
    {
        Assert.True(ChestCells.All(cell => cell * 2 >= ImageColumns), "a chest lies in the columns the activation's image holds, so the change of scene no longer writes it");
        var directory = Directory.CreateTempSubdirectory("retrosharp-scene-change-");
        try
        {
            var sample = TestRepository.Directory("samples/top-down-rooms");
            foreach (var file in Directory.EnumerateFiles(sample, "*", SearchOption.AllDirectories))
            {
                var destination = Path.Combine(directory.FullName, Path.GetRelativePath(sample, file));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination, overwrite: true);
            }

            var field = JsonNode.Parse(File.ReadAllText(Path.Combine(sample, "assets", "maps", "field.tmj")))!;
            foreach (var cell in ChestCells)
            {
                field["layers"]![0]!["data"]![(Row * 40) + cell] = ChestGid;
            }

            foreach (var place in field["layers"]![2]!["objects"]!.AsArray())
            {
                place!["y"] = Row * 16;
                if ((string)place["name"]! == "from-hall")
                {
                    place["x"] = 368;
                }
            }

            File.WriteAllText(Path.Combine(directory.FullName, "assets", "maps", "field.tmj"), field.ToJsonString());
            var hall = JsonNode.Parse(File.ReadAllText(Path.Combine(sample, "assets", "maps", "hall.tmj")))!;
            var hallLayer = hall["layers"]![0]!;
            var hallData = hallLayer["data"]!.AsArray().Select(cell => (int)cell!).ToArray();
            hallLayer["data"] = new JsonArray([.. Enumerable.Range(0, 9 * hallCells).Select(index => (JsonNode)(index % hallCells < 10 ? hallData[(index / hallCells * 10) + (index % hallCells)] : WallGid))]);
            hallLayer["width"] = hallCells;
            hall["width"] = hallCells;
            File.WriteAllText(Path.Combine(directory.FullName, "assets", "maps", "hall.tmj"), hall.ToJsonString());

            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(File.ReadAllText(Path.Combine(sample, "src", "main.rcs")), directory.FullName);
            var run = Target.Run(NesUnderTest.Of(build));
            var placing = new NesHeldPlaceCycles(NesUnderTest.Cpu(run), build);
            var frame = 0;
            void RunFrame()
            {
                run.RunFrames(++frame);
                placing.EndFrame();
            }

            while (frame < 90)
            {
                RunFrame();
            }

            // The camera starts left of the narrow hall, centred, at a negative X, which only a word holds.
            Assert.True(
                (hallCells == 10) == (run.CameraTargetX >= 0x8000),
                $"the camera starts at X {run.CameraTargetX} over a hall of {hallCells} cells, so the test no longer runs the camera's column in a word and in a byte");

            void Walk(string button, Func<bool> arrived, string what)
            {
                run.Held.Add(button);
                for (var walked = 0; !arrived() && walked < 600; walked++)
                {
                    RunFrame();
                }

                run.Held.Clear();
                Assert.True(arrived(), $"the player never {what}, so the test no longer comes back to the chests");
            }

            void ThroughADoor(string button, string door)
            {
                Walk(button, () => !run.DisplayOn, $"reached {door}");
                Walk(button, () => run.DisplayOn, $"saw the scene behind {door}");
            }

            ThroughADoor("right", "the hall's door");
            Assert.Equal((368, Row * 16), (run.Word("game.player.x"), run.Word("game.player.y")));
            Walk("right", () => run.Word("game.player.x") >= (ChestCells[0] * 16) - 28, "came near the chests");
            var closed = ShownBackground(run);
            Walk("right", () => run.Word("game.player.x") >= (ChestCells[^1] * 16) + 24, "walked over the chests");
            var open = ShownBackground(run);
            Assert.False(closed.SequenceEqual(open), "the chests show the same before and after the player walks over them, so the test no longer opens them");

            // Down to the row of the tower's door, which the top row's wall does not have.
            run.SetWord("game.player.y", 240);
            ThroughADoor("right", "the tower's door");
            ThroughADoor("left", "the door back to the field");
            Assert.True(open.SequenceEqual(ShownBackground(run)), "the field does not come back as the player left it, with the chests open");
            Assert.InRange(placing.Most, 10_000, NesHeldPlaceCycles.MostAFrame);
            run.AssertVideoSafe();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // Activating a scene smaller than the screen from a scrolling zone wider and taller than the screen in a program
    // with a HUD row (#3701): the small scene shows centred in the playfield (#4096), its start's rows that wrap onto
    // the HUD split's rows hidden (after a 58-row zone whose split sits at rows 58-59, and a 54-row zone whose split
    // sits at rows 54-55; after the latter an 18-row room starts on the blank rows past the split and hides none). The
    // next picture comes on within MaximumDarkFrames, shows the HUD's text row and the hero, and steps again. The HUD's
    // HP becomes HQ in the step that starts the change, and its row shows HQ from the first picture after it, with the H
    // the activation leaves as it was (#4097). After a 26-row zone a HUD of two rows takes the split's rows 28 and 29 of
    // the first name table and row 0 of the one below it, the cropped row; the camera there shows the hall from its top (#4122).
    [Theory]
    [InlineData(29, 9, 96, -32, new[] { 31 }, 1, "shows name-table rows 58 to 59")]
    [InlineData(27, 5, 64, -64, new[] { 63 }, 1, "shows name-table rows 54 to 55")]
    [InlineData(27, 9, 96, -32, new int[0], 1, "shows name-table rows 54 to 55")]
    [InlineData(13, 9, 96, 0, new int[0], 2, "shows name-table rows 28 to 30")]
    public void A_change_from_a_scrolling_zone_to_a_small_scene_with_a_hud_shows_within_the_bound(int zoneTiles, int smallTiles, int heroY, int expectedCameraY, int[] backgroundOnLines, int hudRows, string splitRows)
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-hud-scene-change-");
        try
        {
            var sample = TestRepository.Directory("samples/top-down-rooms");
            foreach (var file in Directory.EnumerateFiles(sample, "*", SearchOption.AllDirectories))
            {
                var destination = Path.Combine(directory.FullName, Path.GetRelativePath(sample, file));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination, overwrite: true);
            }

            File.Copy(TestRepository.File("samples/text-print/assets/fonts/font.png"), Path.Combine(directory.FullName, "font.png"));
            CropMapRows(Path.Combine(directory.FullName, "assets", "maps", "field.tmj"), zoneTiles);
            CropMapRows(Path.Combine(directory.FullName, "assets", "maps", "tower.tmj"), zoneTiles);
            if (smallTiles < 9)
            {
                CropMapRows(Path.Combine(directory.FullName, "assets", "maps", "hall.tmj"), smallTiles);
            }

            var source = File.ReadAllText(Path.Combine(sample, "src", "main.rcs"))
                .Replace(
                    "SpriteAsset Sword = Sprite.Asset(\"assets/sprites/sword.png\", 16, 16);",
                    "SpriteAsset Sword = Sprite.Asset(\"assets/sprites/sword.png\", 16, 16);\nFontAsset Ui = Font.Asset(\"font.png\", \"ABCDEFGHIJKLMNOPQRSTUVWXYZ!?\");",
                    StringComparison.Ordinal)
                .Replace(
                    "Player player;",
                    "Player player;\n    i16 cameraY;",
                    StringComparison.Ordinal)
                .Replace(
                    "player.x = 32;\n        player.y = 64;\n        Scene.Activate(Hall);",
                    $"player.x = 64;\n        player.y = {heroY};\n        Scene.Activate(Field);\n        Hud.Print(Ui, 0, {hudRows - 1}, \"HP\");",
                    StringComparison.Ordinal)
                .Replace(
                    "if (Input.IsDown(Button.Right))",
                    $"cameraY = Camera.Y();\n        if (Input.WasPressed(Button.Start)) {{ player.x = 64; player.y = {heroY}; Hud.Print(Ui, 1, {hudRows - 1}, \"Q\"); Scene.Activate(Hall); return; }}\n        if (Input.IsDown(Button.Right))",
                    StringComparison.Ordinal)
                .Replace("Scene.SetTile(cut.contact.column * 8, cut.contact.row * 8, \"floor\");", string.Empty, StringComparison.Ordinal)
                .Replace("Scene.SetTile(x, y, \"chest-open\");", string.Empty, StringComparison.Ordinal)
                .Replace("Scene.Collect(x, y, 8, 8, TileKind.Heart);", string.Empty, StringComparison.Ordinal)
                .Replace("Scene.Collect(x, y, 8, 8, TileKind.Gem);", string.Empty, StringComparison.Ordinal);

            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory.FullName);
            Assert.Contains(splitRows, build.Report.ExtensionSections.Hud().Why, StringComparison.Ordinal);

            var run = Target.Run(NesUnderTest.Of(build));
            var frame = 30;
            run.RunFrames(frame);
            Assert.True(run.DisplayOn, "the scrolling zone did not show at the start");
            Assert.Equal(0, run.Signed("game.cameraY"));
            // The HUD's text row, at line 224, and the pixels of its cell at a column.
            var hudRow = 216 * 256;
            int[] Cell(IEnumerable<int> picture, int column) =>
                [.. from line in Enumerable.Range(0, 8) from x in Enumerable.Range(0, 8) select picture.ElementAt(hudRow + (line * 256) + (column * 8) + x)];
            var before = ShownBackground(run).ToArray();

            run.Held.Add("start");
            for (var waited = 0; run.DisplayOn && waited < 30; waited++)
            {
                run.RunFrames(++frame);
            }

            run.Held.Clear();
            Assert.False(run.DisplayOn, "Start did not trigger the scene change");

            var dark = 0;
            while (!run.DisplayOn && dark <= MaximumDarkFrames)
            {
                dark++;
                run.RunFrames(++frame);
            }

            Assert.True(dark <= MaximumDarkFrames, $"no picture after {dark} frames; the target allows {MaximumDarkFrames}");
            var first = ShownBackground(run);
            Assert.True(first.Distinct().Skip(1).Any(), "the picture that came on is blank");

            run.RunFrames(frame += 4);
            Assert.Equal(expectedCameraY, run.Signed("game.cameraY"));

            // One HUD row at line 224 and only the backdrop above and below the small scene within the playfield.
            var cpu = NesUnderTest.Cpu(run);
            var writesBefore = cpu.PpuWrites.Count;
            cpu.RunUntilScanline(240);
            var backdrop = cpu.PpuVram(0x3F00);
            var sceneTop = -expectedCameraY;

            // The lines that would show the split's rows above the scene show with the background off, which one
            // interrupt turns on in the horizontal blank of the line before the scene's first (#4096).
            var backgroundOn = cpu.PpuWrites.Skip(writesBefore)
                .Where(write => write.Register == 0x2001 && write.InIrqHandler)
                .Select(write => cpu.PpuTiming(write.Cycle, true))
                .ToArray();
            Assert.Equal(backgroundOnLines, backgroundOn.Select(timing => timing.Scanline));
            Assert.All(backgroundOn, timing => Assert.InRange(timing.Dot, 257, 320));
            var sceneBottom = sceneTop + (smallTiles * 16);
            var marginPixels = (
                from line in Enumerable.Range(0, 224)
                where line < sceneTop || line >= sceneBottom
                from x in Enumerable.Range(0, 256)
                where cpu.BackgroundColor(x, line) != backdrop
                select $"{x},{line}").ToArray();
            Assert.True(marginPixels.Length == 0, $"pixels outside the small scene (rows {sceneTop}..{sceneBottom - 1}) are not the backdrop: {string.Join(' ', marginPixels.Take(8))}");
            Assert.True(
                Enumerable.Range(224, 8).Any(line => Enumerable.Range(0, 256).Any(x => cpu.BackgroundColor(x, line) != backdrop)),
                "the HUD row at line 224 shows no glyph");

            // The hero sprite is visible at its screen Y (heroY - expectedCameraY).
            Assert.Contains(run.ShownSprites, sprite => sprite.Y == heroY - expectedCameraY);

            run.Held.Add("a");
            run.RunFrames(frame += 8);
            run.Held.Clear();
            Assert.True(run.Byte("game.player.strike") is > 0 and <= 8, $"the game did not keep stepping after the scene change (strike={run.Byte("game.player.strike")})");

            run.RunFrames(frame += 20);
            var later = ShownBackground(run);
            Assert.True(first.SequenceEqual(later), "the picture changed after it came on");
            Assert.True(Cell(before, 0).SequenceEqual(Cell(later, 0)), "the HUD's H, which no print wrote again, changed with the scene");
            Assert.False(Cell(before, 1).SequenceEqual(Cell(later, 1)), "the HUD shows HP after the change, not the HQ printed as it began");
            run.AssertVideoSafe();
            Assert.Equal(0, run.Resets);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // A 30-row scene that does not stream columns beside a HUD row (#3701): the HUD owns screen row 29, so the band
    // takes no bottom-overscan inset, CameraYRange.Largest stays 16 (30 - 28 rows), and follow's settle reaches Y 16
    // when the hero enters near the bottom instead of spinning forever.
    [Fact]
    public void A_change_to_a_thirty_row_scene_with_a_hud_settles_at_the_bottom_within_the_bound()
    {
        var directory = Directory.CreateTempSubdirectory("retrosharp-hud-thirty-row-");
        try
        {
            var sample = TestRepository.Directory("samples/top-down-rooms");
            foreach (var file in Directory.EnumerateFiles(sample, "*", SearchOption.AllDirectories))
            {
                var destination = Path.Combine(directory.FullName, Path.GetRelativePath(sample, file));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination, overwrite: true);
            }

            File.Copy(TestRepository.File("samples/text-print/assets/fonts/font.png"), Path.Combine(directory.FullName, "font.png"));
            // Crop field to 20x15 16x16 tiles (40x30 8x8 cells: fits 64-column ring without column streaming, 30 rows tall).
            var fieldPath = Path.Combine(directory.FullName, "assets", "maps", "field.tmj");
            var field = JsonNode.Parse(File.ReadAllText(fieldPath))!;
            var oldWidth = (int)field["width"]!;
            field["width"] = 20;
            field["height"] = 15;
            foreach (var layer in field["layers"]!.AsArray())
            {
                if ((string?)layer!["type"] == "tilelayer")
                {
                    var data = layer["data"]!.AsArray().Select(cell => (int)cell!).ToArray();
                    layer["width"] = 20;
                    layer["height"] = 15;
                    layer["data"] = new JsonArray([.. Enumerable.Range(0, 15).SelectMany(row => Enumerable.Range(0, 20).Select(col => (JsonNode)data[(row * oldWidth) + col]))]);
                }
            }

            File.WriteAllText(fieldPath, field.ToJsonString());

            const string source = """
                import RetroSharp.Portable2D;

                SceneAsset Hall = Scene.Load("assets/maps/hall.tmj");
                SceneAsset Room = Scene.Load("assets/maps/field.tmj");
                SpriteAsset Hero = Sprite.Asset("assets/sprites/hero.png", 16, 16);
                FontAsset Ui = Font.Asset("font.png", "ABCDEFGHIJKLMNOPQRSTUVWXYZ!?");
                enum TileKind { None, Chest, Bush, Heart, Gem }

                struct Player : ICameraTarget
                {
                    i16 x;
                    i16 y;
                    pure i16 X() => x;
                    pure i16 Y() => y;
                }

                struct ThirtyRowGame : IGame
                {
                    Player player;
                    i16 cameraY;

                    void Start()
                    {
                        player.x = 64;
                        player.y = 64;
                        Scene.Activate(Hall);
                        Hud.Print(Ui, 0, 0, "HP");
                        Camera.Follow(player);
                    }

                    void Update()
                    {
                        cameraY = Camera.Y();
                        if (Input.WasPressed(Button.Start))
                        {
                            player.x = 64;
                            player.y = 200;
                            Scene.Activate(Room);
                        }
                    }

                    void Draw()
                    {
                        Sprite.DrawWorld(Hero, player.x, player.y, 0);
                    }
                }

                void Main()
                {
                    ThirtyRowGame game;
                    Game.Run(ref game);
                }
                """;

            var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory.FullName);
            Assert.Contains("shows name-table rows 30 to 31", build.Report.ExtensionSections.Hud().Why, StringComparison.Ordinal);

            var run = Target.Run(NesUnderTest.Of(build));
            var frame = 30;
            run.RunFrames(frame);
            Assert.True(run.DisplayOn, "the hall did not show at the start");

            run.Held.Add("start");
            for (var waited = 0; run.DisplayOn && waited < 30; waited++)
            {
                run.RunFrames(++frame);
            }

            run.Held.Clear();
            Assert.False(run.DisplayOn, "Start did not trigger the change to the 30-row room");

            var dark = 0;
            while (!run.DisplayOn && dark <= MaximumDarkFrames)
            {
                dark++;
                run.RunFrames(++frame);
            }

            Assert.True(dark <= MaximumDarkFrames, $"no picture after {dark} frames; the target allows {MaximumDarkFrames}");
            run.RunFrames(frame += 4);
            Assert.Equal(16, run.Signed("game.cameraY"));
            run.AssertVideoSafe();
            Assert.Equal(0, run.Resets);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void CropMapRows(string path, int rows)
    {
        var map = JsonNode.Parse(File.ReadAllText(path))!;
        var width = (int)map["width"]!;
        map["height"] = rows;
        foreach (var layer in map["layers"]!.AsArray())
        {
            if ((string?)layer!["type"] == "tilelayer")
            {
                layer["height"] = rows;
                layer["data"] = new JsonArray([.. layer["data"]!.AsArray().Take(width * rows).Select(cell => (JsonNode)(int)cell!)]);
            }
        }

        File.WriteAllText(path, map.ToJsonString());
    }
}
