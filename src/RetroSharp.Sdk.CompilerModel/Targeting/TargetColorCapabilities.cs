namespace RetroSharp.Sdk.CompilerModel;

/// <summary>The color space a target's hardware palette entries are chosen from.</summary>
public enum TargetColorSpace
{
    /// <summary>Four fixed gray levels.</summary>
    Grayscale4,

    /// <summary>A fixed master palette of 64 indexed colors.</summary>
    Indexed64,

    /// <summary>Two bits per RGB channel (64 colors).</summary>
    Rgb222,

    /// <summary>Four bits per RGB channel (4096 colors).</summary>
    Rgb444,
    Rgb333,
}

/// <summary>
/// The color limits of a target's hardware. Portable palette declarations stay
/// <see cref="RetroSharp.Sdk.Portable2D.SdkLogicalPalette.ToneCount"/> logical tones on every target;
/// these values say how the target realizes them and how much color art may use.
/// </summary>
/// <param name="ColorsPerPalette">Entries in one hardware palette.</param>
/// <param name="BitsPerPixel">Bits each tile pixel uses to index its palette.</param>
/// <param name="ColorSpace">Where palette entries come from.</param>
/// <param name="SpriteTransparentIndex">The palette index sprite pixels use for transparency.</param>
/// <param name="SpritesShareBackgroundPalettes">
/// True when sprites draw from a palette that background tiles can also use.
/// </param>
/// <param name="MaxPaletteSlotsPerSprite">The logical sprite palette slots one sprite asset may span.</param>
/// <param name="BackgroundPalettes">Hardware palettes background tiles can select.</param>
/// <param name="SpritePalettes">
/// Hardware palettes sprites can select. When sprites share background palettes, these are the last
/// <paramref name="SpritePalettes"/> of the background palettes.
/// </param>
/// <param name="BackgroundPalettesShareFirstColor">
/// True when every background palette shows one common color at entry 0.
/// </param>
public sealed record TargetColorCapabilities(
    int ColorsPerPalette,
    int BitsPerPixel,
    TargetColorSpace ColorSpace,
    int SpriteTransparentIndex,
    bool SpritesShareBackgroundPalettes,
    int MaxPaletteSlotsPerSprite,
    int BackgroundPalettes,
    int SpritePalettes,
    bool BackgroundPalettesShareFirstColor);
