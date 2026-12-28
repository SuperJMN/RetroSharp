namespace RetroSharp.TestSupport;

using System.Globalization;
using Xunit;

/// <summary>
/// What a line of the picture shows when more sprites cover it than the hardware draws: Game Boy,
/// NES, Master System and Game Gear take the first sprites in table order whose rows cover the
/// line, up to their limit, and drop the rest, wherever those lie in X. On the Game Boy, X only
/// decides which of the chosen sprites is in front where they overlap. The table is read as cells:
/// a hardware sprite drawn 16 lines tall gives two cells of one slot, so the limit counts slots.
/// </summary>
internal static class SpriteLines
{
    public static bool Covers(ShownCell cell, int line) => line >= cell.Y && line < cell.Y + 8;

    public static IReadOnlyList<ShownCell> Shown(IReadOnlyList<ShownCell> table, int line, int limit) =>
        table.Where(cell => Covers(cell, line)).GroupBy(cell => cell.Slot).Take(limit).SelectMany(slot => slot).ToList();
}

/// <summary>
/// A player drawn alone and a full ActorSlots pool of one-piece actors, all on the same lines, so
/// that the line holds more sprites than the target draws (#1373). ActorSlots.Draw starts its
/// passes one slot later on each call, so over one turn of N frames every actor is among those the
/// line shows in some frame, while the player, whose sprite comes first in the table, shows in
/// every frame. Each target's tables published over consecutive frames are passed here.
/// </summary>
internal static class SpriteLineRotationScenario
{
    public const int Top = 64;
    public const int PlayerX = 8;
    public const int FirstActorX = 24;
    public const int ActorSpacing = 8;

    /// <summary>Pool sizes: a power of two, whose turn wraps by a mask, and another, whose turn wraps by a compare.</summary>
    public static TheoryData<int> Pools => new(12, 16);

    /// <summary>An 8x8 marker, the art of the player and of every actor.</summary>
    private const string MarkerPng = "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAYAAADED76LAAAAOklEQVR42qWPMQ4AIAjEiuHL8Ah4NA5OEqODXdvkclJVxQUFcPejjIgVAGTmJs0MgMGD/0D7ZkdeNyeABA9sLA/waAAAAABJRU5ErkJggg==";

    public static string Source(int actors) => $$"""
        import RetroSharp.Portable2D;

        SpriteAsset Marker = Sprite.Asset("marker.png");

        struct Blip : IActor
        {
            bool on;
            i16 x;
            i16 y;
            pure bool IsActive() => on;
            pure i16 X() => x;
            pure i16 Y() => y;
            void Draw(i16 screenX, i16 screenY) { Sprite.Draw(Marker, screenX, screenY, 0); }
        }

        struct Crowd : IGame
        {
            ActorSlots<Blip, {{actors.ToString(CultureInfo.InvariantCulture)}}> blips;

            void Start()
            {
                for (u8 slot in 0..countof(blips.slots))
                {
                    blips.slots[slot].on = true;
                    blips.slots[slot].x = {{FirstActorX}} + slot * {{ActorSpacing}};
                    blips.slots[slot].y = {{Top}};
                }
            }

            void Update() { }

            void Draw()
            {
                Sprite.Draw(Marker, {{PlayerX}}, {{Top}}, 0);
                blips.Draw(0, 0);
            }
        }

        void Main()
        {
            Crowd game;
            Game.Run(ref game);
        }
        """;

    /// <summary>A directory of its own holding the marker, to compile <see cref="Source"/> from.</summary>
    public static string AssetDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "retrosharp-sprite-line-rotation", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "marker.png"), Convert.FromBase64String(MarkerPng));
        return directory;
    }

    /// <summary>
    /// Checks the sprite tables of consecutive frames, one turn of the pool or more: every frame
    /// overloads the line and shows the player on it, and every actor shows on it in some frame.
    /// </summary>
    public static void AssertEveryActorShows(string target, int actors, int limit, IReadOnlyList<IReadOnlyList<ShownCell>> frames)
    {
        Assert.True(frames.Count >= actors, $"{target}: {frames.Count} frames do not make one turn of {actors} slots.");
        var line = Top + 1;
        var seen = new HashSet<int>();
        for (var frame = 0; frame < frames.Count; frame++)
        {
            var covering = frames[frame].Where(cell => SpriteLines.Covers(cell, line)).ToList();
            var slots = covering.Select(cell => cell.Slot).Distinct().Count();
            Assert.True(
                slots == actors + 1 && slots > limit,
                $"{target}, frame {frame}: {slots} sprites cover line {line}, not the player and {actors} actors past the limit of {limit}, so the scene no longer overloads the line.");
            var drawn = covering.Where(sprite => sprite.X != PlayerX).Select(sprite => ActorAt(sprite.X)).Order().ToList();
            Assert.True(
                drawn.SequenceEqual(Enumerable.Range(0, actors)),
                $"{target}, frame {frame}: the table holds actors {string.Join(", ", drawn)}, not each of the {actors} once.");

            var shown = SpriteLines.Shown(frames[frame], line, limit);
            Assert.True(
                shown.Any(sprite => sprite.X == PlayerX),
                $"{target}, frame {frame}: the player is not among the {limit} sprites line {line} shows ({Describe(shown)}).");
            foreach (var sprite in shown.Where(sprite => sprite.X != PlayerX))
            {
                seen.Add(ActorAt(sprite.X));
            }
        }

        var missing = Enumerable.Range(0, actors).Where(actor => !seen.Contains(actor)).ToList();
        Assert.True(
            missing.Count == 0,
            $"{target}: over {frames.Count} frames, line {line} never showed actors {string.Join(", ", missing)}; each frame dropped the same ones.");
    }

    private static int ActorAt(int x)
    {
        var offset = x - FirstActorX;
        Assert.True(offset >= 0 && offset % ActorSpacing == 0, $"A sprite at x {x} is neither the player nor an actor.");
        return offset / ActorSpacing;
    }

    private static string Describe(IEnumerable<ShownCell> sprites) =>
        string.Join(", ", sprites.Select(sprite => sprite.X.ToString(CultureInfo.InvariantCulture)));
}
