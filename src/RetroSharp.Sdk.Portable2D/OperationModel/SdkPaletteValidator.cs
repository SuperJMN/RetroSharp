namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;

public static class SdkPaletteValidator
{
    /// <summary>Checks a palette declaration against the target; its errors are on <paramref name="at"/>, the declaration.</summary>
    public static void Validate(Target2DCapabilities capabilities, PaletteKind kind, int slot, int colorCount, SourceSpan at)
    {
        if (colorCount != SdkLogicalPalette.ToneCount)
        {
            throw Diagnostics.Error(at, DiagnosticCodes.SdkArgumentForm,
                $"palette declarations must contain exactly {SdkLogicalPalette.ToneCount} colors, got {colorCount}.");
        }

        if (capabilities.Color.ColorsPerPalette < SdkLogicalPalette.ToneCount)
        {
            throw Diagnostics.Error(at, DiagnosticCodes.SdkOperationTarget,
                $"Target '{capabilities.Name}' palettes hold {capabilities.Color.ColorsPerPalette} colors, fewer than the {SdkLogicalPalette.ToneCount} logical tones of a palette declaration.");
        }

        var maxSlot = kind switch
        {
            PaletteKind.Background => capabilities.BackgroundPaletteSlots - 1,
            PaletteKind.Sprite => capabilities.SpritePaletteSlots - 1,
            _ => throw new InternalCompilerError($"Unsupported palette kind '{kind}'."),
        };

        if (slot < 0 || slot > maxSlot)
        {
            throw Diagnostics.Error(at, DiagnosticCodes.SdkArgumentOutOfRange,
                $"Target '{capabilities.Name}' supports {PaletteName(kind)} palette slots 0..{maxSlot}, but palette slot {slot} was requested. Choose a supported slot or remove the palette override.");
        }
    }

    private static string PaletteName(PaletteKind kind)
    {
        return kind switch
        {
            PaletteKind.Background => "background",
            PaletteKind.Sprite => "sprite",
            _ => throw new InternalCompilerError($"Unsupported palette kind '{kind}'."),
        };
    }
}
