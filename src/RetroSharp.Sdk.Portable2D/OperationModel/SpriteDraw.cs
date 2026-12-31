namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <param name="Frame">
/// A byte read as a word whose high byte is 0, or a word in a program with a sprite of more than 256 frames.
/// </param>
/// <param name="Effect">
/// The sprite effect of a draw that takes one (Effect, #2400), which a target that shows Flash and Glow by changing
/// the sprite's colors reads (<see cref="SdkSpriteEffectPalette"/>); null for a draw without one.
/// </param>
public sealed record SpriteDraw(
    string SpriteId,
    SdkWordExpression X,
    SdkWordExpression Y,
    SdkWordExpression Frame,
    SdkByteExpression? FlipX,
    int PaletteSlot,
    SpriteTransform StaticTransform,
    SdkByteExpression? FlipY = null,
    bool FullWordCoordinates = false,
    DrawBand? Band = null,
    IReadOnlyList<int>? Loops = null,
    SdkByteExpression? Effect = null)
{
    public SpriteDraw(
        string SpriteId,
        int X,
        int Y,
        int Frame,
        int PaletteSlot,
        SpriteTransform StaticTransform)
        : this(
            SpriteId,
            new SdkWordExpression.Constant(X),
            new SdkWordExpression.Constant(Y),
            new SdkWordExpression.Constant(Frame),
            null,
            PaletteSlot,
            StaticTransform)
    {
    }

    public SourceSpan Span { get; init; }
    internal SdkOperand FrameArgument { get; init; }
    internal SdkOperand? PaletteArgument { get; init; }
    public Sdk2DCallSite Site { get; init; } = Sdk2DCallSite.None;

    // Copies of the same draw at different sites describe the same sprite work.
    private (string, SdkWordExpression, SdkWordExpression, SdkWordExpression, SdkByteExpression?, int,
        SpriteTransform, SdkByteExpression?, bool, DrawBand?, IReadOnlyList<int>?, SdkByteExpression?) Value =>
        (SpriteId, X, Y, Frame, FlipX, PaletteSlot, StaticTransform, FlipY, FullWordCoordinates, Band, Loops, Effect);

    public bool Equals(SpriteDraw? other) => other is not null && Value.Equals(other.Value);
    public override int GetHashCode() => Value.GetHashCode();

    internal SpriteDraw WithResourceNames(Func<string, string> displayName) =>
        this with { SpriteId = displayName(SpriteId) };
}

/// <summary>
/// A draw inside a loop that runs <paramref name="Count"/> times reserves one band of its
/// pieces per pass, and each pass writes the band <c>Index - Start</c> selects.
/// <paramref name="Loop"/> identifies the loop among the draw's <c>Loops</c>.
/// <paramref name="Owner"/>, when the draw is made by a method of an array element whose index
/// is not the loop variable, is that index: what the draw shows belongs to the element, so a
/// target that keeps resources per band for what it shows (Master System streamed tiles) keys
/// them by <c>Owner - Start</c> while the position stays <c>Index - Start</c>. Nothing proves that
/// passes name distinct owners, so such a target claims a band per pass at run time and gives a
/// pass whose owner is out of range or already claimed a band no pass claimed. A target that
/// keeps none ignores it. When some draws of a loop have owners, the loop's other draws own
/// the band of their pass.
/// </summary>
public sealed record DrawBand(SdkByteExpression Index, int Start, int Count, int Loop, SdkByteExpression? Owner = null);
