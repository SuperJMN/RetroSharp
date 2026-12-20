namespace RetroSharp.NES.Tests;

using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Scene.RepeatVertically on NES: the repeat-vscroll strip, 10 rows tall, fills the four-screen
/// nametables six times over, and the camera scrolls it one pixel per frame over several periods
/// without a seam, a pause or a redraw while the ship drawn in world space at a fixed screen height
/// flips exactly while the strip's rock is under it.
/// </summary>
[LongRunning]
public sealed class NesRepeatingWorldTests
{
    private const int StripWidth = 8;

    // The screen column that shows the strip's first: half the 24 columns it leaves free of the screen's 32.
    private const int StripStart = 12;
    private const int StripHeight = 10;
    private const int ShipWorldX = 24;
    private const int ShipScreenY = 72;
    private const int ShipSize = 8;
    private const int Frames = 5 * StripHeight * 8 + 40;
    private const int ScrollHeight = 480;

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void Repeating_strip_scrolls_every_frame_without_seam_or_redraw_and_ship_queries_follow_the_rows(int step)
    {
        var samplePath = TestRepository.File("samples/repeat-vscroll/repeat.rcs");
        var source = File.ReadAllText(samplePath);
        Assert.Contains("cameraY -= 1;", source, StringComparison.Ordinal);
        source = source.Replace("cameraY -= 1;", step < 0 ? "cameraY -= 1;" : "cameraY += 1;", StringComparison.Ordinal);
        var (tiles, flags) = StripOf(source);
        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(source, Path.GetDirectoryName(samplePath)!);
        var cpu = new NesTestCpu(rom);

        // Mid-picture the screen shows the camera and the ship drawn for it, which this frame's
        // boundary published together (#1566), and the next camera step waits for VBlank.
        cpu.RunFrames(8);
        cpu.RunUntilScanline(120);
        var previousScroll = ScrollOf(cpu);
        var shownY = previousScroll > ScrollHeight / 2 ? previousScroll - ScrollHeight : previousScroll;
        var moving = false;
        var steps = 0;
        var flipsSeen = new HashSet<bool>();
        for (var frame = 0; frame < Frames; frame++)
        {
            var writesBefore = cpu.PpuWrites.Count;
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            cpu.RunUntilScanline(120);
            var scroll = ScrollOf(cpu);
            var delta = Modulo(scroll - previousScroll + ScrollHeight / 2, ScrollHeight) - ScrollHeight / 2;
            previousScroll = scroll;
            if (delta != 0)
            {
                moving = true;
            }

            if (moving)
            {
                Assert.True(delta == step, $"frame {frame}: the scroll moved {delta}, not one pixel ({step}).");
                steps++;
            }

            shownY += delta;
            var nametableWrites = cpu.PpuWrites.Skip(writesBefore).Count(write => write.Register == 0x2007);
            Assert.True(nametableWrites == 0, $"frame {frame}: {nametableWrites} VRAM writes; the four-screen nametables already hold the strip.");
            AssertVisibleRows(cpu, tiles, scroll, shownY, $"frame {frame}");
            AssertShip(cpu, flags, shownY, flipsSeen, $"frame {frame}");
        }

        Assert.True(steps >= 4 * StripHeight * 8, $"The camera only moved {steps} pixels.");
        Assert.Equal([false, true], flipsSeen.Order());
    }

    [Theory]
    [InlineData("const i16 Height = 10;", "const i16 Height = 7;", "do not divide the 60 rows of the four-screen nametables")]
    [InlineData("const i16 Width = 8;", "const i16 Width = 70;", "use at most 64 columns")]
    [InlineData("        cameraY -= 1;", "        cameraY -= 1;\n        i16 bottom = Camera.VerticalScrollMax();", "no Camera.VerticalScrollMax()")]
    public void Repeating_world_reports_what_it_cannot_do(string authored, string replacement, string diagnostic)
    {
        Assert.Contains(diagnostic, CompileSampleFailure((authored, replacement)), StringComparison.Ordinal);
    }

    // A repeating world wider than 32 columns whose camera only moves horizontally: no vertical movement gives it
    // the four-screen nametables, so only the pair's 32 columns stay resident (#2132).
    [Fact]
    public void A_repeating_world_wider_than_32_columns_with_a_horizontal_only_camera_fails_the_build()
    {
        var message = CompileSampleFailure(("const i16 Width = 8;", "const i16 Width = 40;"), ("Camera.SetY(cameraY);", "Camera.SetX(cameraY);"));
        Assert.Contains("use at most 32 columns (64 when the camera also moves vertically), or write the rows out", message, StringComparison.Ordinal);
    }

    // Over a repeating scene the camera shows the scene's rows from its top, so a Camera.Init that names another stream
    // row and height sets up the camera one that names the scene's own does.
    [Fact]
    public void A_repeating_worlds_camera_takes_the_scenes_rows_whatever_its_initialization_names()
    {
        var named = Rom("Camera.Init(Strip.Width, 2, 8)");

        Assert.Equal(Rom("Camera.Init(Strip.Width, Strip.StreamY, Strip.Height)"), named);
    }

    // The repeat-vscroll sample's ROM with the camera initialization init after the repeat's declaration.
    private static byte[] Rom(string init)
    {
        var samplePath = TestRepository.File("samples/repeat-vscroll/repeat.rcs");
        var source = File.ReadAllText(samplePath);
        Assert.Contains("    Scene.RepeatVertically();", source, StringComparison.Ordinal);
        source = source.Replace("    Scene.RepeatVertically();", $"    Scene.RepeatVertically();\n    {init};", StringComparison.Ordinal);
        return ExplicitPortable2DTestHost.Nes.CompileSource(source, Path.GetDirectoryName(samplePath)!);
    }

    private static string CompileSampleFailure(params (string Authored, string Replacement)[] edits)
    {
        var samplePath = TestRepository.File("samples/repeat-vscroll/repeat.rcs");
        var source = File.ReadAllText(samplePath);
        foreach (var (authored, replacement) in edits)
        {
            Assert.Contains(authored, source, StringComparison.Ordinal);
            source = source.Replace(authored, replacement, StringComparison.Ordinal);
        }

        return Assert.Throws<InvalidOperationException>(() => ExplicitPortable2DTestHost.Nes.CompileSource(source, Path.GetDirectoryName(samplePath)!)).Message;
    }

    // The scroll the PPU shows: the bottom nametable bit of PPUCTRL selects the lower 240 lines.
    private static int ScrollOf(NesTestCpu cpu) => ((cpu.PpuControl >> 1) & 1) * 240 + cpu.ScrollY;

    private static void AssertVisibleRows(NesTestCpu cpu, int[,] tiles, int scroll, int shownY, string label)
    {
        var mismatches = new List<string>();
        for (var screenRow = 0; screenRow < 31; screenRow++)
        {
            var worldRow = Modulo(FloorDivide(shownY + screenRow * 8, 8), StripHeight);
            var bufferRow = (scroll / 8 + screenRow) % 60;
            var rowAddress = 0x2000 + bufferRow / 30 * 0x800 + bufferRow % 30 * 32;
            for (var column = 0; column < 32; column++)
            {
                // The strip is narrower than the screen: it shows once, centred from StripStart, under a camera that
                // moves only vertically (#3611), and the blank tile shows beside it (#3522).
                var expected = column - StripStart is >= 0 and < StripWidth ? tiles[worldRow, column - StripStart] : 0;
                var actual = cpu.PpuVram((ushort)(rowAddress + column));
                if (actual != expected)
                {
                    mismatches.Add($"screen ({column},{screenRow}) scene row {worldRow}: expected {expected}, got {actual}");
                }
            }
        }

        Assert.True(mismatches.Count == 0, $"{label} camera Y {shownY} scroll {scroll}: {string.Join("; ", mismatches.Take(6))}");
    }

    // The ship is the only sprite: Sprite.DrawWorld keeps it at its screen height whatever the
    // camera word, and it flips while Camera.AabbOverlaps finds the rock under it. It is read from
    // OAM, as the screen shows it with the camera the scroll shows.
    private static void AssertShip(NesTestCpu cpu, bool[,] flags, int shownY, HashSet<bool> flipsSeen, string label)
    {
        var sprite = Enumerable.Range(0, 64)
            .Select(index => (Y: (int)cpu.Oam((byte)(index * 4)), Attributes: (int)cpu.Oam((byte)(index * 4 + 2))))
            .Single(entry => entry.Y < 0xEF);
        Assert.Equal(ShipScreenY - 1, sprite.Y);

        var overRock = false;
        for (var y = shownY + ShipScreenY; y < shownY + ShipScreenY + ShipSize; y++)
        {
            for (var x = ShipWorldX; x < ShipWorldX + ShipSize; x++)
            {
                overRock |= flags[Modulo(FloorDivide(y, 8), StripHeight), x / 8 % StripWidth];
            }
        }

        var flipped = (sprite.Attributes & 0x40) != 0;
        Assert.True(overRock == flipped, $"{label} camera Y {shownY}: ship flipped {flipped}, rock under it {overRock}.");
        flipsSeen.Add(flipped);
    }

    private static (int[,] Tiles, bool[,] Flags) StripOf(string source)
    {
        var tiles = new int[StripHeight, StripWidth];
        var flags = new bool[StripHeight, StripWidth];
        foreach (var line in source.Split('\n').Select(line => line.Trim()))
        {
            var isColumn = line.StartsWith("Scene.Column(", StringComparison.Ordinal);
            if (!isColumn && !line.StartsWith("Scene.Flags(", StringComparison.Ordinal))
            {
                continue;
            }

            var values = line[(line.IndexOf('(') + 1)..line.IndexOf(')')].Split(',').Select(value => int.Parse(value.Trim())).ToArray();
            for (var row = 0; row < StripHeight; row++)
            {
                if (isColumn)
                {
                    tiles[row, values[0]] = values[row + 1];
                }
                else
                {
                    flags[row, values[0]] = values[row + 1] != 0;
                }
            }
        }

        return (tiles, flags);
    }

    private static int FloorDivide(int value, int divisor) => (int)Math.Floor(value / (double)divisor);

    private static int Modulo(int value, int divisor) => ((value % divisor) + divisor) % divisor;
}
