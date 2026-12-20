namespace RetroSharp.Sdk.Portable2D;

/// <summary>
/// The portable palette contract (ADR 0005): a palette declaration names
/// <see cref="ToneCount"/> logical tones, darkest last, on every target. Hardware palettes may hold
/// more colors; each target projects the logical tones onto them.
/// </summary>
public static class SdkLogicalPalette
{
    public const int ToneCount = 4;
}
