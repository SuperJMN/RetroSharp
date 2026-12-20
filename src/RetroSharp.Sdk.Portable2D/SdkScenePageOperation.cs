namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Language.Frontend;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The operation behind <c>Scene.Cover</c> (#3705), <c>RetroSharp.Portable2D.ScenePage(state, row)</c>, whose two operands
/// the declaration in <c>scene.rcs</c> describes: the page that stands in for the scene's background from the next frame
/// boundary on, and where the run-time prints land.
/// </summary>
public static class SdkScenePageOperation
{
    /// <summary>Whether <paramref name="descriptor"/> is the operation's.</summary>
    public static bool Is(TargetIntrinsicDescriptor descriptor) =>
        descriptor.IsPluginOperation && descriptor.PluginOperation.OperationId == Portable2DIds.ScenePageOperationId;

    /// <summary>Whether <paramref name="function"/> declares the operation.</summary>
    internal static bool IsDeclaredBy(FunctionSyntax function) =>
        function.IsExtern && TargetAttributeReader.StringArgument(function, "intrinsic") == Portable2DIds.ScenePageOperationId;
}
