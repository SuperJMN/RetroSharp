namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class SpriteAnimationClipTests
{
    [Fact]
    public void Clip_data_maps_ticks_to_frames_at_duration_boundaries()
    {
        var clip = new SpriteAnimationClip("run", firstFrame: 1, frameDurations: [6, 6, 6]);

        Assert.Equal([1, 2, 3], clip.FrameIndices);
        Assert.Equal([6, 6, 6], clip.FrameDurations);
        Assert.Equal([0, 6, 12], clip.FrameStartTicks);
        Assert.Equal(18, clip.DurationTicks);

        Assert.Equal(1, clip.FrameAtTick(0));
        Assert.Equal(1, clip.FrameAtTick(5));
        Assert.Equal(2, clip.FrameAtTick(6));
        Assert.Equal(2, clip.FrameAtTick(11));
        Assert.Equal(3, clip.FrameAtTick(12));
        Assert.Equal(3, clip.FrameAtTick(17));
    }

    [Fact]
    public void Default_sprite_metadata_keeps_one_tick_animation_data_for_loaded_frames()
    {
        var metadata = SpriteAssetMetadata.Default(
            id: "player",
            logicalSize: new Size2D(18, 32),
            frameCount: 5,
            paletteSlots: 1);

        var clip = Assert.Single(metadata.AnimationClips);

        Assert.Equal("default", clip.Name);
        Assert.Equal(0, clip.FirstFrame);
        Assert.Equal(5, clip.FrameCount);
        Assert.Equal([0, 1, 2, 3, 4], clip.FrameIndices);
        Assert.Equal([1, 1, 1, 1, 1], clip.FrameDurations);
        Assert.Equal([0, 1, 2, 3, 4], clip.FrameStartTicks);
        Assert.Equal(5, clip.DurationTicks);
        Assert.Equal(4, clip.FrameAtTick(4));
    }

    private static int[] Timeline(SpriteAnimationClip clip, int ticks) =>
        Enumerable.Range(0, ticks).Select(clip.FrameAtTick).ToArray();

    [Fact]
    public void Ping_pong_walks_back_without_repeating_its_endpoints_and_wraps()
    {
        var clip = new SpriteAnimationClip("walk", 0, [2, 2, 2], SdkPluginAnimationRepeat.PingPong);

        Assert.Equal([0, 1, 2, 1], clip.FrameIndices);
        Assert.Equal(8, clip.DurationTicks);
        Assert.Equal(new[] { 0, 0, 1, 1, 2, 2, 1, 1, 0, 0 }, Timeline(clip, 10));
        Assert.Equal(7, clip.NextTick(6));
        Assert.Equal(0, clip.NextTick(7));
    }

    [Fact]
    public void Once_holds_its_last_frame_for_any_tick_from_its_end()
    {
        var clip = new SpriteAnimationClip("pop", 3, [2, 1], SdkPluginAnimationRepeat.Once);

        Assert.Equal(new[] { 3, 3, 4, 4, 4, 4 }, Timeline(clip, 6));
        Assert.Equal(4, clip.FrameAtTick(255));
        Assert.Equal(2, clip.NextTick(2));
        Assert.Equal(1, clip.NextTick(0));
    }

    [Fact]
    public void Ping_pong_once_goes_back_and_holds_the_first_frame_from_the_tick_after_the_way_back()
    {
        var clip = new SpriteAnimationClip("jump", 4, [10, 5, 5, 5], SdkPluginAnimationRepeat.PingPongOnce);

        Assert.Equal(36, clip.DurationTicks);
        Assert.Equal(
            Enumerable.Repeat(4, 10).Concat(Enumerable.Repeat(5, 5)).Concat(Enumerable.Repeat(6, 5))
                .Concat(Enumerable.Repeat(7, 5)).Concat(Enumerable.Repeat(6, 5)).Concat(Enumerable.Repeat(5, 5))
                .Concat([4, 4, 4]),
            Timeline(clip, 38));
        Assert.Equal(35, clip.NextTick(35));
        Assert.Equal(4, clip.FrameAtTick(200));
    }

    [Fact]
    public void A_single_frame_clip_of_any_mode_shows_that_frame()
    {
        foreach (var repeat in Enum.GetValues<SdkPluginAnimationRepeat>())
        {
            var clip = new SpriteAnimationClip("one", 2, [3], repeat);

            Assert.All(Timeline(clip, 5), frame => Assert.Equal(2, frame));
        }
    }
}
