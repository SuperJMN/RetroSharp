namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.FunctionalAcceptance;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.TestFixtures;
using Xunit;
using Xunit.Abstractions;
using static RetroSharp.MasterSystem.Tests.MasterSystemManagedGame;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

// The frozen runner copy (benchmarks/runner, runner on ActorSlots) on the Master System,
// played by the runner's joint-load functional scenario: each frame's sprites are checked against the
// art of Pilot and the crawlers where the game left them. The copy changes only by migration, so this
// oracle, which mirrors its source, does not move with the editable game.
[LongRunning]
public sealed class MasterSystemRunnerScenarioTests(ITestOutputHelper output)
{
    private const string Project = "benchmarks/runner";
    private const string Stage1Map = $"{Project}/assets/maps/stage1.tmx";

    // With no Master System art, the target takes the NES art (ADR 0010).
    private const string PilotArt = $"{Project}/assets/pilot-player.nes.png";
    private const string CrawlerArt = $"{Project}/assets/crawler.nes.png";

    // These mirror the copy's src/main.rcs, for the sprite oracle: ActorSlots<Crawler, 2>,
    // CrawlerWalk = Animation.Clip(0, 16, 16), and frame 2 while a stomped Crawler counts down.
    private const int CrawlerSlots = 2;
    private const int CrawlerWalkTicks = 16;
    private const int CrawlerDefeatedFrame = 2;

    // The runner's loop runs from VBlank into the picture, to about line 60 on light frames and
    // line 180 on the heaviest (running, jumping and streaming), so each frame is observed at this
    // line, near the bottom of the picture, where the loop has gone back to wait for the next frame.
    private const int QuietLine = 200;

    private static readonly Lazy<MasterSystemCompileResult> Runner = new(() => CompileProject(Project));

    /// <summary>
    /// The scenario holds RIGHT+B through the stage's streaming with a jump: every observed frame
    /// shows the world under the follow camera, Pilot's and the crawlers' sprites where the loop that
    /// drew them left them, Pilot's in his own SAT slots and the crawlers' after them, and writes video
    /// only outside the displayed lines.
    /// </summary>
    [Fact]
    public void Runner_passes_its_joint_load_functional_scenario()
    {
        var compiled = Runner.Value;
        var scenario = FunctionalScenarioLoader.Load(TestRepository.Path("validation/scenarios/runner-joint-load.sms.json"));
        var factory = new RunnerMachineFactory(compiled, Variables(compiled));
        var adapter = new MasterSystemFunctionalRomAdapter(
            factory,
            new FunctionalAdapterCapabilities(
                GameplayTicks: true,
                AudioService: true,
                InputTimeline: true,
                CameraLifecycle: true,
                Background: true,
                SpriteOam: true,
                BankRestoration: true,
                VideoWriteTiming: true));

        var report = FunctionalScenarioRunner.Run(
            scenario,
            new FunctionalRomArtifact($"{Project}/bin/runner.sms", compiled.Rom),
            adapter,
            new RunnerOracle(factory));

        output.WriteLine($"{report.ScenarioId}: {report.Summary}");
        foreach (var check in report.TimingChecks)
        {
            output.WriteLine($"{check.Metric}: observed={check.Observed:0.###} limit={check.Limit:0.###}");
        }

        Assert.True(report.Passed, Diagnostic(report));
        Assert.Equal(0, report.Summary.UnsafeVideoWrites);
        Assert.Equal(0, report.Summary.BackgroundMismatches);
        Assert.Equal(0, report.Summary.SpriteMismatches);
        Assert.Equal(0, report.Summary.BankRestorationFailures);
        Assert.Equal(0, report.Summary.ResetCount);
        Assert.All(
            Enumerable.Range(scenario.WarmUpFrames + 1, scenario.ObservationFrames),
            frame => AssertOneFinishedLoop(factory.Steps[frame], QuietLine, $"frame {frame}"));
    }

    private static ManagedFrame Step(MasterSystemTestMachine machine) => MasterSystemManagedGame.Step(machine, QuietLine);

    private static SpriteArt Pilot() => SpriteArt.Load(TestRepository.Path(PilotArt), PilotWidth, PilotHeight);

    private static SpriteArt Crawler() => SpriteArt.Load(TestRepository.Path(CrawlerArt), 16, 16);

    // Pilot's draw may flip, so its site reserves the widest frame plain or mirrored.
    private static int PilotSlots()
    {
        var art = Pilot();
        return Enumerable.Range(0, art.FrameCount).Max(frame => Math.Max(art.Pieces(frame, false, 0, 0).Count, art.Pieces(frame, true, 0, 0).Count));
    }

    private sealed record ActorState(bool Active, int X, int Y, int AnimTick, int DefeatedTicks);

    private sealed record RunnerFrame((int X, int Y) Shown, int PlayerX, int PlayerY, int DisplayFrame, bool FlipX, ActorState[] Crawlers);

    private sealed class RunnerMachineFactory(MasterSystemCompileResult build, IReadOnlyDictionary<string, ushort> variables) : IFunctionalRomMachineFactory
    {
        public Dictionary<int, RunnerFrame> Frames { get; } = [];

        public Dictionary<int, ManagedFrame> Steps { get; } = [];

        public int PilotSlots { get; } = MasterSystemRunnerScenarioTests.PilotSlots();

        // The game draws its crawlers unflipped.
        public int CrawlerPieces { get; } = Crawler().MaximumPieces;

        public IFunctionalRomMachine Create(ReadOnlyMemory<byte> exactRom) =>
            new RunnerMachine(NewMachine(exactRom.ToArray(), musicActive: MasterSystemManagedGame.MusicActive(build)), build, variables, this);
    }

    // Each frame is one Step; the counter turns it into gameplay ticks, music services and the bank.
    private sealed class RunnerMachine(MasterSystemTestMachine machine, MasterSystemCompileResult build, IReadOnlyDictionary<string, ushort> variables, RunnerMachineFactory owner) : IFunctionalRomMachine
    {
        private readonly FunctionalCameraLifecycleTracker camera = new();
        private readonly ManagedFrameCounter counter = new(machine);

        public FunctionalFrameObservation ObserveInitial() => Observe(0, []);

        public FunctionalFrameObservation AdvanceFrame(int frame, IReadOnlySet<string> heldInputs)
        {
            machine.Held.Clear();
            machine.Held.UnionWith(heldInputs.Select(PadButton));
            var step = Step(machine);
            owner.Steps[frame] = step;
            counter.Add(step);
            return Observe(frame, step.VideoWrites);
        }

        public void Dispose()
        {
        }

        private int Byte(string name) => machine.Peek(variables[name]);

        private FunctionalFrameObservation Observe(int frame, IReadOnlyList<FunctionalVideoWriteObservation> writes)
        {
            var requested = MasterSystemSampleObservation.RequestedCamera(machine, build);
            var shown = MasterSystemCameraTests.ShownCamera(machine, build, $"frame {frame}");
            var state = new RunnerFrame(
                shown,
                SignedWord(machine, variables["game.player.x"]),
                SignedWord(machine, variables["game.player.vertical.y"]),
                Byte("game.player.displayFrame"),
                Byte("game.player.displayFlipX") != 0,
                Enumerable.Range(0, CrawlerSlots).Select(index => new ActorState(
                    Byte($"game.enemies.slots[{index}].health") != 0,
                    SignedWord(machine, variables[$"game.enemies.slots[{index}].patrol.x"]),
                    SignedWord(machine, variables[$"game.enemies.slots[{index}].patrol.y"]),
                    Byte($"game.enemies.slots[{index}].animationTick"),
                    Byte($"game.enemies.slots[{index}].defeatedTicks"))).ToArray());
            owner.Frames[frame] = state;
            var signals = new Dictionary<string, long>(StringComparer.Ordinal)
            {
                ["playerX"] = state.PlayerX,
                ["playerY"] = state.PlayerY,
                ["requestedCameraX"] = requested.X,
                ["requestedCameraY"] = requested.Y,
                ["musicActive"] = machine.Peek(build.RamAddress("audio.MusicActive")) != 0 ? 1 : 0,
                ["displayEnabled"] = machine.DisplayEnabled ? 1 : 0,
            };
            var pilot = ShownPieces(machine, 0, owner.PilotSlots);
            var sprites = new List<FunctionalSpriteObservation> { new("pilot", pilot.Count > 0, Flatten(pilot)) };
            // The crawlers' pieces follow Pilot's, slot 0's first; a crawler the pool keeps off the screen takes none.
            var enemies = ShownPieces(machine, owner.PilotSlots, CrawlerSlots * owner.CrawlerPieces);
            sprites.Add(new("enemies", enemies.Count > 0, Flatten(enemies)));

            var unused = ShownPieces(machine, owner.PilotSlots + (CrawlerSlots * owner.CrawlerPieces));
            sprites.Add(new("unused", unused.Count > 0, Flatten(unused)));
            return new FunctionalFrameObservation(
                frame,
                counter.GameplayTicks,
                counter.AudioServiceTicks,
                machine.ResetCount,
                signals,
                camera.Observe(requested, shown),
                counter.Bank,
                ScrolledBackground(machine),
                sprites,
                writes,
                OamWrites: []);
        }
    }

    // The world and the actors where the loop that drew them left them, under the camera the scroll registers show.
    // The managed loop applies the camera and draws before it updates, and VBlank publishes what it drew, with the
    // camera's scroll and edges (#1571), a frame later: frame F shows the state observed at F - 2 under the camera
    // it shows.
    private sealed class RunnerOracle(RunnerMachineFactory factory) : IFunctionalFrameOracle
    {
        private readonly Func<int, int, int> world = TiledWorld(Stage1Map);
        private readonly SpriteArt pilot = Pilot();
        private readonly SpriteArt crawler = Crawler();

        public FunctionalFrameExpectation ExpectedFrame(int frame)
        {
            var drawn = factory.Frames[frame - 2];
            var camera = factory.Frames[frame].Shown;
            var pilotPieces = pilot.Pieces(drawn.DisplayFrame, drawn.FlipX, (byte)(drawn.PlayerX - camera.X), (byte)(drawn.PlayerY - camera.Y));
            var sprites = new List<FunctionalSpriteExpectation> { new("pilot", pilotPieces.Count > 0, Flatten(pilotPieces)) };
            var enemies = new List<SpritePiece>();
            for (var index = 0; index < CrawlerSlots; index++)
            {
                var actor = drawn.Crawlers[index];
                var spriteFrame = actor.DefeatedTicks != 0 ? CrawlerDefeatedFrame : (actor.AnimTick % (2 * CrawlerWalkTicks)) / CrawlerWalkTicks;

                // The game draws a live crawler whose origin lies from 48 lines above the screen to 48
                // below it, at its signed screen X, and the pieces of it that start on the screen show.
                var screen = (X: actor.X - camera.X, Y: actor.Y - camera.Y);
                if (actor.Active && screen.Y is >= -48 and <= ScreenHeight + 48)
                {
                    enemies.AddRange(crawler.Pieces(spriteFrame, flipX: false, screen.X, screen.Y));
                }
            }

            enemies = [.. enemies.OrderBy(piece => piece.Y).ThenBy(piece => piece.X)];
            sprites.Add(new("enemies", enemies.Count > 0, Flatten(enemies)));

            sprites.Add(new("unused", false, []));
            return new FunctionalFrameExpectation(frame, ExpectedBackground(world, camera), sprites);
        }
    }
}
