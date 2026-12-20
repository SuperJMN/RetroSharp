namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.TestSupport;
using Xunit;

public sealed class SpriteFrameAssetTests
{
    private static readonly SpriteFrameAssetContext Context = new(
        AssetDescription: "Portable sprite asset",
        ColorIndexDescription: "portable color indexes");

    [Fact]
    public void Frame_validation_rejects_inconsistent_width()
    {
        var exception = DiagnosticAssert.ThrowsInFile(
            () => SpriteFrameAsset.ValidateFrames([["0"], ["00"]], "hero.sprite.png", Context),
            DiagnosticCodes.ResourceContentInvalid,
            "hero.sprite.png");

        Assert.Equal("Portable sprite asset 'hero.sprite.png' frame 1, row 0 has inconsistent width.", exception.Message);
    }

    [Fact]
    public void Frame_validation_rejects_out_of_range_tones()
    {
        var exception = DiagnosticAssert.ThrowsInFile(
            () => SpriteFrameAsset.ValidateFrames([["4"]], "hero.sprite.png", Context),
            DiagnosticCodes.ResourceContentInvalid,
            "hero.sprite.png");

        Assert.Equal(
            "Portable sprite asset 'hero.sprite.png' can only use portable color indexes 0, 1, 2, and 3.",
            exception.Message);
    }

    [Theory]
    [InlineData(8, 8, 8)]
    [InlineData(9, 8, 16)]
    [InlineData(17, 16, 32)]
    public void Round_up_returns_the_smallest_multiple_at_least_as_large_as_the_value(
        int value,
        int unit,
        int expected)
    {
        Assert.Equal(expected, SpriteFrameAsset.RoundUp(value, unit));
    }
}
