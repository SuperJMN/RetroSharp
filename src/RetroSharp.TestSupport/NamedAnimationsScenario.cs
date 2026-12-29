namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// The sample of animations by name (#366), played alike on every target: a walk of 24 ticks and a rest of 66, whichever
/// drawings each console's file has for them.
/// </summary>
internal static class NamedAnimationsScenario
{
    public const string Folder = "samples/named-animations";

    /// <summary>
    /// Walks right and stands still. <paramref name="frame"/> plays one displayed frame, with right held or not, and gives
    /// the sprite's pixels, which it already shows; <paramref name="walk"/> and <paramref name="rest"/> are the ticks each
    /// drawing shows and how many different ones there are.
    /// </summary>
    public static void AssertPlays(Func<bool, IReadOnlyDictionary<(int X, int Y), int>> frame, (int[] Ticks, int Drawings) walk, (int[] Ticks, int Drawings) rest)
    {
        AssertLoop(walk.Ticks, walk.Drawings, right: true);
        AssertLoop(rest.Ticks, rest.Drawings, right: false);

        void AssertLoop(int[] ticks, int drawings, bool right)
        {
            // The animation starts over when the button changes; a few frames pass before its first drawing shows.
            for (var settle = 0; settle < 5; settle++) frame(right);
            var length = ticks.Sum();
            var pictures = Enumerable.Range(0, length * 2).Select(_ => Standing(frame(right))).ToArray();
            Assert.Equal(pictures[..length], pictures[length..]);
            Assert.Equal(drawings, pictures.Distinct().Count());

            // From the first change on, each drawing shows for its ticks, in the order of the file.
            var start = Enumerable.Range(1, length).First(at => pictures[at] != pictures[at - 1]);
            var shown = new List<int>();
            for (var at = start; at < start + length; at++)
            {
                if (at == start || pictures[at] != pictures[at - 1]) shown.Add(0);
                shown[^1]++;
            }

            Assert.Contains(string.Join(' ', shown), Enumerable.Range(0, ticks.Length).Select(turn => string.Join(' ', ticks[turn..].Concat(ticks[..turn]))));
        }
    }

    // The picture wherever it stands.
    private static string Standing(IReadOnlyDictionary<(int X, int Y), int> pixels)
    {
        Assert.NotEmpty(pixels);
        var left = pixels.Keys.Min(at => at.X);
        return string.Join(' ', pixels.OrderBy(pixel => pixel.Key).Select(pixel => $"{pixel.Key.X - left},{pixel.Key.Y}:{pixel.Value}"));
    }
}

/// <summary>
/// Drawings of a tag picked by a number (#367), alike on every target. Drawing n of the file is n + 1 lines tall.
/// </summary>
internal static class AnimationPosesScenario
{
    public const string Source =
        """
        import RetroSharp.Portable2D;
        SpriteAsset Meter = Sprite.Asset("meter.aseprite");
        AnimationClip Level = Animation.Clip(Meter, "level");
        AnimationClip Back = Animation.Clip(Meter, "back");
        void Main() {
            Video.Init();
            u8 picks[4];
            picks[0] = 0; picks[1] = 2; picks[2] = 3; picks[3] = 4;
            u8 last = 2;
            i8 below = 0;
            while (true) {
                Sprite.Draw(Meter, 40, 8, Animation.Pose(Level, 0));
                Sprite.Draw(Meter, 40, 24, Animation.Pose(Level, 1 + 1));
                Sprite.Draw(Meter, 40, 40, Animation.Pose(Back, 0));
                for (u8 i in 0..4) { Sprite.Draw(Meter, 40, 56 + (i << 4), Animation.Pose(Level, picks[i])); }
                Sprite.Draw(Meter, 96, 8, Animation.Pose(Back, last));
                Sprite.Draw(Meter, 96, 24, Animation.Pose(Back, last + 1));
                Sprite.Draw(Meter, 96, 40, Animation.Pose(Level, below - 1));
                Sprite.Draw(Meter, 96, 56, Animation.Frame(Level, last));
                Sprite.Draw(Meter, 96, 72, Animation.Pose(Level, (last & 0) + 9));
                Video.WaitVBlank();
            }
        }
        """;

    // Where each draw stands and the lines it shows: Level holds the drawings of 2 to 4 lines, and Back, which plays there
    // and back from the last, those of 5 to 3. Tick 2 is still the first
    // drawing, and a run-time number past the last shows nothing also when the compiler works it out.
    private static readonly (int X, int Y, int Lines)[] Draws =
        [(40, 8, 2), (40, 24, 4), (40, 40, 5), (40, 56, 2), (40, 72, 4), (40, 88, 0), (40, 104, 0), (96, 8, 3), (96, 24, 0), (96, 40, 0), (96, 56, 2), (96, 72, 0)];

    public static void WriteArt(string directory) => Enumerable.Range(1, 5)
        .Aggregate(new TestAseprite(8, 8).Layer("only"), (art, lines) => art.Frame(100, TestAseprite.Cel.Of(0, 0, 0, [.. Enumerable.Repeat("44444444", lines)])))
        .Tag("level", 1, 3).Tag("back", 2, 4, direction: 3)
        .Write(directory, "meter.aseprite");

    /// <summary>Reads the lines each draw shows; <paramref name="lit"/> says whether a pixel of the screen is a sprite's.</summary>
    public static void AssertShown(Func<int, int, bool> lit) =>
        Assert.Equal(Draws, Draws.Select(draw => (draw.X, draw.Y, Enumerable.Range(0, 8).Count(line => lit(draw.X, draw.Y + line)))));
}
