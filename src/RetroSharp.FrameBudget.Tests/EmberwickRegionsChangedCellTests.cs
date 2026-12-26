namespace RetroSharp.FrameBudget.Tests;

using System.Text.Json;
using RetroSharp.GameBoy.Testing;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.NES.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// The cells the frozen <c>benchmarks/emberwick-regions</c> changes with <c>Scene.SetTile</c> (#4712, #4714, #4715): its rooms hold
/// more pots in one authored column and row than a streamed column or row used to redraw, so the hero lifts every pot
/// of <c>Hall</c>, <c>Chasm</c> and <c>Lair</c> and cuts every bush of <c>Grove</c>, and each cell still shows changed
/// after the camera scrolled away and back. The test reads the maps for the cells and the doors, puts the hero beside
/// each cell and at each door, and plays the game's own buttons.
/// </summary>
[LongRunning]
public sealed class EmberwickRegionsChangedCellTests
{
    private const string ProjectDirectory = "benchmarks/emberwick-regions";
    private const string ProjectFile = "benchmarks/emberwick-regions/emberwick-regions.retrosharp.json";
    private const int Cell = 16;

    // Cutting the bushes and walking right (steps 348–421) happens during the usual warm-up.
    // Keep the original buttons and measure the entire route after startup.
    [Theory]
    [InlineData("gb", 52)]
    [InlineData("nes", 54)]
    [InlineData("sms", 52)]
    [InlineData("gg", 53)]
    public void Walking_through_cut_bushes_keeps_the_step_budget(string target, int minimum)
    {
        var route = InputScript.Load(TestRepository.File($"{ProjectDirectory}/script.json"));
        var script = route with { WarmupSteps = 4, MeasuredSteps = route.WarmupSteps + route.MeasuredSteps - 4 };

        var report = FrameBudgetBuilds.Project(ProjectFile, target).Measure(script);

        Assert.Equal(script.MeasuredSteps, report.Steps.Count);
        Assert.True(report.Summary.FewestStepsIn60Frames >= minimum,
            $"{target} took {report.Summary.FewestStepsIn60Frames} steps in 60 frames, expected at least {minimum}.");
    }

    [Theory]
    [InlineData("gb")]
    [InlineData("nes")]
    [InlineData("sms")]
    [InlineData("gg")]
    public void Every_pot_lifts_and_every_bush_is_cut_and_stays_so_as_the_camera_scrolls(string target)
    {
        var build = FrameBudgetBuilds.Project(ProjectFile, target);
        Machine machine = target switch
        {
            "nes" => new NesMachine(build.Rom),
            "sms" or "gg" => new MasterSystemMachine(build.Rom, gameGear: target == "gg"),
            _ => new GameBoyMachine(build.Rom),
        };
        var game = new Game(machine, Symbols(build.Symbols!));
        game.Start();

        game.Enter("world", "entry");
        game.Enter("entry", "hall");
        game.ChangeEvery("hall", "Pot", "SecretPot");
        game.Enter("hall", "chasm");
        game.ChangeEvery("chasm", "Pot");
        game.Enter("chasm", "entry");
        game.Enter("entry", "lair");
        game.ChangeEvery("lair", "Pot");
        game.Enter("lair", "entry");
        game.Enter("entry", "world");
        game.Enter("world", "grove");
        game.ChangeEvery("grove", "Bush");
    }

    // The lair is wider than the window of the Game Boy and the Game Gear, so the camera scrolls with the hero, and its
    // keeper's spawn stays in view wherever the camera stands (#4748). With its pots lifted the keeper paces the whole
    // upper arena, out of view on the left while the hero stands on the right, and walks back, the hero never leaving.
    [Theory]
    [InlineData("gb")]
    [InlineData("gg")]
    public void The_keeper_that_walks_out_of_view_walks_back_while_the_hero_stays_in_the_lair(string target)
    {
        var build = FrameBudgetBuilds.Project(ProjectFile, target);
        Machine machine = target == "gg" ? new MasterSystemMachine(build.Rom, gameGear: true) : new GameBoyMachine(build.Rom);
        var game = new Game(machine, Symbols(build.Symbols!));
        game.Start();
        game.Enter("world", "entry");
        game.Enter("entry", "lair");
        game.ChangeEvery("lair", "Pot");

        var seen = game.WatchTheKeeper(12 * Cell, 6 * Cell, 400);

        Assert.True(seen[0].Camera > 32, $"The camera stands at {seen[0].Camera}: the keeper cannot leave the view on the left.");
        Assert.All(seen, frame => Assert.True(frame.Keeper is not null, $"The keeper left its slot with the camera at {frame.Camera}."));
        var gone = seen.FindIndex(frame => frame.Keeper + 32 <= frame.Camera);
        Assert.True(gone >= 0, $"The keeper never walked out of view: {string.Join(" ", seen.Select(frame => frame.Keeper))}.");
        Assert.Contains(seen.Skip(gone), frame => frame.Keeper + 32 > frame.Camera);
    }

    // Past x = 256 in Hall the copy asks its one-pixel touch box on every frame, and pushing right from cell (16, 3) holds
    // that box against the pots of column 17, which hold a kind on most of its rows (#4773). The walk reads only the
    // cells that may hold one, so the push keeps a step of play on nearly every frame, whether or not a change is kept:
    // here the lifted marked pot and the switch it shows, off the box's rows.
    [Theory]
    [InlineData("gb")]
    [InlineData("nes")]
    [InlineData("sms")]
    [InlineData("gg")]
    public void Pushing_against_Halls_pots_keeps_the_step_budget_with_a_change_kept_and_without(string target)
    {
        var hall = Map.Load("hall");
        Assert.True(
            hall.Kinds[2 * hall.Width + 17] == "Pot" && hall.Kinds[3 * hall.Width + 17] == "Pot" && hall.Kinds[7 * hall.Width + 17] == "SecretPot",
            "Hall no longer holds pots at (17, 2) and (17, 3) and the marked pot at (17, 7): the push no longer touches pots.");
        var build = FrameBudgetBuilds.Project(ProjectFile, target);
        Machine machine = target switch
        {
            "nes" => new NesMachine(build.Rom),
            "sms" or "gg" => new MasterSystemMachine(build.Rom, gameGear: target == "gg"),
            _ => new GameBoyMachine(build.Rom),
        };
        var game = new Game(machine, Symbols(build.Symbols!));
        game.Start();
        game.Enter("world", "entry");
        game.Enter("entry", "hall");

        var plain = game.StepsHolding(16, 3, "right", 60);
        game.ChangeEvery("hall", "SecretPot");
        var changed = game.StepsHolding(16, 3, "right", 60);

        Assert.True(plain.Steps >= 57 && changed.Steps >= 57, $"Pushing against the pots took {plain.Steps} steps in 60 frames without a change and {changed.Steps} with one.");
        Assert.True(plain.X == 16 * Cell && changed.X == 16 * Cell, $"The hero walked to x = {plain.X} and {changed.X}: the pots no longer stop him beside them.");
    }

    private static IReadOnlyDictionary<string, int> Symbols(string path) =>
        SymbolFileProjection.ParseSymbols(File.ReadAllText(path))
            .ToDictionary(pair => pair.Key, pair => (int)pair.Value.Address, StringComparer.Ordinal);

    // One of the copy's Tiled maps: its cells' kinds and whether each is solid, and its doors by the map they lead to.
    private sealed record Map(int Width, int Height, string?[] Kinds, bool[] Solid, IReadOnlyDictionary<string, (int X, int Y)> Doors)
    {
        public static Map Load(string name)
        {
            var path = TestRepository.File($"{ProjectDirectory}/assets/maps/{name}.tmj");
            using var map = JsonDocument.Parse(File.ReadAllText(path));
            var root = map.RootElement;
            var tileset = root.GetProperty("tilesets")[0];
            var first = tileset.GetProperty("firstgid").GetInt32();
            using var tiles = JsonDocument.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(path)!, tileset.GetProperty("source").GetString()!)));
            var kinds = new Dictionary<int, string>();
            var solid = new HashSet<int>();
            foreach (var tile in tiles.RootElement.GetProperty("tiles").EnumerateArray())
            {
                foreach (var property in tile.TryGetProperty("properties", out var properties) ? properties.EnumerateArray() : default)
                {
                    var id = tile.GetProperty("id").GetInt32();
                    switch (property.GetProperty("name").GetString())
                    {
                        case "kind":
                            kinds[id] = property.GetProperty("value").GetString()!;
                            break;
                        case "retrosharpCollision":
                            solid.Add(id);
                            break;
                    }
                }
            }

            var layers = root.GetProperty("layers").EnumerateArray().ToArray();
            var cells = layers.First(layer => layer.GetProperty("type").GetString() == "tilelayer").GetProperty("data").EnumerateArray()
                .Select(gid => (int)(gid.GetUInt32() & 0x1FFFFFFF) - first)
                .ToArray();
            var doors = layers
                .Where(layer => layer.GetProperty("type").GetString() == "objectgroup")
                .SelectMany(layer => layer.GetProperty("objects").EnumerateArray())
                .Where(item => item.TryGetProperty("type", out var type) && type.GetString() == "Door")
                .ToDictionary(
                    door => door.GetProperty("properties")[0].GetProperty("value").GetString()!.Split('/')[0],
                    door => ((int)door.GetProperty("x").GetDouble(), (int)door.GetProperty("y").GetDouble()));
            return new Map(
                root.GetProperty("width").GetInt32(),
                root.GetProperty("height").GetInt32(),
                cells.Select(cell => kinds.GetValueOrDefault(cell)).ToArray(),
                cells.Select(solid.Contains).ToArray(),
                doors);
        }

        public IEnumerable<(int Column, int Row)> CellsOf(IReadOnlyCollection<string> kinds) =>
            Enumerable.Range(0, Kinds.Length).Where(cell => Kinds[cell] is { } kind && kinds.Contains(kind)).Select(cell => (cell % Width, cell / Width));

        public bool IsFree(int column, int row) =>
            column >= 0 && row >= 0 && column < Width && row < Height && !Solid[row * Width + column];
    }

    // What the test asks of a target's emulator: a displayed frame with buttons held, which resets nothing and writes
    // video memory only while the hardware allows it, the game's RAM, and the background's pixel at a screen position.
    private abstract class Machine
    {
        public abstract ISet<string> Held { get; }

        public abstract (int Width, int Height) Screen { get; }

        public abstract void Frame(string context);

        public abstract int Read(int address);

        public abstract void Write(int address, int value);

        public abstract uint BackgroundPixel(int x, int y);
    }

    private sealed class GameBoyMachine : Machine
    {
        private readonly GameBoyTestCpu cpu;

        public GameBoyMachine(byte[] rom)
        {
            cpu = new GameBoyTestCpu(rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
        }

        public override ISet<string> Held => cpu.Held;

        public override (int Width, int Height) Screen => (160, 144);

        public override void Frame(string context)
        {
            cpu.RunPhysicalFrame();
            Assert.True(cpu.ResetCount <= 1, $"{context}: the game reset.");
            Assert.False(cpu.VramWrites.Any(write => write.Unsafe), $"{context}: a VRAM write reached the picture while it was drawn.");
            Assert.False(cpu.OamWrites.Any(write => write.Unsafe), $"{context}: an OAM write reached the picture while it was drawn.");
        }

        public override int Read(int address) => cpu.Wram((ushort)address);

        public override void Write(int address, int value) => cpu.SetWram((ushort)address, (byte)value);

        public override uint BackgroundPixel(int x, int y) => cpu.BackgroundShade(x, y);
    }

    private sealed class NesMachine(byte[] rom) : Machine
    {
        private readonly NesTestCpu cpu = new(rom);
        private int checkedPpuWrites;
        private int checkedOamWrites;

        public override ISet<string> Held => cpu.Held;

        public override (int Width, int Height) Screen => (256, 240);

        // To the end of the next frame's picture, line 240, so the picture read is the one it drew.
        public override void Frame(string context)
        {
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            cpu.RunUntilScanline(240);
            Assert.True(cpu.ResetCount <= 1, $"{context}: the game reset.");
            Assert.False(cpu.PpuWrites.Skip(checkedPpuWrites).Any(cpu.IsUnsafe), $"{context}: a PPU write reached the picture while it was drawn.");
            Assert.False(cpu.OamWrites.Skip(checkedOamWrites).Any(cpu.IsUnsafe), $"{context}: an OAM write reached the picture while it was drawn.");
            checkedPpuWrites = cpu.PpuWrites.Count;
            checkedOamWrites = cpu.OamWrites.Count;
        }

        public override int Read(int address) => cpu.Ram((ushort)address);

        public override void Write(int address, int value) => cpu.SetRam((ushort)address, (byte)value);

        public override uint BackgroundPixel(int x, int y) => cpu.BackgroundColor(x, y);
    }

    // The Master System or the Game Gear, whose frame ends at the first line of the picture. The background's pixel is
    // read from the name table through the scroll registers, since the emulator's picture holds the sprites too.
    private sealed class MasterSystemMachine : Machine
    {
        private readonly MasterSystemTestMachine machine;
        private readonly HashSet<string> held = new(StringComparer.OrdinalIgnoreCase);

        public MasterSystemMachine(byte[] rom, bool gameGear)
        {
            machine = new MasterSystemTestMachine(rom, gameGear);
            machine.WatchVideoRegisterWrites();
        }

        public override ISet<string> Held => held;

        public override (int Width, int Height) Screen => machine.GameGear ? (160, 144) : (256, 192);

        public override void Frame(string context)
        {
            machine.Held.Clear();
            machine.Held.UnionWith(held.Select(MasterSystemTestMachine.PadButton).OfType<string>());
            var displayOn = machine.DisplayEnabled;
            machine.RunFrame();
            Assert.True(machine.ResetCount == 0, $"{context}: the game reset.");
            var unsafeWrites = MasterSystemVideoWriteSafety
                .InOrder(machine.LastFrameVramWrites.Concat(machine.LastFrameVideoRegisterWrites), displayOn)
                .Where(judged => !MasterSystemVideoWriteSafety.IsSafe(judged.Write, judged.DisplayOn))
                .Select(judged => $"{judged.Write.Space} ${judged.Write.Address:X4} on line {judged.Write.Scanline}")
                .ToArray();
            Assert.True(unsafeWrites.Length == 0, $"{context}: {string.Join(", ", unsafeWrites.Take(4))} reached the picture while it was drawn.");
        }

        public override int Read(int address) => machine.Peek((ushort)address);

        public override void Write(int address, int value) => machine.Poke((ushort)address, (byte)value);

        // The Game Gear shows the 160x144 window at (48, 24) of the image; the name table is 32x28 tiles, scrolled
        // right by register 8 and up by register 9, which wraps at its 224 lines.
        public override uint BackgroundPixel(int x, int y)
        {
            var imageX = (x + (machine.GameGear ? 48 : 0) - machine.VdpRegister(8)) & 0xFF;
            var imageY = (y + (machine.GameGear ? 24 : 0) + machine.VdpRegister(9)) % 224;
            var nameTable = (machine.VdpRegister(2) & 0x0E) << 10;
            var entry = machine.Vram(nameTable + (((imageY / 8) * 32) + (imageX / 8)) * 2, 2);
            var word = entry[0] | entry[1] << 8;
            var line = (word & 0x400) != 0 ? 7 - (imageY & 7) : imageY & 7;
            var bit = (word & 0x200) != 0 ? imageX & 7 : 7 - (imageX & 7);
            var planes = machine.Vram(((word & 0x1FF) * 32) + (line * 4), 4);
            var color = Enumerable.Range(0, 4).Sum(plane => ((planes[plane] >> bit) & 1) << plane) + ((word >> 11) & 1) * 16;
            var bytes = machine.GameGear ? machine.Cram(color * 2, 2) : machine.Cram(color, 1);
            return bytes.Aggregate(0u, (value, part) => value << 8 | part);
        }
    }

    // The game as the test plays it: the hero is put where the test needs him, kept alive, and given the Power Glove,
    // and Lair's keeper is kept with its guard down, since while armored it sets a pot back on each empty corner of
    // the room, or, once WatchTheKeeper lets it pace, with its clock held where it neither shoots nor sets a pot back;
    // everything else is the game's own, its doors, its lift and its sword.
    private sealed class Game(Machine machine, IReadOnlyDictionary<string, int> symbols)
    {
        // The Sega machines' frame ends wherever the step is, and the follow moves its own x and y past the scene's edge
        // before it clamps them, so there the camera is read where the target keeps the position it scrolls to.
        private readonly int cameraX = machine is MasterSystemMachine ? symbols["camera.XLow"] : symbols.Single(symbol => symbol.Key.EndsWith("__rs_follow_Camera::x", StringComparison.Ordinal)).Value;
        private readonly int cameraY = machine is MasterSystemMachine ? symbols["camera.YLow"] : symbols.Single(symbol => symbol.Key.EndsWith("__rs_follow_Camera::y", StringComparison.Ordinal)).Value;
        private int frames;
        private bool pacing;

        public void Start()
        {
            Run(90, "power on");
            machine.Write(symbols["game.player.hasGlove"], 1);
        }

        // Through the door of `from` that leads to `to`, as the game's own trigger takes the hero.
        public void Enter(string from, string to)
        {
            var (x, y) = Map.Load(from).Doors[to];
            var scene = machine.Read(symbols["game.player.scene"]);
            for (var frame = 0; frame < 120 && machine.Read(symbols["game.player.scene"]) == scene; frame++)
            {
                Place(x - 5, y - 5);
                Run(1, $"at the door from {from} to {to}");
            }

            Assert.True(machine.Read(symbols["game.player.scene"]) != scene, $"The door from {from} to {to} did not take the hero.");
            Run(90, $"entering {to}");
        }

        // Every cell of the kinds changes when the hero acts on it, whatever its column and row hold, and shows what it
        // changed to after the camera scrolled away from it and back.
        public void ChangeEvery(string name, params string[] kinds)
        {
            var map = Map.Load(name);
            var home = (X: Word("game.player.body.x"), Y: Word("game.player.body.y"));
            var cells = map.CellsOf(kinds).ToArray();
            var changed = new Dictionary<(int Column, int Row), string>();
            var free = new HashSet<(int Column, int Row)>();
            var left = cells.ToList();
            while (left.Count > 0)
            {
                // A cell with a free cell beside it, where the hero stands: the authored ones, then those he cleared.
                var cell = left.FirstOrDefault(candidate => Sides(candidate).Any(side => map.IsFree(side.Column, side.Row) || free.Contains((side.Column, side.Row))), (-1, -1));
                Assert.True(cell != (-1, -1), $"{name}: no way to the cells {string.Join(" ", left)}.");
                var side = Sides(cell).First(candidate => map.IsFree(candidate.Column, candidate.Row) || free.Contains((candidate.Column, candidate.Row)));
                Place(side.Column * Cell, side.Row * Cell);
                Settle($"{name}: beside cell {cell}");
                var before = Picture(cell);
                for (var attempt = 0; attempt < 8 && Picture(cell) == before; attempt++)
                {
                    Place(side.Column * Cell, side.Row * Cell);
                    Hold(side.Button, 2, $"{name}: facing cell {cell}");
                    Hold("a", 2, $"{name}: acting on cell {cell}");
                    Run(6, $"{name}: after acting on cell {cell}");
                }

                Assert.True(Picture(cell) != before, $"{name}: cell {cell} did not change, after the cells {string.Join(" ", changed.Keys)} did.");
                if (machine.Read(symbols["game.player.carrying"]) != 0)
                {
                    Run(12, $"{name}: carrying the pot of cell {cell}");
                    Hold("a", 2, $"{name}: throwing the pot of cell {cell}");
                }

                // The thrown pot lands, or the sword's swing ends, before the hero stands beside the next cell, and the
                // camera, which turned with the hero, rests: the picture is read where the camera says the cell is.
                Run(40, $"{name}: after cell {cell}");
                Settle($"{name}: after cell {cell}");

                changed[cell] = Picture(cell);
                free.Add(cell);
                left.Remove(cell);
            }

            // Away, to where the hero came in, and back to each cell: the camera streams its column and its row in again.
            Place(home.X, home.Y);
            Settle($"{name}: back at the door");
            foreach (var (cell, picture) in changed)
            {
                var side = Sides(cell).First(candidate => map.IsFree(candidate.Column, candidate.Row) || free.Contains((candidate.Column, candidate.Row)));
                Place(side.Column * Cell, side.Row * Cell);
                Settle($"{name}: back beside cell {cell}");
                Assert.True(Picture(cell) == picture, $"{name}: cell {cell} no longer shows what it changed to once the camera scrolled back to it.");
            }

            Place(home.X, home.Y);
            Settle($"{name}: back at the door");
        }

        // With the hero put at (x, y) and the camera at rest, the keeper paces with its guard down, its clock held between
        // its shots and the pots it sets back: each frame's camera X and the keeper's X, null once its slot is empty.
        public List<(int Camera, int? Keeper)> WatchTheKeeper(int x, int y, int count)
        {
            Place(x, y);
            Settle("the hero across the lair");
            pacing = true;
            var seen = new List<(int Camera, int? Keeper)>();
            for (var frame = 0; frame < count; frame++)
            {
                Run(1, "watching the keeper");
                seen.Add((Word2(cameraX), machine.Read(symbols["game.boss.slots[0].live"]) != 0 ? Word("game.boss.slots[0].body.x") : null));
            }

            return seen;
        }

        // With the hero put on a cell and the camera at rest, the steps of play the game takes while the button is held for
        // the frames, which its room's tick counts whatever the hero does, and the hero's X then.
        public (int Steps, int X) StepsHolding(int column, int row, string button, int frames)
        {
            Place(column * Cell, row * Cell);
            Settle($"on cell ({column}, {row})", preventKnockback: true);
            // Keep an enemy hit from knocking the hero onto a different row during the push.
            machine.Write(symbols["game.player.hurt"], frames + 1);
            var before = machine.Read(symbols["game.sceneTick"]);
            Hold(button, frames, $"holding {button} on cell ({column}, {row})");
            Assert.Equal(row * Cell, Word("game.player.body.y"));
            return ((machine.Read(symbols["game.sceneTick"]) - before) & 0xFF, Word("game.player.body.x"));
        }

        // The four cells beside a cell, each with the button that turns the hero standing on it towards the cell.
        private static IEnumerable<(int Column, int Row, string Button)> Sides((int Column, int Row) cell) =>
        [
            (cell.Column - 1, cell.Row, "right"),
            (cell.Column + 1, cell.Row, "left"),
            (cell.Column, cell.Row - 1, "down"),
            (cell.Column, cell.Row + 1, "up"),
        ];

        private int Word(string name) => (short)(machine.Read(symbols[name]) | machine.Read(symbols[name] + 1) << 8);

        private void Place(int x, int y)
        {
            foreach (var (name, value) in new[] { ("game.player.body.x", x), ("game.player.body.y", y) })
            {
                machine.Write(symbols[name], value & 0xFF);
                machine.Write(symbols[name] + 1, (value >> 8) & 0xFF);
            }
        }

        private void Hold(string button, int count, string context)
        {
            machine.Held.Add(button);
            Run(count, context);
            machine.Held.Remove(button);
        }

        private void Run(int count, string context)
        {
            for (var frame = 0; frame < count; frame++)
            {
                machine.Write(symbols["game.player.body.hp"], 9);
                machine.Write(symbols["game.boss.slots[0].guard"], pacing ? 0 : 60);
                machine.Write(symbols["game.boss.slots[0].tick"], pacing ? 1 : machine.Read(symbols["game.boss.slots[0].tick"]));
                machine.Frame($"frame {++frames}, {context}");
            }
        }

        // Until the camera has stood still for half a second.
        private void Settle(string context, bool preventKnockback = false)
        {
            var still = 0;
            var camera = (Word2(cameraX), Word2(cameraY));
            for (var frame = 0; frame < 600 && still < 30; frame++)
            {
                // A hit on the last settling frame would start a stun that outlasts the setup.
                if (preventKnockback)
                {
                    machine.Write(symbols["game.player.hurt"], 2);
                }
                Run(1, context);
                var now = (Word2(cameraX), Word2(cameraY));
                still = now == camera ? still + 1 : 0;
                camera = now;
            }

            Assert.True(still >= 30, $"{context}: the camera did not come to rest.");
        }

        private int Word2(int address) => (short)(machine.Read(address) | machine.Read(address + 1) << 8);

        // The background's pixels over a cell the screen shows whole.
        private string Picture((int Column, int Row) cell)
        {
            var left = cell.Column * Cell - Word2(cameraX);
            var top = cell.Row * Cell - Word2(cameraY);
            Assert.True(
                left >= 0 && top >= 0 && left + Cell <= machine.Screen.Width && top + Cell <= machine.Screen.Height,
                $"Cell {cell} is not whole on the screen: the camera stands at {Word2(cameraX)}, {Word2(cameraY)}.");
            return string.Concat(Enumerable.Range(0, Cell * Cell).Select(pixel => machine.BackgroundPixel(left + pixel % Cell, top + pixel / Cell).ToString("X")));
        }
    }
}
