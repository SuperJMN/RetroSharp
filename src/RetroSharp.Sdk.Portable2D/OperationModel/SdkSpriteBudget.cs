namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// One hardware sprite of a metasprite frame as the sprite budget sees it: its row offset from the
/// frame's origin, and whether it is optional. An optional piece (the NES overlay layer, drawn with a
/// second palette slot) takes a hardware sprite in the frame like any other, but it does not count
/// toward a scanline's sprites: on a busy line the hardware may drop it, and the base layer it adds
/// colors to still shows.
/// </summary>
public readonly record struct SdkSpriteBudgetPiece(int YOffset, bool Optional = false);

/// <summary>A metasprite frame: the hardware sprites one draw of it takes.</summary>
public sealed record SdkSpriteBudgetFrame(IReadOnlyList<SdkSpriteBudgetPiece> Pieces)
{
    public int HardwareSprites => Pieces.Count;

    /// <summary>The row offsets of the pieces a scanline counts: every piece but the optional ones.</summary>
    public IReadOnlyList<int> ScanlinePieceOffsets => Pieces
        .Where(piece => !piece.Optional)
        .Select(piece => piece.YOffset)
        .ToArray();
}

/// <summary>
/// What the sprite budget needs from a target: the sprite size its draws use, which sets how many
/// lines each hardware sprite covers, and the visible height a draw at a constant row is clipped to.
/// </summary>
public sealed record SdkSpriteBudgetTarget(SpriteSizeMode SpriteSize, int ScreenHeight)
{
    public int SpriteHeight => SpriteSize == SpriteSizeMode.Sprite8x8 ? 8 : 16;
}

/// <summary>
/// The sprite budget of a sprite asset, one rule on every target: a draw takes the hardware sprites
/// of the widest frame it may show, and each scanline the most sprites any of those frames puts on
/// it, optional pieces left out. A target lists its frames (with every mirrored set it compiles) as
/// <see cref="SdkSpriteBudgetFrame"/>s and passes its sprite size and screen height.
/// </summary>
public static class SdkSpriteBudget
{
    /// <summary>
    /// The frames a draw may show: the one a constant frame names, or every frame when the frame is
    /// chosen at run time. A constant past the last frame is the draw's own error, which
    /// <see cref="SpriteDrawPlan"/> reports; the budget counts every frame for it.
    /// </summary>
    public static IReadOnlyList<T> SelectableFrames<T>(
        IReadOnlyList<T> frames,
        SdkByteExpression frame) =>
        frame is SdkByteExpression.Constant { Value: var index } && index >= 0 && index < frames.Count
            ? [frames[index]]
            : frames;

    /// <summary>
    /// What one draw costs the frame it runs in. <paramref name="frameSets"/> are the sets of frames
    /// the draw may show: the authored frames, and on a target that mirrors frames in its tiles, the
    /// mirrored set of each flip the draw may ask for.
    /// </summary>
    public static Sdk2DFrameBudget Draw(
        SdkSpriteBudgetTarget target,
        SpriteDraw draw,
        params IEnumerable<IReadOnlyList<SdkSpriteBudgetFrame>> frameSets)
    {
        var frames = frameSets.SelectMany(frameSet => SelectableFrames(frameSet, draw.Frame)).ToArray();
        var byScanline = frames
            .Select(frame => SpriteScanlineBudget.HardwareSpriteScanlineCounts(
                draw.Y,
                frame.ScanlinePieceOffsets,
                target.SpriteHeight,
                target.ScreenHeight))
            .MaximumPerScanline();
        var singleDrawScanline = draw.Y is SdkWordExpression.Constant
            ? byScanline.Values.DefaultIfEmpty(0).Max()
            : frames
                .Select(frame => SpriteScanlineBudget.RelativeScanlineCounts(
                    frame.ScanlinePieceOffsets,
                    target.SpriteHeight)
                    .Values.DefaultIfEmpty(0).Max())
                .DefaultIfEmpty(0)
                .Max();
        return new Sdk2DFrameBudget(
            hardwareSprites: frames.Max(frame => frame.HardwareSprites),
            spriteSizeModes: target.SpriteSize,
            hardwareSpritesByScanline: byScanline,
            widestSingleDraw: singleDrawScanline > 0
                ? new Sdk2DSingleDrawScanline(draw.SpriteId, singleDrawScanline, draw.Span)
                : null);
    }
}
