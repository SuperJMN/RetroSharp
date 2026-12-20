namespace RetroSharp.Sdk.Plugins.Portable2D;

using System.Globalization;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// What Game.Run does once a scene activation completes, part of the game analyzer: the Tiled spawns empty their pools
/// (<see cref="Portable2DSpawns"/>), then a game that conforms to the SDK's ISceneLoaded is told, through the SDK's
/// __rs_game_SceneLoaded, whose call the language binds to the game's OnSceneLoaded. The work runs where the commit is
/// first seen: in a program that follows a target, the camera document's frame at the commit, between the follow's
/// WaitTransition and its Frame, before the camera settles on the target (<see cref="Portable2DCameraFollow"/>); otherwise on the first frame
/// Game.Run draws after it, guarded by a byte that loading sets (__rs_game_Loading, __rs_game_Loaded). A scene the work
/// requests loads before any Draw: the follow then stops before its settle, and __rs_game_Pending keeps Draw out.
/// <para>
/// It is also the dispatch by which the walk enters the hook, since the view holds no document: at Game.Run's
/// __rs_game_Loaded call, the helper, under the game type, with its game parameter bound to that call's game. The follow
/// site, __rs_game_Frame, passes the same game, and Game.Run's guards give a request the hook makes the same flow after
/// either call (__rs_game_IsActivating after the frame, __rs_game_Pending after the load), so one call models both.
/// </para>
/// </summary>
internal sealed class Portable2DSceneLoaded : IPortable2DDispatch
{
    private const string State = "__rs_game_State";

    private readonly Portable2DGameRun? run;
    private readonly IReadOnlySet<SdkPluginSymbol> points;
    private readonly SdkPluginSymbol? helper;
    private readonly SdkPluginProgramView view;

    private Portable2DSceneLoaded(SdkPluginProgramView view, Portable2DGameRun? run, IReadOnlySet<SdkPluginSymbol> points, SdkPluginSymbol? helper)
    {
        this.view = view;
        this.run = run;
        this.points = points;
        this.helper = helper;
    }

    /// <summary>Whether the game Game.Run runs is told, being of a type that conforms to ISceneLoaded.</summary>
    public bool Tells => helper is not null;

    /// <summary>The program's: for the game Game.Run runs, or none in a program that runs its own loop.</summary>
    public static Portable2DSceneLoaded Of(Portable2DViewSymbols sdk, Portable2DGameRun? run)
    {
        if (run is null) return new Portable2DSceneLoaded(sdk.View, null, new HashSet<SdkPluginSymbol>(), null);
        var tells = run.Game.Symbol is { } type && Portable2DTypes.Conforms(type, sdk.Find("ISceneLoaded").ToHashSet());
        return new Portable2DSceneLoaded(sdk.View, run, sdk.Find("__rs_game_Loaded").ToHashSet(), tells ? sdk.Find("__rs_game_SceneLoaded").Single() : null);
    }

    public IEnumerable<Portable2DDispatched> Dispatched(SdkPluginCall call)
    {
        if (helper is null || call.Target is not { } target || !points.Contains(target)) return [];
        var game = Portable2DCalls.Argument(call, 0);
        return [new Portable2DDispatched(view.Run(helper, [run!.Game]), new Dictionary<SdkPluginSymbol, SdkPluginArgument> { [helper.Parameters[0]] = game })];
    }

    /// <summary>The work, in a program that activates a scene: the pools' resets, then the hook; empty when there is none.</summary>
    public string Work(string resets) => resets + (Tells ? "__rs_game_SceneLoaded(ref game); " : "");

    /// <summary>
    /// The document that runs the work on the first frame Game.Run draws after an activation completes, for a program
    /// whose follow does not run it; nothing when there is no work.
    /// </summary>
    public void Write(SdkPluginProgramAnalysis analysis, string work)
    {
        if (work.Length == 0) return;
        var text = $"static class {State} {{ static bool loading; }}{Environment.NewLine}"
            + $"void __rs_game_Loading() {{ {State}.loading = true; }}{Environment.NewLine}"
            + string.Create(CultureInfo.InvariantCulture, $"void __rs_game_Loaded(ref {run!.Game.GlobalName} game) {{ if ({State}.loading) {{ {State}.loading = false; {work}}} }}{Environment.NewLine}")
            + (Tells ? $"bool __rs_game_Pending() {{ return portable2d_world_is_activating(); }}{Environment.NewLine}" : "");
        analysis.AddSource("loaded", text);
    }
}
