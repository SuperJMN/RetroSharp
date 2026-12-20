namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// The step counter the tools and tests read to follow a game step by step (ADR 0016 D2.7, #1803): a program
/// that waits for frames and streams its world through the packed camera keeps one, and each frame boundary
/// advances it by one after it has published the sprites and before the next step's code runs, whether or
/// not the program polls its input. <see cref="Source"/> polls none; each target traces its run and passes the
/// moments here.
/// </summary>
internal static class StepCounterScenario
{
    /// <summary>The sample whose world and sprite the program uses, from the repository's root.</summary>
    public const string BaseDirectory = CameraSpriteScenario.BaseDirectory;

    /// <summary>The frames to run: the warm-up, then at least <see cref="CheckedSteps"/> steps.</summary>
    public const int Frames = 90;

    // The publications before the check, while the program starts its world and camera.
    private const int WarmUpPublications = 10;

    private const int CheckedSteps = 40;

    /// <summary>
    /// A loop of its own that waits for a frame, applies a camera that stays put, draws one sprite and counts
    /// its passes in <c>steps</c>, and never polls its input.
    /// </summary>
    public const string Source = """
                                 import RetroSharp.Portable2D;

                                 SpriteAsset Hero = Sprite.Asset("../shared/managed-world/hero.png", 16, 16);
                                 BackgroundPalette Background = Palette.Background(0, 0, 1, 2, 3);
                                 SpritePalette Sprites = Palette.Sprite(0, 0, 0, 1, 3);
                                 SceneAsset Room = Scene.Load("../shared/managed-world/room.tmx");

                                 void Main()
                                 {
                                     Video.Init();
                                     Camera.Init(64, 0, 18);
                                     u8 steps = 0;
                                     while (true)
                                     {
                                         Video.WaitVBlank();
                                         Camera.Apply();
                                         Sprite.DrawWorld(Hero, 40, 64, 0);
                                         steps += 1;
                                     }
                                 }
                                 """;

    /// <summary>
    /// Asserts that, once the program has started, each frame boundary publishes the sprites and then advances the
    /// counter by one, and the step's code writes <c>steps</c> after it: the run reads publication, count, step,
    /// over and over. Writes that leave a byte as it was, such as a read-modify-write's first write, are no moments.
    /// </summary>
    /// <param name="target">The target's name, for messages.</param>
    /// <param name="publications">The cycle of each sprite publication.</param>
    /// <param name="counterWrites">Each write to the step counter, with its cycle.</param>
    /// <param name="stepWrites">Each write to <c>steps</c>, with its cycle.</param>
    public static void AssertCountsEachStepLastInItsBoundary(
        string target,
        IEnumerable<long> publications,
        IEnumerable<(long Cycle, byte Value)> counterWrites,
        IEnumerable<(long Cycle, byte Value)> stepWrites)
    {
        var published = publications.Order().ToArray();
        Assert.True(
            published.Length > WarmUpPublications + CheckedSteps,
            $"{target}: the run published the sprites {published.Length} times, too few to check {CheckedSteps} steps.");
        var counts = Changes(counterWrites).ToArray();
        Assert.True(
            counts.Length > 0,
            $"{target}: the step counter never advanced, though the program waits for frames and streams its scene through the packed camera.");
        var moments = published.Select(cycle => (Cycle: cycle, Moment: 'P'))
            .Concat(counts.Select(write => (write.Cycle, Moment: 'C')))
            .Concat(Changes(stepWrites).Select(write => (write.Cycle, Moment: 'S')))
            .Where(moment => moment.Cycle > published[WarmUpPublications])
            .OrderBy(moment => moment.Cycle)
            .Select(moment => moment.Moment);
        var order = string.Concat(moments);
        var first = order.IndexOf('C', StringComparison.Ordinal);
        var run = first < 0 ? string.Empty : order[first..];
        run = run[..(run.Length - (run.Length % 3))];
        Assert.True(
            run.Length / 3 >= CheckedSteps && run == string.Concat(Enumerable.Repeat("CSP", run.Length / 3)),
            $"{target}: after its start the run reads {order[..Math.Min(order.Length, 30)]} (P publishes the sprites, C advances the step counter, S is the step's code); each frame boundary must count its step last, after the publication and before the next step's code, for at least {CheckedSteps} steps.");
        var skips = counts.Zip(counts.Skip(1)).Where(pair => pair.Second.Value != (byte)(pair.First.Value + 1)).ToArray();
        Assert.True(
            skips.Length == 0,
            $"{target}: the step counter went from {skips.FirstOrDefault().First.Value} to {skips.FirstOrDefault().Second.Value} in one boundary, not by one.");
    }

    // The writes that change the byte: a write of the value the byte already holds is no moment.
    private static IEnumerable<(long Cycle, byte Value)> Changes(IEnumerable<(long Cycle, byte Value)> writes)
    {
        byte? last = null;
        foreach (var write in writes.OrderBy(write => write.Cycle))
        {
            if (write.Value != last)
            {
                yield return write;
            }

            last = write.Value;
        }
    }
}
