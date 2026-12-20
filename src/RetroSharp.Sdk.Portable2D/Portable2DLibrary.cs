namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Sdk.CompilerModel;

/// <summary>Canonical identity of the Portable2D library shared by its lowering assemblies and host wiring.</summary>
public static class Portable2DLibrary
{
    public const string PluginId = "RetroSharp.Portable2D";

    /// <summary>True when <paramref name="plugins"/> contains the Portable2D plugin.</summary>
    public static bool IsActiveIn(SdkPluginRegistry? plugins) =>
        plugins is not null && plugins.TryResolve(PluginId, out _);
}
