namespace RetroSharp.Sdk.Plugins.AI;

using RetroSharp.Sdk.Plugin;

public sealed class AIPluginEntryPoint : ISdkPluginEntryPoint
{
    public SdkPluginDescriptor CreateDescriptor() => AIPlugin.Create();
}
