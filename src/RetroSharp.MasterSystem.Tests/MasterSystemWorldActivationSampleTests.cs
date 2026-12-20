namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.FunctionalAcceptance;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.Sdk.Portable2D.MasterSystem;
using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

// The world-activation sample on the Master System, from the same source as on the Game Boy and the
// NES: Stage1 with its crawler, Stage2 with its own art and no actor, then Stage1 again with its crawler
// spawned afresh, the music playing throughout. Each activation turns the display off, copies the
// world, empties the ActorSlots pool its Tiled layers fill and turns the display back on.
public sealed class MasterSystemWorldActivationSampleTests(ITestOutputHelper output)
{
    private const string SampleDirectory = "samples/world-activation";
    private const string Stage1Map = "samples/shared/world-activation/stage1.tmj";
    private const string Stage2Map = "samples/shared/world-activation/stage2.tmj";

    // The crawler's art: with no Master System art, the target takes the NES art (ADR 0010).
    private const string CrawlerArt = "samples/shared/platformer-assets/sprites/crawler.nes.png";
    private const int CrawlerSize = 16;

    // Stage1's authored crawler, at (32, 96) in its "actors" layer.
    private const int AuthoredX = 32;
    private const int AuthoredY = 96;

    // Game.Run draws a frame's game before it updates it, and the next frame wait uploads what it
    // drew: a picture shows the game as the update two frames before left it.
    private const int PublishFrames = 2;

    private const int Frames = 420;

    [Fact]
    public void World_activation_passes_its_functional_scenario()
    {
        var compiled = CompileSample();
        var scenario = FunctionalScenarioLoader.Load(TestRepository.Path("validation/scenarios/world-activation.sms.json"));
        var factory = new StageMachineFactory(compiled, Variables(compiled));
        var adapter = new MasterSystemFunctionalRomAdapter(
            factory,
            new FunctionalAdapterCapabilities(
                GameplayTicks: true,
                AudioService: true,
                Background: true,
                SpriteOam: true,
                VideoWriteTiming: true));

        var report = FunctionalScenarioRunner.Run(
            scenario,
            new FunctionalRomArtifact($"{SampleDirectory}/bin/world-activation.sms", compiled.Rom),
            adapter,
            new StageOracle(factory));

        output.WriteLine($"{report.ScenarioId}: {report.Summary}");
        foreach (var check in report.TimingChecks)
        {
            output.WriteLine($"{check.Metric}: observed={check.Observed:0.###} limit={check.Limit:0.###}");
        }

        Assert.True(report.Passed, Diagnostic(report));
        Assert.Equal(0, report.Summary.UnsafeVideoWrites);
        Assert.Equal(0, report.Summary.BackgroundMismatches);
        Assert.Equal(0, report.Summary.SpriteMismatches);
        Assert.Equal(0, report.Summary.ResetCount);
    }

    // What a player sees across Stage1, Stage2 and Stage1 again: every displayed frame shows the
    // active world's tiles and colors, the display makes no VRAM write on its active lines, Stage2
    // never shows a sprite, Stage1 again starts its crawler exactly as the first time (where Tiled placed
    // it, one step taken, and then step by step as before), and the music is served once a frame, the
    // activations' included. The one exception is the first frame of an activation, with the display
    // off: Game.Run's first loading step runs past it, so that frame's tick comes on a later one (#2791).
    [Fact]
    public void Stage1_stage2_stage1_switches_worlds_cleanly_and_respawns_the_crawler_afresh()
    {
        var compiled = CompileSample();
        var variables = Variables(compiled);
        var stage1 = MasterSystemTiledWorldImporter.Import(MasterSystemProfile.MasterSystem, TestRepository.Path(Stage1Map));
        var stage2 = MasterSystemTiledWorldImporter.Import(MasterSystemProfile.MasterSystem, TestRepository.Path(Stage2Map));
        var machine = new MasterSystemTestMachine(compiled.Rom);
        machine.WatchReads(compiled.RamAddress("audio.MusicActive"));
        var entries = new List<List<(int X, int Y, int Steps)>>();
        var worlds = new List<int>();
        var musicStarted = false;
        var musicFrames = 0;
        var services = 0;
        var gaps = 0;
        var servedBefore = true;
        for (var frame = 1; frame <= Frames; frame++)
        {
            var displayOn = machine.DisplayEnabled;
            machine.RunFrame();
            Assert.All(machine.LastFrameVramWrites, write => Assert.False(
                displayOn && MasterSystemTestMachine.IsActiveDisplayLine(write.Scanline),
                $"frame {frame} wrote VRAM ${write.Address:X4} on visible line {write.Scanline} with the display on"));
            // Start counting per-frame music service on the first frame the loop actually services the active music
            // (Start() sets MusicActive before Game.Run's first Frame.Wait, so faster boot can set it one frame earlier).
            musicStarted |= machine.Peek(compiled.RamAddress("audio.MusicActive")) != 0 && machine.LastFrameWatchedReads > 0;
            if (musicStarted)
            {
                musicFrames += 1;
                services += machine.LastFrameWatchedReads;
                var loading = !machine.DisplayEnabled && machine.Peek(compiled.RamAddress("world activation.PendingWorld")) != 0;
                var served = machine.LastFrameWatchedReads >= 1;
                Assert.True(served || loading && servedBefore, $"frame {frame}: the music was not served");
                gaps += served ? 0 : 1;
                servedBefore = served;
                Assert.True(machine.Peek(compiled.RamAddress("audio.MusicActive")) != 0, $"frame {frame}: the music stopped");
            }

            var active = machine.Peek(compiled.RamAddress("world activation.ActiveWorld"));
            if (worlds.Count == 0 || worlds[^1] != active)
            {
                worlds.Add(active);
                if (active == 1)
                {
                    entries.Add([]);
                }
            }

            if (!machine.DisplayEnabled)
            {
                continue;
            }

            var world = active == 1 ? stage1 : active == 2 ? stage2 : throw new InvalidOperationException($"frame {frame}: the display is on with no active scene");
            // The camera never moves: it stays at its start left of and above a world smaller than the screen, which
            // shows centred (#3604, #3635), and neither scrolls nor blanks the left column.
            Assert.Equal(
                ExpectedBackground(WorldTiles(world), Start(world)),
                ScrolledBackground(machine).Select(cell => new FunctionalBackgroundExpectation(cell.Location, cell.Tile, cell.Palette)));
            AssertColors(machine, world, $"frame {frame} in Stage{active}");
            if (active == 2)
            {
                Assert.True(ShownPieces(machine).Count == 0, $"frame {frame}: Stage2 shows a sprite");
            }
            else if (machine.Peek(variables["game.enemies.slots[0].live"]) != 0)
            {
                entries[^1].Add((Word(machine, variables, "game.enemies.slots[0].motion.x"), Word(machine, variables, "game.enemies.slots[0].motion.y"), machine.Peek(variables["game.enemies.slots[0].motion.steps"])));
            }
        }

        Assert.Equal(musicFrames, services);
        Assert.True(gaps <= 3, $"{gaps} frames went without the music, more than one for each of the three activations");
        Assert.Equal([0, 1, 2, 1], worlds);
        Assert.Equal(2, entries.Count);
        Assert.Equal((AuthoredX + 1, AuthoredY, 1), entries[1][0]);
        Assert.Equal(entries[0].Take(100), entries[1].Take(100));
        Assert.Equal(0, machine.ResetCount);
    }

    // A stage's tiles: both stages are narrower than the screen, so the blank tile shows either side of
    // their columns (#3330) and below their rows.
    private static Func<int, int, int> WorldTiles(MasterSystemTiledWorld world) =>
        (x, y) => y >= 0 && y < world.World.Height && x >= 0 && x < world.World.Width ? world.World.TileAt(x, y) : 0;

    // The camera's start over a stage: left of it by half the columns it leaves free, and above it by half the rows, so
    // that it shows centred (#3604, #3635).
    private static (int X, int Y) Start(MasterSystemTiledWorld world)
    {
        var screen = MasterSystemProfile.MasterSystem.Capabilities.ScreenTiles;
        return (-((screen.Width - world.World.Width) / 2) * 8, -(Math.Max(0, screen.Height - world.World.Height) / 2) * 8);
    }

    private static void AssertColors(MasterSystemTestMachine machine, MasterSystemTiledWorld world, string context)
    {
        var cram = machine.Cram(0, 16);
        for (var entry = 0; entry < world.BackgroundColors.Count; entry++)
        {
            if (world.BackgroundColors[entry] is { } color)
            {
                Assert.True(color == cram[entry], $"{context}: CRAM entry {entry} is {cram[entry]:X2}, the scene's color is {color:X2}");
            }
        }
    }

    private sealed record StageFrame(bool DisplayOn, int ActiveWorld, bool Transitioning, bool ActorActive, int ActorX, int ActorY);

    private sealed class StageMachineFactory(MasterSystemCompileResult build, IReadOnlyDictionary<string, ushort> variables) : IFunctionalRomMachineFactory
    {
        public Dictionary<int, StageFrame> Frames { get; } = [];

        public IFunctionalRomMachine Create(ReadOnlyMemory<byte> exactRom) =>
            new StageMachine(new MasterSystemTestMachine(exactRom.ToArray()), build, variables, Frames);
    }

    // A gameplay tick is one frame wait, which clears the frame interrupt flag once per loop; an audio
    // service tick is one Audio.Update, which reads the music flag once. While the display is off the
    // player sees no background and no sprite, so the frame observes none.
    private sealed class StageMachine(MasterSystemTestMachine machine, MasterSystemCompileResult build, IReadOnlyDictionary<string, ushort> variables, IDictionary<int, StageFrame> frames) : IFunctionalRomMachine
    {
        private long gameplayTicks;
        private long audioServiceTicks;
        private bool watching;

        public FunctionalFrameObservation ObserveInitial() => Observe(0, displayOnAtStart: false);

        public FunctionalFrameObservation AdvanceFrame(int frame, IReadOnlySet<string> heldInputs)
        {
            if (!watching)
            {
                machine.TraceWritesTo(Layout.Interrupts.FramePending);
                machine.WatchReads(build.RamAddress("audio.MusicActive"));
                watching = true;
            }

            machine.Held.Clear();
            machine.Held.UnionWith(heldInputs.Select(PadButton));
            var displayOnAtStart = machine.DisplayEnabled;
            machine.RunFrame();
            gameplayTicks += machine.LastFrameTracedWrites.Count(write => write.Value == 0);
            audioServiceTicks += machine.LastFrameWatchedReads;
            return Observe(frame, displayOnAtStart);
        }

        public void Dispose()
        {
        }

        private int Byte(string name) => machine.Peek(variables[name]);

        private FunctionalFrameObservation Observe(int frame, bool displayOnAtStart)
        {
            var displayOn = machine.DisplayEnabled;
            var state = new StageFrame(
                displayOn,
                machine.Peek(build.RamAddress("world activation.ActiveWorld")),
                machine.Peek(build.RamAddress("world activation.PendingWorld")) != 0,
                Byte("game.enemies.slots[0].live") != 0,
                Word(machine, variables, "game.enemies.slots[0].motion.x"),
                Word(machine, variables, "game.enemies.slots[0].motion.y"));
            frames[frame] = state;
            var signals = new Dictionary<string, long>(StringComparer.Ordinal)
            {
                ["activeWorld"] = state.ActiveWorld,
                ["pendingWorld"] = machine.Peek(build.RamAddress("world activation.PendingWorld")),
                ["stage"] = Byte("game.stage"),
                ["actorActive"] = state.ActorActive ? 1 : 0,
                ["actorX"] = state.ActorX,
                ["actorY"] = state.ActorY,
                ["actorSteps"] = Byte("game.enemies.slots[0].motion.steps"),
                ["musicActive"] = machine.Peek(build.RamAddress("audio.MusicActive")) != 0 ? 1 : 0,
                ["displayEnabled"] = displayOn ? 1 : 0,
            };
            var pieces = displayOn ? ShownPieces(machine) : [];
            return new FunctionalFrameObservation(
                frame,
                gameplayTicks,
                audioServiceTicks,
                machine.ResetCount,
                signals,
                Background: displayOn ? ScrolledBackground(machine) : [],
                Sprites: [new FunctionalSpriteObservation("crawler", pieces.Count > 0, Flatten(pieces))],
                VideoWrites: VideoWrites(machine, frame, displayOnAtStart),
                OamWrites: []);
        }
    }

    // The active world's tiles under the camera at its start, and the crawler where the update before the
    // draw left it, less the camera, cut from its art; nothing while the display is off.
    private sealed class StageOracle(StageMachineFactory factory) : IFunctionalFrameOracle
    {
        private readonly MasterSystemTiledWorld stage1 = MasterSystemTiledWorldImporter.Import(MasterSystemProfile.MasterSystem, TestRepository.Path(Stage1Map));
        private readonly MasterSystemTiledWorld stage2 = MasterSystemTiledWorldImporter.Import(MasterSystemProfile.MasterSystem, TestRepository.Path(Stage2Map));
        private readonly SpriteArt crawler = SpriteArt.Load(TestRepository.Path(CrawlerArt), CrawlerSize, CrawlerSize);

        public FunctionalFrameExpectation ExpectedFrame(int frame)
        {
            var shown = factory.Frames[frame];
            if (!shown.DisplayOn)
            {
                return new FunctionalFrameExpectation(frame, [], [new FunctionalSpriteExpectation("crawler", false, [])]);
            }

            // Game.Run draws only outside an activation, and the first frame it draws after one empties
            // the pool first.
            var drawn = factory.Frames[frame - PublishFrames];
            var drew = !drawn.Transitioning && !factory.Frames[frame - PublishFrames - 1].Transitioning;
            var stage = shown.ActiveWorld == 1 ? stage1 : stage2;
            var camera = Start(stage);
            var pieces = drew && drawn.ActorActive ? crawler.Pieces(0, flipX: false, drawn.ActorX - camera.X, drawn.ActorY - camera.Y) : [];
            return new FunctionalFrameExpectation(
                frame,
                ExpectedBackground(WorldTiles(stage), Start(stage)),
                [new FunctionalSpriteExpectation("crawler", pieces.Count > 0, Flatten(pieces))]);
        }
    }

    private static IReadOnlyDictionary<string, ushort> Variables(MasterSystemCompileResult compiled) =>
        compiled.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);

    private static short Word(MasterSystemTestMachine machine, IReadOnlyDictionary<string, ushort> variables, string name) =>
        (short)(machine.Peek(variables[name]) | (machine.Peek((ushort)(variables[name] + 1)) << 8));

    // The sample's crawler embeds a RetroSharp.Kinematics piece, so its build composes that library too.
    private static MasterSystemCompileResult CompileSample() =>
        MasterSystemRomCompiler.CompileSourceWithReport(
            File.ReadAllText(TestRepository.Path($"{SampleDirectory}/src/main.rcs")),
            TestRepository.Path(SampleDirectory),
            sdkLibraryRegistry: EnemyMotionProgram.Registry(),
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
}
