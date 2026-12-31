namespace RetroSharp.Sdk.Plugins.Portable2D;

using System.Text;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// The game as the program view gives it: the one call of Game.Run, an SDK function (game.rcs) whose loop is the
/// program's only one, so it is a statement of Main's own body; its Tiled triggers (<see cref="Portable2DTriggers"/>),
/// whose document's handlers the rest reads as called where Triggers.Update is; and managed games (Game.Run over an
/// IGame): what a game Game.Run runs cannot do itself, what a game that runs its own loop cannot do, and the services of
/// Game.Run's loop the program needs, which a generated document implements. Every call is found by its symbol or its
/// intrinsic along the calls Main reaches, and each error is reported at the call by which its route leaves the author's
/// code.
/// </summary>
internal static class Portable2DManagedGameAnalyzer
{
    internal const string ManualActivateError =
        "Scene.Activate requires managed Game.Run; use Scene.BeginActivate and Scene.AdvanceActivation in manual programs.";

    internal const string ManualScreenPlayError =
        "Screen.Play requires managed Game.Run, whose loop plays the effect frame by frame; run the game with Game.Run(ref game) and call Screen.Play from its Start, Update or a helper.";

    internal const string ManualActivationResetError =
        "Portable2D actor spawns: a scene activation empties the ActorSlots pools that SpawnLayer and SpawnWindow fill, " +
        "and arms their spawns again, only in a game that Game.Run runs; run the game with Game.Run(ref game), hold the pools in fields of the game and request the scene with Scene.Activate.";

    internal const string ExactlyOneRunError =
        "Portable2D managed game: declare exactly one Game.Run(ref game); duplicate or nested execution is not supported.";

    internal const string UnconditionalRunError =
        "Portable2D managed game: Game.Run must be an unconditional statement in Main, not a nested callback or helper.";

    public static SdkPluginProgramAnalyzer Descriptor { get; } = new("RetroSharp.Portable2D.Game", Analyze);

    // The operations Game.Run's loop owns, by the intrinsic of their extern and the SDK call that wraps it.
    private static readonly IReadOnlyDictionary<string, string> ManualOperations = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["vblank_wait"] = "Video.WaitVBlank",
        ["pad_read"] = "Input.Poll",
        [Portable2DPlugin.AudioInitOperationId] = "Audio.Init",
        [Portable2DPlugin.AudioUpdateOperationId] = "Audio.Update",
        [Portable2DPlugin.CameraApplyOperationId] = "Camera.Apply",
        [Portable2DPlugin.WorldAdvanceActivationOperationId] = "Scene.AdvanceActivation",
    };

    // The SDK calls Game.Run's loop owns: Video.Init and Video.Present, which wrap no intrinsic, and those of ManualOperations.
    private static readonly string[] ManualCalls = ["Video.Init", "Video.Present", .. ManualOperations.Values];

    private static readonly string[] AudioIntrinsics =
    [
        Portable2DPlugin.MusicPlayOperationId, Portable2DPlugin.MusicStopOperationId,
        Portable2DPlugin.SfxPlayOperationId, Portable2DPlugin.SfxStopOperationId,
    ];

    private static void Analyze(SdkPluginProgramAnalysis analysis)
    {
        var view = analysis.View;
        var sdk = new Portable2DViewSymbols(view);
        RequireSdkCall(analysis, sdk, "Scene.IsActive", Portable2DPlugin.WorldIsActiveOperationId,
            "The active-scene query is compiler-internal and cannot be called from user source.");
        if (sdk.Main is not { } main) return;
        if (!Portable2DGameRun.Find(analysis, sdk, main, out var run)) return;

        // What runs once a scene loads, the triggers and the spawns first: the game's OnSceneLoaded, the handlers and the
        // Spawn functions their documents run are part of the program the rest reads.
        var scenes = new Portable2DScenes(analysis);
        var loaded = Portable2DSceneLoaded.Of(sdk, run);
        var triggers = Portable2DTriggers.Analyze(analysis, sdk, scenes, main, loaded);
        if (triggers.Reported) return;
        var spawns = Portable2DSpawns.Analyze(analysis, sdk, scenes, main, loaded, triggers, run, out var resets, out var marks);
        if (spawns.Reported) return;
        triggers.Warn(analysis, scenes, spawns.Keys);
        var walk = new Portable2DCallWalk(sdk.Frames, loaded, triggers, spawns);
        var reached = walk.Reached(main);
        var changes = reached.Any(function => function.IntrinsicId == Portable2DPlugin.WorldSetTileOperationId)
            && reached.Any(function => function.IntrinsicId == Portable2DPlugin.ChangeFlagsOperationId);
        if (changes)
        {
            analysis.AddSource("uses_changes", "pure bool __rs_scene_UsesChanges() { return true; }");
            if (scenes.Worlds.Count != 0)
            {
                // SetTile accepts only powers of two on each axis. A map with no drawable tile has no entries.
                string Shift(Func<Portable2DTiledMap, int> axis) => scenes.ByActiveScene(sdk, scenes.Worlds[0],
                    scene => int.Log2(axis(scenes.Map(scene))).ToString(System.Globalization.CultureInfo.InvariantCulture));
                analysis.AddSource("change_axes",
                    $"pure u8 __rs_scene_ShiftX() {{ return {Shift(map => map.TileWidth)}; }}\n" +
                    $"pure u8 __rs_scene_ShiftY() {{ return {Shift(map => map.TileHeight)}; }}\n");
            }
        }
        Portable2DSpriteEffects.AddClock(analysis, sdk, walk, main);
        var sprites = new Portable2DSprites(analysis, sdk, walk, main);
        Portable2DAnimationsOver.Add(analysis, sdk, walk, main, sprites);
        Portable2DSpriteVariants.Add(analysis, sdk, walk, main, sprites);
        Portable2DSpritePoints.Add(analysis, sdk, walk, main, sprites);
        sprites.DeclareWidth();
        Portable2DBackgroundAnimation.Add(analysis, sdk, scenes, reached);
        bool Reached(string name) => sdk.Find(name).Any(reached.Contains);
        var follows = walk.Route(main, sdk.Find("Camera.Follow").Contains) is not null;
        var restore = Portable2DMemory.Analyze(analysis, sdk, scenes, walk, main, reached, follows, ownLoop: run is null, marks);
        if (!Portable2DCover.Analyze(analysis, sdk, walk, main, reached, managed: run is not null)) return;
        var repeatReporter = new Portable2DReporter(analysis, "Portable2D scene");
        var repeatingX = scenes.RepeatedHorizontally(sdk, walk, main, repeatReporter);
        if (repeatReporter.Reported) return;
        if (repeatingX.Count != 0)
        {
            if (!follows)
            {
                var value = scenes.ByActiveScene(sdk, scenes.Worlds[0], scene => repeatingX.Contains(scene) ? "true" : "false");
                analysis.AddSource("repeat", $"bool __rs_follow_RepeatsX() {{ return {value}; }}");
            }
            // Activating a scene selects its own width, even in a program with just one map.
            if (changes && scenes.Worlds.Count == 1)
            {
                var edges = walk.Edges(main, live: true);
                var init = sdk.Find("Camera.Init").ToHashSet();
                var widths = edges.Where(edge => init.Contains(edge.Callee.Function))
                    .SelectMany(edge => walk.ResolveArguments(Portable2DCalls.Argument(edge.Call, 0), edge.Caller, edges))
                    .Select(argument => Convert.ToInt32(argument.Constant, System.Globalization.CultureInfo.InvariantCulture))
                    .Distinct().ToList();
                // Match the operations that require the activation adapter. Game.Run also emits
                // activation services for an activation in a folded arm (Implementations).
                var activates = (run is not null && Portable2DScenes.Activates(reached))
                    || edges.Any(edge => edge.Callee.Function.IntrinsicId is Portable2DPlugin.WorldBeginActivateOperationId
                        or Portable2DPlugin.WorldAdvanceActivationOperationId or Portable2DPlugin.WorldIsActiveOperationId);
                if (!activates && widths is [> 0 and <= 4095])
                    analysis.AddSource("camera_period", FormattableString.Invariant($"pure i16 __rs_scene_Period() {{ return {widths[0] * 8}; }}"));
            }
        }
        if (run is null)
        {
            // A game that runs its own loop has no Start, and starts in the first declared scene.
            Size(analysis, sdk, walk, scenes, changes, main, Portable2DStartRequests.NoStart);
            // Only Game.Run empties the pools that Tiled spawns fill when a scene activates, so a game's own loop that
            // activates a scene, by either call, cannot fill one.
            // The follow's registration first: a game that follows a target cannot run without Game.Run, whatever
            // else it does.
            var activation = sdk.Find("Scene.BeginActivate").Concat(sdk.Find("Scene.Activate")).ToHashSet();
            if (walk.Route(main, sdk.Find("Camera.Follow").Contains) is { } follow)
                analysis.Report(follow.Located.Span, Portable2DCameraFollow.NeedsGameRunError);
            else if ((Reached("SpawnLayer") || Reached("SpawnWindow")) && walk.Route(main, activation.Contains) is { } reset)
                analysis.Report(reset.Located.Span, ManualActivationResetError);
            else if (walk.Route(main, sdk.Find("Scene.Activate").Contains) is { } activate)
                analysis.Report(activate.Located.Span, ManualActivateError);
            else if (walk.Route(main, sdk.Find("Screen.Play").Contains) is { } play)
                analysis.Report(play.Located.Span, ManualScreenPlayError);
            return;
        }

        var manual = ManualCalls.SelectMany(name => sdk.Find(name).Select(symbol => (Symbol: symbol, Name: name)))
            .ToDictionary(pair => pair.Symbol, pair => pair.Name);
        string? Operation(SdkPluginSymbol function) =>
            manual.GetValueOrDefault(function) ?? (function.IntrinsicId is { } intrinsic ? ManualOperations.GetValueOrDefault(intrinsic) : null);
        if (walk.Route(main, function => Operation(function) is not null) is { } route)
        {
            var operation = Operation(route.Entry)!;
            var path = string.Join(" -> ", route.Outside.Select(Portable2DViewSymbols.Display).Append(operation));
            analysis.Report(route.Located.Span,
                $"Portable2D managed game: managed Game.Run owns video, input and service advancement; manual {operation} is incompatible (route: {path}).");
            return;
        }

        var left = new Portable2DPendingWorld(analysis, sdk, walk).Check(main);
        Size(analysis, sdk, walk, scenes, changes, main, left);
        var work = Portable2DScenes.Activates(reached) ? restore + loaded.Work(resets) : "";
        if (!Portable2DCameraFollow.Analyze(analysis, sdk, walk, scenes, left, reached, repeatingX, main, run, work)) loaded.Write(analysis, work);
        if (Implementations(reached, sdk) is { Length: > 0 } services) analysis.AddSource("services", services);
    }

    internal const string SizeWithoutSceneError =
        "Portable2D scene: Scene.Width and Scene.Height answer the size of the scenes the game loads from Tiled maps, " +
        "and this program loads none; load the scene with Scene.Load(\"level.tmj\"), or declare it as SceneAsset Level = Scene.Load(\"level.tmj\").";

    // Scene.Width and Scene.Height, when the author's code reaches them, read the sizes of the scenes the game loads,
    // declared or loaded by a statement, from the scene document; a program that loads no Tiled map has none to read.
    private static void Size(SdkPluginProgramAnalysis analysis, Portable2DViewSymbols sdk, Portable2DCallWalk walk, Portable2DScenes scenes,
        bool changes, SdkPluginRun main, Portable2DStartRequests left)
    {
        var reads = sdk.Find("Scene.Width").Concat(sdk.Find("Scene.Height")).ToHashSet();
        var read = walk.Route(main, reads.Contains);
        // A column-only scene needs no Tiled bounds for the original map reads.
        if (read is null && (!changes || scenes.Worlds.Count == 0)) return;
        if (scenes.Worlds.Count == 0) analysis.Report(read!.Located.Span, SizeWithoutSceneError);
        else if (scenes.Fit(new Portable2DReporter(analysis, "Portable2D scene"))) scenes.AddSize(sdk, scenes.Starting(left));
    }

    // A user-declared extern must not bypass the SDK method that owns a private intrinsic.
    private static void RequireSdkCall(SdkPluginProgramAnalysis analysis, Portable2DViewSymbols sdk,
        string method, string intrinsic, string error)
    {
        var allowed = sdk.Find(method).ToHashSet();
        foreach (var function in sdk.Functions.Where(function => !allowed.Contains(function)))
            foreach (var call in Portable2DViewSymbols.Calls(function).Where(call => call.Target?.IntrinsicId == intrinsic))
                analysis.Report(call.Span, error);
    }

    // The services a program needs, which Game.Run's loop calls every frame, each implemented by the operation it runs: a
    // program that never plays audio, activates a world, plays a screen effect or sets up or moves a camera keeps the
    // defaults.
    private static string Implementations(IReadOnlySet<SdkPluginSymbol> reached, Portable2DViewSymbols sdk)
    {
        var services = new StringBuilder();
        if (reached.Any(function => function.IntrinsicId is { } intrinsic && AudioIntrinsics.Contains(intrinsic, StringComparer.Ordinal)))
        {
            services.AppendLine("void __rs_game_AudioInit() { portable2d_audio_init(); }");
            services.AppendLine("void __rs_game_AudioTick() { portable2d_audio_update(); }");
        }

        if (Portable2DScenes.Activates(reached))
        {
            services.AppendLine("bool __rs_game_IsActivating() { return portable2d_world_is_activating(); }");
            services.AppendLine("bool __rs_game_Load() { return portable2d_world_advance_activation(); }");
        }

        // Game.Run steps the screen effect, SDK source, once a frame when the program plays one.
        if (sdk.Find("Screen.Play").Any(reached.Contains))
            services.AppendLine("void __rs_game_Effect() { portable2d_screen_step(); }");

        // Game.Run applies a camera the program sets up or moves: the one over its scene when it names no Camera.Init (#1717).
        if (reached.Any(function => function.IntrinsicId is Portable2DPlugin.CameraInitOperationId or Portable2DPlugin.CameraSetPositionOperationId))
            services.AppendLine("void __rs_game_Apply() { portable2d_camera_apply(); }");

        return services.ToString();
    }
}

/// <summary>
/// The program's one call of Game.Run, a statement of Main's own body, and the game type it runs, its type argument:
/// what the spawns, the camera's follow and the managed-game checks read the game from.
/// </summary>
internal sealed record Portable2DGameRun(SdkPluginCall Call, SdkPluginTypeReference Game)
{
    /// <summary>
    /// Finds the call, or null for a program that runs its own loop; false when it reported where a call stands. Every
    /// call written outside the plugin's library counts, whether Main reaches it or not: past the first, in source order,
    /// each is one too many, and a single one must be a statement of Main's body flow, which holds a plain block's
    /// statements and no branch, loop or choice.
    /// </summary>
    public static bool Find(SdkPluginProgramAnalysis analysis, Portable2DViewSymbols sdk, SdkPluginRun main, out Portable2DGameRun? run)
    {
        run = null;
        var runs = sdk.Find("Game.Run").ToHashSet();
        var sites = sdk.Functions.Where(function => !Portable2DViewSymbols.IsLibrary(function))
            .SelectMany(function => Portable2DViewSymbols.CallNodes(function)
                .Where(node => node.Call!.Target is { } target && runs.Contains(target))
                .Select(node => (Function: function, Node: node)))
            .OrderBy(site => site.Node.Call!.Span.Path, StringComparer.Ordinal).ThenBy(site => site.Node.Call!.Span.Start)
            .ToArray();
        if (sites.Length == 0) return true;
        if (sites.Length > 1)
        {
            foreach (var extra in sites.Skip(1))
                analysis.Report(extra.Node.Call!.Span, Portable2DManagedGameAnalyzer.ExactlyOneRunError);
            return false;
        }

        var node = sites[0].Node;
        if (!main.Body!.Children.Any(statement => ReferenceEquals(statement, node)))
        {
            analysis.Report(node.Call!.Span, Portable2DManagedGameAnalyzer.UnconditionalRunError);
            return false;
        }

        var call = node.Call!;
        if (call.TypeArguments is not [var game])
        {
            analysis.Report(call.Span, "Game.Run cannot infer the game type. Declare a game that implements IGame and pass it as Game.Run(ref game).");
            return false;
        }
        run = new Portable2DGameRun(call, game);
        return true;
    }

    /// <summary>
    /// The run of the Start the loop's game.Start() call, written to the SDK's IGame.Start, runs under the game type; null
    /// when it runs more than one, as through a union's cases.
    /// </summary>
    public SdkPluginRun? Start(Portable2DViewSymbols sdk, Portable2DCallWalk walk, SdkPluginRun main)
    {
        var entered = walk.Edges(main).Where(edge => IsStart(sdk, edge.Caller.Function, edge.Call))
            .Select(edge => edge.Callee).Distinct().ToArray();
        return entered is [var start] ? start : null;
    }

    /// <summary>
    /// Whether a call, written in <paramref name="caller"/>, is the loop's game.Start(): written in Game.Run to the SDK's
    /// IGame.Start, which a run of Game.Run binds to the game type's Start; the run's call is the written one by its span,
    /// one for each node the view projects.
    /// </summary>
    public static bool IsStart(Portable2DViewSymbols sdk, SdkPluginSymbol caller, SdkPluginCall call) =>
        sdk.Find("Game.Run").Contains(caller)
        && Portable2DViewSymbols.Calls(caller).Any(written => written.Span == call.Span && written.Target is { } target && sdk.Find("IGame.Start").Contains(target));
}
