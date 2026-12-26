namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// What a target's sprite draws are checked against (#1646): the name diagnostics give the target and the hardware
/// sprites its sprite table holds. Each target states them from its hardware; the checks and their texts are
/// <see cref="SpriteDrawPlan"/>'s.
/// </summary>
/// <param name="Name">The target as diagnostics name it, such as <c>Game Boy</c>.</param>
/// <param name="HardwareSprites">The hardware sprites the target's sprite table holds.</param>
public sealed record SpriteDrawTarget(string Name, int HardwareSprites)
{
    /// <summary>The hardware sprites the target takes before the draws, which start after them, as diagnostics name them.</summary>
    public Sdk2DReservedSprites Reserved { get; init; } = Sdk2DReservedSprites.None;

    /// <summary>The declaration of a sprite asset, as diagnostics name it.</summary>
    public const string Declaration = "Sprite.Asset";

    /// <summary>The asset <paramref name="spriteName"/> names among <paramref name="assets"/>; refuses a sprite the program never declared, which the binder has already rejected.</summary>
    public T Asset<T>(IReadOnlyDictionary<string, T> assets, string spriteName) =>
        assets.TryGetValue(spriteName, out var asset)
            ? asset
            : throw new InternalCompilerError($"Unknown {Name} sprite asset '{spriteName}'. Declare it with {Declaration}(...).");
}

/// <summary>
/// The plan of one sprite draw (#1646), computed once before emission by <see cref="SpritePlacementPlan"/> (#4563):
/// the hardware sprites it reserves and where they go among the bands of counted loops. Targets emit the draw from
/// it; they compute none of it.
/// <para>
/// Every target places a piece by one rule (#1685): its position is the draw's coordinate plus the piece's offset,
/// read as a signed word on both axes, a byte coordinate as its value from 0 to 255; a piece that lands off the
/// screen is hidden, never wrapped to the opposite edge. Targets keep only their hardware facts: where the sprite
/// table places a position, and which positions it hides.
/// </para>
/// </summary>
/// <param name="FirstSprite">The first hardware sprite the draw writes.</param>
/// <param name="Stride">The hardware sprites each of its bands holds: <see cref="Pieces"/>, or more when it shares the bands of a larger draw in another arm.</param>
/// <param name="Bands">The bands it reserves: the passes of its counted loop, or 1.</param>
/// <param name="Pieces">The hardware sprites the widest frame it may show takes.</param>
public sealed record SpriteDrawPlan(
    int FirstSprite,
    int Stride,
    int Bands,
    int Pieces)
{
    /// <summary>Mirror a hardware piece inside the logical box, including any transparent padding.</summary>
    public static int Mirror(int size, int extent, int offset) => size - extent - offset;

    public static int Offset(SpriteTransform flip, SpriteTransform axis, int size, int extent, int offset) =>
        flip.HasFlag(axis) ? Mirror(size, extent, offset) : offset;

    public static int FlipBits(SpriteTransform flip, int horizontal, int vertical) =>
        (flip.HasFlag(SpriteTransform.FlipX) ? horizontal : 0) | (flip.HasFlag(SpriteTransform.FlipY) ? vertical : 0);

    /// <summary>The call that draws a sprite, as diagnostics name it.</summary>
    public const string Call = "Sprite.Draw";

    /// <summary>The hardware sprite after its reservation: where the next draw's starts.</summary>
    public int End => FirstSprite + Stride * Bands;

    /// <summary>
    /// Validates a constant frame index on <paramref name="draw"/> and returns the maximum hardware sprite pieces
    /// required across all selectable frames and orientations.
    /// </summary>
    internal static int ValidateAndMeasurePieces(
        SpriteDraw draw,
        string spriteName,
        Func<SpriteTransform, IReadOnlyList<int>> framePieces)
    {
        var frameCount = framePieces(SpriteTransform.None).Count;
        if (draw.Frame is SdkByteExpression.Constant { Value: var frame } && (frame < 0 || frame >= frameCount))
        {
            throw Diagnostics.Error(
                draw.Span,
                DiagnosticCodes.SdkArgumentOutOfRange,
                $"{Call} asks for frame {frame} of sprite '{spriteName}', which has {DiagnosticText.Count(frameCount, "frame")}; ask for a frame from 0 to {frameCount - 1}.");
        }

        var frames = SdkSpriteBudget.SelectableFrames(Enumerable.Range(0, frameCount).ToArray(), draw.Frame);
        return Flips(draw).Max(flip => frames.Max(index => framePieces(flip)[index]));
    }

    internal static CompilerDiagnosticException OverflowError(
        SpriteDrawTarget target,
        SourceSpan span,
        string spriteName,
        bool banded,
        SpriteDrawPlan plan) =>
        Diagnostics.Error(
            span,
            DiagnosticCodes.SdkOperationTarget,
            $"{Call} of sprite '{spriteName}' brings the program's draws to {plan.End} {target.Name} hardware sprites, more than the {target.HardwareSprites} it has{target.Reserved.Taken}: "
            + "each draw in the program keeps its own, as many as the widest frame it may show takes"
            + (banded ? $", and a draw in a loop of {plan.Bands} passes keeps {plan.Stride} for each pass" : "")
            + ". Draw fewer or smaller sprites, or draw a constant frame of a sprite whose frames differ in size.");

    /// <summary>
    /// Whether the sprite <paramref name="spriteName"/>, whose pieces lie <paramref name="offsets"/> pixels from its
    /// origin on either axis in every orientation it is drawn in, keeps them as signed bytes: a frame keeps each
    /// offset in a byte, 0 to 255, or -128 to 127 once a piece lies above or left of the origin. Refuses an offset
    /// outside that range, the same on every target: it names the offset nearest the range, so the order a target
    /// lists its pieces in does not change the diagnostic.
    /// </summary>
    public static bool PieceOffsetsAreSigned(string spriteName, IEnumerable<int> offsets)
    {
        var all = offsets.ToArray();
        var signed = all.Any(offset => offset < 0);
        int lowest = signed ? sbyte.MinValue : 0;
        int highest = signed ? sbyte.MaxValue : byte.MaxValue;
        foreach (var offset in all
            .Where(offset => offset < lowest || offset > highest)
            .OrderBy(offset => offset > highest ? offset - highest : lowest - offset)
            .ThenByDescending(offset => offset)
            .Take(1))
        {
            throw new InvalidOperationException(
                $"Sprite asset '{spriteName}' places a piece {offset} pixels from its origin, outside {lowest}..{highest}: a frame keeps each piece's offset "
                + "in a byte, signed once a piece lies above or left of the origin, as a flipped draw can put it. Make the art smaller or split it into several sprites.");
        }

        return signed;
    }

    /// <summary>
    /// The sprites <paramref name="operations"/> draw, each with every orientation a draw of it may show,
    /// <see cref="SpriteTransform.None"/> first among them: the same set on every target, which each one lays out the
    /// frames of and checks the range of the pieces' offsets over (<see cref="PieceOffsetsAreSigned"/>), so a sprite the
    /// program never draws is never refused, and a sprite is refused alike on every target whichever draw flips it.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<SpriteTransform>> DrawnOrientations(IEnumerable<SpriteDraw> operations) =>
        operations
            .GroupBy(draw => draw.SpriteId, StringComparer.Ordinal)
            .ToDictionary(
                draws => draws.Key,
                draws => (IReadOnlyList<SpriteTransform>)draws.SelectMany(Flips).Prepend(SpriteTransform.None).Distinct().Order().ToArray(),
                StringComparer.Ordinal);

    /// <summary>
    /// For each drawn <c>(SpriteId, Flip)</c> with <c>Flip != None</c>, the exact set of constant frame indices that
    /// may be drawn in that orientation, or <see langword="null"/> when any draw in that orientation uses a runtime
    /// frame expression (so all frames of the asset may appear flipped). Targets without hardware sprite flip (SMS/GG)
    /// use this to mirror only reachable frames (#4570).
    /// </summary>
    public static IReadOnlyDictionary<(string SpriteId, SpriteTransform Flip), IReadOnlySet<int>?> DrawnFlippedFrames(IEnumerable<SpriteDraw> operations)
    {
        var result = new Dictionary<(string, SpriteTransform), HashSet<int>?>();
        foreach (var draw in operations)
        {
            foreach (var flip in Flips(draw))
            {
                if (flip == SpriteTransform.None)
                {
                    continue;
                }

                var key = (draw.SpriteId, flip);
                if (draw.Frame is SdkByteExpression.Constant constant)
                {
                    if (!result.TryGetValue(key, out var existing))
                    {
                        result[key] = [constant.Value];
                    }
                    else
                    {
                        existing?.Add(constant.Value);
                    }
                }
                else
                {
                    result[key] = null;
                }
            }
        }

        return result.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlySet<int>?)pair.Value);
    }

    /// <summary>
    /// The orientations a draw may show: its static transform, plus each combination its FlipX and FlipY allow. A
    /// flip that is the constant false allows nothing; any other constant always flips.
    /// </summary>
    public static IReadOnlyList<SpriteTransform> Flips(SpriteDraw draw)
    {
        IEnumerable<SpriteTransform> flips = [draw.StaticTransform];
        foreach (var (expression, bit) in FlipExpressions(draw))
        {
            flips = expression is SdkByteExpression.Constant
                ? flips.Select(flip => flip | bit)
                : flips.SelectMany(flip => new[] { flip, flip | bit });
        }

        return flips.Distinct().ToArray();
    }

    /// <summary>The flip expressions of a draw that may flip, with the flip each one sets.</summary>
    public static IEnumerable<(SdkByteExpression Expression, SpriteTransform Bit)> FlipExpressions(SpriteDraw draw)
    {
        if (draw.FlipX is { } flipX && flipX is not SdkByteExpression.Constant { Value: 0 })
        {
            yield return (flipX, SpriteTransform.FlipX);
        }

        if (draw.FlipY is { } flipY && flipY is not SdkByteExpression.Constant { Value: 0 })
        {
            yield return (flipY, SpriteTransform.FlipY);
        }
    }
}
