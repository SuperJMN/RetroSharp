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
        Func<SdkPluginCall, SdkPluginSymbol, SdkPluginSymbol, SdkPluginArgument?>? bind = null)
    {
        var resolved = new List<SdkPluginArgument>();
        var followed = new HashSet<(SdkPluginRun Run, SdkPluginSymbol Parameter)>();
        Read(argument, caller);
        return resolved;

        void Read(SdkPluginArgument? current, SdkPluginRun inRun)
        {
            if (current is null)
            {
                return;
            }

            if (current.Path is { Root: { Kind: SdkPluginSymbolKind.Parameter } parameter, Fields.Count: 0, Indexed: false }
                && (inRun.Body is null || !Flows(inRun.Body).Any(flow => flow.Write?.Root == parameter)))
            {
                if (!followed.Add((inRun, parameter)))
                {
                    return;
                }

                foreach (var edge in edges.Where(edge => edge.Callee == inRun))
                {
                    var bound = bind is not null
                        ? bind(edge.Call, inRun.Function, parameter)
                        : edge.Call.Arguments.FirstOrDefault(arg => arg.Parameter == parameter);
                    Read(bound, edge.Caller);
                }

                return;
            }

            resolved.Add(current);
        }
    }
}
