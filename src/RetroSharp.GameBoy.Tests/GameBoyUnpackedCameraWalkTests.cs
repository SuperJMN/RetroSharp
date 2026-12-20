namespace RetroSharp.GameBoy.Tests;

using System.Text;
using RetroSharp.GameBoy;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The unpacked Game Boy camera of a map wider than the tilemap that streams no rows runs at the walk cap, 16 pixels a
/// frame, over worlds whose columns commit one a vertical blank (a map in a switchable bank, and a world whose coins
/// the program collects and whose cells it changes) and over a map wider than 255 columns, two a vertical blank. On
/// every frame the screen, partly visible columns included, shows the world (#1329), and no tile is written while the
/// LCD draws.
/// </summary>
public sealed class GameBoyUnpackedCameraWalkTests
{
    private const int Width = 120;
    private const int WideWidth = 300;
    private const int Rows = 18;
    private const byte VisibleLine = 72;
    private const int FirstX = 3;

    // The Tiled world, of tile-pieces art: gid 1 sky, 2 ground, 3 Coin (sky once collected), 5 the "dust" tile, 6
    // and 7 plain tiles. Rows 0 to 6 spell each column's number in tiles 6 and 7, so a column shows another
    // column's tiles in at least one of them; coins lie on row 10, every sixth column from column 2, and the
    // other cells of row 10 hold tile 6, not the sky a coin leaves: no coin lies 32 columns from another.
    private const int CoinRow = 10;
    private const int DustColumn = 1;
    private const int DustRow = 12;

    public enum World
    {
        SwitchableBank,
        Collectibles,
        Wide,
    }

    private static readonly Lazy<GameBoyRomBuildResult> Banked = new(() => CompileMap(Width, banked: true, placements: 1));
    private static readonly Lazy<GameBoyRomBuildResult> Collecting = new(CompileCollecting);
    private static readonly Lazy<GameBoyRomBuildResult> Wide = new(() => CompileMap(WideWidth, banked: false, placements: 1));
    private static readonly Lazy<GameBoyRomBuildResult> TwoPlacements = new(() => CompileMap(Width, banked: true, placements: 2));

    [Theory]
    [InlineData(World.SwitchableBank)]
    [InlineData(World.Collectibles)]
    [InlineData(World.Wide)]
    public void A_camera_running_both_ways_at_16_pixels_a_frame_shows_only_the_world(World world)
    {
        var (build, width) = world switch
        {
            World.SwitchableBank => (Banked.Value, Width),
            World.Collectibles => (Collecting.Value, Width),
            _ => (Wide.Value, WideWidth),
        };
        var lastX = (width - 20) * 8 - 5;
        var screen = new Screen(build, width);
        screen.Rest(FirstX, "at the start");

        if (world == World.Collectibles)
        {
            // Off the screen to the right: a coin taken and a cell changed, which show when the camera brings their
            // columns in.
            screen.Collect(CoinColumn(4), "a coin off the screen");
            screen.Change(24, 13, "a cell off the screen");
            screen.Rest(FirstX, "after them");
        }

        var deltas = screen.Run(lastX, "running right");
        // Two columns of the wide map fit one vertical blank, so only it runs at the cap.
        Assert.True(
            world != World.Wide || deltas.Contains(16),
            $"The wide map's camera moved {string.Join(", ", deltas.Take(8))} pixels a frame, never 16: the test no longer runs at the cap.");
        Assert.True(deltas.All(delta => delta <= 16), $"The camera moved {string.Join(", ", deltas.Take(8))} pixels a frame, past the cap of 16.");

        if (world == World.Collectibles)
        {
            // Off the screen to the left, far from it, and on the screen: coins taken.
            screen.Collect(CoinColumnAtOrBefore((lastX >> 3) - 1), "a coin just off the screen");
            screen.Collect(CoinColumnAtOrBefore(60), "a coin far off the screen");
            screen.Collect(CoinColumnAtOrBefore((lastX >> 3) + 10), "a coin on the screen");
        }

        screen.Run(FirstX, "running left");
    }

    // A camera that turns while columns wait to be committed on the side it leaves shows only the world.
    [Fact]
    public void A_camera_that_turns_while_columns_wait_shows_only_the_world()
    {
        var screen = new Screen(Banked.Value, Width);
        screen.Run(400 + FirstX, "to the middle");
        for (var turn = 0; turn < 12; turn++)
        {
            screen.Steer(turn % 2 == 0 ? 800 : FirstX, frames: 3 + turn % 3, $"turn {turn}");
        }

        Assert.True(screen.TurnsWithQueuedColumns >= 3, $"Only {screen.TurnsWithQueuedColumns} turns came while columns waited: the test no longer turns the fill with columns queued.");
    }

    // A program may move the camera before its Camera.Init runs, here one that never runs: the boot sets the camera
    // up at its start, so its columns go where they belong (#1859).
    [Fact]
    public void A_camera_that_moves_before_its_Camera_Init_runs_shows_only_the_world()
    {
        var screen = new Screen(CompileMap(Width, banked: true, placements: 1, setUpBelowTheMove: true), Width);
        screen.Run(400 + FirstX, "right");
        screen.Run(FirstX, "back");
    }

    // A camera placed on both axes over a world as tall as the screen streams a row when it is moved down all the same:
    // the columns it queued hold its rows from the old top row, and the row it streams spans the screen only.
    [Fact]
    public void A_camera_moved_down_and_back_shows_only_the_world_past_the_columns_it_had_written()
    {
        var screen = new Screen(CompileMap(64, banked: false, placements: 1, vertical: true), 64) { SkipsScrolledFrames = true };
        screen.Rest(FirstX, "at the start");
        screen.Set("cameraY", 8);
        screen.Steer(FirstX, frames: 30, "moved down a row");
        screen.Run(96, "right, a row down");
        screen.Set("cameraY", 0);
        screen.Steer(96, frames: 30, "back up");
        screen.Run(200, "right, at the top");
        Assert.True(screen.ScrolledFrames > 0, "No frame showed the camera a row down: the test no longer streams a row.");
    }

    // A program that places the camera twice before applying it: the second walk stops at the second tile crossing
    // since Camera.Apply, so the scroll the LCD shows stays within two columns of the camera.
    [Fact]
    public void Two_placements_between_camera_applications_cross_at_most_two_tiles()
    {
        var screen = new Screen(TwoPlacements.Value, Width);
        screen.Rest(FirstX, "at the start");
        var deltas = screen.Run((Width - 20) * 8 - 5, "running right");
        Assert.True(deltas.Any(delta => delta > 16), $"The camera moved {string.Join(", ", deltas)} pixels a frame: the second placement never walked, so the test no longer places the camera twice.");
        Assert.True(deltas.All(delta => delta < 24), $"The camera moved {string.Join(", ", deltas)} pixels a frame: a frame crossed more than two tiles.");
    }

    private static int CoinColumn(int index) => 2 + index * 6;

    private static int CoinColumnAtOrBefore(int column) => column - (column - 2) % 6;

    // A world column number in rows 0 to 6, a coin on row 10 every sixth column, the dust tile once, ground below.
    private static int Gid(int column, int row) => row switch
    {
        < 7 => (column >> row & 1) == 0 ? 6 : 7,
        CoinRow => column >= 2 && (column - 2) % 6 == 0 ? 3 : 6,
        DustRow when column == DustColumn => 5,
        Rows - 1 => 2,
        _ => 1,
    };

    private static GameBoyRomBuildResult CompileMap(int width, bool banked, int placements, int firstX = FirstX, bool vertical = false, bool setUpBelowTheMove = false)
    {
        var source = new StringBuilder();
        source.AppendLine("void Main() {");
        source.AppendLine("    Video.Init();");
        for (var column = 0; column < width; column++)
        {
            source.Append("    Scene.Column(").Append(column);
            for (var row = 0; row < Rows; row++)
            {
                source.Append(", ").Append((column * 7 + row * 3) % 251 + 1);
            }

            source.AppendLine(");");
        }

        source.AppendLine($"    Scene.Map({width}, 0, {Rows});");
        var init = $"Camera.Init({width}, 0, {Rows});";
        if (!setUpBelowTheMove)
        {
            source.AppendLine($"    {init}");
        }

        source.AppendLine($"    i16 cameraX = {firstX};");
        source.AppendLine("    i16 cameraY = 0;");
        source.AppendLine("    u8 placing = 0;");
        source.AppendLine("    u8 walks = 0;");
        source.AppendLine("    while (true) {");
        source.AppendLine("        Video.WaitVBlank();");
        source.AppendLine("        Camera.Apply();");
        source.AppendLine("        placing += 1;");
        for (var placement = 0; placement < placements; placement++)
        {
            source.AppendLine(vertical ? "        Camera.SetPosition(cameraX, cameraY);" : "        Camera.SetPosition(cameraX, 0);");
        }

        if (setUpBelowTheMove)
        {
            source.AppendLine($"        if (cameraY == 255) {{ {init} }}");
        }

        source.AppendLine("        walks += 1;");

        source.AppendLine("    }");
        source.AppendLine("}");
        if (!banked)
        {
            var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source.ToString(), Directory.GetCurrentDirectory(), sdkLibraryImports: [Portable2DTestLibrary.Import]);
            Assert.True(
                build.Report.ReadOnlyDataPlan.Entries.Single(entry => entry.Label == GameBoyReadOnlyDataPlan.MapDataLabel).PhysicalRange?.Kind == GameBoyReadOnlyDataPlacementKind.Inline,
                "The wide map is not in the fixed bank: the test no longer commits two of its columns a vertical blank.");
            return build;
        }

        var bankedBuild = GameBoyBankCrossing.Compile(source.ToString(), GameBoyBankCrossing.DataBanks);
        GameBoyBankCrossing.AssertDataBankedApartFromProgram(bankedBuild, "read-only:map_data");
        return bankedBuild;
    }

    private static GameBoyRomBuildResult CompileCollecting()
    {
        var directory = CollectiblePrograms.Worlds(
            "tile-pieces",
            8,
            Width,
            Rows,
            (CollectiblePrograms.MapFileName, Enumerable.Range(0, Width * Rows).Select(cell => Gid(cell % Width, cell / Width)).ToArray(), null));
        var source = $$"""
            enum TileKind { None, Coin, Gem, Dust }

            void Main()
            {
                Video.Init();
                Scene.Load("{{CollectiblePrograms.MapFileName}}");
                Camera.Init({{Width}}, 0, {{Rows}});
                i16 cameraX = {{FirstX}};
                i16 cellX = 0;
                i16 cellY = 0;
                u8 collect = 0;
                u8 change = 0;
                i16 taken = 0;
                u8 changes = 0;
                while (true)
                {
                    Video.WaitVBlank();
                    Camera.Apply();
                    Camera.SetPosition(cameraX, 0);
                    if (collect == 1)
                    {
                        taken += Scene.Collect(cellX, cellY, 8, 8, TileKind.Coin);
                        collect = 0;
                    }

                    if (change == 1)
                    {
                        if (Scene.SetTile(cellX, cellY, "dust")) { changes += 1; }
                        change = 0;
                    }
                }
            }
            """;
        var build = GameBoyBankCrossing.Compile(source, GameBoyBankCrossing.DataBanks, directory);
        GameBoyBankCrossing.AssertDataBankedApartFromProgram(build, "read-only:map_data");

        Assert.True(
            build.Report.CodeSymbols.All(symbol => symbol.Name != GameBoyWorldPackRuntimeEmitter.WorldPackPrepareEdgeLabel),
            "The packed camera streams the collecting scene, so the test no longer exercises the camera of a plain scene.");
        return build;
    }

    // The program's screen, read on a visible line of every frame: the scroll the LCD draws with and the tilemap
    // columns it shows, against the world's tiles and the cells the test took or changed.
    private sealed class Screen
    {
        private readonly int width;
        private readonly GameBoyRomBuildResult build;
        private readonly GameBoyTestCpu cpu;
        private readonly Dictionary<string, ushort> variables;
        private readonly byte[][] rows;
        private readonly Dictionary<(int Column, int Row), byte> replaced = [];

        public Screen(GameBoyRomBuildResult build, int width)
        {
            this.build = build;
            this.width = width;
            cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
            variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);
            var entries = build.Report.ReadOnlyDataPlan.Entries;
            rows = Enumerable.Range(0, Rows)
                .Select(row => entries.Single(entry => entry.Label == GameBoyReadOnlyDataPlan.MapRowLabel(row)).Bytes.ToArray())
                .ToArray();
            for (var column = 0; column + 32 < width; column++)
            {
                Assert.True(
                    Enumerable.Range(0, Rows).Any(row => rows[row][column] != rows[row][column + 32]),
                    $"World columns {column} and {column + 32} show the same tiles: the test could not see one in the other's place.");
            }

            cpu.RunUntilIoRegisterWrites(0xFF43, 2, 50_000_000);
        }

        public void Rest(int x, string context)
        {
            SetWord("cameraX", x);
            for (var frame = 0; frame < 30; frame++)
            {
                NextFrame($"{context}, frame {frame}");
            }

            Assert.True(CameraX == x, $"{context}: the camera is at {CameraX}, not {x}.");
        }

        // Moves the camera to x, checking the screen on every frame, then rests there; answers how far it moved each
        // frame until it arrived.
        public List<int> Run(int x, string context)
        {
            SetWord("cameraX", x);
            var deltas = new List<int>();
            var before = CameraX;
            for (var frame = 0; frame < 400 && CameraX != x; frame++)
            {
                NextFrame($"{context}, frame {frame}");
                deltas.Add(Math.Abs(CameraX - before));
                before = CameraX;
            }

            Assert.True(CameraX == x, $"{context}: the camera stopped at {CameraX}, not {x}.");
            Rest(x, $"{context}, at rest");
            return deltas;
        }

        public int X => CameraX;


        public void Set(string name, byte value) => cpu.SetWram(variables[name], value);

        // Whether a frame scrolled down goes unchecked: below its 18 rows the world shows the tilemap's spare row.
        public bool SkipsScrolledFrames { get; init; }

        public int ScrolledFrames { get; private set; }

        // How many times Steer turned the camera while columns waited to be committed.
        public int TurnsWithQueuedColumns { get; private set; }

        // Heads the camera for x for some frames, checking the screen on every one.
        public void Steer(int x, int frames, string context)
        {
            TurnsWithQueuedColumns += cpu.Wram(build.RamAddress("camera.PendingStreamKind")) != 0 ? 1 : 0;
            SetWord("cameraX", x);
            for (var frame = 0; frame < frames; frame++)
            {
                NextFrame($"{context}, frame {frame}");
            }
        }

        public void Collect(int column, string context)
        {
            var taken = Word("taken");
            Act("collect", column, CoinRow);
            Assert.True(Word("taken") == taken + 1, $"{context}: Scene.Collect took no coin at column {column}.");
            Settle(column, CoinRow, Sky, "collect");
        }

        public void Change(int column, int row, string context)
        {
            var changes = cpu.Wram(variables["changes"]);
            Act("change", column, row);
            Assert.True(cpu.Wram(variables["changes"]) == changes + 1, $"{context}: Scene.SetTile changed no cell at column {column}.");
            Settle(column, row, rows[DustRow][DustColumn], "change");
        }

        // The world's sky, which a collected coin leaves.
        private byte Sky => rows[7][0];

        // The program acts after it applies the camera, and the frame wait after writes the cell when the screen shows
        // it: the frame on which it acts still shows the old tile.
        private void Act(string flag, int column, int row)
        {
            SetWord("cellX", column * 8);
            SetWord("cellY", row * 8);
            cpu.SetWram(variables[flag], 1);
            NextFrame($"the frame of the {flag} at column {column}");
        }

        private void Settle(int column, int row, byte tile, string action)
        {
            replaced[(column, row)] = tile;
            NextFrame($"after the {action} at column {column}");
        }

        private int CameraX => cpu.Wram(build.RamAddress("camera.XLow")) | cpu.Wram(build.RamAddress("camera.XHigh")) << 8;

        private int Word(string name) => (short)(cpu.Wram(variables[name]) | cpu.Wram((ushort)(variables[name] + 1)) << 8);

        private void SetWord(string name, int value)
        {
            cpu.SetWram(variables[name], (byte)value);
            cpu.SetWram((ushort)(variables[name] + 1), (byte)(value >> 8));
        }

        // Runs to a visible line of the next frame and checks what the LCD draws there. The program applies the camera
        // first after the frame wait, as Camera.Apply asks, then walks it: the scroll the frame wait writes shows the
        // camera of two walks before, at most 32 pixels from the camera now.
        private void NextFrame(string context)
        {
            cpu.RunUntilLy(VisibleLine + 1);
            cpu.RunUntilLy(VisibleLine);
            Assert.Equal(0, cpu.ResetCount);
            Assert.True(SkipsScrolledFrames || cpu.IoRegister(0xFF42) == 0, $"{context}: the camera scrolled down.");
            var unsafeWrites = cpu.VramWrites.Where(write => write.Unsafe).Take(4).ToArray();
            Assert.True(unsafeWrites.Length == 0, $"{context}: VRAM was written while the LCD drew: {string.Join(", ", unsafeWrites.Select(write => $"${write.Address:X4} on line {write.Ly}"))}.");
            if (SkipsScrolledFrames && cpu.IoRegister(0xFF42) != 0)
            {
                ScrolledFrames++;
                return;
            }

            var scroll = cpu.IoRegister(0xFF43);
            var lag = (sbyte)(byte)(CameraX - scroll);
            var shown = CameraX - lag;
            var columns = (shown & 7) == 0 ? 20 : 21;
            for (var offset = 0; offset < columns; offset++)
            {
                var column = (shown >> 3) + offset;
                for (var row = 0; row < Rows; row++)
                {
                    var expected = replaced.TryGetValue((column, row), out var tile) ? tile : rows[row][column];
                    var actual = cpu.Vram((ushort)(0x9800 + row * 32 + column % 32));
                    Assert.True(
                        actual == expected,
                        $"{context}: with the scroll at x {shown}, scene column {column} (screen column {offset} of {columns}) shows tile {actual} on row {row}, not {expected}.");
                }
            }
        }
    }
}
