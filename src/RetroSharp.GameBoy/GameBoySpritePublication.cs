namespace RetroSharp.GameBoy;

/// <summary>
/// The Game Boy's sprite publication (#1684): the OAM DMA of the <c>$C200</c> shadow in the vertical blank, then the
/// scroll of a program that keeps it in its shadow, so the background and the sprites the loop drew move on the same
/// frame (#1183, #1566). Portable2D's sprite draws take the shadow's entries as they run and end the sprites' period
/// before the wait for the vertical blank (<see cref="RetroSharp.Sdk.MachineCallLoweringExtension{TContext}.EmitFrameWaitPreparation"/>), so the
/// DMA shows only the sprites drawn since the last publication. The vertical blank keeps only the DMA and the scroll:
/// the animated patterns, the drained tile changes and the packed camera's edge that follow them need the rest.
/// </summary>
internal static class GameBoySpritePublication
{
    /// <summary>
    /// A frame wait's publication, which follows its wait for the vertical blank: the sprites with the scroll, or the
    /// scroll alone in a program without sprites.
    /// </summary>
    internal static void EmitPublish(GbBuilder builder, bool usesShadowOam, bool publishesScrollShadow)
    {
        if (usesShadowOam)
        {
            GameBoyRomBuilder.EmitPublishShadowOam(builder);
        }

        if (publishesScrollShadow)
        {
            GameBoyRomBuilder.EmitPublishScrollShadow(builder);
        }
    }
}
