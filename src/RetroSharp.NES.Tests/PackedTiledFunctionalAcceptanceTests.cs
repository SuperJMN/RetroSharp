namespace RetroSharp.NES.Tests;

using RetroSharp.FunctionalAcceptance;
using RetroSharp.Sdk.Portable2D.NES;
using RetroSharp.TestFixtures;
using Xunit;
using Xunit.Abstractions;

[LongRunning]
public sealed class PackedTiledFunctionalAcceptanceTests(ITestOutputHelper output)
{
    // The hardware scroll Y of the bottom-aligned canaries: the 30-row band less the screen's 30, in
    // pixels, plus the 8-pixel bottom-overscan inset (#1363).
    private const byte ExpectedBottomAlignedScrollY = 0 + 8;

    public static TheoryData<string, string, string, string, string> ProductionSamples => new()
    {
        { "tiled-hscroll-short", "samples/tiled-hscroll/hscroll-short.rcs", "samples/tiled-hscroll/assets/maps/stage1-short.tmj", "samples/tiled-hscroll/hscroll-short.nes", "validation/scenarios/tiled-hscroll-short.nes.json" },
        { "tiled-hscroll-full", "samples/tiled-hscroll/hscroll-full.rcs", "samples/tiled-hscroll/assets/maps/stage1-full.tmj", "samples/tiled-hscroll/hscroll-full.nes", "validation/scenarios/tiled-hscroll-full.nes.json" },
        { "tiled-hscroll-offset", "samples/tiled-hscroll/hscroll-offset.rcs", "samples/tiled-hscroll/assets/maps/stage1-full.tmj", "samples/tiled-hscroll/hscroll-offset.nes", "validation/scenarios/tiled-hscroll-offset.nes.json" },
        { "tiled-stage1-diagonal-speed-sweep", "samples/tiled-hscroll/stage1-diagonal-speed-sweep.rcs", "samples/shared/platformer-assets/maps/stage1.tmx", "samples/tiled-hscroll/stage1-diagonal-speed-sweep.nes", "validation/scenarios/tiled-stage1-diagonal-speed-sweep.nes.json" },
        { "tiled-vertical-scroll", "samples/tiled-vertical-scroll/vertical-scroll.rcs", "samples/tiled-vertical-scroll/assets/maps/vertical-scroll.tmj", "samples/tiled-vertical-scroll/vertical-scroll.nes", "validation/scenarios/tiled-vertical-scroll.nes.json" },
        { "tiled-cross-target-2d-scroll", "samples/tiled-cross-target-2d-scroll/cross-target-2d-scroll.rcs", "samples/tiled-cross-target-2d-scroll/assets/maps/cross-target-2d-scroll.tmj", "samples/tiled-cross-target-2d-scroll/cross-target-2d-scroll.nes", "validation/scenarios/tiled-cross-target-2d-scroll.nes.json" },
        { "deadzone-follow", "samples/deadzone-follow/deadzone.rcs", "samples/deadzone-follow/assets/maps/deadzone.tmj", "samples/deadzone-follow/deadzone.nes", "validation/scenarios/deadzone-follow.nes.json" },
        { "platformer-landing", "samples/platformer-landing/src/main.rcs", "samples/platformer-landing/assets/maps/platformer-landing.tmj", "samples/platformer-landing/bin/platformer-landing.nes", "validation/scenarios/platformer-landing.nes.json" },
    };

    [Fact]
    public void Audio_mixed_load_rom_passes_packed_functional_acceptance()
    {
        var (source, directory) = AudioMixedLoadSource();
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, directory, null, [Portable2DTestLibrary.Import]);
        CheckAudioMixedLoad(source, directory, build);
    }

    // Keep exercising bank restoration even when the production ROM fits mapper 0.
    [Fact]
    public void Audio_mixed_load_restores_banks_during_playback_on_mmc3()
    {
        var (source, directory) = AudioMixedLoadSource();
        var build = ExplicitPortable2DTestHost.Nes.CompileSourceForMmc3TvromTestsWithReport(source, directory, null, [Portable2DTestLibrary.Import]);
        Assert.Equal("nes-mmc3-tvrom-v1", build.Report.SelectedProfile);
        CheckAudioMixedLoad(source, directory, build);
    }

    private static (string Source, string Directory) AudioMixedLoadSource() =>
        (File.ReadAllText(TestRepository.File("samples/audio-mixed-load/src/main.rcs")), TestRepository.Directory("samples/audio-mixed-load"));

    private void CheckAudioMixedLoad(string source, string sourceDirectory, NesRomBuildResult build)
    {
        var program = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
            source,
            sourceDirectory,
            null,
            [Portable2DTestLibrary.Import],
            null).VideoProgram;
        var romRelativePath = "samples/audio-mixed-load/bin/audio-mixed-load.nes";
        var rom = build.Rom;
        var soundEffect = Assert.Single(program.LibraryAudio().SoundEffectAssetsInLoadOrder);
        var soundEffectFrames = 0;
        for (var offset = 0; soundEffect.Data[offset] != 0xFF; soundEffectFrames++)
        {
            offset += 1 + soundEffect.Data[offset] * 2;
        }
        Assert.True(soundEffectFrames > 0);
        Assert.InRange(soundEffect.LingerFrames, 0, 30);
        Assert.Equal(
            1_282,
            Assert.Single(program.LibraryAudio().MusicAssetsInLoadOrder).DpcmBlocks.Sum(block => block.Data.Length));
        output.WriteLine(
            $"NES SFX lifecycle: registerFrames={soundEffectFrames}, lingerFrames={soundEffect.LingerFrames}");

        var map = program.LibraryMap()?.LoweredWorld
            ?? throw new InvalidOperationException("The audio-mixed-load sample must retain its authored packed scene.");
        var scenario = FunctionalScenarioLoader.Load(TestRepository.File("validation/scenarios/audio-mixed-load.nes.json"));
        Assert.Equal("audio-mixed-load", scenario.SampleId);
        var factory = new AudioMixedLoadNesMachineFactory(program, build.Report);
        var adapter = new NesFunctionalRomAdapter(
            factory,
            new FunctionalAdapterCapabilities(
                GameplayTicks: true,
                AudioService: true,
                AudioProgress: true,
                InputTimeline: true,
                CameraLifecycle: true,
                Background: true,
                SpriteOam: true,
                BankRestoration: true,
                VideoWriteTiming: true));

        var report = FunctionalScenarioRunner.Run(
            scenario,
            new FunctionalRomArtifact(romRelativePath, rom),
            adapter,
            new AuthoredTiledBackgroundOracle(map, factory.VisibleCameraByFrame, program, scenario));

        output.WriteLine($"{report.ScenarioId}: {report.Summary}");
        foreach (var check in report.TimingChecks)
        {
            output.WriteLine($"{check.Metric}: observed={check.Observed:0.###} limit={check.Limit:0.###} headroom={check.Headroom:0.###}");
        }
        foreach (var failure in report.IntegrityFailures.Where(failure => failure.Code.StartsWith("audio-", StringComparison.Ordinal)))
        {
            output.WriteLine($"{failure.Code}: {failure.Detail}");
        }
        var apuEvents = report.FrameEvidence
            .SelectMany(evidence => evidence.Observed.AudioProgress?.RegisterEvents ?? [])
            .ToArray();
        Assert.Contains(apuEvents, item => item.Address == 0x4010);
        Assert.Contains(apuEvents, item => item.Address == 0x4012);
        Assert.Contains(apuEvents, item => item.Address == 0x4013);
        Assert.Contains(apuEvents, item => item.Address == 0x4015 && (item.Value & 0x10) != 0);
        Assert.True(report.Passed, Diagnostic(report));
        Assert.Equal(rom, factory.LoadedRom);
        Assert.Equal(1, factory.ResetCount);
        Assert.All(report.TimingChecks, check => Assert.True(check.Passed, check.Metric));
        Assert.Empty(report.IntegrityFailures);
    }

    [Theory]
    [MemberData(nameof(ProductionSamples))]
    public void Production_rom_passes_packed_tiled_functional_acceptance(
        string sampleId,
        string sourceRelativePath,
        string mapRelativePath,
        string romRelativePath,
        string scenarioRelativePath)
    {
        var isHorizontalScrollCanary = sampleId.StartsWith("tiled-hscroll-", StringComparison.Ordinal);
        var usesBottomOverscanInset = sampleId is "tiled-hscroll-short" or "tiled-hscroll-full";
        var sourcePath = TestRepository.File(sourceRelativePath);
        var sourceDirectory = sampleId == "platformer-landing"
            ? Path.GetDirectoryName(Path.GetDirectoryName(sourcePath))
            : Path.GetDirectoryName(sourcePath);
        sourceDirectory = sourceDirectory
            ?? throw new InvalidOperationException($"Could not locate '{sourceRelativePath}'.");
        var source = File.ReadAllText(sourcePath);
        NesVideoProgram? platformerProgram = null;
        NesRomBuildReport? platformerBuildReport = null;
        NesRomBuildResult build;
        if (sampleId == "platformer-landing")
        {
            platformerProgram = ExplicitPortable2DTestHost.Nes.PrepareVideoProgram(
                source,
                sourceDirectory,
                null,
                [Portable2DTestLibrary.Import],
                null).VideoProgram;
            build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(
                source,
                sourceDirectory,
                null,
                [Portable2DTestLibrary.Import],
                null);
            platformerBuildReport = build.Report;
        }
        else
        {
            build = ExplicitPortable2DTestHost.Nes.CompileSourceWithReport(source, sourceDirectory);
        }

        var regeneratedRom = build.Rom;
        var map = platformerProgram?.LibraryMap()?.LoweredWorld
            ?? NesTiledWorldImporter.Load(TestRepository.File(mapRelativePath), NesVideoProgram.FirstSpriteTile);
        Assert.True(map.Width > 0);
        Assert.InRange(map.Height, 1, 60);
        if (isHorizontalScrollCanary)
        {
            Assert.All(map.WorldFlags, flags => Assert.Equal(0, (int)flags));
        }

        var scenario = FunctionalScenarioLoader.Load(TestRepository.File(scenarioRelativePath));
        Assert.Equal(sampleId, scenario.SampleId);
        var factory = new PackedNesMachineFactory(build.Report, platformerProgram, platformerBuildReport);
        var adapter = new NesFunctionalRomAdapter(
            factory,
            new FunctionalAdapterCapabilities(
                GameplayTicks: true,
                InputTimeline: sampleId == "platformer-landing",
                CameraLifecycle: true,
                BankRestoration: true,
                Background: true,
                SpriteOam: sampleId == "platformer-landing",
                VideoWriteTiming: true));
        var report = FunctionalScenarioRunner.Run(
            scenario,
            new FunctionalRomArtifact(romRelativePath, regeneratedRom),
            adapter,
            new AuthoredTiledBackgroundOracle(map, factory.VisibleCameraByFrame, platformerProgram, scenario, emptyBelowMap: usesBottomOverscanInset));

        output.WriteLine($"{report.ScenarioId}: {report.Summary}");
        foreach (var check in report.TimingChecks)
        {
            output.WriteLine($"{check.Metric}: observed={check.Observed:0.###} limit={check.Limit:0.###} headroom={check.Headroom:0.###}");
        }

        Assert.True(report.Passed, Diagnostic(report));
        Assert.Equal(regeneratedRom, factory.LoadedRom);
        Assert.Equal(1, factory.ResetCount);
        Assert.All(report.TimingChecks, check => Assert.True(check.Passed, check.Metric));
        Assert.Empty(report.IntegrityFailures);
        Assert.Equal(0, report.Summary.BankRestorationFailures);
        Assert.Equal(0, report.Summary.UnsafeVideoWrites);
        Assert.Equal(0, report.Summary.UnsafeOamWrites);
        Assert.Equal(0, report.Summary.BackgroundMismatches);
        foreach (var (game, shown) in ShownCameraAxes.GetValueOrDefault(sampleId, []))
        {
            foreach (var checkpoint in scenario.Checkpoints)
            {
                var signals = Assert.Single(report.FrameEvidence, evidence => evidence.Observed.Frame == checkpoint.Frame).Observed.StateSignals!;
                // The screen shows the camera the last frame committed, and the game may have stepped it once
                // since the commit: the shown camera trails the game's camera by up to two one-pixel steps.
                Assert.InRange(Math.Abs(signals[game] - signals[shown]), 0, 2);
            }
        }

        if (usesBottomOverscanInset)
        {
            var visibleTrajectory = factory.VisibleCameraByFrame
                .OrderBy(item => item.Key)
                .Select(item => item.Value.X)
                .ToArray();
            var maximumCameraX = checked(map.Width * 8 - 256);
            Assert.Contains(maximumCameraX, visibleTrajectory);
            var rightmost = Array.IndexOf(visibleTrajectory, maximumCameraX);
            Assert.Contains(visibleTrajectory[(rightmost + 1)..], x => x < maximumCameraX);

            var firstCheckpointFrame = scenario.Checkpoints.Min(checkpoint => checkpoint.Frame);
            var appliedScrollY = factory.AppliedScrollYByFrame
                // The checkpoint establishes the retained logical camera. The
                // following physical frame is the first hardware publication
                // required to carry the bottom-overscan inset.
                .Where(item => item.Frame > firstCheckpointFrame)
                .ToArray();
            Assert.NotEmpty(appliedScrollY);
            Assert.All(appliedScrollY, item => Assert.Equal(ExpectedBottomAlignedScrollY, item.Y));
        }

        if (sampleId == "tiled-hscroll-offset")
        {
            var observedPpuSpaces = report.FrameEvidence
                .SelectMany(evidence => evidence.Observed.VideoWrites ?? [])
                .Select(write => write.Space)
                .ToHashSet(StringComparer.Ordinal);
            // The canary scrolls to x 160, past the 64 columns the nametables hold from boot, so its lead streams
            // columns ahead of the camera and back in on the return (ADR 0015).
            Assert.Contains("nes-ppu-$2000", observedPpuSpaces);
            Assert.Contains("nes-ppu-$2005", observedPpuSpaces);
            Assert.Contains("nes-ppu-$2006", observedPpuSpaces);
            Assert.Contains("nes-ppu-$2007", observedPpuSpaces);

            var cadenceStart = Assert.Single(scenario.Checkpoints).Frame;
            var appliedScrollCadence = factory.AppliedScrollXByFrame
                // The checkpoint frame establishes the starting scroll; the
                // following physical frames are the held-right cadence.
                .Where(item => item.Frame > cadenceStart)
                .ToArray();
            Assert.True(
                appliedScrollCadence.Length > 32,
                "Cadence coverage must cross at least one streamed tile boundary.");
            Assert.All(
                factory.VisibleCameraByFrame.Where(item => item.Key > cadenceStart),
                item => Assert.Equal(80, item.Value.Y));

            var visibleTrajectory = factory.VisibleCameraByFrame
                .Where(item => item.Key > cadenceStart)
                .OrderBy(item => item.Key)
                .Select(item => item.Value.X)
                .ToArray();
            var reversalIndex = Array.IndexOf(visibleTrajectory, 160);
            Assert.True(reversalIndex >= 0, "The non-zero-Y canary must reach its right reversal edge.");
            Assert.Contains(0, visibleTrajectory[(reversalIndex + 1)..]);

            var cadenceDeltas = appliedScrollCadence
                .Zip(appliedScrollCadence.Skip(1))
                .Select(pair => (byte)(pair.Second.X - pair.First.X))
                .ToArray();
            Assert.Contains((byte)1, cadenceDeltas);
            Assert.Contains(byte.MaxValue, cadenceDeltas);
            foreach (var (previous, current) in appliedScrollCadence.Zip(appliedScrollCadence.Skip(1)))
            {
                var elapsedPhysicalFrames = current.Frame - previous.Frame;
                var forwardPixels = (byte)(current.X - previous.X);
                var backwardPixels = (byte)(previous.X - current.X);
                Assert.True(
                    Math.Min(forwardPixels, backwardPixels) <= elapsedPhysicalFrames,
                    $"Applied PPUSCROLL X must move by at most one pixel per physical frame after framing; "
                    + $"frame {previous.Frame} was {previous.X}, frame {current.Frame} was {current.X}.");
            }
        }
    }

    // The game's camera and the camera the screen shows, per axis, of the samples whose camera moves at every
    // checkpoint.
    private static readonly Dictionary<string, (string Game, string Shown)[]> ShownCameraAxes = new(StringComparer.Ordinal)
    {
        ["tiled-vertical-scroll"] = [("user0", "visibleCameraY")],
        ["tiled-cross-target-2d-scroll"] = [("user0", "visibleCameraX"), ("user2", "visibleCameraY")],
        ["deadzone-follow"] = [("user2", "visibleCameraX"), ("user3", "visibleCameraY")],
    };

    // The camera the PPU shows, or none while it shows no background.
    private static (int X, int Y)? ShownCamera(NesTestCpu cpu, NesRomBuildReport buildReport) =>
        (cpu.PpuMask & 0x08) != 0 ? NesShownCamera.Read(cpu, buildReport) : null;

    private static void AddShownCamera(IDictionary<string, long> state, (int X, int Y)? shownCamera)
    {
        if (shownCamera is { } shown)
        {
            state["visibleCameraX"] = shown.X;
            state["visibleCameraY"] = shown.Y;
        }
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

    // What OAM shows of each piece: one below the screen is hidden, whatever its other bytes hold.
    private static int[] ShownOam(IEnumerable<int> oam) =>
        oam.Chunk(4).SelectMany(piece => piece[0] < 239 ? piece : [255, 255, 255, 255]).ToArray();

    private sealed class AudioMixedLoadNesMachineFactory(
        NesVideoProgram program,
        NesRomBuildReport buildReport) : IFunctionalRomMachineFactory
    {
        public byte[]? LoadedRom { get; private set; }

        public int ResetCount { get; private set; }

        public Dictionary<int, (int X, int Y)> VisibleCameraByFrame { get; } = [];

        public IFunctionalRomMachine Create(ReadOnlyMemory<byte> exactRom)
        {
            LoadedRom = exactRom.ToArray();
            return new AudioMixedLoadNesMachine(
                LoadedRom,
                VisibleCameraByFrame,
                program,
                buildReport,
                resetCount => ResetCount = resetCount);
        }
    }

    private sealed class AudioMixedLoadNesMachine(
        byte[] exactRom,
        IDictionary<int, (int X, int Y)> visibleCameraByFrame,
        NesVideoProgram program,
        NesRomBuildReport buildReport,
        Action<int> publishResetCount) : IFunctionalRomMachine
    {
        private readonly NesTestCpu cpu = new(exactRom);
        private readonly IReadOnlyDictionary<string, NesRuntimeUserVariable> variables =
            buildReport.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal);
        private readonly NesCompiledSpriteAsset playerAsset = Portable2DNesSpritePatterns.Of(program.ObjectPatterns).AssetsByDisplayName
            .Single(pair => pair.Key.EndsWith("PlayerSprite", StringComparison.Ordinal)).Value;
        private readonly NesDpcmPlaybackTracker dpcm = new();
        private int lastFrame;
        private int processedPpuWrites;
        private int processedOamWrites;
        private int processedApuWrites;
        private readonly FunctionalCameraLifecycleTracker cameraLifecycle = new();
        private long registerEventCount;
        private bool previousMusicActive;
        private bool previousSfxActive;
        private long musicStarts;
        private long musicCompletions;
        private long musicRestarts;
        private long sfxStarts;
        private long sfxCompletions;
        private long sfxRestarts;
        private byte previousSourceSfxStarts;
        private byte previousGameplayTick;
        private byte previousAudioTick;
        private long gameplayTicks;
        private long audioTicks;

        public FunctionalFrameObservation ObserveInitial()
        {
            cpu.RunFrames(0);
            return Observe(0);
        }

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

        public void Dispose() => publishResetCount(cpu.ResetCount);

        private FunctionalFrameObservation Observe(int frame)
        {
            var shownCamera = ShownCamera(cpu, buildReport);
            if (shownCamera is { } shown)
            {
                visibleCameraByFrame[frame] = shown;
            }

            var rawPpuWrites = cpu.PpuWrites.Skip(processedPpuWrites).ToArray();
            var videoWrites = rawPpuWrites
                .Where(write => write.Register is 0x2000 or 0x2005 or 0x2006 or 0x2007)
                .Select(VideoWrite)
                .ToArray();
            var oamWrites = cpu.OamWrites.Skip(processedOamWrites).Select(OamWrite).ToArray();
            processedPpuWrites = cpu.PpuWrites.Count;
            processedOamWrites = cpu.OamWrites.Count;

            var rawApuWrites = cpu.ApuWrites.Skip(processedApuWrites).Where(IsApuRegister).ToArray();
            var registerEvents = rawApuWrites
                .Select(write => new FunctionalAudioRegisterEvent("nes-apu", write.Register, write.Value))
                .ToArray();
            processedApuWrites = cpu.ApuWrites.Count;
            registerEventCount += registerEvents.Length;
            dpcm.Observe(rawApuWrites, cpu.Cycles);
            var sourceGameplayTick = VariableByte("gameplayTick");
            var sourceAudioTick = VariableByte("audioTick");
            gameplayTicks += (byte)(sourceGameplayTick - previousGameplayTick);
            audioTicks += (byte)(sourceAudioTick - previousAudioTick);
            previousGameplayTick = sourceGameplayTick;
            previousAudioTick = sourceAudioTick;

            var state = new Dictionary<string, long>(StringComparer.Ordinal)
            {
                ["playerX"] = VariableWord("playerX"),
                ["playerY"] = VariableWord("playerY"),
                ["cameraX"] = VariableWord("cameraX"),
                ["cameraY"] = VariableWord("cameraY"),
                ["grounded"] = VariableByte("grounded"),
                ["patrolX"] = VariableByte("patrolX"),
                ["gameplayTick"] = sourceGameplayTick,
                ["audioTick"] = sourceAudioTick,
                ["sfxCount"] = VariableByte("sfxCount"),
                ["collisionProbeCount"] = VariableByte("collisionProbeCount"),
            };
            AddShownCamera(state, shownCamera);

            var musicActive = cpu.Ram(buildReport.RamAddress("audio.MusicOrderPointerHigh")) != 0;
            var sfxActive = cpu.Ram(buildReport.RamAddress("audio.SfxActive")) != 0;
            UpdateLifecycle(
                musicActive,
                previousMusicActive,
                ref musicStarts,
                ref musicCompletions,
                ref musicRestarts);
            var sourceSfxStarts = VariableByte("sfxCount");
            var newSfxStarts = (byte)(sourceSfxStarts - previousSourceSfxStarts);
            sfxStarts += newSfxStarts;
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
            previousSourceSfxStarts = sourceSfxStarts;
            state["musicActive"] = musicActive ? 1 : 0;
            state["sfxActive"] = sfxActive ? 1 : 0;
            state["dpcmActive"] = dpcm.Active ? 1 : 0;

            var camera = cameraLifecycle.Observe(
                (Word(buildReport.RamAddress("camera.X"), buildReport.RamAddress("camera.XHigh")),
                    Word(buildReport.RamAddress("camera.Y"), buildReport.RamAddress("camera.YHigh"))),
                shownCamera);
            var bank = new FunctionalBankObservation(
                cpu.CurrentR6Bank,
                cpu.Ram(NesRuntimeMemoryLayout.Banking.Mmc3R6Shadow),
                cpu.CurrentR6Bank == cpu.Ram(NesRuntimeMemoryLayout.Banking.Mmc3R6Shadow),
                "nes-prg-r6");
            var audioProgress = new FunctionalAudioProgressObservation(
                registerEventCount,
                registerEvents,
                new(musicActive, musicStarts, musicCompletions, musicRestarts),
                new(sfxActive, sfxStarts, sfxCompletions, sfxRestarts),
                new(dpcm.Active, dpcm.Starts, dpcm.Completions, dpcm.Restarts));

            return new FunctionalFrameObservation(
                frame,
                gameplayTicks,
                audioTicks,
                cpu.ResetCount,
                state,
                camera,
                bank,
                shownCamera is { } screen ? CaptureBackground(screen) : [],
                Sprites: CaptureSprites(),
                VideoWrites: videoWrites,
                OamWrites: oamWrites,
                AudioProgress: audioProgress);
        }

        private IReadOnlyList<FunctionalSpriteObservation> CaptureSprites()
        {
            var metaspriteBytes = playerAsset.Pieces.Count * 4;
            var usedBytes = metaspriteBytes * 2;
            var player = ShownOam(Enumerable.Range(0, metaspriteBytes).Select(offset => (int)cpu.Oam((byte)offset)));
            var patrol = ShownOam(Enumerable.Range(metaspriteBytes, metaspriteBytes).Select(offset => (int)cpu.Oam((byte)offset)));
            var unused = Enumerable.Range(usedBytes, 256 - usedBytes).Select(offset => (int)cpu.Oam((byte)offset)).ToArray();
            return
            [
                new("player", OamVisible(player), player, 0),
                new("patrol", OamVisible(patrol), patrol, playerAsset.Pieces.Count),
                new("unused-oam", OamVisible(unused), unused, playerAsset.Pieces.Count * 2),
            ];
        }

        private IReadOnlyList<FunctionalBackgroundObservation> CaptureBackground((int X, int Y) camera)
        {
            var width = camera.X % 8 == 0 ? 32 : 33;
            var height = camera.Y % 8 == 0 ? 30 : 31;
            var startColumn = camera.X / 8;
            var startRow = camera.Y / 8;
            return Enumerable.Range(0, height)
                .SelectMany(y => Enumerable.Range(0, width).Select(x =>
                    new FunctionalBackgroundObservation(
                        $"screen:{x:D2},{y:D2}",
                        cpu.PpuVram(BackgroundAddress(startColumn + x, startRow + y)),
                        ObservedPaletteIdentity(startColumn + x, startRow + y))))
                .ToArray();
        }

        private ushort BackgroundAddress(int x, int y)
        {
            var cell = BackgroundCell(x, y);
            return (ushort)(cell.NameTable + cell.Row * 32 + cell.Column);
        }

        private int ObservedPaletteIdentity(int x, int y)
        {
            var cell = BackgroundCell(x, y);
            var attributeAddress = (ushort)(cell.NameTable + 0x3C0 + (cell.Row / 4 * 8) + (cell.Column / 4));
            var shift = ((cell.Row & 2) != 0 ? 4 : 0) + ((cell.Column & 2) != 0 ? 2 : 0);
            var paletteSlot = (cpu.PpuVram(attributeAddress) >> shift) & 0x03;
            var colors = Enumerable.Range(0, 4)
                .Select(offset => (int)cpu.PpuVram((ushort)(0x3F00 + paletteSlot * 4 + offset)))
                .ToArray();
            return PaletteIdentity(paletteSlot, colors);
        }

        private static (ushort NameTable, int Column, int Row) BackgroundCell(int x, int y)
        {
            var column = Mod(x, 64);
            var row = Mod(y, 60);
            return (
                (ushort)(0x2000 + row / 30 * 0x800 + column / 32 * 0x400),
                column % 32,
                row % 30);
        }

        private static bool OamVisible(IReadOnlyList<int> oam) =>
            oam.Chunk(4).Any(piece => piece[0] < 239);

        private FunctionalVideoWriteObservation VideoWrite(NesPpuWrite write)
        {
            var timing = Timing(write.Cycle, write.RenderingEnabled);
            return new(
                $"nes-ppu-${write.Register:X4}",
                write.VramAddress ?? write.Register,
                !cpu.IsUnsafe(write),
                timing);
        }

        private FunctionalOamWriteObservation OamWrite(NesOamWrite write)
        {
            var timing = Timing(write.Cycle, write.RenderingEnabled);
            return new(
                write.Address,
                !cpu.IsUnsafe(write),
                timing);
        }

        private FunctionalWriteTimingObservation Timing(long cycle, bool renderingEnabled)
        {
            var position = cpu.PpuTiming(cycle, renderingEnabled);
            return new(cycle, position.Scanline, position.Dot, position.Phase, renderingEnabled);
        }

        private int VariableWord(string name) => VariableByte(name) | (VariableByte(name, 1) << 8);

        private byte VariableByte(string name, int offset = 0) =>
            cpu.Ram(checked((ushort)(variables[name].Address + offset)));

        private int Word(ushort low, ushort high) => cpu.Ram(low) | (cpu.Ram(high) << 8);

        private static bool IsApuRegister(NesApuWrite write) =>
            write.Register is >= 0x4000 and <= 0x4013 or 0x4015 or 0x4017;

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
    }

    private sealed class NesDpcmPlaybackTracker
    {
        private static readonly int[] NtscPeriods =
            [428, 380, 340, 320, 286, 254, 226, 214, 190, 160, 142, 128, 106, 85, 72, 54];
        private byte control;
        private byte length;
        private long endCycle;

        public bool Active { get; private set; }

        public long Starts { get; private set; }

        public long Completions { get; private set; }

        public long Restarts { get; private set; }

        public void Observe(IReadOnlyList<NesApuWrite> writes, long currentCycle)
        {
            foreach (var write in writes)
            {
                AdvanceTo(write.Cycle);
                switch (write.Register)
                {
                    case 0x4010:
                        control = write.Value;
                        break;
                    case 0x4013:
                        length = write.Value;
                        break;
                    case 0x4015 when (write.Value & 0x10) == 0:
                        if (Active)
                        {
                            Active = false;
                            Completions++;
                        }
                        break;
                    case 0x4015 when !Active:
                        Active = true;
                        Starts++;
                        endCycle = checked(write.Cycle + DurationCycles());
                        break;
                }
            }

            AdvanceTo(currentCycle);
        }

        private void AdvanceTo(long cycle)
        {
            while (Active && cycle >= endCycle)
            {
                Completions++;
                if ((control & 0x40) == 0)
                {
                    Active = false;
                    return;
                }

                endCycle = checked(endCycle + DurationCycles());
            }
        }

        private long DurationCycles() => checked(((long)length * 16 + 1) * 8 * NtscPeriods[control & 0x0F]);
    }

    private sealed class PackedNesMachineFactory(
        NesRomBuildReport buildReport,
        NesVideoProgram? platformerProgram = null,
        NesRomBuildReport? platformerBuildReport = null) : IFunctionalRomMachineFactory
    {
        public byte[]? LoadedRom { get; private set; }

        public int ResetCount { get; private set; }

        public Dictionary<int, (int X, int Y)> VisibleCameraByFrame { get; } = [];

        public List<(int Frame, int Y)> AppliedScrollYByFrame { get; } = [];

        public List<(int Frame, int X)> AppliedScrollXByFrame { get; } = [];

        public IFunctionalRomMachine Create(ReadOnlyMemory<byte> exactRom)
        {
            LoadedRom = exactRom.ToArray();
            return new PackedNesMachine(
                LoadedRom,
                VisibleCameraByFrame,
                AppliedScrollYByFrame,
                AppliedScrollXByFrame,
                buildReport,
                platformerProgram,
                platformerBuildReport,
                resetCount => ResetCount = resetCount);
        }
    }

    private sealed class PackedNesMachine(
        byte[] exactRom,
        IDictionary<int, (int X, int Y)> visibleCameraByFrame,
        ICollection<(int Frame, int Y)> appliedScrollYByFrame,
        ICollection<(int Frame, int X)> appliedScrollXByFrame,
        NesRomBuildReport buildReport,
        NesVideoProgram? platformerProgram,
        NesRomBuildReport? platformerBuildReport,
        Action<int> publishResetCount) : IFunctionalRomMachine
    {
        private readonly NesTestCpu cpu = new(exactRom);
        private int lastFrame;
        private int processedPpuWrites;
        private int processedOamWrites;
        private readonly FunctionalCameraLifecycleTracker cameraLifecycle = new();
        private bool nextScrollWriteIsX = true;
        private readonly IReadOnlyDictionary<string, NesRuntimeUserVariable> variables =
            platformerBuildReport?.UserVariables.ToDictionary(variable => variable.Name, StringComparer.Ordinal)
            ?? new Dictionary<string, NesRuntimeUserVariable>(StringComparer.Ordinal);
        private readonly NesCompiledSpriteAsset? playerAsset = platformerProgram is null ? null : Portable2DNesSpritePatterns.Of(platformerProgram.ObjectPatterns).AssetsByDisplayName
            .Single(pair => pair.Key.EndsWith("PlayerSprite", StringComparison.Ordinal)).Value;

        public FunctionalFrameObservation ObserveInitial()
        {
            cpu.RunFrames(0);
            return Observe(0);
        }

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

        public void Dispose() => publishResetCount(cpu.ResetCount);

        private FunctionalFrameObservation Observe(int frame)
        {
            var logicalCamera = (
                X: Word(buildReport.RamAddress("camera.X"), buildReport.RamAddress("camera.XHigh")),
                Y: Word(buildReport.RamAddress("camera.Y"), buildReport.RamAddress("camera.YHigh")));
            var shownCamera = ShownCamera(cpu, buildReport);
            if (shownCamera is { } shown)
            {
                visibleCameraByFrame[frame] = shown;
            }

            var rawPpuWrites = cpu.PpuWrites
                .Skip(processedPpuWrites)
                .ToArray();
            appliedScrollYByFrame.Add((frame, cpu.ScrollY));

            foreach (var write in rawPpuWrites.Where(write => write.Register == 0x2005))
            {
                if (nextScrollWriteIsX)
                {
                    appliedScrollXByFrame.Add((frame, write.Value));
                }

                nextScrollWriteIsX = !nextScrollWriteIsX;
            }

            var videoWrites = rawPpuWrites
                // Track the complete background-raster transaction: control,
                // scroll, address, and data. OAM has its own timing stream.
                .Where(write => write.Register is 0x2000 or 0x2005 or 0x2006 or 0x2007)
                .Select(VideoWrite)
                .ToArray();
            var oamWrites = cpu.OamWrites.Skip(processedOamWrites).Select(OamWrite).ToArray();
            processedPpuWrites = cpu.PpuWrites.Count;
            processedOamWrites = cpu.OamWrites.Count;
            var state = new Dictionary<string, long>(StringComparer.Ordinal)
            {
                ["user0"] = cpu.Ram(0),
                ["user1"] = cpu.Ram(1),
                ["user2"] = cpu.Ram(2),
                ["user3"] = cpu.Ram(3),
                ["user4"] = cpu.Ram(4),
                ["user5"] = cpu.Ram(5),
            };
            AddShownCamera(state, shownCamera);
            AddPlatformerState(state);
            var sprites = CapturePlatformerSprites();
            var bank = new FunctionalBankObservation(
                cpu.CurrentR6Bank,
                cpu.Ram(NesRuntimeMemoryLayout.Banking.Mmc3R6Shadow),
                cpu.CurrentR6Bank == cpu.Ram(NesRuntimeMemoryLayout.Banking.Mmc3R6Shadow),
                "nes-prg-r6");
            var camera = cameraLifecycle.Observe(logicalCamera, shownCamera);

            return new FunctionalFrameObservation(
                frame,
                cpu.VBlankWaitCompletions,
                AudioServiceTicks: 0,
                cpu.ResetCount,
                state,
                camera,
                bank,
                shownCamera is { } screen ? CaptureBackground(screen) : [],
                Sprites: sprites,
                VideoWrites: videoWrites,
                OamWrites: oamWrites);
        }

        private void AddPlatformerState(IDictionary<string, long> state)
        {
            if (playerAsset is null)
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
            state["displayEnabled"] = cpu.RenderingEnabled ? 1 : 0;
        }

        private IReadOnlyList<FunctionalSpriteObservation>? CapturePlatformerSprites()
        {
            if (playerAsset is null)
            {
                return null;
            }

            var playerOamBytes = playerAsset.Pieces.Count * 4;
            var actualPlayer = ShownOam(Enumerable.Range(0, playerOamBytes)
                .Select(offset => (int)cpu.Oam((byte)offset)));
            var actualUnused = Enumerable.Range(playerOamBytes, 256 - playerOamBytes)
                .Select(offset => (int)cpu.Oam((byte)offset))
                .ToArray();
            return
            [
                new FunctionalSpriteObservation("player", OamVisible(actualPlayer), actualPlayer, 0),
                new FunctionalSpriteObservation("unused-oam", OamVisible(actualUnused), actualUnused, playerAsset.Pieces.Count),
            ];
        }

        private int VariableWord(string name) => VariableByte(name) | (VariableByte(name, 1) << 8);

        private byte VariableByte(string name, int offset = 0) =>
            cpu.Ram(checked((ushort)(variables[name].Address + offset)));

        private static bool OamVisible(IReadOnlyList<int> oam) =>
            oam.Chunk(4).Any(piece => piece[0] < 239);


        private IReadOnlyList<FunctionalBackgroundObservation> CaptureBackground((int X, int Y) camera)
        {
            var width = camera.X % 8 == 0 ? 32 : 33;
            var height = camera.Y % 8 == 0 ? 30 : 31;
            var startColumn = camera.X / 8;
            var startRow = camera.Y / 8;
            return Enumerable.Range(0, height)
                .SelectMany(y => Enumerable.Range(0, width).Select(x =>
                    new FunctionalBackgroundObservation(
                        $"screen:{x:D2},{y:D2}",
                        cpu.PpuVram(BackgroundAddress(startColumn + x, startRow + y)),
                        ObservedPaletteIdentity(startColumn + x, startRow + y))))
                .ToArray();
        }

        private int Word(ushort low, ushort high) => cpu.Ram(low) | (cpu.Ram(high) << 8);

        private ushort BackgroundAddress(int x, int y)
        {
            var cell = BackgroundCell(x, y);
            return (ushort)(cell.NameTable + cell.Row * 32 + cell.Column);
        }

        private int ObservedPaletteIdentity(int x, int y)
        {
            var cell = BackgroundCell(x, y);
            var attributeAddress = (ushort)(cell.NameTable + 0x3C0 + (cell.Row / 4 * 8) + (cell.Column / 4));
            var shift = ((cell.Row & 2) != 0 ? 4 : 0) + ((cell.Column & 2) != 0 ? 2 : 0);
            var paletteSlot = (cpu.PpuVram(attributeAddress) >> shift) & 0x03;
            var colors = Enumerable.Range(0, 4)
                .Select(offset => (int)cpu.PpuVram((ushort)(0x3F00 + paletteSlot * 4 + offset)))
                .ToArray();
            return PaletteIdentity(paletteSlot, colors);
        }

        private static (ushort NameTable, int Column, int Row) BackgroundCell(int x, int y)
        {
            var column = Mod(x, 64);
            var row = Mod(y, 60);
            return (
                (ushort)(0x2000 + row / 30 * 0x800 + column / 32 * 0x400),
                column % 32,
                row % 30);
        }

        private FunctionalVideoWriteObservation VideoWrite(NesPpuWrite write)
        {
            var timing = Timing(write.Cycle, write.RenderingEnabled);
            return new FunctionalVideoWriteObservation(
                $"nes-ppu-${write.Register:X4}",
                write.VramAddress ?? write.Register,
                // Requiring physical VBlank excludes the complete pre-render
                // line, leaving its 341 PPU dots as margin before scanline 0.
                !cpu.IsUnsafe(write),
                timing);
        }

        private FunctionalOamWriteObservation OamWrite(NesOamWrite write)
        {
            var timing = Timing(write.Cycle, write.RenderingEnabled);
            return new FunctionalOamWriteObservation(
                write.Address,
                !cpu.IsUnsafe(write),
                timing);
        }

        private FunctionalWriteTimingObservation Timing(long cycle, bool renderingEnabled)
        {
            var position = cpu.PpuTiming(cycle, renderingEnabled);
            return new FunctionalWriteTimingObservation(
                cycle,
                position.Scanline,
                position.Dot,
                position.Phase,
                renderingEnabled);
        }
    }

    private sealed class AuthoredTiledBackgroundOracle(
        NesTiledWorld map,
        IReadOnlyDictionary<int, (int X, int Y)> visibleCameraByFrame,
        NesVideoProgram? platformerProgram = null,
        FunctionalScenario? scenario = null,
        bool emptyBelowMap = false) : IFunctionalFrameOracle
    {
        private readonly NesCompiledSpriteAsset? playerAsset = platformerProgram is null ? null : Portable2DNesSpritePatterns.Of(platformerProgram.ObjectPatterns).AssetsByDisplayName
            .Single(pair => pair.Key.EndsWith("PlayerSprite", StringComparison.Ordinal)).Value;
        private readonly PlatformerLandingReferenceTimeline? platformerTimeline =
            platformerProgram is null || scenario?.SampleId != "platformer-landing"
            ? null
            : new PlatformerLandingReferenceTimeline(scenario, cameraY: 80);
        private readonly AudioMixedLoadReferenceTimeline? audioMixedTimeline =
            platformerProgram is null || scenario?.SampleId != "audio-mixed-load"
                ? null
                : new AudioMixedLoadReferenceTimeline(scenario);

        public FunctionalFrameExpectation ExpectedFrame(int frame)
        {
            // A frame that shows no background shows no world to compare.
            if (!visibleCameraByFrame.TryGetValue(frame, out var camera))
            {
                return new FunctionalFrameExpectation(frame, [], Sprites(frame));
            }

            var width = camera.X % 8 == 0 ? 32 : 33;
            var height = camera.Y % 8 == 0 ? 30 : 31;
            var startColumn = camera.X / 8;
            var startRow = camera.Y / 8;
            return new FunctionalFrameExpectation(
                frame,
                Enumerable.Range(0, height)
                    .SelectMany(y => Enumerable.Range(0, width).Select(x =>
                    {
                        if (emptyBelowMap && startRow + y >= map.Height)
                        {
                            // A packed camera never repeats vertically: below the world the cell is the empty tile (#1363).
                            return new FunctionalBackgroundExpectation(
                                $"screen:{x:D2},{y:D2}",
                                0,
                                PaletteIdentity(0, map.BackgroundPalette.Take(4).Select(value => (int)value).ToArray()));
                        }

                        var authoredX = Mod(startColumn + x, map.Width);
                        var authoredY = Mod(startRow + y, map.Height);
                        var index = authoredY * map.Width + authoredX;
                        var paletteSlot = AuthoredPaletteSlot(startColumn + x, startRow + y);
                        return new FunctionalBackgroundExpectation(
                            $"screen:{x:D2},{y:D2}",
                            map.WorldTileIds[index],
                            PaletteIdentity(
                                paletteSlot,
                                map.BackgroundPalette.Skip(paletteSlot * 4).Take(4).Select(value => (int)value).ToArray()));
                    }))
                    .ToArray(),
                Sprites(frame));
        }

        private IReadOnlyList<FunctionalSpriteExpectation>? Sprites(int frame)
        {
            if (playerAsset is null)
            {
                return null;
            }

            if (audioMixedTimeline is not null)
            {
                var audioState = audioMixedTimeline.ExpectedDrawState(frame);
                var player = SpriteOam(
                    audioState.PlayerScreenX,
                    audioState.PlayerScreenY,
                    audioState.Grounded ? 0 : 4,
                    false);
                var patrol = SpriteOam(audioState.PatrolX, 96, 1, audioState.PatrolLeft);
                return
                [
                    new("player", OamVisible(player), player, 0),
                    new("patrol", OamVisible(patrol), patrol, playerAsset.Pieces.Count),
                    new(
                        "unused-oam",
                        false,
                        Enumerable.Repeat(255, 256 - player.Length - patrol.Length).ToArray(),
                        playerAsset.Pieces.Count * 2),
                ];
            }

            if (platformerTimeline is null)
            {
                return null;
            }

            var state = platformerTimeline.ExpectedDrawState(frame);
            var screenX = state.PlayerX - state.CameraX;
            var screenY = state.PlayerY - state.CameraY;
            var spriteFrame = state.Grounded ? 0 : 4;
            // The sample draws through 16-bit screen coordinates, so a piece outside the screen
            // is hidden (Y 255) instead of wrapping to the other edge (#1185).
            var expectedPlayer = Reserved(playerAsset.Frames[spriteFrame].Pieces.SelectMany(piece =>
            {
                var pieceX = state.FlipX
                    ? playerAsset.LogicalWidth - 8 - piece.XOffset
                    : piece.XOffset;
                var oamY = screenY + piece.YOffset - 1;
                var oamX = screenX + pieceX;
                var hidden = oamY is < 0 or >= 240 || oamX is < 0 or > 255;
                var tileFlip = (piece.TileFlip.HasFlag(RetroSharp.Sdk.CompilerModel.SpriteTransform.FlipX) ? 0x40 : 0)
                    | (piece.TileFlip.HasFlag(RetroSharp.Sdk.CompilerModel.SpriteTransform.FlipY) ? 0x80 : 0);
                return new[]
                {
                    hidden ? 255 : oamY,
                    piece.TileOffset,
                    piece.PaletteSlotOffset | (tileFlip ^ (state.FlipX ? 0x40 : 0)),
                    oamX & 0xFF,
                };
            }));
            return
            [
                new FunctionalSpriteExpectation("player", OamVisible(expectedPlayer), expectedPlayer, 0),
                new FunctionalSpriteExpectation(
                    "unused-oam",
                    false,
                    Enumerable.Repeat(255, 256 - expectedPlayer.Length).ToArray(),
                    playerAsset.Pieces.Count),
            ];
        }

        private int[] SpriteOam(int screenX, int screenY, int spriteFrame, bool flipX) =>
            Reserved(playerAsset!.Frames[spriteFrame].Pieces.SelectMany(piece =>
            {
                var pieceX = flipX
                    ? playerAsset.LogicalWidth - 8 - piece.XOffset
                    : piece.XOffset;
                var tileFlip = (piece.TileFlip.HasFlag(RetroSharp.Sdk.CompilerModel.SpriteTransform.FlipX) ? 0x40 : 0)
                    | (piece.TileFlip.HasFlag(RetroSharp.Sdk.CompilerModel.SpriteTransform.FlipY) ? 0x80 : 0);
                return new[]
                {
                    (screenY + piece.YOffset - 1) & 0xFF,
                    piece.TileOffset,
                    piece.PaletteSlotOffset | (tileFlip ^ (flipX ? 0x40 : 0)),
                    (screenX + pieceX) & 0xFF,
                };
            }));

        // What a draw of a run-time frame leaves in the sprites it keeps, those of the frame that needs most: its pieces and the rest hidden.
        private int[] Reserved(IEnumerable<int> pieces)
        {
            var drawn = ShownOam(pieces);
            return [.. drawn, .. Enumerable.Repeat(255, playerAsset!.Pieces.Count * 4 - drawn.Length)];
        }

        private static bool OamVisible(IReadOnlyList<int> oam) =>
            oam.Chunk(4).Any(piece => piece[0] < 239);

        private int AuthoredPaletteSlot(int x, int y)
        {
            var baseX = x & ~1;
            var baseY = y & ~1;
            Span<int> counts = stackalloc int[4];
            Span<int> worldCounts = stackalloc int[4];
            Span<int> upperWorldCounts = stackalloc int[4];
            Span<int> lowerRowCounts = stackalloc int[4];
            for (var offsetY = 0; offsetY < 2; offsetY++)
            {
                for (var offsetX = 0; offsetX < 2; offsetX++)
                {
                    var authoredX = Mod(baseX + offsetX, map.Width);
                    var authoredY = Mod(baseY + offsetY, map.Height);
                    var index = authoredY * map.Width + authoredX;
                    var slot = map.WorldPaletteSlots[index];
                    counts[slot]++;
                    if (map.WorldSourceTiles[index] != 0)
                    {
                        worldCounts[slot]++;
                        if (offsetY == 0)
                        {
                            upperWorldCounts[slot]++;
                        }
                    }

                    if (offsetY == 1)
                    {
                        lowerRowCounts[slot]++;
                    }
                }
            }

            var bestSlot = 0;
            for (var slot = 1; slot < counts.Length; slot++)
            {
                if (IsBetterPaletteSlot(slot, bestSlot, counts, worldCounts, upperWorldCounts, lowerRowCounts))
                {
                    bestSlot = slot;
                }
            }

            return bestSlot;
        }

        private static bool IsBetterPaletteSlot(
            int candidate,
            int incumbent,
            ReadOnlySpan<int> counts,
            ReadOnlySpan<int> worldCounts,
            ReadOnlySpan<int> upperWorldCounts,
            ReadOnlySpan<int> lowerRowCounts)
        {
            if (counts[candidate] != counts[incumbent])
            {
                return counts[candidate] > counts[incumbent];
            }

            if (worldCounts[candidate] != worldCounts[incumbent])
            {
                return worldCounts[candidate] > worldCounts[incumbent];
            }

            if (upperWorldCounts[candidate] != upperWorldCounts[incumbent])
            {
                return upperWorldCounts[candidate] > upperWorldCounts[incumbent];
            }

            return lowerRowCounts[candidate] > lowerRowCounts[incumbent];
        }
    }

    private sealed class AudioMixedLoadReferenceTimeline
    {
        // Video/palette/world/audio initialization consumes the first twenty-four
        // physical frames before the source enters its first retained loop.
        private const int FirstGameplayFrame = 25;
        private const int GroundY = 113;
        private const int TakeoffVelocity = -56;
        private const int HeldGravityThreshold = -32;
        private const int HeldGravity = 1;
        private const int ReleasedGravity = 5;
        private const int TerminalVelocity = 69;
        private const int Subpixel = 16;
        private readonly IReadOnlyDictionary<int, AudioMixedLoadDrawState> drawStateByFrame;

        public AudioMixedLoadReferenceTimeline(FunctionalScenario scenario)
        {
            if (scenario.SampleId != "audio-mixed-load")
            {
                throw new ArgumentException("The reference timeline only supports audio-mixed-load.", nameof(scenario));
            }

            var state = new MutableAudioMixedState();
            var result = new Dictionary<int, AudioMixedLoadDrawState>();
            var previousButtons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var lastFrame = checked(scenario.WarmUpFrames + scenario.ObservationFrames);
            for (var frame = 1; frame <= lastFrame; frame++)
            {
                if (frame < FirstGameplayFrame)
                {
                    continue;
                }

                // The source retains both metasprites before polling input and updating gameplay.
                result[frame] = state.DrawState();
                var heldButtons = scenario.Inputs
                    .Where(input => frame >= input.StartFrame && frame < input.StartFrame + input.DurationFrames)
                    .SelectMany(input => input.Buttons)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                Advance(state, heldButtons, previousButtons);
                previousButtons = heldButtons;
            }

            drawStateByFrame = result;
        }

        public AudioMixedLoadDrawState ExpectedDrawState(int frame) =>
            drawStateByFrame.TryGetValue(frame, out var state)
                ? state
                : throw new ArgumentOutOfRangeException(nameof(frame), frame, "Frame is outside audio-mixed-load.");

        private static void Advance(
            MutableAudioMixedState state,
            IReadOnlySet<string> heldButtons,
            IReadOnlySet<string> previousButtons)
        {
            if (heldButtons.Contains("A") && !previousButtons.Contains("A") && state.Grounded)
            {
                state.VelocityY = TakeoffVelocity;
                state.VerticalSubpixel = 0;
                state.Grounded = false;
            }

            if (!state.Grounded)
            {
                state.VelocityY = heldButtons.Contains("A") && state.VelocityY < HeldGravityThreshold
                    ? state.VelocityY + HeldGravity
                    : Math.Min(TerminalVelocity, state.VelocityY + ReleasedGravity);
                var motion = state.VerticalSubpixel + state.VelocityY;
                while (motion < 0)
                {
                    state.PlayerY--;
                    motion += Subpixel;
                }
                while (motion >= Subpixel)
                {
                    state.PlayerY++;
                    motion -= Subpixel;
                }
                state.VerticalSubpixel = motion;
                if (state.PlayerY >= GroundY)
                {
                    state.PlayerY = GroundY;
                    state.VerticalSubpixel = 0;
                    state.VelocityY = 0;
                    state.Grounded = true;
                }
            }

            var playerScreenX = state.PlayerX - state.CameraX;
            if (heldButtons.Contains("RIGHT"))
            {
                state.PlayerX++;
                if (playerScreenX >= 96)
                {
                    state.CameraX++;
                }
            }

            if (state.PatrolLeft)
            {
                state.PatrolX--;
                if (state.PatrolX <= 112)
                {
                    state.PatrolLeft = false;
                }
            }
            else
            {
                state.PatrolX++;
                if (state.PatrolX >= 184)
                {
                    state.PatrolLeft = true;
                }
            }
        }

        private sealed class MutableAudioMixedState
        {
            public int PlayerX { get; set; } = 72;

            public int PlayerY { get; set; } = GroundY;

            public int CameraX { get; set; }

            public int CameraY { get; }

            public int VelocityY { get; set; }

            public int VerticalSubpixel { get; set; }

            public bool Grounded { get; set; } = true;

            public int PatrolX { get; set; } = 144;

            public bool PatrolLeft { get; set; }

            public AudioMixedLoadDrawState DrawState() =>
                new(PlayerX - CameraX, PlayerY - CameraY, Grounded, PatrolX, PatrolLeft);
        }
    }

    private sealed record AudioMixedLoadDrawState(
        int PlayerScreenX,
        int PlayerScreenY,
        bool Grounded,
        int PatrolX,
        bool PatrolLeft);

    private static int Mod(int value, int modulus) => ((value % modulus) + modulus) % modulus;

    private static int PaletteIdentity(int paletteSlot, IReadOnlyList<int> colors) =>
        paletteSlot
        | (colors[0] << 2)
        | (colors[1] << 8)
        | (colors[2] << 14)
        | (colors[3] << 20);
}
