namespace RetroSharp.Sdk.Plugin;

/// <summary>
/// A call step in a specialized call-graph walk: the caller run, the call's flow node inside that run, and the entered callee run.
/// </summary>
public readonly record struct SdkPluginCallEdge(SdkPluginRun Caller, SdkPluginFlow Node, SdkPluginRun Callee)
{
    public SdkPluginCall Call => Node.Call!;
}

/// <summary>
/// Shared specialized call-graph walker and parameter-forwarding argument resolver over <see cref="SdkPluginProgramView"/>.
/// </summary>
public static class SdkPluginCallWalk
{
    /// <summary>Enumerates <paramref name="flow"/> and every descendant node in evaluation order.</summary>
    public static IEnumerable<SdkPluginFlow> Flows(SdkPluginFlow flow) =>
        flow.Children.SelectMany(Flows).Prepend(flow);

    /// <summary>
    /// Walks specialized <see cref="SdkPluginRun"/>s reachable from <paramref name="roots"/>.
    /// When <paramref name="live"/> is true, only call nodes kept by constant folding (<see cref="SdkPluginFlow.IsReachable"/>) are followed.
    /// </summary>
    public static (IReadOnlySet<SdkPluginRun> Entered, IReadOnlyList<SdkPluginCallEdge> Edges) Walk(
        IEnumerable<SdkPluginRun> roots,
        bool live = false,
        Func<SdkPluginRunCall, IEnumerable<SdkPluginRun>>? extraCallees = null)
    {
        var entered = new HashSet<SdkPluginRun>();
        var edges = new List<SdkPluginCallEdge>();
        var pending = new Stack<SdkPluginRun>(roots);
        while (pending.TryPop(out var run))
        {
            if (!entered.Add(run))
            {
                continue;
            }

            foreach (var call in run.Calls.Where(call => !live || call.Node.IsReachable))
            {
                var callees = extraCallees is null ? call.Runs : call.Runs.Concat(extraCallees(call));
                foreach (var callee in callees)
                {
                    edges.Add(new SdkPluginCallEdge(run, call.Node, callee));
                    pending.Push(callee);
                }
            }
        }

        return (entered, edges);
    }

    /// <summary>
    /// Resolves <paramref name="argument"/> passed in <paramref name="caller"/> back through unmodified parameters
    /// along <paramref name="edges"/> to the leaf arguments passed by callers.
    /// </summary>
    public static IReadOnlyList<SdkPluginArgument> ResolveArguments(
        SdkPluginArgument? argument,
        SdkPluginRun caller,
        IReadOnlyList<SdkPluginCallEdge> edges,
        Func<SdkPluginCall, SdkPluginSymbol, SdkPluginSymbol, SdkPluginArgument?>? bind = null) =>
        [.. ResolveTogether([argument], caller, edges, bind).Select(resolved => resolved[0]).OfType<SdkPluginArgument>()];

    /// <summary>
    /// Resolves the arguments of one call as <see cref="ResolveArguments"/> does each, keeping together those that one
    /// route of callers passes: a helper called with (a, 1) and (b, 2) gives those two pairs and no other. An argument no
    /// caller gives is null.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<SdkPluginArgument?>> ResolveTogether(
        IReadOnlyList<SdkPluginArgument?> arguments,
        SdkPluginRun caller,
        IReadOnlyList<SdkPluginCallEdge> edges,
        Func<SdkPluginCall, SdkPluginSymbol, SdkPluginSymbol, SdkPluginArgument?>? bind = null)
    {
        var resolved = new List<IReadOnlyList<SdkPluginArgument?>>();
        var followed = new List<(SdkPluginRun Run, object?[] Arguments)>();
        Read([.. arguments.Select(argument => (argument, false))], caller);
        return resolved;

        // An argument is settled in the run that writes it: a run further out knows nothing of that run's parameters.
        void Read(IReadOnlyList<(SdkPluginArgument? Argument, bool Settled)> current, SdkPluginRun inRun)
        {
            var parameters = current.Select(each => each.Settled ? null : Forwarded(each.Argument, inRun)).ToArray();
            if (parameters.All(parameter => parameter is null))
            {
                resolved.Add([.. current.Select(each => each.Argument)]);
                return;
            }

            // A recursive helper passes itself what it was given: each combination is followed once.
            var state = parameters.Select((parameter, index) => parameter ?? (object?)current[index].Argument).ToArray();
            if (followed.Any(each => each.Run == inRun && each.Arguments.SequenceEqual(state)))
            {
                return;
            }

            followed.Add((inRun, state));
            foreach (var edge in edges.Where(edge => edge.Callee == inRun))
            {
                Read([.. parameters.Select((parameter, index) => parameter is null
                    ? (current[index].Argument, true)
                    : (bind is not null
                        ? bind(edge.Call, inRun.Function, parameter)
                        : edge.Call.Arguments.FirstOrDefault(argument => argument.Parameter == parameter), false))], edge.Caller);
            }
        }

        // The parameter an argument passes on as the run received it.
        static SdkPluginSymbol? Forwarded(SdkPluginArgument? argument, SdkPluginRun inRun) =>
            argument?.Path is { Root: { Kind: SdkPluginSymbolKind.Parameter } parameter, Fields.Count: 0, Indexed: false }
                && (inRun.Body is null || !Flows(inRun.Body).Any(flow => flow.Write?.Root == parameter))
                ? parameter
                : null;
    }
}
