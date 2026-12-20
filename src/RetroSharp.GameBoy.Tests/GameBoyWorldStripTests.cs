namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Core;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// Scene.Strip on Game Boy: the world-strip corridor, drawn 208 pixels wide, fills the 160-pixel
/// screen with both walls and its floor, the right wall pixel for pixel as authored, scrolls up one
/// pixel per frame over several periods, and the ship stays between the walls it finds from the
/// viewport.
/// </summary>
[LongRunning]
public sealed class GameBoyWorldStripTests
{
    private const int ScreenWidth = 160;
    private const int ScreenHeight = 144;
    private const int Frames = 3 * WorldStripScreen.Height + 20;

    [Fact]
    public void Corridor_spans_the_screen_and_scrolls_without_end_with_the_ship_between_its_walls()
    {
        var samplePath = TestRepository.File(WorldStripScreen.Sample);
        var directory = Path.GetDirectoryName(samplePath)!;
        var rom = GameBoyRomCompiler.CompileSource(File.ReadAllText(samplePath), directory);
        var cpu = new GameBoyTestCpu(rom) { CycleAccurateLy = true };
        var screen = new WorldStripScreen(Path.Combine(directory, "assets", "backgrounds", "corridor.png"), ScreenWidth, left: 0);

        cpu.RunFrames(4);
        int? top = null;
        var moves = 0;
        var shipXs = new HashSet<int>();
        for (var frame = 0; frame < Frames; frame++)
        {
            // Mid-picture the frame's scroll and tile map are in place.
            cpu.RunPhysicalFrame();
            cpu.RunUntilLy(100);
            var next = screen.Match((x, y) => cpu.BackgroundShade(x, y), ScreenHeight, _ => true, top, $"frame {frame}");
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

    [Theory]
    [InlineData("border: Corridor.Wall", "border: 12", DiagnosticCodes.SdkArgumentOutOfRange, false, "Scene.Strip border of 'corridor.png' must be a multiple of 8 pixels, not 12.")]
    [InlineData("fill: Corridor.Floor", "fill: 136", DiagnosticCodes.SdkOperationTarget, false, "Target 'gb' shows 20 columns, too few for the Scene.Strip borders of 'corridor.png' and one fill (21 columns).")]
    [InlineData("fill: Corridor.Floor", "fill: Corridor.Floor, end: 200", DiagnosticCodes.SdkArgumentOutOfRange, true, "Scene.Strip slices of 'corridor.png' take 224 pixels, but the image is 208 pixels wide.")]
    public void Strip_reports_what_it_cannot_compose(string authored, string replacement, string code, bool hasImageNote, string diagnostic)
    {
        var samplePath = TestRepository.File(WorldStripScreen.Sample);
        var directory = Path.GetDirectoryName(samplePath)!;
        var source = File.ReadAllText(samplePath);
        Assert.Contains(authored, source, StringComparison.Ordinal);
        source = source.Replace(authored, replacement, StringComparison.Ordinal);
        var call = """Scene.Strip("assets/backgrounds/corridor.png", border: Corridor.Wall, fill: Corridor.Floor)""".Replace(authored, replacement, StringComparison.Ordinal);

        var error = DiagnosticAssert.ThrowsAt(
            () => GameBoyRomCompiler.CompileSource(source, directory),
            code,
            call);
        Assert.Contains(diagnostic, error.Message, StringComparison.Ordinal);
        if (hasImageNote)
        {
            var note = Assert.Single(error.Diagnostics[0].Notes);
            Assert.True(note.Location.IsWholeFile);
            Assert.Equal(Path.GetFullPath(Path.Combine(directory, "assets", "backgrounds", "corridor.png")), note.Location.Document!.Path);
        }
        else
        {
            Assert.Empty(error.Diagnostics[0].Notes);
        }
    }

    // The ship is the only sprite the shadow OAM shows.
    private static int ShipX(GameBoyTestCpu cpu) =>
        Enumerable.Range(0, 40)
            .Where(index => cpu.Wram((ushort)(GameBoyRuntimeMemoryLayout.Sprites.OamShadowStart + index * 4)) != 0)
            .Select(index => cpu.Wram((ushort)(GameBoyRuntimeMemoryLayout.Sprites.OamShadowStart + index * 4 + 1)) - 8)
            .Single();
}
