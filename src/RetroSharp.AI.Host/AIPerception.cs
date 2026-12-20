namespace RetroSharp.AI.Host;

/// <summary>
/// Thresholds of <see cref="AIPerception"/>, in the game's pixels and game time (<see cref="AIGameSession.GameTime"/>).
/// The defaults suit a top-down game whose hero walks about a pixel a frame at 60 Hz.
/// </summary>
public sealed record AIPerceptionOptions
{
    /// <summary>How often the host samples the declared positions.</summary>
    public TimeSpan SampleInterval { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>How long the player stands still before the host notices it.</summary>
    public TimeSpan IdleTime { get; init; } = TimeSpan.FromSeconds(6);

    /// <summary>How long the player stops, facing the companion or turned away from her, before the host notices it.</summary>
    public TimeSpan StopTime { get; init; } = TimeSpan.FromSeconds(1.5);

    /// <summary>The distance within which the player is close to the companion.</summary>
    public int NearDistance { get; init; } = 64;

    /// <summary>The distance the player must open, straight away from her, to run away from the companion.</summary>
    public int FleeDistance { get; init; } = 80;

    public TimeSpan FleeWindow { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>The time within which the player who faced the companion can turn away from her.</summary>
    public TimeSpan TurnWindow { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>The farthest the player strays from the companion while walking around her.</summary>
    public int CircleRadius { get; init; } = 80;

    /// <summary>
    /// The closest the player may come to the companion while walking around her, so brushing past her does not count
    /// as circling.
    /// </summary>
    public int CircleMinDistance { get; init; } = 12;

    /// <summary>
    /// The farthest the companion may walk while the player circles her: more than this means she is walking with him,
    /// not staying put.
    /// </summary>
    public int CircleCompanionTravel { get; init; } = 24;

    public TimeSpan CircleWindow { get; init; } = TimeSpan.FromSeconds(12);

    /// <summary>How far both must walk, the player toward the companion, for him to chase her.</summary>
    public int ChaseTravel { get; init; } = 40;

    public TimeSpan ChaseWindow { get; init; } = TimeSpan.FromSeconds(4);

    /// <summary>The farthest apart a chase keeps them.</summary>
    public int ChaseDistance { get; init; } = 128;

    /// <summary>How many times the player turns back along one axis to pace.</summary>
    public int PaceReversals { get; init; } = 3;

    public int PaceTravel { get; init; } = 96;

    public TimeSpan PaceWindow { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>The least time between two reports of one observation.</summary>
    public TimeSpan Cooldown { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// The fastest an actor moves, in pixels a second: a longer step between two samples is a jump (a respawn, a
    /// teleport), not a walk.
    /// </summary>
    public int MaxSpeed { get; init; } = 120;

    /// <summary>
    /// How far from the player the terrain an observation carries lies, a notable thing he comes upon and a tile he sees:
    /// two 16-pixel tiles. It is measured from the centre of his body when the game declares its size (<see cref="AIPerceivedFacing"/>),
    /// else from the point the game exposes, such as the top-left corner of the hero's body.
    /// </summary>
    public int TerrainDistance { get; init; } = 32;
}

/// <summary>
/// A declared actor's position and room, as the game stores them, and, for a player whose facing the game declares, the
/// step on the map he faces: (0, 0) when he faces no way, null when the game declares none.
/// </summary>
public readonly record struct AIPerceivedPosition(int X, int Y, long Room, (int X, int Y)? Facing = null);

/// <summary>
/// A notable thing within <see cref="AIPerceptionOptions.TerrainDistance"/> of the player (<see cref="TiledThing"/>):
/// <paramref name="Key"/> tells it from every other thing of every room, <paramref name="Name"/> is its class.
/// </summary>
public readonly record struct AIPerceivedThing(string Key, string Name);

/// <summary>
/// Turns the player's and the companion's sampled positions into what a companion would notice: the player standing
/// still, pacing, walking around her, running from her, chasing her, facing her or turning his back on her, each
/// notable thing he comes upon (<c>player_finds</c>), and tiles near him that were not near him before in the game (a new
/// sight, <c>player_sees_new</c>). The player's heading is the facing the game declares, else his last step, as a top-down
/// hero faces where he last walked. Each observation of his movement is reported once while its condition holds, again
/// only after it stops holding and its cooldown passes; a thing he comes upon, once a game, until <see cref="BeginGame"/>,
/// and it holds while he stays near it. A new sight is reported as <see cref="Sight"/> says. <see cref="Holds"/> says
/// whether an observation still holds, and <see cref="UsualHold"/> how long those of its name usually held. A pause is time perception does not see: what it saw before goes on after it, as
/// if the pause had not been. A change of room, a jump no walk covers or <see cref="Forget"/> forgets what was seen, but
/// not the things found nor the tiles seen.
/// </summary>
public sealed class AIPerception
{
    private const double FacingCosine = 0.7071;

    // How many of the last holds of a name say how long it usually holds (UsualHold).
    private const int RecentHolds = 5;

    private readonly AIPerceptionOptions options;
    private readonly List<Sample> history = [];
    private readonly Dictionary<string, Watch> watches = new(StringComparer.Ordinal);

    // How long the last observations of each name held, from their report to the sample that saw them over, oldest first.
    private readonly Dictionary<string, Queue<TimeSpan>> holds = new(StringComparer.Ordinal);

    // The things found in the game being played, by key: when each was reported and whether it still holds.
    private readonly Dictionary<string, Watch> finds = new(StringComparer.Ordinal);

    // The tiles near the player at a sample of the game being played; none before its first sample.
    private readonly HashSet<string> seen = new(StringComparer.Ordinal);
    private bool gameSampled;

    // The last new sight: when it began, whether it still holds, and its tiles, those it began with and those that joined
    // it; and when the last one reported was, which the cooldown counts from.
    private readonly Watch sight = new() { Name = NewSight };
    private readonly HashSet<string> sightTiles = new(StringComparer.Ordinal);
    private TimeSpan? sightReported;
    private (int X, int Y) heading;
    private TimeSpan stillSince;
    private TimeSpan? facedAt;

    // The pause under way, and the time of all pauses so far, which perception's own time, that of its samples, leaves out.
    private TimeSpan? pausedSince;
    private TimeSpan unseen;

    // Where the companion stood when the player last completed a circle around her, and whether the last sample saw one.
    private AIPerceivedPosition? circledAt;
    private bool circling;

    public AIPerception(AIPerceptionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        this.options = options;
    }

    public AIPerceptionOptions Options => options;

    /// <summary>
    /// Takes a sample made at <paramref name="time"/>, in game time (<see cref="AIGameSession.GameTime"/>), with the notable
    /// things near the player then, nearest first, and the tiles near him (<see cref="TiledSceneSummary.TilesNear"/>), and
    /// returns the observations it completes. A paused sample (the game not
    /// in play — a dialogue, menu, bag, sign or explicit busy — where the player stands while the ROM's tick still advances)
    /// is not seen, and the pause is cut out of the movement time perception measures, so the sample after it follows the
    /// one before it.
    /// </summary>
    public IReadOnlyList<AISyntheticEvent> Observe(
        TimeSpan time,
        AIPerceivedPosition player,
        AIPerceivedPosition? companion,
        bool paused,
        IReadOnlyList<AIPerceivedThing> things,
        IReadOnlyCollection<string> tiles)
    {
        if (paused)
        {
            pausedSince ??= time;
            return [];
        }

        if (pausedSince is { } since)
        {
            unseen += time - since;
            pausedSince = null;
        }

        // Cooldown and ObservedAt use game time; movement windows and stillness cut out non-play pauses.
        var now = time - unseen;

        // A change of room or a jump no walk covers (a respawn, a teleport) starts the watch afresh.
        if (history.Count > 0 && (!SameRooms(history[^1], player, companion) || Jumped(history[^1], now, player, companion)))
        {
            Forget(endedAt: time);
        }

        var sample = new Sample(now, player, companion);
        if (history.Count == 0)
        {
            stillSince = now;
        }
        else
        {
            var step = (player.X - history[^1].Player.X, player.Y - history[^1].Player.Y);
            if (step != (0, 0))
            {
                heading = step;
                stillSince = now;
            }
        }

        if (player.Facing is { } declared)
        {
            heading = declared;
        }

        history.Add(sample);
        var longest = Max(options.CircleWindow, Max(options.PaceWindow, Max(options.ChaseWindow, options.FleeWindow)));
        history.RemoveAll(old => now - old.Time > longest);

        var shared = companion is { } c && c.Room == player.Room ? c : (AIPerceivedPosition?)null;
        var observations = new List<AISyntheticEvent>();
        var still = now - stillSince;

        var close = shared is { } near && Distance(player, near) <= options.NearDistance;
        var idle = still >= options.IdleTime;
        Check(observations, time, "player_idle", idle, idle,
            shared is null
                ? "The player has stood still for a while."
                : $"The player has stood still for a while, {(close ? "close to" : "away from")} the companion.");
        var paces = Paces(now);
        Check(observations, time, "player_paces", paces, paces, "The player is pacing back and forth.");

        // Without the companion in his room, nothing of her is noticed and nothing noticed of her holds.
        bool facing = false, backTurned = false, turned = false, flees = false, chases = false, circles = false, away = false, around = false;
        if (shared is { } her)
        {
            var distance = Distance(player, her);
            var stopped = still >= options.StopTime && distance <= options.NearDistance;
            facing = stopped && Points(heading, player, her) >= FacingCosine;
            if (facing)
            {
                facedAt = now;
            }

            backTurned = stopped && Points(heading, player, her) <= -FacingCosine;
            turned = backTurned && facedAt is { } faced && now - faced <= options.TurnWindow;
            flees = Flees(now);
            chases = Chases(now);
            circles = Circles(now);
            if (circles && !circling)
            {
                circledAt = her;
            }

            away = distance > options.NearDistance;
            around = circledAt is { } spot && Distance(player, spot) <= options.CircleRadius;
        }

        circling = circles;

        // An act is noticed within its window, but what it leaves lasts beyond it: his back still turned to her, still away
        // from her after running off, still by the spot he circled her at (walking on together ends it).
        Check(observations, time, "player_faces_companion", facing, facing, "The player stopped close to the companion, facing her.");
        Check(observations, time, "player_turns_from_companion", turned, backTurned, "The player turned their back on the companion.");
        Check(observations, time, "player_flees_companion", flees, away, "The player ran straight away from the companion.");
        Check(observations, time, "player_chases_companion", chases, chases, "The player keeps chasing the companion as she walks.");
        Check(observations, time, "player_circles_companion", circles, around, "The player walked a full circle around the companion.");
        var found = Find(observations, time, things);
        Sight(observations, time, tiles, found);

        return observations;
    }

    // A new sight: tiles near the player that were not near him at any sample of this game. The first sample of a game takes
    // what is near as seen and reports nothing, since the place a game starts in is no new sight. Later, new tiles join the
    // last sight while it holds, start a sight the thing found at the same sample reports (a notable thing and the sight of
    // it are one wake), or make one reported once the cooldown since the last reported passed; till then they stay unseen.
    // A sight holds while one of its tiles stays near.
    private void Sight(List<AISyntheticEvent> observations, TimeSpan time, IReadOnlyCollection<string> near, bool found)
    {
        if (!sightTiles.Overlaps(near))
        {
            End(sight, time);
        }

        var fresh = near.Where(tile => !seen.Contains(tile)).ToList();
        if (!gameSampled || fresh.Count == 0)
        {
            gameSampled = true;
            seen.UnionWith(near);
            return;
        }

        if (!sight.Holding)
        {
            if (!found && sightReported is { } last && time - last < options.Cooldown)
            {
                return;
            }

            sight.Holding = true;
            sight.LastReported = time;
            sightTiles.Clear();
            if (!found)
            {
                sightReported = time;
                observations.Add(new AISyntheticEvent(AISyntheticEventKind.Observation, NewSight, "The player came near something he has not seen before.")
                {
                    ObservedAt = time,
                });
            }
        }

        seen.UnionWith(fresh);
        sightTiles.UnionWith(fresh);
    }

    private const string NewSight = "player_sees_new";

    // Reports each thing near the player not found yet in this game, and whether it reported one; a find holds while its
    // thing stays near.
    private bool Find(List<AISyntheticEvent> observations, TimeSpan time, IReadOnlyList<AIPerceivedThing> near)
    {
        var found = false;
        foreach (var (key, find) in finds)
        {
            if (!near.Any(thing => thing.Key == key))
            {
                End(find, time);
            }
        }

        foreach (var thing in near)
        {
            if (finds.TryAdd(thing.Key, new Watch { Name = "player_finds", Holding = true, LastReported = time }))
            {
                observations.Add(new AISyntheticEvent(AISyntheticEventKind.Observation, "player_finds", $"The player came upon the {thing.Name}.")
                {
                    ObservedAt = time,
                    Thing = thing.Name,
                    ThingKey = thing.Key,
                });
                found = true;
            }
        }

        return found;
    }

    /// <summary>
    /// A new game begins: the things found in the game before are found anew, and the tiles seen in it are seen anew, from
    /// those near the player at its first sample on.
    /// </summary>
    public void BeginGame()
    {
        finds.Clear();
        seen.Clear();
        gameSampled = false;
        sight.Holding = false;
        sight.LastReported = null;
        sightTiles.Clear();
        sightReported = null;
    }

    // Reports an observation when it is noticed after it was last not noticed and its cooldown passed; it holds from its
    // report until the first sample at which what it says is over.
    private void Check(List<AISyntheticEvent> observations, TimeSpan time, string name, bool noticed, bool holds, string reason)
    {
        if (!watches.TryGetValue(name, out var watch))
        {
            watch = new Watch { Name = name };
            watches[name] = watch;
        }

        if (!holds)
        {
            End(watch, time);
        }

        if (!noticed)
        {
            watch.Armed = true;
            return;
        }

        if (watch.Armed && (watch.LastReported is not { } last || time - last >= options.Cooldown))
        {
            watch.Armed = false;
            End(watch, time);
            watch.Holding = holds;
            watch.LastReported = time;
            observations.Add(new AISyntheticEvent(AISyntheticEventKind.Observation, name, reason) { ObservedAt = time });
        }
    }

    /// <summary>
    /// Whether an observation this perception reported still holds: what it says has held at every sample since. A state
    /// (standing still, facing her) holds while it lasts; an act holds while what it left lasts (after running off, he is
    /// still away from her); a find while its thing stays near him; a new sight while one of its tiles does.
    /// </summary>
    public bool Holds(AISyntheticEvent observation)
    {
        ArgumentNullException.ThrowIfNull(observation);
        var watch = observation.ThingKey is { } key ? finds.GetValueOrDefault(key)
            : observation.Name == NewSight ? sight
            : watches.GetValueOrDefault(observation.Name);
        return watch is { Holding: true } && watch.LastReported == observation.ObservedAt;
    }

    private bool Flees(TimeSpan time)
    {
        var now = history[^1];
        foreach (var start in Window(time, options.FleeWindow))
        {
            if (start.Companion is not { } her || Distance(start.Player, her) > options.NearDistance)
            {
                continue;
            }

            var gained = Distance(now.Player, now.Companion!.Value) - Distance(start.Player, her);
            var walked = PathLength(start, now);
            if (gained >= options.FleeDistance && gained >= walked * 0.8)
            {
                return true;
            }
        }

        return false;
    }

    private bool Chases(TimeSpan time)
    {
        var window = Window(time, options.ChaseWindow).ToList();
        if (window.Count < 2)
        {
            return false;
        }

        double playerTravel = 0;
        double companionTravel = 0;
        var moves = 0;
        var toward = 0;
        for (var i = 1; i < window.Count; i++)
        {
            var from = window[i - 1];
            var to = window[i];
            var her = from.Companion!.Value;
            if (Distance(to.Player, to.Companion!.Value) > options.ChaseDistance)
            {
                return false;
            }

            var step = (to.Player.X - from.Player.X, to.Player.Y - from.Player.Y);
            playerTravel += Length(step);
            companionTravel += Distance(her, to.Companion.Value);
            if (step != (0, 0))
            {
                moves++;
                toward += Points(step, from.Player, her) >= FacingCosine ? 1 : 0;
            }
        }

        return playerTravel >= options.ChaseTravel
            && companionTravel >= options.ChaseTravel
            && toward * 4 >= moves * 3;
    }

    private bool Circles(TimeSpan time)
    {
        var window = Window(time, options.CircleWindow).ToList();
        if (window.Count < 2)
        {
            return false;
        }

        if (!InCircleBand(window[^1]))
        {
            return false;
        }

        double turned = 0;
        double absTurned = 0;
        double playerTravel = 0;
        double companionTravel = 0;
        var idle = TimeSpan.Zero;

        for (var i = window.Count - 2; i >= 0; i--)
        {
            var from = window[i];
            var to = window[i + 1];
            if (!InCircleBand(from))
            {
                break;
            }

            companionTravel += Distance(from.Companion!.Value, to.Companion!.Value);
            if (companionTravel > options.CircleCompanionTravel)
            {
                break;
            }

            var step = Distance(from.Player, to.Player);
            playerTravel += step;
            if (step == 0)
            {
                idle += to.Time - from.Time;
                if (idle > options.StopTime)
                {
                    break;
                }
            }
            else
            {
                idle = TimeSpan.Zero;
            }

            var delta = Math.IEEERemainder(Bearing(to) - Bearing(from), 2 * Math.PI);
            if (Math.Abs(delta) >= Math.PI / 2)
            {
                break;
            }

            turned += delta;
            absTurned += Math.Abs(delta);

            if (Math.Abs(turned) >= 2 * Math.PI
                && Math.Abs(turned) >= absTurned * 0.75
                && companionTravel * 4 <= playerTravel)
            {
                return true;
            }
        }

        return false;
    }

    private bool InCircleBand(Sample sample)
    {
        var distance = Distance(sample.Player, sample.Companion!.Value);
        return distance <= options.CircleRadius && distance >= options.CircleMinDistance;
    }

    private bool Paces(TimeSpan time)
    {
        var window = Window(time, options.PaceWindow).ToList();
        int xTravel = 0, yTravel = 0, xTurns = 0, yTurns = 0, xSign = 0, ySign = 0;
        for (var i = 1; i < window.Count; i++)
        {
            var dx = window[i].Player.X - window[i - 1].Player.X;
            var dy = window[i].Player.Y - window[i - 1].Player.Y;
            xTravel += Math.Abs(dx);
            yTravel += Math.Abs(dy);
            Turn(Math.Sign(dx), ref xSign, ref xTurns);
            Turn(Math.Sign(dy), ref ySign, ref yTurns);
        }

        var main = Math.Max(xTravel, yTravel);
        var across = Math.Min(xTravel, yTravel);
        var turns = xTravel >= yTravel ? xTurns : yTurns;
        return turns >= options.PaceReversals && main >= options.PaceTravel && across * 4 <= main;
    }

    private static void Turn(int sign, ref int last, ref int turns)
    {
        if (sign == 0)
        {
            return;
        }

        if (last != 0 && sign != last)
        {
            turns++;
        }

        last = sign;
    }

    private IEnumerable<Sample> Window(TimeSpan time, TimeSpan span) =>
        history.Where(sample => time - sample.Time <= span);

    private double PathLength(Sample from, Sample to)
    {
        double length = 0;
        Sample? previous = null;
        foreach (var sample in history)
        {
            if (sample.Time < from.Time || sample.Time > to.Time)
            {
                continue;
            }

            if (previous is { } p)
            {
                length += Distance(p.Player, sample.Player);
            }

            previous = sample;
        }

        return length;
    }

    /// <summary>
    /// How long observations of <paramref name="name"/> usually hold: the median of the last five that stopped holding
    /// while the game was played; null before one did.
    /// </summary>
    public TimeSpan? UsualHold(string name)
    {
        if (!holds.TryGetValue(name, out var recent))
        {
            return null;
        }

        var sorted = recent.Order().ToList();
        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    /// <summary>Forgets what was seen, as after a reload of the game's state.</summary>
    public void Forget() => Forget(endedAt: null);

    // Forgets what was seen; with endedAt, a sample of the game in play saw what held end then (a change of room, a jump),
    // while a reload ends nothing the player did.
    private void Forget(TimeSpan? endedAt)
    {
        history.Clear();
        heading = (0, 0);
        facedAt = null;
        circledAt = null;
        circling = false;

        // What was seen is over with it: no observation made before holds any more, though what was found stays found.
        foreach (var watch in watches.Values.Concat(finds.Values).Append(sight))
        {
            if (endedAt is { } at)
            {
                End(watch, at);
            }

            watch.Holding = false;
        }
    }

    // What a watch reported stops holding at a sample made at time: how long it held is kept with those of its name.
    private void End(Watch watch, TimeSpan time)
    {
        if (!watch.Holding || watch.LastReported is not { } reported)
        {
            return;
        }

        watch.Holding = false;
        if (!holds.TryGetValue(watch.Name, out var recent))
        {
            recent = new Queue<TimeSpan>();
            holds[watch.Name] = recent;
        }

        recent.Enqueue(time - reported);
        if (recent.Count > RecentHolds)
        {
            recent.Dequeue();
        }
    }

    private bool Jumped(Sample last, TimeSpan time, AIPerceivedPosition player, AIPerceivedPosition? companion)
    {
        var reach = options.MaxSpeed * (time - last.Time).TotalSeconds;
        return Distance(last.Player, player) > reach
            || (last.Companion is { } before && companion is { } after && Distance(before, after) > reach);
    }

    private static bool SameRooms(Sample last, AIPerceivedPosition player, AIPerceivedPosition? companion) =>
        last.Player.Room == player.Room && last.Companion?.Room == companion?.Room;

    private static double Bearing(Sample sample) =>
        Math.Atan2(sample.Player.Y - sample.Companion!.Value.Y, sample.Player.X - sample.Companion.Value.X);

    // The cosine of the angle between a direction and the way from the player to the companion.
    private static double Points((int X, int Y) direction, AIPerceivedPosition player, AIPerceivedPosition her)
    {
        var toHer = (her.X - player.X, her.Y - player.Y);
        var lengths = Length(direction) * Length(toHer);
        return lengths == 0 ? 0 : ((direction.X * toHer.Item1) + (direction.Y * toHer.Item2)) / lengths;
    }

    private static double Distance(AIPerceivedPosition a, AIPerceivedPosition b) => Length((a.X - b.X, a.Y - b.Y));

    private static double Length((int X, int Y) v) => Math.Sqrt(((double)v.X * v.X) + ((double)v.Y * v.Y));

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private sealed record Sample(TimeSpan Time, AIPerceivedPosition Player, AIPerceivedPosition? Companion);

    private sealed class Watch
    {
        public required string Name { get; init; }

        public bool Armed { get; set; } = true;

        public bool Holding { get; set; }

        public TimeSpan? LastReported { get; set; }
    }
}
