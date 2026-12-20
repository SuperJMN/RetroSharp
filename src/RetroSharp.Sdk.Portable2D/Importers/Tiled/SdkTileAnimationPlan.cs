using RetroSharp.Core;

namespace RetroSharp.Sdk.Portable2D.Tiled;

/// <summary>
/// The timers of the animated background tiles (#1652), the same on every target. The state starts, and restarts when
/// a world is activated, with the animations running, each on its first frame with that frame's duration left and
/// nothing to upload. Each frame wait, while the animations run, takes one tick from every animation's timer; an
/// animation whose timer runs out moves to its next frame, back to the first after the last, takes that frame's
/// duration and waits for its upload. While they do not run, their timers and their uploads wait, and what waits
/// stays waiting. An upload shows the frame the animation is on (ADR 0017 D2). Targets whose vertical blank fits the
/// uploads of every animation make them together. The others have a room of some tiles
/// (<see cref="TilesPerVBlank"/>) and upload by turns, from the root after the one begun last: whole roots that fit the
/// room, each begin charged <see cref="BeginCharge"/> more (<see cref="SplitsRoots"/> false), or tile by tile, a cursor
/// continuing the root it began in the next vertical blank. Every animation shows; one whose frame lasts too few ticks
/// for its turn can skip frames, which <see cref="Warning"/> tells the program. Targets place the state, mark what
/// waits and make the uploads; they decide none of the rest.
/// </summary>
public sealed class SdkTileAnimationPlan
{
    /// <summary>The animations a program may have.</summary>
    public const int MaximumAnimations = TiledBackgroundAnimationPlan.MaximumAnimationCount;

    /// <summary>The frames an animation may have: its frame index is one byte.</summary>
    public const int MaximumFrames = byte.MaxValue + 1;

    /// <summary>The call a warning names when the animated tiles belong to the loaded world rather than to a named one.</summary>
    public const string LoadedWorld = "Scene.Load";

    /// <summary>
    /// The tiles of the room that beginning a root costs besides the root's own, because each begin spends the time of
    /// the upload's setup: a vertical blank begins roots while the room has their tiles and this charge for each, and
    /// the room is one charge larger, so the first root of a vertical blank costs only its tiles.
    /// </summary>
    public const int BeginCharge = 1;

    private readonly string targetId;

    private SdkTileAnimationPlan(
        string targetId,
        IReadOnlyList<IReadOnlyList<ushort>> durations,
        bool uploadsTogether,
        IReadOnlyList<int> tileCounts,
        int tilesPerVBlank,
        bool splitsRoots)
    {
        this.targetId = targetId;
        Durations = durations;
        UploadsTogether = uploadsTogether;
        TileCounts = tileCounts;
        TilesPerVBlank = tilesPerVBlank;
        SplitsRoots = splitsRoots;
    }

    /// <summary>Each animation's frame durations, in ticks of the frame wait, in animation order.</summary>
    public IReadOnlyList<IReadOnlyList<ushort>> Durations { get; }

    /// <summary>Whether every waiting animation uploads in the same vertical blank; otherwise they upload by turns.</summary>
    public bool UploadsTogether { get; }

    /// <summary>The tiles of each root, in animation order; empty when the target bounds no upload.</summary>
    public IReadOnlyList<int> TileCounts { get; }

    /// <summary>The tiles a vertical blank uploads (at most, or at least when <see cref="SplitsRoots"/>); 0 when the target bounds none.</summary>
    public int TilesPerVBlank { get; }

    /// <summary>Whether a root may be written over several vertical blanks, tile by tile; otherwise each is written whole in the blank that begins it.</summary>
    public bool SplitsRoots { get; }

    /// <summary>The animations.</summary>
    public int Count => Durations.Count;

    /// <summary>
    /// The plan of the animations whose frames last <paramref name="durations"/> on target <paramref name="targetId"/>,
    /// whose uploads are not bounded: they upload together.
    /// </summary>
    public static SdkTileAnimationPlan Create(string targetId, IEnumerable<IEnumerable<ushort>> durations) =>
        new(targetId, Frames(durations), uploadsTogether: true, [], tilesPerVBlank: 0, splitsRoots: false);

    /// <summary>
    /// The plan of the animations whose frames last <paramref name="durations"/> and whose roots have
    /// <paramref name="tileCounts"/> tiles, on target <paramref name="targetId"/>, whose vertical blank uploads
    /// <paramref name="tilesPerVBlank"/> tiles. A root is written whole in one vertical blank, so none has more tiles
    /// than that room, and roots whose tiles fit the room together upload together; with <paramref name="splitsRoots"/>,
    /// a root may have more and the plan never uploads together.
    /// </summary>
    public static SdkTileAnimationPlan Create(
        string targetId,
        IEnumerable<IEnumerable<ushort>> durations,
        IEnumerable<int> tileCounts,
        int tilesPerVBlank,
        bool splitsRoots = false)
    {
        var frames = Frames(durations);
        IReadOnlyList<int> tiles = [.. tileCounts];
        if (tilesPerVBlank < 1 || tiles.Count != frames.Count || tiles.Any(count => count < 1 || (!splitsRoots && count > tilesPerVBlank)))
        {
            throw new InternalCompilerError(
                "Tile animations need a positive room per vertical blank and roots of 1 tile up to that room.");
        }

        return new SdkTileAnimationPlan(targetId, frames, !splitsRoots && tiles.Sum() <= tilesPerVBlank, tiles, tilesPerVBlank, splitsRoots);
    }

    private static IReadOnlyList<IReadOnlyList<ushort>> Frames(IEnumerable<IEnumerable<ushort>> durations)
    {
        ArgumentNullException.ThrowIfNull(durations);
        IReadOnlyList<IReadOnlyList<ushort>> frames = [.. durations.Select(animation => (IReadOnlyList<ushort>)[.. animation])];
        if (frames.Count > MaximumAnimations
            || frames.Any(animation => animation.Count is 0 or > MaximumFrames || animation.Contains((ushort)0)))
        {
            throw new InternalCompilerError(
                $"Tile animations need at most {MaximumAnimations} animations of 1 to {MaximumFrames} frames that last at least a tick.");
        }

        return frames;
    }

    /// <summary>
    /// The frames the animations show together, each combination once in the order their timers first reach it from
    /// the start state, which they come back to after the least common multiple of the animations' laps: the frame index
    /// of each animation, in animation order. Every frame wait ticks all the timers or none, so these are all the
    /// combinations the animations ever show. <see langword="null"/> when the timers switch frames more than
    /// <paramref name="maximumSwitches"/> times before they come back, so any combination may show.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<int>>? ShownFrames(int maximumSwitches)
    {
        var frames = new int[Count];
        var remaining = Durations.Select(animation => (int)animation[0]).ToArray();
        HashSet<string> seen = [string.Join(',', frames)];
        List<IReadOnlyList<int>> shown = [[.. frames]];
        for (var switches = 0; switches < maximumSwitches; switches++)
        {
            var ticks = remaining.Min();
            for (var animation = 0; animation < Count; animation++)
            {
                remaining[animation] -= ticks;
                if (remaining[animation] == 0)
                {
                    frames[animation] = (frames[animation] + 1) % Durations[animation].Count;
                    remaining[animation] = Durations[animation][frames[animation]];
                }
            }

            if (Enumerable.Range(0, Count).All(animation => frames[animation] == 0 && remaining[animation] == Durations[animation][0]))
            {
                return shown;
            }

            if (seen.Add(string.Join(',', frames)))
            {
                shown.Add([.. frames]);
            }
        }

        return null;
    }

    /// <summary>
    /// The vertical blanks the worst lap takes with a room per vertical blank when every root waits: each blank writes
    /// whole roots in turn, the next ones while their tiles fit what is left of the room, and the next blank starts at
    /// the first root that did not fit. It is the most over every root the lap may start at. With split roots, each
    /// root takes its tiles at the room guaranteed, a vertical blank at least.
    /// </summary>
    public int Lap()
    {
        if (SplitsRoots)
        {
            return TileCounts.Sum(count => (count + TilesPerVBlank - 1) / TilesPerVBlank);
        }

        var lap = 0;
        for (var start = 0; start < Count; start++)
        {
            var blanks = 0;
            var root = start;
            for (var written = 0; written < Count; blanks++)
            {
                for (var room = TilesPerVBlank + BeginCharge; written < Count && TileCounts[root] + BeginCharge <= room; written++)
                {
                    room -= TileCounts[root] + BeginCharge;
                    root = (root + 1) % Count;
                }
            }

            lap = Math.Max(lap, blanks);
        }

        return lap;
    }

    /// <summary>
    /// The warning of a program whose animated tiles, those of <paramref name="world"/> as the source names it, take a
    /// lap (<see cref="Lap"/>) of more vertical blanks than their shortest frame lasts ticks, so that frame can end
    /// before its root is written and never show; otherwise <see langword="null"/>. A null world is the loaded one.
    /// </summary>
    public string? Warning(string? world)
    {
        if (UploadsTogether)
        {
            return null;
        }

        var lap = Lap();
        var fewest = Durations.SelectMany(animation => animation).Min();
        return lap <= fewest
            ? null
            : $"Target '{targetId}' uploads the {Count} animated tiles of '{world ?? LoadedWorld}' at {TilesPerVBlank} tiles per frame, so one lap over them takes {lap} frames while the shortest frame lasts {fewest}, and a frame can end before its tile is written and never show. Make the shortest frames last at least {lap} ticks, or animate fewer or smaller tiles.";
    }
}
