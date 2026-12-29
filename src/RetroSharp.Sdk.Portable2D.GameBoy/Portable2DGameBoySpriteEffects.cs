namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Portable2D's sprite Flash and Glow on the Game Boy (#2403, #4907): a draw that asks for one draws in the object
/// palette no draw uses (<see cref="SdkSpriteEffectPalette.Free"/>). SDK source (portable2d_sprite_effect_step) picks
/// the level that palette shows each frame and writes its colors through the screen effect (__rs_screen.Write, #4954),
/// so they show at the screen's level; this class keeps what the draws ask and names the palettes' entries.
/// </summary>
internal sealed class Portable2DGameBoySpriteEffects(GameBoyLoweringContext context, Portable2DGameBoyRam ram)
{
    // The OAM attribute bit of the second object palette.
    internal const byte PaletteAttribute = 0x10;

    private Portable2DGameBoySpritePatterns Patterns => Portable2DGameBoySpritePatterns.Of(context.Video.Sprites.Patterns);

    private SdkSpriteEffectPalette Palette => Patterns.EffectPalette;

    private IZ80FamilyCodeBuilder Builder => context.Builder;

    private Portable2DGameBoyRam.SpriteEffectBlock Recolor => ram.SpriteEffect.Required();

    // The free palette's OAM attribute bit.
    private byte Attribute => Palette.Free == 1 ? PaletteAttribute : (byte)0;

    /// <summary>
    /// The object palette of a draw that asks for Flash or Glow, before the draw reads its operands, so its effect may be
    /// any expression: the free palette for a Flash or a Glow, which ask the next frame wait for their level (#4636), else
    /// its own.
    /// </summary>
    internal void EmitAskedPalette(SpriteDraw draw)
    {
        if (!Palette.Asks(draw))
        {
            return;
        }

        var ask = Builder.CreateLabel("sprite_effect_ask");
        var store = Builder.CreateLabel("sprite_effect_palette");
        var notFlash = Builder.CreateLabel("sprite_effect_not_flash");
        context.Expressions.EmitByteExpressionToA(draw.Effect!);
        Builder.CompareImmediate(SdkSpriteEffectPalette.Flash);
        Builder.JumpRelative(0x20, notFlash); // JR NZ
        Builder.LoadA(Recolor.Asked);
        Builder.OrImmediate(SdkSpriteEffectPalette.AskedFlash);
        Builder.JumpRelative(0x18, ask); // JR
        Builder.Label(notFlash);
        Builder.CompareImmediate(SdkSpriteEffectPalette.Glow);
        Builder.LoadAImmediate(OwnPalette(draw));
        Builder.JumpRelative(0x20, store); // JR NZ
        Builder.LoadA(Recolor.Asked);
        Builder.OrImmediate(SdkSpriteEffectPalette.AskedGlow);
        Builder.Label(ask);
        Builder.StoreA(Recolor.Asked);
        Builder.LoadAImmediate(Attribute);
        Builder.Label(store);
        Builder.StoreA(ram.SpriteDraw.Required().DrawPalette);
    }

    /// <summary>The object palette of any other draw, which every piece adds to its flip bits: its own.</summary>
    internal void EmitOwnPalette(SpriteDraw draw)
    {
        if (!Palette.Asks(draw))
        {
            Builder.LoadAImmediate(OwnPalette(draw));
            Builder.StoreA(ram.SpriteDraw.Required().DrawPalette);
        }
    }

    // None for a sprite of two layers, whose pieces carry the palette of theirs.
    private byte OwnPalette(SpriteDraw draw) =>
        Patterns.Assets[draw.SpriteId].LayerTones.Count == 1 && (draw.PaletteSlot & 1) != 0 ? PaletteAttribute : (byte)0;

    /// <summary>
    /// The SpriteEffectShowLevel operation: what the palette asks of the next frame wait becomes whether this level is
    /// not 0, so the wait after the last asking frame gives the palette back its colors.
    /// </summary>
    internal void EmitShowLevel(SdkByteExpression level)
    {
        if (Palette.Free is null)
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

    /// <summary>The SpriteEffectPalette operation: whether a draw asks for Flash or Glow, so the program has a free palette.</summary>
    internal void EmitHasPalette() => Builder.LoadAImmediate(Palette.Free is null ? (byte)0 : (byte)1);

    /// <summary>
    /// The SpriteEffectAsked operation: what the draws asked of the next frame wait; nothing without a free palette, whose program
    /// reserves no recolor RAM.
    /// </summary>
    internal void EmitReadAsked()
    {
        if (Palette.Free is null)
        {
            Builder.LoadAImmediate(0);
            return;
        }

        Builder.LoadA(Recolor.Asked);
    }

    /// <summary>The SpriteEffectEntry operation: the palette entry (vblank_palette_write's: 1 for OBP0, 2 for OBP1) of the free palette.</summary>
    internal void EmitEntry() => Builder.LoadAImmediate((byte)(1 + (Palette.Free ?? 0)));

    /// <summary>The SpriteEffectBaseEntry operation: the palette entry of the object palette whose colors a Glow lightens.</summary>
    internal void EmitBaseEntry() => Builder.LoadAImmediate((byte)(1 + Palette.BaseSlot));
}
