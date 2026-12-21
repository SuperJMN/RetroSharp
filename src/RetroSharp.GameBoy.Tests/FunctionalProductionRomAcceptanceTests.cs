namespace RetroSharp.GameBoy.Tests;

using RetroSharp.FunctionalAcceptance;
using Xunit;

public sealed class FunctionalProductionRomAcceptanceTests
{
    private const ushort SourceCameraY = 0xC000;

    [Fact]
    public void Checked_in_scenario_executes_the_exact_compiled_rom_through_the_shared_runner()
    {
        var sourcePath = TestRepository.File("samples/tiled-vertical-scroll/vertical-scroll.rcs");
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(File.ReadAllText(sourcePath), Path.GetDirectoryName(sourcePath));
        var romBytes = build.Rom;
        var scenario = FunctionalScenarioLoader.Load(
            TestRepository.File("validation/scenarios/tiled-vertical-scroll.gb.cadence.json"));
        var factory = new GameBoyTestCpuMachineFactory(build);
        var adapter = new GameBoyFunctionalRomAdapter(
            factory,
            new FunctionalAdapterCapabilities(
                GameplayTicks: true,
                InputTimeline: true,
                CameraLifecycle: true));

        var report = FunctionalScenarioRunner.Run(
            scenario,
            new FunctionalRomArtifact("samples/tiled-vertical-scroll/vertical-scroll.gb", romBytes),
            adapter);

        if (!report.Passed)
        {
            Assert.Fail(report.ToHumanReadable());
        }

        Assert.Equal(romBytes, factory.LoadedRom);
        Assert.Equal(FunctionalExecutionSource.InProcess, report.ExecutionSource);
        // The run drains, after its window, the frames the screen takes to show the last camera request.
        Assert.Equal((20, 70), (report.FrameWindow.WarmUpFrames, report.FrameWindow.ObservationFrames));
        Assert.InRange(report.FrameWindow.TotalPhysicalFrames, 90, 90 + scenario.Budgets.MaximumRequestToVisibleFrames!.Value);
        Assert.Equal(70, report.FrameEvidence.Count);
        Assert.All(report.TimingChecks, check => Assert.True(check.Passed, check.Metric));
        Assert.Empty(report.IntegrityFailures);
        Assert.Empty(ForwardCameraTraceFailures(scenario, report.FrameEvidence));
    }

    [Fact]
    public void Forward_camera_trace_accepts_bounded_sampling_phase_without_hiding_motion_defects()
    {
        var scenario = FunctionalScenarioLoader.Load(
            TestRepository.File("validation/scenarios/tiled-vertical-scroll.gb.cadence.json"));

        Assert.Empty(ForwardCameraTraceFailures(
            scenario,
            ForwardCameraEvidence([1, 2, 2, 4, 5], [0, 0, 1, 1, 3])));

        Assert.Contains(
            ForwardCameraTraceFailures(scenario, ForwardCameraEvidence([0, 1, 1, 1, 2], [0, 0, 0, 0, 1])),
            failure => failure.Contains("stalled", StringComparison.Ordinal));
        Assert.Contains(
            ForwardCameraTraceFailures(scenario, ForwardCameraEvidence([0, 1, 2, 1, 2], [0, 0, 1, 1, 1])),
            failure => failure.Contains("regressed", StringComparison.Ordinal));
        Assert.Contains(
            ForwardCameraTraceFailures(scenario, ForwardCameraEvidence([0, 1, 1, 4, 5], [0, 0, 0, 3, 4])),
            failure => failure.Contains("advanced by 3", StringComparison.Ordinal));
        Assert.Contains(
            ForwardCameraTraceFailures(scenario, ForwardCameraEvidence([0, 2, 4, 6, 8], [0, 2, 4, 6, 8])),
            failure => failure.Contains("without a preceding stalled frame", StringComparison.Ordinal));
        Assert.Contains(
            ForwardCameraTraceFailures(scenario, ForwardCameraEvidence([0, 1, 2, 3, 4], [0, 0, 0, 0, 2])),
            failure => failure.Contains("lag", StringComparison.Ordinal));

        // A screen that shows the camera of the frame it draws scrolls the background a step ahead of the
        // sprites drawn for the frame before (#1566).
        Assert.Contains(
            ForwardCameraTraceFailures(scenario, ForwardCameraEvidence([1, 2, 2, 4, 5], [1, 2, 2, 4, 5])),
            failure => failure.Contains("lag is -1", StringComparison.Ordinal));
    }

    private static IReadOnlyList<string> ForwardCameraTraceFailures(
        FunctionalScenario scenario,
        IReadOnlyList<FunctionalFrameEvidence> evidence)
    {
        var failures = new List<string>();
        if (evidence.Count < 2)
        {
            failures.Add("Forward camera acceptance requires at least two retained frames.");
            return failures;
        }

        var maximumStalledFrames = scenario.Budgets.MaximumConsecutiveMissedGameplayTicks;
        var maximumForwardStep = maximumStalledFrames + 1;
        var sourceStalledFrames = 0;
        var visibleStalledFrames = 0;
        var sourcePhaseCredit = 0;
        var visiblePhaseCredit = 0;
        long? firstSource = null;
        long? previousSource = null;
        long? previousVisible = null;
        foreach (var frame in evidence.Select(item => item.Observed))
        {
            if (!TrySignal(frame, "sourceCameraY", out var source) ||
                !TrySignal(frame, "visibleCameraY", out var visible) ||
                !TrySignal(frame, "worldPackValidationState", out var validationState))
            {
                failures.Add($"frame {frame.Frame}: missing forward-camera evidence.");
                continue;
            }

            firstSource ??= source;
            if (validationState != 1)
            {
                failures.Add($"frame {frame.Frame}: world-pack validation state is {validationState}, expected ready state 1.");
            }

            CheckForwardSignal(
                "sourceCameraY",
                frame.Frame,
                source,
                previousSource,
                maximumStalledFrames,
                maximumForwardStep,
                ref sourceStalledFrames,
                ref sourcePhaseCredit,
                failures);
            // The screen shows during a frame the camera the frame before ended with, so each shown camera
            // is checked against the previous frame's source camera.
            if (previousSource is { } shownSource)
            {
                var lag = shownSource - visible;
                if (lag is < 0 or > 1)
                {
                    failures.Add($"frame {frame.Frame}: source-to-visible camera lag is {lag}, expected 0..1.");
                }

                CheckForwardSignal(
                    "visibleCameraY",
                    frame.Frame,
                    visible,
                    previousVisible,
                    maximumStalledFrames,
                    maximumForwardStep,
                    ref visibleStalledFrames,
                    ref visiblePhaseCredit,
                    failures);
                previousVisible = visible;
            }

            previousSource = source;
        }

        if (firstSource is { } startSource && previousSource is { } endSource)
        {
            var minimumProgress = (long)Math.Ceiling(
                (evidence.Count - 1) * scenario.Budgets.MinimumGameplayTickRatio);
            if (endSource - startSource < minimumProgress)
            {
                failures.Add(
                    $"Forward camera progressed {endSource - startSource} pixels; reviewed minimum is {minimumProgress}.");
            }
        }

        return failures;
    }

    private static void CheckForwardSignal(
        string name,
        int frame,
        long current,
        long? previous,
        int maximumStalledFrames,
        int maximumForwardStep,
        ref int stalledFrames,
        ref int phaseCredit,
        ICollection<string> failures)
    {
        if (previous is not { } prior)
        {
            return;
        }

        var delta = current - prior;
        if (delta < 0)
        {
            failures.Add($"frame {frame}: {name} regressed by {-delta}.");
        }
        else if (delta == 0)
        {
            stalledFrames++;
            phaseCredit = Math.Min(maximumStalledFrames, phaseCredit + 1);
            if (stalledFrames > maximumStalledFrames)
            {
                failures.Add($"frame {frame}: {name} stalled for {stalledFrames} frames.");
            }
        }
        else
        {
            stalledFrames = 0;
            var catchUp = delta - 1;
            if (delta > maximumForwardStep)
            {
                failures.Add(
                    $"frame {frame}: {name} advanced by {delta}; reviewed maximum is {maximumForwardStep}.");
            }
            else if (catchUp > phaseCredit)
            {
                failures.Add(
                    $"frame {frame}: {name} advanced by {delta} without a preceding stalled frame.");
            }

            phaseCredit = 0;
        }
    }

    private static bool TrySignal(FunctionalFrameObservation frame, string name, out long value)
    {
        value = 0;
        return frame.StateSignals?.TryGetValue(name, out value) == true;
    }

    private static IReadOnlyList<FunctionalFrameEvidence> ForwardCameraEvidence(
        IReadOnlyList<long> source,
        IReadOnlyList<long> visible) => source
        .Select((value, frame) => new FunctionalFrameEvidence(
            new FunctionalFrameObservation(
                frame,
                GameplayTicks: frame,
                AudioServiceTicks: 0,
                ResetCount: 0,
                StateSignals: new Dictionary<string, long>(StringComparer.Ordinal)
                {
                    ["sourceCameraY"] = value,
                    ["visibleCameraY"] = visible[frame],
                    ["worldPackValidationState"] = 1,
                }),
            Expected: null))
        .ToArray();

    private sealed class GameBoyTestCpuMachineFactory(GameBoyRomBuildResult build) : IFunctionalRomMachineFactory
    {
        public byte[]? LoadedRom { get; private set; }

        public IFunctionalRomMachine Create(ReadOnlyMemory<byte> exactRom)
        {
            LoadedRom = exactRom.ToArray();
            return new GameBoyTestCpuMachine(LoadedRom, build);
        }
    }

    private sealed class GameBoyTestCpuMachine : IFunctionalRomMachine
    {
        private readonly GameBoyTestCpu cpu;
        private readonly GameBoyRomBuildResult build;
        private int lastFrame;
        private readonly FunctionalCameraLifecycleTracker cameraLifecycle = new();

        public GameBoyTestCpuMachine(byte[] exactRom, GameBoyRomBuildResult build)
        {
            this.build = build;
            cpu = new GameBoyTestCpu(exactRom)
            {
                AudioUpdateAddress = build.AudioUpdateAddress(),
                Marks = build.Report.CodeMarks,
                CycleAccurateLy = true,
                EnforceVblankVramWrites = true,
            };
        }

        public FunctionalFrameObservation ObserveInitial() => Observe(0);

        public FunctionalFrameObservation AdvanceFrame(int frame, IReadOnlySet<string> heldInputs)
        {
            if (frame != lastFrame + 1)
            {
                throw new InvalidOperationException($"Expected frame {lastFrame + 1}, received {frame}.");
            }

            cpu.Held.Clear();
            cpu.Held.UnionWith(heldInputs);
            cpu.RunFrames(frame);
            lastFrame = frame;
            return Observe(frame);
        }

        public void Dispose()
        {
        }

        private FunctionalFrameObservation Observe(int frame)
        {
            (int X, int Y)? shownCamera = GameBoyShownCamera.LcdOn(cpu) ? GameBoyShownCamera.Read(cpu, build, $"frame {frame}") : null;
            var camera = cameraLifecycle.Observe(
                (cpu.Wram(build.RamAddress("camera.XLow")) | (cpu.Wram(build.RamAddress("camera.XHigh")) << 8),
                 cpu.Wram(build.RamAddress("camera.YLow")) | (cpu.Wram(build.RamAddress("camera.YHigh")) << 8)),
                shownCamera);
            var signals = new Dictionary<string, long>(StringComparer.Ordinal)
            {
                ["sourceCameraY"] = cpu.Wram(SourceCameraY),
                ["worldPackValidationState"] = cpu.Wram(build.RamAddress("WorldPack.ValidationState")),
            };
            if (shownCamera is { } shown)
            {
                signals["visibleCameraY"] = shown.Y;
            }

            return new FunctionalFrameObservation(
                frame,
                cpu.VBlankWaitCompletions,
                cpu.AudioUpdateCalls,
                cpu.ResetCount,
                signals,
                camera);
        }
    }
}
