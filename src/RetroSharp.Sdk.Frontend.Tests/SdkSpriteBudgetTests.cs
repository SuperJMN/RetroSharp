namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

/// <summary>
/// The sprite budget is one rule for every target (#1393): each case runs with the sprite size and
/// screen height of the Game Boy, the NES and the Master System and gets the same answer.
/// </summary>
public sealed class SdkSpriteBudgetTests
{
    public static TheoryData<string> Targets => new() { "Game Boy", "NES", "Master System" };

    private static SdkSpriteBudgetTarget Target(string name) => name switch
    {
        "Game Boy" => new(SpriteSizeMode.Sprite8x16, ScreenHeight: 144),
        "NES" => new(SpriteSizeMode.Sprite8x8, ScreenHeight: 240),
        "Master System" => new(SpriteSizeMode.Sprite8x8, ScreenHeight: 192),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    // A full line of eight pieces with two optional pieces on the same rows.
    private static readonly SdkSpriteBudgetFrame LineWithOverlay = Frame(
        [.. Enumerable.Repeat(0, 8)],
        optional: [0, 0]);

    private static SdkSpriteBudgetFrame Frame(int[] offsets, int[]? optional = null) => new(
        [
            .. offsets.Select(offset => new SdkSpriteBudgetPiece(offset)),
            .. (optional ?? []).Select(offset => new SdkSpriteBudgetPiece(offset, Optional: true)),
        ]);

    private static SpriteDraw Draw(SdkWordExpression y, SdkByteExpression frame) => new(
        "Art",
        new SdkWordExpression.Constant(24),
        y,
        frame,
        FlipX: null,
        PaletteSlot: 0,
        SpriteTransform.None);

    private static readonly SdkByteExpression RuntimeFrame = new SdkByteExpression.Variable(new SdkStorageLocation.Local("frame"));

    [Theory]
    [MemberData(nameof(Targets))]
    public void Optional_pieces_take_sprites_in_the_frame_but_not_on_a_line(string target)
    {
        var budget = SdkSpriteBudget.Draw(
            Target(target),
            Draw(new SdkWordExpression.Constant(40), new SdkByteExpression.Constant(0)),
            [LineWithOverlay]);

        Assert.Equal(10, budget.HardwareSprites);
        Assert.Equal(Target(target).SpriteSize, budget.SpriteSizeModes);
        Assert.Equal(
            Enumerable.Range(40, Target(target).SpriteHeight).ToDictionary(line => line, _ => 8),
            budget.HardwareSpritesByScanline);
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void A_constant_frame_costs_that_frame_and_a_runtime_or_missing_frame_the_widest(string target)
    {
        IReadOnlyList<SdkSpriteBudgetFrame> frames = [Frame([0, 0]), Frame([0, 8, 16, 16])];
        var y = new SdkWordExpression.Constant(40);

        Assert.Equal(2, SdkSpriteBudget.Draw(Target(target), Draw(y, new SdkByteExpression.Constant(0)), frames).HardwareSprites);
        Assert.Equal(4, SdkSpriteBudget.Draw(Target(target), Draw(y, RuntimeFrame), frames).HardwareSprites);
        Assert.Equal(4, SdkSpriteBudget.Draw(Target(target), Draw(y, new SdkByteExpression.Constant(2)), frames).HardwareSprites);
        Assert.Equal(2, SdkSpriteBudget.Draw(Target(target), Draw(y, RuntimeFrame), frames).HardwareSpritesByScanline[40]);
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void A_draw_costs_the_widest_frame_of_every_set_it_may_show(string target)
    {
        IReadOnlyList<SdkSpriteBudgetFrame> authored = [Frame([0])];
        IReadOnlyList<SdkSpriteBudgetFrame> mirrored = [Frame([0, 0, 0])];

        var budget = SdkSpriteBudget.Draw(
            Target(target),
            Draw(new SdkWordExpression.Constant(40), new SdkByteExpression.Constant(0)),
            [authored, mirrored]);

        Assert.Equal(3, budget.HardwareSprites);
        Assert.Equal(3, budget.HardwareSpritesByScanline[40]);
    }
}
