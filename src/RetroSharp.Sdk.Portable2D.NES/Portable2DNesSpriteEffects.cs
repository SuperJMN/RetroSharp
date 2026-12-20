namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// Portable2D's NES sprite Flash and Glow (#2404), the twin of the Game Boy's (#2403): a draw that asks for one draws in
/// the sprite palette no piece that keeps its own shows in (<see cref="SdkSpriteEffectPalette.Free"/>), so the other
/// sprites keep their colors.
/// Glow lightens the colors of <see cref="SdkSpriteEffectPalette.BaseSlot"/> by 0, 1 and 2 luminance rows, Flash is
/// white; which of them a frame shows, and the colors themselves, are SDK source's (portable2d_sprite_effect_step), which
/// writes them through vblank_palette_write at the screen effect's level (#4956). The target recolors the draws and
/// names the palettes' entries.
/// </summary>
internal sealed class Portable2DNesSpriteEffects
{
    private const string RecolorLabel = "nes_sprite_effect_recolor";

    private readonly NesLoweringContext context;
    private readonly Portable2DNesRam ram;
    private readonly INesCodeBuilder builder;
    private bool recolorReferenced;

    internal Portable2DNesSpriteEffects(NesLoweringContext context, Portable2DNesRam ram)
    {
        this.context = context ?? throw new ArgumentNullException(nameof(context));
        this.ram = ram ?? throw new ArgumentNullException(nameof(ram));
        builder = context.Builder;
    }

    private SdkSpriteEffectPalette Effects => Portable2DNesSpritePatterns.Of(context.Video.Sprites.Patterns).Effects;

    private Portable2DNesRam.SpriteEffectBlock Recolor => ram.SpriteEffect.Required();

    /// <summary>
    /// Before a draw that asks for Flash or Glow reads its operands, so its effect may be any expression: whether the draw
    /// shows in the free palette.
    /// </summary>
    internal void EmitBeforeDraw(SpriteDraw draw)
    {
        if (!Effects.Asks(draw))
        {
            return;
        }

        var store = builder.CreateLabel("nes_sprite_effect_store");
        context.Expressions.EmitExpressionToA(draw.Effect!);
        builder.CompareImmediate(SdkSpriteEffectPalette.Flash);
        builder.BranchRelative(0xF0, store); // BEQ: A is Flash
        builder.CompareImmediate(SdkSpriteEffectPalette.Glow);
        builder.BranchRelative(0xF0, store); // BEQ: A is Glow
        builder.LoadAImmediate(0);
        builder.Label(store);
        builder.StoreAAbsolute(Recolor.DrawEffect);
    }

    /// <summary>
    /// After such a draw stored its pieces, the call of <see cref="EmitRecolorRoutine"/> over them, with the draw's placed
    /// base palette, from the attributes of the first (the pass's band's in a counted loop, whose offset Y still holds)
    /// and as many as the widest frame takes, so a frame-local draw's hidden slots take it too, unseen: 9 bytes, 12 in a
    /// counted loop.
    /// </summary>
    internal void EmitAfterDraw(SpriteDraw draw, SpriteDrawPlan plan, int baseSlot)
    {
        if (!Effects.Asks(draw) || plan.Pieces == 0)
        {
            return;
        }

        var attributes = (plan.FirstSprite * 4) + 2;
        if (draw.Band is null)
        {
            builder.LoadXImmediate(attributes);
        }
        else
        {
            builder.TransferYToA();
            builder.ClearCarry();
            builder.AddImmediate(attributes);
            builder.TransferAToX();
        }

        builder.LoadYImmediate(plan.Pieces);
        builder.LoadAImmediate(baseSlot & 0x03);
        builder.CallSubroutine(RecolorLabel);
        recolorReferenced = true;
    }

    /// <summary>
    /// The SpriteEffectShowLevel operation: what the palette asks of the next frame wait becomes whether the level is not
    /// 0, so the wait after the last asking frame gives the palette back its colors (#4636); SDK source writes the colors.
    /// </summary>
    internal void EmitShowLevel(SdkByteExpression level)
    {
        if (Effects.Free is null)
        {
            return;
        }

        var asked = builder.CreateLabel("nes_sprite_effect_asked");
        context.Expressions.EmitExpressionToA(level);
        builder.BranchRelative(0xF0, asked); // BEQ: level 0 asks nothing, and A is 0
        builder.LoadAImmediate(SdkSpriteEffectPalette.AskedShown);
        builder.Label(asked);
        builder.StoreAAbsolute(Recolor.Asked);
    }

    /// <summary>
    /// The SpriteEffectAsked operation: A = what the free palette asks of the next frame wait. A program without a free
    /// palette has its calls replaced by 0 before lowering (SdkSpriteEffectPalette.Value).
    /// </summary>
    internal void EmitReadAsked() => builder.LoadAAbsolute(Recolor.Asked);

    /// <summary>
    /// The SpriteEffectEntry operation: the palette entry (vblank_palette_write's) of the free palette's first color, the
    /// one after its backdrop mirror.
    /// </summary>
    internal void EmitEntry() => builder.LoadAImmediate(FirstColor(Effects.Free ?? 0));

    /// <summary>The SpriteEffectBaseEntry operation: the palette entry of the first color of the sprite palette a Glow lightens.</summary>
    internal void EmitBaseEntry() => builder.LoadAImmediate(FirstColor(Effects.BaseSlot));

    /// <summary>The draws' recolor routine, when a draw calls it.</summary>
    internal void EmitRoutines()
    {
        if (recolorReferenced)
        {
            EmitRecolorRoutine();
        }
    }

    // The palette entry of sprite palette slot's first color: the sprite palettes start at entry 16, four entries each.
    private static int FirstColor(int slot) => 16 + (slot * 4) + 1;

    // While the draw shows Flash or Glow, it asks the next frame wait for its level (#4636), and Y pieces from the
    // attributes at OAM + X take the free palette: under Flash every one, under Glow those in the draw's base palette,
    // which A holds, so the layers a sprite's art shows in palettes above its base keep their colors
    // (SdkSpriteEffectPalette.Free is none of those). A Glow sprite of another base than BaseSlot glows in BaseSlot's
    // colors too. Clobbers A, X and Y.
    private void EmitRecolorRoutine()
    {
        var free = Effects.Free!.Value;
        var piece = builder.CreateLabel("nes_sprite_effect_piece");
        var recolor = builder.CreateLabel("nes_sprite_effect_recolor_piece");
        var next = builder.CreateLabel("nes_sprite_effect_next_piece");
        var done = builder.CreateLabel("nes_sprite_effect_recolored");
        var oam = NesLoweringMemory.Sprite.OamShadow;
        var flash = builder.CreateLabel("nes_sprite_effect_asks_flash");
        builder.Label(RecolorLabel);
        builder.StoreAAbsolute(Recolor.DrawBase);
        builder.LoadAAbsolute(Recolor.DrawEffect);
        builder.BranchRelative(0xF0, done); // BEQ
        builder.ShiftRightA(); // carry: Glow (3), else Flash (2)
        builder.LoadAImmediate(SdkSpriteEffectPalette.AskedFlash);
        builder.BranchRelative(0x90, flash); // BCC
        builder.LoadAImmediate(SdkSpriteEffectPalette.AskedGlow);
        builder.Label(flash);
        builder.OrAbsolute(Recolor.Asked);
        builder.StoreAAbsolute(Recolor.Asked);
        builder.Label(piece);
        builder.LoadAAbsolute(Recolor.DrawEffect);
        builder.CompareImmediate(SdkSpriteEffectPalette.Glow);
        builder.BranchRelative(0xD0, recolor); // BNE: Flash
        builder.LoadAAbsoluteX(oam);
        builder.XorAbsolute(Recolor.DrawBase);
        builder.AndImmediate(0x03);
        builder.BranchRelative(0xD0, next); // BNE: another palette
        builder.Label(recolor);
        builder.LoadAAbsoluteX(oam);
        if (free != 3)
        {
            builder.AndImmediate(0xFC);
        }

        if (free != 0)
        {
            builder.OrImmediate(free);
        }

        builder.StoreAAbsoluteX(oam);
        builder.Label(next);
        for (var step = 0; step < 4; step++)
        {
            builder.IncrementX();
        }

        builder.DecrementY();
        builder.BranchRelative(0xD0, piece); // BNE
        builder.Label(done);
        builder.Return();
    }
}
