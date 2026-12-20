namespace RetroSharp.Sdk.Plugin;

/// <summary>
/// A plugin hook's error about the author's code or assets that has no range of its own: the host reports it at what it
/// is processing when it calls the hook (the resource factory call, the intrinsic call, or the file of the asset an
/// importer imports).
/// </summary>
public sealed class SdkPluginAuthorException(string message) : InvalidOperationException(message);
