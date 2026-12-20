namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;
using Layout = RetroSharp.NES.NesRuntimeMemoryLayout;

/// <summary>
/// samples/pause-screen on the NES (#3747): the hero cuts a bush, which drops a gem, and takes the gem that lies in
/// the zone, while a slime paces; Start covers the zone with the page, the pad moves its cursor, and Start shows the
/// zone again. The zone fills the name tables' ring, so the page is written over the first name table and the
/// screen's columns are written again from the zone's pack. What a player sees: a few frames without a picture each
/// way, never a frame that mixes the two screens, the HUD on every frame with a picture, the page's text at the
/// cells the game names, the zone back as it was left, to the pixel and to the byte, and a zone that scrolls on as
/// one never covered does. The bag of validation/fixtures/emberwick-v1 is the same page (#3956).
/// </summary>
[LongRunning]
public sealed class NesScenePauseSampleTests
{
    // The frames without a picture: covering, and uncovering, the bound SceneChangeLengthTests holds a door to.
    private const int CoverFrames = 4;
    private const int UncoverFrames = 15;

    // The page's text: PAUSED, POTION and WAND.
    private const int PageGlyphs = 16;

    [Fact]
    public void The_page_covers_the_zone_and_the_zone_comes_back_as_it_was()
    {
        var game = Game.Start();
        game.CutTheBushAndTakeTheGem();
        var (cameraX, cameraY) = game.Camera;
        Assert.True(cameraX % 8 != 0 && cameraY % 8 != 0, $"The camera is at ({cameraX}, {cameraY}): the zone is not scrolled by a part of a cell on both axes.");
        Assert.Equal(1, game.Run.Byte("game.drop.live"));
        Assert.Equal(1, game.Run.Byte("game.gems"));
        var slimeX = game.Run.Signed("game.foes.slots[0].x");
        game.Step(1);
        Assert.True(game.Run.Signed("game.foes.slots[0].x") != slimeX, "The slime does not walk, so the run does not leave an enemy mid-walk.");
        Assert.True(game.PrintedCells() > 300, "The zone leaves most of the screen blank, so a blank page cannot be told from it.");
        var hud = game.HudCells();
        Assert.Equal(12, hud.Count(tile => tile != 0)); // GEMS 01  POTION

        // Opening: every frame with a picture until the page shows is the zone's, and at most a few have none.
        game.Held.Add("start");
        var zone = game.Picture();
        var state = game.SceneState();
        var camera = game.CameraState();
        var dark = 0;
        for (var opening = 1; !game.ShowsPage; opening++)
        {
            Assert.True(opening <= CoverFrames + 4, "The page did not show within 8 frames of Start.");
            if (game.Run.DisplayOn)
            {
                Assert.Equal(0, dark);
                Assert.Equal(hud, game.HudCells());
                zone = game.Picture();
                state = game.SceneState();
                camera = game.CameraState();
            }
            else
            {
                dark++;
            }

            game.Step(1);
        }

        game.Held.Remove("start");
        Assert.InRange(dark, 1, CoverFrames);

        // The page's first frame: blank, at the first name table's corner, with its own sprite, the cursor, and the HUD.
        Assert.Equal((0, 0), game.Scroll);
        Assert.Equal((16, 40), game.Cursor());
        Assert.Equal(hud, game.HudCells());
        Assert.Equal(state, game.SceneState());
        game.Step(4);

        // The text at the cells the game names: PAUSED at (2, 2), POTION at (4, 5), WAND at (4, 7), in the colors
        // the HUD's text has.
        var paused = game.PageCells(2, 2, 6);
        var potion = game.PageCells(4, 5, 6);
        var wand = game.PageCells(4, 7, 4);
        Assert.DoesNotContain(0, paused.Concat(potion).Concat(wand));
        Assert.Equal(paused[0], potion[0]); // P
        Assert.Equal(potion[1], potion[4]); // O
        Assert.Equal(paused[1], wand[1]); // A
        Assert.Equal(potion[5], wand[2]); // N
        Assert.Equal(paused[5], wand[3]); // D
        Assert.Equal(11, paused.Concat(potion).Concat(wand).Distinct().Count()); // P A U S E D O T I N W
        Assert.Equal(potion, hud.Skip(10).Take(6)); // GEMS 01  POTION
        Assert.Equal(PageGlyphs, game.PrintedCells());
        Assert.Equal(game.HudColors(), game.PageColors());

        // The pad moves the cursor, and the HUD, which stays, names the item it points at; the page keeps its text.
        game.Press("down");
        Assert.Equal((16, 56), game.Cursor());
        Assert.Equal(1, game.Run.Byte("game.choice"));
        game.Step(4);
        var named = game.HudCells();
        Assert.Equal(wand, named.Skip(10).Take(4)); // GEMS 01  WAND
        Assert.Equal(PageGlyphs, game.PrintedCells());

        // Nothing of the zone moves while the page is open, and the page keeps its cursor to its last frame.
        game.Step(20);
        Assert.Equal(state, game.SceneState());
        game.Held.Add("start");
        dark = 0;
        for (var closing = 1; game.ShowsPage || !game.Run.DisplayOn; closing++)
        {
            Assert.True(closing <= UncoverFrames + 4, "The zone did not show within 19 frames of Start.");
            if (game.Run.DisplayOn)
            {
                Assert.Equal(0, dark);
                Assert.Equal((16, 56), game.Cursor());
                Assert.Equal(named, game.HudCells());
            }
            else
            {
                dark++;
            }

            game.Step(1);
        }

        // Closing: the first frame with a picture that is not the page is the zone's last picture, under the camera
        // as it stood.
        game.Held.Remove("start");
        Assert.InRange(dark, 1, UncoverFrames);
        Assert.Equal(zone, game.Picture());
        Assert.Equal(camera, game.CameraState());
        Assert.Equal(named, game.HudCells());

        // The game goes on: the slime walks, and the page opens again blank but for its text.
        game.Step(8);
        Assert.NotEqual(state, game.SceneState());
        game.Press("start");
        game.Step(CoverFrames + 8);
        Assert.True(game.ShowsPage, "The page did not show the second time.");
        Assert.Equal(PageGlyphs, game.PrintedCells());
        Assert.Equal(potion, game.PageCells(4, 5, 6));
        Assert.Equal((16, 56), game.Cursor());

        game.AssertSafe();
    }

    // The zone after the page, walked a screen's width and height each way, against the same walk of a zone never
    // covered: the screen shows the same cells with the same colors on every frame, the cut bush and the taken gem
    // among them.
    [Fact]
    public void Walking_on_after_the_page_shows_the_zone_as_one_never_covered()
    {
        var covered = Game.Start();
        var plain = Game.Start();
        covered.CutTheBushAndTakeTheGem();
        plain.CutTheBushAndTakeTheGem();

        covered.Press("start");
        covered.Step(CoverFrames + 6);
        Assert.True(covered.ShowsPage, "The page did not show.");
        covered.Press("start");
        covered.Step(UncoverFrames + 6);
        Assert.True(covered.Run.DisplayOn && !covered.ShowsPage, "The zone did not come back.");
        Assert.Equal(plain.Background(), covered.Background());

        foreach (var (button, pixels) in new[] { ("right", 256), ("down", 224), ("left", 256), ("up", 224) })
        {
            var from = covered.Camera;
            covered.Held.Add(button);
            plain.Held.Add(button);
            for (var frame = 0; frame < pixels / 2; frame++)
            {
                covered.Step(1);
                plain.Step(1);
                Assert.True(plain.Background() == covered.Background(), $"Walking {button}, frame {frame}: the zone that was covered shows another background.");
                Assert.Equal(plain.Scroll, covered.Scroll);
            }

            covered.Held.Remove(button);
            plain.Held.Remove(button);
            var to = covered.Camera;
            Assert.True(Math.Abs(to.X - from.X) + Math.Abs(to.Y - from.Y) >= 64, $"Walking {button} moved the camera from {from} to {to}: the walk does not stream eight columns or rows.");
        }

        covered.AssertSafe();
    }

    // validation/fixtures/emberwick-v1 (#3956): the bag is the same page over the overworld, with the wand to choose, a bush cut and
    // an enemy walking; it closes on the room as it was left.
    [Fact]
    public void Emberwicks_bag_covers_the_room_and_the_room_comes_back_as_it_was()
    {
        var build = NesSampleProjectBuilds.Build("validation/fixtures/emberwick-v1/emberwick.retrosharp.json");
        // Only the lines the NES shows over several frames (RS2012): every print outside the HUD is on a cover, so no
        // RS2006 lost-prints warning is reported (#4059).
        Assert.All(build.Report.PerformanceWarnings, warning => Assert.Equal("RS2012", warning.Code));
        var game = Game.Start(build);
        game.Route.ReachTheBushes();
        var uncut = (Picture: game.Background(), Remembered: game.Remembered());
        game.Route.Strike();
        Assert.NotEqual(uncut.Picture, game.Background());
        Assert.NotEqual(uncut.Remembered, game.Remembered());
        game.Route.TakeTheWand();
        game.Route.WalkToAnEnemyInView(game.Picture, () => game.Camera);
        // The cut bush and the open chest.
        var cut = game.Remembered();
        var foes = game.Bytes("game.foes.");
        game.Step(4);
        Assert.True(foes != game.Bytes("game.foes."), "No enemy walks, so the run does not leave an enemy mid-walk.");

        game.Held.Add("start");
        var room = game.Picture();
        var state = game.SceneState();
        var dark = 0;
        for (var opening = 1; !game.ShowsPage; opening++)
        {
            Assert.True(opening <= CoverFrames + 4, "The bag did not show within 8 frames of Start.");
            if (game.Run.DisplayOn)
            {
                Assert.Equal(0, dark);
                room = game.Picture();
                state = game.SceneState();
            }
            else
            {
                dark++;
            }

            game.Step(1);
        }

        game.Held.Remove("start");
        game.Step(4);

        // ITEMS, POTION and WAND, and the cursor beside the potion, then, moved, beside the wand.
        Assert.Equal(15, game.PrintedCells());
        Assert.DoesNotContain(0, game.PageCells(4, 5, 6).Concat(game.PageCells(4, 7, 4)));
        var cursor = game.Cursor();
        game.Press("down");
        Assert.Equal((cursor.X, cursor.Y + 16), game.Cursor());

        game.Step(20);
        Assert.Equal(state, game.SceneState());
        game.Held.Add("start");
        for (var closing = 1; game.ShowsPage || !game.Run.DisplayOn; closing++)
        {
            Assert.True(closing <= UncoverFrames + 4, "The room did not show within 19 frames of Start.");
            game.Step(1);
        }

        // The room's last picture, with the enemy where it stood, and the bush still cut.
        game.Held.Remove("start");
        Assert.Equal(room, game.Picture());
        Assert.Equal(cut, game.Remembered());
        Assert.Equal(1, game.Run.Byte("game.player.item")); // the wand
        game.AssertSafe();
    }

    // validation/fixtures/emberwick-v1 (#3708): the sword cuts every bush of the field, and they stay cut while the camera scrolls to the
    // chest of the north-east and back.
    [Fact]
    public void Emberwicks_field_is_cut_whole_and_stays_cut_while_the_camera_scrolls_away_and_back()
    {
        var game = Game.Start(NesSampleProjectBuilds.Build("validation/fixtures/emberwick-v1/emberwick.retrosharp.json"));
        game.UnhurtRoute.CutTheFieldAndScrollAwayAndBack(game.ChangedCells, () => game.Camera, game.Background, screenWidth: 256);
        game.AssertSafe();
    }

    // validation/fixtures/emberwick-v1 (#4127): with the whole field cut, the hero walking right beside and through its cut clumps
    // keeps a step on 57 frames of 60 or more, as the benchmark's walk does. From (22, 3) a Walker of the field walks on screen
    // below the hero as well as the Bat that chases him, which takes two of those steps: it is the Walker the lifecycle dropped
    // until #4748 while its spawn stayed in view.
    [Theory]
    [InlineData(22, 3, 55)]
    [InlineData(25, 7, 57)]
    [InlineData(27, 8, 57)]
    [InlineData(29, 9, 57)]
    [InlineData(33, 13, 57)]
    public void Emberwicks_hero_keeps_his_steps_walking_into_the_cut_field(int column, int row, int least)
    {
        var game = Game.Start(NesSampleProjectBuilds.Build("validation/fixtures/emberwick-v1/emberwick.retrosharp.json"));
        var steps = game.UnhurtRoute.StepsRightThroughTheCutField(column, row, game.ChangedCells);
        Assert.True(steps >= least, $"From cell ({column}, {row}) the hero took {steps} steps in 60 frames.");
        game.AssertSafe();
    }

    // validation/fixtures/emberwick-v1 (#4040): the villager's sign shows its message in a box over the playfield's last two rows, its
    // line from column 2 of the cells the screen shows there, and A gives the map back under it as it was.
    [Fact]
    public void Emberwicks_message_shows_in_a_box_and_the_map_comes_back_as_it_was()
    {
        const int boxTop = 26;
        var game = Game.Start(NesSampleProjectBuilds.Build("validation/fixtures/emberwick-v1/emberwick.retrosharp.json"));
        game.Route.ReachTheSign();
        game.Step(4);
        var map = game.Background();
        var camera = game.Camera;
        game.Press("a");
        game.Route.WaitForTheBox();

        // A WAND LIES, less its two spaces, at column 2 of the box's first row and EAST. at column 2 of its second; the
        // rest of the box, across the 33 columns the screen shows parts of, is blank.
        Assert.Equal(9, game.PageCells(2, boxTop, 11).Count(tile => tile != 0));
        Assert.Equal(5, game.PageCells(2, boxTop + 1, 5).Count(tile => tile != 0));
        Assert.Equal(14, game.PageCells(0, boxTop, 33).Concat(game.PageCells(0, boxTop + 1, 33)).Count(tile => tile != 0));

        // The room shows above the box as it was, down to the row the box may blank above its first, a part of a cell
        // up, with the hero over it.
        Assert.Equal(map[..((boxTop - 2) * 8 * 256)], game.Background()[..((boxTop - 2) * 8 * 256)]);
        Assert.Contains(game.Run.ShownSprites, sprite => (sprite.X, sprite.Y) == (game.Run.Signed("game.player.body.x") - camera.X, game.Run.Signed("game.player.body.y") - camera.Y));

        game.Route.CloseTheBox();
        Assert.Equal(camera, game.Camera);
        Assert.Equal(map, game.Background());
        game.AssertSafe();
    }

    private sealed class Game
    {
        // The playfield: the screen's rows above the HUD's row and the row the bottom overscan crops.
        private const int Rows = 28;
        private const int Columns = 32;

        private readonly NesTestCpu cpu;
        private readonly NesRomBuildResult build;

        private int frames;

        private Game(NesRomBuildResult build, ProgramRun run)
        {
            this.build = build;
            Run = run;
            cpu = NesUnderTest.Cpu(run);
        }

        public ProgramRun Run { get; }

        public ISet<string> Held => Run.Held;

        public (int X, int Y) Camera =>
            NesUnderTest.Camera(Run);

        // Where the picture's first line starts in the four name tables, stacked two by two.
        public (int X, int Y) Scroll => cpu.ShownScroll(0);

        // The page: a picture that is blank but for the page's text.
        public bool ShowsPage => Run.DisplayOn && PrintedCells() <= PageGlyphs;

        public static Game Start()
        {
            var build = NesSampleProjectBuilds.Build("samples/pause-screen/pause-screen.retrosharp.json");
            // The HUD's line is 16 cells, which the NES shows over two frames, 8 a frame.
            Assert.All(build.Report.PerformanceWarnings, warning => Assert.Equal("RS2012", warning.Code));
            return Start(build);
        }

        public static Game Start(NesRomBuildResult build)
        {
            var game = new Game(build, NesUnderTest.Instance.Run(NesUnderTest.Of(build)));
            game.Step(40);
            return game;
        }

        // The hero walks a tile to the right and strikes: the sword cuts the bush, which drops its gem. Then up and
        // to the right, past the drop, onto the gem that lies in the zone, which the hero takes, and back down until
        // the camera, which follows the hero past the middle of the screen, stands a part of a cell down the zone.
        public void CutTheBushAndTakeTheGem()
        {
            Walk("right", 8);
            Press("a");
            Step(20);
            Walk("up", 15);
            Walk("right", 19);
            Walk("down", 16);
            Step(4);
        }

        // Emberwick's walk to a bush and the wand.
        public EmberwickRoute Route => new(Run.Signed, Run.Byte, Held, Step, "a", "b");

        // Emberwick's walk, its hero kept unhurt on each frame: a hurt hero takes no other hit, and the game counts his
        // hurt frames down before it checks the hits.
        public EmberwickRoute UnhurtRoute => new(Run.Signed, Run.Byte, Held, frames =>
        {
            for (var frame = 0; frame < frames; frame++)
            {
                Run.SetByteAt(Run.Variables["game.player.hurt"].Address, 2);
                Step(1);
            }
        }, "a", "b");

        // The bytes of every variable whose name starts with the prefix, such as an actor pool's.
        public string Bytes(string prefix) => string.Join(
            ' ',
            Run.Variables.Values.Where(variable => variable.Name.StartsWith(prefix, StringComparison.Ordinal))
                .OrderBy(variable => variable.Address)
                .Select(variable => $"{variable.Name}={string.Concat(Enumerable.Range(variable.Address, variable.Size).Select(address => Run.ByteAt(address).ToString("X2")))}"));

        public void Walk(string button, int count)
        {
            Held.Add(button);
            Step(count);
            Held.Remove(button);
        }

        public void Press(string button)
        {
            Held.Add(button);
            Step(2);
            Held.Remove(button);
            Step(2);
        }

        // To the last line of the picture of the frame `count` frames on, so what the run shows is that picture, the
        // split's rows too.
        public void Step(int count)
        {
            frames += count;
            Run.RunFrames(frames);
            cpu.RunUntilScanline(240);
        }

        // The playfield's cells that are not blank.
        public int PrintedCells() => Enumerable.Range(0, Rows).Sum(row => Cells(0, Columns, line: row * 8).Count(tile => tile != 0));

        // The tiles of `count` cells of the page from screen cell column, row.
        public int[] PageCells(int column, int row, int count) => Cells(column, count, line: row * 8);

        // The HUD's row of cells, which the split shows from its own name-table rows.
        public int[] HudCells() => Cells(0, Columns, line: Rows * 8);

        // The colors of the pixels the page's text and the HUD's draw: each has the font's.
        public uint[] PageColors() => Colors(2 * 8, 2 * 8, 6 * 8);

        public uint[] HudColors() => Colors(0, Rows * 8, Columns * 8);

        // The top-left corner of the sprites on the screen: the cursor's, over the page.
        public (int X, int Y) Cursor()
        {
            Assert.NotEmpty(Run.ShownSprites);
            return (Run.ShownSprites.Min(sprite => sprite.X), Run.ShownSprites.Min(sprite => sprite.Y));
        }

        // The playfield's background, a color a pixel.
        public string Background() =>
            string.Concat(from y in Enumerable.Range(0, Rows * 8) from x in Enumerable.Range(0, 256) select (char)('0' + cpu.BackgroundColor(x, y)));

        // What the screen shows above the HUD, whose text the game changes: the background and the sprites on it,
        // whatever their entries in the table.
        public string Picture() =>
            $"{Background()} {string.Join(' ', Run.ShownSprites.Select(sprite => $"{sprite.X},{sprite.Y},{sprite.Tile}").Order(StringComparer.Ordinal))}";

        // The camera as the runtime keeps it: its position, its target and the position the picture shows.
        public string CameraState() => Bytes(
            ("camera", CameraFields("X", "XHigh", "TileColumn", "TileColumnHigh", "Y", "YHigh", "TileRow")),
            ("target", CameraFields("WalkTarget", "WalkTargetHigh", "SetPositionTargetYLow", "SetPositionTargetYHigh")),
            ("shown", new[] { "VisibleCameraXLow", "VisibleCameraXHigh", "VisibleCameraYLow", "VisibleCameraYHigh", "VisibleCameraTileColumn", "VisibleCameraTileRow" }.Select(field => (int)build.RamAddress($"packed camera.{field}"))));

        // The scene's state a scene activation would reset or lose: every variable of the game but the page's own, the
        // state of the Tiled spawns, the camera's, and the collected and changed cells.
        public string SceneState()
        {
            const string spawns = "__rs_spawns_State";
            Assert.Contains(Run.Variables.Keys, name => name.Contains(spawns, StringComparison.Ordinal));
            var own = Run.Variables.Values
                .Where(variable => variable.Name.Contains(spawns, StringComparison.Ordinal)
                    || (variable.Name.StartsWith("game.", StringComparison.Ordinal) && variable.Name is not ("game.choice" or "game.item")))
                .SelectMany(variable => Enumerable.Range(variable.Address, variable.Size).Select(address => $"{variable.Name}@{address:X4}={Run.ByteAt(address):X2}"));
            return $"{string.Join(' ', own)} {CameraState()} {Remembered()}";
        }

        // The cells the change list holds, by authored column and row.
        public IReadOnlyCollection<(int Column, int Row)> ChangedCells()
        {
            var entries = build.RamAddress("tile changes.Entries");
            return [.. Enumerable.Range(0, Run.ByteAt(build.RamAddress("tile changes.Count"))).Select(change => (Run.ByteAt(entries + (change * 3)), Run.ByteAt(entries + (change * 3) + 1)))];
        }

        // The cells the scene remembers: its collected and changed cells.
        public string Remembered() => Bytes(
            ("collected", Enumerable.Range(build.RamAddress("collectibles.Bits"), Portable2DNesRam.CollectiblesBlock.BitBytes)),
            ("changed", Enumerable.Range(build.RamAddress("tile changes.Count"), WorldTileChanges.StateBytes)),
            ("changed rows", Enumerable.Range(build.RamAddress("tile changes.ChangeTopLow"), 4)),
            ("changed columns", Enumerable.Range(build.RamAddress("tile change split.ChangeLeftLow"), 4)));

        public void AssertSafe()
        {
            Assert.Equal(0, Run.Resets);
            Run.AssertVideoSafe();
        }

        // The tiles of `count` cells from screen column `column` of the row of cells the picture's `line` starts: the
        // playfield's, or the split's.
        private int[] Cells(int column, int count, int line)
        {
            var (x, y) = cpu.ShownScroll(line);
            return
            [
                .. from cell in Enumerable.Range(column, count)
                   let ringColumn = ((x / 8) + cell) % 64
                   let ringRow = y / 8
                   let table = (ringRow / 30 * 2) + (ringColumn / 32)
                   select (int)cpu.PpuVram((ushort)(0x2000 + (table * 0x400) + (ringRow % 30 * 32) + (ringColumn % 32))),
            ];
        }

        // The colors, but the backdrop, of the pixels of a row of cells from screen pixel x, y, `width` pixels wide.
        private uint[] Colors(int x, int y, int width)
        {
            var backdrop = cpu.PpuVram(0x3F00);
            return
            [
                .. (from line in Enumerable.Range(y, 8) from pixel in Enumerable.Range(x, width) select cpu.BackgroundColor(pixel, line))
                    .Where(color => color != backdrop).Distinct().Order(),
            ];
        }

        private IEnumerable<int> CameraFields(params string[] fields) => fields.Select(field => (int)NesUnderTest.SymbolAddress(Run, $"camera.{field}"));

        private string Bytes(params (string Name, IEnumerable<int> Addresses)[] ranges) =>
            string.Join(' ', ranges.Select(range => $"{range.Name}:{string.Concat(range.Addresses.Select(address => Run.ByteAt(address).ToString("X2")))}"));
    }
}
