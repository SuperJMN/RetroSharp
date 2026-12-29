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
