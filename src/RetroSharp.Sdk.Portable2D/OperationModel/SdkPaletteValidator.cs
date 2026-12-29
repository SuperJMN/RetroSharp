namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

public static class SdkPaletteValidator
{
    /// <summary>Checks a palette declaration against the target; its errors are on <paramref name="at"/>, the declaration.</summary>
    public static void Validate(Target2DCapabilities capabilities, PaletteKind kind, int slot, int colorCount, SourceSpan at, string targetName, string invocationName)
    {
        if (colorCount != SdkLogicalPalette.ToneCount)
        {
            throw Diagnostics.Error(at, DiagnosticCodes.SdkArgumentForm,
                $"palette declarations must contain exactly {SdkLogicalPalette.ToneCount} colors, got {colorCount}.");
        }

        if (capabilities.Color.ColorsPerPalette < SdkLogicalPalette.ToneCount)
        {
            throw Diagnostics.Error(at, DiagnosticCodes.SdkOperationTarget,
                $"{targetName} palettes hold {capabilities.Color.ColorsPerPalette} colors, fewer than the {SdkLogicalPalette.ToneCount} logical tones of a palette declaration.");
        }

        var maxSlot = kind switch
        {
            PaletteKind.Background => capabilities.BackgroundPaletteSlots - 1,
            PaletteKind.Sprite => capabilities.SpritePaletteSlots - 1,
            _ => throw new InternalCompilerError($"Unsupported palette kind '{kind}'."),
        };

        SdkArgumentRange.Checked(slot, 0, Math.Min(byte.MaxValue, maxSlot), $"{invocationName} argument 1", at, targetName, maxSlot == 0 ? "0" : null);
    }
}
