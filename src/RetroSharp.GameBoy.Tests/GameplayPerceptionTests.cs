namespace RetroSharp.GameBoy.Tests;

using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// How <see cref="GameplayPerception.Failures"/> judges a synthetic play: the camera is followed over
/// <see cref="GameplayPerception.CameraWindow"/> game steps, so a game at a reduced rate, which the
/// normal rules allow, is judged over the same second of play as one at full rate.
/// </summary>
public sealed class GameplayPerceptionTests
{
    private const int ScreenWidth = 160;
    private const int ScreenHeight = 144;
    private const int Floor = 100;

    private static readonly PixelBox Size = new(0, 0, 16, 16);

    private static readonly PerceptionGame Game = new("synthetic", string.Empty, Size, Size, 0, (_, _) => (false, 0, 0), 0);

    [Fact]
    public void A_game_at_half_rate_is_followed_over_a_second_of_game_steps_not_of_displayed_frames()
    {
        // Pilot runs 1 pixel a step, a step every other frame: 30 pixels in 60 frames, under the
        // slack of 40 and the margin of 16, but 60 in 60 steps.
        var slow = Play(frameCount: 240, stepEvery: 2, speed: 1);
        Assert.Empty(GameplayPerception.Failures(Game, ScreenWidth, ScreenHeight, slow));

        // The camera that stops at step 70 still fails.
        var lagging = Play(frameCount: 240, stepEvery: 2, speed: 1, cameraStopsAt: 70);
        Assert.StartsWith(
            "[camera] frames ",
            Assert.Single(GameplayPerception.Failures(Game, ScreenWidth, ScreenHeight, lagging), failure => !failure.StartsWith("[sprites]", StringComparison.Ordinal)),
            StringComparison.Ordinal);
    }

    // frameCount frames, a game step every stepEvery of them, of Pilot running right speed pixels a
    // step, followed by the camera so he stays 40 pixels from the left edge until the camera stops at
    // step cameraStopsAt, with a jump over frames 30-39.
    private static PerceivedPlay Play(int frameCount, int stepEvery, int speed, int cameraStopsAt = int.MaxValue)
    {
        var frames = new List<PerceivedFrame>();
        var step = 0;
        for (var frame = 0; frame < frameCount; frame++)
        {
            var ticks = frame % stepEvery == 0 ? 1 : 0;
            step += ticks;
            var grounded = frame is < 30 or >= 40;
            var y = grounded ? Floor : Floor - 20;
            var x = 40 + (speed * step);
            var camera = speed * Math.Min(step, cameraStopsAt);
            frames.Add(new PerceivedFrame(
                frame,
                step,
                ticks,
                x,
                y,
                grounded,
                0,
                camera,
                0,
                [new PerceivedActor("Pilot", true, Size with { X = x, Y = y })],
                [Size with { X = x - camera, Y = y }]));
        }

        return new PerceivedPlay(frames, null);
    }
}
