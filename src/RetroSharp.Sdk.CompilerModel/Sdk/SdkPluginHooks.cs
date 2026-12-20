using RetroSharp.Core;
using RetroSharp.Sdk.Plugin;

namespace RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The host's one point for calling a plugin hook on the node it is processing: an author error the hook raises
/// (<see cref="SdkPluginAuthorException"/>) is reported at that node's span. A contract the plugin broke
/// (<see cref="SdkPluginContractException"/>) is an internal compiler error naming the plugin. Nothing else is caught.
/// </summary>
public static class SdkPluginHooks
{
    /// <summary>Calls a hook of the plugin with this id on the node at <paramref name="span"/>.</summary>
    public static T At<T>(SourceSpan span, string pluginId, Func<T> hook) => At(span, DiagnosticCodes.PluginSourceError, Named(pluginId), hook);

    /// <summary>
    /// Calls a hook of <paramref name="who"/> on what lies at <paramref name="span"/>, such as an asset's file: an author
    /// error it raises is a <paramref name="code"/> error there.
    /// </summary>
    public static T At<T>(SourceSpan span, string code, string who, Func<T> hook)
    {
        try
        {
            return Contract(who, hook);
        }
        catch (SdkPluginAuthorException error)
        {
            throw Diagnostics.Error(span, code, error.Message);
        }
    }

    /// <summary>How a contract error names the plugin with this id.</summary>
    public static string Named(string pluginId) => $"SDK plugin '{pluginId}'";

    /// <summary>Calls a hook of <paramref name="who"/> (a description of the plugin, its analyzer or its entry point), presenting a contract it broke as an internal compiler error naming it.</summary>
    public static T Contract<T>(string who, Func<T> hook)
    {
        try
        {
            return hook();
        }
        catch (SdkPluginContractException error)
        {
            throw new InternalCompilerError($"{who} broke the plugin API's contract: {error.Message}");
        }
    }

    public static void Contract(string who, Action hook) => Contract(who, () =>
    {
        hook();
        return 0;
    });

    public static void At(SourceSpan span, string pluginId, Action hook) => At(span, pluginId, () =>
    {
        hook();
        return 0;
    });
}
