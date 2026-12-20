namespace RetroSharp.Sdk.Plugins.Portable2D;

using RetroSharp.Sdk.Plugin;

/// <summary>
/// A managed game's calls that read the active scene while Scene.Activate's request is pending: Main's flow begins outside
/// loading and runs Game.Run's loop, a request made by a helper before it returns stays pending in its caller, and the
/// loop's advance service may complete it, which a target may also do elsewhere (the NES in its NMI) and the loop's
/// activation guards then read. A world-dependent call while a request is pending is an error at the call by which its
/// route leaves the author's code, unless a !Scene.IsActivating() guard keeps it out of that path.
/// The walk also follows which scene the flow leaves requested, from Main until Game.Run's game.Start() returns, through
/// the arms folding keeps: the requests Start may leave, which decide the scene the game starts in
/// (<see cref="Portable2DScenes.Starting"/>), and whether Scene.Width or Scene.Height is read meanwhile, which reads it.
/// </summary>
internal sealed class Portable2DPendingWorld : Portable2DFlowWalk<Portable2DPendingWorld.State>
{
    private readonly SdkPluginProgramAnalysis analysis;
    private readonly Portable2DViewSymbols sdk;
    private readonly Portable2DCallWalk walk;
    private readonly HashSet<Portable2DSceneRequest> left = [];
    private readonly IReadOnlyDictionary<SdkPluginSymbol, string> dependent;
    private readonly Portable2DActivationState activation;
    private readonly HashSet<SdkPluginSymbol> sizes;
    private bool read;
    private readonly HashSet<(SdkPluginRun, bool)> stack = [];
    private readonly HashSet<SdkPluginSourceSpan> reported = [];
    private readonly List<Portable2DStep> steps = [];

    // The world-dependent calls the SDK's intrinsics make, by the SDK call that wraps each.
    private static readonly IReadOnlyDictionary<string, string> DependentIntrinsics = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Portable2DPlugin.WorldTileFlagsAtOperationId] = "Scene.AabbTiles",
        [Portable2DPlugin.WorldAabbTilesOperationId] = "Scene.AabbTiles",
        [Portable2DPlugin.WorldAabbHitTopOperationId] = "Scene.AabbHitTop",
        [Portable2DPlugin.WorldTileKindScanOperationId] = "Scene.TileKindAt",
        // A change or a collection the pending world's activation would undo, or keep for the wrong world (#1502).
        [Portable2DPlugin.WorldSetTileOperationId] = "Scene.SetTile",
        [Portable2DPlugin.WorldTileChangeOperationId] = "Scene.SetTile",
        [Portable2DPlugin.WorldCollectOperationId] = "Scene.Collect",
    };

    // Whether a request is pending, how the flow leaves the code it runs, and the request it leaves while the walk follows
    // it: None before any, null where it is not followed (once Start has returned, and in an arm folding removes).
    internal readonly record struct State(bool Pending, Portable2DFlowExit Exit = Portable2DFlowExit.None, Portable2DSceneRequest? Request = null);

    public Portable2DPendingWorld(SdkPluginProgramAnalysis analysis, Portable2DViewSymbols sdk, Portable2DCallWalk walk)
    {
        this.analysis = analysis;
        this.sdk = sdk;
        this.walk = walk;
        // The follow's registration and configuration read no scene; every other camera call reads the active one.
        var configuration = Portable2DCameraFollow.Configuration.SelectMany(sdk.Find).ToHashSet();
        dependent = new[] { "Sprite.DrawWorld", "Scene.AabbTiles", "Scene.AabbHitTop", "Scene.TileFlagsAt", "Scene.TileKindAt", "Scene.SetTile", "Scene.Collect" }
            .SelectMany(sdk.Find)
            .Concat(sdk.Find("Camera").SelectMany(camera => camera.Members).Where(member => member.Kind == SdkPluginSymbolKind.Function && !configuration.Contains(member)))
            .Distinct()
            .ToDictionary(symbol => symbol, Portable2DViewSymbols.Display);
        activation = new Portable2DActivationState(sdk);
        sizes = [.. sdk.Find("Scene.Width"), .. sdk.Find("Scene.Height")];
    }

    /// <summary>
    /// Checks the program from Main, and gives the requests Start may leave, None among them when a path leaves none, and
    /// whether Scene.Width or Scene.Height is read before Start returns.
    /// </summary>
    public Portable2DStartRequests Check(SdkPluginRun main)
    {
        Call(main, new State(false, Request: Portable2DSceneRequest.None));
        return new Portable2DStartRequests(left, read);
    }

    protected override Portable2DFlowExit ExitOf(State state) => state.Exit;

    protected override State WithExit(State state, Portable2DFlowExit exit) => state with { Exit = exit };

    // Every arm is checked, but the request is followed only through the code folding keeps.
    protected override HashSet<State> OnUnreachable(HashSet<State> live) => live.Select(state => state with { Request = null }).ToHashSet();

    protected override HashSet<State> StepCall(SdkPluginFlow flow, HashSet<State> live, SdkPluginRun entry)
    {
        // The arguments, then the functions the call may run; a call that resolves none changes nothing.
        var under = flow.Call!;
        var called = entry.Of(flow).Runs;
        var output = Sequence(flow.Children, live, entry);
        steps.Add(new Portable2DStep(entry.Function, under));
        try
        {
            if (called.Count != 0)
                output = output.SelectMany(state => called.SelectMany(callee => Call(callee, state))).ToHashSet();

            // What the call runs through a generated document (trigger handlers, Spawn functions, the game's
            // OnSceneLoaded) runs only while no request is pending, as the documents run it only then, each from that state.
            if (walk.Dispatched(under) is { Count: > 0 } handlers && output.Where(state => !state.Pending).Select(state => state.Request).Distinct().ToArray() is { Length: > 0 } requests)
                output.UnionWith(handlers.SelectMany(handler => requests.SelectMany(request =>
                    Call(handler.Entry, new State(false, Request: request)))).ToArray());
        }
        finally
        {
            steps.RemoveAt(steps.Count - 1);
        }

        // Game.Run's loop begins once game.Start() returns: the requests the flow leaves there are Start's, and
        // the walk follows none after.
        if (Portable2DGameRun.IsStart(sdk, entry.Function, under))
        {
            left.UnionWith(output.Select(state => state.Request).OfType<Portable2DSceneRequest>());
            output = output.Select(state => state with { Request = null }).ToHashSet();
        }

        return output;
    }

    protected override (HashSet<State> Yes, HashSet<State> No)? Guard(SdkPluginFlow flow, HashSet<State> input, SdkPluginRun entry) =>
        flow.Call!.Target is { } target
            ? activation.Guard(target, input, state => state.Pending, (state, pending) => state with { Pending = pending })
            : null;

    private HashSet<State> Call(SdkPluginRun entry, State state)
    {
        var function = entry.Function;
        if (state.Request is not null && sizes.Contains(function)) read = true;
        if (Portable2DActivationState.IsBegin(function))
            return [state with { Pending = true, Request = state.Request is null ? null : new Portable2DSceneRequest(Requested(), Located(function)) }];
        if (activation.IsAdvance(function)) return [state, state with { Pending = false }];
        if (walk.IsService(function)) return [state];
        if (state.Pending && Dependent(function) is { } operation)
        {
            var at = Located(function);
            if (reported.Add(at))
                analysis.Report(at, $"Portable2D managed game: {operation} depends on the active scene after Scene.Activate. Return from this callback or guard the operation with !Scene.IsActivating().");
            return [state];
        }

        if (entry.Body is null || function.IntrinsicId is not null) return [state];
        // The language rejects recursion (RS1128): this keeps the walk finite on a program it rejects.
        if (!stack.Add((entry, state.Pending))) return [state, state with { Pending = true }];
        var result = Run(entry.Body, [state], entry);
        stack.Remove((entry, state.Pending));
        return result.Select(each => each with { Exit = Portable2DFlowExit.None }).ToHashSet();
    }

    private SdkPluginSourceSpan Located(SdkPluginSymbol function) => new Portable2DRoute(steps, function).Located.Span;

    // The declaration the request names, as the route passes it to the extern, the last step's call: back through each
    // parameter the function does not store to, to the argument the call into that function gives it; null for a value
    // that names none, such as a field or a parameter the function changes.
    private SdkPluginSymbol? Requested()
    {
        var argument = Portable2DCalls.Argument(steps[^1].Call, 0);
        for (var at = steps.Count - 1; argument?.Path is { Root: { Kind: SdkPluginSymbolKind.Parameter } parameter, Fields.Count: 0, Indexed: false } && at > 0; at--)
        {
            if (Portable2DViewSymbols.Flows(steps[at].Caller.Body!).Any(flow => flow.Write?.Root == parameter)) return null;
            argument = walk.Bound(steps[at - 1].Call, steps[at].Caller, parameter);
        }

        return argument?.Symbol;
    }

    private string? Dependent(SdkPluginSymbol function) =>
        dependent.GetValueOrDefault(function) ?? (function.IntrinsicId is { } intrinsic ? DependentIntrinsics.GetValueOrDefault(intrinsic) : null);
}
