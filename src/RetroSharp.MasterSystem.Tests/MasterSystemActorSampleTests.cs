namespace RetroSharp.MasterSystem.Tests;

using RetroSharp.FunctionalAcceptance;
using RetroSharp.MasterSystem.Testing;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Plugins.Portable2D;
using RetroSharp.TestSupport;
using Xunit;
using Xunit.Abstractions;
using static RetroSharp.MasterSystem.Tests.MasterSystemSampleObservation;
using Layout = RetroSharp.MasterSystem.MasterSystemRuntimeMemoryLayout;

// The ActorSlots enemy samples on the Master System, from the same source as on the Game Boy and the
// NES: actor-framework scrolls its camera across Tiled spawns and back, four-slot-fixed-collection
// places four independent actors every frame, and actor-contact-lifecycle defeats one of two
// overlapping crawlers, shows its defeated frame for its three steps and frees its slot. Each pool's
// Draw rotates which band of SAT slots shows which of its slots, so the tests compare what the pool
// shows as a whole: the pieces of every actor it drew, wherever they sit among its bands.
public sealed class MasterSystemActorSampleTests(ITestOutputHelper output)
{
    private const string Pool = "enemies";

    // actor-framework's world: a 60x2 Tiled band, shown once, centred on the screen (#3635); the rows above and below
    // it stay blank.
    private const int ActorWorldRows = 2;

    // What each source fixes: its art and actor pool, how a slot of the pool shows (whether it is
    // live, where, in which frame and facing; a defeated Bat and a defeated lifecycle Crawler show frame
    // 1, and actor.png has only frame 0, so a frame past the last draws nothing on the Master System),
    // the world on screen, its camera, and how many frames after a loop leaves its state the screen
    // shows it: a loop that draws at its end is uploaded by the next frame wait; one that draws first
    // shows the state the loop before left, a frame later.
    private static readonly Dictionary<string, ActorSample> SampleById = new(StringComparer.Ordinal)
    {
        ["actor-framework"] = new(
            "samples/actor-framework/actors.rcs",
            "samples/actor-framework/assets/sprites/actor.png",
            8,
            8,
            Capacity: 2,
            ActorFrameworkSlot,
            ActorFrameworkWorld(),
            HasCamera: true,
            PublishFrames: 1,
            []),
        ["four-slot-fixed-collection"] = new(
            "samples/four-slot-fixed-collection/four-slot.rcs",
            "samples/shared/four-slot-fixed-collection/slot.png",
            8,
            8,
            Capacity: 4,
            (read, slot) => new(
                read.Byte($"{Pool}.slots[{slot}].live") != 0,
                read.Word($"{Pool}.slots[{slot}].worldX"),
                read.Word($"{Pool}.slots[{slot}].worldY"),
                Frame: 0,
                FlipX: read.Byte($"{Pool}.slots[{slot}].facingLeft") != 0),
            (_, _) => 0,
            HasCamera: false,
            PublishFrames: 1,
            ["completedComparisons", "completedContactTotal", "completedStateTotal", "completedTickTotal"]),
        ["actor-contact-lifecycle"] = new(
            "samples/actor-contact-lifecycle/lifecycle.rcs",
            "samples/shared/platformer-assets/sprites/crawler.nes.png",
            16,
            16,
            Capacity: 2,
            (read, slot) => new(
                read.Byte($"{Pool}.slots[{slot}].live") != 0,
                read.Word($"{Pool}.slots[{slot}].x"),
                read.Word($"{Pool}.slots[{slot}].y"),
                Frame: read.Byte($"{Pool}.slots[{slot}].health") == 0 ? 1 : 0,
                FlipX: false),
            (_, _) => 0,
            HasCamera: false,
            PublishFrames: 2,
            ["noContactReturnedFalse", "unauthorizedDefeatSkipped", "staleContactReturnedFalse", "defeatSuccessCount", "firstIndexDefeated", "consumedContactReturnedFalse", "behaviorStatePreserved", "defeatedPresentationCount", "lifetimeActiveCount", "releaseObserved", "unexpectedSuccessCount"]),
    };

    public static TheoryData<string> Samples => new(SampleById.Keys);

    [Theory]
    [MemberData(nameof(Samples))]
    public void Sample_passes_its_functional_scenario(string sampleId)
    {
        var sample = SampleById[sampleId];
        var compiled = Compile(sample.Source);
        var scenario = FunctionalScenarioLoader.Load(TestRepository.Path($"validation/scenarios/{sampleId}.sms.json"));
        var factory = new ActorMachineFactory(sampleId, sample, compiled, Variables(compiled));
        var adapter = new MasterSystemFunctionalRomAdapter(
            factory,
            new FunctionalAdapterCapabilities(
                GameplayTicks: true,
                InputTimeline: true,
                CameraLifecycle: sample.HasCamera,
                Background: true,
                SpriteOam: true,
                VideoWriteTiming: true));

        var report = FunctionalScenarioRunner.Run(
            scenario,
            new FunctionalRomArtifact(Path.ChangeExtension(sample.Source, ".sms"), compiled.Rom),
            adapter,
            new ActorOracle(sample, factory));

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
        var lifecycle = factory.Lifecycle!;
        if (sampleId == "actor-framework")
        {
            output.WriteLine($"recycles={lifecycle.ActorSlotRecycles} contacts={lifecycle.MaximumActorTileContacts}");
            Assert.True(lifecycle.ActorSlotRecycles > 0);
            Assert.True(lifecycle.MaximumActorTileContacts > 0, "The actors must keep tile-contact state.");
        }
    }

    [Fact]
    public void Four_slot_fixed_collection_canary_preserves_independent_state()
    {
        var sample = SampleById["four-slot-fixed-collection"];
        var compiled = Compile(sample.Source);
        var variables = Variables(compiled);
        var machine = new MasterSystemTestMachine(compiled.Rom);
        int Byte(string name) => machine.Peek(variables[name]);
        var art = SpriteArt.Load(TestRepository.Path(sample.Art), sample.ArtWidth, sample.ArtHeight);
        var initialized = 0;
        for (var frame = 1; frame <= 60 && initialized == 0; frame++)
        {
            RunCheckedFrame(machine, frame);
            if (Byte("completedComparisons") == 12 && Enumerable.Range(0, 4).All(slot => Byte($"enemies.slots[{slot}].live") == 1))
            {
                initialized = frame;
            }
        }

        Assert.NotEqual(0, initialized);
        Assert.Equal(12, Byte("completedComparisons"));
        Assert.Equal(4, Byte("completedContactTotal"));
        Assert.Equal(10, Byte("completedStateTotal"));
        Assert.Equal(10, Byte("completedTickTotal"));

        // Every later frame shows the four markers where the source placed them, each mirrored while
        // its slot faced left when the loop before drew it (slot.png is symmetric, so the mirror shows
        // as the same pixels). Every slot turns round on each step.
        var mirrored = 0;
        for (var frame = initialized + 1; frame <= initialized + 240; frame++)
        {
            var drawn = Enumerable.Range(0, 4).Select(slot => Byte($"enemies.slots[{slot}].facingLeft") != 0).ToArray();
            RunCheckedFrame(machine, frame);
            Assert.Equal(
                Sorted(Enumerable.Range(0, 4).SelectMany(slot => art.Pieces(0, flipX: drawn[slot], 24 + slot, 32 + slot))),
                Sorted(ShownPieces(machine)));
            mirrored += drawn.Count(left => left);
            Assert.Equal(12, Byte("completedComparisons"));
            Assert.Equal(4, Byte("completedContactTotal"));
        }

        Assert.Equal(480, mirrored);

        Assert.Equal(0, machine.ResetCount);
    }

    [Fact]
    public void Actor_contact_lifecycle_preserves_contact_state_and_releases_one_defeated_actor_after_three_updates()
    {
        var sample = SampleById["actor-contact-lifecycle"];
        var compiled = Compile(sample.Source);
        var variables = Variables(compiled);
        var machine = new MasterSystemTestMachine(compiled.Rom);
        int Byte(string name) => machine.Peek(variables[name]);
        var art = SpriteArt.Load(TestRepository.Path(sample.Art), sample.ArtWidth, sample.ArtHeight);
        var walking = art.Pieces(0, flipX: false, 40, 40);
        var defeated = art.Pieces(1, flipX: false, 40, 40);
        var bothWalking = Sorted(walking.Concat(walking));
        var oneDefeated = Sorted(walking.Concat(defeated));
        var oneLeft = Sorted(walking);
        var shown = new List<int[]>();
        for (var frame = 1; frame <= 60; frame++)
        {
            RunCheckedFrame(machine, frame);
            if (machine.DisplayEnabled)
            {
                shown.Add(Sorted(ShownPieces(machine)));
            }
        }

        Assert.Equal(1, Byte("noContactReturnedFalse"));
        Assert.Equal(1, Byte("unauthorizedDefeatSkipped"));
        Assert.Equal(1, Byte("staleContactReturnedFalse"));
        Assert.Equal(1, Byte("defeatSuccessCount"));
        Assert.Equal(1, Byte("firstIndexDefeated"));
        Assert.Equal(1, Byte("consumedContactReturnedFalse"));
        Assert.Equal(1, Byte("behaviorStatePreserved"));
        Assert.Equal(3, Byte("defeatedPresentationCount"));
        Assert.Equal(3, Byte("lifetimeActiveCount"));
        Assert.Equal(1, Byte("releaseObserved"));
        Assert.Equal(0, Byte("unexpectedSuccessCount"));

        // Both crawlers show walking at (40, 40); then the defeated one shows its defeated frame for its
        // three steps beside the other, which keeps walking; then only the walking one is left: the
        // freed slot leaves no stale sprite.
        var firstDefeated = shown.FindIndex(pieces => pieces.SequenceEqual(oneDefeated));
        Assert.True(firstDefeated > 0, "The defeated frame must be shown.");
        Assert.All(shown.Take(firstDefeated), pieces => Assert.True(pieces.Length == 0 || pieces.SequenceEqual(bothWalking)));
        Assert.Contains(shown.Take(firstDefeated), pieces => pieces.SequenceEqual(bothWalking));
        Assert.All(shown.Skip(firstDefeated).Take(3), pieces => Assert.Equal(oneDefeated, pieces));
        Assert.All(shown.Skip(firstDefeated + 3), pieces => Assert.Equal(oneLeft, pieces));
        Assert.Equal(0, machine.ResetCount);
    }

    // One frame, observed at the quiet line once the loop has gone back to wait, with no reset and
    // no video write on the display's active lines.
    private static void RunCheckedFrame(MasterSystemTestMachine machine, int frame) =>
        MasterSystemManagedGame.AssertSafe(MasterSystemManagedGame.Step(machine, MasterSystemManagedGame.QuietLine), $"frame {frame}");

    // Pieces as one comparable list in a fixed order, whichever band of the pool showed each.
    private static int[] Sorted(IEnumerable<SpritePiece> pieces) =>
        Flatten(pieces.OrderBy(piece => piece.Y).ThenBy(piece => piece.X).ThenBy(piece => string.Join(',', piece.Rows)));

    private sealed record ActorSample(
        string Source,
        string Art,
        int ArtWidth,
        int ArtHeight,
        int Capacity,
        Func<SlotReader, int, ActorState> ReadSlot,
        Func<int, int, int> World,
        bool HasCamera,
        int PublishFrames,
        IReadOnlyList<string> SourceSignals);

    // How a slot of a pool shows, and for actor-framework which enemy it holds, its health and its
    // tile contact.
    private sealed record ActorState(
        bool Active,
        int X,
        int Y,
        int Frame,
        bool FlipX,
        FunctionalActorFrameworkKind Kind = FunctionalActorFrameworkKind.Crawler,
        int Health = 0,
        int Contact = 0);

    // The user variables of a build, read from the machine.
    private sealed class SlotReader(MasterSystemTestMachine machine, IReadOnlyDictionary<string, ushort> variables)
    {
        public bool Has(string name) => variables.ContainsKey(name);

        public int Byte(string name) => machine.Peek(variables[name]);

        public int Word(string name) => (short)(machine.Peek(variables[name]) | (machine.Peek((ushort)(variables[name] + 1)) << 8));
    }

    // A slot of actor-framework's union Enemy(Crawler, Bat, Drake): the case its tag names, and that
    // case's fields. A defeated Bat draws frame 1; the Drake keeps no tile contact.
    private static ActorState ActorFrameworkSlot(SlotReader read, int slot)
    {
        var prefix = $"{Pool}.slots[{slot}].__rs_union_";
        var tag = read.Byte(prefix + "tag");
        var field = $"{prefix}case_{tag}_";
        int Field(string name) => read.Has(field + name) ? read.Byte(field + name) : 0;
        var kind = (FunctionalActorFrameworkKind)tag;
        return new(
            Field("live") != 0,
            read.Word(field + "x"),
            read.Word(field + "y"),
            kind == FunctionalActorFrameworkKind.Bat && Field("health") == 0 ? 1 : 0,
            FlipX: false,
            kind,
            Field("health"),
            Field("state"));
    }

    private static Func<int, int, int> ActorFrameworkWorld()
    {
        var band = TiledWorld("samples/actor-framework/assets/maps/actors.tmj");
        return (x, y) => y is >= 0 and < ActorWorldRows ? band(x, y) : 0;
    }

    private sealed class ActorMachineFactory(string sampleId, ActorSample sample, MasterSystemCompileResult build, IReadOnlyDictionary<string, ushort> variables) : IFunctionalRomMachineFactory
    {
        public MasterSystemCompileResult Build => build;

        public Dictionary<int, (int X, int Y)> ShownCameraByFrame { get; } = [];

        public Dictionary<int, ActorState[]> ActorsByFrame { get; } = [];

        // What actor-framework's enemies did, as its scenario's signals name it.
        public FunctionalActorFrameworkWalk Walk { get; } = new();

        public FunctionalActorProjectileLifecycleTracker? Lifecycle { get; private set; }

        public IFunctionalRomMachine Create(ReadOnlyMemory<byte> exactRom)
        {
            Lifecycle = new FunctionalActorProjectileLifecycleTracker(sampleId);
            return new ActorMachine(new MasterSystemTestMachine(exactRom.ToArray()), sampleId, sample, variables, this);
        }
    }

    // A gameplay tick is one frame wait, which clears the frame interrupt flag once per loop. The pool
    // shows its actors in the SAT slots of its bands, one band per slot of the widest frame of its art;
    // the slots past them are the unused ones.
    private sealed class ActorMachine : IFunctionalRomMachine
    {
        private readonly MasterSystemTestMachine machine;
        private readonly string sampleId;
        private readonly ActorSample sample;
        private readonly IReadOnlyDictionary<string, ushort> variables;
        private readonly ActorMachineFactory owner;
        private readonly FunctionalCameraLifecycleTracker camera = new();
        private readonly SpriteArt art;
        private readonly int piecesPerActor;
        private long gameplayTicks;
        private int resets;
        private bool watching;

        public ActorMachine(MasterSystemTestMachine machine, string sampleId, ActorSample sample, IReadOnlyDictionary<string, ushort> variables, ActorMachineFactory owner)
        {
            this.machine = machine;
            this.sampleId = sampleId;
            this.sample = sample;
            this.variables = variables;
            this.owner = owner;
            art = SpriteArt.Load(TestRepository.Path(sample.Art), sample.ArtWidth, sample.ArtHeight);
            piecesPerActor = art.MaximumPieces;
        }

        public FunctionalFrameObservation ObserveInitial() => Observe(0, videoWrites: [], []);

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
            return Observe(frame, videoWrites, heldInputs.ToArray());
        }

        public void Dispose()
        {
        }

        private int Byte(string name) => machine.Peek(variables[name]);

        private static FunctionalSpriteObservation Unused(List<SpritePiece> pieces) => new("unused", pieces.Count > 0, Flatten(pieces));

        private FunctionalFrameObservation Observe(int frame, FunctionalVideoWriteObservation[] videoWrites, IReadOnlyList<string> heldInputs)
        {
            var shownCamera = MasterSystemCameraTests.ShownCamera(machine, owner.Build, $"frame {frame}", imageStartY: MasterSystemCameraTests.ImageStartY(machine, owner.Build));
            owner.ShownCameraByFrame[frame] = shownCamera;
            var read = new SlotReader(machine, variables);
            var actors = Enumerable.Range(0, sample.Capacity).Select(slot => sample.ReadSlot(read, slot)).ToArray();
            owner.ActorsByFrame[frame] = actors;
            var shown = ShownPieces(machine, 0, sample.Capacity * piecesPerActor);
            var sprites = new[]
            {
                new FunctionalSpriteObservation(Pool, shown.Count > 0, Sorted(shown)),
                Unused(ShownPieces(machine, sample.Capacity * piecesPerActor)),
            };
            if (sampleId == "actor-framework")
            {
                owner.Walk.Update(
                    read.Word("cameraX"),
                    actors.Select(actor => new FunctionalActorFrameworkSlot(actor.Active, actor.Kind, actor.X, actor.Health, actor.Contact)).ToArray(),
                    read.Byte("authoredCrawlers"));
            }

            UpdateLifecycle(frame, heldInputs, actors, shown);

            var signals = sample.SourceSignals.ToDictionary(name => name, name => (long)Byte(name), StringComparer.Ordinal);
            signals["visibleCameraX"] = shownCamera.X;
            signals["poolCapacity"] = sample.Capacity;
            signals["displayEnabled"] = machine.DisplayEnabled ? 1 : 0;
            if (sampleId == "actor-framework")
            {
                signals["sourceCameraX"] = read.Word("cameraX");
                foreach (var (name, value) in owner.Walk.Signals)
                {
                    signals[name] = value;
                }
            }

            return new FunctionalFrameObservation(
                frame,
                gameplayTicks,
                AudioServiceTicks: 0,
                resets,
                signals,
                sample.HasCamera ? camera.Observe(MasterSystemSampleObservation.RequestedCamera(machine, owner.Build), shownCamera) : null,
                Background: ScrolledBackground(machine),
                Sprites: sprites,
                VideoWrites: videoWrites,
                OamWrites: []);
        }

        // Each slot shows once every piece the loop that drew it placed is among the pool's shown
        // pieces.
        private void UpdateLifecycle(int frame, IReadOnlyList<string> heldInputs, ActorState[] actors, IReadOnlyList<SpritePiece> shown)
        {
            var drawn = owner.ActorsByFrame.GetValueOrDefault(frame - sample.PublishFrames);
            var camera = owner.ShownCameraByFrame[frame];
            var shownSet = shown.Select(piece => Flatten([piece])).ToList();
            bool Shows(int slot)
            {
                if (drawn is null || !drawn[slot].Active)
                {
                    return false;
                }

                var pieces = Drawn(art, drawn[slot], camera);
                return pieces.Count > 0 && pieces.All(piece => shownSet.Any(item => item.SequenceEqual(Flatten([piece]))));
            }

            owner.Lifecycle!.Update(new(
                frame,
                heldInputs,
                actors.Select((actor, slot) => new FunctionalDynamicSpriteLifecycleObservation(
                    $"{Pool}.slots[{slot}]",
                    FunctionalDynamicSpriteKind.Actor,
                    actor.Active,
                    Shows(slot))).ToArray(),
                ActiveActorCount: actors.Count(actor => actor.Active),
                Actors: actors.Select(actor => new FunctionalActorContactObservation(actor.Active, actor.Contact, actor.Y, 0)).ToArray()));
        }
    }

    // The pieces an actor's draw places: the frame and facing its state chose, cut from its art, where
    // the hardware shows them under the camera its loop applied; none for a frame past the art's last.
    private static List<SpritePiece> Drawn(SpriteArt art, ActorState actor, (int X, int Y) camera) =>
        actor.Active && actor.Frame < art.FrameCount
            ? art.Pieces(actor.Frame, actor.FlipX, actor.X - camera.X, actor.Y - camera.Y)
            : [];

    // The authored world under the camera the scroll registers show, and every actor where the loop that drew it left
    // it, whichever band of the pool shows it. No slot past the pool's bands shows a sprite.
    private sealed class ActorOracle(ActorSample sample, ActorMachineFactory factory) : IFunctionalFrameOracle
    {
        private readonly SpriteArt art = SpriteArt.Load(TestRepository.Path(sample.Art), sample.ArtWidth, sample.ArtHeight);

        public FunctionalFrameExpectation ExpectedFrame(int frame)
        {
            var drawn = frame - sample.PublishFrames;
            var camera = factory.ShownCameraByFrame[frame];
            var pieces = factory.ActorsByFrame[drawn].SelectMany(actor => Drawn(art, actor, camera)).ToList();
            FunctionalSpriteExpectation[] sprites =
            [
                new(Pool, pieces.Count > 0, Sorted(pieces)),
                new("unused", false, []),
            ];
            return new FunctionalFrameExpectation(frame, ExpectedBackground(sample.World, camera), sprites);
        }
    }

    private static IReadOnlyDictionary<string, ushort> Variables(MasterSystemCompileResult compiled) =>
        compiled.UserVariables.ToDictionary(variable => variable.Name, variable => variable.Address, StringComparer.Ordinal);

    // The sample resolves its assets from its own directory, as the CLI does.
    private static MasterSystemCompileResult Compile(string sourcePath)
    {
        var path = TestRepository.Path(sourcePath);
        return MasterSystemRomCompiler.CompileSourceWithReport(
            File.ReadAllText(path),
            Path.GetDirectoryName(path),
            sdkLibraryRegistry: Portable2DTestLibrary.Registry,
            sdkPluginRegistry: SdkPluginRegistry.Empty.Register(Portable2DPlugin.Create()));
    }
}
