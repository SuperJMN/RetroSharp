namespace RetroSharp.Sdk.Plugins.Portable2D;

using RetroSharp.Sdk.Plugin;

/// <summary>
/// The reads of a button the target's pad lacks (ADR 0008): Input is SDK source over the target's pad_read, which never
/// holds such a button, so the read answers as never held; this analyzer warns at each call that passes such a button,
/// outside the buttons the target gives as <c>__rs_pad_buttons</c>, as a constant that reaches a read, where what the
/// read triggers cannot happen. The constant reaches it as the read's argument, as a value of a conditional or a switch
/// there, or through the parameters of the functions between (a helper that takes the button and reads it), from each
/// call of them. Every call of the program counts, in a function nothing calls too.
/// </summary>
internal static class Portable2DInput
{
    public static SdkPluginProgramAnalyzer Descriptor { get; } = new("RetroSharp.Portable2D.Input", Analyze);

    private static readonly string[] Reads = ["IsDown", "WasPressed", "WasReleased", "HoldTicks"];

    private static void Analyze(SdkPluginProgramAnalysis analysis)
    {
        var sdk = new Portable2DViewSymbols(analysis.View);
        if (sdk.Find("Button") is [var button])
        {
            WarnAtLackingButtons(analysis, sdk, button);
        }
    }

    private static void WarnAtLackingButtons(SdkPluginProgramAnalysis analysis, Portable2DViewSymbols sdk, SdkPluginSymbol button)
    {
        var held = analysis.TargetConstant("", "__rs_pad_buttons");
        var names = button.Members.Where(member => member.Value is int).ToDictionary(member => (int)member.Value!, member => member.Name);
        var reads = Reads.SelectMany(read => sdk.Find("Input." + read)).ToHashSet();
        // Each call of the program with the function it is written in: where the arguments of a function's parameters come from.
        var calls = sdk.Functions.SelectMany(function => Portable2DViewSymbols.Calls(function).Select(call => (Function: function, Call: call))).ToList();
        var callers = calls.Where(each => each.Call.Target != null).ToLookup(each => each.Call.Target!);
        var warned = new HashSet<(SdkPluginSourceSpan, string)>();
        foreach (var (function, call) in calls.Where(each => each.Call.Target != null && reads.Contains(each.Call.Target)))
        {
            foreach (var (value, span) in call.Arguments.Take(1).SelectMany(argument => Buttons(argument, call, function, callers, new HashSet<SdkPluginSymbol>())))
            {
                if ((held & (1 << value)) == 0 && names.ContainsKey(value) && warned.Add((span, call.Target!.Name)))
                {
                    analysis.Warn(span,
                        $"The target's pad has no {names[value]} button: Button.{names[value]} reads as never held, so what Input.{call.Target!.Name} triggers cannot happen on this target.");
                }
            }
        }
    }

    // The constant buttons the argument of a call written in function can be, each with the call that passes it: the
    // argument's own values, or, when it is one of function's parameters, those each call of function passes for it, its
    // constant default at a call that leaves it out (no argument binds a local or a field). A function already on the way is not followed again: the analyzer runs
    // before recursion, which the language rejects, is reported.
    private static IEnumerable<(int Value, SdkPluginSourceSpan Span)> Buttons(
        SdkPluginArgument argument,
        SdkPluginCall call,
        SdkPluginSymbol function,
        ILookup<SdkPluginSymbol, (SdkPluginSymbol Function, SdkPluginCall Call)> callers,
        HashSet<SdkPluginSymbol> following)
    {
        if (argument.Values != null)
        {
            return argument.Values.OfType<int>().Select(value => (value, call.Span));
        }

        var parameter = argument.Path?.Root;
        if (parameter == null || !following.Add(function))
        {
            return Enumerable.Empty<(int, SdkPluginSourceSpan)>();
        }

        return callers[function]
            .SelectMany(caller => caller.Call.Arguments.Any(passed => passed.Parameter == parameter)
                ? caller.Call.Arguments.Where(passed => passed.Parameter == parameter)
                    .SelectMany(passed => Buttons(passed, caller.Call, caller.Function, callers, new HashSet<SdkPluginSymbol>(following)))
                : new[] { parameter.Value }.OfType<int>().Select(value => (value, caller.Call.Span)))
            .ToList();
    }
}
