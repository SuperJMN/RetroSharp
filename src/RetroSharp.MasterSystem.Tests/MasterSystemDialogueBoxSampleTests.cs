namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestSupport;
using Xunit;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

/// <summary>
/// samples/dialogue-box on the Master System and the Game Gear (#4012): the hero walks until the zone is scrolled off
/// the cell grid on both axes, and A opens a box of two lines over the playfield's last two rows, above the
/// HUD. The VDP has one name table, so the box's cells are the zone's own under the camera. What a player sees: every
/// frame has a picture, the zone keeps showing above the box, the box sits on the zone's cell grid at the rows the
/// game names, its lines read at the cells the screen shows there, the HUD's sprites never leave, and A gives
/// the map back as it was, to the pixel.
/// </summary>
public sealed class MasterSystemDialogueBoxSampleTests
{
    private const int HudRows = 1;
    private const int BoxRows = 2;
    private const int BoxLeft = 2;

    // THE CAVE IS NORTH. and BEWARE THE SLIME! less their five spaces.
    private const int BoxGlyphs = 18 + 17 - 5;

    // The frames a box of two rows takes to show blank and to give the map back, a row a frame after the frame wait
    // that finds it asked for, and those its 30 glyphs take after that, 18 a frame.
    private const int RowsFrames = BoxRows + 3;
    private const int TextFrames = 3;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_box_shows_over_the_scrolled_zone_above_the_HUD_and_the_map_comes_back_as_it_was(bool gameGear)
    {
        var game = Game.Start(gameGear);
        game.WalkOffTheGrid();
        var (cameraX, cameraY) = game.Camera;
        Assert.True(cameraX % 8 != 0 && cameraY % 8 != 0, $"The camera is at ({cameraX}, {cameraY}): the zone is not scrolled by a part of a cell on both axes.");
        var slimeX = game.Run.Signed("game.foes.slots[0].x");
        game.Step(1);
        Assert.True(game.Run.Signed("game.foes.slots[0].x") != slimeX, "The slime does not walk, so the run does not leave an enemy mid-walk.");
        Assert.True(game.BoxCells() > BoxGlyphs + 8, "The zone leaves the box's rows nearly blank, so a blank box cannot be told from it.");
        var hud = game.HudSprites();
        Assert.Equal(7, hud.Length); // TALKS 00
        Assert.True(hud.Min(sprite => sprite.X) == 8, $"The HUD starts at x {hud.Min(sprite => sprite.X)}, not at column 1, clear of the column the Master System hides.");

        // Opening: every frame has a picture, the zone's above the box's rows, with the HUD.
        game.Held.Add("a");
        var zone = game.Pixels();
        var state = game.SceneState();
        for (var opening = 1; !game.ShowsBox; opening++)
        {
            Assert.True(opening <= RowsFrames + 2, $"The box did not show blank within {RowsFrames + 2} frames of the button.");
            if (game.Run.Byte("game.talks") == 0)
            {
                zone = game.Pixels();
                state = game.SceneState();
            }

            game.Step(1);
            Assert.Equal(zone.Take(game.BoxFirstLine * game.Width), game.Pixels().Take(game.BoxFirstLine * game.Width));
        }

        game.Held.Remove("a");
        Assert.Equal(1, game.Run.Byte("game.talks"));

        // The box sits on the zone's cell grid: from the line the screen shows the first of its rows' cells at, a part
        // of a cell above the row the game names, for its rows' lines, blank from edge to edge before its text lands;
        // the zone shows above it and under it, as it was.
        var box = game.Pixels();
        Assert.InRange(game.BoxFirstLine, (game.BoxTop * 8) - 7, (game.BoxTop * 8) - 1);
        Assert.Equal(zone.Take(game.BoxFirstLine * game.Width), box.Take(game.BoxFirstLine * game.Width));
        Assert.Equal(zone.Skip((game.BoxFirstLine + (BoxRows * 8)) * game.Width), box.Skip((game.BoxFirstLine + (BoxRows * 8)) * game.Width));
        Assert.Single(box.Skip(game.BoxFirstLine * game.Width).Take(BoxRows * 8 * game.Width).Distinct());

        // Its two lines at the cells the game names, as the screen finds them under the scroll: THE CAVE and BEWARE
        // start at column 2 of the box's rows, and the cells before them are blank.
        game.Step(TextFrames);
        var first = game.Cells(BoxLeft, game.BoxTop, 18);
        var second = game.Cells(BoxLeft, game.BoxTop + 1, 17);
        Assert.Equal(BoxGlyphs, game.BoxCells());
        Assert.Equal(15, first.Count(tile => tile != 0)); // THE CAVE IS NORTH.
        Assert.Equal(15, second.Count(tile => tile != 0)); // BEWARE THE SLIME!
        Assert.All(game.Cells(0, game.BoxTop, BoxLeft).Concat(game.Cells(0, game.BoxTop + 1, BoxLeft)), tile => Assert.Equal(0, tile));
        Assert.Equal(first[0], first[15]); // T: THE, NORTH
        Assert.Equal(first[0], second[7]); // T: THE
        Assert.Equal(first[1], first[16]); // H
        Assert.Equal(first[2], second[1]); // E: THE, BEWARE
        Assert.Equal(first[5], second[3]); // A: CAVE, BEWARE
        Assert.Equal(first[10], second[11]); // S: IS, SLIME
        Assert.Equal(0, first[3]);
        Assert.Equal(0, second[6]);
        Assert.Equal(zone.Take(game.BoxFirstLine * game.Width), game.Pixels().Take(game.BoxFirstLine * game.Width));

        // The HUD counts the talk, where it was.
        var counted = game.HudSprites();
        Assert.Equal(hud.Select(sprite => (sprite.X, sprite.Y)), counted.Select(sprite => (sprite.X, sprite.Y)));
        Assert.Equal(1, hud.Zip(counted).Count(pair => pair.First.Tile != pair.Second.Tile));

        // The game waits: nothing of the zone moves, and the box stays, frame after frame.
        var open = game.Pixels();
        var sprites = game.Sprites();
        Assert.NotEmpty(sprites);
        game.Step(20);
        Assert.Equal(state, game.SceneState());
        Assert.Equal(open, game.Pixels());
        Assert.Equal(sprites, game.Sprites());

        // Closing: every frame has a picture, and the map is back as it was, to the pixel, with the camera as it stood.
        // The game goes on from the button, so the slime walks while the box's rows go.
        var camera = game.Camera;
        game.Held.Add("a");
        for (var closing = 1; !game.Pixels().SequenceEqual(zone); closing++)
        {
            Assert.True(closing <= RowsFrames + 2, $"The map did not come back within {RowsFrames + 2} frames of the button.");
            game.Step(1);
            Assert.Equal(zone.Take(game.BoxFirstLine * game.Width), game.Pixels().Take(game.BoxFirstLine * game.Width));
        }

        game.Held.Remove("a");
        Assert.Equal(camera, game.Camera);
        Assert.Equal(counted, game.HudSprites());
        Assert.NotEqual(state, game.SceneState());

        // The box opens again with its two lines.
        game.Step(8);
        game.Press("a");
        game.Step(RowsFrames + TextFrames);
        Assert.True(game.ShowsBox, "The box did not show the second time.");
        Assert.Equal(BoxGlyphs, game.BoxCells());
        Assert.Equal(first, game.Cells(BoxLeft, game.BoxTop, 18));
        Assert.Equal(2, game.Run.Byte("game.talks"));

        game.AssertSafe();
    }

    // The zone after the box, walked a screen's width and height each way, against the same walk of a zone that never
    // showed one: the camera streams the same columns and rows into the same name table.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Walking_on_after_the_box_streams_the_zone_as_one_that_never_showed_it(bool gameGear)
    {
        var talked = Game.Start(gameGear);
        var plain = Game.Start(gameGear);
        talked.WalkToOpenGround();
        plain.WalkToOpenGround();

        talked.Press("a");
        talked.Step(RowsFrames + TextFrames);
        Assert.True(talked.ShowsBox, "The box did not show.");
        Assert.Equal(BoxGlyphs, talked.BoxCells());
        plain.Step(4 + RowsFrames + TextFrames);
        talked.Press("a");
        talked.Step(RowsFrames);
        plain.Step(4 + RowsFrames);
        Assert.Equal(plain.Pixels(), talked.Pixels());

        // The slimes of the two runs walked different frames, so the runs are compared by their backgrounds.
        var screen = gameGear ? (Width: 160, Height: 144) : (Width: 256, Height: 192);
        foreach (var (button, pixels) in new[] { ("right", screen.Width), ("down", screen.Height), ("left", screen.Width), ("up", screen.Height) })
        {
            var from = talked.Camera;
            talked.Held.Add(button);
            plain.Held.Add(button);
            for (var frame = 0; frame < pixels / 2; frame++)
            {
                talked.Step(1);
                plain.Step(1);
                Assert.True(plain.Pixels().SequenceEqual(talked.Pixels()), $"Walking {button}, frame {frame}: the zone that showed the box shows another background.");
                Assert.Equal((plain.Run.ShownScrollX, plain.Run.ShownScrollY), (talked.Run.ShownScrollX, talked.Run.ShownScrollY));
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
        private readonly MasterSystemProfile profile;

        private readonly MasterSystemScreen screen;

        private readonly MasterSystemCompileResult build;

        private int frames;

        private Game(ProgramRun run, MasterSystemUnderTest target, MasterSystemProfile profile, MasterSystemCompileResult build)
        {
            Run = run;
            this.profile = profile;
            this.build = build;
            screen = new MasterSystemScreen(run, target, profile);
        }

        public ProgramRun Run { get; }

        public ISet<string> Held => Run.Held;

        public int Width => profile.Capabilities.ScreenPixels.Width;

        public (int X, int Y) Camera => (Word(build.RamAddress("camera.XLow")), Word(build.RamAddress("camera.YLow")));

        // The box's first row of the screen, as the game names it: its rows are the playfield's last.
        public int BoxTop => screen.Rows - HudRows - BoxRows;

        // The screen line that shows the first line of the cells the screen finds at the box's first row: the camera
        // stands a part of a cell down its row, so that many lines above the row.
        public int BoxFirstLine => (BoxTop * 8) - (Camera.Y % 8);

        // The box: its rows' cells are blank or its text's, with the cells before its lines blank.
        public bool ShowsBox => BoxCells() <= BoxGlyphs && Cells(0, BoxTop, BoxLeft).Concat(Cells(0, BoxTop + 1, BoxLeft)).All(tile => tile == 0);

        public static Game Start(bool gameGear)
        {
            var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
            var compiled = MasterSystemManagedGame.CompileProject("samples/dialogue-box", profile: profile);
            Assert.All(compiled.Warnings, warning => Assert.Equal("RS2012", warning.Code)); // the two lines, 18 cells a frame
            var target = gameGear ? MasterSystemUnderTest.GameGear : MasterSystemUnderTest.MasterSystem;
            var game = new Game(target.Run(compiled), target, profile, compiled) { frames = 40 };
            game.Run.RunFrames(game.frames); // the boot, which shows the zone once it is whole
            return game;
        }

        // The hero walks left and down a few pixels past the follow's dead zone, so the camera leaves the cell grid on
        // both axes; a stone stands two cells right of him.
        public void WalkOffTheGrid()
        {
            WalkOn("left", 2);
            WalkOn("down", 3);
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

        // Each frame has a picture: the display never goes off.
        public void Step(int count)
        {
            for (var frame = 0; frame < count; frame++)
            {
                frames++;
                Run.RunFrames(frames);
                Assert.True(Run.DisplayOn, "A frame had no picture: the display is off.");
            }
        }

        // The cells of the box's rows that show a tile other than the blank one.
        public int BoxCells() => screen.Row(BoxTop).Concat(screen.Row(BoxTop + 1)).Count(tile => tile != 0);

        // The tiles of `count` cells from screen cell column, row, as the screen finds them under the scroll.
        public int[] Cells(int column, int row, int count) => screen.Cells(column, row, count);

        // The background the screen shows, the colour of each pixel.
        public IReadOnlyList<int> Pixels() => screen.Pixels();

        // The HUD's sprites, on the screen's last row of cells.
        public ShownCell[] HudSprites() => [.. Run.ShownSprites.Where(sprite => sprite.Y == HudY).OrderBy(sprite => sprite.X)];

        private int HudY => (screen.Rows - 1) * 8;

        // The sprites above the HUD's row, whatever their entries in the table.
        public string Sprites() =>
            string.Join(' ', Run.ShownSprites.Where(sprite => sprite.Y != HudY).Select(sprite => $"{sprite.X},{sprite.Y},{sprite.Tile}").Order(StringComparer.Ordinal));

        // Every variable of the game but its count of talks and the slot its foes draw first, which steps on every frame so
        // that a crowded line drops a different sprite each time (ADR 0014); the state of the Tiled spawns, and the camera's:
        // its position, target and cursors, the edges it left for the frame wait and the scroll it keeps for the scene.
        public string SceneState()
        {
            const string spawns = "__rs_spawns_State";
            Assert.Contains(Run.Variables.Keys, name => name.Contains(spawns, StringComparison.Ordinal));
            var own = Run.Variables.Values
                .Where(variable => variable.Name.Contains(spawns, StringComparison.Ordinal)
                    || (variable.Name.StartsWith("game.", StringComparison.Ordinal) && variable.Name is not "game.talks" and not "game.foes.start"))
                .SelectMany(variable => Enumerable.Range(variable.Address, variable.Size).Select(address => $"{variable.Name}@{address:X4}={Run.ByteAt(address):X2}"));
            return $"{string.Join(' ', own)} {Bytes(Block("camera"), Block("camera_edges"), Layout.VBlankScrollState)}";
        }

        public void AssertSafe()
        {
            Assert.Equal(0, Run.Resets);
            Run.AssertVideoSafe();
        }

        private int Word(ushort low) => Run.ByteAt(low) | (Run.ByteAt(low + 1) << 8);

        private RuntimeRamRange Block(string name)
        {
            var block = build.RamBlock(name);
            return new RuntimeRamRange(block.Name, block.Address, block.Bytes);
        }

        private string Bytes(params RuntimeRamRange[] ranges) =>
            string.Join(' ', ranges.Select(range => $"{range.Name}:{string.Concat(Enumerable.Range(range.Start, range.Length).Select(address => Run.ByteAt(address).ToString("X2")))}"));
    }
}
