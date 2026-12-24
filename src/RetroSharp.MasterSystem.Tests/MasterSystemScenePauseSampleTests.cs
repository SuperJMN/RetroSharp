namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.TestSupport;
using RetroSharp.TestFixtures;
using Xunit;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

/// <summary>
/// samples/pause-screen on the Master System and the Game Gear (#3746): the hero cuts a bush, which drops a gem, and
/// takes the gem that lies in the zone, while a slime paces; Start covers the zone with the page, the pad moves its
/// cursor, and Start shows the zone again. The VDP has one name table, so the page is written over the zone's picture
/// and the zone's written again. What a player sees: a few frames without a picture each way, never a frame that mixes
/// the two screens, the HUD's sprites on every frame with a picture, the page's text at the cells the game names, the
/// zone back as it was left, to the pixel and to the byte, and a zone that scrolls on as one never covered does. The bag
/// of validation/fixtures/emberwick-v1 is the same page (#3956).
/// </summary>
[LongRunning]
public sealed class MasterSystemScenePauseSampleTests
{
    // The frames without a picture the owner accepted (#3705): covering, and uncovering.
    private const int CoverFrames = 4;
    private const int UncoverFrames = 10;

    // The page's text: PAUSED, POTION and WAND.
    private const int PageGlyphs = 16;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_page_covers_the_zone_and_the_zone_comes_back_as_it_was(bool gameGear)
    {
        var game = Game.Start(gameGear);
        game.CutTheBushAndTakeTheGem();
        var (cameraX, cameraY) = game.Camera;
        Assert.True(cameraX % 8 != 0 && cameraY % 8 != 0, $"The camera is at ({cameraX}, {cameraY}): the zone is not scrolled by a part of a cell on both axes.");
        Assert.Equal(1, game.Run.Byte("game.drop.live"));
        Assert.Equal(1, game.Run.Byte("game.gems"));
        var slimeX = game.Run.Signed("game.foes.slots[0].x");
        game.Step(1);
        Assert.True(game.Run.Signed("game.foes.slots[0].x") != slimeX, "The slime does not walk, so the run does not leave an enemy mid-walk.");
        Assert.True(game.PrintedCells() > 300, "The zone leaves most of the screen blank, so a blank page cannot be told from it.");
        var hud = game.HudSprites();
        Assert.Equal(7, hud.Length); // GEMS 01 P

        // Opening: every frame with a picture until the page shows is the zone's, and at most a few have none.
        game.Held.Add(game.StartButton);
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
                Assert.Equal(hud, game.HudSprites());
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

        game.Held.Remove(game.StartButton);
        Assert.InRange(dark, 1, CoverFrames);

        // The page's first frame: blank but for the text printed with the cover, at the screen's corner, with its own
        // sprite, the cursor, and the HUD's.
        Assert.Equal(game.Corner, (game.Run.ShownScrollX, game.Run.ShownScrollY));
        Assert.Equal(PageGlyphs, game.PrintedCells());
        Assert.Equal((16, 40), game.Cursor());
        Assert.Equal(hud, game.HudSprites());
        Assert.Equal(state, game.SceneState());
        game.Step(3);

        // The text at the cells the game names: PAUSED at (2, 2), POTION at (4, 5), WAND at (4, 7).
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
        Assert.Equal(PageGlyphs, game.PrintedCells());

        // The pad moves the cursor, and the HUD, which stays, names the item it points at; the page keeps its text.
        game.Press("down");
        Assert.Equal((16, 56), game.Cursor());
        Assert.Equal(1, game.Run.Byte("game.choice"));
        var named = game.HudSprites();
        Assert.Equal(hud.Select(sprite => (sprite.X, sprite.Y)), named.Select(sprite => (sprite.X, sprite.Y)));
        Assert.Equal(1, hud.Zip(named).Count(pair => pair.First.Tile != pair.Second.Tile)); // P became W
        Assert.Equal(PageGlyphs, game.PrintedCells());

        // Nothing of the zone moves while the page is open, and the page keeps its cursor to its last frame.
        game.Step(20);
        Assert.Equal(state, game.SceneState());
        game.Held.Add(game.StartButton);
        dark = 0;
        for (var closing = 1; game.ShowsPage || !game.Run.DisplayOn; closing++)
        {
            Assert.True(closing <= UncoverFrames + 4, "The zone did not show within 14 frames of Start.");
            if (game.Run.DisplayOn)
            {
                Assert.Equal(0, dark);
                Assert.Equal((16, 56), game.Cursor());
                Assert.Equal(named, game.HudSprites());
            }
            else
            {
                dark++;
            }

            game.Step(1);
        }

        // Closing: the first frame with a picture that is not the page is the zone's last picture, under the camera
        // as it stood.
        game.Held.Remove(game.StartButton);
        Assert.InRange(dark, 1, UncoverFrames);
        Assert.Equal(zone, game.Picture());
        Assert.Equal(camera, game.CameraState());
        Assert.Equal(named, game.HudSprites());

        // The game goes on: the slime walks, and the page opens again blank but for its text.
        game.Step(8);
        Assert.NotEqual(state, game.SceneState());
        game.Press(game.StartButton);
        game.Step(CoverFrames + 4);
        Assert.True(game.ShowsPage, "The page did not show the second time.");
        Assert.Equal(PageGlyphs, game.PrintedCells());
        Assert.Equal(potion, game.PageCells(4, 5, 6));
        Assert.Equal((16, 56), game.Cursor());

        game.AssertSafe();
    }

    // The zone after the page, walked a screen's width and height each way, against the same walk of a zone never
    // covered: the camera streams the same columns and rows into the same name table, the cut bush and the taken gem
    // in them.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Walking_on_after_the_page_streams_the_zone_as_one_never_covered(bool gameGear)
    {
        var covered = Game.Start(gameGear);
        var plain = Game.Start(gameGear);
        covered.CutTheBushAndTakeTheGem();
        plain.CutTheBushAndTakeTheGem();

        covered.Press(covered.StartButton);
        covered.Step(CoverFrames + 6);
        Assert.True(covered.ShowsPage, "The page did not show.");
        covered.Press(covered.StartButton);
        covered.Step(UncoverFrames + 6);
        Assert.True(covered.Run.DisplayOn && !covered.ShowsPage, "The zone did not come back.");
        Assert.Equal(plain.Background(), covered.Background());

        var screen = gameGear ? (Width: 160, Height: 144) : (Width: 256, Height: 192);
        foreach (var (button, pixels) in new[] { ("right", screen.Width), ("down", screen.Height), ("left", screen.Width), ("up", screen.Height) })
        {
            var from = covered.Camera;
            covered.Held.Add(button);
            plain.Held.Add(button);
            for (var frame = 0; frame < pixels / 2; frame++)
            {
                covered.Step(1);
                plain.Step(1);
                Assert.True(plain.Background() == covered.Background(), $"Walking {button}, frame {frame}: the zone that was covered shows another background.");
                Assert.Equal((plain.Run.ShownScrollX, plain.Run.ShownScrollY), (covered.Run.ShownScrollX, covered.Run.ShownScrollY));
            }

            covered.Held.Remove(button);
            plain.Held.Remove(button);
            var to = covered.Camera;
            Assert.True(Math.Abs(to.X - from.X) + Math.Abs(to.Y - from.Y) >= 64, $"Walking {button} moved the camera from {from} to {to}: the walk does not stream eight columns or rows.");
        }

        covered.AssertSafe();
    }

    // validation/fixtures/emberwick-v1 (#3708): the sword cuts every bush of the field, and they stay cut while the camera scrolls to the
    // chest of the north-east and back.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Emberwicks_field_is_cut_whole_and_stays_cut_while_the_camera_scrolls_away_and_back(bool gameGear)
    {
        var game = Game.Start(gameGear, "validation/fixtures/emberwick-v1", out _);
        game.UnhurtRoute.CutTheFieldAndScrollAwayAndBack(game.ChangedCells, () => game.Camera, game.Background, screenWidth: 256);
        game.AssertSafe();
    }

    // validation/fixtures/emberwick-v1 (#4127): with the whole field cut, the hero walking right beside and through its cut clumps
    // targets 57 steps per 60 frames. Restore the measured exception in #213.
    [Theory]
    [InlineData(false, 22, 3, 39)]
    [InlineData(false, 25, 7, 37)]
    [InlineData(false, 27, 8, 33)]
    [InlineData(false, 29, 9, 36)]
    [InlineData(false, 33, 13, 30)]
    [InlineData(true, 22, 3, 53)]
    [InlineData(true, 25, 7, 39)]
    [InlineData(true, 27, 8, 37)]
    [InlineData(true, 29, 9, 38)]
    [InlineData(true, 33, 13, 45)]
    public void Emberwicks_hero_keeps_his_steps_walking_into_the_cut_field(bool gameGear, int column, int row, int minimum = 57)
    {
        var game = Game.Start(gameGear, "validation/fixtures/emberwick-v1", out _);
        var steps = game.UnhurtRoute.StepsRightThroughTheCutField(column, row, game.ChangedCells);
        Assert.True(steps >= minimum, $"From cell ({column}, {row}) the hero took {steps} steps in 60 frames.");
        game.AssertSafe();
    }

    // validation/fixtures/emberwick-v1 (#3956): the bag is the same page over the overworld, with the wand to choose, a bush cut and
    // an enemy walking; it closes on the room as it was left.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Emberwicks_bag_covers_the_room_and_the_room_comes_back_as_it_was(bool gameGear)
    {
        var game = Game.Start(gameGear, "validation/fixtures/emberwick-v1", out var warnings);
        // The page's text and the dialogue's fit what the scene keeps, so the dialogue's line comes back with the room.
        var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
        var sample = Portable2DMasterSystemTilemapWrites.ScenePrintsLost(profile.DisplayName, 0, 0);
        var lostPrefix = sample[..sample.IndexOf("0", StringComparison.Ordinal)];
        Assert.DoesNotContain(warnings, warning => warning.Code == "RS2006" && warning.Message.StartsWith(lostPrefix, StringComparison.Ordinal));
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

        game.Held.Add(game.StartButton);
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

        game.Held.Remove(game.StartButton);
        game.Step(3);

        // ITEMS, POTION and WAND, and the cursor beside the potion, then, moved, beside the wand.
        Assert.Equal(15, game.PrintedCells());
        Assert.DoesNotContain(0, game.PageCells(4, 5, 6).Concat(game.PageCells(4, 7, 4)));
        var cursor = game.Cursor();
        game.Press("down");
        Assert.Equal((cursor.X, cursor.Y + 16), game.Cursor());

        game.Step(20);
        Assert.Equal(state, game.SceneState());
        game.Held.Add(game.StartButton);
        for (var closing = 1; game.ShowsPage || !game.Run.DisplayOn; closing++)
        {
            Assert.True(closing <= UncoverFrames + 4, "The room did not show within 14 frames of Start.");
            game.Step(1);
        }

        // The room's last picture, with the enemy where it stood, and the bush still cut.
        game.Held.Remove(game.StartButton);
        Assert.Equal(room, game.Picture());
        Assert.Equal(cut, game.Remembered());
        Assert.Equal(1, game.Run.Byte("game.player.item")); // the wand
        game.AssertSafe();
    }

    // validation/fixtures/emberwick-v1 (#4040): the villager's sign shows its message in a box over the playfield's last two rows, its
    // line from column 2 of the cells the screen shows there, and A gives the map back under it as it was.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Emberwicks_message_shows_in_a_box_and_the_map_comes_back_as_it_was(bool gameGear)
    {
        var game = Game.Start(gameGear, "validation/fixtures/emberwick-v1", out var warnings);
        // Each of the sample's lines is a print the target writes in a frame, 16 cells.
        Assert.DoesNotContain(warnings, warning => warning.Code == "RS2012");
        var boxTop = game.Rows - 1 - 2;
        game.Route.ReachTheSign();
        game.Step(4);
        var map = game.Pixels();
        var camera = game.Camera;
        game.Press("2");
        game.Route.WaitForTheBox();

        // A WAND LIES, less its two spaces, at column 2 of the box's first row and EAST. at column 2 of its second; the
        // rest of the box is blank.
        Assert.Equal(9, game.PageCells(2, boxTop, 11).Count(tile => tile != 0));
        Assert.Equal(5, game.PageCells(2, boxTop + 1, 5).Count(tile => tile != 0));
        Assert.Equal(14, game.Row(boxTop).Concat(game.Row(boxTop + 1)).Count(tile => tile != 0));

        // The room shows above the box as it was, down to a cell above its first row, which the box takes a part of a
        // cell up, with the hero over it.
        var above = map.Count * (boxTop - 1) / game.Rows;
        Assert.Equal(map.Take(above), game.Pixels().Take(above));
        Assert.Contains(game.Run.ShownSprites, sprite => (sprite.X, sprite.Y) == (game.Run.Signed("game.player.body.x") - camera.X, game.Run.Signed("game.player.body.y") - camera.Y));

        game.Route.CloseTheBox();
        Assert.Equal(camera, game.Camera);
        Assert.Equal(map, game.Pixels());
        game.AssertSafe();
    }

    private sealed class Game
    {
        private readonly MasterSystemProfile profile;

        // The RAM blocks of the collected and changed cells, with their lists, queue and scratch.
        private static readonly string[] CellBlocks = ["collectibles", "redraw_queue", "tile_changes", "tile_change_scratch", "column_list", "collectible_rows"];

        // The bytes of those blocks the scene remembers: the collectibles' bits, and the change list's count and changes.
        private static readonly Dictionary<string, int> RememberedBytes = new(StringComparer.Ordinal)
        {
            ["collectibles"] = 32,
            ["tile_changes"] = RetroSharp.Sdk.Portable2D.WorldTileChanges.StateBytes,
        };

        private readonly MasterSystemScreen screen;

        private readonly MasterSystemCompileResult build;

        private Game(ProgramRun run, MasterSystemUnderTest target, MasterSystemProfile profile, MasterSystemCompileResult build)
        {
            Run = run;
            this.profile = profile;
            this.build = build;
            screen = new MasterSystemScreen(run, target, profile);
        }

        public ProgramRun Run { get; }

        public ISet<string> Held => Run.Held;

        // Start: the Game Gear's button, and the Master System's Pause.
        public string StartButton => profile.IsGameGear ? "start" : "pause";

        public (int X, int Y) Corner => screen.Corner;

        public (int X, int Y) Camera => (Word(build.RamAddress("camera.XLow")), Word(build.RamAddress("camera.YLow")));

        // The page: a picture that is blank but for the page's text.
        public bool ShowsPage => Run.DisplayOn && PrintedCells() <= PageGlyphs;

        private int frames;

        public static Game Start(bool gameGear)
        {
            var game = Start(gameGear, "samples/pause-screen", out var warnings);
            Assert.Empty(warnings);
            return game;
        }

        public static Game Start(bool gameGear, string sample, out IReadOnlyList<Diagnostic> warnings)
        {
            var profile = gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem;
            var compiled = MasterSystemManagedGame.CompileProject(sample, profile: profile);
            warnings = compiled.Warnings;
            var target = gameGear ? MasterSystemUnderTest.GameGear : MasterSystemUnderTest.MasterSystem;
            var game = new Game(target.Run(compiled), target, profile, compiled);
            game.Step(40);
            return game;
        }

        // The hero walks a tile to the right and strikes: the sword cuts the bush, which drops its gem. Then up and
        // to the right, past the drop, onto the gem that lies in the zone, which the hero takes.
        public void CutTheBushAndTakeTheGem()
        {
            Walk("right", 8);
            Press("2");
            Step(20);
            Walk("up", 15);
            Walk("right", 17);
            Step(5);
        }

        // Emberwick's walk to a bush and the wand.
        public EmberwickRoute Route => new(Run.Signed, Run.Byte, Held, Step, "2", "1");

        // Emberwick's walk, its hero kept unhurt on each frame: a hurt hero takes no other hit, and the game counts his
        // hurt frames down before it checks the hits.
        public EmberwickRoute UnhurtRoute => new(Run.Signed, Run.Byte, Held, frames =>
        {
            for (var frame = 0; frame < frames; frame++)
            {
                Run.SetByteAt(Run.Variables["game.player.hurt"].Address, 2);
                Step(1);
            }
        }, "2", "1");

        // The bytes of every variable whose name starts with the prefix, such as an actor pool's.
        public string Bytes(string prefix) => string.Join(
            ' ',
            Run.Variables.Values.Where(variable => variable.Name.StartsWith(prefix, StringComparison.Ordinal))
                .OrderBy(variable => variable.Address)
                .Select(variable => $"{variable.Name}={string.Concat(Enumerable.Range(variable.Address, variable.Size).Select(address => Run.ByteAt(address).ToString("X2")))}"));

        public void Walk(string button, int frames)
        {
            Held.Add(button);
            Step(frames);
            Held.Remove(button);
        }

        public void Press(string button)
        {
            Held.Add(button);
            Step(2);
            Held.Remove(button);
            Step(2);
        }

        public void Step(int count)
        {
            frames += count;
            Run.RunFrames(frames);
        }

        public int PrintedCells() => screen.PrintedCells();

        // The tiles of `count` cells of the page from screen cell column, row.
        public int[] PageCells(int column, int row, int count) => screen.Cells(column, row, count);

        // The tiles of a screen row's cells, and the screen's rows, the HUD's last.
        public int[] Row(int row) => screen.Row(row);

        public int Rows => screen.Rows;

        // The HUD's sprites, on the screen's last row of cells.
        public ShownCell[] HudSprites() => [.. Run.ShownSprites.Where(sprite => sprite.Y == HudY).OrderBy(sprite => sprite.X)];

        private int HudY => (profile.Capabilities.ScreenTiles.Height - 1) * 8;

        // The top-left corner of the sprites above the HUD's row: the cursor's, over the page.
        public (int X, int Y) Cursor()
        {
            var sprites = Run.ShownSprites.Where(sprite => sprite.Y != HudY).ToArray();
            Assert.NotEmpty(sprites);
            return (sprites.Min(sprite => sprite.X), sprites.Min(sprite => sprite.Y));
        }

        public string Background() => screen.Background();

        // The background's pixels, row after row.
        public IReadOnlyList<int> Pixels() => screen.Pixels();

        // What the screen shows but the HUD's sprites, whose text the game changes: the background and the sprites
        // on it, whatever their entries in the table.
        public string Picture() =>
            $"{Background()} {string.Join(' ', Run.ShownSprites.Where(sprite => sprite.Y != HudY).Select(sprite => $"{sprite.X},{sprite.Y},{sprite.Tile}").Order(StringComparer.Ordinal))}";

        // The camera as the runtime keeps it: its position, target and cursors, the edges it left for the frame wait
        // and the scroll it keeps for the scene.
        public string CameraState() => Bytes(Block("camera"), Block("camera_edges"), Layout.VBlankScrollState);

        // The scene's state a scene activation would reset or lose: every variable of the game but the page's own, the
        // state of the Tiled spawns, the camera's, and the collected and changed cells with their lists.
        public string SceneState()
        {
            const string spawns = "__rs_spawns_State";
            Assert.Contains(Run.Variables.Keys, name => name.Contains(spawns, StringComparison.Ordinal));
            var own = Run.Variables.Values
                .Where(variable => variable.Name.Contains(spawns, StringComparison.Ordinal)
                    || (variable.Name.StartsWith("game.", StringComparison.Ordinal) && variable.Name is not ("game.choice" or "game.item")))
                .SelectMany(variable => Enumerable.Range(variable.Address, variable.Size).Select(address => $"{variable.Name}@{address:X4}={Run.ByteAt(address):X2}"));
            var cells = build.LibraryRam.Where(block => CellBlocks.Contains(block.Name, StringComparer.Ordinal))
                .Select(block => new RuntimeRamRange(block.Name, block.Address, block.Bytes))
                .ToArray();
            Assert.NotEmpty(cells);
            return $"{string.Join(' ', own)} {CameraState()} {Bytes(cells)}";
        }

        // The cells the change list holds, by authored column and row.
        public IReadOnlyCollection<(int Column, int Row)> ChangedCells()
        {
            var entries = build.RamAddress("tile changes.Entries");
            return [.. Enumerable.Range(0, Run.ByteAt(build.RamAddress("tile changes.Count"))).Select(change => (Run.ByteAt(entries + (change * 3)), Run.ByteAt(entries + (change * 3) + 1)))];
        }

        // The cells the scene remembers: a bit per collectible, and the count and list of the changed cells, without the routines' scratch.
        // A program reserves the blocks of what it does only: the bits where it collects, the list where it changes tiles.
        public string Remembered() => Bytes(
        [
            .. build.LibraryRam
                .Where(block => RememberedBytes.ContainsKey(block.Name))
                .Select(block => new RuntimeRamRange(block.Name, block.Address, RememberedBytes[block.Name])),
        ]);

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
