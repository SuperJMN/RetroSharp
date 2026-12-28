namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// Where a program's sprites show Flash and Glow (#2403, #2404, #4637): in colors of their own, which the target changes
/// at its frame boundaries, so the other sprites keep theirs. On a target whose sprites each select one of several
/// palettes (<see cref="Of"/>), a draw that asks for one draws in a sprite palette the program's draws leave unused; the
/// colors start from those of the lowest base palette of a draw that can Glow, also for a Glow sprite of another base.
/// On one whose sprites share a palette (<see cref="InOwnColors"/>), the target gives the sprites drawn with them entries
/// of that palette no other sprite shows. With no room, every draw keeps its own colors, the sprite blinks and the build
/// warns at each draw that can ask for one (<see cref="Warnings"/>), saying why.
/// </summary>
public sealed record SdkSpriteEffectPalette
{
    /// <summary>The value of Effect.Flash (the SDK library's screen.rcs).</summary>
    public const int Flash = 2;

    /// <summary>The value of Effect.Glow (the SDK library's screen.rcs).</summary>
    public const int Glow = 3;

    /// <summary>
    /// The bit the free palette asks of the next frame wait (the SpriteEffectAsked operation, #4636) while it shows
    /// a level other than 0, so the wait gives it back its colors; the target sets it, or clears the byte, when the
    /// palette shows a level.
    /// </summary>
    public const int AskedShown = 1;

    /// <summary>The bit a draw that asks for Glow sets in that byte.</summary>
    public const int AskedGlow = 2;

    /// <summary>The bit a draw that asks for Flash sets in that byte.</summary>
    public const int AskedFlash = 4;

    private readonly IReadOnlySet<SourceSpan> asking;

    private SdkSpriteEffectPalette(bool shows, IReadOnlySet<SourceSpan> asking, int? free, int baseSlot, IReadOnlyList<Diagnostic> warnings)
    {
        Shows = shows;
        this.asking = asking;
        Free = free;
        BaseSlot = baseSlot;
        Warnings = warnings;
    }

    /// <summary>A program whose draws cannot ask for Flash or Glow.</summary>
    public static SdkSpriteEffectPalette None { get; } = new(false, new HashSet<SourceSpan>(), null, 0, []);

    /// <summary>Whether the draws that ask for Flash or Glow show them in colors of their own.</summary>
    public bool Shows { get; }

    /// <summary>
    /// On a target of several sprite palettes, the palette the effects show in: the lowest no piece shows in while it
    /// keeps its own palette. Under Flash every piece of a draw takes this one, under Glow those in the draw's base
    /// palette, and under any other effect none. Null when no draw can ask for one, when no palette is left, or on a
    /// target whose sprites share one palette.
    /// </summary>
    public int? Free { get; }

    /// <summary>The palette whose colors Glow changes: the lowest base palette of a draw that can Glow.</summary>
    public int BaseSlot { get; }

    /// <summary>The warnings the build reports when a draw can ask for Flash or Glow and blinks instead: one at each such draw.</summary>
    public IReadOnlyList<Diagnostic> Warnings { get; }

    /// <summary>
    /// The value a target that decided this before lowering gives a call of <paramref name="intrinsic"/>
    /// (<see cref="TargetIntrinsicResolver.SubstituteValues"/>): whether the effects show in colors of their own
    /// (<see cref="SdkSpriteEffectOperationKind.Palette"/>), and, where they do not, that the colors ask nothing of a frame
    /// wait (<see cref="SdkSpriteEffectOperationKind.Asked"/>); so a program whose Flash and Glow blink compiles none of
    /// the source that would write those colors. Null for any other operation.
    /// </summary>
    public int? Value(TargetIntrinsicDescriptor intrinsic) =>
        !SdkSpriteEffectOperations.TryClassify(intrinsic, out var kind) ? null
        : kind == SdkSpriteEffectOperationKind.Palette ? (Shows ? 1 : 0)
        : kind == SdkSpriteEffectOperationKind.Asked && !Shows ? 0
        : null;

    /// <summary>On a target whose sprites each select one of several palettes: the palette no draw leaves its pieces in.</summary>
    /// <param name="operations">The program's SDK operations.</param>
    /// <param name="capabilities">The target's.</param>
    /// <param name="targetName">The target's name, as the warning says it.</param>
    /// <param name="drawSpans">
    /// The calls of the draws whose effect the Portable2D analyzer found can be Flash or Glow, which a draw's
    /// <see cref="SpriteDraw.Span"/> names; empty when none can.
    /// </param>
    /// <param name="palettesOf">
    /// The sprite palettes the pieces of a sprite drawn at a palette slot show in, its base palette first, as the target
    /// places them; by default the slot the draw names.
    /// </param>
    public static SdkSpriteEffectPalette Of(
        IEnumerable<SpriteDraw> operations,
        Target2DCapabilities capabilities,
        string targetName,
        IReadOnlyList<SourceSpan> drawSpans,
        Func<string, int, IReadOnlyList<int>>? palettesOf = null)
    {
        var draws = operations.ToArray();
        var asking = drawSpans.ToHashSet();
        if (!draws.Any(draw => asking.Contains(draw.Span)))
        {
            return None;
        }

        var palettes = capabilities.SpritePaletteSlots;
        palettesOf ??= (_, slot) => [slot % palettes];
        var used = draws
            .SelectMany(draw => asking.Contains(draw.Span) ? Staying(draw.Effect, palettesOf(draw.SpriteId, draw.PaletteSlot)) : palettesOf(draw.SpriteId, draw.PaletteSlot))
            .ToHashSet();
        var free = Enumerable.Range(0, palettes).Where(slot => !used.Contains(slot)).Cast<int?>().FirstOrDefault();
        if (free is null)
        {
            return Blinking(targetName, capabilities, drawSpans,
                "the program's draws use every sprite palette, and Flash and Glow change the colors of a palette no draw uses. Leave one paletteSlot unused to show them.");
        }

        var glowing = draws.Where(draw => asking.Contains(draw.Span) && draw.Effect is SdkByteExpression.Variable or SdkByteExpression.Constant { Value: Glow }).ToArray();
        return new SdkSpriteEffectPalette(true, asking, free, glowing.Length == 0 ? 0 : glowing.Min(draw => palettesOf(draw.SpriteId, draw.PaletteSlot)[0]), []);
    }

    /// <summary>
    /// On a target whose sprites share one palette: the target gave the sprites drawn with Flash or Glow entries of
    /// their own, or says why it could not (<paramref name="blinksBecause"/>, a sentence or two after "because").
    /// </summary>
    /// <param name="operations">The program's SDK operations.</param>
    /// <param name="targetName">The target's name, as the warning says it.</param>
    /// <param name="drawSpans">As <see cref="Of"/> takes them.</param>
    /// <param name="blinksBecause">Why the target found no colors for them; null when it did.</param>
    public static SdkSpriteEffectPalette InOwnColors(
        IEnumerable<SpriteDraw> operations,
        string targetName,
        Target2DCapabilities capabilities,
        IReadOnlyList<SourceSpan> drawSpans,
        string? blinksBecause)
    {
        if (AskingSprites(operations, drawSpans).Count == 0)
        {
            return None;
        }

        return blinksBecause is null
            ? new SdkSpriteEffectPalette(true, drawSpans.ToHashSet(), null, 0, [])
            : Blinking(targetName, capabilities, drawSpans, blinksBecause);
    }

    /// <summary>The sprites of the draws among <paramref name="operations"/> that can ask for Flash or Glow: those <paramref name="drawSpans"/> names.</summary>
    public static IReadOnlySet<string> AskingSprites(IEnumerable<SpriteDraw> operations, IReadOnlyList<SourceSpan> drawSpans)
    {
        var asking = drawSpans.ToHashSet();
        return operations.Where(draw => asking.Contains(draw.Span)).Select(draw => draw.SpriteId).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Whether <paramref name="draw"/> may show Flash or Glow in colors of its own: the program shows them, and the
    /// analyzer found its effect can be one of them.
    /// </summary>
    public bool Asks(SpriteDraw draw) => Shows && asking.Contains(draw.Span);

    // The palettes the pieces of a draw that can ask with <paramref name="effect"/> may show in while they keep their
    // own: those that never take the free palette. A Flash moves every piece there, a Glow those of its base palette
    // (the first); an effect that comes at run time may be any.
    private static IEnumerable<int> Staying(SdkByteExpression? effect, IReadOnlyList<int> palettes) => effect switch
    {
        SdkByteExpression.Constant { Value: Flash } => [],
        SdkByteExpression.Constant { Value: Glow } => palettes.Skip(1),
        _ => palettes,
    };

    // The warning at each draw that can ask, which says why it blinks.
    private static SdkSpriteEffectPalette Blinking(string targetName, Target2DCapabilities capabilities, IReadOnlyList<SourceSpan> drawSpans, string because)
    {
        var message = $"Sprite effects: this sprite draw can ask for Effect.Flash or Effect.Glow, which the {targetName} draws as Effect.Blink "
            + $"(the sprite appears and disappears, 4 frames on and 4 off) because {because} Use Effect.Blink where you mean a blink"
            + (capabilities.ScreenFadeLevels == 0 ? "." : ", or Screen.Play(Effect.Flash, frames) to flash the whole screen.");
        return new SdkSpriteEffectPalette(false, new HashSet<SourceSpan>(), null, 0, [.. drawSpans.Select(span => Diagnostics.Warning(span, Portable2DDiagnosticCodes.SpriteEffectBlinks, message))]);
    }
}
