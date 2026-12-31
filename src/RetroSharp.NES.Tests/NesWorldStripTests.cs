namespace RetroSharp.NES.Tests;

using RetroSharp.Core;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Scene.Strip on NES: the world-strip corridor, drawn 208 pixels wide, fills the 256-pixel screen
/// with both walls and its floor, the right wall pixel for pixel as authored, scrolls up one pixel
/// per frame over several periods of the four-screen nametables, and the ship stays between the
/// walls it finds from the viewport.
/// </summary>
[LongRunning]
public sealed class NesWorldStripTests
{
    private const int ScreenWidth = 256;
    private const int ScreenHeight = 240;
    // Long enough for the ship to fly to the right wall and back, 216 pixels each way.
    private const int Frames = 6 * WorldStripScreen.Height;

    [Fact]
    public void Corridor_spans_the_screen_and_scrolls_without_end_with_the_ship_between_its_walls()
    {
        var samplePath = TestRepository.File(WorldStripScreen.Sample);
        var directory = Path.GetDirectoryName(samplePath)!;
        var rom = ExplicitPortable2DTestHost.Nes.CompileSource(File.ReadAllText(samplePath), directory);
        var cpu = new NesTestCpu(rom);
        var screen = new WorldStripScreen(Path.Combine(directory, "assets", "backgrounds", "corridor.png"), ScreenWidth, left: 0);

        cpu.RunFrames(8);
        int? top = null;
        var moves = 0;
        var shipXs = new HashSet<int>();
        for (var frame = 0; frame < Frames; frame++)
        {
            // Mid-picture the frame's scroll and nametables are in place.
            cpu.RunFrames(cpu.PhysicalFrames + 1);
            cpu.RunUntilScanline(120);
            Assert.True((cpu.PpuMask & 0x02) != 0, $"frame {frame}: the PPU hides the leftmost background column, so Viewport.Left would not be 0.");
            var next = screen.Match((x, y) => cpu.BackgroundColor(x, y), ScreenHeight, _ => true, top, $"frame {frame}");
            if (top is { } previous && next != previous)
            {
                Assert.True(next == (previous + WorldStripScreen.Height - 1) % WorldStripScreen.Height, $"frame {frame}: the corridor moved from {previous} to {next}.");
                moves++;
            }

            top = next;
            var shipX = ShipX(cpu);
            Assert.InRange(shipX, screen.ShipLeft, screen.ShipRight);
            shipXs.Add(shipX);
        }

        Assert.True(moves >= Frames - 4, $"The corridor only moved {moves} times in {Frames} frames.");
        Assert.Contains(screen.ShipLeft, shipXs);
        Assert.Contains(screen.ShipRight, shipXs);
    }

    [Fact]
    public void Strip_whose_height_does_not_divide_the_four_screen_rows_is_reported()
    {
        var samplePath = TestRepository.File(WorldStripScreen.Sample);
        var source = File.ReadAllText(samplePath)
            .Replace("\"assets/backgrounds/corridor.png\"", "\"corridor-56.png\"", StringComparison.Ordinal);
        var directory = TestTemp.NewDirectory("world-strip").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(directory, "assets", "sprites"));
            File.Copy(Path.Combine(Path.GetDirectoryName(samplePath)!, "assets", "sprites", "ship.png"), Path.Combine(directory, "assets", "sprites", "ship.png"));
            var corridor = File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(samplePath)!, "assets", "backgrounds", "corridor.png"));
            File.WriteAllBytes(Path.Combine(directory, "corridor-56.png"), CropHeight(corridor, 56));

            var error = DiagnosticAssert.ThrowsAt(() => ExplicitPortable2DTestHost.Nes.CompileSource(source, directory),
                DiagnosticCodes.SdkOperationTarget, "Scene.Strip(\"corridor-56.png\", border: Corridor.Wall, fill: Corridor.Floor)");
            Assert.Contains("its 7 rows do not divide the 60 rows of the four-screen nametables", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(208, 84, DiagnosticCodes.ResourceContentInvalid, "Scene.Strip image 'bad.png' must be a positive multiple of 8 pixels tall, not 84.")]
    [InlineData(208, 256 * 8, DiagnosticCodes.ResourceLimitExceeded, "Scene.Strip image 'bad.png' is 256 rows tall; a scene repeats vertically only up to 255 rows.")]
    public void Strip_image_dimension_errors_point_to_the_call_and_note_the_image(int width, int height, string code, string message)
    {
        var directory = TestTemp.NewDirectory("nes-world-strip").FullName;
        try
        {
            var imagePath = Path.Combine(directory, "bad.png");
            File.WriteAllBytes(imagePath, TestPng.EncodeRgba(width, height, new byte[width * height * 4]));
            const string call = """Scene.Strip("bad.png", border: 16, fill: 8)""";
            var source = $$"""
                import RetroSharp.Portable2D;
                void Main()
                {
                    Video.Init();
                    {{call}};
                    while (true) { Video.WaitVBlank(); }
                }
                """;

            var error = DiagnosticAssert.ThrowsAt(
                () => ExplicitPortable2DTestHost.Nes.CompileSource(source, directory),
                code,
                call);
            Assert.Equal(message, error.Message);
            var note = Assert.Single(error.Diagnostics[0].Notes);
            Assert.True(note.Location.IsWholeFile);
            Assert.Equal(Path.GetFullPath(imagePath), note.Location.Document!.Path);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // The ship is the only sprite the shadow OAM shows.
    private static int ShipX(NesTestCpu cpu) =>
        Enumerable.Range(0, 64)
            .Where(index => cpu.Ram((ushort)(0x0200 + index * 4)) < 0xEF)
            .Select(index => (int)cpu.Ram((ushort)(0x0200 + index * 4 + 3)))
            .Single();

    // The image's top rows as a new PNG, re-encoded through the RGBA decoder.
    private static byte[] CropHeight(byte[] png, int height)
    {
        var path = Path.Combine(TestTemp.NewDirectory("cropped-image").FullName, "image.png");
        try
        {
            File.WriteAllBytes(path, png);
            var image = Core.Imaging.PngImage.Read(path);
            return TestPng.EncodeRgba(image.Width, height, image.RgbaPixels.AsSpan(0, image.Width * height * 4).ToArray());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
