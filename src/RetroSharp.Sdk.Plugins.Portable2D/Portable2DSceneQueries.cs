namespace RetroSharp.Sdk.Plugins.Portable2D;

using RetroSharp.Sdk.Plugin;

/// <summary>
/// The scene's box queries over a scene that repeats (#4054). Scene.AabbTiles and Scene.AabbHitTop answer the authored
/// scene at world pixels, while the screen of a scene that Scene.RepeatHorizontally, Scene.RepeatVertically or
/// Scene.Strip repeats shows it again past its edges, where the scene query finds nothing. The analyzer warns at each
/// such query the author writes, in a program that runs a declaration of a repeat, and names the camera query that finds what the
/// screen shows. A query a library makes for the author, such as Kinematics' KinematicBody.Step, which keeps its body
/// inside the scene, is the library's to answer, and does not warn.
/// </summary>
internal static class Portable2DSceneQueries
{
    public static SdkPluginProgramAnalyzer Descriptor { get; } = new("RetroSharp.Portable2D.SceneQueries", Analyze);

    // Each scene query, by its name in Scene, with the camera query, by its name in Camera, that answers the same.
    private static readonly (string Scene, string Camera)[] Queries = [("AabbTiles", "AabbOverlaps"), ("AabbHitTop", "AabbHitTop")];

    private static void Analyze(SdkPluginProgramAnalysis analysis)
    {
        var sdk = new Portable2DViewSymbols(analysis.View);
        if (sdk.Main is not { } main)
        {
            return;
        }

        // A declaration counts where the static setup counts it (SdkStaticSetupPlan), as the camera follow counts it: in
        // a call that runs from Main, not in the arm a constant condition does not take, nor in a function no run calls.
        var walk = new Portable2DCallWalk(sdk.Frames);
        bool Declares(params string[] names)
        {
            var declarations = names.SelectMany(sdk.Find).ToHashSet();
            return walk.CallSites(main, declarations.Contains, live: true).Count != 0;
        }

        var horizontally = Declares("Scene.RepeatHorizontally");
        var vertically = Declares("Scene.RepeatVertically", "Scene.Strip");
        if (!horizontally && !vertically)
        {
            return;
        }

        var repeats = horizontally && vertically ? "horizontally and vertically" : horizontally ? "horizontally" : "vertically";
        var edge = horizontally && vertically ? "width or height" : horizontally ? "width" : "height";
        var cameras = Queries
            .SelectMany(query => sdk.Find("Scene." + query.Scene).Select(scene => (Scene: scene, Camera: sdk.Find("Camera." + query.Camera).Single())))
            .ToDictionary(query => query.Scene, query => Portable2DViewSymbols.Display(query.Camera));
        var authored = sdk.Functions.Where(function => function.Package is null).SelectMany(Portable2DViewSymbols.Calls);
        foreach (var call in authored.Where(call => call.Target is { } target && cameras.ContainsKey(target)))
        {
            analysis.Warn(call.Span,
                $"{Portable2DViewSymbols.Display(call.Target!)} answers the authored scene, which this program repeats {repeats}, so past its {edge} it finds nothing "
                + $"where the screen shows the scene again. Ask {cameras[call.Target!]}, which takes the box's screen X and finds what the screen shows.");
        }
    }
}
