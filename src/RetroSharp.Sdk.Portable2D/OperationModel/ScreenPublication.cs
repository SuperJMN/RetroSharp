namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Sdk.Plugin;

/// <summary>
/// The names under which a target's lowering of Portable2D publishes what a tool needs to rebuild its screen from the
/// console's memory (<see cref="SdkPluginLinkedOutput.LibraryStorage"/>, #4459), each a
/// <see cref="SdkPluginLinkedStorage.Struct"/> whose fields each target documents: the Game Boy's, the Master
/// System's and the NES's screen publications.
/// </summary>
public static class ScreenPublication
{
    /// <summary>The camera's place in the scene: the scene's pixel the screen's top-left pixel shows.</summary>
    public const string CameraName = "Screen.Camera";

    /// <summary>The page a program that covers its scene shows, and the band of rows it shows over.</summary>
    public const string PageBandName = "Screen.PageBand";
}
