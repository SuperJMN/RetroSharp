namespace RetroSharp.Sdk.Plugins.Portable2D;

using RetroSharp.Sdk.Plugin;

/// <summary>The plugin's own declarations in the program view, by their qualified names, and the program's Main.</summary>
internal sealed class Portable2DViewSymbols(SdkPluginProgramView view)
{
    private readonly Dictionary<string, IReadOnlyList<SdkPluginSymbol>> found = new(StringComparer.Ordinal);

    public SdkPluginProgramView View { get; } = view;

    /// <summary>The run of the program's Main, the function the language starts it from.</summary>
    public SdkPluginRun? Main => View.Main;

    /// <summary>Every function of the view, the libraries' and the types' methods included.</summary>
    public IEnumerable<SdkPluginSymbol> Functions =>
        View.Declarations.Concat(View.Declarations.SelectMany(declaration => declaration.Members))
            .Where(symbol => symbol.Kind == SdkPluginSymbolKind.Function);

    /// <summary>The plugin's declarations of a name inside its namespace, such as <c>Scene.Activate</c>.</summary>
    public IReadOnlyList<SdkPluginSymbol> Find(string name)
    {
        if (!found.TryGetValue(name, out var symbols))
            found[name] = symbols = View.Find(Portable2DPlugin.PluginId + "." + name);
        return symbols;
    }

    /// <summary>
    /// The library's functions that run the managed loop's frames: Game.Run, and Camera.Follow, whose registration, a
    /// statement of the game's Start, settles the camera on its target over frames before the loop's first.
    /// </summary>
    public IReadOnlySet<SdkPluginSymbol> Frames => Find("Game.Run").Concat(Find("Camera.Follow")).ToHashSet();

    /// <summary>Whether a function is the plugin library's own code rather than the author's or another library's.</summary>
    public static bool IsLibrary(SdkPluginSymbol function) => function.Package == Portable2DPlugin.PluginId;

    /// <summary>A function as a message names it: <c>Type.Method</c> for a method or a receiver function.</summary>
    public static string Display(SdkPluginSymbol function) =>
        function.Container is { } owner ? owner.Name + "." + function.Name
        : function.Parameters is [{ IsReceiver: true, Type: { } receiver }, ..] ? receiver.Name + "." + function.Name
        : function.Name;

    /// <summary>The calls written in a function's body, in evaluation order.</summary>
    public static IEnumerable<SdkPluginCall> Calls(SdkPluginSymbol function) => CallNodes(function).Select(flow => flow.Call!);

    /// <summary>The flow nodes of the calls written in a function's body, in evaluation order.</summary>
    public static IEnumerable<SdkPluginFlow> CallNodes(SdkPluginSymbol function) =>
        function.Body is { } body ? Flows(body).Where(flow => flow.Call is not null) : [];

    /// <summary>A flow node and every node under it, in evaluation order.</summary>
    public static IEnumerable<SdkPluginFlow> Flows(SdkPluginFlow flow) => flow.Children.SelectMany(Flows).Prepend(flow);
}

internal static class Portable2DTypes
{
    /// <summary>Whether two type references are one type: the same symbol, or the same built-in or literal type, with the same arguments.</summary>
    public static bool Same(SdkPluginTypeReference first, SdkPluginTypeReference second) =>
        first.Symbol == second.Symbol && (first.Symbol is not null || first.Name == second.Name)
        && first.Arguments.Count == second.Arguments.Count && first.Arguments.Zip(second.Arguments).All(pair => Same(pair.First, pair.Second));

    /// <summary>
    /// Whether a type conforms to one of the interfaces, as written or through the interfaces those compose; a type is
    /// not counted as conforming to itself. Each interface is read once, so a composition cycle, which the language
    /// reports, ends the walk.
    /// </summary>
    public static bool Conforms(SdkPluginSymbol type, IReadOnlySet<SdkPluginSymbol> interfaces)
    {
        var seen = new HashSet<SdkPluginSymbol>();
        var pending = new Stack<SdkPluginSymbol>(type.Conformances);
        while (pending.TryPop(out var each))
        {
            if (interfaces.Contains(each)) return true;
            if (!seen.Add(each)) continue;
            foreach (var composed in each.Conformances) pending.Push(composed);
        }

        return false;
    }

    /// <summary>Whether a Tiled object's type, its kind, names the type: by the name its author wrote or its qualified name.</summary>
    public static bool Names(string kind, SdkPluginSymbol type) => type.Name == kind || type.QualifiedName == kind;
}

/// <summary>A step of a route: the function a call is written in, and the call.</summary>
internal readonly record struct Portable2DStep(SdkPluginSymbol Caller, SdkPluginCall Call);

/// <summary>
/// A route from Main to a function: its steps and the function it enters. Its located call is the last step written
/// outside the plugin's library, the author's or another library's code: the first place, from the call, the author knows.
/// </summary>
internal sealed record Portable2DRoute(IReadOnlyList<Portable2DStep> Steps, SdkPluginSymbol Entry)
{
    public SdkPluginCall Located => Steps.Where(step => !Portable2DViewSymbols.IsLibrary(step.Caller)).DefaultIfEmpty(Steps[^1]).Last().Call;

    /// <summary>The functions of the route outside the plugin's library, in order.</summary>
    public IEnumerable<SdkPluginSymbol> Outside => Steps.Select(step => step.Caller).Where(caller => !Portable2DViewSymbols.IsLibrary(caller));
}

/// <summary>
/// A call the walk makes: the run it is written in, the call's flow node in that run's body, whose call is the call as
/// the run binds it, and the run it enters.
/// </summary>
internal readonly record struct Portable2DEdge(SdkPluginRun Caller, SdkPluginFlow Node, SdkPluginRun Callee)
{
    public SdkPluginCall Call => Node.Call!;
}

/// <summary>
/// What a call runs through a document the game analyzer adds, which the view does not hold: a generator that writes such
/// a document gives the walk the functions each call runs through it.
/// </summary>
internal interface IPortable2DDispatch
{
    /// <summary>The functions the call, under the type arguments it runs with, runs through the document: none for any other call.</summary>
    IEnumerable<Portable2DDispatched> Dispatched(SdkPluginCall call);
}

/// <summary>
/// A function a call runs through a generated document, as the document enters it (the run of the view, <see
/// cref="SdkPluginProgramView.Run"/>), and the argument of the call each of its parameters takes, by ref; a parameter it
/// has no entry for takes a value of the document's own.
/// </summary>
internal sealed record Portable2DDispatched(SdkPluginRun Entry, IReadOnlyDictionary<SdkPluginSymbol, SdkPluginArgument> Bindings);

/// <summary>
/// The calls Main reaches, as the language runs them: the runs each call of a run enters (<see cref="SdkPluginRun.Calls"/>),
/// and what a call runs through a document the game analyzer adds (<see cref="Portable2DLayerDispatch"/>). Each run is
/// entered once. Every call counts, an arm a constant condition leaves out included, as every arm is checked before the
/// constant branches are removed, except in the live walk of <see cref="CallSites"/>. <paramref name="frames"/> are the
/// library's functions that run the managed loop's frames (<see cref="Portable2DViewSymbols.Frames"/>, <see cref="Route"/>).
/// </summary>
internal sealed class Portable2DCallWalk(IReadOnlySet<SdkPluginSymbol> frames, params IPortable2DDispatch[] dispatches)
{
    /// <summary>
    /// Whether a function is an extension point of the plugin's library, such as one of Game.Run's services: SDK code that
    /// only the library's source calls, whose default a document may replace.
    /// </summary>
    public bool IsService(SdkPluginSymbol function) => function.IsExtensionPoint && Portable2DViewSymbols.IsLibrary(function);

    /// <summary>The functions a call, under the type arguments it runs with, runs through the generated documents.</summary>
    public IReadOnlyList<Portable2DDispatched> Dispatched(SdkPluginCall call) => dispatches.SelectMany(dispatch => dispatch.Dispatched(call)).ToArray();

    /// <summary>
    /// The argument a call, under the type arguments it runs with, gives a parameter of a function it enters: for a function
    /// the call runs through a generated document, the argument the document passes it (<see cref="Portable2DDispatched"/>);
    /// otherwise the argument of the parameter, or the receiver, which a call through a union value passes the case it runs.
    /// </summary>
    public SdkPluginArgument? Bound(SdkPluginCall call, SdkPluginSymbol callee, SdkPluginSymbol parameter)
    {
        if (Dispatched(call).FirstOrDefault(dispatched => dispatched.Entry.Function == callee) is { } through)
            return through.Bindings.GetValueOrDefault(parameter);

        // A union binds against the interface member. Each case takes the member's parameters in
        // declaration order, even when the caller supplied named arguments in a different order.
        if (call.Target is { } member && member != callee && call.Runs.Contains(callee))
        {
            for (var index = 0; index < callee.Parameters.Count; index++)
                if (callee.Parameters[index] == parameter) return Portable2DCalls.Argument(call, member.Parameters[index]);
        }

        return Portable2DCalls.Argument(call, parameter);
    }

    /// <summary>Every function the walk from <paramref name="main"/> enters.</summary>
    public IReadOnlySet<SdkPluginSymbol> Reached(SdkPluginRun main) => Walk([main]).Entered.Select(run => run.Function).ToHashSet();

    /// <summary>Every run the walk from <paramref name="roots"/> enters, the roots included.</summary>
    public IReadOnlySet<SdkPluginRun> Runs(IEnumerable<SdkPluginRun> roots, bool live = false) => Walk(roots, live).Entered;

    /// <summary>The calls the walk from <paramref name="main"/> makes into a function <paramref name="target"/> accepts, as their runs bind them.</summary>
    public IReadOnlyList<SdkPluginCall> Calls(SdkPluginRun main, Func<SdkPluginSymbol, bool> target) =>
        Edges(main).Where(edge => target(edge.Callee.Function)).Select(edge => edge.Call).ToArray();

    /// <summary>Every call the walk from <paramref name="main"/> makes, with the run it is written in; <paramref name="live"/> walks only through the calls folding keeps.</summary>
    public IReadOnlyList<Portable2DEdge> Edges(SdkPluginRun main, bool live = false) => Walk([main], live).Edges;

    /// <summary>
    /// Resolves <paramref name="argument"/> passed in <paramref name="caller"/> back through unmodified parameters
    /// along <paramref name="edges"/> to the leaf arguments passed by callers. For value analysis
    /// include omitted arguments too. A nonconstant default has unknown values.
    /// </summary>
    public IReadOnlyList<SdkPluginArgument> ResolveArguments(
        SdkPluginArgument? argument,
        SdkPluginRun caller,
        IReadOnlyList<Portable2DEdge> edges,
        bool includeDefaults = false) =>
        SdkPluginCallWalk.ResolveArguments(argument, caller, CallEdges(edges), includeDefaults ? BoundValue : Bound);

    /// <summary>
    /// Resolves the arguments <paramref name="edge"/>'s call gives its callee's first <paramref name="count"/> parameters as
    /// <see cref="ResolveArguments"/> does each with its defaults, keeping together those one route of callers passes.
    /// </summary>
    public IEnumerable<IReadOnlyList<SdkPluginArgument>> ResolveTogether(Portable2DEdge edge, int count, IReadOnlyList<Portable2DEdge> edges) =>
        SdkPluginCallWalk.ResolveTogether(
                [.. edge.Callee.Function.Parameters.Take(count).Select(parameter => BoundValue(edge.Call, edge.Callee.Function, parameter))],
                edge.Caller, CallEdges(edges), BoundValue)
            .Select(arguments => (IReadOnlyList<SdkPluginArgument>)[.. arguments.OfType<SdkPluginArgument>()]);

    private static SdkPluginCallEdge[] CallEdges(IReadOnlyList<Portable2DEdge> edges) =>
        [.. edges.Select(edge => new SdkPluginCallEdge(edge.Caller, edge.Node, edge.Callee))];

    private SdkPluginArgument BoundValue(SdkPluginCall call, SdkPluginSymbol callee, SdkPluginSymbol parameter)
    {
        if (Bound(call, callee, parameter) is { } argument) return argument;

        var value = call.Target == callee ? parameter.Value : null;
        return new SdkPluginArgument(value, null, null, call.Span) { Parameter = parameter, Values = value is null ? null : [value] };
    }

    /// <summary>
    /// The call nodes the walk from <paramref name="main"/> enters a function <paramref name="target"/> accepts by, each
    /// written call once by its span, though the walk enters the function written in once per run, with the first such
    /// run; <paramref name="live"/> walks only through the calls folding keeps in each run (<see cref="SdkPluginFlow.IsReachable"/>),
    /// those that run as far as the constant conditions tell.
    /// </summary>
    public IReadOnlyList<(SdkPluginFlow Node, SdkPluginRun Caller)> CallSites(SdkPluginRun main, Func<SdkPluginSymbol, bool> target, bool live) =>
        Walk([main], live).Edges.Where(edge => target(edge.Callee.Function)).Select(edge => (edge.Node, edge.Caller)).DistinctBy(each => each.Node.Span).ToArray();

    private (IReadOnlySet<SdkPluginRun> Entered, List<Portable2DEdge> Edges) Walk(IEnumerable<SdkPluginRun> roots, bool live = false)
    {
        var (entered, edges) = SdkPluginCallWalk.Walk(
            roots,
            live,
            call => Dispatched(call.Node.Call!).Select(dispatched => dispatched.Entry));
        return (entered, edges.Select(edge => new Portable2DEdge(edge.Caller, edge.Node, edge.Callee)).ToList());
    }

    // The runs a call of a run enters: those it runs, and the handlers it dispatches to.
    private IEnumerable<SdkPluginRun> Enter(SdkPluginRunCall call) =>
        call.Runs.Concat(Dispatched(call.Node.Call!).Select(dispatched => dispatched.Entry));

    /// <summary>
    /// The first route from <paramref name="main"/> to a function <paramref name="entry"/> accepts, through none of the
    /// managed loop's frame steps: the calls of the library's services (which wait for the frame, poll the input and
    /// advance the services) written in library code that a function of <paramref name="frames"/> runs, until that code
    /// calls the author's back, such as Game.Run's game.Update(). Every other call of a service is followed, so library
    /// code the author calls that waits through one, such as the camera follow's Present, is the author's wait.
    /// </summary>
    public Portable2DRoute? Route(SdkPluginRun main, Func<SdkPluginSymbol, bool> entry)
    {
        var visited = new HashSet<(SdkPluginRun, bool)>();
        return Walk(main, false, []);

        Portable2DRoute? Walk(SdkPluginRun run, bool loop, List<Portable2DStep> steps)
        {
            if (!visited.Add((run, loop))) return null;
            if (steps.Count != 0 && entry(run.Function)) return new Portable2DRoute(steps, run.Function);
            foreach (var call in run.Calls)
                foreach (var callee in Enter(call).Where(callee => !loop || !IsService(callee.Function)))
                {
                    var inner = frames.Contains(callee.Function) || loop && Portable2DViewSymbols.IsLibrary(callee.Function);
                    if (Walk(callee, inner, [.. steps, new Portable2DStep(run.Function, call.Node.Call!)]) is { } found)
                        return found;
                }

            return null;
        }
    }

    // The call nodes of a body run from its top, in order, each with the innermost node of the body that the walk does
    // not go through, null for a statement of the body: it goes through sequences and the arms of a condition whose value
    // is known (live only, the arm it takes); any other node, such as a condition known only at run time, a loop, a
    // switch or a call's arguments, holds what lies under it.
    public static List<(SdkPluginFlow Call, SdkPluginFlow? Blocker)> Calls(SdkPluginFlow body, bool liveOnly)
    {
        var calls = new List<(SdkPluginFlow, SdkPluginFlow?)>();
        void Visit(SdkPluginFlow flow, SdkPluginFlow? blocker)
        {
            switch (flow)
            {
                case { Kind: SdkPluginFlowKind.Sequence }:
                    foreach (var child in flow.Children) Visit(child, blocker);
                    break;
                case { Kind: SdkPluginFlowKind.Branch, Children: [{ Kind: SdkPluginFlowKind.Sequence, Children: [{ Kind: SdkPluginFlowKind.Constant, Constant: bool taken }] }, var whenTrue, var whenFalse] }:
                    if (!liveOnly || taken) Visit(whenTrue, blocker);
                    if (!liveOnly || !taken) Visit(whenFalse, blocker);
                    break;
                default:
                    if (flow.Kind == SdkPluginFlowKind.Call) calls.Add((flow, blocker));
                    foreach (var child in flow.Children) Visit(child, flow);
                    break;
            }
        }

        Visit(body, null);
        return calls;
    }

    // The calls of a body that are its statements, in order.
    public static List<SdkPluginFlow> Statements(List<(SdkPluginFlow Call, SdkPluginFlow? Blocker)> calls) =>
        calls.Where(each => each.Blocker is null).Select(each => each.Call).ToList();
}
