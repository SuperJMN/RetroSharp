namespace RetroSharp.Sdk.Plugins.Portable2D;

using RetroSharp.Sdk.Plugin;

/// <summary>Exposes the Portable2D input descriptor to a trusted explicit plugin host.</summary>
public sealed class Portable2DPluginEntryPoint : ISdkPluginEntryPoint
{
    /// <inheritdoc />
    public SdkPluginDescriptor CreateDescriptor() => Portable2DPlugin.Create();
}
