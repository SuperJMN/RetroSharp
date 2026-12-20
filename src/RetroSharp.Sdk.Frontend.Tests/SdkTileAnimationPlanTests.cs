namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Sdk.Portable2D.Tiled;
using Xunit;

public sealed class SdkTileAnimationPlanTests
{
    // A target that splits roots over vertical blanks takes a lap of the sum of ceil(tiles / room) blanks; a program
    // whose shortest frame lasts fewer ticks is warned, with the world and a cheaper form named, and it still compiles.
    [Fact]
    public void A_lap_of_split_roots_longer_than_the_shortest_frame_warns_and_names_the_world()
    {
        // Three roots of 4 tiles at 2 tiles per vertical blank: 2 + 2 + 2 = 6 vertical blanks.
        var plan = SdkTileAnimationPlan.Create("gb", [[60, 12], [12], [12, 40]], [4, 4, 4], tilesPerVBlank: 2, splitsRoots: true);
        var shortFrames = SdkTileAnimationPlan.Create("gb", [[60, 5], [8], [12, 40]], [4, 4, 4], tilesPerVBlank: 2, splitsRoots: true);

        Assert.False(plan.UploadsTogether);
        Assert.Equal(6, plan.Lap());
        Assert.Null(plan.Warning("Stage"));
        Assert.Equal(
            "Target 'gb' uploads the 3 animated tiles of 'Stage' at 2 tiles per frame, so one lap over them takes 6 frames while the shortest frame lasts 5, and a frame can end before its tile is written and never show. Make the shortest frames last at least 6 ticks, or animate fewer or smaller tiles.",
            shortFrames.Warning("Stage"));
        Assert.Contains($"'{SdkTileAnimationPlan.LoadedWorld}'", shortFrames.Warning(null));
    }

    [Fact]
    public void Animations_uploaded_together_take_frames_of_any_length()
    {
        var plan = SdkTileAnimationPlan.Create("nes", [[1, 1], [1], [2, 1]]);

        Assert.True(plan.UploadsTogether);
        Assert.Null(plan.Warning("Stage"));
        Assert.Equal([[1, 1], [1], [2, 1]], plan.Durations);
    }

    // The timers restart and tick together, so the frames shown together are those of the ticks since the restart: an
    // animation of frames of 1 and 3 ticks beside one of 4 frames of 1 tick shows 4 of the 8 combinations, in the order
    // first reached, in the 4 switches before the state comes back to the start; a lap of more switches than the bound
    // shows any.
    [Fact]
    public void The_frames_shown_together_are_those_a_lap_of_the_timers_reaches()
    {
        var plan = SdkTileAnimationPlan.Create("nes", [[1, 3], [1, 1, 1, 1]]);

        Assert.Equal([[0, 0], [1, 1], [1, 2], [1, 3]], plan.ShownFrames(maximumSwitches: 4));
        Assert.Null(plan.ShownFrames(maximumSwitches: 3));
    }

    // With a room per vertical blank, a lap is the vertical blanks the greedy whole-root packing takes to write every root
    // (a begin costs its root's tiles and one more), the worst over the roots it may start at; a program whose shortest
    // frame lasts fewer ticks is warned, with the world named, and it still compiles. Many small roots that pack several
    // to a vertical blank do not warn for the number of roots.
    [Fact]
    public void A_lap_longer_than_the_shortest_frame_warns_and_names_the_world()
    {
        // Roots of 1, 2 and 3 tiles in a room of 4 cost 2, 3 and 4 of 5: 2+3 then 4, or 3 then 4, then 2: 3 vertical blanks at worst.
        var mixed = SdkTileAnimationPlan.Create("sms", [[60, 3], [8], [12, 40]], [1, 2, 3], tilesPerVBlank: 4);
        var shortFrames = SdkTileAnimationPlan.Create("sms", [[60, 2], [8], [12, 40]], [1, 2, 3], tilesPerVBlank: 4);
        // 32 roots of one tile cost 2 of 5: two to a vertical blank, a lap of 16 vertical blanks, not 32.
        var small = SdkTileAnimationPlan.Create("sms", Enumerable.Repeat<IEnumerable<ushort>>([16, 20], 32), Enumerable.Repeat(1, 32), tilesPerVBlank: 4);
        var tooShort = SdkTileAnimationPlan.Create("sms", Enumerable.Repeat<IEnumerable<ushort>>([15, 20], 32), Enumerable.Repeat(1, 32), tilesPerVBlank: 4);
        // 32 roots of 4 tiles take a vertical blank each.
        var large = SdkTileAnimationPlan.Create("sms", Enumerable.Repeat<IEnumerable<ushort>>([20, 20], 32), Enumerable.Repeat(4, 32), tilesPerVBlank: 4);
        // Roots whose tiles fit the room together upload together.
        var together = SdkTileAnimationPlan.Create("sms", [[1, 1], [1], [1]], [1, 1, 2], tilesPerVBlank: 4);

        Assert.Equal(3, mixed.Lap());
        Assert.Equal(16, small.Lap());
        Assert.Equal(32, large.Lap());
        Assert.False(mixed.UploadsTogether);
        Assert.Null(mixed.Warning("Stage"));
        Assert.Equal(
            "Target 'sms' uploads the 3 animated tiles of 'Stage' at 4 tiles per frame, so one lap over them takes 3 frames while the shortest frame lasts 2, and a frame can end before its tile is written and never show. Make the shortest frames last at least 3 ticks, or animate fewer or smaller tiles.",
            shortFrames.Warning("Stage"));
        Assert.Contains($"'{SdkTileAnimationPlan.LoadedWorld}'", shortFrames.Warning(null));
        Assert.Null(small.Warning("Stage"));
        Assert.Contains("one lap over them takes 16 frames while the shortest frame lasts 15", tooShort.Warning("Stage"));
        Assert.Contains("one lap over them takes 32 frames while the shortest frame lasts 20", large.Warning("Stage"));
        Assert.True(together.UploadsTogether);
        Assert.Null(together.Warning("Stage"));
    }
}
