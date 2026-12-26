namespace RetroSharp.GameBoy.Tests;

using System.Text;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The Game Boy camera runtime as a player sees it: the scroll registers follow the camera, and the
/// tiles of the world rows and columns the camera shows are on the background tilemap, however the
/// camera got there. Each program runs on the test CPU with LY following the cycles and VRAM writes
/// refused outside the vertical blank, and the test moves the camera through the program's
/// variables. The worlds start below the top of the tilemap and are wider or taller than it, so a
/// streamed column or row replaces a tile that a stale one would leave wrong.
/// </summary>
public sealed class GameBoySdkCameraRuntimeLoweringTests
{
    private const ushort Scy = 0xFF42;
    private const ushort Scx = 0xFF43;
    private const byte MidPicture = 72;

    // 48 rows: walking down past row 32 overwrites the world's first rows on the tilemap. Its band of 4
    // rows is shorter than the screen, whose rows below the band the camera streams all the same (#1788), with the
    // empty tile below the world. It is as wide as the screen, so the camera starts at X 0 (#3603).
    private static readonly WorldShape Tall = new(Width: 20, Height: 48, TopRow: 11, CameraRows: 4);

    // 64 columns: the camera placed at x 260 shows columns 32 to 53 over the tilemap's first ones, and
    // stays inside the world.
    private static readonly WorldShape Placed = new(Width: 64, Height: 4, TopRow: 11, CameraRows: 4);

    private static readonly Lazy<GameBoyRomBuildResult> HorizontalCamera = new(() => Compile(Placed, """
        Camera.SetPosition(cameraX, 0);
        Camera.Apply();
        """));

    // Camera.SetPosition picks its direction from the whole 16-bit coordinate: from x 200 to 260
    // the low byte drops from 200 to 4 while the camera has to go right, and from 260 to 100 the
    // low byte rises while it has to go left. A request for the current position leaves the
    // screen as it is.
    [Fact]
    public void Camera_set_position_reaches_each_requested_x_and_shows_the_world_there()
    {
        var session = new CameraSession(HorizontalCamera.Value, Placed);
        session.AssertShowsTheWorld(cameraX: 0, cameraY: 0, "after Camera.Init");

        foreach (var x in new[] { 200, 260, 100 })
        {
            session.MoveTo("cameraX", x);
            session.AssertShowsTheWorld(cameraX: x, cameraY: 0, $"after Camera.SetPosition({x}, 0)");
        }

        // The frames after it arrives write the columns ahead of it, then nothing.
        session.Frames(8);
        var writes = session.Cpu.VramWrites.Count;
        session.Frames(4);
        Assert.True(session.Cpu.VramWrites.Count == writes, "A camera asked to stay where it is wrote to VRAM.");
        session.AssertShowsTheWorld(cameraX: 100, cameraY: 0, "after asking for the current position");
    }

    // A camera that never moves shows its scene from any bank: it streams no edge, so its build asks for no routine that
    // copies one (#262).
    [Theory]
    [InlineData("Camera.Apply();")]
    [InlineData("Camera.SetPosition(0, 0); Camera.Apply();")]
    public void A_camera_that_never_moves_shows_a_scene_whose_map_is_in_a_switchable_bank(string frame)
    {
        var session = new CameraSession(Compile(Placed, frame, banked: true), Placed);

        session.Frames(8);

        session.AssertShowsTheWorld(cameraX: 0, cameraY: 0, "with a still camera");
        Assert.Equal(0, session.Cpu.ResetCount);
    }

    // Down to y 240 the camera streams the rows below its window over the world's first rows; up
    // through y 264 and back to 0 it streams them back above, from the fixed bank or a switchable one
    // (#262). From 240 to 264 the low byte drops while the camera has to go down. It checks the screen
    // on every frame of the walk (#1898).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Camera_set_position_streams_the_rows_it_reveals_going_down_and_up(bool banked)
    {
        var session = new CameraSession(Compile(Tall, """
            Camera.SetPosition(0, cameraY);
            Camera.Apply();
            """, banked), Tall);
        session.AssertShowsTheWorld(cameraX: 0, cameraY: 0, "after Camera.Init");

        foreach (var y in new[] { 8, 240, 264, 0 })
        {
            session.MoveTo("cameraY", y);
            session.AssertShowsTheWorld(cameraX: 0, cameraY: y, $"after Camera.SetPosition(0, {y})");
        }
    }

    // A band of rows shorter than the tilemap's 32 over a world of 24, whether the world starts at row 0 or lower (the
    // band's top is the world's first background row): each column the camera streams covers every row the screen
    // shows, the world's rows below the band and the empty tile above and below the world among them, on every frame of
    // a walk to the world's corners (#1800, #1900).
    [Theory]
    [InlineData(0, 10)]
    [InlineData(8, 24)]
    [InlineData(10, 22)]
    public void A_camera_walking_sideways_over_a_short_band_shows_every_row_of_the_screen(int topRow, int cameraRows)
    {
        var shape = new WorldShape(Width: 40, Height: 24, TopRow: topRow, CameraRows: cameraRows);
        var session = new CameraSession(Compile(shape, """
            Camera.SetPosition(cameraX, cameraY);
            Camera.Apply();
            """), shape);

        session.MoveTo("cameraX", 160);
        session.MoveTo("cameraY", 48);
        session.MoveTo("cameraX", 0);
        session.MoveTo("cameraX", 160);
        session.MoveTo("cameraY", 0);
        Assert.Equal(0, session.Cpu.ResetCount);
    }

    // A world tile that differs from the tiles beside it and from the tile 32 columns or rows away.
    private static byte Tile(int column, int row) => (byte)((column * 7 + row * 3) % 251 + 1);

    private static ushort TilemapAddress(int column, int row) => (ushort)(0x9800 + row * 32 + column);

    private static GameBoyRomBuildResult Compile(WorldShape shape, string frame, bool banked = false)
    {
        var source = new StringBuilder();
        source.AppendLine("void Main() {");
        source.AppendLine("    Video.Init();");
        for (var column = 0; column < shape.Width; column++)
        {
            source.Append("    Scene.Column(").Append(column);
            for (var row = 0; row < shape.Height; row++)
            {
                source.Append(", ").Append(Tile(column, row));
            }

            source.AppendLine(");");
        }

        source.AppendLine($"    Scene.Map({shape.Width}, {shape.TopRow}, {shape.Height});");
        source.AppendLine($"    Camera.Init({shape.Width}, {shape.TopRow}, {shape.CameraRows});");
        source.AppendLine("    i16 cameraX = 0;");
        source.AppendLine("    i16 cameraY = 0;");
        source.AppendLine("    u8 ready = 1;");
        source.AppendLine("    while (true) {");
        source.AppendLine("        Video.WaitVBlank();");
        source.AppendLine(frame);
        source.AppendLine("    }");
        source.AppendLine("}");
        if (!banked)
        {
            return ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source.ToString());
        }

        var build = GameBoyBankCrossing.Compile(source.ToString(), GameBoyBankCrossing.DataBanks);
        GameBoyBankCrossing.AssertDataBankedApartFromProgram(build, "read-only:map_data");
        return build;
    }

    /// <summary>
    /// Map columns of <see cref="Height"/> tiles, drawn from tilemap row <see cref="TopRow"/>, and a
    /// camera that shows <see cref="CameraRows"/> of their rows, or the whole screen of a world taller
    /// than the tilemap, which streams rows.
    /// </summary>
    private sealed record WorldShape(int Width, int Height, int TopRow, int CameraRows)
    {
        // The screen's 18 rows, and past a whole tile the partial one below them.
        public static int ShownRows(int cameraY) => cameraY % 8 == 0 ? 18 : 19;

        // The tile the camera's window shows at a world cell: rows above the band and below a world that the tilemap
        // holds whole, and columns right of a world narrower than the screen (#3523), show the empty tile.
        public byte Shown(int column, int row) => row < 0 || (Height <= 32 && row >= Height) || column >= Width ? (byte)0 : Tile(column, row % Height);
    }

    private sealed class CameraSession
    {
        private readonly GameBoyRomBuildResult build;
        private readonly IReadOnlyDictionary<string, int> addresses;
        private readonly WorldShape shape;
        private readonly Dictionary<string, int> positions = new(StringComparer.Ordinal);

        public CameraSession(GameBoyRomBuildResult build, WorldShape shape)
        {
            this.build = build;
            this.shape = shape;
            addresses = build.Report.UserVariables.ToDictionary(variable => variable.Name, variable => (int)variable.Address, StringComparer.Ordinal);
            Cpu = new GameBoyTestCpu(build.Rom) { CycleAccurateLy = true, EnforceVblankVramWrites = true };
            Cpu.RunUntilWramEquals((ushort)addresses["ready"], 1);
            Frames(2);
        }

        public GameBoyTestCpu Cpu { get; }

        public void Set(string name, int value)
        {
            Cpu.SetWram((ushort)addresses[name], (byte)value);
            if (name.StartsWith("camera", StringComparison.Ordinal))
            {
                Cpu.SetWram((ushort)(addresses[name] + 1), (byte)(value >> 8));
            }
        }

        public void Frames(int count)
        {
            for (var frame = 0; frame < count; frame++)
            {
                Cpu.RunPhysicalFrame();
            }
        }

        // Runs frames until the scroll registers have rested on the requested position for four
        // frames, checking in the middle of each picture that the screen shows the world: the camera
        // walks up to two tiles a frame, holding a crossing while its edge queue is full, and the
        // frames after it arrives commit its last edges. The walk must not lag: a player sees a
        // camera that trails its target.
        public void MoveTo(string coordinate, int value)
        {
            var distance = Math.Abs(value - positions.GetValueOrDefault(coordinate));
            Set(coordinate, value);
            var register = coordinate == "cameraX" ? Scx : Scy;
            var rested = 0;
            var frames = 0;
            for (; frames < 600 && rested < 4; frames++)
            {
                var before = Cpu.IoRegister(register);
                Cpu.RunPhysicalFrame();
                Cpu.RunUntilLy(MidPicture);
                var (shownX, shownY) = GameBoyShownCamera.Read(Cpu, build);
                AssertShowsTheWorld(shownX, shownY, $"frame {frames + 1} of the walk to {coordinate} {value}");

                rested = Cpu.IoRegister(register) == before && before == (byte)value ? rested + 1 : 0;
            }

            Assert.True(rested == 4, $"The camera did not come to rest on {coordinate} {value}.");

            // About four to eight pixels a frame today, edge commits included; a camera that walks
            // a pixel a frame takes about twice this budget.
            Assert.True(
                frames <= distance / 2 + 12,
                $"The camera took {frames} frames to walk {distance} pixels to {coordinate} {value}, more than two pixels a frame and twelve frames to settle.");
            positions[coordinate] = value;
        }

        // The scroll registers hold the camera's position, and the tilemap holds the world under the
        // camera's window: its 20 columns and, past a whole tile, the partial one, down the rows the
        // screen shows, with the empty tile below a world the tilemap holds whole.
        public void AssertShowsTheWorld(int cameraX, int cameraY, string context)
        {
            Assert.True(
                Cpu.IoRegister(Scx) == (byte)cameraX && Cpu.IoRegister(Scy) == (byte)cameraY,
                $"{context}: SCX, SCY are {Cpu.IoRegister(Scx)}, {Cpu.IoRegister(Scy)}, not {(byte)cameraX}, {(byte)cameraY}.");
            for (var row = cameraY / 8; row < cameraY / 8 + WorldShape.ShownRows(cameraY); row++)
            {
                for (var column = cameraX / 8; column < cameraX / 8 + (cameraX % 8 == 0 ? 20 : 21); column++)
                {
                    var expected = shape.Shown(column, row - shape.TopRow);
                    var shown = Cpu.Vram(TilemapAddress(column % 32, row % 32));
                    Assert.True(
                        shown == expected,
                        $"{context}, camera ({cameraX}, {cameraY}): scene tile ({column}, {row}) on the tilemap is {shown}, not {expected}.");
                }
            }

            var unsafeWrites = Cpu.VramWrites.Count(write => write.Unsafe);
            Assert.True(unsafeWrites == 0, $"{context}: {unsafeWrites} tilemap writes came while the LCD drew.");
        }
    }
}
