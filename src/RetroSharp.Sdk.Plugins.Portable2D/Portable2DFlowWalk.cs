namespace RetroSharp.Sdk.Plugins.Portable2D;

using RetroSharp.Sdk.Plugin;

internal enum Portable2DFlowExit { None, Return, Break, Continue }

/// <summary>
/// Which SDK calls begin, advance or test a pending scene activation, shared by every flow-sensitive analysis that
/// tracks pending activations (<see cref="Portable2DPendingWorld"/>, <see cref="Portable2DCover"/>).
/// </summary>
internal sealed class Portable2DActivationState
{
    private readonly HashSet<SdkPluginSymbol> guards;
    private readonly HashSet<SdkPluginSymbol> advances;

    public Portable2DActivationState(Portable2DViewSymbols sdk)
    {
        guards = [.. sdk.Find("Scene.IsActivating"), .. sdk.Find("__rs_game_IsActivating"), .. sdk.Find("__rs_game_Pending")];
        advances = [.. sdk.Find("Scene.AdvanceActivation"), .. sdk.Find("__rs_scene_Advance"), .. sdk.Find("__rs_game_Load")];
    }

    public static bool IsBegin(SdkPluginSymbol function) => function.IntrinsicId == Portable2DPlugin.WorldBeginActivateOperationId;

    public bool IsAdvance(SdkPluginSymbol function) => advances.Contains(function) || function.IntrinsicId == Portable2DPlugin.WorldAdvanceActivationOperationId;

    public bool IsGuard(SdkPluginSymbol function) => guards.Contains(function) || function.IntrinsicId == Portable2DPlugin.WorldIsActivatingOperationId;

    /// <summary>
    /// Splits <paramref name="input"/> on an activation guard or advance call in a condition; null for any other call.
    /// </summary>
    public (HashSet<TState> Yes, HashSet<TState> No)? Guard<TState>(
        SdkPluginSymbol target,
        HashSet<TState> input,
        Func<TState, bool> isPending,
        Func<TState, bool, TState> withPending)
    {
        if (IsGuard(target))
            return (input.Where(isPending).ToHashSet(), input.Where(state => !isPending(state)).ToHashSet());
        if (IsAdvance(target))
            return (input.Select(state => withPending(state, false)).ToHashSet(), new HashSet<TState>(input));
        return null;
    }
}

/// <summary>
/// Structured control-flow interpreter over <see cref="SdkPluginFlow"/>, shared by flow-sensitive Portable2D analyses
/// (<see cref="Portable2DPendingWorld"/>, <see cref="Portable2DCover"/>): steps a finite set of abstract states through
/// sequences, branches, switches, loops, early exits and short-circuiting boolean conditions, calling back into the
/// analysis for calls and condition guards.
/// </summary>
internal abstract class Portable2DFlowWalk<TState> where TState : struct
{
    protected abstract Portable2DFlowExit ExitOf(TState state);

    protected abstract TState WithExit(TState state, Portable2DFlowExit exit);

    /// <summary>Whether a <see cref="SdkPluginFlowKind.Constant"/> condition takes only its known branch.</summary>
    protected virtual bool FoldConstants => false;

    /// <summary>Transforms live states before entering a node whose <see cref="SdkPluginFlow.IsReachable"/> is false.</summary>
    protected virtual HashSet<TState> OnUnreachable(HashSet<TState> live) => FoldConstants ? [] : live;

    /// <summary>Steps a call node in <paramref name="entry"/>.</summary>
    protected abstract HashSet<TState> StepCall(SdkPluginFlow flow, HashSet<TState> live, SdkPluginRun entry);

    /// <summary>
    /// Splits <paramref name="input"/> when a call node in a condition acts as a state guard; null for any other call,
    /// which evaluates normally and flows into both branches.
    /// </summary>
    protected virtual (HashSet<TState> Yes, HashSet<TState> No)? Guard(SdkPluginFlow flow, HashSet<TState> input, SdkPluginRun entry) => null;

    protected HashSet<TState> Run(SdkPluginFlow flow, HashSet<TState> input, SdkPluginRun entry)
    {
        var stopped = input.Where(state => ExitOf(state) != Portable2DFlowExit.None).ToHashSet();
        var live = input.Where(state => ExitOf(state) == Portable2DFlowExit.None).ToHashSet();
        if (!flow.IsReachable) live = OnUnreachable(live);
        if (live.Count == 0) return stopped;

        HashSet<TState> output;
        switch (flow.Kind)
        {
            case SdkPluginFlowKind.Call:
                output = StepCall(flow, live, entry);
                break;
            case SdkPluginFlowKind.Return:
                output = live.Select(state => WithExit(state, Portable2DFlowExit.Return)).ToHashSet();
                break;
            case SdkPluginFlowKind.Break:
                output = live.Select(state => WithExit(state, Portable2DFlowExit.Break)).ToHashSet();
                break;
            case SdkPluginFlowKind.Continue:
                output = live.Select(state => WithExit(state, Portable2DFlowExit.Continue)).ToHashSet();
                break;
            case SdkPluginFlowKind.Branch:
                var (yes, no) = Condition(flow.Children[0], live, entry);
                output = Run(flow.Children[1], yes, entry);
                output.UnionWith(Run(flow.Children[2], no, entry));
                break;
            case SdkPluginFlowKind.Choice:
                output = flow.Children.SelectMany(child => Run(child, live, entry))
                    .Select(state => ExitOf(state) == Portable2DFlowExit.Break ? WithExit(state, Portable2DFlowExit.None) : state).ToHashSet();
                break;
            case SdkPluginFlowKind.Loop:
            case SdkPluginFlowKind.DoLoop:
                output = [];
                var seen = new HashSet<TState>();
                var iteration = live;
                var first = true;
                while (iteration.Count != 0)
                {
                    var body = iteration;
                    if (flow.Kind != SdkPluginFlowKind.DoLoop || !first)
                    {
                        var branches = Condition(flow.Children[0], iteration, entry);
                        output.UnionWith(branches.No);
                        body = branches.Yes;
                    }

                    first = false;
                    var ran = Run(flow.Children[1], body, entry);
                    output.UnionWith(ran.Where(state => ExitOf(state) is Portable2DFlowExit.Return or Portable2DFlowExit.Break)
                        .Select(state => ExitOf(state) == Portable2DFlowExit.Break ? WithExit(state, Portable2DFlowExit.None) : state));
                    iteration = Run(flow.Children[2], ran.Where(state => ExitOf(state) is Portable2DFlowExit.None or Portable2DFlowExit.Continue)
                        .Select(state => WithExit(state, Portable2DFlowExit.None)).ToHashSet(), entry);
                    iteration.ExceptWith(seen);
                    seen.UnionWith(iteration);
                }

                break;
            case SdkPluginFlowKind.And:
            case SdkPluginFlowKind.Or:
                var alternatives = Condition(flow, live, entry);
                output = alternatives.Yes;
                output.UnionWith(alternatives.No);
                break;
            default:
                output = Sequence(flow.Children, live, entry);
                break;
        }

        output.UnionWith(stopped);
        return output;
    }

    protected HashSet<TState> Sequence(IReadOnlyList<SdkPluginFlow> children, HashSet<TState> input, SdkPluginRun entry)
    {
        var output = input;
        foreach (var child in children) output = Run(child, output, entry);
        return output;
    }

    private (HashSet<TState> Yes, HashSet<TState> No) Condition(SdkPluginFlow flow, HashSet<TState> input, SdkPluginRun entry)
    {
        switch (flow.Kind)
        {
            case SdkPluginFlowKind.Sequence when flow.Children.Count == 1:
                return Condition(flow.Children[0], input, entry);
            case SdkPluginFlowKind.Not:
                var negated = Condition(flow.Children[0], input, entry);
                return (negated.No, negated.Yes);
            case SdkPluginFlowKind.And:
            case SdkPluginFlowKind.Or:
                var left = Condition(flow.Children[0], input, entry);
                var right = Condition(flow.Children[1], flow.Kind == SdkPluginFlowKind.And ? left.Yes : left.No, entry);
                if (flow.Kind == SdkPluginFlowKind.And) right.No.UnionWith(left.No);
                else right.Yes.UnionWith(left.Yes);
                return right;
            case SdkPluginFlowKind.Call when Guard(flow, input, entry) is { } split:
                return split;
            case SdkPluginFlowKind.Constant when FoldConstants && flow.Constant is bool taken:
                return taken ? (new HashSet<TState>(input), []) : ([], new HashSet<TState>(input));
            case SdkPluginFlowKind.Constant:
                return (new HashSet<TState>(input), new HashSet<TState>(input));
            default:
                var evaluated = Run(flow, input, entry);
                return (new HashSet<TState>(evaluated), new HashSet<TState>(evaluated));
        }
    }
}
