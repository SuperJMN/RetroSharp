namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Scene.RepeatVertically on Master System: the repeat-vscroll strip, 10 rows tall, scrolls one pixel
/// per frame over several periods without a seam, a pause or a redraw, and the ship drawn in world
/// space at a fixed screen height shows its flipped pattern exactly while the strip's rock is under it.
/// </summary>
[LongRunning]
public sealed class MasterSystemRepeatingWorldTests
{
    private const int StripWidth = 8;
    private const int StripHeight = 10;
    // The camera X the strip starts at, which shows it centred on the screen's 32 columns.
    private const int StartX = -(32 - StripWidth) / 2 * 8;
    private const int ShipWorldX = 24;
    private const int ShipScreenY = 72;
    private const int ShipSize = 8;
    private const int Frames = 5 * StripHeight * 8 + 40;
    private const int ScrollLines = MasterSystemSampleObservation.NameTableRows * 8;
    private const ushort SatY = 0x3F00;
    private const ushort SatXPattern = 0x3F80;
    private const ushort NameTable = MasterSystemSampleObservation.NameTable;

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void Repeating_strip_scrolls_every_frame_without_seam_or_redraw_and_ship_queries_follow_the_rows(int step)
    {
        var samplePath = TestRepository.Path("samples/repeat-vscroll/repeat.rcs");
        var source = File.ReadAllText(samplePath);
        Assert.Contains("cameraY -= 1;", source, StringComparison.Ordinal);
        source = source.Replace("cameraY -= 1;", step < 0 ? "cameraY -= 1;" : "cameraY += 1;", StringComparison.Ordinal);
        var (tiles, flags) = StripOf(source);
        var machine = new MasterSystemTestMachine(MasterSystemRomCompiler.CompileSource(
            source,
            Path.GetDirectoryName(samplePath),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create())));

        // The camera Y the screen shows, from 0 at boot: register 9 holds it modulo the name table's lines, and it
        // moves at most a camera step a frame.
        var shownY = 0;
        int Advance()
        {
            var before = machine.VdpRegister(9);
            machine.RunFrame();
            var moved = Modulo(machine.VdpRegister(9) - before + (ScrollLines / 2), ScrollLines) - (ScrollLines / 2);
            shownY += moved;
            return moved;
        }

        for (var frame = 0; frame < 20; frame++)
        {
            Advance();
        }

        var patterns = new Dictionary<bool, byte>();
        for (var frame = 0; frame < Frames; frame++)
        {
            var moved = Advance();
            Assert.True(moved == step, $"frame {frame}: the screen moved {moved} lines to camera Y {shownY}, not one pixel ({step}).");
            var nameTableWrites = machine.LastFrameVramWrites.Count(write => write.Address is >= NameTable and < NameTable + 32 * 28 * 2);
            Assert.True(nameTableWrites <= 32 * 2, $"frame {frame}: {nameTableWrites} name table writes, more than one row.");

            // The frame wait wrote the scroll and the row of the camera the previous frame applied, with the ship it
            // drew (#1571): the SAT the VDP shows was copied in this VBlank from that ship.
            AssertVisibleRows(machine, tiles, shownY, $"frame {frame}");
            AssertShip(machine, flags, shownY, patterns, $"frame {frame}");
        }

        Assert.Equal([false, true], patterns.Keys.Order());
        Assert.NotEqual(patterns[false], patterns[true]);
        Assert.Equal(0, machine.ResetCount);
    }

    [Theory]
    [InlineData("        cameraY -= 1;", "        cameraY -= 1;\n        i16 bottom = Camera.VerticalScrollMax();", "no Camera.VerticalScrollMax()")]
    public void Repeating_world_reports_what_it_cannot_do(string authored, string replacement, string diagnostic)
    {
        var samplePath = TestRepository.Path("samples/repeat-vscroll/repeat.rcs");
        var source = File.ReadAllText(samplePath);
        Assert.Contains(authored, source, StringComparison.Ordinal);
        source = source.Replace(authored, replacement, StringComparison.Ordinal);

        var error = Assert.ThrowsAny<Exception>(() => MasterSystemRomCompiler.CompileSource(
            source,
            Path.GetDirectoryName(samplePath),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create())));
        Assert.Contains(diagnostic, error.Message, StringComparison.Ordinal);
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
        var samplePath = TestRepository.Path("samples/repeat-vscroll/repeat.rcs");
        var source = File.ReadAllText(samplePath);
        Assert.Contains("    Scene.RepeatVertically();", source, StringComparison.Ordinal);
        source = source.Replace("    Scene.RepeatVertically();", $"    Scene.RepeatVertically();\n    {init};", StringComparison.Ordinal);
        return MasterSystemRomCompiler.CompileSource(
            source,
            Path.GetDirectoryName(samplePath),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
    }

    private static void AssertVisibleRows(MasterSystemTestMachine machine, int[,] tiles, int shownY, string label)
    {
        var verticalScroll = machine.VdpRegister(9);
        // The strip is narrower than the screen, so the camera stands at its centred start, which the program never moves
        // across (#3524), and which the name table's image holds (#3631): register 8 stays at 0, and name table column c
        // shows the strip's column c less the start's.
        Assert.Equal(0, machine.VdpRegister(8));
        var nameTable = machine.Vram(NameTable, 32 * MasterSystemSampleObservation.NameTableRows * 2);
        var mismatches = new List<string>();
        foreach (var (px, py) in MasterSystemSampleObservation.ScreenSamples())
        {
            var entry = ((((py + verticalScroll) % ScrollLines) >> 3) * 32 + (px >> 3)) * 2;
            var worldRow = Modulo(FloorDivide(shownY + py, 8), StripHeight);
            var worldColumn = FloorDivide(px + StartX, 8);
            // The blank tile shows on either side of the strip's columns (#3330).
            var expected = worldColumn is >= 0 and < StripWidth ? tiles[worldRow, worldColumn] : 0;
            if (nameTable[entry] != expected)
            {
                mismatches.Add($"screen ({px},{py}) scene row {worldRow}: expected {expected}, got {nameTable[entry]}");
            }
        }

        Assert.True(mismatches.Count == 0, $"{label} camera Y {shownY}: {string.Join("; ", mismatches.Take(6))}");
    }

    // The ship is the only sprite: Sprite.DrawWorld keeps it at its screen height whatever the
    // camera word, and it shows its flipped pattern while Camera.AabbOverlaps finds the rock under it.
    private static void AssertShip(MasterSystemTestMachine machine, bool[,] flags, int cameraY, Dictionary<bool, byte> patterns, string label)
    {
        Assert.Equal(ShipScreenY - 1, machine.Vram(SatY, 1)[0]);
        var pattern = machine.Vram(SatXPattern + 1, 1)[0];
        var overRock = false;
        for (var y = cameraY + ShipScreenY; y < cameraY + ShipScreenY + ShipSize; y++)
        {
            for (var x = ShipWorldX; x < ShipWorldX + ShipSize; x++)
            {
                overRock |= flags[Modulo(FloorDivide(y, 8), StripHeight), x / 8 % StripWidth];
            }
        }

        if (!patterns.TryAdd(overRock, pattern))
        {
            Assert.True(patterns[overRock] == pattern, $"{label} camera Y {cameraY}: rock under the ship {overRock}, pattern {pattern}, expected {patterns[overRock]}.");
        }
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
