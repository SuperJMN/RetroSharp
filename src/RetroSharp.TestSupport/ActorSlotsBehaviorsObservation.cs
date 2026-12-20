namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>A world position of the sample, in pixels.</summary>
internal readonly record struct WorldPoint(int X, int Y);

/// <summary>
/// What a player sees of samples/actor-slots-behaviors, frame by frame on any target: each Hound moves
/// at most 2 px a frame and only toward the scout, and turns when the scout passes it; each Sentry stays
/// on its 64 px beat and turns at its ends; the Sentries fire Drops, which fall. Every active actor lies
/// within the lines the target shows on every frame. Every Hound and every Sentry shows on the screen,
/// and Drops show on at least 20 frames, through sprites the scout and the Hounds do not take: a
/// sprite of the target's table lies on the actor, inside the lines and columns the target shows.
/// The scout is drawn before the pools, so the table's first sprite is the scout's origin, and an
/// actor's sprite lies where the actor is relative to the scout, whatever the camera does. The sprites
/// may show up to two updates before the variables (the Master System and the Game Gear, read as each
/// frame ends), so a sprite counts when it matches one of them. The target reads the sample's
/// variables through the delegates.
/// </summary>
internal sealed class ActorSlotsBehaviorsObservation(
    Func<WorldPoint> scout,
    Func<int, WorldPoint> hound,
    Func<int, WorldPoint> sentry,
    Func<int, WorldPoint> drop,
    Func<int, bool> dropActive,
    Func<int> shots,
    int screenWidth,
    int screenHeight)
{
    // Where src/main.rcs places each Sentry; a Sentry paces 64 px right of it and back.
    private static readonly int[] SentryStarts = [48, 208];
    private const int SentryBeat = 64;
    // Two physical frames can hold two updates; past this distance the scout cannot cross a Hound
    // between two observations, so the Hound must move toward it.
    private const int ClearDistance = 6;
    // The art: a Hound is 16x16, a Sentry and a Drop 8x8.
    private const int HoundSize = 16;
    private const int MarkerSize = 8;
    // A Drop falls for about 40 frames; several must be seen, not one sprite that happens to lie there.
    private const int MinimumDropFrames = 20;

    private Snapshot previous = null!;
    private Snapshot? older;
    private readonly int[] houndDirections = new int[2];
    private readonly int[] houndTurns = new int[2];
    private readonly int[] sentryDirections = new int[2];
    private readonly int[] sentryTurns = new int[2];
    private readonly int[] houndsShown = new int[2];
    private readonly int[] sentriesShown = new int[2];
    private int dropsShown;
    private int falls;

    private sealed record Snapshot(WorldPoint Scout, WorldPoint[] Hounds, WorldPoint[] Sentries, WorldPoint[] Drops, bool[] DropsActive);

    /// <summary>Records where every actor is before the first observed frame.</summary>
    public void Start() => previous = Read();

    /// <summary>Checks the frame that just ran against the previous one, and the sprite table it ended with.</summary>
    public void Observe(int frame, IReadOnlyList<ShownCell> table)
    {
        var now = Read();
        var scoutX = now.Scout.X;
        for (var slot = 0; slot < 2; slot++)
        {
            var step = now.Hounds[slot].X - previous.Hounds[slot].X;
            Assert.True(Math.Abs(step) <= 2, $"Hound {slot} jumped {step} px on frame {frame}.");
            if (step != 0 && Math.Abs(scoutX - previous.Hounds[slot].X) > ClearDistance)
            {
                Assert.True(
                    Math.Sign(step) == Math.Sign(scoutX - previous.Hounds[slot].X),
                    $"Hound {slot} at {previous.Hounds[slot].X} moved {step} px away from the scout at {scoutX} on frame {frame}.");
            }

            Turned(step, houndDirections, houndTurns, slot);

            var sentryX = now.Sentries[slot].X;
            Assert.True(
                sentryX >= SentryStarts[slot] && sentryX <= SentryStarts[slot] + SentryBeat,
                $"Sentry {slot} at {sentryX} left its beat from {SentryStarts[slot]} to {SentryStarts[slot] + SentryBeat} on frame {frame}.");
            Turned(sentryX - previous.Sentries[slot].X, sentryDirections, sentryTurns, slot);

            if (now.DropsActive[slot] && previous.DropsActive[slot] && now.Drops[slot].Y > previous.Drops[slot].Y)
            {
                falls++;
            }
        }

        Assert.True(table.Count > 0, $"Frame {frame}: the sprite table is empty, so the scout is not drawn first.");
        for (var slot = 0; slot < 2; slot++)
        {
            InsideLines(table, now, now.Hounds[slot], HoundSize, $"Hound {slot}", frame);
            InsideLines(table, now, now.Sentries[slot], MarkerSize, $"Sentry {slot}", frame);
            if (now.DropsActive[slot])
            {
                InsideLines(table, now, now.Drops[slot], MarkerSize, $"Drop {slot}", frame);
            }
        }

        Snapshot[] recent = older is null ? [now, previous] : [now, previous, older];
        // Entries taken by the scout's 16x16 art or a Hound's do not count as a Drop.
        var taken = Matching(table, recent, snapshot => snapshot.Scout, HoundSize);
        for (var slot = 0; slot < 2; slot++)
        {
            var hound = Matching(table, recent, snapshot => snapshot.Hounds[slot], HoundSize);
            if (hound.Count > 0)
            {
                houndsShown[slot]++;
            }

            taken.UnionWith(hound);
            if (Matching(table, recent, snapshot => snapshot.Sentries[slot], MarkerSize).Count > 0)
            {
                sentriesShown[slot]++;
            }
        }

        var dropShows = false;
        for (var slot = 0; slot < 2; slot++)
        {
            var dropSlot = slot;
            var drop = Matching(table, recent, snapshot => snapshot.DropsActive[dropSlot] ? snapshot.Drops[dropSlot] : null, MarkerSize);
            dropShows |= drop.Except(taken).Any();
        }

        if (dropShows)
        {
            dropsShown++;
        }

        older = previous;
        previous = now;
    }

    /// <summary>Checks that the run showed every behavior and every actor, so the frame checks were not vacuous.</summary>
    public void AssertSeen()
    {
        for (var slot = 0; slot < 2; slot++)
        {
            Assert.True(houndTurns[slot] >= 2, $"Hound {slot} turned {houndTurns[slot]} times: it did not turn when the scout passed it.");
            Assert.True(sentryTurns[slot] >= 2, $"Sentry {slot} turned {sentryTurns[slot]} times: it did not pace back and forth.");
            Assert.True(houndsShown[slot] > 0, $"Hound {slot} never showed on the {screenWidth}x{screenHeight} screen.");
            Assert.True(sentriesShown[slot] > 0, $"Sentry {slot} never showed on the {screenWidth}x{screenHeight} screen.");
        }

        Assert.True(dropsShown >= MinimumDropFrames, $"Drops showed on the {screenWidth}x{screenHeight} screen on only {dropsShown} frames.");
        Assert.True(shots() >= 4, $"The Sentries fired {shots()} Drops.");
        Assert.True(falls >= 100, $"Drops fell on only {falls} frames.");
    }

    // An active actor lies within the lines the screen shows, wherever the camera is in X: placed
    // relative to the scout's sprite as it lies relative to the scout.
    private void InsideLines(IReadOnlyList<ShownCell> table, Snapshot snapshot, WorldPoint actor, int size, string name, int frame)
    {
        var top = table[0].Y + actor.Y - snapshot.Scout.Y;
        Assert.True(
            top >= 0 && top + size <= screenHeight,
            $"{name} at world Y {actor.Y} lies at line {top}, outside the {screenHeight} lines the screen shows, on frame {frame}.");
    }

    private Snapshot Read() => new(
        scout(),
        [hound(0), hound(1)],
        [sentry(0), sentry(1)],
        [drop(0), drop(1)],
        [dropActive(0), dropActive(1)]);

    // The entries of the table, inside the screen, that lie on the actor's art, placed relative to the
    // scout's sprite as the actor lies relative to the scout in one of the recent snapshots.
    private HashSet<int> Matching(IReadOnlyList<ShownCell> table, Snapshot[] recent, Func<Snapshot, WorldPoint?> actor, int size)
    {
        var origin = table[0];
        var entries = new HashSet<int>();
        foreach (var snapshot in recent)
        {
            if (actor(snapshot) is not { } position)
            {
                continue;
            }

            var left = origin.X + position.X - snapshot.Scout.X;
            var top = origin.Y + position.Y - snapshot.Scout.Y;
            for (var entry = 0; entry < table.Count; entry++)
            {
                var sprite = table[entry];
                if (sprite.X >= left && sprite.X < left + size && sprite.Y >= top && sprite.Y < top + size &&
                    sprite.X >= 0 && sprite.X + 8 <= screenWidth && sprite.Y >= 0 && sprite.Y + 8 <= screenHeight)
                {
                    entries.Add(sprite.Slot);
                }
            }
        }

        return entries;
    }

    private static void Turned(int step, int[] directions, int[] turns, int slot)
    {
        if (step == 0)
        {
            return;
        }

        var direction = Math.Sign(step);
        if (directions[slot] != 0 && direction != directions[slot])
        {
            turns[slot]++;
        }

        directions[slot] = direction;
    }
}
