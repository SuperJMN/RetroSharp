namespace RetroSharp.Sdk.Plugins.Platformer2D;

using RetroSharp.Sdk.Plugin;

/// <summary>
/// Exposes the Platformer2D descriptor to a trusted host that explicitly loads this assembly.
/// </summary>
public sealed class Platformer2DPluginEntryPoint : ISdkPluginEntryPoint
{
    /// <inheritdoc />
    public SdkPluginDescriptor CreateDescriptor() => Platformer2DPlugin.Create();
}
