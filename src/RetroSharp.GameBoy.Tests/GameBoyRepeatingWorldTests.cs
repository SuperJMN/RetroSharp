namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestFixtures;
using Xunit;

/// <summary>
/// Scene.RepeatVertically on Game Boy: the repeat-vscroll strip, 10 rows tall and 8 columns wide, which the screen
/// shows once with the blank tile right of it (#3523), scrolls up one pixel
/// per frame over several periods without a seam, a pause or a redraw, and the ship drawn in world
/// space at a fixed screen height flips exactly while the strip's rock is under it.
/// </summary>
[LongRunning]
public sealed class GameBoyRepeatingWorldTests
{
    private const int StripWidth = 8;
    private const int StripHeight = 10;
    private const int StripLeft = 6; // the 8-column strip shows centred from screen column 6 (#3626)
    private const int ShipWorldX = 24;
    private const int ShipScreenY = 72;
    private const int ShipSize = 8;
    private const int Frames = 5 * StripHeight * 8 + 40;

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
        var rom = GameBoyRomCompiler.CompileSource(source, Path.GetDirectoryName(samplePath)!);
        var cpu = new GameBoyTestCpu(rom) { CycleAccurateLy = true };

        cpu.RunFrames(4);
        cpu.RunUntilLy(100);
        var previousScy = cpu.IoRegister(0xFF42);
        var shownY = (int)(sbyte)previousScy; // the camera starts at 0 and has moved a few pixels at most
        var moving = false;
        var steps = 0;
        var flipsSeen = new HashSet<bool>();
        for (var frame = 0; frame < Frames; frame++)
        {
            var writesBefore = cpu.VramWrites.Count;
            // Mid-picture the screen shows the camera and the ship drawn for it, which this frame's
            // wait published together (#1566), and the next camera step waits for VBlank.
            cpu.RunPhysicalFrame();
            cpu.RunUntilLy(100);
            var scy = cpu.IoRegister(0xFF42);
            var delta = (sbyte)(byte)(scy - previousScy);
            previousScy = scy;
            if (delta != 0)
            {
                moving = true;
            }

            if (moving)
            {
                Assert.True(delta == step, $"frame {frame}: SCY moved {delta}, not one pixel ({step}).");
                steps++;
            }

            shownY += delta;
            var mapWrites = cpu.VramWrites.Skip(writesBefore).Count(write => write.Address is >= 0x9800 and < 0x9C00);
            Assert.True(mapWrites <= 32, $"frame {frame}: {mapWrites} tilemap writes, more than one row.");
            AssertVisibleRows(cpu, tiles, shownY, $"frame {frame}");
            AssertShip(cpu, flags, shownY, flipsSeen, $"frame {frame}");
        }

        Assert.True(steps >= 4 * StripHeight * 8, $"The camera only moved {steps} pixels.");
        Assert.Equal([false, true], flipsSeen.Order());
    }

    // A scene repeats vertically by one declaration: Scene.RepeatVertically() or Scene.Strip, which composes a scene that
    // repeats. A second Scene.RepeatVertically() is refused at its call; beside a strip, the Scene.RepeatVertically() call
    // is, saying which declaration it repeats. A second strip is a second scene (SetupCallPositionTests).
    [Theory]
    [InlineData("samples/repeat-vscroll/repeat.rcs", "    Scene.RepeatVertically();", "    Scene.RepeatVertically();\n    Scene.RepeatVertically();", "Scene.RepeatVertically() is already declared.", "Scene.RepeatVertically()")]
    [InlineData("samples/world-strip/strip.rcs", "    Scene.Strip(", "    Scene.RepeatVertically();\n    Scene.Strip(", "Scene.Strip already repeats the scene vertically; remove Scene.RepeatVertically().", "Scene.RepeatVertically()")]
    [InlineData("samples/world-strip/strip.rcs", "fill: Corridor.Floor);", "fill: Corridor.Floor);\n    Scene.RepeatVertically();", "Scene.Strip already repeats the scene vertically; remove Scene.RepeatVertically().", "Scene.RepeatVertically()")]
    public void A_second_vertical_repeat_is_refused_at_its_call(string sample, string authored, string replacement, string message, string at)
    {
        var samplePath = TestRepository.File(sample);
        var source = File.ReadAllText(samplePath);
        Assert.Contains(authored, source, StringComparison.Ordinal);
        source = source.Replace(authored, replacement, StringComparison.Ordinal);

        var error = RetroSharp.TestSupport.DiagnosticAssert.ThrowsCode(
            () => GameBoyRomCompiler.CompileSource(source, Path.GetDirectoryName(samplePath)!),
            RetroSharp.Core.DiagnosticCodes.SdkOperationTarget);

        Assert.Equal(message, error.Message);
        Assert.Equal(source.LastIndexOf(at, StringComparison.Ordinal), error.Diagnostics[0].Location.Start);
    }

    // Over a repeating scene the camera shows the scene's rows from its top, so a Camera.Init that names another stream
    // row and height sets up the camera one that names the scene's own does.
    [Fact]
    public void A_repeating_worlds_camera_takes_the_scenes_rows_whatever_its_initialization_names()
    {
        var named = Rom("Camera.Init(Strip.Width, 2, 8)");

        Assert.Equal(Rom("Camera.Init(Strip.Width, Strip.StreamY, Strip.Height)"), named);
    }

    [Fact]
    public void A_repeating_world_has_no_vertical_scroll_limit()
    {
        var (source, directory) = Sample("        cameraY -= 1;", "        cameraY -= 1;\n        i16 bottom = Camera.VerticalScrollMax();");

        var error = Assert.Throws<InvalidOperationException>(() => GameBoyRomCompiler.CompileSource(source, directory));
        Assert.Contains("no Camera.VerticalScrollMax()", error.Message, StringComparison.Ordinal);
    }

    // The repeat-vscroll sample's ROM with the camera initialization init after the repeat's declaration.
    private static byte[] Rom(string init)
    {
        var (source, directory) = Sample("    Scene.RepeatVertically();", $"    Scene.RepeatVertically();\n    {init};");
        return GameBoyRomCompiler.CompileSource(source, directory);
    }

    // The repeat-vscroll sample with its authored line replaced, and its directory.
    private static (string Source, string Directory) Sample(string authored, string replacement)
    {
        var samplePath = TestRepository.File("samples/repeat-vscroll/repeat.rcs");
        var source = File.ReadAllText(samplePath);
        Assert.Contains(authored, source, StringComparison.Ordinal);
        return (source.Replace(authored, replacement, StringComparison.Ordinal), Path.GetDirectoryName(samplePath)!);
    }

    private static void AssertVisibleRows(GameBoyTestCpu cpu, int[,] tiles, int shownY, string label)
    {
        var scy = cpu.IoRegister(0xFF42);
        var mismatches = new List<string>();
        for (var screenRow = 0; screenRow < 19; screenRow++)
        {
            var worldRow = Modulo(FloorDivide(shownY + screenRow * 8, 8), StripHeight);
            var bufferRow = (scy / 8 + screenRow) % 32;
            for (var column = 0; column < 20; column++)
            {
                var expected = column - StripLeft is >= 0 and < StripWidth ? tiles[worldRow, column - StripLeft] : 0;
                var actual = cpu.Vram((ushort)(0x9800 + bufferRow * 32 + column));
                if (actual != expected)
                {
                    mismatches.Add($"screen ({column},{screenRow}) scene row {worldRow}: expected {expected}, got {actual}");
                }
            }
        }

        Assert.True(mismatches.Count == 0, $"{label} camera Y {shownY}: {string.Join("; ", mismatches.Take(6))}");
    }

    // The ship is the only sprite: Sprite.DrawWorld keeps it at its screen height whatever the
    // camera word, and it flips while Camera.AabbOverlaps finds the rock under it. It is read from
    // OAM, as the screen shows it with the camera SCY shows.
    private static void AssertShip(GameBoyTestCpu cpu, bool[,] flags, int shownY, HashSet<bool> flipsSeen, string label)
    {
        var sprite = Enumerable.Range(0, 40)
            .Select(index => (Y: cpu.Oam((ushort)(0xFE00 + index * 4)), Attributes: cpu.Oam((ushort)(0xFE00 + index * 4 + 3))))
            .Single(entry => entry.Y != 0);
        Assert.Equal(ShipScreenY + 16, sprite.Y);

        var overRock = OverRock(flags, shownY);
        var flipped = (sprite.Attributes & 0x20) != 0;
        Assert.True(overRock == flipped, $"{label} camera Y {shownY}: ship flipped {flipped}, rock under it {overRock}.");
        flipsSeen.Add(flipped);
    }

    private static bool OverRock(bool[,] flags, int shownY)
    {
        var top = shownY + ShipScreenY;
        var overRock = false;
        for (var y = top; y < top + ShipSize; y++)
        {
            for (var x = ShipWorldX; x < ShipWorldX + ShipSize; x++)
            {
                overRock |= flags[Modulo(FloorDivide(y, 8), StripHeight), x / 8];
            }
        }

        return overRock;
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
