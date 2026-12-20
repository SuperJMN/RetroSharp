namespace RetroSharp.Sdk.Plugin;

/// <summary>
/// Minimal host-facing entry point for an SDK plugin assembly.
/// </summary>
/// <remarks>
/// Implementations are instantiated by a trusted compiler host and must expose a public
/// parameterless constructor. The returned descriptor is the entire plugin contract; the entry
/// point does not receive compiler, parser, target, file-system, or command-line services.
/// </remarks>
public interface ISdkPluginEntryPoint
{
    SdkPluginDescriptor CreateDescriptor();
}
