namespace RetroSharp.GameBoy.Tests;

using System.Text;
using RetroSharp.GameBoy;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.Z80Family;
using Xunit;

/// <summary>
/// The unpacked Game Boy camera streams the edges a scroll queued (two at most per axis) when the
/// program applies the camera, and those still queued first in the next frame wait. However late in
/// the vertical blank that commit starts, no tile may reach VRAM while the LCD draws, and no queued
/// edge may be lost: an edge that no longer fits waits for a later vertical blank. Two full-height
/// columns fit one vertical blank, so a camera that walks two columns every frame writes them in one.
/// The packed camera of a Tiled world commits one edge an Apply, and its entry into the vertical
/// blank admits it only while the edge still ends inside it.
/// </summary>
public sealed class GameBoyCameraCommitVBlankTests
{
    private const int MapWidth = 40;
    private const int MapHeight = 40;
    private const int ColumnRows = 19;
    // The line the frame wait's commit starts on by (#1329, #3677): from it, the vertical blank
    // holds two full-height columns (#1338).
    private const int CommitStartLine = 146;
    // A map wider than 255 columns streams rows from a 16-bit logical column (#1339).
    private const int WideMapWidth = 300;
    private const int WideMapHeight = 22;

    private static readonly Lazy<GameBoyRomBuildResult> Diagonal = new(() => Compile("Camera.SetPosition(cameraX, cameraY);", MapHeight));
    private static readonly Lazy<GameBoyRomBuildResult> Horizontal = new(() => Compile("Camera.SetPosition(cameraX, 0);", 32));
    private static readonly Lazy<GameBoyRomBuildResult> Vertical = new(() => Compile("Camera.SetPosition(0, cameraY);", MapHeight));
    // Two one-axis placements share one edge queue for columns and rows.
    private static readonly Lazy<GameBoyRomBuildResult> SeparateAxes = new(() => Compile("Camera.SetX(cameraX); Camera.SetY(cameraY);", MapHeight));
    private static readonly Lazy<GameBoyRomBuildResult> WideDiagonal = new(() => Compile("Camera.SetPosition(cameraX, cameraY);", WideMapHeight, mapWidth: WideMapWidth, mapHeight: WideMapHeight));
    private static readonly Lazy<GameBoyRomBuildResult> DiagonalWithoutFrameWaits = new(() => Compile("Camera.SetPosition(cameraX, cameraY);", MapHeight, waitsFrames: false));
    private static readonly Lazy<GameBoyRomBuildResult> PackedHorizontal = new(() => CompilePackedWalk("Camera.SetPosition(cameraX, 0);", 18));
    private static readonly Lazy<GameBoyRomBuildResult> PackedDiagonal = new(() => CompilePackedWalk("Camera.SetPosition(cameraX, cameraY);", 30));

    public enum Walk
    {
        Horizontal,
        Vertical,
        Diagonal,
        SeparateAxes,
        // A walk crosses one column, then, in the same frame, rows low in the world, past its 32nd: the
        // rows wait for the queue the two axes share instead of joining that column in it.
        SeparateAxesOneColumnThenRows,
        // The screen's left edge past column 255 at the map's right end: the 21st tile of every
        // row wraps to source column 0.
        WideMapRowsAtTheRightEnd,
        // Near the map's left end, more than 255 source tiles lie before the row's source wrap, and
        // their count's low byte is shorter than a row.
        WideMapRowsAtTheLeftEnd,
        // Back at the map's left end, the cursor of the column a step left reveals wraps from source
        // column 0 back to the map's last one, past 255, and the next walk back reads the map from it.
        WideMapAtTheLeftEnd,
        // From far above the world to below its last row: the rows outside it are the blank tile
        // across the tilemap, and a column writes only the rows it shares with the world (#3640).
        DiagonalPastTheWorld,
        // A program that never waits for a frame: the camera application waits for the vertical blank itself and
        // is the only one that commits (#1807).
        DiagonalWithoutFrameWaits,
    }

    // The camera walks up to two tiles a frame on each axis. It first walks to a far place with
    // the program walking and applying it right after the frame wait, where two columns fit one commit.
    // Then it walks back and forth between two places while, every other frame, the test holds the
    // first commit that finds an edge queued, the frame wait's or the camera application's, until a
    // point of the vertical blank from the line it starts on after the frame wait to its last line, or
    // a visible line, so it leaves edges queued for the next walk to meet.
    // No tile reaches VRAM while the LCD draws, and the screen shows the world each time the camera
    // comes to rest. A row of a map wider than 255 columns once cost more than a whole vertical
    // blank (#1339).
    [Theory]
    [InlineData(Walk.Horizontal)]
    [InlineData(Walk.Vertical)]
    [InlineData(Walk.Diagonal)]
    [InlineData(Walk.SeparateAxes)]
    [InlineData(Walk.SeparateAxesOneColumnThenRows)]
    [InlineData(Walk.WideMapRowsAtTheRightEnd)]
    [InlineData(Walk.WideMapRowsAtTheLeftEnd)]
    [InlineData(Walk.WideMapAtTheLeftEnd)]
    [InlineData(Walk.DiagonalPastTheWorld)]
    [InlineData(Walk.DiagonalWithoutFrameWaits)]
    public void A_camera_walking_two_tiles_a_frame_shows_every_edge_it_reveals_however_late_it_commits(Walk walk)
    {
        var (build, mapWidth, mapHeight) = walk switch
        {
            Walk.Horizontal => (Horizontal.Value, MapWidth, MapHeight),
            Walk.Vertical => (Vertical.Value, MapWidth, MapHeight),
            Walk.SeparateAxes or Walk.SeparateAxesOneColumnThenRows => (SeparateAxes.Value, MapWidth, MapHeight),
            Walk.Diagonal or Walk.DiagonalPastTheWorld => (Diagonal.Value, MapWidth, MapHeight),
            Walk.DiagonalWithoutFrameWaits => (DiagonalWithoutFrameWaits.Value, MapWidth, MapHeight),
            _ => (WideDiagonal.Value, WideMapWidth, WideMapHeight),
        };
        // The far edges of the world, and where the walk back ends: the camera stops on whole tiles.
        (int X, int Y)[] places = walk switch
        {
            Walk.Horizontal => [((MapWidth - 20) * 8, 0), (0, 0)],
            Walk.Vertical => [(0, (MapHeight - 18) * 8), (0, 0)],
            Walk.SeparateAxesOneColumnThenRows => [(8, (MapHeight - 18) * 8), (0, (MapHeight - 22) * 8)],
            Walk.WideMapRowsAtTheRightEnd => [((WideMapWidth - 20) * 8, (WideMapHeight - 18) * 8), ((WideMapWidth - 20) * 8, 0)],
            Walk.WideMapRowsAtTheLeftEnd => [(240, (WideMapHeight - 18) * 8), (240, 0)],
            Walk.WideMapAtTheLeftEnd => [(160, (WideMapHeight - 18) * 8), (0, 0)],
            Walk.DiagonalPastTheWorld => [((MapWidth - 20) * 8, -200), (0, (MapHeight - 18) * 8 + 40)],
            _ => [((MapWidth - 20) * 8, (MapHeight - 18) * 8), (0, 0)],
        };
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };
        // Three points of each line from the one the commit starts on after the frame wait to the last
        // of the vertical blank, and one of a visible line.
        const int frameCycles = 154 * 456;
        var starts = Enumerable.Range(0, (154 - CommitStartLine) * 3)
            .Select(point => (CommitStartLine + point / 3) * 456 + point % 3 * 152)
            .Append(60 * 456)
            .ToArray();
        var commit = build.Report.CodeSymbols.Single(symbol => symbol.Name == Portable2DGameBoyCamera.CommitLabel).Address;
        var held = 0;
        var hold = false;
        cpu.OnStep = step =>
        {
            if (!hold || step.ProgramCounter != commit || !(ColumnQueued() || RowQueued()))
            {
                return;
            }

            cpu.Idle(((starts[held++ % starts.Length] - step.Cycle % frameCycles) % frameCycles + frameCycles) % frameCycles);
            hold = false;
        };
        cpu.RunUntilIoRegisterWrites(0xFF43, 2, 50_000_000);
        cpu.RunPhysicalFrame();
        AssertScreenShowsTheWorld(cpu, 0, 0, mapWidth, mapHeight, $"{walk} at the start");

        var leg = 0;
        var pairedColumns = false;
        var walkMetAQueuedEdge = false;
        SetTarget(places[0]);
        for (var frame = 0; frame < 1000 && !(held >= 2 * starts.Length && leg % 2 == 0); frame++)
        {
            if (Rests(places[leg % 2]))
            {
                AssertScreenShowsTheWorld(cpu, places[leg % 2].X, places[leg % 2].Y, mapWidth, mapHeight, $"{walk}, leg {leg + 1}");
                leg++;
                SetTarget(places[leg % 2]);
            }

            // Every other frame once the camera first comes to rest.
            hold = leg > 0 && frame % 2 == 0;
            var writes = cpu.VramWrites.Count;
            cpu.RunPhysicalFrame();
            pairedColumns |= leg == 0 && cpu.VramWrites.Skip(writes).Where(write => write.Address >= 0x9800)
                .GroupBy(write => write.Address % 32).Count(column => column.Count() >= ColumnRows) >= 2;
            // An edge still queued with two tiles left to walk: the next walk fills the queue.
            walkMetAQueuedEdge |= ColumnQueued() && Math.Abs(Word(cpu, variables["cameraX"].Address) - Word(cpu, build.RamAddress("camera.XLow"))) >= 16;
            walkMetAQueuedEdge |= RowQueued() && Math.Abs(Word(cpu, variables["cameraY"].Address) - Word(cpu, build.RamAddress("camera.YLow"))) >= 16;
        }

        Assert.True(held >= 2 * starts.Length && leg % 2 == 0, $"{walk}: the camera walked {leg} legs and did not come back to rest after {held} held commits: it stands at ({Word(cpu, build.RamAddress("camera.XLow"))}, {Word(cpu, build.RamAddress("camera.YLow"))}).");
        Assert.True(walkMetAQueuedEdge, $"{walk}: no walk started with an edge still queued; the test no longer exercises a full queue.");
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        // Two columns fit the vertical blank from the line the commit starts on after the frame wait,
        // so a horizontal or diagonal camera walked right after it writes two whole columns in a frame.
        Assert.True(
            walk is not (Walk.Horizontal or Walk.Diagonal) || pairedColumns,
            $"{walk}: the camera applied right after each frame wait never wrote two whole columns in one frame.");

        void SetTarget((int X, int Y) place)
        {
            SetWord(cpu, variables["cameraX"].Address, place.X);
            SetWord(cpu, variables["cameraY"].Address, place.Y);
        }

        bool Rests((int X, int Y) place) =>
            Word(cpu, build.RamAddress("camera.XLow")) == place.X && Word(cpu, build.RamAddress("camera.YLow")) == place.Y && !ColumnQueued() && !RowQueued();

        bool ColumnQueued() =>
            cpu.Wram(build.RamAddress("camera.PendingDiagonalColumnKind")) != 0 || cpu.Wram(build.RamAddress("camera.PendingStreamKind")) == 1;

        bool RowQueued() =>
            cpu.Wram(build.RamAddress("camera.PendingDiagonalRowKind")) != 0 || cpu.Wram(build.RamAddress("camera.PendingStreamKind")) == 2;
    }

    // Over a map wider than 255 columns, a camera walking right two columns a frame queues columns 255 and 256 together,
    // whose source columns differ in their high byte. The test holds the commit that finds that pair until a line of the
    // vertical blank where only the first fits: column 256 moves to the front of the queue with its high byte, and the
    // screen shows the world when the camera comes to rest past it (#2127).
    [Fact]
    public void A_column_deferred_across_column_256_streams_its_own_source_column()
    {
        // The line from which a column of the wide map fits the vertical blank and a second does not.
        const int OneColumnLine = 149;
        const int restX = 248 * 8;
        var build = WideDiagonal.Value;
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };
        const int frameCycles = 154 * 456;
        var commit = build.Report.CodeSymbols.Single(symbol => symbol.Name == Portable2DGameBoyCamera.CommitLabel).Address;
        var pairHeld = false;
        var deferred = false;
        var nextCommits = 0;
        cpu.OnStep = step =>
        {
            if (step.ProgramCounter != commit || cpu.Wram(build.RamAddress("camera.PendingDiagonalColumnKind")) == 0)
            {
                return;
            }

            if (pairHeld)
            {
                deferred |= nextCommits++ == 0 && cpu.Wram(build.RamAddress("camera.PendingDiagonalColumnCount")) == 1 && QueuedColumn(first: true).Low == 0;
                return;
            }

            if (cpu.Wram(build.RamAddress("camera.PendingDiagonalColumnCount")) == 2 && QueuedColumn(first: true) == (255, 0) && QueuedColumn(first: false) == (0, 1))
            {
                cpu.Idle(((OneColumnLine * 456 - step.Cycle % frameCycles) % frameCycles + frameCycles) % frameCycles);
                pairHeld = true;
            }
        };
        cpu.RunUntilIoRegisterWrites(0xFF43, 2, 50_000_000);
        SetWord(cpu, variables["cameraX"].Address, restX);
        for (var frame = 0; frame < 300 && !(Word(cpu, build.RamAddress("camera.XLow")) == restX && cpu.Wram(build.RamAddress("camera.PendingDiagonalColumnKind")) == 0); frame++)
        {
            cpu.RunPhysicalFrame();
        }

        Assert.True(pairHeld, "The camera never queued columns 255 and 256 together; the test no longer crosses the high byte in one pair.");
        Assert.True(deferred, "The held commit did not leave column 256 alone at the front of the queue; the test no longer defers it.");
        Assert.Equal((restX, 0), (Word(cpu, build.RamAddress("camera.XLow")), Word(cpu, build.RamAddress("camera.YLow"))));
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        AssertScreenShowsTheWorld(cpu, restX, 0, WideMapWidth, WideMapHeight, "Past column 256");

        (int Low, int High) QueuedColumn(bool first) => first
            ? (cpu.Wram(build.RamAddress("camera.PendingDiagonalColumnSource")), cpu.Wram(build.RamAddress("camera.PendingDiagonalColumnSourceHigh")))
            : (cpu.Wram(build.RamAddress("camera.PendingDiagonalColumnSecondSource")), cpu.Wram(build.RamAddress("camera.PendingDiagonalColumnSecondSourceHigh")));
    }

    // A camera walking diagonally to a far stop at its full step has a column and a row to commit on most frames: a
    // vertical blank writes the column or the row, the column first when both wait and the row that waited on the
    // next, while a column crossing on the row's turn waits at its edge, so the scroll the screen shows walks on both
    // axes and shows the world on every frame (#1791).
    [Fact]
    public void A_camera_walking_diagonally_at_its_full_step_walks_both_axes()
    {
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            DiagonalCameraWalkProgram.Source(),
            Directory.GetCurrentDirectory(),
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };
        var cameras = new List<(int X, int Y)>();
        for (var frame = 0; frame < 300; frame++)
        {
            cpu.RunPhysicalFrame();
            if (GameBoyShownCamera.LcdOn(cpu))
            {
                var shown = GameBoyShownCamera.Read(cpu, build, $"Frame {frame}");
                AssertScreenShowsTheWorld(cpu, shown.X, shown.Y, DiagonalCameraWalkProgram.Width, DiagonalCameraWalkProgram.Height, $"Frame {frame}");
                cameras.Add(shown);
            }
        }

        DiagonalCameraWalkProgram.AssertBothAxesWalk(cameras, "Game Boy");
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        Assert.Equal(0, cpu.ResetCount);
    }

    // A camera low in the world streams columns whose lower rows lie past the tilemap's 32nd row:
    // they wrap to its top rows, and the screen shows the world.
    [Fact]
    public void Columns_streamed_past_the_tilemap_bottom_wrap_to_its_top()
    {
        var build = Diagonal.Value;
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };
        cpu.RunUntilIoRegisterWrites(0xFF43, 2, 50_000_000);
        cpu.RunPhysicalFrame();
        const int targetY = (MapHeight - 18) * 8;
        const int targetX = (MapWidth - 20) * 8;
        SetWord(cpu, variables["cameraY"].Address, targetY);
        RunUntilRest(0, targetY);
        var topRow = cpu.Wram(build.RamAddress("camera.TopBackgroundRow"));
        Assert.True(
            topRow + ColumnRows > 32,
            $"The camera rests with tilemap row {topRow} on top: its columns no longer wrap past the tilemap bottom.");

        SetWord(cpu, variables["cameraX"].Address, targetX);
        RunUntilRest(targetX, targetY);
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        AssertScreenShowsTheWorld(cpu, targetX, targetY, MapWidth, MapHeight, "At the bottom right");

        void RunUntilRest(int x, int y)
        {
            for (var frame = 0; frame < 120 && !(Word(cpu, build.RamAddress("camera.XLow")) == x && Word(cpu, build.RamAddress("camera.YLow")) == y && Idle()); frame++)
            {
                cpu.RunPhysicalFrame();
            }

            Assert.True(Word(cpu, build.RamAddress("camera.XLow")) == x && Word(cpu, build.RamAddress("camera.YLow")) == y && Idle(), $"The camera did not come to rest at ({x}, {y}).");
        }

        bool Idle() =>
            cpu.Wram(build.RamAddress("camera.PendingDiagonalColumnKind")) == 0 && cpu.Wram(build.RamAddress("camera.PendingDiagonalRowKind")) == 0;
    }

    // A world four rows tall streams columns of four rows, and the columns it streams show the world. The camera starts
    // above it, centred (#3636), and its rows stream as it comes down to the world's top (#3651).
    [Fact]
    public void A_short_world_streams_columns_of_its_own_height()
    {
        const int rows = 4;
        var build = Compile("Camera.SetPosition(cameraX, 0);", rows, mapHeight: rows);
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };
        cpu.RunUntilIoRegisterWrites(0xFF43, 2, 50_000_000);
        const int targetX = (MapWidth - 20) * 8;
        SetWord(cpu, variables["cameraX"].Address, targetX);
        for (var frame = 0; frame < 60 && !((Word(cpu, build.RamAddress("camera.XLow")), Word(cpu, build.RamAddress("camera.YLow"))) == (targetX, 0) && Idle()); frame++)
        {
            cpu.RunPhysicalFrame();
        }

        Assert.Equal((targetX, 0), (Word(cpu, build.RamAddress("camera.XLow")), Word(cpu, build.RamAddress("camera.YLow"))));
        Assert.True(Idle(), "An edge is still queued.");
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        AssertScreenShowsTheWorld(cpu, targetX, 0, MapWidth, rows, "The short scene");

        bool Idle() =>
            cpu.Wram(build.RamAddress("camera.PendingDiagonalColumnKind")) == 0 && cpu.Wram(build.RamAddress("camera.PendingDiagonalRowKind")) == 0;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void When_camera_apply_is_the_frame_wait_it_completes_after_the_scroll_and_edges_are_visible(bool packed)
    {
        var build = packed ? PackedHorizontal.Value : Compile("cameraX += 8; Camera.SetPosition(cameraX, 0);", 32, waitsFrames: false);
        var cpu = new GameBoyTestCpu(build.Rom) { Marks = build.Report.CodeMarks, CycleAccurateLy = true };
        cpu.RunUntilVBlankWaitCompletions(1); // boot
        for (var frame = 1; frame <= 8; frame++)
        {
            cpu.RunUntilVBlankWaitCompletions(frame + 1);
            Assert.Equal(8 * frame, cpu.IoRegister(0xFF43));
            var writes = cpu.VramWrites.Count;
            cpu.RunUntilLy(0);
            Assert.Equal(writes, cpu.VramWrites.Count);
        }
    }

    // The packed camera walks a Tiled world 312 columns wide a tile a frame, so every Apply
    // commits an edge. Each time its commit reads LY to enter the vertical blank, the test makes that
    // read fall on the last cycle of a line, from the frame wait's line to past the window in which a
    // commit starts in the vertical blank it finds: a diagonal commit, which also publishes the scroll
    // in a program without frame waits, once wrote its last tiles on line 0 from line 147 (#1512).
    // No tile reaches VRAM while the LCD draws, and a commit read on the line it starts on after the
    // frame wait still writes its edge in that vertical blank.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_packed_camera_commit_read_at_the_end_of_any_vertical_blank_line_writes_no_tile_while_the_lcd_draws(bool diagonal)
    {
        const int frameCycles = 154 * 456;
        int[] readLines = [144, 145, CommitStartLine, 147, 148];
        var build = (diagonal ? PackedDiagonal : PackedHorizontal).Value;
        var entries = build.Report.CodeSymbols
            .Where(symbol => symbol.Name.StartsWith(GameBoyRomBuilder.CommitAdmissionLabel, StringComparison.Ordinal))
            .Select(symbol => symbol.Address)
            .ToHashSet();
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };
        cpu.RunUntilIoRegisterWrites(0xFF43, 2, 50_000_000);
        var reads = new List<(long Cycle, int Line)>();
        cpu.OnStep = step =>
        {
            if (!entries.Contains(step.ProgramCounter))
            {
                return;
            }

            // LDH A,(LY) reads LY at its end, 12 cycles on.
            var line = readLines[reads.Count % readLines.Length];
            var read = (line + 1) * 456L - 1;
            cpu.Idle(((read - 12 - step.Cycle % frameCycles) % frameCycles + frameCycles) % frameCycles);
            reads.Add((cpu.Cycles + 12, line));
        };
        while (reads.Count < 1500)
        {
            cpu.StepInstruction();
        }

        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        var tilemapWrites = cpu.VramWrites.Where(write => write.Address >= 0x9800).Select(write => write.Cycles).ToArray();
        var admitted = reads.Where(read => tilemapWrites.Any(cycle => cycle > read.Cycle && cycle < (read.Cycle / frameCycles + 1) * frameCycles))
            .Select(read => read.Line)
            .ToHashSet();
        Assert.True(
            admitted.Contains(CommitStartLine),
            $"Commits read on lines {string.Join(", ", admitted.Order())} wrote their edge in that vertical blank; one read on line {CommitStartLine} waited for the next.");
    }

    private static GameBoyRomBuildResult CompilePackedWalk(string setPosition, int cameraHeight)
    {
        var source = $$"""
            void Main()
            {
                Video.Init();
                Scene.Load("assets/maps/stage1.tmx");
                Camera.Init(312, 10, {{cameraHeight}});
                i16 cameraX = 0;
                i16 cameraY = 0;
                u8 back = 0;
                while (true)
                {
                    if (back == 0) { cameraX += 8; cameraY += 4; if (cameraX >= 2200) { back = 1; } }
                    else { cameraX -= 8; cameraY -= 4; if (cameraX <= 8) { back = 0; } }
                    if (cameraY > 96) { cameraY = 96; }
                    if (cameraY < 0) { cameraY = 0; }
                    {{setPosition}}
                    Camera.Apply();
                }
            }
            """;
        return ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            DiagonalScrollCadenceFixture.Directory,
            sdkLibraryImports: [Portable2DTestLibrary.Import],
            programCapacity: Z80FamilyProgramCapacity.Cartridge);
    }

    // The unpacked camera walks between 25 and 19 rows above the world, so every row it commits lies outside it and is
    // the blank tile across the tilemap row (#3640). Each time a commit reads LY to check its room in the vertical
    // blank, the test makes that read fall on the last cycle of line 150, 151 or 152: no tile reaches VRAM while the LCD
    // draws, and a blank row read on line 151 still writes in that vertical blank.
    [Fact]
    public void A_blank_row_commit_read_at_the_end_of_a_late_vertical_blank_line_writes_no_tile_while_the_lcd_draws()
    {
        const int frameCycles = 154 * 456;
        const int blankRowLine = 151;
        int[] readLines = [150, blankRowLine, 152];
        int[] stops = [-200, -152];
        var build = Vertical.Value;
        var variables = build.Report.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        // EmitRequireVBlankRoom's LDH A,(LY), SUB n, CP n and JP NC lie just before each room label.
        var guards = build.Report.CodeSymbols
            .Where(symbol => symbol.Name.StartsWith("transfer_vblank_room", StringComparison.Ordinal))
            .Select(symbol => symbol.Address - 9)
            .ToHashSet();
        var cpu = new GameBoyTestCpu(build.Rom)
        {
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };
        cpu.RunUntilIoRegisterWrites(0xFF43, 2, 50_000_000);
        var target = stops[0];
        SetWord(cpu, variables["cameraY"].Address, target);
        var reads = new List<(long Cycle, int Line)>();
        cpu.OnStep = step =>
        {
            if (!guards.Contains(step.ProgramCounter))
            {
                return;
            }

            // LDH A,(LY) reads LY at its end, 12 cycles on.
            var line = readLines[reads.Count % readLines.Length];
            var read = (line + 1) * 456L - 1;
            cpu.Idle(((read - 12 - step.Cycle % frameCycles) % frameCycles + frameCycles) % frameCycles);
            reads.Add((cpu.Cycles + 12, line));
            if (Word(cpu, build.RamAddress("camera.YLow")) == target)
            {
                target = target == stops[0] ? stops[1] : stops[0];
                SetWord(cpu, variables["cameraY"].Address, target);
            }
        };
        var lastCycle = cpu.Cycles + 2000L * frameCycles;
        while (reads.Count < 600 && cpu.Cycles < lastCycle)
        {
            cpu.StepInstruction();
        }

        Assert.True(reads.Count == 600, $"Only {reads.Count} guard reads in 2000 frames: the test no longer finds EmitRequireVBlankRoom's LY read 9 bytes before its label.");
        Assert.DoesNotContain(cpu.VramWrites, write => write.Unsafe);
        var tilemapWrites = cpu.VramWrites.Where(write => write.Address >= 0x9800).Select(write => write.Cycles).ToArray();
        var admitted = reads.Where(read => tilemapWrites.Any(cycle => cycle > read.Cycle && cycle < (read.Cycle / frameCycles + 1) * frameCycles))
            .Select(read => read.Line)
            .ToHashSet();
        Assert.True(
            admitted.Contains(blankRowLine),
            $"Commits read on lines {string.Join(", ", admitted.Order())} wrote their row in that vertical blank; none read on line {blankRowLine} did.");
    }

    private static int Word(GameBoyTestCpu cpu, ushort low) => (short)(cpu.Wram(low) | cpu.Wram((ushort)(low + 1)) << 8);

    private static void SetWord(GameBoyTestCpu cpu, ushort low, int value)
    {
        cpu.SetWram(low, (byte)value);
        cpu.SetWram((ushort)(low + 1), (byte)(value >> 8));
    }

    // Each world tile under a screen whose top left is (x, y) lies at its column and row modulo
    // the 32x32 tilemap, and a row above or below the world shows the blank tile.
    private static void AssertScreenShowsTheWorld(GameBoyTestCpu cpu, int x, int y, int mapWidth, int mapHeight, string context, int rows = 18)
    {
        // A camera between two tile edges shows part of one more row or column.
        for (var row = y >> 3; row < (y >> 3) + rows + ((y & 7) == 0 ? 0 : 1); row++)
        {
            for (var column = x / 8; column < x / 8 + 20 + (x % 8 == 0 ? 0 : 1); column++)
            {
                var shown = cpu.Vram((ushort)(0x9800 + (row % 32 + 32) % 32 * 32 + column % 32));
                var expected = row < 0 || row >= mapHeight ? Blank : Tile(column % mapWidth, row);
                Assert.True(shown == expected, $"{context}: scene tile ({column}, {row}) on the screen shows {shown}, not {expected}.");
            }
        }
    }

    // The tile a row outside the world shows.
    private const byte Blank = 0;

    // Two different columns, or two different rows, differ in every tile.
    private static byte Tile(int column, int row) => (byte)DiagonalCameraWalkProgram.Tile(column, row);

    private static GameBoyRomBuildResult Compile(
        string setPosition,
        int cameraHeight,
        int mapWidth = MapWidth,
        int mapHeight = MapHeight,
        bool waitsFrames = true)
    {
        var source = new StringBuilder();
        source.AppendLine("void Main() {");
        source.AppendLine("    Video.Init();");
        for (var column = 0; column < mapWidth; column++)
        {
            source.Append("    Scene.Column(").Append(column);
            for (var row = 0; row < mapHeight; row++)
            {
                source.Append(", ").Append(Tile(column, row));
            }

            source.AppendLine(");");
        }

        source.AppendLine($"    Scene.Map({mapWidth}, 0, {mapHeight});");
        source.AppendLine($"    Camera.Init({mapWidth}, 0, {cameraHeight});");
        source.AppendLine("    i16 cameraX = 0;");
        source.AppendLine("    i16 cameraY = 0;");
        source.AppendLine("    while (true) {");
        if (waitsFrames)
        {
            source.AppendLine("        Video.WaitVBlank();");
        }

        // The camera walks right after the frame wait, if any, and then applies: the edges the walk queues commit in
        // that vertical blank as far as it holds them, and the rest first in the next frame wait (#3677).
        source.AppendLine("        " + setPosition);
        source.AppendLine("        Camera.Apply();");
        source.AppendLine("    }");
        source.AppendLine("}");
        return ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source.ToString(),
            Directory.GetCurrentDirectory(),
            sdkLibraryImports: [Portable2DTestLibrary.Import]);
    }
}
