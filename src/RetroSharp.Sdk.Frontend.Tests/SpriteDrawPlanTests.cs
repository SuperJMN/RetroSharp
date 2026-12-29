namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

// The plan of one sprite draw (#1646), which every target emits from.
public sealed class SpriteDrawPlanTests
{
    [Fact]
    public void The_draw_that_introduces_a_negative_offset_makes_an_earlier_offset_too_large()
    {
        var draw = new SpriteDraw("tower", 0, 0, 0, 0, SpriteTransform.None);
        var flipped = draw with { StaticTransform = SpriteTransform.FlipY, Span = OperationSpan.At };
        var uses = SpriteDrawPlan.DrawnOrientations([draw, flipped, draw])["tower"];

        OperationSpan.Located(DiagnosticCodes.SdkOperationTarget,
            () => uses.PieceOffsetsAreSigned("Tower", flip => flip == SpriteTransform.None ? [160] : [-4]));
    }

    [Fact]
    public void A_draw_shows_only_the_flips_its_flags_allow()
    {
        var variable = new SdkByteExpression.Variable(new SdkStorageLocation.Local("flip"));
        IReadOnlyList<SpriteTransform> Flips(SdkByteExpression? flipX, SdkByteExpression? flipY, SpriteTransform staticTransform = SpriteTransform.None) =>
            SpriteDrawPlan.Flips(new SpriteDraw(
                "hero", new SdkWordExpression.Constant(0), new SdkWordExpression.Constant(0), new SdkByteExpression.Constant(0),
                flipX, 0, staticTransform, flipY));

        Assert.Equal([SpriteTransform.None], Flips(null, null));
        Assert.Equal([SpriteTransform.None], Flips(new SdkByteExpression.Constant(0), new SdkByteExpression.Constant(0)));
        Assert.Equal([SpriteTransform.FlipX], Flips(new SdkByteExpression.Constant(1), null));
        Assert.Equal([SpriteTransform.None, SpriteTransform.FlipY], Flips(null, variable));
        Assert.Equal(
            [SpriteTransform.None, SpriteTransform.FlipY, SpriteTransform.FlipX, SpriteTransform.FlipX | SpriteTransform.FlipY],
            Flips(variable, variable));
        Assert.Equal(
            [SpriteTransform.FlipX, SpriteTransform.FlipX | SpriteTransform.FlipY],
            Flips(null, variable, SpriteTransform.FlipX));
    }
}
