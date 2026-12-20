namespace RetroSharp.Sdk.Plugin;

/// <summary>
/// A plugin broke the plugin API's contract or an invariant of its own: a malformed registration, an operand shape its
/// validator should have rejected, a stage that ignored the host's rules. No game code reaches it; the host presents it
/// as an internal compiler error naming the plugin.
/// </summary>
public sealed class SdkPluginContractException(string message) : InvalidOperationException(message);
