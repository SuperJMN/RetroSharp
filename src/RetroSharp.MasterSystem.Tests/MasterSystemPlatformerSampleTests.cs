namespace RetroSharp.MasterSystem.Tests;

using System.Collections.Concurrent;
using RetroSharp.FunctionalAcceptance;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

// The shared platformer samples on the Master System, from the same source as on the Game Boy and
// the NES: Pilot walks the 64x40 Tiled world against its wall, jumps, lands, and falls back to the
// start; on oneway-platform he jumps up through a one-way platform, lands on it and walks off.
[LongRunning]
public sealed class MasterSystemPlatformerSampleTests(ITestOutputHelper output)
{
    private const int PositionTolerance = 8;
    private const int FloorY = 273;
    private const int PlatformY = 225;

    // Scene.Load's 40-row world on the 192-line screen: Camera.VerticalScrollMax is 320 - 192.
    private const int CameraY = 128;

    // The 18-pixel-wide art is cut into three 8-pixel columns of pieces, so Pilot's pieces span 24
    // pixels from his position, flipped or not.
    private const int PilotPieceSpan = 24;

    // A sprite's state reaches the screen up to two frames later: the next loop draws it into the
    // shadow table, which the frame wait after it uploads in VBlank.
    private const int PublishFrames = 2;


    private const string PlatformerLandingMap = "samples/platformer-landing/assets/maps/platformer-landing.tmj";
    private const string OneWayPlatformMap = "samples/oneway-platform/assets/maps/oneway-platform.tmj";

    public static TheoryData<string> Samples => new() { "platformer-landing", "oneway-platform" };

    [Fact]
    public void Platformer_landing_passes_its_functional_scenario()
    {
        // The source draws right after the frame wait and simulates afterwards, and the frame ends at
        // the first active line, after the VBlank that publishes the previous loop's draw: the shown
        // player follows the authored mechanics one input frame late.
        var report = RunScenario(
            "platformer-landing",
            PlatformerLandingMap,
            scenario => new PlatformerLandingReferenceTimeline(scenario, CameraY, inputDelayFrames: 1));

        Assert.Equal(0, report.Summary.SpriteMismatches);
    }

    // No authored mechanics timeline exists for oneway-platform, so its scenario judges the source
    // state, the camera, the world on screen, the bank and the video writes; the direct test below
    // checks where Pilot shows on every frame.
    [Fact]
    public void One_way_platform_passes_its_functional_scenario() =>
        RunScenario("oneway-platform", OneWayPlatformMap, timeline: null);

    [Fact]
    public void Platformer_landing_crosses_the_wall_returns_jumps_lands_and_resets_only_after_the_authored_fall()
    {
        var compiled = Compile("platformer-landing");
        var variables = Variables(compiled);
        var world = TiledWorld(PlatformerLandingMap, repeats: true);
        var machine = new MasterSystemTestMachine(compiled.Rom);
        var snapshots = new Dictionary<int, Snapshot> { [0] = Snapshot.Read(machine, variables) };
        for (var frame = 1; frame <= 1240; frame++)
        {
            machine.Held.Clear();
            if (frame is >= 161 and <= 560) machine.Held.Add(PadButton("right"));
            if (frame is >= 561 and <= 826) machine.Held.Add(PadButton("left"));
            if (frame is >= 847 and <= 886) machine.Held.Add(PadButton("a"));
            if (frame is >= 997 and <= 1155) machine.Held.Add(PadButton("left"));
            snapshots[frame] = RunPlayerFrame(machine, compiled, variables, snapshots, frame, world);
        }

        Assert.InRange(snapshots[160].PlayerX, 72 - PositionTolerance, 72 + PositionTolerance);
        Assert.InRange(snapshots[160].PlayerY, FloorY - PositionTolerance, FloorY + PositionTolerance);
        Assert.Equal(1, snapshots[160].Grounded);
        Assert.Equal(CameraY, snapshots[160].CameraY);
        Assert.InRange(snapshots[560].PlayerX, 366 - PositionTolerance, 366 + PositionTolerance);
        Assert.InRange(snapshots.Values.Max(snapshot => snapshot.PlayerX), 366 - PositionTolerance, 366 + PositionTolerance);
        Assert.InRange(snapshots[560].CameraX, 270 - PositionTolerance, 270 + PositionTolerance);
        Assert.True(snapshots[560].WallContactCount > 0);
        Assert.Contains(255, snapshots.Values.Select(snapshot => snapshot.CameraX));
        Assert.Contains(256, snapshots.Values.Select(snapshot => snapshot.CameraX));
        Assert.InRange(snapshots[826].PlayerX, 100 - PositionTolerance, 100 + PositionTolerance);
        Assert.InRange(snapshots[826].CameraX, 36 - PositionTolerance, 36 + PositionTolerance);
        Assert.InRange(snapshots[875].PlayerY, 202 - PositionTolerance, 202 + PositionTolerance);
        Assert.Equal(0, snapshots[875].Grounded);
        Assert.InRange(snapshots.Where(item => item.Key is >= 847 and <= 996).Min(item => item.Value.PlayerY), 202 - PositionTolerance, 202 + PositionTolerance);
        Assert.InRange(snapshots[996].PlayerY, FloorY - PositionTolerance, FloorY + PositionTolerance);
        Assert.Equal(1, snapshots[996].Grounded);
        Assert.Equal(1, snapshots[996].JumpCount);
        Assert.Equal(1, snapshots[996].LandingCount);
        Assert.All(snapshots.Where(item => item.Key < 997), item => Assert.Equal(0, item.Value.GameplayResetCount));
        Assert.Contains(snapshots.Where(item => item.Key >= 997), item => item.Value.PlayerY > FloorY);
        Assert.All(snapshots.Values, snapshot => Assert.InRange(snapshot.GameplayResetCount, 0, 1));
        Assert.Equal(1, snapshots[1240].GameplayResetCount);
        Assert.InRange(snapshots[1240].PlayerY, FloorY - PositionTolerance, FloorY + PositionTolerance);
        Assert.Equal(1, snapshots[1240].Grounded);
        Assert.Equal(1, snapshots[1240].JumpCount);
        Assert.Equal(1, snapshots[1240].LandingCount);
        Assert.True(snapshots[1240].SupportProbeCount > 0);
        AssertSteadyMotion(snapshots, 161, 1240);
        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void One_way_platform_passes_from_below_lands_on_top_then_falls_off_the_edge()
    {
        var compiled = Compile("oneway-platform");
        var variables = Variables(compiled);
        var world = TiledWorld(OneWayPlatformMap, repeats: true);
        var machine = new MasterSystemTestMachine(compiled.Rom);
        var snapshots = new Dictionary<int, Snapshot> { [0] = Snapshot.Read(machine, variables) };
        for (var frame = 1; frame <= 360; frame++)
        {
            machine.Held.Clear();
            if (frame is >= 91 and <= 130) machine.Held.Add(PadButton("a"));
            if (frame is >= 171 and <= 320) machine.Held.Add(PadButton("right"));
            snapshots[frame] = RunPlayerFrame(machine, compiled, variables, snapshots, frame, world);
        }

        // Grounded on the solid floor before the jump.
        Assert.Equal(1, snapshots[90].Grounded);
        Assert.InRange(snapshots[90].PlayerY, FloorY - PositionTolerance, FloorY + PositionTolerance);
        Assert.Equal(0, snapshots[90].JumpCount);
        Assert.Equal(0, snapshots[90].LandingCount);

        // Passes up through the one-way platform: the rising feet cross above its top without
        // landing while ascending.
        var jumpArc = snapshots.Where(item => item.Key is >= 91 and <= 135).Select(item => item.Value).ToArray();
        Assert.Contains(jumpArc, snapshot => snapshot.Grounded == 0);
        Assert.True(jumpArc.Min(snapshot => snapshot.PlayerY) < PlatformY, "The jump never carried the feet above the one-way platform top.");

        // Lands on top of the platform when descending, distinctly above the floor.
        Assert.Equal(1, snapshots[168].Grounded);
        Assert.InRange(snapshots[168].PlayerY, PlatformY - PositionTolerance, PlatformY + PositionTolerance);
        Assert.True(snapshots[168].PlayerY < FloorY - PositionTolerance, "Landed on the floor instead of the one-way platform.");
        Assert.Equal(1, snapshots[168].JumpCount);
        Assert.Equal(1, snapshots[168].LandingCount);
        Assert.Equal(0, snapshots[168].WallContactCount);

        // Walking off the platform edge drops support and the actor falls.
        Assert.Contains(
            snapshots.Where(item => item.Key is > 168 and <= 320),
            item => item.Value.Grounded == 0 && item.Value.PlayerY >= PlatformY + 24);

        // Falls to the solid floor below and stays grounded there, having advanced right.
        Assert.Equal(1, snapshots[320].Grounded);
        Assert.InRange(snapshots[320].PlayerY, FloorY - PositionTolerance, FloorY + PositionTolerance);
        Assert.True(snapshots[320].PlayerX > 150, "The actor did not walk right off the platform.");
        Assert.Equal(1, snapshots[320].JumpCount);

        Assert.All(snapshots.Values, snapshot => Assert.Equal(0, snapshot.GameplayResetCount));
        Assert.True(snapshots[360].SupportProbeCount > 0);
        AssertSteadyMotion(snapshots, 91, 360);
        Assert.Equal(0, machine.ResetCount);
    }

    private FunctionalAcceptanceReport RunScenario(string sampleId, string map, Func<FunctionalScenario, PlatformerLandingReferenceTimeline>? timeline)
    {
        var compiled = Compile(sampleId);
        var scenario = FunctionalScenarioLoader.Load(TestRepository.Path($"validation/scenarios/{sampleId}.sms.json"));
        var factory = new PlatformerMachineFactory(compiled, Variables(compiled));
        var adapter = new MasterSystemFunctionalRomAdapter(
            factory,
            new FunctionalAdapterCapabilities(
                GameplayTicks: true,
                InputTimeline: true,
                CameraLifecycle: true,
                Background: true,
                SpriteOam: timeline is not null,
                BankRestoration: true,
                VideoWriteTiming: true));
        var report = FunctionalScenarioRunner.Run(
            scenario,
            new FunctionalRomArtifact($"samples/{sampleId}/bin/{sampleId}.sms", compiled.Rom),
            adapter,
            new PlatformerOracle(TiledWorld(map, repeats: true), factory, timeline?.Invoke(scenario), SpriteArt.Pilot()));

        output.WriteLine($"{report.ScenarioId}: {report.Summary}");
        foreach (var check in report.TimingChecks)
        {
            output.WriteLine($"{check.Metric}: observed={check.Observed:0.###} limit={check.Limit:0.###}");
        }

        Assert.True(report.Passed, Diagnostic(report));
        Assert.Equal(0, report.Summary.UnsafeVideoWrites);
        Assert.Equal(0, report.Summary.BackgroundMismatches);
        Assert.Equal(0, report.Summary.BankRestorationFailures);
        Assert.Equal(0, report.Summary.ResetCount);
        return report;
    }

    // One frame of a platformer sample with what a player sees checked: the display makes no VRAM
    // write on its active lines, the screen shows the world under the applied camera, and Pilot's
    // pieces show inside his box where a recent loop left him while that box is on screen.
    private static Snapshot RunPlayerFrame(
        MasterSystemTestMachine machine,
        MasterSystemCompileResult build,
        IReadOnlyDictionary<string, ushort> variables,
        IReadOnlyDictionary<int, Snapshot> previous,
        int frame,
        Func<int, int, int> world)
    {
        MasterSystemManagedGame.AssertSafe(MasterSystemManagedGame.Step(machine, MasterSystemManagedGame.QuietLine), $"frame {frame}");
        var snapshot = Snapshot.Read(machine, variables);
        if (frame <= 40)
        {
            return snapshot;
        }

        MasterSystemCameraTests.AssertScreenShowsWorld(machine, build, world, $"frame {frame}");
        var recent = Enumerable.Range(frame - PublishFrames, PublishFrames).Select(item => previous[item]).ToArray();
        var pieces = ShownPieces(machine);
        if (recent.All(state => state.ScreenY + PilotHeight <= ScreenHeight))
        {
            Assert.True(pieces.Count > 0, $"frame {frame}: Pilot is on screen at {recent[^1]} but no sprite shows");
        }

        // The frame boundary does not fall at the same point of every loop, so a sampled state may
        // hold one axis of a step before the other; Pilot was drawn between the sampled positions.
        Assert.All(pieces, piece => Assert.True(
            piece.X >= recent.Min(state => state.ScreenX) && piece.X + 8 <= recent.Max(state => state.ScreenX) + PilotPieceSpan
            && piece.Y >= recent.Min(state => state.ScreenY) && piece.Y + 8 <= recent.Max(state => state.ScreenY) + PilotHeight,
            $"frame {frame}: a sprite shows at ({piece.X}, {piece.Y}), outside Pilot's box drawn between {string.Join(" and ", recent.Select(state => $"({state.ScreenX}, {state.ScreenY})"))}"));
        return snapshot;
    }

    // The player moves at most one pixel per frame across and its fall speed bounds its vertical
    // step, so no frame skips or doubles a loop's step; the camera follows by single pixels.
    private static void AssertSteadyMotion(IReadOnlyDictionary<int, Snapshot> snapshots, int first, int last)
    {
        for (var frame = first; frame <= last; frame++)
        {
            var before = snapshots[frame - 1];
            var after = snapshots[frame];
            if (after.GameplayResetCount != before.GameplayResetCount)
            {
                continue;
            }

            Assert.True(Math.Abs(after.PlayerX - before.PlayerX) <= 1, $"frame {frame}: Pilot moved from x {before.PlayerX} to {after.PlayerX}");
            Assert.True(Math.Abs(after.PlayerY - before.PlayerY) <= 5, $"frame {frame}: Pilot moved from y {before.PlayerY} to {after.PlayerY}");
            Assert.True(Math.Abs(after.CameraX - before.CameraX) <= 1, $"frame {frame}: the camera moved from x {before.CameraX} to {after.CameraX}");
        }
    }

    private sealed record Snapshot(
        int PlayerX,
        int PlayerY,
        int CameraX,
        int CameraY,
        int Grounded,
        int JumpCount,
        int LandingCount,
        int GameplayResetCount,
        int SupportProbeCount,
        int WallContactCount)
    {
        public int ScreenX => PlayerX - CameraX;

        public int ScreenY => PlayerY - CameraY;

        public static Snapshot Read(MasterSystemTestMachine machine, IReadOnlyDictionary<string, ushort> variables) => new(
            SignedWord(machine, variables["player.x"]),
            SignedWord(machine, variables["player.y"]),
            SignedWord(machine, variables["view.x"]),
            SignedWord(machine, variables["view.y"]),
            machine.Peek(variables["player.grounded"]),
            machine.Peek(variables["player.jumpCount"]),
            machine.Peek(variables["player.landingCount"]),
            machine.Peek(variables["player.gameplayResetCount"]),
            machine.Peek(variables["player.supportProbeCount"]),
            machine.Peek(variables["player.wallContactCount"]));
    }

    private sealed class PlatformerMachineFactory(MasterSystemCompileResult build, IReadOnlyDictionary<string, ushort> variables) : IFunctionalRomMachineFactory
    {
        public Dictionary<int, (int X, int Y)> VisibleCameraByFrame { get; } = [];

        public IFunctionalRomMachine Create(ReadOnlyMemory<byte> exactRom) =>
            new PlatformerMachine(new MasterSystemTestMachine(exactRom.ToArray()), build, variables, VisibleCameraByFrame);
    }

    // A gameplay tick is one loop, which waits for a frame once; each observation is taken at the
    // quiet line, once the loop has gone back to wait. The sprites are the hardware sprites the SAT
    // shows, all of them the player's.
    private sealed class PlatformerMachine(
        MasterSystemTestMachine machine,
        MasterSystemCompileResult build,
        IReadOnlyDictionary<string, ushort> variables,
        IDictionary<int, (int X, int Y)> visibleCameraByFrame) : IFunctionalRomMachine
    {
        private readonly FunctionalCameraLifecycleTracker camera = new();
        private long gameplayTicks;
        private int resets;
        private bool watching;

        public FunctionalFrameObservation ObserveInitial() => Observe(0, videoWrites: []);

        public FunctionalFrameObservation AdvanceFrame(int frame, IReadOnlySet<string> heldInputs)
        {
            if (!watching)
            {
                machine.TraceWritesTo(Layout.Interrupts.FramePending);
                watching = true;
            }

            machine.Held.Clear();
            machine.Held.UnionWith(heldInputs.Select(PadButton));
            var step = MasterSystemManagedGame.Step(machine, MasterSystemManagedGame.QuietLine);
            gameplayTicks += step.FrameWaits;
            resets += step.Resets;
            var videoWrites = step.VideoWrites.ToArray();
            return Observe(frame, videoWrites);
        }

        public void Dispose()
        {
        }

        private FunctionalFrameObservation Observe(int frame, FunctionalVideoWriteObservation[] videoWrites)
        {
            var requested = MasterSystemSampleObservation.RequestedCamera(machine, build);
            var visible = MasterSystemCameraTests.ShownCamera(machine, build, $"frame {frame}");
            visibleCameraByFrame[frame] = visible;
            var state = Snapshot.Read(machine, variables);
            var signals = new Dictionary<string, long>(StringComparer.Ordinal)
            {
                ["playerX"] = state.PlayerX,
                ["playerY"] = state.PlayerY,
                ["worldFootY"] = state.PlayerY + 31,
                ["grounded"] = state.Grounded,
                ["jumpCount"] = state.JumpCount,
                ["landingCount"] = state.LandingCount,
                ["gameplayResetCount"] = state.GameplayResetCount,
                ["supportProbeCount"] = state.SupportProbeCount,
                ["wallContactCount"] = state.WallContactCount,
                ["sourceCameraX"] = state.CameraX,
                ["sourceCameraY"] = state.CameraY,
                ["requestedCameraX"] = requested.X,
                ["requestedCameraY"] = requested.Y,
                ["visibleCameraX"] = visible.X,
                ["visibleCameraY"] = visible.Y,
                ["displayEnabled"] = machine.DisplayEnabled ? 1 : 0,
            };
            var pieces = ShownPieces(machine);
            return new FunctionalFrameObservation(
                frame,
                gameplayTicks,
                AudioServiceTicks: 0,
                resets,
                signals,
                camera.Observe(requested, visible),
                Bank: Bank(machine),
                Background: ScrolledBackground(machine),
                Sprites: [new FunctionalSpriteObservation("player", pieces.Count > 0, Flatten(pieces))],
                VideoWrites: videoWrites,
                OamWrites: []);
        }
    }

    // The authored world under the camera the machine applied and, with a mechanics timeline, the
    // player it places: the pieces of its pose and flip, cut from its art, where the hardware shows them.
    private sealed class PlatformerOracle(
        Func<int, int, int> world,
        PlatformerMachineFactory factory,
        PlatformerLandingReferenceTimeline? timeline,
        SpriteArt art) : IFunctionalFrameOracle
    {
        public FunctionalFrameExpectation ExpectedFrame(int frame)
        {
            var background = ExpectedBackground(world, factory.VisibleCameraByFrame[frame]);
            if (timeline is null)
            {
                return new FunctionalFrameExpectation(frame, background);
            }

            var state = timeline.ExpectedDrawState(frame);
            var pieces = art.Pieces(state.Grounded ? 0 : 4, state.FlipX, state.PlayerX - state.CameraX, state.PlayerY - state.CameraY);
            return new FunctionalFrameExpectation(frame, background, [new FunctionalSpriteExpectation("player", pieces.Count > 0, Flatten(pieces))]);
        }
    }

    private static IReadOnlyDictionary<string, ushort> Variables(MasterSystemCompileResult compiled) =>
        compiled.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);

    // Several tests play or compare the same sample, so each compiles once.
    private static readonly ConcurrentDictionary<string, Lazy<MasterSystemCompileResult>> CompiledSamples = new(StringComparer.Ordinal);

    private static MasterSystemCompileResult Compile(string sampleId) =>
        CompiledSamples.GetOrAdd(sampleId, _ => new(() =>
        {
            // The project resolves its assets from its own directory, as the CLI does.
            var directory = TestRepository.Path($"samples/{sampleId}");
            return MasterSystemRomCompiler.CompileSourceWithReport(
                File.ReadAllText(Path.Combine(directory, "src", "main.rcs")),
                directory,
                sdkLibraryRegistry: Portable2DTestLibrary.Registry,
                sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
        })).Value;
}
