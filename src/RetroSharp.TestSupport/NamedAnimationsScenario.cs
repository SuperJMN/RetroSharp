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

/// <summary>
/// Points of the art read by the frame a draw shows (#349), alike on every target. Hero's art is one pixel, which its point
/// hand marks, so what is drawn at the point shows where the hero does. Its frames are numbers of the file each console
/// reads, whose animations have other drawings in another number of frames.
/// </summary>
internal static class SpritePointsScenario
{
    public const string Source =
        """
        import RetroSharp.Portable2D;
        SpriteAsset Hero = Sprite.Asset("hero.aseprite");
        SpriteAsset Cat = Sprite.Asset("cat.aseprite");
        SpriteAsset Dot = Sprite.Asset("dot.aseprite");
        AnimationClip Walk = Animation.Clip(Hero, "walk");
        AnimationClip Rest = Animation.Clip(Hero, "rest");
        void Mark(SpriteAsset who, string name, u8 frame, i16 x, i16 y, bool flipX, bool flipY) {
            SpritePoint point = Sprite.Point(who, name, frame, flipX, flipY);
            Sprite.Draw(Dot, x + point.x, y + point.y, 0, flipX);
        }
        // Each argument of a point comes from another place: its own caller, one further out, a default or a value the helper writes.
        void MarkTail(SpriteAsset who, i16 x, u8 frame = 1, string name = "tail") { Mark(who, name, frame, x, 128, false, false); }
        void MarkLast(SpriteAsset who, u8 frame, i16 x) {
            if (frame > 1) { frame = 1; }
            SpritePoint point = Sprite.Point(who, "tail", frame);
            Sprite.Draw(Dot, x + point.x, 128 + point.y, 0);
        }
        void MarkOther(SpriteAsset who, i16 x) {
            who = Cat;
            SpritePoint point = Sprite.Point(who, "hat", 0);
            Sprite.Draw(Dot, x + point.x, 128 + point.y, 0);
        }
        void Outer(SpriteAsset who, u8 frame, i16 x) { MarkLast(who, frame, x); }
        void Main() {
            Video.Init();
            u8 ticks[3];
            ticks[0] = 0; ticks[1] = 7; ticks[2] = 13;
            while (true) {
                for (u8 pass in 0..15) {
                    u8 side = pass % 3;
                    u8 row = pass / 3;
                    i16 x = 16 + side * 24;
                    i16 y = 16 + row * 24;
                    u8 frame = 0;
                    if (row < 3) { frame = Animation.Frame(Walk, ticks[row]); } else { frame = Animation.Frame(Rest, ticks[row - 3]); }
                    Mark(Hero, "hand", frame, x, y, side > 0, side > 1);
                    Sprite.DrawTransformed(Hero, x + 72, y, frame, side > 0, side > 1);
                }
                for (u8 which in 0..3) {
                    SpriteAsset who = which == 0 ? Hero : which == 1 ? Cat : Dot;
                    SpritePoint hat = Sprite.Point(who, "hat", 0);
                    Sprite.Draw(Dot, 16 + which * 24 + hat.x, 128 + hat.y, 0);
                }
                MarkTail(Cat, 88);
                Outer(Cat, ticks[2], 104);
                MarkOther(Hero, 120);
                Video.WaitVBlank();
            }
        }
        """;

    // The hand in each frame, from the corner of a box of 8x8: past it on both sides too.
    private static readonly (int X, int Y)[] Shared = [(1, 2), (9, 10), (-3, -1), (4, 4), (6, 0)];
    private static readonly (int X, int Y)[] Own = [(0, 1), (3, 3), (5, 2), (3, 3), (-1, 9), (3, 3), (7, 6)];

    /// <summary>Writes the art, with a file of its own for <paramref name="console"/> when there is one.</summary>
    public static void WriteArt(string directory, string? console)
    {
        Hero(100, 100, Shared).Tag("walk", 0, 2).Tag("rest", 3, 4).Write(directory, "hero.aseprite");
        if (console is not null) Hero(50, 200, Own).Tag("walk", 0, 5).Tag("rest", 6, 6).Write(directory, $"hero.{console}.aseprite");

        // The points of the cat are of its canvas, which is its box.
        new TestAseprite(8, 8).Layer("body").Layer("points", type: 1).Layer("tail", level: 1).Layer("hat", level: 1)
            .Frame(100, TestAseprite.Cel.Of(2, 0, 0, "4"), TestAseprite.Cel.Of(3, 6, 5, "4"))
            .Frame(100, TestAseprite.Cel.Of(2, 3, 7, "4"), TestAseprite.Cel.Of(3, 6, 5, "4"))
            .Write(directory, "cat.aseprite");
        new TestAseprite(8, 8).Layer("dot").Slice("box", (0, 3, 2, 1, 1)).Frame(100, TestAseprite.Cel.Of(0, 3, 2, "4")).Write(directory, "dot.aseprite");

        static TestAseprite Hero(int walk, int rest, (int X, int Y)[] hands)
        {
            var steps = hands.Length - (200 / rest);
            return hands.Index().Aggregate(
                new TestAseprite(16, 16).Layer("body").Layer("points", type: 1).Layer("hand", level: 1).Layer("hat", level: 1).Slice("box", (0, 4, 4, 8, 8)),
                (art, hand) => art.Frame(
                    hand.Index < steps ? walk : rest,
                    TestAseprite.Cel.Of(0, 4 + hand.Item.X, 4 + hand.Item.Y, "4"),
                    TestAseprite.Cel.Of(2, 4 + hand.Item.X, 4 + hand.Item.Y, "2"),
                    TestAseprite.Cel.Of(3, 6, 5, "2")));
        }
    }

    /// <summary><paramref name="lit"/> says whether a pixel of the screen is a sprite's.</summary>
    public static void AssertShown(bool own, Func<int, int, bool> lit)
    {
        IEnumerable<(int X, int Y)> Lit(int left, int width, int top, int height) =>
            [.. from x in Enumerable.Range(left, width) from y in Enumerable.Range(top, height) where lit(x, y) select (x, y)];

        // The frames at ticks 0, 7 and 13 of the walk and 0 and 7 of the rest: as they are, flipped on X and on both axes.
        (int X, int Y)[] hands = own ? [Own[0], Own[2], Own[4], Own[6], Own[6]] : Shared;
        var marked = hands.Index().SelectMany(hand => new[] { (16 + hand.Item.X, hand.Item.Y), (40 + 7 - hand.Item.X, hand.Item.Y), (64 + 7 - hand.Item.X, 7 - hand.Item.Y) }
            .Select(at => (X: at.Item1, Y: 16 + (hand.Index * 24) + at.Item2))).Order();
        Assert.Equal(marked, Lit(8, 72, 8, 117));
        Assert.Equal(marked.Select(at => (at.X + 72, at.Y)), Lit(80, 80, 8, 117));

        // The hats of Hero and Cat, chosen while the game runs, the corner of Dot, which has none, and what each helper marks of Cat.
        Assert.Equal([(18, 129), (46, 133), (64, 128), (91, 135), (107, 135), (126, 133)], Lit(8, 152, 126, 18));
    }
}
