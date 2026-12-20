namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class SdkAabbProbePlanTests
{
    [Fact]
    public void Same_geometry_produces_the_same_row_major_probe_sequence()
    {
        var plan = SdkAabbProbePlan.Create(width: 16, height: 12);

        Assert.Equal(
            new[]
            {
                new SdkAabbProbe(0, 0), new SdkAabbProbe(8, 0), new SdkAabbProbe(15, 0),
                new SdkAabbProbe(0, 8), new SdkAabbProbe(8, 8), new SdkAabbProbe(15, 8),
                new SdkAabbProbe(0, 11), new SdkAabbProbe(8, 11), new SdkAabbProbe(15, 11),
            },
            plan.Probes);
        Assert.Equal(plan.Probes, SdkAabbProbePlan.Create(16, 12).Probes);
    }

    [Theory]
    [InlineData(1, new[] { 0 })]
    [InlineData(7, new[] { 0, 6 })]
    [InlineData(8, new[] { 0, 7 })]
    [InlineData(9, new[] { 0, 8 })]
    [InlineData(16, new[] { 0, 8, 15 })]
    [InlineData(17, new[] { 0, 8, 16 })]
    public void Samples_every_tile_step_and_the_far_edge(int size, int[] expected)
    {
        var plan = SdkAabbProbePlan.Create(size, size);

        Assert.Equal(expected, plan.ColumnOffsets);
        Assert.Equal(expected, plan.RowOffsets);
    }

    [Fact]
    public void Every_overlapped_tile_is_probed_at_any_sub_tile_alignment()
    {
        for (var size = 1; size <= 40; size++)
        {
            var offsets = SdkAabbProbePlan.Create(size, 1).ColumnOffsets;
            for (var origin = 0; origin < SdkAabbProbePlan.TileSize; origin++)
            {
                var expectedTiles = Enumerable.Range(origin, size).Select(pixel => pixel / SdkAabbProbePlan.TileSize).Distinct();
                var probedTiles = offsets.Select(offset => (origin + offset) / SdkAabbProbePlan.TileSize).Distinct();
                Assert.Equal(expectedTiles, probedTiles);
            }
        }
    }

    [Fact]
    public void First_probe_is_the_top_left_corner_and_last_is_the_bottom_right_corner()
    {
        var plan = SdkAabbProbePlan.Create(width: 13, height: 21);

        Assert.Equal(new SdkAabbProbe(0, 0), plan.Probes.First());
        Assert.Equal(new SdkAabbProbe(12, 20), plan.Probes.Last());
        Assert.Equal(0, plan.RowOffsets[0]);
        Assert.Equal(20, plan.RowOffsets[^1]);
        Assert.Equal(0, plan.ColumnOffsets[0]);
        Assert.Equal(12, plan.ColumnOffsets[^1]);
    }

    [Theory]
    [InlineData(0, 8)]
    [InlineData(8, 0)]
    [InlineData(0, 0)]
    public void Degenerate_box_has_no_probes(int width, int height)
    {
        var plan = SdkAabbProbePlan.Create(width, height);

        Assert.True(plan.IsEmpty);
        Assert.Empty(plan.Probes);
    }

    [Fact]
    public void Sprite_width_extent_resolves_through_the_target_sprite_width()
    {
        var plan = SdkAabbProbePlan.Create(
            new SdkAabbExtent.SpriteWidth("player"),
            height: 8,
            spriteId => spriteId == "player" ? 24 : throw new InvalidOperationException(spriteId));

        Assert.Equal(24, plan.Width);
        Assert.Equal(new[] { 0, 8, 16, 23 }, plan.ColumnOffsets);
        Assert.Equal(16, SdkAabbProbePlan.Create(new SdkAabbExtent.Constant(16), 8, _ => 0).Width);
    }

    [Fact]
    public void Constant_screen_span_must_fit_the_visible_width_while_runtime_x_is_not_checked()
    {
        var plan = SdkAabbProbePlan.Create(width: 16, height: 8);

        Assert.True(plan.FitsScreenSpan(144, screenWidth: 160));
        Assert.False(plan.FitsScreenSpan(145, screenWidth: 160));
        Assert.True(plan.FitsScreenSpan(240, screenWidth: 256));
        Assert.True(plan.FitsScreenSpan(constantScreenX: null, screenWidth: 160));
    }
}
