namespace RetroSharp.TestSupport;

using Xunit;

/// <summary>
/// A change of scene is short (#3331, #3429): samples/top-down-rooms played through its doors, which arrive near a
/// scene's origin, far down, at its far right and in a room smaller than the screen. Each target project derives a
/// sealed class that names its <see cref="ITargetUnderTest"/>, the frames without a picture it allows and how its
/// screen is read.
/// </summary>
public abstract class SceneChangeLengthTests
{
    // The sample's strike shows for this many game steps (RoomsGame.StrikeFrames).
    private const int StrikeFrames = 12;

    // The frames A is held once a scene shows, and the game steps that must have run by then.
    private const int HeldFrames = 8;
    private const int StepsWhileHeld = 4;

    // The doors in the order a walk meets them: the button that walks into each, and the place it leads to.
    private static readonly (string Button, int X, int Y, string Change)[] Doors =
    [
        ("right", 32, 240, "hall to field"),
        ("right", 32, 400, "field to tower"),
        ("left", 592, 240, "tower to field"),
        ("left", 112, 64, "field to hall"),
    ];

    internal abstract ITargetUnderTest Target { get; }

    /// <summary>
    /// The most frames without a picture a change of scene takes before a player feels it as loading on the target,
    /// with room over what its changes measure: the test guards a perceptible regression, not a count.
    /// </summary>
    protected abstract int MaximumDarkFrames { get; }

    /// <summary>The background the screen shows, a value a pixel, without the sprites.</summary>
    internal abstract IReadOnlyList<int> ShownBackground(ProgramRun run);

    /// <summary>
    /// Through each door the picture is back within <see cref="MaximumDarkFrames"/> with the player at the door's
    /// place, the game steps again from the first frames, and the picture that came on is the one that stays, so no
    /// frame showed a scene partly written; video memory is written only while no picture is drawn, and nothing
    /// resets.
    /// </summary>
    [Fact]
    public void The_samples_changes_of_scene_are_short_and_show_whole_scenes()
    {
        var directory = TestRepository.Path("samples/top-down-rooms");
        var run = Target.Run(File.ReadAllText(Path.Combine(directory, "src", "main.rcs")), directory);
        var frame = 90;
        run.RunFrames(frame);
        Assert.True(run.DisplayOn, "the hall does not show at the start");
        foreach (var (button, x, y, change) in Doors)
        {
            run.Held.Add(button);
            for (var walked = 0; run.DisplayOn && walked < 600; walked++)
            {
                run.RunFrames(++frame);
            }

            run.Held.Clear();
            Assert.False(run.DisplayOn, $"{change}: the player never reached the door, so the test no longer changes scene");
            var dark = 0;
            while (!run.DisplayOn && dark <= MaximumDarkFrames)
            {
                dark++;
                run.RunFrames(++frame);
            }

            Assert.True(dark <= MaximumDarkFrames, $"{change}: no picture after {dark} frames; the target allows {MaximumDarkFrames}");
            Assert.Equal((x, y), (run.Word("game.player.x"), run.Word("game.player.y")));
            var first = ShownBackground(run);
            Assert.True(first.Distinct().Skip(1).Any(), $"{change}: the picture that came on is blank");

            // A press of A starts a strike, which counts down a step at a time: the game is stepping. The sword cuts
            // bushes, which would change the picture compared below: none stands in front of a door's place.
            run.Held.Add("a");
            frame += HeldFrames;
            run.RunFrames(frame);
            run.Held.Clear();
            Assert.True(
                run.Byte("game.player.strike") is > 0 and <= StrikeFrames - StepsWhileHeld,
                $"{change}: {HeldFrames} frames after the picture came on the strike counts {run.Byte("game.player.strike")}, so the game ran fewer than {StepsWhileHeld} steps");

            frame += 20;
            run.RunFrames(frame);
            Assert.True(first.SequenceEqual(ShownBackground(run)), $"{change}: the picture changed after it came on, so it showed a scene partly written");
        }

        run.AssertVideoSafe();
        Assert.Equal(0, run.Resets);
    }
}
