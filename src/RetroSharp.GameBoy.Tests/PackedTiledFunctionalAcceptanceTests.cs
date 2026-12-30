namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.FunctionalAcceptance;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestFixtures;
using Xunit;
using Xunit.Abstractions;

[LongRunning]
public sealed class PackedTiledFunctionalAcceptanceTests(ITestOutputHelper output)
{
    private sealed record AudioMixedDrawState(
        int PlayerX,
        int PlayerY,
        int PlayerFrame,
        int PatrolX,
        int PatrolFrame,
        bool PatrolFlipX);

    public static TheoryData<string, string, string, string, string> ProductionSamples => new()
    {
        { "tiled-tall", "samples/tiled-tall/tall.rcs", "samples/tiled-tall/assets/maps/tall.tmj", "samples/tiled-tall/tall.gb", "validation/scenarios/tiled-tall.gb.json" },
        { "tiled-hscroll-short", "samples/tiled-hscroll/hscroll-short.rcs", "samples/tiled-hscroll/assets/maps/stage1-short.tmj", "samples/tiled-hscroll/hscroll-short.gb", "validation/scenarios/tiled-hscroll-short.gb.json" },
        { "tiled-hscroll-full", "samples/tiled-hscroll/hscroll-full.rcs", "samples/tiled-hscroll/assets/maps/stage1-full.tmj", "samples/tiled-hscroll/hscroll-full.gb", "validation/scenarios/tiled-hscroll-full.gb.json" },
        { "tiled-hscroll-offset", "samples/tiled-hscroll/hscroll-offset.rcs", "samples/tiled-hscroll/assets/maps/stage1-full.tmj", "samples/tiled-hscroll/hscroll-offset.gb", "validation/scenarios/tiled-hscroll-offset.gb.json" },
        { "tiled-gb-fast-diagonal", "samples/tiled-gb-fast-diagonal/fast-diagonal.rcs", "samples/shared/platformer-assets/maps/stage1.tmx", "samples/tiled-gb-fast-diagonal/fast-diagonal.gb", "validation/scenarios/tiled-gb-fast-diagonal.gb.json" },
        { "tiled-gb-irregular-diagonal", "samples/tiled-gb-irregular-diagonal/irregular-diagonal.rcs", "samples/shared/platformer-assets/maps/stage1.tmx", "samples/tiled-gb-irregular-diagonal/irregular-diagonal.gb", "validation/scenarios/tiled-gb-irregular-diagonal.gb.json" },
        { "tiled-vertical-scroll", "samples/tiled-vertical-scroll/vertical-scroll.rcs", "samples/tiled-vertical-scroll/assets/maps/vertical-scroll.tmj", "samples/tiled-vertical-scroll/vertical-scroll.gb", "validation/scenarios/tiled-vertical-scroll.gb.json" },
        { "tiled-gb-diagonal-streaming", "samples/tiled-gb-diagonal-streaming/diagonal-streaming.rcs", "samples/tiled-gb-diagonal-streaming/assets/maps/diagonal-streaming.tmj", "samples/tiled-gb-diagonal-streaming/diagonal-streaming.gb", "validation/scenarios/tiled-gb-diagonal-streaming.gb.json" },
        { "tiled-cross-target-2d-scroll", "samples/tiled-cross-target-2d-scroll/cross-target-2d-scroll.rcs", "samples/tiled-cross-target-2d-scroll/assets/maps/cross-target-2d-scroll.tmj", "samples/tiled-cross-target-2d-scroll/cross-target-2d-scroll.gb", "validation/scenarios/tiled-cross-target-2d-scroll.gb.json" },
        { "deadzone-follow", "samples/deadzone-follow/deadzone.rcs", "samples/deadzone-follow/assets/maps/deadzone.tmj", "samples/deadzone-follow/deadzone.gb", "validation/scenarios/deadzone-follow.gb.json" },
        { "platformer-landing", "samples/platformer-landing/src/main.rcs", "samples/platformer-landing/assets/maps/platformer-landing.tmj", "samples/platformer-landing/bin/platformer-landing.gb", "validation/scenarios/platformer-landing.gb.json" },
        { "audio-mixed-load", "samples/audio-mixed-load/src/main.rcs", "samples/tiled-hscroll/assets/maps/stage1-short.tmj", "samples/audio-mixed-load/bin/audio-mixed-load.gb", "validation/scenarios/audio-mixed-load.gb.json" },
    };

    [Theory]
    [MemberData(nameof(ProductionSamples))]
    public void Exact_production_rom_passes_packed_tiled_functional_acceptance(
        string sampleId,
        string sourceRelativePath,
        string mapRelativePath,
        string romRelativePath,
        string scenarioRelativePath)
    {
        var sourcePath = TestRepository.File(sourceRelativePath);
        var usesPortableSdk = sampleId is "platformer-landing" or "audio-mixed-load";
        var sourceDirectory = usesPortableSdk
            ? Path.GetDirectoryName(Path.GetDirectoryName(sourcePath))
            : Path.GetDirectoryName(sourcePath);
        sourceDirectory = sourceDirectory
            ?? throw new InvalidOperationException($"Could not locate '{sourceRelativePath}'.");
        var source = File.ReadAllText(sourcePath);
        GameBoyVideoProgram? platformerProgram = null;
        GameBoyRomBuildResult romBuild;
        byte[] regeneratedRom;
        if (usesPortableSdk)
        {
            platformerProgram = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
                source,
                sourceDirectory,
                null,
                [Portable2DTestLibrary.Import],
                null);
            romBuild = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
                source,
                sourceDirectory,
                null,
                [Portable2DTestLibrary.Import],
                null);
            regeneratedRom = romBuild.Rom;
        }
        else
        {
            romBuild = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(source, sourceDirectory);
            regeneratedRom = romBuild.Rom;
        }
        var map = GameBoyTiledMapImporter.Load(TestRepository.File(mapRelativePath));
        if (sampleId.StartsWith("tiled-hscroll-", StringComparison.Ordinal))
        {
            Assert.All(map.WorldFlags, flags => Assert.Equal(0, (int)flags));
        }

        var scenario = FunctionalScenarioLoader.Load(TestRepository.File(scenarioRelativePath));
        Assert.Equal(sampleId, scenario.SampleId);
        var factory = new PackedGameBoyMachineFactory(platformerProgram, romBuild, scenario);
        var adapter = new GameBoyFunctionalRomAdapter(
            factory,
            new FunctionalAdapterCapabilities(
                GameplayTicks: true,
                AudioService: sampleId == "audio-mixed-load",
                AudioProgress: sampleId == "audio-mixed-load",
                InputTimeline: usesPortableSdk,
                CameraLifecycle: true,
                BankRestoration: true,
                Background: true,
                SpriteOam: usesPortableSdk,
                VideoWriteTiming: true));
        var report = FunctionalScenarioRunner.Run(
            scenario,
            new FunctionalRomArtifact(romRelativePath, regeneratedRom),
            adapter,
            new AuthoredTiledBackgroundOracle(map, factory, platformerProgram, scenario));

        output.WriteLine($"{report.ScenarioId}: {report.Summary}");
        foreach (var check in report.TimingChecks)
        {
            output.WriteLine($"{check.Metric}: observed={check.Observed:0.###} limit={check.Limit:0.###} headroom={check.Headroom:0.###}");
        }

        AssertSemanticScenario(sampleId, scenario, report);
        Assert.True(report.Passed, Diagnostic(report));
        Assert.Equal(regeneratedRom, factory.LoadedRom);
        Assert.All(report.TimingChecks, check => Assert.True(check.Passed, check.Metric));
        Assert.Empty(report.IntegrityFailures);
        Assert.Equal(0, report.Summary.BankRestorationFailures);
        Assert.Equal(0, report.Summary.UnsafeVideoWrites);
        Assert.Equal(0, report.Summary.UnsafeOamWrites);
        Assert.Equal(0, report.Summary.BackgroundMismatches);
    }

    private void AssertSemanticScenario(
        string sampleId,
        FunctionalScenario scenario,
        FunctionalAcceptanceReport report)
    {
        switch (sampleId)
        {
            case "audio-mixed-load":
                AssertAudioMixedLoadTrace(scenario, report);
                break;
            case "platformer-landing":
                AssertPlatformerLandingTrace(scenario, report);
                break;
            case "tiled-gb-diagonal-streaming":
                AssertDiagonalStreamingTrace(report);
                break;
            case "tiled-hscroll-full":
                AssertHorizontalTraversal(report, 41, 184, 304, 424, 2315, 2552);
                break;
            case "tiled-hscroll-short":
                AssertHorizontalTraversal(report, 41, 184, 304, 424, 838, 967);
                break;
            case "tiled-vertical-scroll":
                AssertVerticalTraversal(report);
                break;
            case "tiled-tall":
                AssertShownCameraTrails(report, ("user0", "visibleCameraY"), 160, 200, 360);
                break;
            case "tiled-cross-target-2d-scroll":
                AssertShownCameraTrails(report, ("user0", "visibleCameraX"), 120, 200, 320);
                AssertShownCameraTrails(report, ("user2", "visibleCameraY"), 120, 200, 320);
                break;
            case "deadzone-follow":
                AssertDeadZoneFollow(report);
                break;
        }
    }

    private void AssertAudioMixedLoadTrace(FunctionalScenario scenario, FunctionalAcceptanceReport report)
    {
        var events = report.FrameEvidence
            .Where(evidence => evidence.Observed.Frame > scenario.WarmUpFrames)
            .SelectMany(evidence => evidence.Observed.AudioProgress!.RegisterEvents
                .Select(item => (evidence.Observed.Frame, Event: item)))
            .ToArray();
        Assert.All(events, item => Assert.Equal("gb-apu", item.Event.Domain));
        Assert.Contains(events, item => item.Event.Address is >= 0xFF10 and <= 0xFF14);
        Assert.Contains(events, item => item.Event.Address is >= 0xFF16 and <= 0xFF19);
        Assert.Contains(events, item => item.Event.Address is >= 0xFF1A and <= 0xFF1E);
        Assert.Contains(events, item => item.Event.Address is >= 0xFF20 and <= 0xFF23);
        Assert.Contains(events, item => item.Event.Address is >= 0xFF24 and <= 0xFF26);

        var sfxSignature = new (int Address, int Value)[]
        {
            (0xFF10, 0x00),
            (0xFF11, 0x40),
            (0xFF12, 0xB0),
            (0xFF13, 0x42),
            (0xFF14, 0x86),
        };
        var signatureFrames = report.FrameEvidence
            .Where(evidence => ContainsOrderedSignature(evidence.Observed.AudioProgress!.RegisterEvents, sfxSignature))
            .Select(evidence => evidence.Observed.Frame)
            .ToArray();
        var authoredStarts = scenario.Inputs.Where(input => input.Id.StartsWith("sfx-", StringComparison.Ordinal)).Select(input => input.StartFrame).ToArray();
        Assert.Equal(authoredStarts.Length, signatureFrames.Length);
        // The buttons change as the frame's blank starts. This loop polls after line 0, so it first sees the press in
        // the next frame, and its next Audio.Update starts the effect a frame later; a loop that polled in the blank
        // would start it one frame sooner.
        Assert.All(authoredStarts.Zip(signatureFrames), pair => Assert.InRange(pair.Second - pair.First, 1, 2));
    }

    private static bool ContainsOrderedSignature(
        IReadOnlyList<FunctionalAudioRegisterEvent> events,
        IReadOnlyList<(int Address, int Value)> signature)
    {
        for (var start = 0; start <= events.Count - signature.Count; start++)
        {
            if (signature.Select((expected, offset) => (expected, actual: events[start + offset]))
                .All(pair => pair.expected.Address == pair.actual.Address && pair.expected.Value == pair.actual.Value))
            {
                return true;
            }
        }

        return false;
    }

    private void AssertPlatformerLandingTrace(
        FunctionalScenario scenario,
        FunctionalAcceptanceReport report)
    {
        var observations = report.FrameEvidence.Select(evidence => evidence.Observed).ToArray();
        var observationRatio = (double)report.Summary.GameplayTicks / scenario.ObservationFrames;
        output.WriteLine($"gameplay-tick-ratio-diagnostic: observed={observationRatio:0.###}");

        var wall = Observation(report, 560);
        Assert.Equal(366, Signal(wall, "playerX"));
        Assert.True(Signal(wall, "wallContactCount") > 0);
        Assert.All(
            observations.Where(observation => observation.Frame is >= 161 and <= 560),
            observation => Assert.InRange(Signal(observation, "playerX"), 72, 366));

        var jump = observations.First(observation => Signal(observation, "jumpCount") == 1);
        Assert.InRange(jump.Frame - 847, 0, 1);
        var apex = Observation(report, 876);
        Assert.Equal(202, Signal(apex, "playerY"));
        Assert.Equal(0, Signal(apex, "grounded"));
        Assert.Contains(
            observations.Where(observation => observation.Frame is > 876 and < 996),
            observation => Signal(observation, "grounded") == 0 && Signal(observation, "playerY") > 202);
        var landing = observations.First(observation => Signal(observation, "landingCount") == 1);
        Assert.InRange(landing.Frame, 877, 996);
        Assert.Equal(273, Signal(landing, "playerY"));
        var reset = observations.First(observation => Signal(observation, "gameplayResetCount") == 1);
        Assert.InRange(reset.Frame, 997, 1240);
        Assert.Equal(72, Signal(reset, "playerX"));
        Assert.Equal(273, Signal(reset, "playerY"));
        Assert.Equal(1, Signal(reset, "grounded"));
    }

    private static void AssertDiagonalStreamingTrace(FunctionalAcceptanceReport report)
    {
        var forward = Observation(report, 160);
        var reversed = Observation(report, 200);
        var returned = Observation(report, 360);
        AssertDiagonalProjection(forward);
        AssertDiagonalProjection(reversed);
        AssertDiagonalProjection(returned);
        Assert.True(Signal(forward, "user0") > Signal(reversed, "user0"));
        Assert.True(Signal(reversed, "user0") > Signal(returned, "user0"));
        // Back past the origin and forward again, one pixel for each frame the game has ticked since: a stalled frame
        // leaves it short.
        Assert.InRange(Signal(returned, "user0"), 34, 38);
    }

    private static void AssertDiagonalProjection(FunctionalFrameObservation observation)
    {
        Assert.Equal(Signal(observation, "user0"), Signal(observation, "user1"));
        Assert.Equal(Signal(observation, "visibleCameraX"), Signal(observation, "visibleCameraY"));
        // Where the diagonal crosses a tile edge, the screen holds a frame while the column and the row it reveals are
        // written, so it trails one step more there, with or without Camera.Init.
        AssertShownCameraTrails(observation, "user0", "visibleCameraX", steps: 3);
    }

    private static void AssertHorizontalTraversal(
        FunctionalAcceptanceReport report,
        int startFrame,
        int firstChunkFrame,
        int wrapFrame,
        int laterChunkFrame,
        int rightEdgeFrame,
        int returnFrame)
    {
        var positions = new[] { startFrame, firstChunkFrame, wrapFrame, laterChunkFrame, rightEdgeFrame, returnFrame }
            .Select(frame => Signal(Observation(report, frame), "visibleCameraX"))
            .ToArray();
        Assert.Equal(0, positions[0]);
        Assert.True(positions[0] < positions[1] && positions[1] < positions[2] && positions[2] < positions[3] && positions[3] < positions[4]);
        Assert.InRange(positions[5], positions[3] + 1, positions[4] - 1);
    }

    private static void AssertVerticalTraversal(FunctionalAcceptanceReport report)
    {
        var forward = Observation(report, 240);
        var reversed = Observation(report, 320);
        var returned = Observation(report, 520);
        AssertVerticalProjection(forward);
        AssertVerticalProjection(reversed);
        AssertVerticalProjection(returned);
        Assert.True(Signal(forward, "visibleCameraY") > Signal(reversed, "visibleCameraY"));
        Assert.True(Signal(reversed, "visibleCameraY") > Signal(returned, "visibleCameraY"));
        // Back past the origin and a few pixels forward again, one for each frame the game has ticked since.
        Assert.InRange(Signal(returned, "visibleCameraY"), 0, 4);
    }

    private static void AssertVerticalProjection(FunctionalFrameObservation observation) =>
        AssertShownCameraTrails(observation, "user0", "visibleCameraY");

    private static void AssertShownCameraTrails(
        FunctionalAcceptanceReport report,
        (string Game, string Shown) axis,
        params int[] frames)
    {
        foreach (var frame in frames)
        {
            AssertShownCameraTrails(Observation(report, frame), axis.Game, axis.Shown);
        }
    }

    // The screen shows the camera the last frame committed, and the game may have stepped it once since the
    // commit: the shown camera trails the game's camera by up to two one-pixel steps.
    private static void AssertShownCameraTrails(FunctionalFrameObservation observation, string game, string shown, int steps = 2) =>
        Assert.InRange(Math.Abs(Signal(observation, game) - Signal(observation, shown)), 0, steps);

    private static void AssertDeadZoneFollow(FunctionalAcceptanceReport report)
    {

        foreach (var frame in new[] { 120, 240, 400 })
        {
            var observation = Observation(report, frame);
            var playerX = Signal(observation, "user0");
            var playerY = Signal(observation, "user1");
            var cameraX = Signal(observation, "user2");
            var cameraY = Signal(observation, "user3");
            var visibleX = Signal(observation, "visibleCameraX");
            var visibleY = Signal(observation, "visibleCameraY");
            // A frame can end between the step's X and Y updates, of the camera or of the player, so X may
            // lead by one and Y's dead zone be one short of done.
            Assert.InRange(playerX - playerY, 8 - 1, 8 + 1);
            var yTrails = cameraX - cameraY;
            Assert.InRange(yTrails, 0, 1);
            Assert.Equal(visibleX, visibleY);
            AssertShownCameraTrails(observation, "user2", "visibleCameraX");
            // The loop keeps the player inside the dead zone when it moves the camera, then steps the
            // player a pixel: a frame that ends after that step, or before the camera's next update, sees
            // it a pixel past the zone.
            Assert.InRange(playerX - cameraX, 64 - 1, 96 + 1);
            Assert.InRange(playerY - cameraY, 56 - 1, 88 + 1);
        }
    }

    private static FunctionalFrameObservation Observation(FunctionalAcceptanceReport report, int frame) =>
        Assert.Single(report.FrameEvidence, evidence => evidence.Observed.Frame == frame).Observed;

    private static long Signal(FunctionalFrameObservation observation, string name) =>
        observation.StateSignals![name];

    [Fact]
    public void Audio_mixed_load_canary_rejects_one_frozen_physical_service_frame()
    {
        const string sourceRelativePath = "samples/audio-mixed-load/src/main.rcs";
        var sourcePath = TestRepository.File(sourceRelativePath);
        var sourceDirectory = Path.GetDirectoryName(Path.GetDirectoryName(sourcePath))
            ?? throw new InvalidOperationException($"Could not locate '{sourceRelativePath}'.");
        var source = File.ReadAllText(sourcePath);
        var program = ExplicitPortable2DTestHost.GameBoy.PrepareVideoProgram(
            source,
            sourceDirectory,
            null,
            [Portable2DTestLibrary.Import],
            null);
        var build = ExplicitPortable2DTestHost.GameBoy.CompileSourceWithReport(
            source,
            sourceDirectory,
            null,
            [Portable2DTestLibrary.Import],
            null);
        var scenario = FunctionalScenarioLoader.Load(TestRepository.File("validation/scenarios/audio-mixed-load.gb.json"));
        var map = GameBoyTiledMapImporter.Load(TestRepository.File("samples/tiled-hscroll/assets/maps/stage1-short.tmj"));
        var factory = new PackedGameBoyMachineFactory(program, build, scenario);
        var adapter = new GameBoyFunctionalRomAdapter(
            new FrozenServiceMachineFactory(factory, scenario.WarmUpFrames + 10),
            new FunctionalAdapterCapabilities(
                GameplayTicks: true,
                AudioService: true,
                AudioProgress: true,
                InputTimeline: true,
                CameraLifecycle: true,
                BankRestoration: true,
                Background: true,
                SpriteOam: true,
                VideoWriteTiming: true));

        var report = FunctionalScenarioRunner.Run(
            scenario,
            new FunctionalRomArtifact("samples/audio-mixed-load/bin/audio-mixed-load.gb", build.Rom),
            adapter,
            new AuthoredTiledBackgroundOracle(map, factory, program, scenario));

        Assert.False(report.Passed);
        Assert.False(Assert.Single(report.TimingChecks, check => check.Metric == "gameplay-tick-ratio").Passed);
        Assert.False(Assert.Single(report.TimingChecks, check => check.Metric == "gameplay-missed-streak").Passed);
        Assert.False(Assert.Single(report.TimingChecks, check => check.Metric == "audio-service-gap").Passed);
        Assert.False(Assert.Single(report.TimingChecks, check => check.Metric == "audio-drift").Passed);
    }

    private static string Diagnostic(FunctionalAcceptanceReport report)
    {
        var failureFrames = report.IntegrityFailures.Select(failure => failure.Frame).Distinct().Take(5).ToHashSet();
        var state = report.FrameEvidence
            .Where(evidence => failureFrames.Contains(evidence.Observed.Frame))
            .Select(evidence => $"frame={evidence.Observed.Frame} "
                + string.Join(',', evidence.Observed.StateSignals!.Select(signal => $"{signal.Key}={signal.Value}")));
        return $"{report.ScenarioId}: {report.Summary}"
            + Environment.NewLine
            + string.Join(Environment.NewLine, report.IntegrityFailures.Take(20))
            + Environment.NewLine
            + string.Join(Environment.NewLine, state);
    }

    // What OAM shows of each piece: one whose Y or X lies outside what the Game Boy shows is hidden, whatever its
    // other bytes hold, and a position past a byte's range hides it rather than wrapping (#1725).
    private static int[] ShownOam(IEnumerable<int> oam) =>
        oam.Chunk(4)
            .SelectMany(piece => piece[0] is > 0 and < 160 && piece[1] is > 0 and < 168 ? piece : [0, 0, 0, 0])
            .ToArray();

    // The hardware sprites a draw of a run-time frame keeps: those of the frame that needs most.
    private static int ReservedPieces(GameBoyCompiledSpriteAsset asset) => asset.Frames.Max(frame => frame.Pieces.Count);

    // What a draw of a run-time frame leaves in OAM: the pieces the frame shows, and the rest it keeps hidden.
    private static int[] DrawnOam(GameBoyCompiledSpriteAsset asset, IEnumerable<int> pieces)
    {
        var shown = ShownOam(pieces);
        return [.. shown, .. new int[ReservedPieces(asset) * 4 - shown.Length]];
    }

    private sealed class PackedGameBoyMachineFactory(
        GameBoyVideoProgram? platformerProgram,
        GameBoyRomBuildResult romBuild,
        FunctionalScenario scenario) : IFunctionalRomMachineFactory
    {
        public byte[]? LoadedRom { get; private set; }

        public Dictionary<int, (int X, int Y)> VisibleCameraByFrame { get; } = [];

        public Dictionary<int, AudioMixedDrawState> AudioDrawStateByFrame { get; } = [];

        public IFunctionalRomMachine Create(ReadOnlyMemory<byte> exactRom)
        {
            LoadedRom = exactRom.ToArray();
            return new PackedGameBoyMachine(
                LoadedRom,
                VisibleCameraByFrame,
                AudioDrawStateByFrame,
                platformerProgram,
                romBuild,
                scenario.SampleId == "audio-mixed-load");
        }
    }

    private sealed class PackedGameBoyMachine(
        byte[] exactRom,
        IDictionary<int, (int X, int Y)> visibleCameraByFrame,
        IDictionary<int, AudioMixedDrawState> audioDrawStateByFrame,
        GameBoyVideoProgram? platformerProgram,
        GameBoyRomBuildResult romBuild,
        bool isAudioMixedLoad) : IFunctionalRomMachine
    {
        private readonly GameBoyTestCpu cpu = new(exactRom)
        {
            AudioUpdateAddress = romBuild.AudioUpdateAddress(),
            Marks = romBuild.Report.CodeMarks,
            CycleAccurateLy = true,
            EnforceVblankVramWrites = true,
        };
        private int lastFrame;
        private int processedVramWrites;
        private int processedOamWrites;
        private int processedApuWrites;
        private readonly FunctionalCameraLifecycleTracker cameraLifecycle = new();
        private bool previousMusicActive;
        private bool previousSfxActive;
        private long musicStarts;
        private long musicCompletions;
        private long musicRestarts;
        private long sfxCompletions;
        private long sfxRestarts;
        private byte previousSfxStarts;
        private byte previousGameplayTick;
        private long gameplaySequence;
        private byte previousAudioServiceTick;
        private long audioServiceSequence;
        private readonly IReadOnlyDictionary<string, GameBoyRuntimeUserVariable> variables =
            (platformerProgram is not null ? romBuild.Report.UserVariables : null)
                ?.ToDictionary(variable => variable.Name, StringComparer.Ordinal)
            ?? new Dictionary<string, GameBoyRuntimeUserVariable>(StringComparer.Ordinal);
        private readonly GameBoyCompiledSpriteAsset? playerAsset = (platformerProgram is null ? null : Portable2DGameBoySpritePatterns.Of(platformerProgram.ObjectPatterns).AssetsByDisplayName)
            ?.Single(pair => pair.Key.EndsWith("PlayerSprite", StringComparison.Ordinal)).Value;

        public FunctionalFrameObservation ObserveInitial() => Observe(0);

        public FunctionalFrameObservation AdvanceFrame(int frame, IReadOnlySet<string> heldInputs)
        {
            if (frame != lastFrame + 1)
            {
                throw new InvalidOperationException($"Expected frame {lastFrame + 1}, received {frame}.");
            }

            // The buttons change as the frame's vertical blank starts, not at its line 0: the loop polls after its
            // WaitVBlank, in the blank or some lines past line 0, and reads the same buttons either way (#1725).
            cpu.RunUntilLy(144);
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
            if (isAudioMixedLoad)
            {
                var currentGameplayTick = VariableByte("gameplayTick");
                var delta = (byte)(currentGameplayTick - previousGameplayTick);
                gameplaySequence += delta;
                previousGameplayTick = currentGameplayTick;
                var currentAudioServiceTick = cpu.Wram(romBuild.RamAddress("packed camera.AudioTickCount"));
                audioServiceSequence += (byte)(currentAudioServiceTick - previousAudioServiceTick);
                previousAudioServiceTick = currentAudioServiceTick;
            }
            var heldCamera = (X: Word(romBuild.RamAddress("camera.XLow"), romBuild.RamAddress("camera.XHigh")), Y: Word(romBuild.RamAddress("camera.YLow"), romBuild.RamAddress("camera.YHigh")));
            (int X, int Y)? shownCamera = GameBoyShownCamera.LcdOn(cpu) ? GameBoyShownCamera.Read(cpu, romBuild, $"frame {frame}") : null;
            if (shownCamera is { } shown)
            {
                visibleCameraByFrame[frame] = shown;
            }

            var videoWrites = cpu.VramWrites.Skip(processedVramWrites).Select(VideoWrite).ToArray();
            var oamWrites = cpu.OamWrites.Skip(processedOamWrites).Select(OamWrite).ToArray();
            processedVramWrites = cpu.VramWrites.Count;
            processedOamWrites = cpu.OamWrites.Count;
            var state = new Dictionary<string, long>(StringComparer.Ordinal)
            {
                ["user0"] = cpu.Wram(0xC000),
                ["user1"] = cpu.Wram(0xC001),
                ["user2"] = cpu.Wram(0xC002),
                ["user3"] = cpu.Wram(0xC003),
                ["user4"] = cpu.Wram(0xC004),
                ["user5"] = cpu.Wram(0xC005),
            };
            if (shownCamera is { } shownSignals)
            {
                state["visibleCameraX"] = shownSignals.X;
                state["visibleCameraY"] = shownSignals.Y;
            }

            AddPlatformerState(state);
            AddAudioMixedState(frame, state);
            var sprites = CaptureSprites(frame);
            var shadowBank = cpu.Wram(GameBoyRuntimeMemoryLayout.Banking.ActualVisibleBank);
            var effectiveShadowBank = shadowBank == 0 ? 1 : shadowBank;
            var bank = new FunctionalBankObservation(
                cpu.CurrentRomBank,
                effectiveShadowBank,
                cpu.CurrentRomBank == effectiveShadowBank,
                "gb-mbc1");
            var camera = cameraLifecycle.Observe(
                isAudioMixedLoad ? (VariableWord("cameraX"), VariableWord("cameraY")) : heldCamera,
                shownCamera);

            var audioProgress = CaptureAudioProgress();
            return new FunctionalFrameObservation(
                frame,
                isAudioMixedLoad ? gameplaySequence : cpu.VBlankWaitCompletions,
                isAudioMixedLoad ? audioServiceSequence : cpu.AudioUpdateCalls,
                cpu.ResetCount,
                state,
                camera,
                bank,
                shownCamera is { } screen ? CaptureBackground(screen) : [],
                Sprites: sprites,
                VideoWrites: videoWrites,
                OamWrites: oamWrites,
                AudioProgress: audioProgress);
        }

        private void AddAudioMixedState(int frame, IDictionary<string, long> state)
        {
            if (!isAudioMixedLoad)
            {
                return;
            }

            foreach (var name in new[]
                     {
                         "playerX", "playerY", "cameraX", "cameraY", "grounded", "patrolX",
                         "gameplayTick", "audioTick", "sfxCount", "collisionProbeCount",
                         "playerScreenX", "playerScreenY", "playerFrame", "patrolScreenX", "patrolFrame",
                         "publishedPlayerScreenX", "publishedPlayerScreenY", "publishedPlayerFrame",
                         "publishedPatrolScreenX", "publishedPatrolFrame", "publishedPatrolLeft",
                     })
            {
                state[name] = variables[name].Size == 1 ? VariableByte(name) : VariableWord(name);
            }

            state["musicActive"] = cpu.Wram(romBuild.RamAddress("audio.MusicActive"));
            state["sfxActive"] = cpu.Wram(romBuild.RamAddress("audio.SfxActive"));
            audioDrawStateByFrame[frame] = new(
                VariableWord("publishedPlayerScreenX"),
                VariableWord("publishedPlayerScreenY"),
                VariableByte("publishedPlayerFrame"),
                VariableByte("publishedPatrolScreenX"),
                VariableByte("publishedPatrolFrame"),
                VariableByte("publishedPatrolLeft") != 0);
        }

        private FunctionalAudioProgressObservation? CaptureAudioProgress()
        {
            if (!isAudioMixedLoad)
            {
                return null;
            }

            var events = cpu.ApuWrites.Skip(processedApuWrites)
                .Select(write => new FunctionalAudioRegisterEvent("gb-apu", write.Register, write.Value))
                .ToArray();
            processedApuWrites = cpu.ApuWrites.Count;
            var musicActive = cpu.Wram(romBuild.RamAddress("audio.MusicActive")) != 0;
            var sfxActive = cpu.Wram(romBuild.RamAddress("audio.SfxActive")) != 0;
            UpdateLifecycle(musicActive, previousMusicActive, ref musicStarts, ref musicCompletions, ref musicRestarts);
            var sourceSfxStarts = VariableByte("sfxCount");
            var newSfxStarts = (byte)(sourceSfxStarts - previousSfxStarts);
            if (previousSfxActive)
            {
                sfxRestarts += newSfxStarts;
            }
            if (previousSfxActive && !sfxActive)
            {
                sfxCompletions++;
            }
            previousMusicActive = musicActive;
            previousSfxActive = sfxActive;
            previousSfxStarts = sourceSfxStarts;
            return new(
                cpu.ApuWrites.Count,
                events,
                new(musicActive, musicStarts, musicCompletions, musicRestarts),
                new(sfxActive, sourceSfxStarts, sfxCompletions, sfxRestarts),
                new(false, 0, 0, 0));
        }

        private static void UpdateLifecycle(
            bool active,
            bool previousActive,
            ref long starts,
            ref long completions,
            ref long restarts)
        {
            if (active && !previousActive) starts++;
            if (!active && previousActive) completions++;
            _ = restarts;
        }

        private void AddPlatformerState(IDictionary<string, long> state)
        {
            if (playerAsset is null || isAudioMixedLoad)
            {
                return;
            }

            var playerY = VariableWord("player.y");
            state["playerX"] = VariableWord("player.x");
            state["playerY"] = playerY;
            state["worldFootY"] = playerY + 31;
            state["grounded"] = VariableByte("player.grounded");
            state["jumpCount"] = VariableByte("player.jumpCount");
            state["landingCount"] = VariableByte("player.landingCount");
            state["gameplayResetCount"] = VariableByte("player.gameplayResetCount");
            state["supportProbeCount"] = VariableByte("player.supportProbeCount");
            state["wallContactCount"] = VariableByte("player.wallContactCount");
            state["sourceCameraX"] = VariableWord("view.x");
            state["sourceCameraY"] = VariableWord("view.y");
            state["displayEnabled"] = (cpu.IoRegister(0xFF40) & 0x80) != 0 ? 1 : 0;
        }

        private IReadOnlyList<FunctionalSpriteObservation>? CaptureSprites(int frame)
        {
            if (playerAsset is null)
            {
                return null;
            }

            var spriteCount = isAudioMixedLoad ? 2 : 1;
            var playerOamBytes = ReservedPieces(playerAsset) * 4;
            var usedOamBytes = playerOamBytes * spriteCount;
            var actualPlayer = ShownOam(Enumerable.Range(0, playerOamBytes)
                .Select(offset => (int)cpu.Oam((ushort)(0xFE00 + offset))));
            var actualPatrol = ShownOam(Enumerable.Range(playerOamBytes, isAudioMixedLoad ? playerOamBytes : 0)
                .Select(offset => (int)cpu.Oam((ushort)(0xFE00 + offset))));
            var actualUnused = Enumerable.Range(usedOamBytes, 160 - usedOamBytes)
                .Select(offset => (int)cpu.Oam((ushort)(0xFE00 + offset)))
                .ToArray();
            var result = new List<FunctionalSpriteObservation>
            {
                new("player", OamVisible(actualPlayer), actualPlayer, 0),
            };
            if (isAudioMixedLoad)
            {
                result.Add(new("patrol", OamVisible(actualPatrol), actualPatrol, ReservedPieces(playerAsset)));
            }
            result.Add(new("unused-oam", OamVisible(actualUnused), actualUnused, ReservedPieces(playerAsset) * spriteCount));
            return result;
        }

        private int VariableWord(string name) => VariableByte(name) | (VariableByte(name, 1) << 8);

        private byte VariableByte(string name, int offset = 0) => cpu.Wram(checked((ushort)(variables[name].Address + offset)));

        private static bool OamVisible(IReadOnlyList<int> oam) =>
            oam.Chunk(4).Any(piece => piece[0] is > 0 and < 160);

        private IReadOnlyList<FunctionalBackgroundObservation> CaptureBackground((int X, int Y) camera)
        {
            var width = camera.X % 8 == 0 ? 20 : 21;
            var height = camera.Y % 8 == 0 ? 18 : 19;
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

        private int Word(ushort low, ushort high) => cpu.Wram(low) | (cpu.Wram(high) << 8);

        private static FunctionalVideoWriteObservation VideoWrite(VramWrite write) => new(
            "gb-vram",
            write.Address,
            !write.Unsafe,
            Timing(write.Cycles, write.Ly, write.LcdEnabled));

        private static FunctionalOamWriteObservation OamWrite(RetroSharp.GameBoy.Testing.OamWrite write) => new(
            write.Address,
            !write.Unsafe,
            Timing(write.Cycles, write.Ly, write.LcdEnabled));

        private static FunctionalWriteTimingObservation Timing(long cycles, byte ly, bool lcdEnabled) => new(
            cycles,
            ly,
            (int)(cycles % 456),
            !lcdEnabled ? "lcd-off" : ly >= 144 ? "vblank" : "visible",
            lcdEnabled);
    }

    private sealed class AuthoredTiledBackgroundOracle(
        GameBoyTiledMap map,
        PackedGameBoyMachineFactory factory,
        GameBoyVideoProgram? platformerProgram,
        FunctionalScenario scenario) : IFunctionalFrameOracle
    {
        private readonly GameBoyCompiledSpriteAsset? playerAsset = (platformerProgram is null ? null : Portable2DGameBoySpritePatterns.Of(platformerProgram.ObjectPatterns).AssetsByDisplayName)
            ?.Single(pair => pair.Key.EndsWith("PlayerSprite", StringComparison.Ordinal)).Value;
        private readonly PlatformerLandingReferenceTimeline? platformerTimeline = platformerProgram is null || scenario.SampleId != "platformer-landing"
            ? null
            : new PlatformerLandingReferenceTimeline(
                scenario,
                cameraY: 176);

        public FunctionalFrameExpectation ExpectedFrame(int frame)
        {
            var camera = factory.VisibleCameraByFrame[frame];
            var width = camera.X % 8 == 0 ? 20 : 21;
            var height = camera.Y % 8 == 0 ? 18 : 19;
            // A camera no call moves horizontally shows a scene narrower than the screen centred, from the image (#3626).
            var startColumn = map.Width < 20 ? SdkCameraStreamPlan.StartColumn(map.Width, 20, 1) : camera.X / 8;
            var startRow = camera.Y / 8;
            return new FunctionalFrameExpectation(
                frame,
                Enumerable.Range(0, height)
                    .SelectMany(y => Enumerable.Range(0, width).Select(x =>
                        new FunctionalBackgroundExpectation(
                            $"screen:{x:D2},{y:D2}",
                            AuthoredTile(startColumn + x, startRow + y),
                            0xE4)))
                    .ToArray(),
                Sprites(frame));
        }

        private IReadOnlyList<FunctionalSpriteExpectation>? Sprites(int frame)
        {
            if (playerAsset is null)
            {
                return null;
            }

            if (scenario.SampleId == "audio-mixed-load")
            {
                return AudioMixedSprites(frame);
            }

            if (platformerTimeline is null)
            {
                return null;
            }

            var state = platformerTimeline.ExpectedDrawState(frame);
            var screenX = state.PlayerX - state.CameraX;
            var screenY = state.PlayerY - state.CameraY;
            var spriteFrame = state.Grounded ? 0 : 4;
            var expectedPlayer = DrawnOam(playerAsset, playerAsset.Frames[spriteFrame].Pieces.SelectMany(piece =>
            {
                var pieceX = state.FlipX
                    ? playerAsset.LogicalWidth - 8 - piece.XOffset
                    : piece.XOffset;
                return new[]
                {
                    screenY + piece.YOffset + 16,
                    screenX + pieceX + 8,
                    playerAsset.PlacedTile(piece),
                    state.FlipX ? 0x20 : 0,
                };
            }));
            return
            [
                new FunctionalSpriteExpectation("player", OamVisible(expectedPlayer), expectedPlayer, 0),
                new FunctionalSpriteExpectation(
                    "unused-oam",
                    false,
                    Enumerable.Repeat(0, 160 - expectedPlayer.Length).ToArray(),
                    ReservedPieces(playerAsset)),
            ];
        }

        private IReadOnlyList<FunctionalSpriteExpectation> AudioMixedSprites(int frame)
        {
            var state = factory.AudioDrawStateByFrame[frame];
            var player = SpriteOam(state.PlayerX, state.PlayerY, state.PlayerFrame, false);
            var patrol = SpriteOam(state.PatrolX, 96, state.PatrolFrame, state.PatrolFlipX);
            return
            [
                new("player", OamVisible(player), player, 0),
                new("patrol", OamVisible(patrol), patrol, ReservedPieces(playerAsset!)),
                new(
                    "unused-oam",
                    false,
                    Enumerable.Repeat(0, 160 - player.Length - patrol.Length).ToArray(),
                    ReservedPieces(playerAsset!) * 2),
            ];
        }

        private int[] SpriteOam(int screenX, int screenY, int spriteFrame, bool flipX) =>
            DrawnOam(playerAsset!, playerAsset!.Frames[spriteFrame].Pieces.SelectMany(piece =>
            {
                var pieceX = flipX
                    ? playerAsset.LogicalWidth - 8 - piece.XOffset
                    : piece.XOffset;
                return new[]
                {
                    screenY + piece.YOffset + 16,
                    screenX + pieceX + 8,
                    playerAsset.PlacedTile(piece),
                    flipX ? 0x20 : 0,
                };
            }));

        private static bool OamVisible(IReadOnlyList<int> oam) =>
            oam.Chunk(4).Any(piece => piece[0] is > 0 and < 160);

        // A scene narrower than the screen's 20 columns shows once, centred, with the blank tile beside it (#3523, #3626).
        private int AuthoredTile(int x, int y) =>
            map.Width < 20 && (x < 0 || x >= map.Width) ? 0 : map.WorldTileIds[y % map.Height * map.Width + x % map.Width];
    }
}
