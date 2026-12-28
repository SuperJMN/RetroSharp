namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The Portable2D operations of sprite Flash and Glow in colors of their own (<see cref="SdkSpriteEffectPalette"/>),
/// classified once from Portable2D's plugin operation IDs.
/// </summary>
public enum SdkSpriteEffectOperationKind
{
    /// <summary>Whether the program's Flash and Glow show in colors of their own: a constant of the build.</summary>
    Palette,

    /// <summary>What those colors ask of the next frame wait, as the bits of SdkSpriteEffectPalette's Asked constants.</summary>
    Asked,

    /// <summary>The level those colors show from the next frame boundary, 0 to 2 lightened or 3 white.</summary>
    ShowLevel,

    /// <summary>The palette entry (vblank_palette_write's) of the colors the effects show in.</summary>
    Entry,

    /// <summary>The palette entry of the colors a Glow lightens: the sprite palette of the draws that can glow.</summary>
    BaseEntry,

    /// <summary>
    /// The sprite palette entries the effects show in where they are the entries whose colors they lighten (the Master
    /// System's and the Game Gear's), bit e for entry e.
    /// </summary>
    Entries,
}

/// <summary>Single classification table for Portable2D's sprite effect plugin operations.</summary>
public static class SdkSpriteEffectOperations
{
    internal static bool SupportsPalette(TargetIntrinsicCatalog target) =>
        target.TryResolve(Portable2DIds.SpriteEffectPaletteOperationId, out _);

    public static bool TryClassify(TargetIntrinsicDescriptor descriptor, out SdkSpriteEffectOperationKind kind)
    {
        if (!descriptor.IsPluginOperation)
        {
            kind = default;
            return false;
        }

        switch (descriptor.PluginOperation.OperationId)
        {
            case Portable2DIds.SpriteEffectPaletteOperationId:
                kind = SdkSpriteEffectOperationKind.Palette;
                return true;
            case Portable2DIds.SpriteEffectAskedOperationId:
                kind = SdkSpriteEffectOperationKind.Asked;
                return true;
            case Portable2DIds.SpriteEffectShowLevelOperationId:
                kind = SdkSpriteEffectOperationKind.ShowLevel;
                return true;
            case Portable2DIds.SpriteEffectEntryOperationId:
                kind = SdkSpriteEffectOperationKind.Entry;
                return true;
            case Portable2DIds.SpriteEffectBaseEntryOperationId:
                kind = SdkSpriteEffectOperationKind.BaseEntry;
                return true;
            case Portable2DIds.SpriteEffectEntriesOperationId:
                kind = SdkSpriteEffectOperationKind.Entries;
                return true;
            default:
                kind = default;
                return false;
        }
    }
}
