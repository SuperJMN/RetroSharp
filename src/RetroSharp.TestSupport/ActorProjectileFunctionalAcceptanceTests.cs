namespace RetroSharp.TestSupport;

using RetroSharp.FunctionalAcceptance;
using RetroSharp.Sdk;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// The exact production ROMs of the actor and projectile samples run their functional scenarios: on every
/// frame the hardware sprites are the ones the published draw placed, the background is the program's, and
/// the pools cap, drop, reuse, bounce and expire their slots as the samples say. Each target supplies how it
/// builds a sample and how its machine shows it (<see cref="ActorProjectileMachine"/>).
/// </summary>
public abstract class ActorProjectileFunctionalAcceptanceTests(ITestOutputHelper output)
{
    // A shot slot stays live with no shot on the screen for at most this many frames in a row: the
    // 2 frames before a fired shot first shows, or, once it has left the screen, the 8 steps at 2 px a
    // frame that cross the samples' 16-px margin on Game Boy (NES and Master System have none) plus
    // those 2 frames of publish delay. Past 12, a slot is held after its shot left, and the next shot
    // would fire late.
    private const int MaximumFramesLiveOffScreen = 12;

    // The floor the bouncing samples draw: world rows 16 and 17 under the whole screen, with the
    // camera at the origin. A live shot over it bounces up before its top reaches the floor's top.
    private const int FloorTop = 16 * 8;
    private const int FloorBottom = 18 * 8;

    // The projectile samples every target runs; a target that runs actor-framework too runs it from a fact of its own.
    public static TheoryData<string> Samples => new() { "shots-simple", "shots-bouncy", "runner-projectile" };

    /// <summary>The extension of the target's ROMs and of its scenarios: gb, nes or sms.</summary>
    internal abstract string Extension { get; }

    /// <summary>Builds a sample's source, whose assets resolve from <paramref name="directory"/>.</summary>
    internal abstract ActorProjectileBuild Build(SdkProjectSources source, string directory);

    /// <summary>The target's in-process adapter, which runs the scenario on the factory's machines.</summary>
    internal abstract IFunctionalRomAdapter Adapter(IFunctionalRomMachineFactory factory, FunctionalAdapterCapabilities capabilities);

    [Theory]
    [MemberData(nameof(Samples))]
    public void Exact_production_rom_preserves_actor_and_projectile_integrity(string sampleId)
    {
        // actor-framework is one file; the other samples are packages whose namespace is their name.
        var directory = TestRepository.Path($"samples/{sampleId}");
        var packaged = sampleId != "actor-framework";
        var sourcePath = Path.Combine(directory, packaged ? "src/main.rcs" : "actors.rcs");
        var file = new PhysicalNamespaceSourceFile(sourcePath, File.ReadAllText(sourcePath));
        var rootNamespace = string.Concat(sampleId.Split('-').Select(word => char.ToUpperInvariant(word[0]) + word[1..]));
        var source = packaged ? SdkProjectSources.InNamespaces([file], rootNamespace, Path.Combine(directory, "src")) : SdkProjectSources.Plain([file]);

        var build = Build(source, directory);
        var scenario = FunctionalScenarioLoader.Load(TestRepository.Path($"validation/scenarios/{sampleId}.{Extension}.json"));
        var factory = new MachineFactory(sampleId, build, scenario.WarmUpFrames);
        var report = FunctionalScenarioRunner.Run(
            scenario,
            new FunctionalRomArtifact(packaged ? $"samples/{sampleId}/bin/{sampleId}.{Extension}" : $"samples/actor-framework/actors.{Extension}", build.Rom),
            Adapter(factory, new(GameplayTicks: true, InputTimeline: true, CameraLifecycle: true, Background: true, SpriteOam: true, VideoWriteTiming: true)),
            new Oracle(factory));

        output.WriteLine(Summary(report));
        Assert.True(report.Passed, Diagnostic(report));
        Assert.Equal(build.Rom, factory.LoadedRom);
        Assert.All(report.TimingChecks, check => Assert.True(check.Passed, check.Metric));
        Assert.Empty(report.IntegrityFailures);
        Assert.Equal(0, report.Summary.BackgroundMismatches);
        Assert.Equal(0, report.Summary.SpriteMismatches);
        Assert.Equal(0, report.Summary.UnsafeVideoWrites);
        Assert.Equal(0, report.Summary.UnsafeOamWrites);
        var lifecycle = factory.Lifecycle;
        // The shot scenarios allow two frames. A spawn reaches OAM in the transfer after the step that
        // follows the one that accepted it, and the observer samples at fixed frame boundaries, so it
        // counts one or two frames depending on whether the accepting step ends before or after a
        // boundary. Faster code (#1272) ends it just before one; the shot shows in the same transfer as before.
        if (scenario.Budgets.MaximumSpawnToVisibleFrames is { } maximumSpawnToVisibleFrames)
        {
            Assert.True(lifecycle.MaximumSpawnToVisibleFrames <= maximumSpawnToVisibleFrames, $"a projectile became visible {lifecycle.MaximumSpawnToVisibleFrames} frames after it spawned, over {maximumSpawnToVisibleFrames}");
        }

        Assert.All(
            factory.Snapshots.Where(item => item.Key >= scenario.WarmUpFrames).Select(item => item.Value),
            snapshot => Assert.Equal(0, snapshot.UnexpectedVisibleOamSlots));

        if (sampleId == "actor-framework")
        {
            Assert.InRange(lifecycle.MaximumActiveProjectiles, 0, 2);
            Assert.True(lifecycle.ActorSlotRecycles > 0);
            Assert.True(lifecycle.MaximumActorTileContacts > 0, "The exact actor ROM must retain tile-contact state on active actors.");
            Assert.Equal(0, factory.Snapshots[scenario.WarmUpFrames + scenario.ObservationFrames].Signals["sourceCameraX"]);
        }
        else
        {
            Assert.True(lifecycle.MaximumActiveProjectiles == 2, $"Both shot slots must fly at once: at most {lifecycle.MaximumActiveProjectiles} did.");
            Assert.True(lifecycle.DroppedRequests > 0, "The authored maximum-load timeline must prove dropped requests while the pool is full.");
            Assert.True(lifecycle.ReusedProjectileSlots > 0, "At least one fixed projectile slot must despawn and be reused.");
            Assert.InRange(factory.MostFramesLiveOffScreen, 1, MaximumFramesLiveOffScreen);
        }

        if (sampleId is "shots-bouncy" or "runner-projectile")
        {
            Assert.True(lifecycle.BounceContacts > 0, "The shots must reverse vertical velocity after a floor contact.");
            Assert.True(factory.FloorSinks.Count == 0, $"A shot over the floor sank into it: {string.Join("; ", factory.FloorSinks.Take(4))}");
            Assert.True(factory.OffFloorBounces.Count == 0, $"A shot bounced away from the floor: {string.Join("; ", factory.OffFloorBounces.Take(4))}");
        }

        if (sampleId == "runner-projectile")
        {
            // The presses at frames 35 and 37 come while both shots fly; the others fire, the last two
            // back to back from the two slots the earlier shots freed.
            Assert.True(lifecycle.ActivatedSequence == scenario.Inputs.Count - 2, $"Every press but the two while both shots fly must fire: {lifecycle.ActivatedSequence} of {scenario.Inputs.Count} did.");
            Assert.True(lifecycle.ReusedProjectileSlots >= 2, $"Later presses must fire from both freed slots: {lifecycle.ReusedProjectileSlots} reuses.");
            Assert.True(lifecycle.ExpiredEffects > 0, "The muzzle-flash effect must expire during the retained run.");
            Assert.True(lifecycle.ExpiredEffects == lifecycle.ActivatedSequence, $"Each accepted shot must start a muzzle flash that expires: {lifecycle.ActivatedSequence} shots, {lifecycle.ExpiredEffects} expired flashes.");
            Assert.True(lifecycle.HiddenExpiredEffects > 0, "Expired muzzle effects must publish hidden OAM.");
        }
    }

    private static string Diagnostic(FunctionalAcceptanceReport report)
    {
        var frames = report.IntegrityFailures.Select(failure => failure.Frame).Distinct().Take(4).ToHashSet();
        var evidence = report.FrameEvidence
            .Where(item => frames.Contains(item.Observed.Frame))
            .Select(item => $"frame={item.Observed.Frame} "
                + string.Join(',', item.Observed.StateSignals?.Select(signal => $"{signal.Key}={signal.Value}") ?? []));
        return Summary(report) + Environment.NewLine + string.Join(Environment.NewLine, evidence);
    }

    private static string Summary(FunctionalAcceptanceReport report) => string.Join(
        Environment.NewLine,
        new[] { $"scenario={report.ScenarioId} passed={report.Passed}", $"summary={report.Summary}" }
            .Concat(report.TimingChecks.Select(check =>
                $"timing metric={check.Metric} passed={check.Passed} observed={check.Observed} limit={check.Limit}"))
            .Concat(report.IntegrityFailures.Take(24).Select(failure =>
                $"integrity code={failure.Code} frame={failure.Frame} detail={failure.Detail}")));

    // A sprite at a fixed run of hardware sprites, in draw order, which is OAM order: the player, then
    // one band per pass of each pool's Draw. A band's Index is its pass and Slots its pool's size; the
    // player has no pool and stays where X and Y place it in the world, which the camera's start shifts on the screen
    // over a scene shorter than the playfield (#3635).
    private sealed record SpritePlan(string Id, ActorProjectileAsset Asset, int Index, int OamSlot, int X, int Y, string Pool, int Slots);

    private sealed record ProjectedSprite(SpritePlan Plan, bool Active, bool Visible, int X, int Y, int Frame);

    private sealed record ActorFrameworkEnemy(FunctionalActorFrameworkKind Kind, bool Live, int X, int Y, int Health, int Contact);

    private sealed record Snapshot(
        IReadOnlyList<FunctionalSpriteExpectation> Sprites,
        IReadOnlyList<FunctionalBackgroundExpectation> Background,
        IReadOnlyDictionary<string, long> Signals,
        int UnexpectedVisibleOamSlots);

    private sealed class MachineFactory(string sampleId, ActorProjectileBuild build, int warmUpFrames) : IFunctionalRomMachineFactory
    {
        private readonly Dictionary<string, int> framesLiveOffScreen = new(StringComparer.Ordinal);

        public byte[]? LoadedRom { get; private set; }

        public Dictionary<int, Snapshot> Snapshots { get; } = [];

        public FunctionalActorProjectileLifecycleTracker Lifecycle { get; } = new(sampleId);

        // What actor-framework's enemies did, as its scenario's signals name it.
        public FunctionalActorFrameworkWalk Walk { get; } = new();

        // The most frames in a row a shot slot stayed live while the screen showed no shot of it,
        // as when it has just fired or has left the screen. A slot held long after its shot left
        // the screen would make the next shot fire late.
        public int MostFramesLiveOffScreen { get; private set; }

        // Each frame on which a live shot over the floor the screen draws had its top at or below the
        // floor's top, so it sank into the floor instead of bouncing off it.
        public List<string> FloorSinks { get; } = [];

        // Each bounce whose shot's moved box did not meet the floor.
        public List<string> OffFloorBounces { get; } = [];

        public int WarmUpFrames => warmUpFrames;

        public void TrackShotsOffScreen(IEnumerable<FunctionalDynamicSpriteLifecycleObservation> shots)
        {
            foreach (var shot in shots)
            {
                var run = shot.Active && !shot.ObservedVisible ? framesLiveOffScreen.GetValueOrDefault(shot.Id) + 1 : 0;
                framesLiveOffScreen[shot.Id] = run;
                MostFramesLiveOffScreen = Math.Max(MostFramesLiveOffScreen, run);
            }
        }

        public IFunctionalRomMachine Create(ReadOnlyMemory<byte> exactRom)
        {
            LoadedRom = exactRom.ToArray();
            return new Machine(sampleId, build, build.Run(LoadedRom), this);
        }
    }

    private sealed class Machine : IFunctionalRomMachine
    {
        // actor-framework's pool of two slots of the sample's union Enemy(Crawler, Bat, Drake).
        private const int EnemySlots = 2;

        private readonly string sampleId;
        private readonly ActorProjectileBuild build;
        private readonly ActorProjectileMachine target;
        private readonly MachineFactory owner;
        private readonly IReadOnlyList<SpritePlan> plans;
        private readonly Dictionary<string, int[]> expectedOam = new(StringComparer.Ordinal);
        private readonly Dictionary<string, bool> expectedVisible = new(StringComparer.Ordinal);
        private readonly Dictionary<(int X, int Y), long> cameraSequenceByPosition = [];
        private (int X, int Y)? previousRequestedCamera;
        private long cameraRequestSequence;
        private long cameraVisibleSequence;
        private int lastFrame;
        private int bounceCheckedTransfers;

        public Machine(string sampleId, ActorProjectileBuild build, ActorProjectileMachine target, MachineFactory owner)
        {
            this.sampleId = sampleId;
            this.build = build;
            this.target = target;
            this.owner = owner;
            plans = Plans();
            foreach (var plan in plans)
            {
                expectedOam.Add(plan.Id, Enumerable.Repeat(target.EmptyOamByte, plan.Asset.PieceCount * 4).ToArray());
                expectedVisible.Add(plan.Id, false);
            }
        }

        // actor-framework draws after its simulation; the projectile samples draw first.
        private bool DrawsLast => sampleId == "actor-framework";

        public FunctionalFrameObservation ObserveInitial()
        {
            target.Run(0, new HashSet<string>());
            return Observe(0, new HashSet<string>());
        }

        public FunctionalFrameObservation AdvanceFrame(int frame, IReadOnlySet<string> heldInputs)
        {
            if (frame != lastFrame + 1)
            {
                throw new InvalidOperationException($"Expected frame {lastFrame + 1}, received {frame}.");
            }

            target.Run(frame, heldInputs);
            lastFrame = frame;
            return Observe(frame, heldInputs);
        }

        public void Dispose()
        {
        }

        private FunctionalFrameObservation Observe(int frame, IReadOnlySet<string> heldInputs)
        {
            var camera = target.ScrollCamera;
            var published = PublishedMemory();
            var shown = Project(target.Transfers == 0 ? camera : target.PublishedCamera(published), published);
            var actual = CaptureSprites(shown);
            UpdateLifecycle(frame, heldInputs, actual, published);
            CrossCheckPublishedOam(frame);
            var signals = Signals(camera, actual);
            var expected = ExpectedSprites(shown);
            var unused = actual[^1];
            expected.Add(new("unused-oam", false, Enumerable.Repeat(target.EmptyOamByte, unused.Oam.Count).ToArray(), unused.OamSlot));
            owner.Snapshots[frame] = new(expected, target.ExpectedBackground(camera), signals, unused.Oam.Chunk(4).Count(target.PieceVisible));
            return new FunctionalFrameObservation(
                frame,
                target.Ticks,
                target.AudioTicks,
                target.Resets,
                signals,
                CameraObservation(target.RequestedCamera, camera),
                Background: target.ShownBackground(camera),
                Sprites: actual,
                VideoWrites: target.TakeVideoWrites(),
                OamWrites: target.TakeOamWrites(),
                Spawn: owner.Lifecycle.Spawn);
        }

        private Dictionary<string, long> Signals((int X, int Y) camera, IReadOnlyList<FunctionalSpriteObservation> actual)
        {
            var lifecycle = owner.Lifecycle;
            var signals = new Dictionary<string, long>(StringComparer.Ordinal)
            {
                ["sourceTick"] = target.Ticks,
                ["sourceCameraX"] = DrawsLast ? target.Memory(build.Variables["cameraX"]) : 0,
                ["visibleCameraX"] = camera.X,
                ["displayEnabled"] = target.DisplayOn ? 1 : 0,
                ["poolCapacity"] = DrawsLast ? EnemySlots : PoolSlots("shots"),
                ["effectCapacity"] = PoolSlots("flashes"),
                ["activeProjectileCount"] = lifecycle.CurrentActiveProjectiles,
                ["visibleProjectileCount"] = actual.Count(sprite => sprite.Id.StartsWith("projectile-", StringComparison.Ordinal) && sprite.Visible),
                ["droppedRequests"] = lifecycle.DroppedRequests,
                ["reusedProjectileSlots"] = lifecycle.ReusedProjectileSlots,
                ["bounceContacts"] = lifecycle.BounceContacts,
                ["expiredEffects"] = lifecycle.ExpiredEffects,
                ["actorTileContactCount"] = lifecycle.CurrentActorTileContacts,
                ["groundedActorCount"] = lifecycle.CurrentGroundedActors,
                ["groundedActorMinimumWorldY"] = lifecycle.CurrentMinimumGroundedActorWorldY ?? -1,
                ["groundedActorMaximumWorldY"] = lifecycle.CurrentMaximumGroundedActorWorldY ?? -1,
            };
            if (DrawsLast)
            {
                foreach (var (name, value) in owner.Walk.Signals)
                {
                    signals[name] = value;
                }
            }

            return signals;
        }

        private void UpdateLifecycle(int frame, IReadOnlySet<string> heldInputs, IReadOnlyList<FunctionalSpriteObservation> actual, Func<int, byte> published)
        {
            var shots = PoolSlots("shots");
            var projectiles = Enumerable.Range(0, shots)
                .Select(slot => new FunctionalProjectileMotionObservation(PoolSlot(target.Memory, "shots", slot).Active, Vy(target.Memory, slot)))
                .ToArray();
            if (sampleId is "shots-bouncy" or "runner-projectile")
            {
                for (var slot = 0; slot < shots; slot++)
                {
                    var shot = PoolSlot(target.Memory, "shots", slot);
                    if (shot.Active && shot.X + 8 > 0 && shot.X < target.ScreenWidth && shot.Y >= FloorTop)
                    {
                        owner.FloorSinks.Add($"frame {frame} slot {slot} at ({shot.X}, {shot.Y})");
                    }
                }

                CheckBouncesMeetTheFloor(shots);
            }

            // actor-framework's enemies: whether each slot is live, its tile contact (1 while its box
            // overlaps the ground) and its world Y; they have no vertical velocity.
            var actors = DrawsLast
                ? Enumerable.Range(0, EnemySlots)
                    .Select(slot => Enemy(target.Memory, slot))
                    .Select(enemy => new FunctionalActorContactObservation(enemy.Live, enemy.Contact, enemy.Y, 0))
                    .ToArray()
                : [];
            if (DrawsLast)
            {
                // A frame boundary can fall inside the game's loop, after it moved the camera and
                // before its spawn calls ran, so the walk reads the snapshot taken at the latest transfer,
                // after the loop's draw, where the camera and the pool agree.
                owner.Walk.Update(
                    Signed(published, "cameraX"),
                    Enumerable.Range(0, EnemySlots)
                        .Select(slot => Enemy(published, slot))
                        .Select(enemy => new FunctionalActorFrameworkSlot(enemy.Live, enemy.Kind, enemy.X, enemy.Health, enemy.Contact))
                        .ToArray(),
                    published(build.Variables["authoredCrawlers"]));
            }

            owner.Lifecycle.Update(new(
                frame,
                heldInputs.ToArray(),
                DrawsLast
                    ? PoolLifecycle("enemies", FunctionalDynamicSpriteKind.Actor, actual, published)
                    : PoolLifecycle("shots", FunctionalDynamicSpriteKind.Projectile, actual, published),
                FireTick: sampleId is "shots-simple" or "shots-bouncy" ? target.Memory(build.Variables["fireTick"]) : null,
                ActiveActorCount: actors.Count(actor => actor.Active),
                Projectiles: projectiles,
                Effects: Enumerable.Range(0, PoolSlots("flashes")).Select(FlashLifecycle).ToArray(),
                Actors: actors));
        }

        // A bounce turns a falling shot up where its moved 8x8 box meets the floor rows. One loop runs
        // between two transfers, so the first transfer that holds a shot rising after it fell holds
        // the shot where it bounced.
        private void CheckBouncesMeetTheFloor(int shots)
        {
            for (; bounceCheckedTransfers < target.Transfers; bounceCheckedTransfers++)
            {
                if (bounceCheckedTransfers == 0)
                {
                    continue;
                }

                var before = target.TransferMemory(bounceCheckedTransfers - 1);
                var after = target.TransferMemory(bounceCheckedTransfers);
                for (var slot = 0; slot < shots; slot++)
                {
                    var shot = PoolSlot(after, "shots", slot);
                    if (PoolSlot(before, "shots", slot).Active && shot.Active && Vy(before, slot) >= 0 && Vy(after, slot) < 0
                        && !(shot.Y + 8 > FloorTop && shot.Y < FloorBottom))
                    {
                        owner.OffFloorBounces.Add($"transfer {bounceCheckedTransfers} slot {slot} at ({shot.X}, {shot.Y})");
                    }
                }
            }
        }

        // A shot's vertical velocity, 0 for shots that move only sideways.
        private sbyte Vy(Func<int, byte> memory, int slot) =>
            build.Variables.TryGetValue($"shots.slots[{slot}].vy", out var address) ? unchecked((sbyte)memory(address)) : (sbyte)0;

        // The memory that fed the sprites the latest transfer published. actor-framework draws after its
        // simulation, so its memory at that transfer is the one its draws read. The projectile samples draw
        // right after the frame wait, before their simulation, so their draws read the memory captured
        // at the transfer before, which also holds the start each pool's Draw began from.
        private Func<int, byte> PublishedMemory()
        {
            var transfers = target.Transfers;
            return transfers == 0
                ? target.Memory
                : target.TransferMemory(DrawsLast || transfers == 1 ? transfers - 1 : transfers - 2);
        }

        // From the end of the warm-up the hardware sprites are the page the latest transfer published.
        private void CrossCheckPublishedOam(int frame)
        {
            if (frame >= owner.WarmUpFrames && target.Transfers != 0)
            {
                Assert.Equal(target.TransferSource(target.Transfers - 1), Enumerable.Range(0, target.SpriteCount * 4).Select(offset => (byte)target.Oam(offset)));
            }
        }

        private IReadOnlyList<ProjectedSprite> Project((int X, int Y) camera, Func<int, byte> memory) => plans.Select(plan =>
        {
            if (plan.Pool == "")
            {
                return new ProjectedSprite(plan, true, true, plan.X - camera.X, plan.Y - camera.Y, 0);
            }

            // Pass p of pool.Draw shows slot (start + p) mod N in band p and hides the band when that
            // slot is not active. A draw shows a piece the target can place on the screen (#1189), and
            // nothing for a frame past the sprite's last (#1725, #2005).
            var drawn = PoolSlot(memory, plan.Pool, (DrawStart(memory, plan.Pool, plan.Slots) + plan.Index) % plan.Slots);
            var x = drawn.X - camera.X;
            var y = drawn.Y - camera.Y;
            var visible = drawn.Active && drawn.Frame < plan.Asset.FrameCount && target.OnScreen(x, y);
            return new ProjectedSprite(plan, drawn.Active, visible, x, y, drawn.Frame);
        }).ToArray();

        // A band keeps the hardware sprites it last wrote: it writes them while its slot is live or was
        // shown, placed where the slot shows, or hidden.
        private List<FunctionalSpriteExpectation> ExpectedSprites(IReadOnlyList<ProjectedSprite> projected) => projected.Select(sprite =>
        {
            var id = sprite.Plan.Id;
            if (sprite.Visible || sprite.Active || expectedVisible[id])
            {
                var asset = sprite.Plan.Asset;
                var pieces = asset.Frames[sprite.Frame < asset.FrameCount ? sprite.Frame : 0];
                expectedOam[id] = pieces.SelectMany(piece => target.PieceOam(
                    piece,
                    piece.TileIndex,
                    sprite.Visible ? (sprite.X + piece.XOffset, sprite.Y + piece.YOffset) : null)).ToArray();
            }

            expectedVisible[id] = sprite.Visible;
            return new FunctionalSpriteExpectation(id, sprite.Visible, expectedOam[id].ToArray(), sprite.Plan.OamSlot);
        }).ToList();

        // Each plan's hardware sprites, then those no plan holds. Where the draws write the sprites they reserve, a
        // plan's are its reserved ones. Where they take the table's entries as they run (#4516), the passes that ran,
        // those of a live slot, hold the table's first entries in the order they ran, and a pass that did not run
        // holds none: it reads as hidden.
        private List<FunctionalSpriteObservation> CaptureSprites(IReadOnlyList<ProjectedSprite> projected)
        {
            int[] Oam(int slot, int count) => Enumerable.Range(slot * 4, count * 4).Select(target.Oam).ToArray();
            bool Visible(int[] oam) => oam.Chunk(4).Any(target.PieceVisible);
            var ran = plans.Select((plan, index) => !target.TakesSpriteEntriesAsDrawsRun || projected[index].Active).ToArray();
            var taken = plans.Select((plan, index) => ran[index] ? plan.Asset.PieceCount : 0).ToArray();
            var sprites = plans
                .Select((plan, index) => ran[index]
                    ? Oam(target.TakesSpriteEntriesAsDrawsRun ? taken.Take(index).Sum() : plan.OamSlot, plan.Asset.PieceCount)
                    : Enumerable.Repeat(target.EmptyOamByte, plan.Asset.PieceCount * 4).ToArray())
                .Select((oam, index) => new FunctionalSpriteObservation(plans[index].Id, Visible(oam), oam, plans[index].OamSlot))
                .ToList();
            var used = taken.Sum();
            var unused = Oam(used, target.SpriteCount - used);
            sprites.Add(new FunctionalSpriteObservation("unused-oam", Visible(unused), unused, used));
            return sprites;
        }

        private FunctionalCameraLifecycleObservation? CameraObservation((int X, int Y) requested, (int X, int Y) visible)
        {
            if (!DrawsLast)
            {
                return null;
            }

            if (previousRequestedCamera != requested)
            {
                cameraRequestSequence++;
                previousRequestedCamera = requested;
                cameraSequenceByPosition[requested] = cameraRequestSequence;
            }

            if (cameraSequenceByPosition.TryGetValue(visible, out var sequence))
            {
                cameraVisibleSequence = sequence;
            }

            return new(cameraRequestSequence, cameraVisibleSequence, cameraVisibleSequence, cameraVisibleSequence);
        }

        // Each slot of a pool as the lifecycle tracker follows it: live in memory now, and shown by the
        // band that the published draw gave it, which the pool's rotation moves every frame.
        private FunctionalDynamicSpriteLifecycleObservation[] PoolLifecycle(
            string pool,
            FunctionalDynamicSpriteKind kind,
            IReadOnlyList<FunctionalSpriteObservation> actual,
            Func<int, byte> published)
        {
            var slots = pool == "enemies" ? EnemySlots : PoolSlots(pool);
            var start = DrawStart(published, pool, slots);
            var band = plans.First(plan => plan.Pool == pool).Id[..^1];
            var observed = Enumerable.Range(0, slots)
                .Select(slot => new FunctionalDynamicSpriteLifecycleObservation(
                    $"{pool}.slots[{slot}]",
                    kind,
                    PoolSlot(target.Memory, pool, slot).Active,
                    actual.Single(item => item.Id == $"{band}{(slot - start + (slots * 2)) % slots}").Visible))
                .ToArray();
            if (kind == FunctionalDynamicSpriteKind.Projectile)
            {
                owner.TrackShotsOffScreen(observed);
            }

            return observed;
        }

        // The slot that the published draw of a pool showed in its first band. actor-framework draws
        // last, so the snapshot taken at the transfer after its draw holds the start the draw already
        // stepped; the projectile samples draw first, and their snapshot holds the start their draw
        // began from.
        private int DrawStart(Func<int, byte> memory, string pool, int slots)
        {
            var start = memory(build.Variables[$"{pool}.start"]);
            return DrawsLast ? (start + slots - 1) % slots : start;
        }

        // A slot as its pool's draw shows it: live, at which world position, in which frame.
        private (bool Active, int X, int Y, int Frame) PoolSlot(Func<int, byte> memory, string pool, int slot)
        {
            if (pool == "enemies")
            {
                var enemy = Enemy(memory, slot);
                return (enemy.Live, enemy.X, enemy.Y, enemy.Kind == FunctionalActorFrameworkKind.Bat && enemy.Health == 0 ? 1 : 0);
            }

            return (
                memory(build.Variables[$"{pool}.slots[{slot}].active"]) != 0,
                Signed(memory, $"{pool}.slots[{slot}].x"),
                Signed(memory, $"{pool}.slots[{slot}].y"),
                0);
        }

        // A slot of actor-framework's union: the case its tag names, and that case's fields. A defeated
        // Bat draws frame 1; the Drake keeps no tile contact.
        private ActorFrameworkEnemy Enemy(Func<int, byte> memory, int slot)
        {
            var prefix = $"enemies.slots[{slot}].__rs_union_";
            var tag = memory(build.Variables[prefix + "tag"]);
            var field = $"{prefix}case_{tag}_";
            int Field(string name) => build.Variables.TryGetValue(field + name, out var address) ? memory(address) : 0;
            return new(
                (FunctionalActorFrameworkKind)tag,
                Field("live") != 0,
                Signed(memory, field + "x"),
                Signed(memory, field + "y"),
                Field("health"),
                Field("state"));
        }

        private FunctionalEffectLifecycleObservation FlashLifecycle(int slot)
        {
            var flash = PoolSlot(target.Memory, "flashes", slot);
            return new(flash.Active, flash.Active && target.OnScreen(flash.X, flash.Y));
        }

        // How many slots the sample's pool of that name has: 0 when it declares none.
        private int PoolSlots(string pool) =>
            Enumerable.Range(0, 8).Count(slot => build.Variables.ContainsKey($"{pool}.slots[{slot}].active"));

        private int Signed(Func<int, byte> memory, string name) =>
            unchecked((short)(memory(build.Variables[name]) | (memory(build.Variables[name] + 1) << 8)));

        private List<SpritePlan> Plans()
        {
            ActorProjectileAsset Asset(string name) => build.Assets.Single(pair => pair.Key == name || pair.Key.EndsWith($".{name}", StringComparison.Ordinal)).Value;
            IEnumerable<(string Id, string Asset, int Index, int X, int Y, string Pool, int Slots)> Bands(string band, string asset, string pool, int slots) =>
                Enumerable.Range(0, slots).Select(index => ($"{band}-{index}", asset, index, 0, 0, pool, slots));

            // Every case of actor-framework's union draws one ActorMarker piece, so the cases share one
            // band per pass.
            var definitions = sampleId switch
            {
                "actor-framework" => Bands("actor", "ActorMarker", "enemies", 2).ToList(),
                "runner-projectile" => [("player", "PilotArt", 0, 72, 96, "", 0), .. Bands("projectile", "FireballArt", "shots", 2), .. Bands("effect", "FlashArt", "flashes", 4)],
                "shots-simple" => [("player", "PlayerArt", 0, 24, 72, "", 0), .. Bands("projectile", "ShotArt", "shots", 2)],
                _ => [("player", "PlayerArt", 0, 16, 120, "", 0), .. Bands("projectile", "ShotArt", "shots", 2)],
            };
            var result = new List<SpritePlan>();
            var oamSlot = 0;
            foreach (var definition in definitions)
            {
                var asset = Asset(definition.Asset);
                result.Add(new(definition.Id, asset, definition.Index, oamSlot, definition.X, definition.Y, definition.Pool, definition.Slots));
                oamSlot += asset.PieceCount;
            }

            return result;
        }
    }

    private sealed class Oracle(MachineFactory factory) : IFunctionalFrameOracle
    {
        public FunctionalFrameExpectation ExpectedFrame(int frame)
        {
            var snapshot = factory.Snapshots[frame];
            return new(frame, snapshot.Background, snapshot.Sprites);
        }
    }
}

/// <summary>
/// A sample built for one target: its exact ROM, the addresses of its user variables, its sprite assets by
/// display name, and how its machine starts from a ROM.
/// </summary>
internal sealed record ActorProjectileBuild(
    byte[] Rom,
    IReadOnlyDictionary<string, int> Variables,
    IReadOnlyDictionary<string, ActorProjectileAsset> Assets,
    Func<byte[], ActorProjectileMachine> Run);

/// <summary>A sprite asset as the target lays it out: each frame's placed pieces.</summary>
internal sealed record ActorProjectileAsset(IReadOnlyList<IReadOnlyList<ActorProjectilePiece>> Frames)
{
    public int FrameCount => Frames.Count;
    public int PieceCount => Frames[0].Count;
}

/// <summary>One hardware sprite of an asset: where it sits in the asset, its placed tile index, and its attributes/palette.</summary>
internal readonly record struct ActorProjectilePiece(int XOffset, int YOffset, int TileIndex, int Palette);

/// <summary>
/// <see cref="ActorProjectileFunctionalAcceptanceTests"/>'s samples on one target's machine: its memory and the
/// snapshots each sprite transfer took (the OAM DMA on Game Boy and NES, the VBlank upload of the sprite
/// attribute table on Master System), its hardware sprites as four bytes each and how it encodes them, its
/// background and its writes.
/// </summary>
internal abstract class ActorProjectileMachine
{
    /// <summary>Runs the machine to the end of <paramref name="frame"/> with these buttons held.</summary>
    public abstract void Run(int frame, IReadOnlySet<string> held);

    /// <summary>A byte of the program's memory now.</summary>
    public abstract byte Memory(int address);

    /// <summary>How many sprite transfers the machine ran.</summary>
    public abstract int Transfers { get; }

    /// <summary>The program's memory as a transfer captured it.</summary>
    public abstract Func<int, byte> TransferMemory(int transfer);

    /// <summary>The sprite page a transfer published.</summary>
    public abstract IReadOnlyList<byte> TransferSource(int transfer);

    /// <summary>The world pixel the scroll registers show at the screen's top-left corner.</summary>
    public abstract (int X, int Y) ScrollCamera { get; }

    /// <summary>The camera the published sprites were placed under, read from a transfer's memory.</summary>
    public abstract (int X, int Y) PublishedCamera(Func<int, byte> memory);

    /// <summary>The camera position the program requested.</summary>
    public abstract (int X, int Y) RequestedCamera { get; }

    /// <summary>How many hardware sprites the machine has.</summary>
    public abstract int SpriteCount { get; }

    /// <summary>Whether a draw takes the next entries of the sprite table when it runs, or writes the sprites it reserves.</summary>
    public abstract bool TakesSpriteEntriesAsDrawsRun { get; }

    /// <summary>A byte of OAM, four per hardware sprite.</summary>
    public abstract int Oam(int offset);

    /// <summary>The byte OAM holds where no sprite was ever written.</summary>
    public abstract int EmptyOamByte { get; }

    /// <summary>The screen's width in pixels.</summary>
    public abstract int ScreenWidth { get; }

    /// <summary>Whether a sprite drawn at this screen position shows on the screen.</summary>
    public abstract bool OnScreen(int x, int y);

    /// <summary>The four OAM bytes of a piece with this tile, shown at a screen position, or hidden when it is null.</summary>
    public abstract IEnumerable<int> PieceOam(ActorProjectilePiece piece, int tile, (int X, int Y)? shownAt);

    /// <summary>Whether four OAM bytes show a sprite.</summary>
    public abstract bool PieceVisible(int[] oam);

    /// <summary>The gameplay ticks: the frame waits the program completed.</summary>
    public abstract long Ticks { get; }

    /// <summary>The audio service ticks.</summary>
    public abstract long AudioTicks { get; }

    /// <summary>How many times the machine reset.</summary>
    public abstract int Resets { get; }

    /// <summary>Whether the screen shows the picture.</summary>
    public abstract bool DisplayOn { get; }

    /// <summary>The background cells the screen shows under this camera.</summary>
    public abstract IReadOnlyList<FunctionalBackgroundObservation> ShownBackground((int X, int Y) camera);

    /// <summary>The program's background cells under this camera.</summary>
    public abstract IReadOnlyList<FunctionalBackgroundExpectation> ExpectedBackground((int X, int Y) camera);

    /// <summary>The video writes since the last call.</summary>
    public abstract IReadOnlyList<FunctionalVideoWriteObservation> TakeVideoWrites();

    /// <summary>The OAM writes since the last call.</summary>
    public abstract IReadOnlyList<FunctionalOamWriteObservation> TakeOamWrites();
}
