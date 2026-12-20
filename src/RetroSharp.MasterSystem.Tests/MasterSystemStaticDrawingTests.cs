namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.FunctionalAcceptance;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

public sealed class MasterSystemStaticDrawingTests
{
    private const int BootFrames = 10;
    private const ushort NameTable = 0x3800;
    private const int VisibleColumns = 32;
    private const int VisibleRows = 24;

    // RGB222 colors the sample's Master System palette writes: black, orange, red, white.
    private static readonly byte[] SamplePalette = [0x00, 0x0B, 0x03, 0x3F];

    [Fact]
    public void Static_drawing_sample_draws_its_face_and_platform()
    {
        var machine = new MasterSystemTestMachine(CompileSample());
        machine.RunFrames(BootFrames);

        Assert.Equal(SamplePalette, machine.Cram(0, 4));
        Assert.Equal(1, NameTableTile(machine, 13, 7));  // face
        Assert.Equal(2, NameTableTile(machine, 14, 8));  // eye
        Assert.Equal(3, NameTableTile(machine, 15, 12)); // mouth
        Assert.Equal(5, NameTableTile(machine, 13, 15)); // platform edge
        Assert.Equal(4, NameTableTile(machine, 14, 15)); // platform
        Assert.Equal(0, NameTableTile(machine, 0, 0));
        Assert.Equal(0, machine.Vram(NameTable + 1, 1)[0]); // attributes: palette 0, no flip

        var pixels = machine.ScreenPixels();
        var width = machine.Vdp.Width;
        Assert.Equal(Rgb(0x0B), pixels[(7 * 8 * width) + (13 * 8)]);  // face pixel
        Assert.Equal(Rgb(0x3F), pixels[(12 * 8 * width) + (15 * 8)]); // mouth pixel
        Assert.Equal(Rgb(0x00), pixels[0]);                           // tile 0 in CRAM color 0
    }

    [Fact]
    public void Static_drawing_writes_video_memory_only_while_the_display_is_off()
    {
        var machine = new MasterSystemTestMachine(CompileSample());
        var wroteVram = false;
        for (var frame = 0; frame < BootFrames + 60; frame++)
        {
            var displayOnAtStart = machine.DisplayEnabled;
            machine.RunFrame();
            if (machine.LastFrameVramWrites.Count == 0)
            {
                continue;
            }

            wroteVram = true;
            Assert.False(displayOnAtStart, $"VRAM written in frame {frame} with the display on");
        }

        Assert.True(wroteVram);
        Assert.True(machine.DisplayEnabled);
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Static_drawing_sample_passes_its_functional_scenario()
    {
        var rom = CompileSample();
        var scenario = FunctionalScenarioLoader.Load(TestRepository.Path("validation/scenarios/static-drawing.sms.json"));
        var adapter = new MasterSystemFunctionalRomAdapter(
            new StaticDrawingMachineFactory(),
            new FunctionalAdapterCapabilities(Background: true, VideoWriteTiming: true));

        var report = FunctionalScenarioRunner.Run(
            scenario,
            new FunctionalRomArtifact("samples/static-drawing/drawing.sms", rom),
            adapter,
            new AuthoredStaticDrawingOracle());

        if (!report.Passed)
        {
            Assert.Fail(report.ToHumanReadable());
        }

        Assert.Equal(0, report.Summary.UnsafeVideoWrites);
        Assert.Equal(0, report.Summary.BackgroundMismatches);
        Assert.Equal(scenario.ObservationFrames, report.FrameEvidence.Count);
    }

    private static int NameTableTile(MasterSystemTestMachine machine, int x, int y) =>
        machine.Vram(NameTable + (((y * 32) + x) * 2), 1)[0];

    // The test machine reports pixels as 0xRRGGBB; each RGB222 channel scales 0-3 to 0-255.
    private static uint Rgb(byte color) =>
        (uint)((((color >> 0) & 3) * 85) << 16 | (((color >> 2) & 3) * 85) << 8 | ((color >> 4) & 3) * 85);

    private static byte[] CompileSample()
    {
        var path = TestRepository.Path("samples/static-drawing/drawing.rcs");
        return Compile(File.ReadAllText(path), Path.GetDirectoryName(path));
    }

    private static byte[] Compile(string source, string? baseDirectory) =>
        MasterSystemRomCompiler.CompileSource(
            source,
            baseDirectory,
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));

    // The authored scene: the Master System variants of DrawFace and DrawPlatform.
    private static int AuthoredTile(int x, int y)
    {
        var scene = new Dictionary<(int X, int Y), int>();
        AddRow(scene, 7, 13, [1, 1, 1, 1, 1, 1]);
        AddRow(scene, 8, 12, [1, 1, 2, 1, 1, 2, 1, 1]);
        AddRow(scene, 9, 12, [1, 1, 2, 1, 1, 2, 1, 1]);
        AddRow(scene, 10, 12, [1, 1, 1, 1, 1, 1, 1, 1]);
        AddRow(scene, 11, 13, [1, 3, 1, 1, 3, 1]);
        AddRow(scene, 12, 14, [1, 3, 3, 1]);
        AddRow(scene, 15, 13, [5, 4, 4, 4, 4, 5]);
        return scene.GetValueOrDefault((x, y));

        static void AddRow(Dictionary<(int X, int Y), int> scene, int y, int x, int[] tiles)
        {
            for (var index = 0; index < tiles.Length; index++)
            {
                scene[(x + index, y)] = tiles[index];
            }
        }
    }

    // Background palette 0 as the sample writes it, folded into one identity.
    private static readonly int ExpectedPaletteIdentity = PaletteIdentity(0, SamplePalette);

    private static int PaletteIdentity(int palette, IReadOnlyList<byte> colors) =>
        palette | (colors[0] << 2) | (colors[1] << 8) | (colors[2] << 14) | (colors[3] << 20);

    private sealed class AuthoredStaticDrawingOracle : IFunctionalFrameOracle
    {
        public FunctionalFrameExpectation ExpectedFrame(int frame) => new(
            frame,
            Enumerable.Range(0, VisibleRows)
                .SelectMany(y => Enumerable.Range(0, VisibleColumns).Select(x =>
                    new FunctionalBackgroundExpectation($"screen:{x:D2},{y:D2}", AuthoredTile(x, y), ExpectedPaletteIdentity)))
                .ToArray());
    }

    private sealed class StaticDrawingMachineFactory : IFunctionalRomMachineFactory
    {
        public IFunctionalRomMachine Create(ReadOnlyMemory<byte> exactRom) =>
            new StaticDrawingMachine(new MasterSystemTestMachine(exactRom.ToArray()));
    }

    // Observes the visible name table and every VRAM write with its scanline. The scene does not
    // scroll, so screen cell (x, y) is name table cell (x, y).
    private sealed class StaticDrawingMachine(MasterSystemTestMachine machine) : IFunctionalRomMachine
    {
        public FunctionalFrameObservation ObserveInitial() => Observe(0, displayOnAtStart: false);

        public FunctionalFrameObservation AdvanceFrame(int frame, IReadOnlySet<string> heldInputs)
        {
            machine.Held.Clear();
            machine.Held.UnionWith(heldInputs);
            var displayOnAtStart = machine.DisplayEnabled;
            machine.RunFrame();
            return Observe(frame, displayOnAtStart);
        }

        public void Dispose()
        {
        }

        private FunctionalFrameObservation Observe(int frame, bool displayOnAtStart)
        {
            var nameTable = machine.Vram(NameTable, VisibleColumns * VisibleRows * 2);
            var cram = machine.Cram(0, 32);
            var background = Enumerable.Range(0, VisibleRows)
                .SelectMany(y => Enumerable.Range(0, VisibleColumns).Select(x =>
                {
                    var cell = ((y * VisibleColumns) + x) * 2;
                    var palette = (nameTable[cell + 1] >> 3) & 1;
                    return new FunctionalBackgroundObservation(
                        $"screen:{x:D2},{y:D2}",
                        nameTable[cell] | ((nameTable[cell + 1] & 1) << 8),
                        PaletteIdentity(palette, cram.Skip(palette * 16).Take(4).ToArray()));
                }))
                .ToArray();
            return new FunctionalFrameObservation(
                frame,
                GameplayTicks: 0,
                AudioServiceTicks: 0,
                machine.ResetCount,
                StateSignals: new Dictionary<string, long> { ["displayEnabled"] = machine.DisplayEnabled ? 1 : 0 },
                Background: background,
                VideoWrites: MasterSystemSampleObservation.VideoWrites(machine, frame, displayOnAtStart),
                OamWrites: []);
        }
    }
}
