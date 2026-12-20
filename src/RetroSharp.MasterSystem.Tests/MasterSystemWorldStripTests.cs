namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.Core;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Scene.Strip on Master System and Game Gear: the world-strip corridor, drawn 208 pixels wide,
/// fills the columns the screen shows with both walls and its floor, the right wall pixel for pixel
/// as authored, scrolls up one pixel per frame over several periods, and the ship stays between the
/// walls it finds from the viewport. The Master System blanks its leftmost column while the camera
/// scrolls, so the corridor starts past it; the Game Gear's window blanks none.
/// </summary>
[LongRunning]
public sealed class MasterSystemWorldStripTests
{
    private const ushort SatY = 0x3F00;
    private const ushort SatXPattern = 0x3F80;
    // The Game Gear's LCD shows the VDP picture from X 48.
    private const int GameGearWindowX = 48;

    [Theory]
    [InlineData(false, 256, 192, 8)]
    [InlineData(true, 160, 144, 0)]
    public void Corridor_spans_the_screen_and_scrolls_without_end_with_the_ship_between_its_walls(bool gameGear, int width, int height, int left)
    {
        var samplePath = TestRepository.File(WorldStripScreen.Sample);
        var directory = Path.GetDirectoryName(samplePath)!;
        var machine = new MasterSystemTestMachine(
            MasterSystemRomCompiler.CompileSource(
                File.ReadAllText(samplePath),
                directory,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
                profile: gameGear ? MasterSystemProfile.GameGear : MasterSystemProfile.MasterSystem),
            gameGear);
        var screen = new WorldStripScreen(Path.Combine(directory, "assets", "backgrounds", "corridor.png"), width, left);
        // Long enough for the ship to fly to the right wall and back.
        var frames = 2 * (screen.ShipRight - screen.ShipLeft) + 40;

        machine.RunFrames(20);
        int? top = null;
        var moves = 0;
        var shipXs = new HashSet<int>();
        for (var frame = 0; frame < frames; frame++)
        {
            machine.RunFrame();
            var pixels = machine.ScreenPixels();
            Assert.Equal(width * height, pixels.Length);
            // The ship's rows show the sprite over the corridor.
            var next = screen.Match(
                (x, y) => pixels[y * width + x],
                height,
                y => y is < WorldStripScreen.ShipScreenY - 1 or > WorldStripScreen.ShipScreenY + WorldStripScreen.ShipSize,
                top,
                $"frame {frame}");
            if (top is { } previous && next != previous)
            {
                Assert.True(next == (previous + WorldStripScreen.Height - 1) % WorldStripScreen.Height, $"frame {frame}: the corridor moved from {previous} to {next}.");
                moves++;
            }

            top = next;
            var shipX = ShipX(machine) - (gameGear ? GameGearWindowX : 0);
            Assert.InRange(shipX, screen.ShipLeft, screen.ShipRight);
            shipXs.Add(shipX);
        }

        Assert.True(moves >= frames - 4, $"The corridor only moved {moves} times in {frames} frames.");
        Assert.Contains(screen.ShipLeft, shipXs);
        Assert.Contains(screen.ShipRight, shipXs);
    }

    [Fact]
    public void Strip_width_error_on_a_target_variant_points_to_the_call_and_notes_the_variant_image()
    {
        var directory = Directory.CreateTempSubdirectory("sms-world-strip-").FullName;
        try
        {
            var variantPath = Path.Combine(directory, "strip.sms.png");
            File.WriteAllBytes(variantPath, TestPng.EncodeRgba(210, 16, new byte[210 * 16 * 4]));
            const string call = """Scene.Strip("strip.png", border: 16, fill: 8)""";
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
                () => MasterSystemRomCompiler.CompileSource(
                    source,
                    directory,
                    sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                    sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
                    profile: MasterSystemProfile.MasterSystem),
                DiagnosticCodes.ResourceContentInvalid,
                call);
            Assert.Equal("Scene.Strip image 'strip.sms.png' must be a multiple of 8 pixels wide, not 210.", error.Message);
            var note = Assert.Single(error.Diagnostics[0].Notes);
            Assert.True(note.Location.IsWholeFile);
            Assert.Equal(Path.GetFullPath(variantPath), note.Location.Document!.Path);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Strip_that_does_not_fit_the_target_visible_columns_points_to_the_call()
    {
        var directory = Directory.CreateTempSubdirectory("gg-world-strip-").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(directory, "strip.png"), TestPng.EncodeRgba(208, 16, new byte[208 * 16 * 4]));
            const string call = """Scene.Strip("strip.png", border: 80, fill: 8)""";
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
                () => MasterSystemRomCompiler.CompileSource(
                    source,
                    directory,
                    sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                    sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()),
                    profile: MasterSystemProfile.GameGear),
                DiagnosticCodes.SdkOperationTarget,
                call);
            Assert.Equal("Target 'gg' shows 20 columns, too few for the Scene.Strip borders of 'strip.png' and one fill (21 columns).", error.Message);
            Assert.Empty(error.Diagnostics[0].Notes);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // The ship is the only sprite the VDP shows: the entries before the end marker.
    private static int ShipX(MasterSystemTestMachine machine)
    {
        var ys = machine.Vram(SatY, 64);
        var count = Array.IndexOf(ys, (byte)0xD0) is var end and >= 0 ? end : 64;
        var shown = Enumerable.Range(0, count).Where(index => ys[index] < 0xC0).ToArray();
        var xPattern = machine.Vram(SatXPattern, 128);
        return xPattern[Assert.Single(shown) * 2];
    }
}
