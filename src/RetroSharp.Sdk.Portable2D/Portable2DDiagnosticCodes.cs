namespace RetroSharp.Sdk.Portable2D;

/// <summary>
/// The codes of the diagnostics only Portable2D's frontend reports, with the numbers they had in the compiler's registry
/// (<see cref="RetroSharp.Core.DiagnosticCodes"/>), which keeps the codes the host's generic readers report too.
/// </summary>
public static class Portable2DDiagnosticCodes
{
    // Its collectors and static setup.
    public const string SdkDrawPasses = "RS1603";
    public const string SdkCallOutsideSetup = "RS1604";
    public const string SdkDeclarationForm = "RS1605";

    // Its warnings.
    public const string RuntimeTilemapFill = "RS2002";
    public const string SpriteEffectBlinks = "RS2003";
    public const string TextClipped = "RS2011";
    public const string TextOverFrames = "RS2012";
    public const string HudRowFlickers = "RS2013";
    public const string TextScrolled = "RS2014";
}
