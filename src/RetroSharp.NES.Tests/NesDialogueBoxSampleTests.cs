namespace RetroSharp.NES.Tests;

using RetroSharp.NES;
using RetroSharp.NES.Testing;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// samples/dialogue-box on the NES (#4013): the hero walks until the zone is scrolled off the cell grid on both axes,
/// and A opens a box of two lines over the playfield's last two rows, above the HUD's split. The zone fills the name
/// tables' ring, so the box's cells are the zone's own under the camera, written blank a column a vertical blank, and
/// the zone's again as it closes. What a player sees: every frame has a picture, the zone keeps showing above the box,
/// the box is blank in one colour from edge to edge, on the zone's grid of 16-pixel colour blocks, its lines read at
/// the cells the screen shows there, the HUD row never leaves, and A gives the map back as it was, to the pixel.
/// </summary>
public sealed class NesDialogueBoxSampleTests
{
    // The playfield: the screen's rows above the HUD's row and the row the bottom overscan crops.
    private const int Rows = 28;
    private const int BoxRows = 2;
    private const int BoxTop = Rows - BoxRows;
    private const int BoxLeft = 2;

    // THE CAVE IS NORTH. and BEWARE THE SLIME! less their five spaces.
    private const int BoxGlyphs = 18 + 17 - 5;

    // The frames a box takes to show blank and to give the map back, a column of the screen's 33 a vertical blank from
    // the frame wait that finds it asked for, and those its 30 glyphs take after that, 8 a frame.
    private const int ColumnsFrames = 33 + 3;
    private const int TextFrames = 6;

    // The hero walks down 7 steps, where the box's first row is the upper of its pair of colour rows, or 11, a cell
    // further, where it is the lower, and the row above it goes blank too.
    [Theory]
    [InlineData(7)]
    [InlineData(11)]
    public void The_box_shows_over_the_scrolled_zone_above_the_HUD_and_the_map_comes_back_as_it_was(int down)
    {
        var game = Game.Start();
        game.WalkOffTheGrid(down);
        var (cameraX, cameraY) = game.Camera;
        Assert.True(cameraX % 8 != 0 && cameraY % 8 != 0, $"The camera is at ({cameraX}, {cameraY}): the zone is not scrolled by a part of a cell on both axes.");
        Assert.True(game.BlankFirstLine < game.BoxFirstLine == (down == 11), $"The camera is at ({cameraX}, {cameraY}): the box's first row is not where the run needs it in its pair of colour rows.");
        var slimeX = game.Run.Signed("game.foes.slots[0].x");
        game.Step(1);
        Assert.True(game.Run.Signed("game.foes.slots[0].x") != slimeX, "The slime does not walk, so the run does not leave an enemy mid-walk.");
        Assert.True(game.BoxCells() > BoxGlyphs + 8, "The zone leaves the box's rows nearly blank, so a blank box cannot be told from it.");
        var hud = game.HudCells();
        Assert.Equal(7, hud.Count(tile => tile != 0)); // TALKS 00

        // Opening: every frame has a picture, the zone's above the box's rows, with the HUD.
        game.Held.Add("a");
        var zone = game.Background();
        var state = game.SceneState();
        for (var opening = 1; game.BoxCells() != 0; opening++)
        {
            Assert.True(opening <= ColumnsFrames + 2, $"The box did not show blank within {ColumnsFrames + 2} frames of the button.");
            if (game.Run.Byte("game.talks") == 0)
            {
                zone = game.Background();
                state = game.SceneState();
            }

            game.Step(1);
            Assert.True(game.Run.DisplayOn, "A frame had no picture.");
            Assert.Equal(Game.Above(zone, game.BlankFirstLine), Game.Above(game.Background(), game.BlankFirstLine));
        }

        game.Held.Remove("a");
        Assert.Equal(1, game.Run.Byte("game.talks"));

        // The box sits on the zone's grid: from the line the screen shows the first of its rows' cells at, a part of a
        // cell above the row the game names, or a row more where that row is the lower of a 16-pixel colour block,
        // blank in one colour to the playfield's last line; the zone shows above it, as it was.
        var box = game.Background();
        Assert.InRange(game.BoxFirstLine, (BoxTop * 8) - 7, (BoxTop * 8) - 1);
        Assert.Equal(Game.Above(zone, game.BlankFirstLine), Game.Above(box, game.BlankFirstLine));
        Assert.Single(Game.From(box, game.BlankFirstLine).Distinct());

        // Its two lines at the cells the game names, as the screen finds them under the scroll: THE CAVE and BEWARE
        // start at column 2 of the box's rows, the cells before them are blank, and they take the HUD's colours.
        game.Step(TextFrames);
        var first = game.Cells(BoxLeft, BoxTop, 18);
        var second = game.Cells(BoxLeft, BoxTop + 1, 17);
        Assert.Equal(BoxGlyphs, game.BoxCells());
        Assert.Equal(15, first.Count(tile => tile != 0)); // THE CAVE IS NORTH.
        Assert.Equal(15, second.Count(tile => tile != 0)); // BEWARE THE SLIME!
        Assert.All(game.Cells(0, BoxTop, BoxLeft).Concat(game.Cells(0, BoxTop + 1, BoxLeft)), tile => Assert.Equal(0, tile));
        Assert.Equal(first[0], first[15]); // T: THE, NORTH
        Assert.Equal(first[0], second[7]); // T: THE
        Assert.Equal(first[1], first[16]); // H
        Assert.Equal(first[2], second[1]); // E: THE, BEWARE
        Assert.Equal(first[5], second[3]); // A: CAVE, BEWARE
        Assert.Equal(first[10], second[11]); // S: IS, SLIME
        Assert.Equal(0, first[3]);
        Assert.Equal(0, second[6]);
        Assert.Equal(game.HudColors(), game.BoxColors());
        Assert.Equal(Game.Above(zone, game.BlankFirstLine), Game.Above(game.Background(), game.BlankFirstLine));

        // The HUD counts the talk, where it was.
        var counted = game.HudCells();
        Assert.Equal(1, hud.Zip(counted).Count(pair => pair.First != pair.Second));

        // The game waits: nothing of the zone moves, and the box stays, frame after frame.
        var open = game.Background();
        var sprites = game.Sprites();
        Assert.NotEmpty(sprites);
        game.Step(20);
        Assert.Equal(state, game.SceneState());
        Assert.Equal(open, game.Background());
        Assert.Equal(sprites, game.Sprites());

        // Closing: every frame has a picture, and the map is back as it was, to the pixel, with the camera as it stood.
        var camera = game.Camera;
        game.Held.Add("a");
        for (var closing = 1; game.Background() != zone; closing++)
        {
            Assert.True(closing <= ColumnsFrames + 2, $"The map did not come back within {ColumnsFrames + 2} frames of the button.");
            game.Step(1);
            Assert.True(game.Run.DisplayOn, "A frame had no picture.");
            Assert.Equal(Game.Above(zone, game.BlankFirstLine), Game.Above(game.Background(), game.BlankFirstLine));
            Assert.Equal(counted, game.HudCells());
        }

        game.Held.Remove("a");
        Assert.Equal(camera, game.Camera);
        Assert.Equal(counted, game.HudCells());

        // The box opens again with its two lines.
        game.Step(8);
        game.Press("a");
        game.Step(ColumnsFrames + TextFrames);
        Assert.True(game.ShowsBox, "The box did not show the second time.");
        Assert.Equal(BoxGlyphs, game.BoxCells());
        Assert.Equal(first, game.Cells(BoxLeft, BoxTop, 18));
        Assert.Equal(2, game.Run.Byte("game.talks"));

        game.AssertSafe();
    }

    // The zone after the box, walked a screen's width and height each way, against the same walk of a zone that never
    // showed one: the screen shows the same cells with the same colours on every frame.
    [Fact]
    public void Walking_on_after_the_box_streams_the_zone_as_one_that_never_showed_it()
    {
        var talked = Game.Start();
        var plain = Game.Start();
        talked.WalkToOpenGround();
        plain.WalkToOpenGround();

        talked.Press("a");
        talked.Step(ColumnsFrames + TextFrames);
        Assert.True(talked.ShowsBox, "The box did not show.");
        Assert.Equal(BoxGlyphs, talked.BoxCells());
        plain.Step(4 + ColumnsFrames + TextFrames);
        talked.Press("a");
        talked.Step(ColumnsFrames);
        plain.Step(4 + ColumnsFrames);
        Assert.Equal(plain.Background(), talked.Background());

        foreach (var (button, pixels) in new[] { ("right", 256), ("down", 224), ("left", 256), ("up", 224) })
        {
            var from = talked.Camera;
            talked.Held.Add(button);
            plain.Held.Add(button);
            for (var frame = 0; frame < pixels / 2; frame++)
            {
                talked.Step(1);
                plain.Step(1);
                Assert.True(plain.Background() == talked.Background(), $"Walking {button}, frame {frame}: the zone that showed the box shows another background.");
                Assert.Equal(plain.Scroll, talked.Scroll);
            }

            talked.Held.Remove(button);
            plain.Held.Remove(button);
            var to = talked.Camera;
            Assert.True(Math.Abs(to.X - from.X) + Math.Abs(to.Y - from.Y) >= 64, $"Walking {button} moved the camera from {from} to {to}: the walk does not stream eight columns or rows.");
        }

        talked.AssertSafe();
    }

    private sealed class Game
    {
        private const int Columns = 32;
        private const int Width = 256;

        private readonly NesTestCpu cpu;

        private int frames;

        private Game(ProgramRun run)
        {
            Run = run;
            cpu = NesUnderTest.Cpu(run);
        }

        public ProgramRun Run { get; }

        public ISet<string> Held => Run.Held;

        public (int X, int Y) Camera =>
            NesUnderTest.Camera(Run);

        // Where the picture's first line starts in the four name tables, stacked two by two.
        public (int X, int Y) Scroll => cpu.ShownScroll(0);

        // The screen line that shows the first line of the cells the screen finds at the box's first row: the camera
        // stands a part of a cell down its row, so that many lines above the row.
        public int BoxFirstLine => (BoxTop * 8) - (Scroll.Y % 8);

        // The first line of the box's blank cells: a row above the box's first where that row is the lower of a block
        // of 16 pixels the attribute bytes colour as one.
        public int BlankFirstLine => BoxFirstLine - (8 * (((Scroll.Y / 8) + BoxTop) % 2));

        // The box: its rows' cells are blank or its text's, with the cells before its lines blank.
        public bool ShowsBox => BoxCells() <= BoxGlyphs && Cells(0, BoxTop, BoxLeft).Concat(Cells(0, BoxTop + 1, BoxLeft)).All(tile => tile == 0);

        public static Game Start()
        {
            var build = NesSampleProjectBuilds.Build("samples/dialogue-box/dialogue-box.retrosharp.json");
            // Only the two lines and the HUD line that the NES shows over several frames, 8 cells a frame (RS2012):
            // the box's lines are printed on a cover, so no RS2006 lost-prints warning is reported (#4059).
            Assert.All(build.Report.PerformanceWarnings, warning => Assert.Equal("RS2012", warning.Code));
            var game = new Game(NesUnderTest.Instance.Run(NesUnderTest.Of(build)));
            game.Step(40); // the boot, which shows the zone once it is whole
            return game;
        }

        // The hero walks left and down a few pixels past the follow's dead zone, so the camera leaves the cell grid on
        // both axes; a stone stands two cells right of him.
        public void WalkOffTheGrid(int down = 3)
        {
            WalkOn("left", 3);
            WalkOn("down", down);
            Step(4);
        }

        // The hero walks with the button held until the camera moves, past the edge of the follow's dead zone, and on
        // for count steps in all (#4163).
        private void WalkOn(string button, int count)
        {
            Held.Add(button);
            var camera = Camera;
            for (var i = 0; i < 60 && Camera == camera; i++)
            {
                Step(1);
            }

            Step(count - 1);
            Held.Remove(button);
        }

        // The hero walks to where a screen's width and height lie free each way.
        public void WalkToOpenGround()
        {
            Walk("right", 8);
            Walk("up", 15);
            Walk("right", 19);
            Step(4);
        }

        private void Walk(string button, int count)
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

        // The non-blank cells of the box's two rows across the 33 columns the screen shows parts of when the camera is off the grid.
        public int BoxCells() => Cells(0, BoxTop, Columns + 1).Concat(Cells(0, BoxTop + 1, Columns + 1)).Count(tile => tile != 0);

        // The HUD's row of cells, which the split shows from its own name-table rows.
        public int[] HudCells() => Cells(0, Rows, Columns);

        // The colours, but the backdrop, of the pixels the box's lines and the HUD's draw: each has the font's.
        public uint[] BoxColors() => Colors(BoxLeft * 8, BoxFirstLine, 18 * 8);

        public uint[] HudColors() => Colors(0, Rows * 8, Columns * 8);

        // The playfield's background, a colour a pixel.
        public string Background() =>
            string.Concat(from y in Enumerable.Range(0, Rows * 8) from x in Enumerable.Range(0, Width) select (char)('0' + cpu.BackgroundColor(x, y)));

        // The lines of a background above `line`, and from it on.
        public static string Above(string background, int line) => background[..(line * Width)];

        public static string From(string background, int line) => background[(line * Width)..];

        // The sprites on the screen, whatever their entries in the table.
        public string Sprites() =>
            string.Join(' ', Run.ShownSprites.Select(sprite => $"{sprite.X},{sprite.Y},{sprite.Tile}").Order(StringComparer.Ordinal));

        // Every variable of the game but its count of talks and the slot its foes draw first, which steps on every frame so
        // that a crowded line drops a different sprite each time (ADR 0014); the state of the Tiled spawns, and the camera's.
        public string SceneState()
        {
            const string spawns = "__rs_spawns_State";
            Assert.Contains(Run.Variables.Keys, name => name.Contains(spawns, StringComparison.Ordinal));
            var own = Run.Variables.Values
                .Where(variable => variable.Name.Contains(spawns, StringComparison.Ordinal)
                    || (variable.Name.StartsWith("game.", StringComparison.Ordinal) && variable.Name is not "game.talks" and not "game.foes.start"))
                .SelectMany(variable => Enumerable.Range(variable.Address, variable.Size).Select(address => $"{variable.Name}@{address:X4}={Run.ByteAt(address):X2}"));
            string[] camera = ["X", "XHigh", "TileColumn", "TileColumnHigh", "Y", "YHigh", "TileRow"];
            return $"{string.Join(' ', own)} camera:{string.Concat(camera.Select(field => NesUnderTest.CameraByte(Run, field).ToString("X2")))}";
        }

        public void AssertSafe()
        {
            Assert.Equal(0, Run.Resets);
            Run.AssertVideoSafe();
        }

        // The tiles of `count` cells from screen cell column, row, as the screen finds them under the scroll its
        // first line shows: the playfield's, or the split's.
        public int[] Cells(int column, int row, int count)
        {
            var (x, y) = cpu.ShownScroll(row * 8);
            return
            [
                .. from cell in Enumerable.Range(column, count)
                   let ringColumn = ((x / 8) + cell) % 64
                   let ringRow = y / 8
                   let table = (ringRow / 30 * 2) + (ringColumn / 32)
                   select (int)cpu.PpuVram((ushort)(0x2000 + (table * 0x400) + (ringRow % 30 * 32) + (ringColumn % 32))),
            ];
        }

        // The colours, but the backdrop, of the pixels of a row of cells from screen pixel x, y, `width` pixels wide.
        private uint[] Colors(int x, int y, int width)
        {
            var backdrop = cpu.PpuVram(0x3F00);
            return
            [
                .. (from line in Enumerable.Range(y, 8) from pixel in Enumerable.Range(x, width) select cpu.BackgroundColor(pixel, line))
                    .Where(color => color != backdrop).Distinct().Order(),
            ];
        }
    }
}
