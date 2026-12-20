namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Portable2D's sprite Flash and Glow on the Master System and the Game Gear (#4637, #4918), whose sprites share one
/// palette: a draw that asks for one shows its sprite's copy whose pixels use the sprite palette entries of
/// <see cref="MasterSystemSpriteEffectColors.Entries"/>, which only those copies show, so the effect changes those
/// entries alone. SDK source (portable2d_sprite_effect_step) picks the level each frame shows and writes those entries'
/// colors through the screen effect (__rs_screen.Lighten, #4955), so they show at the screen's level; this class keeps
/// what the draws ask and names the entries.
/// </summary>
internal sealed class Portable2DMasterSystemSpriteEffects(
    MasterSystemLoweringContext context,
    Portable2DMasterSystemRam ram,
    Portable2DMasterSystemSpritePatterns sprites)
{
    private Portable2DMasterSystemRam.SpriteEffectBlock Recolor => ram.SpriteEffect.Required();

    private IZ80FamilyCodeBuilder Builder => context.Builder;

    private bool Shows => ShowsIn(sprites.EffectPalette, sprites.Effects.Entries);

    /// <summary>Whether a program whose sprite effects are <paramref name="palette"/> and <paramref name="entries"/> shows Flash or Glow, and so keeps their RAM.</summary>
    internal static bool ShowsIn(SdkSpriteEffectPalette palette, IReadOnlyList<int> entries) =>
        palette.Shows && entries.Count != 0;

    /// <summary>The flag a draw that may show its sprite's copy sets before its operands; null for any other draw.</summary>
    internal ushort? RecoloredFlag(SpriteDraw draw) =>
        Shows && sprites.EffectPalette.Asks(draw) ? Recolor.Recolored : null;

    /// <summary>
    /// Before a draw that may ask for Flash or Glow reads its operands, so its effect may be any expression: whether it
    /// shows its sprite's copy, and, when it does, what it asks of the next frame wait (#4636).
    /// </summary>
    internal void EmitBeforeOperands(SpriteDraw draw)
    {
        if (RecoloredFlag(draw) is null)
        {
            return;
        }

        var ask = Builder.CreateLabel("sprite_effect_ask");
        var store = Builder.CreateLabel("sprite_effect_shown");
        var notFlash = Builder.CreateLabel("sprite_effect_not_flash");
        context.Expressions.EmitByteExpressionToA(draw.Effect!);
        Builder.CompareImmediate(SdkSpriteEffectPalette.Flash);
        Builder.JumpRelative(0x20, notFlash); // JR NZ
        Builder.LoadA(Recolor.Asked);
        Builder.OrImmediate(SdkSpriteEffectPalette.AskedFlash);
        Builder.JumpRelative(0x18, ask); // JR
        Builder.Label(notFlash);
        Builder.CompareImmediate(SdkSpriteEffectPalette.Glow);
        Builder.LoadAImmediate(0);
        Builder.JumpRelative(0x20, store); // JR NZ: the sprite's own tiles
        Builder.LoadA(Recolor.Asked);
        Builder.OrImmediate(SdkSpriteEffectPalette.AskedGlow);
        Builder.Label(ask);
        Builder.StoreA(Recolor.Asked);
        Builder.LoadAImmediate(1);
        Builder.Label(store);
        Builder.StoreA(Recolor.Recolored);
    }

    /// <summary>The SpriteEffectPalette operation: A = whether the effects show in their own colors.</summary>
    internal void EmitHasPalette() => Builder.LoadAImmediate(Shows ? 1 : 0);

    /// <summary>
    /// The SpriteEffectAsked operation: A = what the effects ask of the next frame wait; nothing in a program whose effects do not
    /// show, which reserves no recolor RAM.
    /// </summary>
    internal void EmitReadAsked()
    {
        if (!Shows)
        {
            Builder.LoadAImmediate(0);
            return;
        }

        Builder.LoadA(Recolor.Asked);
    }

    /// <summary>
    /// The SpriteEffectShowLevel operation: what the effects ask of the next frame wait becomes whether this level is not
    /// 0, so the wait after the last asking frame gives the entries back their colors (#4636).
    /// </summary>
    internal void EmitShowLevel(SdkByteExpression level)
    {
        if (!Shows)
        {
            return;
        }

        var asked = Builder.CreateLabel("sprite_effect_asked");
        context.Expressions.EmitByteExpressionToA(level);
        Builder.OrAFromA();
        Builder.JumpRelative(0x28, asked); // JR Z: level 0 asks nothing
        Builder.LoadAImmediate(SdkSpriteEffectPalette.AskedShown);
        Builder.Label(asked);
        Builder.StoreA(Recolor.Asked);
    }

    /// <summary>
    /// The SpriteEffectEntries operation: HL = the sprite palette entries the effects show in, bit e for entry e; none in
    /// a program whose effects do not show.
    /// </summary>
    internal void EmitEntries() =>
        Builder.LoadHl((ushort)(Shows ? sprites.Effects.Entries.Aggregate(0, (mask, entry) => mask | (1 << entry)) : 0));
}
