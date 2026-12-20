namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using Xunit;

/// <summary>
/// samples/dialogue-box on the Game Boy (#3704): the hero walks until the zone is scrolled on both axes, off the cell
/// grid, and A opens a box of two lines over the playfield's last two rows, above the HUD. What a player sees: the
/// screen always has a picture, the zone keeps showing above the box, the box's lines read at the screen cells the
/// game names whatever the scroll, the HUD never leaves, and A gives the map back as it was, to the pixel.
/// </summary>
public sealed class DialogueBoxSampleTests
{
    private const ushort Lcdc = 0xFF40;
    private const ushort SecondMap = 0x9C00;
    private const int HudRows = 1;
    private const int BoxRows = 2;
    private const int BoxTop = 18 - HudRows - BoxRows;

    [Fact]
    public void The_box_shows_over_the_scrolled_zone_above_the_HUD_and_the_map_comes_back_as_it_was()
    {
        var game = Game.Start();
        game.WalkOffTheGrid();
        Assert.True(game.Scroll.X % 8 != 0 && game.Scroll.Y % 8 != 0, $"The scroll is {game.Scroll}: the zone is not scrolled off the cell grid on both axes.");
        var slimeX = game.Signed("game.foes.slots[0].x");
        game.Step(1);
        Assert.True(game.Signed("game.foes.slots[0].x") != slimeX, "The slime does not walk, so the run does not leave an enemy mid-walk.");

        // Opening: every frame until the box shows is the zone, whole.
        game.Held.Add("a");
        var zone = game.Picture();
        var state = game.Variables();
        for (var opening = 1; !game.ShowsBox; opening++)
        {
            Assert.True(opening <= 4, "The box did not show within 4 frames of A.");
            Assert.Equal(Enumerable.Repeat((ushort)0x9800, 144), game.Maps());
            zone = game.Picture();
            state = game.Variables();
            game.Step(1);
        }

        // The box, from its first frame: the page from the box's first line down to the HUD, the zone above it as it was.
        game.Held.Remove("a");
        Assert.Equal(1, game.Byte("game.talks"));
        ushort[] box = [.. Enumerable.Repeat((ushort)0x9800, BoxTop * 8), .. Enumerable.Repeat(SecondMap, (BoxRows + HudRows) * 8)];
        Assert.Equal(box, game.Maps());
        game.Step(4);
        Assert.Equal(box, game.Maps());
        Assert.Equal(zone.Take(BoxTop * 8 * 160), game.Picture().Take(BoxTop * 8 * 160));

        // Its two lines at the screen cells the game names: THE CAVE and BEWARE start at column 2 of the box's rows,
        // with the glyphs the HUD shows TALKS with, and the cell before them is blank.
        var t = game.Cell(1, 17);
        var a = game.Cell(2, 17);
        var blank = game.Cell(19, 17);
        Assert.NotEqual(blank, t);
        Assert.Equal(t, game.Cell(2, BoxTop));
        Assert.Equal(a, game.Cell(7, BoxTop)); // THE CAVE's A
        Assert.Equal(a, game.Cell(5, BoxTop + 1)); // BEWARE's A
        Assert.Equal(blank, game.Cell(1, BoxTop));
        Assert.Equal(blank, game.Cell(1, BoxTop + 1));
        Assert.Equal(blank, game.Cell(19, BoxTop + 1));
        Assert.Equal(18 + 17 - 5, game.PageCellsPrinted()); // the two lines less their five spaces

        // The game waits: nothing of the zone moves, and the box stays, frame after frame.
        var open = game.Picture();
        game.Step(20);
        Assert.Equal(state, game.Variables());
        Assert.Equal(open, game.Picture());

        // Closing: the first frame without the box is the zone's last picture, whole.
        game.Held.Add("a");
        for (var closing = 1; game.ShowsBox; closing++)
        {
            Assert.True(closing <= 4, "The zone did not show within 4 frames of A.");
            Assert.Equal(box, game.Maps());
            game.Step(1);
        }

        game.Held.Remove("a");
        Assert.Equal(Enumerable.Repeat((ushort)0x9800, 144), game.Maps());
        Assert.Equal(zone, game.Picture());
        Assert.Equal(0, game.Cpu.InterruptEnable);

        // The game goes on, and the box is blank for its next use.
        game.Step(8);
        Assert.NotEqual(state, game.Variables());
        Assert.Equal(0, game.PageCellsPrinted());

        // The box opens again with its two lines.
        game.Press("a");
        game.Step(6);
        Assert.True(game.ShowsBox, "The box did not show the second time.");
        Assert.Equal(t, game.Cell(2, BoxTop));
        Assert.Equal(2, game.Byte("game.talks"));

        game.AssertSafe();
    }

    private sealed class Game
    {
        private readonly GameBoyRomBuildResult build;
        private readonly GameBoyTestCpu cpu;
        private readonly IReadOnlyDictionary<string, (ushort Address, int Size)> variables;

        private Game(GameBoyRomBuildResult build, GameBoyTestCpu cpu, IReadOnlyDictionary<string, (ushort Address, int Size)> variables)
        {
            this.build = build;
            this.cpu = cpu;
            this.variables = variables;
        }

        public GameBoyTestCpu Cpu => cpu;

        public HashSet<string> Held => cpu.Held;

        // The scroll the frame wait published for the zone.
        public (int X, int Y) Scroll => (cpu.Wram(GameBoyRuntimeMemoryLayout.VBlankScroll.X), cpu.Wram(GameBoyRuntimeMemoryLayout.VBlankScroll.Y));

        // Whether the last frame drew the box's first line from the page.
        public bool ShowsBox => cpu.ShownBackgroundMap(BoxTop * 8) == SecondMap;

        public static Game Start()
        {
            var directory = TestRepository.Directory("samples/dialogue-box");
            var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
                File.ReadAllText(Path.Combine(directory, "src", "main.rcs")),
                directory,
                sdkLibraryImports: [Portable2DTestLibrary.Import]);
            var cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
            var game = new Game(
                build,
                cpu,
                build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => ((ushort)variable.Address, variable.Size), StringComparer.Ordinal));
            cpu.RunFrames(40);
            return game;
        }

        // The hero walks left and down a few pixels past the follow's dead zone, so the camera leaves the cell grid on
        // both axes; a stone stands two cells right of him.
        public void WalkOffTheGrid()
        {
            WalkOn("left", 3);
            WalkOn("down", 3);
            Step(4);
        }

        // The hero walks with the button held until the camera moves, past the edge of the follow's dead zone, and on
        // for count steps in all (#4163).
        private void WalkOn(string button, int count)
        {
            Held.Add(button);
            var camera = Scroll;
            for (var i = 0; i < 60 && Scroll == camera; i++)
            {
                Step(1);
            }

            Step(count - 1);
            Held.Remove(button);
        }

        public void Press(string button)
        {
            Held.Add(button);
            Step(2);
            Held.Remove(button);
            Step(2);
        }

        // Each frame has a picture: the display never goes off, and the HUD's window stays.
        public void Step(int frames)
        {
            for (var frame = 0; frame < frames; frame++)
            {
                cpu.RunPhysicalFrame();
                Assert.True((cpu.IoRegister(Lcdc) & 0x80) != 0, "A frame had no picture: the display is off.");
                Assert.True((cpu.IoRegister(Lcdc) & 0x20) != 0 && cpu.IoRegister(0xFF4A) == (18 - HudRows) * 8, "The HUD's window left the screen.");
            }
        }

        public int Byte(string name) => cpu.Wram(variables[name].Address);

        public int Signed(string name) => (short)(cpu.Wram(variables[name].Address) | (cpu.Wram((ushort)(variables[name].Address + 1)) << 8));

        // The tile map each line of the last frame drew its background from.
        public ushort[] Maps() => [.. Enumerable.Range(0, 144).Select(cpu.ShownBackgroundMap)];

        // What the last frame showed above the HUD, whose text the game changes: the background's shade at each pixel
        // as its line drew it, and the sprites, each with its place, tile and attributes.
        public uint[] Picture() =>
        [
            .. from y in Enumerable.Range(0, (18 - HudRows) * 8) from x in Enumerable.Range(0, 160) select cpu.ShownBackgroundShade(x, y),
            .. from sprite in Enumerable.Range(0, 40)
               let entry = (ushort)(0xFE00 + (sprite * 4))
               where cpu.ShownOam(entry) is > 0 and < 160
               let packed = (uint)((cpu.ShownOam(entry) << 24) | (cpu.ShownOam((ushort)(entry + 1)) << 16) | (cpu.ShownOam((ushort)(entry + 2)) << 8) | cpu.ShownOam((ushort)(entry + 3)))
               orderby packed
               select packed,
        ];

        // The 64 shades the last frame showed in a screen cell.
        public string Cell(int column, int row) => string.Concat(
            from y in Enumerable.Range(row * 8, 8) from x in Enumerable.Range(column * 8, 8) select cpu.ShownBackgroundShade(x, y));

        // The cells of the page that hold a glyph: the second map's, under the HUD's rows.
        public int PageCellsPrinted() =>
            Enumerable.Range(HudRows, 18 - HudRows).Sum(row => Enumerable.Range(0, 20).Count(column => cpu.Vram((ushort)(SecondMap + (row * 32) + column)) != 0));

        // Every variable of the game but its count of talks, those of the Tiled spawns, and the camera's place.
        public string Variables() => string.Join(
            ' ',
            variables
                .Where(variable => variable.Key.Contains("__rs_spawns_State", StringComparison.Ordinal)
                    || (variable.Key.StartsWith("game.", StringComparison.Ordinal) && variable.Key != "game.talks"))
                .OrderBy(variable => variable.Value.Address)
                .SelectMany(variable => Enumerable.Range(variable.Value.Address, variable.Value.Size))
                .Append(build.RamAddress("camera.XLow"))
                .Append(build.RamAddress("camera.YLow"))
                .Append(GameBoyRuntimeMemoryLayout.VBlankScroll.X)
                .Append(GameBoyRuntimeMemoryLayout.VBlankScroll.Y)
                .Select(address => $"{address:X4}={cpu.Wram((ushort)address):X2}"));

        public void AssertSafe()
        {
            Assert.Equal(0, cpu.ResetCount);
            Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
            Assert.DoesNotContain(cpu.OamWrites, write => write.Unsafe);
        }
    }
}
