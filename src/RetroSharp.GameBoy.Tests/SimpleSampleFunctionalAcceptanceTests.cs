namespace RetroSharp.GameBoy.Tests;

using RetroSharp.FunctionalAcceptance;
using Xunit;

public sealed class SimpleSampleFunctionalAcceptanceTests
{
    private const ushort UserVariableStart = 0xC000;

    public static TheoryData<string, string, string> ProductionSamples => new()
    {
        {
            "static-drawing",
            "samples/static-drawing/drawing.rcs",
            "validation/scenarios/static-drawing.gb.json"
        },
        {
            "cross-target-camera",
            "samples/cross-target-camera/camera.rcs",
            "validation/scenarios/cross-target-camera.gb.json"
        },
        {
            "source-vscroll",
            "samples/source-vscroll/vscroll.rcs",
            "validation/scenarios/source-vscroll.gb.json"
        },
        {
            "source-free-scroll",
            "samples/source-free-scroll/freescroll.rcs",
            "validation/scenarios/source-free-scroll.gb.json"
        },
    };

    [Theory]
    [MemberData(nameof(ProductionSamples))]
    public void Production_rom_passes_the_shared_functional_scenario(
        string sampleId,
        string sourceRelativePath,
        string scenarioRelativePath)
    {
        var sourcePath = TestRepository.File(sourceRelativePath);
        var sourceDirectory = Path.GetDirectoryName(sourcePath)
            ?? throw new InvalidOperationException($"Could not locate the directory for '{sourceRelativePath}'.");
        var source = File.ReadAllText(sourcePath);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, sourceDirectory);
        var rom = build.Rom;

        var scenario = FunctionalScenarioLoader.Load(TestRepository.File(scenarioRelativePath));
        var factory = new SimpleGameBoyMachineFactory(sampleId, build);
        var adapter = new GameBoyFunctionalRomAdapter(
            factory,
            new FunctionalAdapterCapabilities(
                GameplayTicks: true,
                InputTimeline: true,
                CameraLifecycle: true,
                Background: true,
                VideoWriteTiming: true));
        var report = FunctionalScenarioRunner.Run(
            scenario,
            new FunctionalRomArtifact(sourceRelativePath.Replace(".rcs", ".gb", StringComparison.Ordinal), rom),
            adapter,
            new AuthoredGameBoyBackgroundOracle(sampleId, factory));
        var failureFrames = report.IntegrityFailures
            .Select(failure => failure.Frame)
            .Distinct()
            .Take(5)
            .ToHashSet();
        var failureState = report.FrameEvidence
            .Where(evidence => failureFrames.Contains(evidence.Observed.Frame))
            .Select(evidence =>
                $"frame={evidence.Observed.Frame} "
                + string.Join(",", evidence.Observed.StateSignals?.Select(signal => $"{signal.Key}={signal.Value}") ?? []));

        Assert.True(
            report.Passed,
            $"{report.ScenarioId}: {report.Summary}{Environment.NewLine}"
            + string.Join(Environment.NewLine, report.IntegrityFailures.Take(20))
            + Environment.NewLine
            + string.Join(Environment.NewLine, failureState));
        Assert.Equal(rom, factory.LoadedRom);
        Assert.All(report.TimingChecks, check => Assert.True(check.Passed, check.Metric));
        Assert.Empty(report.IntegrityFailures);
        Assert.Equal(scenario.ObservationFrames, report.FrameEvidence.Count);
        if (scenario.ExpectedFeatures.GameplayTicks)
        {
            Assert.Equal(scenario.ObservationFrames, report.Summary.GameplayTicks);
            Assert.Equal(1, report.TimingChecks.Single(check => check.Metric == "gameplay-tick-ratio").Observed);
            Assert.Equal(0, report.TimingChecks.Single(check => check.Metric == "gameplay-missed-streak").Observed);
        }
        Assert.Equal(0, report.Summary.UnsafeVideoWrites);
        Assert.Equal(0, report.Summary.BackgroundMismatches);
    }

    private sealed class SimpleGameBoyMachineFactory(string sampleId, GameBoyRomBuildResult build) : IFunctionalRomMachineFactory
    {
        public byte[]? LoadedRom { get; private set; }

        public Dictionary<int, (int X, int Y)> VisibleCameraByFrame { get; } = [];

        public IFunctionalRomMachine Create(ReadOnlyMemory<byte> exactRom)
        {
            LoadedRom = exactRom.ToArray();
            return new SimpleGameBoyMachine(sampleId, LoadedRom, build, VisibleCameraByFrame);
        }
    }

    private sealed class SimpleGameBoyMachine(
        string sampleId,
        byte[] exactRom,
        GameBoyRomBuildResult build,
        IDictionary<int, (int X, int Y)> visibleCameraByFrame) : IFunctionalRomMachine
    {
        private readonly GameBoyTestCpu cpu = new(exactRom)
        {
            AudioUpdateAddress = build.AudioUpdateAddress(),
            Marks = build.Report.CodeMarks,
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };
        private int lastFrame;
        private int processedVramWrites;
        private int processedOamWrites;
        private (int X, int Y)? previousRequested;
        private readonly Dictionary<(int X, int Y), long> requestSequenceByPosition = [];
        private long requestSequence;
        private long committedSequence;
        private long visibleSequence;

        public FunctionalFrameObservation ObserveInitial() => Observe(0);

        public FunctionalFrameObservation AdvanceFrame(int frame, IReadOnlySet<string> heldInputs)
        {
            if (frame != lastFrame + 1)
            {
                throw new InvalidOperationException($"Expected frame {lastFrame + 1}, received {frame}.");
            }

            cpu.Held.Clear();
            cpu.Held.UnionWith(heldInputs.Select(button => button.ToLowerInvariant()));
            cpu.RunFrames(frame);
            lastFrame = frame;
            return Observe(frame);
        }

        public void Dispose()
        {
        }

        private FunctionalFrameObservation Observe(int frame)
        {
            var visibleCamera = (X: (int)cpu.IoRegister(0xFF43), Y: (int)cpu.IoRegister(0xFF42));
            visibleCameraByFrame[frame] = visibleCamera;
            // The image holds the start of source-vscroll's 2-column scene, left of it, so SCX shows the camera less it (#3626).
            var requestedCamera = build.TryRamAddress("camera.XLow", out var xLow)
                ? (X: Word(xLow, build.RamAddress("camera.XHigh")) - ImageStartX & 0xFFFF, Y: Word(build.RamAddress("camera.YLow"), build.RamAddress("camera.YHigh")))
                : (X: 0, Y: 0);
            // Camera.Apply commits the camera's scroll to the shadow that the next frame wait writes to SCX and
            // SCY with the sprites drawn for it (#1566).
            var committedCamera = (X: (int)cpu.Wram(GameBoyRuntimeMemoryLayout.VBlankScroll.X), Y: (int)cpu.Wram(GameBoyRuntimeMemoryLayout.VBlankScroll.Y));
            var camera = CameraObservation(requestedCamera, committedCamera, visibleCamera);
            var videoWrites = cpu.VramWrites.Skip(processedVramWrites).Select(VideoWrite).ToArray();
            var oamWrites = cpu.OamWrites.Skip(processedOamWrites).Select(OamWrite).ToArray();
            processedVramWrites = cpu.VramWrites.Count;
            processedOamWrites = cpu.OamWrites.Count;
            var state = new Dictionary<string, long>(StringComparer.Ordinal)
            {
                ["sourceTick"] = cpu.VBlankWaitCompletions,
                ["sourceCameraX"] = SourceCameraX(),
                ["sourceCameraY"] = SourceCameraY(),
                ["requestedCameraX"] = requestedCamera.X,
                ["requestedCameraY"] = requestedCamera.Y,
                ["visibleCameraX"] = visibleCamera.X,
                ["visibleCameraY"] = visibleCamera.Y,
                ["displayEnabled"] = (cpu.IoRegister(0xFF40) & 0x80) != 0 ? 1 : 0,
                ["windowEnabled"] = (cpu.IoRegister(0xFF40) & 0x20) != 0 ? 1 : 0,
                ["windowX"] = cpu.IoRegister(0xFF4B),
                ["windowY"] = cpu.IoRegister(0xFF4A),
            };

            return new FunctionalFrameObservation(
                frame,
                cpu.VBlankWaitCompletions,
                cpu.AudioUpdateCalls,
                cpu.ResetCount,
                state,
                camera,
                Background: CaptureBackground(visibleCamera),
                VideoWrites: videoWrites,
                OamWrites: oamWrites);
        }

        private FunctionalCameraLifecycleObservation? CameraObservation(
            (int X, int Y) requested,
            (int X, int Y) committed,
            (int X, int Y) visible)
        {
            if (sampleId == "static-drawing")
            {
                return null;
            }

            if (previousRequested != requested)
            {
                requestSequence++;
                previousRequested = requested;
                requestSequenceByPosition[requested] = requestSequence;
            }

            if (requestSequenceByPosition.TryGetValue(committed, out var committedRequest))
            {
                committedSequence = committedRequest;
            }

            if (requestSequenceByPosition.TryGetValue(visible, out var matchingRequest))
            {
                visibleSequence = matchingRequest;
            }

            return new FunctionalCameraLifecycleObservation(
                requestSequence,
                committedSequence,
                committedSequence,
                visibleSequence);
        }

        private IReadOnlyList<FunctionalBackgroundObservation> CaptureBackground((int X, int Y) camera)
        {
            var width = sampleId == "static-drawing" || camera.X % 8 == 0 ? 20 : 21;
            var height = sampleId == "static-drawing" || camera.Y % 8 == 0 ? 18 : 19;
            var startColumn = camera.X / 8;
            var startRow = camera.Y / 8;
            return Enumerable.Range(0, height)
                .SelectMany(y => Enumerable.Range(0, width).Select(x =>
                {
                    var address = (ushort)(0x9800 + ((startRow + y) & 31) * 32 + ((startColumn + x) & 31));
                    return new FunctionalBackgroundObservation(
                        $"screen:{x:D2},{y:D2}",
                        cpu.Vram(address),
                        cpu.IoRegister(0xFF47));
                }))
                .ToArray();
        }

        private long SourceCameraX() => sampleId switch
        {
            "cross-target-camera" => cpu.Wram(UserVariableStart),
            "source-free-scroll" => cpu.Wram(UserVariableStart),
            _ => 0,
        };

        private long SourceCameraY() => sampleId switch
        {
            "source-vscroll" => cpu.Wram(UserVariableStart),
            "source-free-scroll" => cpu.Wram(UserVariableStart + 1),
            _ => 0,
        };

        private int Word(ushort low, ushort high) => cpu.Wram(low) | (cpu.Wram(high) << 8);

        // The camera's X at the scene's start, where the image holds it: 72 pixels left of source-vscroll's 2 columns.
        private int ImageStartX => sampleId == "source-vscroll" ? -72 : 0;

        private static FunctionalVideoWriteObservation VideoWrite(VramWrite write)
        {
            var timing = Timing(write.Cycles, write.Ly, write.LcdEnabled);
            return new FunctionalVideoWriteObservation("gb-vram", write.Address, !write.Unsafe, timing);
        }

        private static FunctionalOamWriteObservation OamWrite(RetroSharp.GameBoy.Testing.OamWrite write)
        {
            return new FunctionalOamWriteObservation(write.Address, !write.Unsafe, Timing(write.Cycles, write.Ly, write.LcdEnabled));
        }

        private static FunctionalWriteTimingObservation Timing(long cycles, byte ly, bool lcdEnabled) => new(
            cycles,
            ly,
            (int)(cycles % 456),
            !lcdEnabled ? "lcd-off" : ly >= 144 ? "vblank" : "visible",
            lcdEnabled);
    }

    private sealed class AuthoredGameBoyBackgroundOracle(
        string sampleId,
        SimpleGameBoyMachineFactory factory) : IFunctionalFrameOracle
    {
        public FunctionalFrameExpectation ExpectedFrame(int frame)
        {
            var camera = factory.VisibleCameraByFrame[frame];
            var width = sampleId == "static-drawing" || camera.X % 8 == 0 ? 20 : 21;
            var height = sampleId == "static-drawing" || camera.Y % 8 == 0 ? 18 : 19;
            var startColumn = camera.X / 8;
            var startRow = camera.Y / 8;
            var background = Enumerable.Range(0, height)
                .SelectMany(y => Enumerable.Range(0, width).Select(x =>
                    Expected($"screen:{x:D2},{y:D2}", AuthoredTile(startColumn + x, startRow + y))))
                .ToArray();
            return new FunctionalFrameExpectation(frame, background);
        }

        private int AuthoredTile(int x, int y) => sampleId switch
        {
            "static-drawing" => StaticTile(x, y),
            "cross-target-camera" => y is >= 10 and < 14 ? ((Mod(x, 8) + y - 10) % 5) + 1 : 0,
            // 2 columns, centred from screen column 9, the blank tile beside them (#3523, #3626) and below the 24th row
            // (#3640)
            "source-vscroll" => y >= 24 ? 0 : (x - 9) switch { 0 => (y % 5) + 1, 1 => 5 - (y % 5), _ => 0 },
            "source-free-scroll" => FreeScrollTile(Mod(x, 64), Mod(y, 60)),
            _ => 0,
        };

        private static int StaticTile(int x, int y)
        {
            var face = new Dictionary<(int X, int Y), int>();
            AddRow(face, 4, 7, [1, 1, 1, 1, 1, 1]);
            AddRow(face, 5, 6, [1, 1, 2, 1, 1, 2, 1, 1]);
            AddRow(face, 6, 6, [1, 1, 2, 1, 1, 2, 1, 1]);
            AddRow(face, 7, 6, [1, 1, 1, 1, 1, 1, 1, 1]);
            AddRow(face, 8, 7, [1, 3, 1, 1, 3, 1]);
            AddRow(face, 9, 8, [1, 3, 3, 1]);
            AddRow(face, 12, 7, [5, 4, 4, 4, 4, 5]);
            // The Game Boy draws the sample's own five art tiles, which take tiles 6-10.
            return face.TryGetValue((x, y), out var tile) ? tile + 5 : 0;
        }

        private static int FreeScrollTile(int x, int y)
        {
            var offset = x switch
            {
                0 or 63 => 0,
                15 => 1,
                31 => 2,
                32 => 3,
                47 => 4,
                _ => -1,
            };
            return offset < 0 ? 0 : ((y / 3 + offset) % 5) + 1;
        }

        private static void AddRow(IDictionary<(int X, int Y), int> map, int y, int startX, IReadOnlyList<int> tiles)
        {
            for (var index = 0; index < tiles.Count; index++)
            {
                map[(startX + index, y)] = tiles[index];
            }
        }

        private static FunctionalBackgroundExpectation Expected(string location, int tile) => new(location, tile, 0xE4);

        private static int Mod(int value, int modulus) => ((value % modulus) + modulus) % modulus;
    }
}
