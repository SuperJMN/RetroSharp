namespace RetroSharp.FunctionalAcceptance.Tests;

using Xunit;

public sealed class FunctionalActorProjectileLifecycleTrackerTests
{
    [Fact]
    public void Actor_contact_and_landing_state_retains_the_production_world_position()
    {
        var tracker = new FunctionalActorProjectileLifecycleTracker("actor-framework");

        tracker.Update(new(
            Frame: 1,
            HeldInputs: [],
            DynamicSprites: [new("actor-0", FunctionalDynamicSpriteKind.Actor, Active: true, ObservedVisible: true)],
            ActiveActorCount: 1,
            Actors: [new(Active: true, State: 1, WorldY: 8, VerticalVelocity: 0)]));

        Assert.Equal(1, tracker.CurrentActorTileContacts);
        Assert.Equal(1, tracker.CurrentGroundedActors);
        Assert.Equal(8, tracker.MinimumGroundedActorWorldY);
        Assert.Equal(8, tracker.MaximumGroundedActorWorldY);
    }

    [Fact]
    public void Lifecycle_tracker_sequences_visibility_and_preserves_pool_evidence()
    {
        var tracker = new FunctionalActorProjectileLifecycleTracker("shots-bouncy");

        tracker.Update(ProjectileFrame(
            frame: 1,
            fireTick: 1,
            active: true,
            visible: false,
            verticalVelocity: 1));
        tracker.Update(ProjectileFrame(
            frame: 2,
            fireTick: 0,
            active: true,
            visible: true,
            verticalVelocity: -1));
        tracker.Update(ProjectileFrame(
            frame: 3,
            fireTick: 1,
            active: false,
            visible: false,
            verticalVelocity: 0));
        tracker.Update(ProjectileFrame(
            frame: 4,
            fireTick: 0,
            active: false,
            visible: false,
            verticalVelocity: 0));
        tracker.Update(ProjectileFrame(
            frame: 5,
            fireTick: 1,
            active: true,
            visible: true,
            verticalVelocity: 0));

        Assert.Equal(2, tracker.ActivatedSequence);
        Assert.Equal(2, tracker.VisibleSequence);
        Assert.Equal(1, tracker.MaximumSpawnToVisibleFrames);
        Assert.Equal(1, tracker.ReusedProjectileSlots);
        Assert.Equal(1, tracker.DroppedRequests);
        Assert.Equal(1, tracker.BounceContacts);
        Assert.Equal(1, tracker.MaximumActiveProjectiles);
    }

    [Fact]
    public void Lifecycle_tracker_counts_actor_recycle_and_effect_expiry()
    {
        var actors = new FunctionalActorProjectileLifecycleTracker("actor-framework");
        actors.Update(new(
            Frame: 1,
            HeldInputs: [],
            DynamicSprites: [new("actor-0", FunctionalDynamicSpriteKind.Actor, Active: true, ObservedVisible: true)],
            ActiveActorCount: 2));
        actors.Update(new(
            Frame: 2,
            HeldInputs: [],
            DynamicSprites: [new("actor-0", FunctionalDynamicSpriteKind.Actor, Active: false, ObservedVisible: false)],
            ActiveActorCount: 1));
        actors.Update(new(
            Frame: 3,
            HeldInputs: [],
            DynamicSprites: [new("actor-0", FunctionalDynamicSpriteKind.Actor, Active: true, ObservedVisible: true)],
            ActiveActorCount: 2));

        var effects = new FunctionalActorProjectileLifecycleTracker("runner-projectile");
        effects.Update(new(
            Frame: 1,
            HeldInputs: ["b"],
            DynamicSprites: [],
            Effects: [new(Active: true, Visible: true), new(Active: false, Visible: false)]));
        effects.Update(new(
            Frame: 2,
            HeldInputs: [],
            DynamicSprites: [],
            Effects: [new(Active: false, Visible: false), new(Active: false, Visible: false)]));

        Assert.Equal(2, actors.ActorSlotRecycles);
        Assert.Equal(1, effects.ExpiredEffects);
        Assert.Equal(2, effects.HiddenExpiredEffects);
    }

    [Fact]
    public void Lifecycle_tracker_counts_the_bounces_of_runner_projectile_fireballs()
    {
        var tracker = new FunctionalActorProjectileLifecycleTracker("runner-projectile");

        tracker.Update(new(Frame: 1, HeldInputs: ["b"], DynamicSprites: [], Projectiles: [new(Active: true, VerticalVelocity: 3)]));
        tracker.Update(new(Frame: 2, HeldInputs: [], DynamicSprites: [], Projectiles: [new(Active: true, VerticalVelocity: -4)]));
        tracker.Update(new(Frame: 3, HeldInputs: [], DynamicSprites: [], Projectiles: [new(Active: true, VerticalVelocity: -3)]));

        Assert.Equal(1, tracker.BounceContacts);
    }

    private static FunctionalActorProjectileLifecycleFrame ProjectileFrame(
        int frame,
        int fireTick,
        bool active,
        bool visible,
        sbyte verticalVelocity) =>
        new(
            Frame: frame,
            HeldInputs: [],
            DynamicSprites: [new("projectile-0", FunctionalDynamicSpriteKind.Projectile, active, visible)],
            FireTick: fireTick,
            Projectiles: [new(active, verticalVelocity)]);

    [Fact]
    public void Actor_framework_walk_reads_what_happened_to_its_enemies_from_the_slots()
    {
        static FunctionalActorFrameworkSlot Crawler(int x) => new(true, FunctionalActorFrameworkKind.Crawler, x, 0);
        static FunctionalActorFrameworkSlot Bat(int health) => new(true, FunctionalActorFrameworkKind.Bat, 168, health);
        var empty = new FunctionalActorFrameworkSlot(false, FunctionalActorFrameworkKind.Crawler, 0, 0);
        var walk = new FunctionalActorFrameworkWalk();

        walk.Update(0, [Crawler(31), empty], authoredCrawlerCount: 1);
        walk.Update(1, [Crawler(30), Bat(1)], authoredCrawlerCount: 1);
        walk.Update(184, [empty, Bat(0)], authoredCrawlerCount: 1);
        walk.Update(185, [empty, empty], authoredCrawlerCount: 1);
        walk.Update(185, [new(false, FunctionalActorFrameworkKind.Drake, 300, 1), empty], authoredCrawlerCount: 1);
        walk.Update(31, [Crawler(31), empty], authoredCrawlerCount: 2);

        Assert.Equal(1, walk.Signals["crawlerRestored"]);
        Assert.Equal(1, walk.Signals["batDefeated"]);
        Assert.Equal(1, walk.Signals["batRetainedAtMargin"]);
        Assert.Equal(1, walk.Signals["batDroppedOutsideMargin"]);
        Assert.Equal(1, walk.Signals["drakeDisabled"]);
        Assert.Equal(0, walk.Signals["activeBatCount"]);
        Assert.Equal(1, walk.Signals["crawlerPaced"]);
        Assert.Equal(1, walk.Signals["enemiesOnGround"]);
        // The Crawler came back while the camera returned, which is not an immediate respawn.
        Assert.Equal(0, walk.Signals["crawlerImmediateRespawn"]);

        var early = new FunctionalActorFrameworkWalk();
        early.Update(0, [Crawler(31)], authoredCrawlerCount: 1);
        early.Update(16, [Crawler(31)], authoredCrawlerCount: 2);
        Assert.Equal(0, early.Signals["crawlerImmediateRespawn"]);
        early.Update(17, [Crawler(32)], authoredCrawlerCount: 2);
        Assert.Equal(1, early.Signals["crawlerImmediateRespawn"]);

        // A Crawler that stands still for a frame, or an enemy off the ground, shows up in the signals.
        var stalled = new FunctionalActorFrameworkWalk();
        stalled.Update(0, [Crawler(31)], authoredCrawlerCount: 1);
        stalled.Update(0, [Crawler(31)], authoredCrawlerCount: 1);
        stalled.Update(0, [new(true, FunctionalActorFrameworkKind.Bat, 168, 1, Contact: 0)], authoredCrawlerCount: 1);
        Assert.Equal(0, stalled.Signals["crawlerPaced"]);
        Assert.Equal(0, stalled.Signals["enemiesOnGround"]);

        // An enemy whose box lies wholly left of the scene has no ground there, which is not a miss; one pixel of it in
        // the scene is.
        var past = new FunctionalActorFrameworkWalk();
        past.Update(0, [new(true, FunctionalActorFrameworkKind.Crawler, -8, 0, Contact: 0)], authoredCrawlerCount: 1);
        Assert.Equal(1, past.Signals["enemiesOnGround"]);
        past.Update(0, [new(true, FunctionalActorFrameworkKind.Crawler, -7, 0, Contact: 0)], authoredCrawlerCount: 1);
        Assert.Equal(0, past.Signals["enemiesOnGround"]);
    }
}
