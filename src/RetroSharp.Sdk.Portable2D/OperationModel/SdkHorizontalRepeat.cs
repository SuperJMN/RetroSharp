namespace RetroSharp.Sdk.Portable2D;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D.Tiled;

/// <summary>
/// Target-neutral rules of <c>Scene.RepeatHorizontally</c>: a scene that declares it repeats every width columns, so the
/// camera X runs past its last column, or left of its first, without end. A scene that does not declare it shows once,
/// with the blank tile beside it (<see cref="SdkCameraStreamingFeatures.RepeatsHorizontally"/>).
/// </summary>
public static class SdkHorizontalRepeat
{
    /// <summary>The source spelling of the unnamed-scene declaration.</summary>
    public const string Declaration = "Scene.RepeatHorizontally()";

    /// <summary>
    /// Refuses what a declaration cannot do, at the call that asks for it: omitting the scene in a program that declares
    /// <c>SceneAsset</c>s, declaring the same scene twice, and repeating a scene narrower than the target's screen,
    /// which every target shows once (#3330, #3522, #3523, #4016).
    /// </summary>
    /// <param name="declarations">The program's declarations, in walk order.</param>
    /// <param name="scenes">The program's scenes (<see cref="SdkStaticSetupPlan.SceneShapes"/>).</param>
    /// <param name="declaredWorlds">The program's declared <c>SceneAsset</c>s, in declaration order.</param>
    /// <param name="target">The target's capabilities: its screen.</param>
    internal static void Require(
        IEnumerable<SdkStaticSetupStep.WorldRepeatHorizontally> declarations,
        IEnumerable<SdkSceneShape> scenes,
        IReadOnlyList<WorldAssetDeclaration> declaredWorlds,
        Target2DCapabilities target)
    {
        var declared = declarations.ToArray();
        if (declared.Length == 0)
        {
            return;
        }

        var shapes = scenes.ToArray();
        var screen = target.ScreenTiles.Width;
        var seenUnnamed = false;
        var seenScenes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in declared)
        {
            if (step.Scene is not { } handle)
            {
                if (declaredWorlds.Count != 0)
                {
                    throw Diagnostics.Error(
                        step.Span,
                        DiagnosticCodes.SdkOperationTarget,
                        $"{Declaration} without a scene applies only to an unnamed scene (Scene.Map, Scene.Strip or statement-form {SdkTileAnimationPlan.LoadedWorld}); name the scene to repeat, such as Scene.RepeatHorizontally({declaredWorlds[0].Handle.Name}).");
                }

                if (seenUnnamed)
                {
                    throw Diagnostics.Error(step.Span, DiagnosticCodes.SdkOperationTarget, $"{Declaration} is already declared.");
                }

                seenUnnamed = true;
                var narrow = shapes.Where(scene => scene.Symbol is null && scene.Cells.Width < screen)
                    .Select(scene => (int?)scene.Cells.Width)
                    .FirstOrDefault();
                if (narrow is { } width)
                {
                    throw Diagnostics.Error(
                        step.Span,
                        DiagnosticCodes.SdkOperationTarget,
                        $"{Declaration} repeats scenes at least as wide as the screen, {screen} tiles here; the scene is {width} tiles wide and shows once. Make the scene {screen} tiles wide or more, or remove the declaration.");
                }

                continue;
            }

            if (!seenScenes.Add(handle.Symbol))
            {
                throw Diagnostics.Error(step.Span, DiagnosticCodes.SdkOperationTarget, $"Scene.RepeatHorizontally({handle.Name}) is already declared.");
            }

            var shape = shapes.FirstOrDefault(scene => string.Equals(scene.Symbol, handle.Symbol, StringComparison.Ordinal));
            if (shape.Symbol is not null && shape.Cells.Width < screen)
            {
                throw Diagnostics.Error(
                    step.Span,
                    DiagnosticCodes.SdkOperationTarget,
                    $"Scene.RepeatHorizontally({handle.Name}) repeats scenes at least as wide as the screen, {screen} tiles here; scene '{handle.Name}' is {shape.Cells.Width} tiles wide and shows once. Make the scene {screen} tiles wide or more, or remove the declaration.");
            }
        }
    }
}
