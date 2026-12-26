namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class SpriteScanlineBudgetTests
{
    [Fact]
    public void Constant_position_counts_each_visible_hardware_sprite_on_covered_scanlines()
    {
        var counts = SpriteScanlineBudget.HardwareSpriteScanlineCounts(
            new SdkWordExpression.Constant(3),
            [new(0), new(4)],
            spriteHeight: 8,
            screenHeight: 12);

        Assert.Equal(1, counts[3]);
        Assert.Equal(1, counts[6]);
        Assert.Equal(2, counts[7]);
        Assert.Equal(2, counts[10]);
        Assert.Equal(1, counts[11]);
        Assert.Equal(9, counts.Count);
    }

    [Fact]
    public void Other_dynamic_positions_do_not_claim_a_compile_time_scanline()
    {
        var y = new SdkWordExpression.Variable(new SdkStorageLocation.Local("y"));

        var counts = SpriteScanlineBudget.HardwareSpriteScanlineCounts(
            y,
            [new(0), new(8)],
            spriteHeight: 8,
            screenHeight: 144);

        Assert.Empty(counts);
    }
}
