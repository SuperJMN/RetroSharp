namespace RetroSharp.Sdk.Plugins.Portable2D;

using RetroSharp.Sdk.Plugin;

/// <summary>The arguments of a call, as the Portable2D analyses read them.</summary>
internal static class Portable2DCalls
{
    /// <summary>
    /// The argument a call gives a parameter of the function it enters: the argument of the parameter, or for a receiver
    /// parameter the receiver, which a call through a union value passes as the case it runs; null for none.
    /// </summary>
    public static SdkPluginArgument? Argument(SdkPluginCall call, SdkPluginSymbol parameter) =>
        call.Arguments.FirstOrDefault(argument => argument.Parameter == parameter)
        ?? (parameter.IsReceiver ? call.Arguments.FirstOrDefault() : null);

    /// <summary>The argument a call gives its target's parameter at index.</summary>
    public static SdkPluginArgument Argument(SdkPluginCall call, int index) =>
        Argument(call, call.Target!.Parameters[index])
        ?? throw new SdkPluginContractException($"Portable2D: the call of {call.Target!.Name} gives its parameter {index} no argument.");
}

/// <summary>What one of the program's errors says and where; the <see cref="Portable2DReporter"/> of the part reports it.</summary>
internal sealed class Portable2DError(SdkPluginSourceSpan at, string message) : Exception(message)
{
    public SdkPluginSourceSpan At { get; } = at;
}

/// <summary>Reports a Portable2D generator's errors under its prefix, and whether it reported one.</summary>
internal sealed class Portable2DReporter(SdkPluginProgramAnalysis analysis, string prefix)
{
    public bool Reported { get; private set; }

    public void Report(SdkPluginSourceSpan at, string message)
    {
        analysis.Report(at, $"{prefix}: {message}");
        Reported = true;
    }

    /// <summary>What an error stops: the part that throws it reports it, and the analysis goes on with the next part.</summary>
    public T? Guard<T>(Func<T> part) where T : class
    {
        try
        {
            return part();
        }
        catch (Portable2DError error)
        {
            Report(error.At, error.Message);
            return null;
        }
    }

    public void Guard(Action part) => Guard<object>(() =>
    {
        part();
        return this;
    });
}

/// <summary>A scene, a layer and a type argument, and the runs a call with them enters through a generated document.</summary>
internal sealed record Portable2DLayerKey(SdkPluginSymbol Scene, string Layer, SdkPluginTypeReference Type, IReadOnlyList<SdkPluginRun> Functions);

/// <summary>
/// What a spawn call runs through the spawns document, which the view does not hold: the Spawn functions of its pool's
/// element type, its first type argument, for the call's scene, the argument after the pool, and the layer of the one
/// after it. The game analyzer's walk enters them at the call, from a state with no pending scene request, as the
/// document runs them only then; a Spawn function takes nothing of the call. Reported says whether the generator
/// reported an error.
/// </summary>
internal sealed record Portable2DLayerDispatch(
    IReadOnlySet<SdkPluginSymbol> Calls,
    IReadOnlyList<Portable2DLayerKey> Keys,
    bool Reported) : IPortable2DDispatch
{
    public static Portable2DLayerDispatch None { get; } = new(new HashSet<SdkPluginSymbol>(), [], Reported: false);

    public IEnumerable<Portable2DDispatched> Dispatched(SdkPluginCall call)
    {
        if (call.Target is not { } target || !Calls.Contains(target) || call.TypeArguments is not [var type, ..])
            return [];
        var scene = Portable2DCalls.Argument(call, target.Parameters[1])?.Symbol;
        var layer = Portable2DCalls.Argument(call, target.Parameters[2])?.Constant as string;
        var functions = Keys.FirstOrDefault(key => key.Scene == scene && key.Layer == layer && Portable2DTypes.Same(key.Type, type))?.Functions ?? [];
        return functions.Select(function => new Portable2DDispatched(function, new Dictionary<SdkPluginSymbol, SdkPluginArgument>()));
    }
}
