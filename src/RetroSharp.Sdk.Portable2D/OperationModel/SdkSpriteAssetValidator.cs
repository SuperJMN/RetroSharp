namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

public static class SdkSpriteAssetValidator
{
    /// <summary>Rejects a sprite asset that spans more palette slots than the target allows.</summary>
    public static void ValidatePaletteSlots(Target2DCapabilities capabilities, string displayName, int maxPaletteSlots, SourceSpan span)
    {
        var limit = capabilities.Color.MaxPaletteSlotsPerSprite;
        if (maxPaletteSlots >= 1 && maxPaletteSlots <= limit)
        {
            return;
        }

        var allowed = limit switch
        {
            1 => "1",
            2 => "1 or 2",
            _ => $"1 to {limit}",
        };
        throw Diagnostics.Error(span, DiagnosticCodes.ResourceFactoryArguments,
            $"Sprite asset '{displayName}' maxPaletteSlots must be {allowed}; got {maxPaletteSlots}.");
    }
}
