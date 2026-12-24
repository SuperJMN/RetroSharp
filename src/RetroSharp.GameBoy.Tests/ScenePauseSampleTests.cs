namespace RetroSharp.GameBoy.Tests;

using System.Collections.Concurrent;
using RetroSharp.GameBoy;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// samples/pause-screen on the Game Boy (#3705): the hero cuts a bush, which drops a gem, while a slime paces; Start
/// covers the zone with the page, the pad moves its cursor, and Start shows the zone again. What a player sees: the
/// screen always has a picture, the page comes and goes from one frame to the next, the HUD never leaves, the page
/// reads at the cells the game names, and the zone comes back as it was left, to the pixel and to the byte. The bag of
/// validation/fixtures/emberwick-v1 is the same page (#3956).
/// </summary>
[LongRunning]
public sealed class ScenePauseSampleTests
{
    private const ushort Lcdc = 0xFF40;
    private const ushort SecondMap = 0x9C00;
    private const int HudRows = 1;
    private const int PageRows = 18 - HudRows;

    // The first row of Emberwick's dialogue box, the playfield's last two.
    private const int BoxTop = PageRows - 2;

    [Fact]
    public void The_page_covers_the_zone_without_a_frame_lost_and_the_zone_comes_back_as_it_was()
    {
        var game = Game.Start();
        game.CutTheBush();
        var (cameraX, cameraY) = game.Camera;
        Assert.True(cameraX % 256 != 0 && cameraY % 256 != 0, $"The camera is at ({cameraX}, {cameraY}): the zone is not scrolled on both axes.");
        Assert.Equal(1, game.Byte("game.drop.live"));
        var slimeX = game.Signed("game.foes.slots[0].x");
        game.Step(1);
        Assert.True(game.Signed("game.foes.slots[0].x") != slimeX, "The slime does not walk, so the run does not leave an enemy mid-walk.");

        // Opening: every frame until the page shows is the zone, whole, and the page comes with its own sprites.
        game.Held.Add("start");
        var zone = game.Picture();
        var state = game.SceneState();
        var hud = game.HudCells();
        for (var opening = 1; !game.ShowsPage; opening++)
        {
            Assert.True(opening <= 4, "The page did not show within 4 frames of Start.");
            Assert.Equal(5, game.Sprites().Length); // the hero, the slime and the gem
            zone = game.Picture();
            state = game.SceneState();
            game.Step(1);
        }

        game.Held.Remove("start");
        Assert.Equal(1, game.Byte("game.drop.live"));
        Assert.Equal((0, HudRows * 8), game.Scroll);
        Assert.Equal(new[] { (16, 40) }, game.Sprites());
        Assert.Equal(state, game.SceneState());
        game.Step(3);

        // The page: its text at the cells the game names, blank elsewhere, and the cursor beside the first item.
        var potion = hud.Skip(10).Take(6).ToArray();
        Assert.DoesNotContain((byte)0, potion);
        Assert.Equal(potion, game.PageCells(4, 5, 6));
        Assert.Equal(potion[0], game.PageCells(2, 2, 1)[0]); // PAUSED starts with POTION's P
        Assert.DoesNotContain((byte)0, game.PageCells(2, 2, 6));
        Assert.DoesNotContain((byte)0, game.PageCells(4, 7, 4));
        Assert.Equal(16, game.PageCellsPrinted());
        Assert.Equal(new[] { (16, 40) }, game.Sprites());
        Assert.Equal(hud, game.HudCells());

        // The pad moves the cursor, and the HUD, which stays, names the item it points at; the page keeps its text.
        game.Press("down");
        Assert.Equal(new[] { (16, 56) }, game.Sprites());
        Assert.Equal(1, game.Byte("game.choice"));
        var wand = game.HudCells();
        Assert.Equal(game.PageCells(4, 7, 4), wand.Skip(10).Take(4));
        Assert.Equal(16, game.PageCellsPrinted());

        // Nothing of the zone moves while the page is open, and the page keeps its cursor to its last frame.
        game.Step(20);
        Assert.Equal(state, game.SceneState());
        game.Held.Add("start");
        for (var closing = 1; game.ShowsPage; closing++)
        {
            Assert.True(closing <= 4, "The zone did not show within 4 frames of Start.");
            Assert.Equal(new[] { (16, 56) }, game.Sprites());
            game.Step(1);
        }

        // Closing: the first frame that is not the page is the zone's last picture.
        game.Held.Remove("start");
        Assert.Equal(zone, game.Picture());

        // The game goes on: the slime walks, the HUD names the item chosen, and the page is blank for its next use.
        game.Step(8);
        Assert.NotEqual(state, game.SceneState());
        Assert.Equal(wand, game.HudCells());
        Assert.Equal(0, game.PageCellsPrinted());

        // The page opens again with its text alone.
        game.Press("start");
        game.Step(3);
        Assert.True(game.ShowsPage, "The page did not show the second time.");
        Assert.Equal(16, game.PageCellsPrinted());
        Assert.Equal(potion, game.PageCells(4, 5, 6));
        Assert.Equal(new[] { (16, 56) }, game.Sprites());

        game.AssertSafe();
    }

    // validation/fixtures/emberwick-v1 (#3956): the bag is the same page over the overworld, with the wand to choose, a bush cut and
    // an enemy walking; it closes on the room as it was left.
    [Fact]
    public void Emberwicks_bag_covers_the_room_and_the_room_comes_back_as_it_was()
    {
        var game = Game.Start("validation/fixtures/emberwick-v1");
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
        for (var opening = 1; !game.ShowsPage; opening++)
        {
            Assert.True(opening <= 4, "The bag did not show within 4 frames of Start.");
            room = game.Picture();
            state = game.SceneState();
            game.Step(1);
        }

        game.Held.Remove("start");
        game.Step(3);

        // ITEMS, POTION and WAND, and the cursor beside the potion, then, moved, beside the wand.
        Assert.Equal(15, game.PageCellsPrinted());
        Assert.DoesNotContain((byte)0, game.PageCells(4, 5, 6).Concat(game.PageCells(4, 7, 4)));
        var cursor = game.Cursor();
        game.Press("down");
        Assert.Equal((cursor.X, cursor.Y + 16), game.Cursor());

        game.Step(20);
        Assert.Equal(state, game.SceneState());
        game.Held.Add("start");
        for (var closing = 1; game.ShowsPage; closing++)
        {
            Assert.True(closing <= 4, "The room did not show within 4 frames of Start.");
            game.Step(1);
        }

        // The room's last picture, with the enemy where it stood, and the bush still cut.
        game.Held.Remove("start");
        Assert.Equal(room, game.Picture());
        Assert.Equal(cut, game.Remembered());
        Assert.Equal(1, game.Byte("game.player.item")); // the wand
        game.AssertSafe();
    }

    // validation/fixtures/emberwick-v1 (#3708): the sword cuts every bush of the field, and they stay cut while the camera scrolls to the
    // chest of the north-east and back.
    [Fact]
    public void Emberwicks_field_is_cut_whole_and_stays_cut_while_the_camera_scrolls_away_and_back()
    {
        var game = Game.Start("validation/fixtures/emberwick-v1");
        game.UnhurtRoute.CutTheFieldAndScrollAwayAndBack(game.ChangedCells, () => game.Camera, game.Background, screenWidth: 160);
        game.AssertSafe();
    }

    // validation/fixtures/emberwick-v1 (#4127): with the whole field cut, the hero walking right beside and through its cut clumps
    // keeps the measured minimum number of steps over 60 frames. Restore 57 in #213.
    [Theory]
    [InlineData(22, 3, 54)]
    [InlineData(25, 7, 43)]
    [InlineData(27, 8, 39)]
    [InlineData(29, 9, 43)]
    [InlineData(33, 13, 44)]
    public void Emberwicks_hero_keeps_his_steps_walking_into_the_cut_field(int column, int row, int minimum)
    {
        var game = Game.Start("validation/fixtures/emberwick-v1");
        var steps = game.UnhurtRoute.StepsRightThroughTheCutField(column, row, game.ChangedCells);
        Assert.True(steps >= minimum, $"From cell ({column}, {row}) the hero took {steps} steps in 60 frames.");
        game.AssertSafe();
    }

    // validation/fixtures/emberwick-v1 (#4040): the villager's sign shows its message in a box over the playfield's last two rows, its
    // line from column 2, and A gives the map back under it as it was. The A that reads it swings no sword (#4272): the
    // hero, facing the sign on his left, strikes on no frame and shows no sword left of him until the box shows.
    [Fact]
    public void Emberwicks_message_shows_in_a_box_and_the_map_comes_back_as_it_was()
    {
        var game = Game.Start("validation/fixtures/emberwick-v1");
        game.Route.ReachTheSign();
        game.Step(4);
        var map = game.Background();

        // With no box, the villager put across the playfield's bottom line shows its pieces that start above it (#4270).
        game.SetSigned("game.villager.x", game.Camera.X + 64);
        game.SetSigned("game.villager.y", game.Camera.Y + (PageRows * 8) - 8);
        game.Step(2);
        Assert.Contains((64, (PageRows * 8) - 8), game.Sprites());
        var hero = (X: game.Signed("game.player.body.x") - game.Camera.X, Y: game.Signed("game.player.body.y") - game.Camera.Y);
        game.Held.Add("a");
        for (var frame = 0; frame < 64; frame++)
        {
            game.Step(1);
            if (frame == 1) { game.Held.Remove("a"); }
            Assert.Equal(0, game.Byte("game.player.strike"));
            Assert.DoesNotContain(game.Sprites(), sprite => sprite.X >= hero.X - 16 && sprite.X < hero.X && sprite.Y == hero.Y);
        }

        // A WAND LIES, less its two spaces, at column 2 of the box's first row and EAST. at column 2 of its second; the
        // rest of the box is blank.
        Assert.True(game.ShowsBox, "The message shows no box.");
        Assert.Equal(9, game.PageCells(2, BoxTop, 11).Count(tile => tile != 0));
        Assert.Equal(5, game.PageCells(2, BoxTop + 1, 5).Count(tile => tile != 0));
        Assert.Equal(14, game.PageCells(0, BoxTop, 20).Concat(game.PageCells(0, BoxTop + 1, 20)).Count(tile => tile != 0));

        // The room shows above the box as it was, with the hero over it.
        Assert.Equal(map.Take(BoxTop * 8 * 160), game.Background().Take(BoxTop * 8 * 160));
        Assert.Contains((game.Signed("game.player.body.x") - game.Camera.X, game.Signed("game.player.body.y") - game.Camera.Y), game.Sprites());

        // The villager, put under the box's rows while it shows, does not show over it, and shows there once it closes (#4270).
        game.SetSigned("game.villager.x", game.Camera.X + 64);
        game.SetSigned("game.villager.y", game.Camera.Y + (BoxTop * 8));
        game.Step(2);
        Assert.DoesNotContain(game.Sprites(), sprite => sprite.Y + game.SpriteHeight > BoxTop * 8);

        game.Route.CloseTheBox();
        Assert.False(game.ShowsBox, "The box did not close.");
        Assert.Contains((64, BoxTop * 8), game.Sprites());
        Assert.Equal(map, game.Background());
        game.AssertSafe();
    }

    private sealed class Game
    {
        private static readonly ConcurrentDictionary<string, Lazy<GameBoyRomBuildResult>> Builds = new(StringComparer.Ordinal);

        private readonly GameBoyRomBuildResult build;
        private readonly GameBoyTestCpu cpu;
        private readonly IReadOnlyDictionary<string, (ushort Address, int Size)> variables;

        private Game(GameBoyRomBuildResult build, GameBoyTestCpu cpu, IReadOnlyDictionary<string, (ushort Address, int Size)> variables)
        {
            this.build = build;
            this.cpu = cpu;
            this.variables = variables;
        }

        public HashSet<string> Held => cpu.Held;

        public (int X, int Y) Camera =>
            (Word(build.RamAddress("camera.XLow"), build.RamAddress("camera.XHigh")), Word(build.RamAddress("camera.YLow"), build.RamAddress("camera.YHigh")));

        public bool ShowsPage => (cpu.IoRegister(Lcdc) & 0x08) != 0;

        // Whether the last frame drew the dialogue box's first line from the page.
        public bool ShowsBox => cpu.ShownBackgroundMap(BoxTop * 8) == SecondMap;

        public (int X, int Y) Scroll => (cpu.IoRegister(0xFF43), cpu.IoRegister(0xFF42));

        public static Game Start(string sample = "samples/pause-screen")
        {
            var build = Builds.GetOrAdd(sample, path => new(() =>
            {
                var directory = TestRepository.Directory(path);
                return ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
                    File.ReadAllText(Path.Combine(directory, "src", "main.rcs")),
                    directory,
                    sdkLibraryImports: [Portable2DTestLibrary.Import]);
            })).Value;
            var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
            var game = new Game(
                build,
                cpu,
                build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => ((ushort)variable.Address, variable.Size), StringComparer.Ordinal));
            cpu.RunFrames(40);
            return game;
        }

        // The hero walks a tile to the right and strikes: the sword cuts the bush, which drops its gem.
        public void CutTheBush()
        {
            Held.Add("right");
            Step(8);
            Held.Remove("right");
            Press("a");
            Step(20);
        }

        // Emberwick's walk to a bush and the wand.
        public EmberwickRoute Route => new(Signed, Byte, Held, Step, "a", "b");

        // Emberwick's walk, its hero kept unhurt on each frame: a hurt hero takes no other hit, and the game counts his
        // hurt frames down before it checks the hits.
        public EmberwickRoute UnhurtRoute => new(Signed, Byte, Held, frames =>
        {
            for (var frame = 0; frame < frames; frame++)
            {
                cpu.SetWram(Variable("game.player.hurt").Address, 2);
                Step(1);
            }
        }, "a", "b");

        // The background shade at each pixel above the HUD.
        public uint[] Background() => [.. from y in Enumerable.Range(0, PageRows * 8) from x in Enumerable.Range(0, 160) select cpu.BackgroundShade(x, y)];

        // The top-left corner of the sprites on screen: the cursor's, over the page.
        public (int X, int Y) Cursor()
        {
            var sprites = Sprites();
            Assert.NotEmpty(sprites);
            return (sprites.Min(sprite => sprite.X), sprites.Min(sprite => sprite.Y));
        }

        // The cells the change list holds, by authored column and row.
        public IReadOnlyCollection<(int Column, int Row)> ChangedCells()
        {
            var count = build.RamAddress("tile changes.Count");
            var entries = build.RamAddress("tile changes.Entries");
            return [.. Enumerable.Range(0, cpu.Wram(count)).Select(change => ((int)cpu.Wram((ushort)(entries + (change * 3))), (int)cpu.Wram((ushort)(entries + (change * 3) + 1))))];
        }

        // The cells the scene remembers: its changed and collected cells.
        public string Remembered() => string.Join(
            ' ',
            // A bit per collectible, and the count and list of the changed cells, without the routines' scratch.
            new[]
            {
                (Start: (int)build.RamAddress("collectibles.Bits"), End: (int)build.RamAddress("collectibles.QueueCount")),
                (Start: (int)build.RamAddress("tile changes.Count"), End: (int)build.RamAddress("tile changes.Entries") + (RetroSharp.Sdk.Portable2D.WorldTileChanges.Capacity * 3)),
            }
                .SelectMany(range => Enumerable.Range(range.Start, range.End - range.Start).Select(address => cpu.Wram((ushort)address).ToString("X2"))));

        // The bytes of every variable whose name starts with the prefix, such as an actor pool's.
        public string Bytes(string prefix) => string.Join(
            ' ',
            variables.Where(variable => variable.Key.StartsWith(prefix, StringComparison.Ordinal))
                .OrderBy(variable => variable.Value.Address)
                .Select(variable => $"{variable.Key}={string.Concat(Enumerable.Range(variable.Value.Address, variable.Value.Size).Select(address => cpu.Wram((ushort)address).ToString("X2")))}"));

        public void Press(string button)
        {
            Held.Add(button);
            Step(2);
            Held.Remove(button);
            Step(2);
        }

        // Each frame has a picture: the display never goes off.
        public void Step(int frames)
        {
            for (var frame = 0; frame < frames; frame++)
            {
                cpu.RunPhysicalFrame();
                Assert.True((cpu.IoRegister(Lcdc) & 0x80) != 0, "A frame had no picture: the display is off.");
                Assert.True((cpu.IoRegister(Lcdc) & 0x20) != 0 && cpu.IoRegister(0xFF4A) == PageRows * 8, "The HUD's window left the screen.");
            }
        }

        public int Byte(string name) => cpu.Wram(Variable(name).Address);

        public int Signed(string name) => (short)Word(Variable(name).Address, (ushort)(Variable(name).Address + 1));

        public int Word(ushort low, ushort high) => cpu.Wram(low) | (cpu.Wram(high) << 8);

        public void SetSigned(string name, int value)
        {
            cpu.SetWram(Variable(name).Address, (byte)value);
            cpu.SetWram((ushort)(Variable(name).Address + 1), (byte)(value >> 8));
        }

        // The height of the sprites' hardware pieces, LCDC bit 2's.
        public int SpriteHeight => (cpu.IoRegister(Lcdc) & 0x04) != 0 ? 16 : 8;

        // What the screen shows above the HUD, whose text the game changes: the background shade at each pixel, and the sprites on it, each
        // with its place, tile and attributes, whatever its entry in the table.
        public uint[] Picture() =>
        [
            .. from y in Enumerable.Range(0, PageRows * 8) from x in Enumerable.Range(0, 160) select cpu.BackgroundShade(x, y),
            .. from sprite in Enumerable.Range(0, 40)
               let entry = (ushort)(0xFE00 + (sprite * 4))
               where cpu.Oam(entry) is > 0 and < 160
               let packed = (uint)((cpu.Oam(entry) << 24) | (cpu.Oam((ushort)(entry + 1)) << 16) | (cpu.Oam((ushort)(entry + 2)) << 8) | cpu.Oam((ushort)(entry + 3)))
               orderby packed
               select packed,
        ];

        // The HUD's row, the window map's first.
        public byte[] HudCells() => [.. Enumerable.Range(0, 20).Select(column => cpu.Vram((ushort)(SecondMap + column)))];

        // The tiles of `count` cells of the page from screen cell column, row: the second map's, under the HUD's rows.
        public byte[] PageCells(int column, int row, int count) =>
            [.. Enumerable.Range(0, count).Select(cell => cpu.Vram((ushort)(SecondMap + ((row + HudRows) * 32) + column + cell)))];

        public int PageCellsPrinted() =>
            Enumerable.Range(0, PageRows).Sum(row => PageCells(0, row, 20).Count(tile => tile != 0));

        // The sprites on screen, by the screen pixel of their top-left corner.
        public (int X, int Y)[] Sprites() =>
        [
            .. from sprite in Enumerable.Range(0, 40)
               let y = cpu.Oam((ushort)(0xFE00 + (sprite * 4))) - 16
               let x = cpu.Oam((ushort)(0xFE01 + (sprite * 4))) - 8
               where y > -16 && y < 144 && x > -8 && x < 160
               select (x, y),
        ];

        // The scene's state a scene activation would reset or lose: every variable of the game but the page's own, the
        // state of the Tiled spawns, the camera's and the packed world's state, and the scroll the frame wait publishes.
        public string SceneState()
        {
            const string spawns = "__rs_spawns_State";
            Assert.Contains(variables.Keys, name => name.Contains(spawns, StringComparison.Ordinal));
            var own = variables
                .Where(variable => variable.Key.Contains(spawns, StringComparison.Ordinal)
                    || (variable.Key.StartsWith("game.", StringComparison.Ordinal) && variable.Key is not ("game.choice" or "game.item")))
                .SelectMany(variable => Enumerable.Range(variable.Value.Address, variable.Value.Size).Select(address => (Name: variable.Key, Address: address)));
            var audioTick = build.TryRamAddress("packed camera.AudioTickCount", out var tick) ? tick : (ushort?)null;
            var runtime = build.WorldActivationResetBlocks()
                .SelectMany(block => Enumerable.Range(block.Address, block.Bytes).Select(address => (Name: block.Name, Address: address)))
                // The counts of frame waits and of music updates, which go on: the page waits for frames, and the
                // music plays, too.
                .Where(cell => cell.Address != GameBoyRuntimeMemoryLayout.Runtime.GameplayTickCount && cell.Address != audioTick)
                .Append((Name: "scroll x", Address: GameBoyRuntimeMemoryLayout.VBlankScroll.X))
                .Append((Name: "scroll y", Address: GameBoyRuntimeMemoryLayout.VBlankScroll.Y));
            return string.Join(' ', own.Concat(runtime).Select(cell => $"{cell.Name}@{cell.Address:X4}={cpu.Wram((ushort)cell.Address):X2}"));
        }

        public void AssertSafe()
        {
            Assert.Equal(0, cpu.ResetCount);
            Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
            Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
        }

        private (ushort Address, int Size) Variable(string name) =>
            variables.TryGetValue(name, out var variable)
                ? variable
                : throw new KeyNotFoundException($"No variable '{name}' among: {string.Join(", ", variables.Keys.Order(StringComparer.Ordinal))}");
    }
}
