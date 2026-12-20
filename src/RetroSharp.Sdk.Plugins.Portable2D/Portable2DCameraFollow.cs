namespace RetroSharp.Sdk.Plugins.Portable2D;

using System.Globalization;
using System.Text;
using RetroSharp.Sdk.Plugin;

/// <summary>
/// The follow camera's generator, part of the game analyzer: it reads in the program view the Camera.Follow registration
/// of a game that Game.Run runs, the calls that configure the follow and the game's scenes, reports what cannot work,
/// warns at each place that makes the follow policy dynamic, and
/// writes the <c>camera</c> document, which implements the extension points of follow.rcs with literals: the modes the
/// program asks for, its static policy calls, its worlds' sizes; with the follow's position for Camera.X and Camera.Y,
/// and Game.Run's frame for the game type, which steps the camera toward the registered field. The follow itself is SDK source (camera.rcs, follow.rcs); the document applies no
/// policy rule. Every fact comes from the calls the walk from Main makes through the code folding keeps, whatever package
/// wrote them; a check of the registration's shape reads every arm, as the language checks every arm.
/// </summary>
internal sealed class Portable2DCameraFollow
{
    internal const string NeedsGameRunError =
        "Portable2D camera follow: Camera.Follow needs Game.Run, which runs the follow each frame; " +
        "register it in the Start method of the IGame class and run the game with Game.Run(ref game).";

    // The policy setters, by the kind follow.rcs gives each.
    private static readonly (string Name, int Kind)[] Setters =
    [
        ("Camera.SetLookahead", 1), ("Camera.SetFollowProfile", 2), ("Camera.SetFollowWindowX", 3),
        ("Camera.SetFollowWindowY", 4), ("Camera.SetFollowWindow", 5), ("Camera.SetFollowBottomLock", 6),
    ];

    /// <summary>The camera calls that configure the follow and read no scene: the registration, pausing and the setters.</summary>
    internal static IEnumerable<string> Configuration { get; } =
        new[] { "Camera.Follow", "Camera.StopFollow", "Camera.ResumeFollow" }.Concat(Setters.Select(setter => setter.Name)).ToArray();

    // A static policy has at most this many calls, the slots follow.rcs reads.
    private const int StaticCalls = 4;

    private readonly SdkPluginProgramAnalysis analysis;
    private readonly Portable2DViewSymbols sdk;
    private readonly Portable2DCallWalk walk;
    private readonly Portable2DScenes scenes;
    private readonly SdkPluginRun main;
    private readonly Portable2DReporter reporter;

    private Portable2DCameraFollow(SdkPluginProgramAnalysis analysis, Portable2DViewSymbols sdk, Portable2DCallWalk walk, Portable2DScenes scenes, SdkPluginRun main)
    {
        this.analysis = analysis;
        this.sdk = sdk;
        this.walk = walk;
        this.scenes = scenes;
        this.main = main;
        reporter = new Portable2DReporter(analysis, "Portable2D camera follow");
    }

    /// <summary>
    /// For a game that Game.Run runs: checks its Camera.Follow registration and adds the document that follows its target
    /// when it has one.
    /// </summary>
    /// <param name="work">What Game.Run does once an activation completes, which the document's frame runs at the commit,
    /// before the camera settles (<see cref="Portable2DSceneLoaded"/>); empty for none.</param>
    /// <param name="left">The requests Start may leave, which decide the scene the camera starts over (<see cref="Portable2DScenes.Starting"/>).</param>
    /// <returns>Whether it wrote the document, which then runs the work.</returns>
    public static bool Analyze(SdkPluginProgramAnalysis analysis, Portable2DViewSymbols sdk, Portable2DCallWalk walk, Portable2DScenes scenes,
        Portable2DStartRequests left, IReadOnlySet<SdkPluginSymbol> reached, IReadOnlySet<SdkPluginSymbol> repeatingX, SdkPluginRun main, Portable2DGameRun run, string work) =>
        new Portable2DCameraFollow(analysis, sdk, walk, scenes, main).Run(left, reached, repeatingX, run, work);

    private bool Run(Portable2DStartRequests left, IReadOnlySet<SdkPluginSymbol> reached, IReadOnlySet<SdkPluginSymbol> repeatingX, Portable2DGameRun run, string work)
    {
        var follow = sdk.Find("Camera.Follow").ToHashSet();
        var everyArm = walk.CallSites(main, follow.Contains, live: false);
        if (everyArm.Count == 0) return false;
        var live = walk.CallSites(main, follow.Contains, live: true);
        if (live.Count > 1)
            reporter.Report(live[^1].Node.Call!.Span, "declare exactly one Camera.Follow(target) in Start; use Camera.ResumeFollow() to resume the registered target.");

        // The game Game.Run runs, and its Start: what the loop's game.Start() call, written to the SDK's IGame.Start, runs
        // under the game type. The follow steps a field of the game, which a union's value does not have.
        var game = run.Game;
        if (game.Symbol?.TypeKind == SdkPluginTypeKind.Union)
        {
            reporter.Report(everyArm[0].Node.Call!.Span, $"Camera.Follow follows a field of the game Game.Run runs, and '{game.Name}' is a union, whose value has no field; run a class or struct that holds the union in a field, and register its target in that type's Start.");
            return false;
        }

        var start = run.Start(sdk, walk, main)!;
        var statements = Portable2DCallWalk.Statements(Portable2DCallWalk.Calls(start.Body!, liveOnly: false));
        foreach (var (node, caller) in everyArm)
        {
            var call = node.Call!;
            if (caller != start || !statements.Contains(node))
            {
                reporter.Report(call.Span, "Camera.Follow(target) must be an unconditional statement in the Start method of the IGame class.");
                continue;
            }

            var target = Portable2DCalls.Argument(call, 0);
            if (target.Path is { Root.Kind: SdkPluginSymbolKind.Local })
                reporter.Report(target.Span, "Camera.Follow must name a stable game field, not a local of Start.");
            else if (target.Path is not { Root.IsReceiver: true, Fields.Count: > 0, Indexed: false })
                reporter.Report(target.Span, "the target must be a stable field of the game implementing ICameraTarget; calls and indexed expressions are not registrations.");
        }

        if (scenes.Worlds.Count == 0)
            reporter.Report(everyArm[0].Node.Call!.Span, "automatic follow requires a scene Scene.Load loads from a finite Tiled map.");
        if (!scenes.Fit(reporter) || reporter.Reported || live.Count == 0) return false;
        var registration = live[0].Node;

        var calls = Portable2DCallWalk.Calls(start.Body!, liveOnly: true);
        var setup = Portable2DCallWalk.Statements(calls);
        IReadOnlyList<(SdkPluginFlow Node, SdkPluginRun Caller)> Live(params string[] names)
        {
            var symbols = names.SelectMany(sdk.Find).ToHashSet();
            return walk.CallSites(main, symbols.Contains, live: true);
        }

        var activation = Portable2DScenes.Activates(reached);
        var (positioned, placed) = new CameraPlacementFlow(sdk, walk, follow).Run(main);
        // A pre-registration placement on any live path enables placed-start staging when no scene activates;
        // Camera.Init's ClearStage clears any earlier stage before registration at run time.
        var placedStart = !activation && placed;
        // A declaration counts where the static setup counts it (SdkStaticSetupPlan): in a call that runs, not in the arm
        // a constant condition does not take. Horizontal repeat belongs to each SceneAsset (#4016).
        var repeatsY = Live("Scene.RepeatVertically").Count != 0;

        var kinds = Setters.SelectMany(setter => sdk.Find(setter.Name).Select(symbol => (symbol, setter.Kind))).ToDictionary(pair => pair.symbol, pair => pair.Kind);
        var policy = walk.CallSites(main, symbol => kinds.ContainsKey(symbol), live: true);
        if (repeatsY && policy.FirstOrDefault(each => kinds[each.Node.Call!.Target!] == 6) is { Node: { } bottomLock })
            reporter.Report(bottomLock.Call!.Span, "Camera.SetFollowBottomLock needs a bottom, and a scene that repeats vertically has none.");
        bool IsSetup((SdkPluginFlow Node, SdkPluginRun Caller) site) => site.Caller == start && setup.Contains(site.Node);
        var setupCalls = policy.Where(IsSetup).OrderBy(each => setup.IndexOf(each.Node)).Select(each => each.Node.Call!).ToArray();

        // The policy is static unless something makes it dynamic, and each such place is a warning: the calls Start does
        // not run as its statements, by what keeps them out (several under one condition warn once, there), the arguments
        // known only at run time, and a fifth call of the setup.
        var dynamic = new List<(SdkPluginSourceSpan At, string Message)>();
        foreach (var place in policy.Where(site => !IsSetup(site)).Select(site => Outside(site, start, calls)).GroupBy(place => place.At))
            dynamic.Add((place.Key, place.First().Says(string.Join(", ", place.Select(each => each.Setter).Distinct()))));
        foreach (var (node, _) in policy)
            foreach (var argument in node.Call!.Arguments.Where(argument => argument.Constant is null))
                dynamic.Add((argument.Span, $"this argument of {Setter(node.Call)} is known only at run time, {Dynamic}; pass a constant: a literal, a const or Class.Name."));
        if (setupCalls.Length > StaticCalls)
            dynamic.Add((setupCalls[StaticCalls].Span,
                $"{Setter(setupCalls[StaticCalls])} is the fifth follow policy call of Start, and a static policy holds four, {Dynamic}; set the policy in at most four calls."));
        foreach (var (place, message) in dynamic)
            analysis.Warn(place, $"Portable2D camera follow: {message}");

        if (reporter.Reported) return false;
        var text = new StringBuilder();
        void Point(string signature, string value) => text.AppendLine(CultureInfo.InvariantCulture, $"{signature} {{ return {value}; }}");
        static string Literal(bool value) => value ? "true" : "false";
        var starting = scenes.Starting(left);
        Point("bool __rs_follow_Follows()", "true");
        Point("bool __rs_follow_Activation()", Literal(activation));
        Point("bool __rs_follow_Positioned()", Literal(positioned));
        Point("bool __rs_follow_PlacedStart()", Literal(placedStart));
        Point("bool __rs_follow_RepeatsY()", Literal(repeatsY));
        Point("bool __rs_follow_RepeatsX()", activation
            ? scenes.ByActiveScene(sdk, starting, scene => Literal(repeatingX.Contains(scene)))
            : Literal(repeatingX.Contains(starting)));
        Point("bool __rs_follow_DynamicPolicy()", Literal(dynamic.Count != 0));
        var configured = policy.Select(each => kinds[each.Node.Call!.Target!]).Distinct().Order().ToArray();
        Point("bool __rs_follow_Configures(i16 kind)", configured.Length == 0 ? "false" : string.Join(" || ", configured.Select(kind => $"kind == {kind}")));
        if (dynamic.Count == 0)
        {
            Point("i16 __rs_follow_PolicyKind(i16 call)", Chain(setupCalls.Select((call, slot) => ($"call == {slot}", kinds[call.Target!]))));
            Point("i16 __rs_follow_PolicyArgument(i16 call, i16 index)", Chain(setupCalls.SelectMany((call, slot) =>
                call.Target!.Parameters.Select((_, index) => ($"call == {slot} && index == {index}", Value(call, index))))));
        }

        // The camera starts over the scene the program starts in; with activation, each commit's bounds are the active
        // scene's, which Scene.Width answers.
        var size = scenes.Pixels(starting);
        Point("i16 __rs_follow_WorldWidth()", size.Width.ToString(CultureInfo.InvariantCulture));
        Point("i16 __rs_follow_WorldHeight()", size.Height.ToString(CultureInfo.InvariantCulture));
        // A scene shorter than the playfield, which shows once from its top (stream row 0, no vertical repeat), starts the
        // camera above it, where it shows centred, and the follow holds the camera there (#3635).
        var playfield = analysis.TargetConstant("Viewport", "Height");
        bool Shorter(SdkPluginSymbol scene) => !repeatsY && scenes.Map(scene).StreamRow == 0 && scenes.Pixels(scene).Height < playfield;
        Point("bool __rs_follow_CentresY()", Literal(Shorter(starting)));
        if (activation)
        {
            scenes.AddSize(sdk, starting);
            // A scene narrower than the screen holds the camera at its centred start, which a commit sets as its left
            // bound; a program without one keeps the bound 0 (#3524). One shorter than the playfield does so vertically.
            var screen = analysis.TargetConstant("Viewport", "Width");
            Point("bool __rs_follow_Narrows()", Literal(scenes.Worlds.Any(scene => scenes.Pixels(scene).Width < screen)));
            Point("bool __rs_follow_Shortens()", Literal(scenes.Worlds.Any(Shorter)));
        }
        var camera = sdk.Find("__rs_follow_Camera").Single().GlobalName;
        Point("i16 __rs_follow_X()", $"{camera}.x");
        Point("i16 __rs_follow_Y()", $"{camera}.y");
        var path = string.Join(".", Portable2DCalls.Argument(registration.Call!, 0).Path!.Fields.Select(field => field.Name));
        // The work at a commit runs between the transition and Frame, so the settle reads the target where the work
        // leaves it; Frame waits for a scene the work requests, as for any pending request, before its settle. Frame takes
        // no game: passing the whole game through Frame's body costs the compiler about 64 MB more for runner-lift.
        var commit = activation && work.Length != 0
            ? $"if (portable2d_world_is_activating()) {{ {camera}.WaitTransition(); if (portable2d_world_is_activating()) {{ return; }} }} "
                + $"if ({camera}.InTransition()) {{ {work}}} "
            : "";
        text.AppendLine(CultureInfo.InvariantCulture,
            $"void __rs_game_Frame(ref {game.GlobalName} game) {{ {commit}{camera}.Frame(game.{path}); }}");
        analysis.AddSource("camera", text.ToString());
        return true;
    }

    // A static argument's value, a bool as 0 or 1: the setters take i16 and bool, whose constants the view gives as
    // numbers and bools.
    private static int Value(SdkPluginCall call, int index) =>
        Portable2DCalls.Argument(call, index).Constant switch
        {
            bool flag => flag ? 1 : 0,
            var number => Convert.ToInt32(number, CultureInfo.InvariantCulture),
        };

    // A conditional chain of literals, the fallback last.
    private static string Chain(IEnumerable<(string Condition, int Value)> arms, string fallback = "0") =>
        arms.Reverse().Aggregate(fallback, (rest, arm) => $"{arm.Condition} ? {arm.Value.ToString(CultureInfo.InvariantCulture)} : {rest}");

    // The camera follows with the dynamic policy: what a warning about a place that selects it says of the cost.
    private const string Dynamic = "so the camera follows with the dynamic policy, which keeps the policy in RAM and compiles the code that " +
        "applies it at run time, often several KB more";

    // Where a policy call that is no statement of Start's setup makes the policy dynamic, and what the warning there
    // says, given the setters it names: at the condition that keeps it out, else at the call.
    private static (SdkPluginSourceSpan At, string Setter, Func<string, string> Says) Outside(
        (SdkPluginFlow Node, SdkPluginRun Caller) site, SdkPluginRun start, List<(SdkPluginFlow Call, SdkPluginFlow? Blocker)> calls)
    {
        var call = site.Node.Call!;
        var setter = Setter(call);
        if (site.Caller != start)
            return (call.Span, setter, names => $"{names} is called in {Portable2DViewSymbols.Display(site.Caller.Function)}, not in Start, {Dynamic}; " +
                "if the policy does not change during play, call it in the Start method of the IGame class.");
        var blocker = calls.First(each => each.Call == site.Node).Blocker!;
        return blocker.Kind switch
        {
            SdkPluginFlowKind.Branch => (blocker.Children[0].Span!, setter, names => $"this condition is known only at run time and decides {names}, " +
                $"{Dynamic}; make the condition a constant (a literal, a const, Class.Name or Viewport.*) or the call unconditional."),
            SdkPluginFlowKind.Choice => (call.Span, setter, names => $"{names} runs in a switch, {Dynamic}; choose between calls with an if over a " +
                "constant, or make the call unconditional."),
            SdkPluginFlowKind.Loop or SdkPluginFlowKind.DoLoop => (call.Span, setter, names => $"{names} runs in a loop, {Dynamic}; call it once in Start, " +
                "outside the loop."),
            // A setter returns nothing, so no expression holds it.
            _ => throw new SdkPluginContractException($"Portable2D camera follow: a call of {setter} lies under a {blocker.Kind} node of Start's flow."),
        };
    }

    private static string Setter(SdkPluginCall call) => Portable2DViewSymbols.Display(call.Target!);

    // Walks Main's live flow through Game.Run, Start, helpers, branches, loops and dispatched handlers, tracking
    // whether Camera.Follow has registered and whether a pre-registration placement reaches it on any live path.
    private sealed class CameraPlacementFlow : Portable2DFlowWalk<CameraPlacementFlow.State>
    {
        private readonly Portable2DCallWalk walk;
        private readonly HashSet<SdkPluginSymbol> follow;
        private readonly HashSet<SdkPluginSymbol> positions;
        private readonly HashSet<(SdkPluginRun Run, bool Registered, bool Placed)> stack = [];
        private bool positioned;
        private bool placedStart;

        internal readonly record struct State(bool Registered, bool Placed, Portable2DFlowExit Exit = Portable2DFlowExit.None);

        public CameraPlacementFlow(Portable2DViewSymbols sdk, Portable2DCallWalk walk, HashSet<SdkPluginSymbol> follow)
        {
            this.walk = walk;
            this.follow = follow;
            positions = [.. sdk.Find("Camera.SetPosition"), .. sdk.Find("Camera.SetX"), .. sdk.Find("Camera.SetY")];
        }

        public (bool Positioned, bool PlacedStart) Run(SdkPluginRun main)
        {
            Call(main, new State(Registered: false, Placed: false));
            return (positioned, placedStart);
        }

        protected override bool FoldConstants => true;

        protected override Portable2DFlowExit ExitOf(State state) => state.Exit;

        protected override State WithExit(State state, Portable2DFlowExit exit) => state with { Exit = exit };

        protected override HashSet<State> StepCall(SdkPluginFlow flow, HashSet<State> live, SdkPluginRun entry)
        {
            var under = flow.Call!;
            var called = entry.Of(flow).Runs;
            var output = Sequence(flow.Children, live, entry);
            if (called.Count != 0)
                output = output.SelectMany(state => called.SelectMany(callee => Call(callee, state))).ToHashSet();
            if (walk.Dispatched(under) is { Count: > 0 } handlers && output.Count != 0)
                output.UnionWith(handlers.SelectMany(handler => output.SelectMany(state => Call(handler.Entry, state))).ToArray());
            return output;
        }

        private HashSet<State> Call(SdkPluginRun entry, State state)
        {
            var function = entry.Function;
            if (positions.Contains(function))
            {
                if (state.Registered)
                {
                    positioned = true;
                    return [state];
                }

                return [state with { Placed = true }];
            }

            if (follow.Contains(function))
            {
                if (state.Placed) placedStart = true;
                return [state with { Registered = true, Placed = false }];
            }

            if (walk.IsService(function) || entry.Body is null || function.IntrinsicId is not null)
                return [state];

            var key = (entry, state.Registered, state.Placed);
            if (!stack.Add(key)) return [state];
            var result = Run(entry.Body, [state], entry);
            stack.Remove(key);
            return result.Select(each => each with { Exit = Portable2DFlowExit.None }).ToHashSet();
        }
    }
}
