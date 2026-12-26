using RetroSharp.Core;
using RetroSharp.Parser;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Decides which parameters every call must supply as a value known at compile time, so its function is expanded at
/// each call and never emitted once as a shared body (#3050, #3760), and marks them
/// <see cref="ParameterSyntax.IsCompileTime"/>, the datum an expansion and a target's shared-body decision read. A
/// parameter is decided at compile time when it is a <c>string</c>, which no storage holds; when the condition of a
/// choice of strings its function leaves undecided reads it; when something outside the language reads it at compile
/// time, as a target reads an operand of its intrinsic's extern; or when an argument its function passes to a decided
/// parameter of a function it calls reads it. The set is a fixed point over the program's functions, so a function
/// that hands its parameter on to one that chooses a string by it is decided too. Once the folded program's choices
/// are decided (<see cref="Expand"/>), a function the language itself decides so becomes
/// <see cref="FunctionSyntax.IsInline"/>, as if the source wrote <c>inline</c>, so a program never needs it; an
/// <c>extern</c> is the target's intrinsic, whose string parameter is its compile-time operand, and stays as it is. A
/// choice whose condition reads none of its function's parameters is refused at the choice, in every function, called
/// or not: no call can decide it. One that also reads something else is refused where a call expands it
/// (<see cref="ParameterSubstitution.RequireStringsDecided"/>).
/// </summary>
internal static class CompileTimeParameters
{
    /// <summary>
    /// Whether <paramref name="function"/> is always expanded at every call site: written <c>inline</c>, decided so by
    /// the language, or carrying a parameter an external operation reads at compile time.
    /// </summary>
    public static bool AlwaysExpanded(FunctionSyntax function) =>
        function.IsInline || function.Parameters.Any(parameter => parameter.IsCompileTime);

    /// <summary>
    /// The program with each parameter marked as decided at compile time or not, as the fixed point decides it on
    /// this program: before the calls of the prepared program are expanded, which keep such a parameter substituted.
    /// </summary>
    public static ProgramSyntax Mark(ProgramSyntax program, Func<FunctionSyntax, IEnumerable<string>> readAtCompileTime) =>
        Mark(program, readAtCompileTime, markInline: false);

    /// <summary>
    /// The same on the folded program, whose constant conditions have selected their arms, where the marks are final:
    /// each function a parameter of which the language decides also becomes <c>inline</c>.
    /// </summary>
    public static ProgramSyntax Expand(ProgramSyntax program, Func<FunctionSyntax, IEnumerable<string>> readAtCompileTime)
    {
        foreach (var function in program.Functions)
        {
            var parameters = function.Parameters.Select(parameter => parameter.Name).ToHashSet(StringComparer.Ordinal);
            if (ParameterSubstitution.UndecidedStringChoices(function.Block).FirstOrDefault(choice => !ReadsAny(choice.Condition, parameters)) is { } undecidable)
            {
                throw ParameterSubstitution.StringChosenAtRunTime(undecidable);
            }
        }

        return Mark(program, readAtCompileTime, markInline: true);
    }

    private static ProgramSyntax Mark(
        ProgramSyntax program,
        Func<FunctionSyntax, IEnumerable<string>> readAtCompileTime,
        bool markInline)
    {
        var decided = Decided(ProgramFunctions.Of(program), readAtCompileTime);
        return program.With(functions: program.Functions
            .Select(function =>
            {
                var names = decided.GetValueOrDefault(function.Name);
                if (function.IsExtern && markInline)
                {
                    var slots = readAtCompileTime(function).ToHashSet(StringComparer.Ordinal);
                    return slots.Count == 0 ? function : function.WithParameters(function.Parameters
                        .Select(p => p.WithCompileTime(slots.Contains(p.Name))).ToList());
                }
                var updated = markInline && !function.IsInline && names?.ContainsValue(true) == true ? function.AsInline() : function;
                var parameters = updated.Parameters.Select(parameter => parameter.WithCompileTime(names?.ContainsKey(parameter.Name) == true)).ToList();
                return parameters.SequenceEqual(updated.Parameters) ? updated : updated.WithParameters(parameters);
            })
            .ToList());
    }

    // The functions with a body, by name, a parameter of which is decided at compile time, each with those parameters:
    // true for one the language decides, false for one only readAtCompileTime's operands reach.
    private static Dictionary<string, Dictionary<string, bool>> Decided(
        IReadOnlyDictionary<string, FunctionSyntax> functions,
        Func<FunctionSyntax, IEnumerable<string>> readAtCompileTime)
    {
        var decided = functions.Values.ToDictionary(
            function => function,
            function => readAtCompileTime(function).Select(name => (Name: name, ByLanguage: false))
                .Concat(function.Parameters.Where(parameter => parameter.Type == ExpressionTypes.StringType).Select(parameter => (parameter.Name, ByLanguage: true)))
                .GroupBy(parameter => parameter.Name, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Any(parameter => parameter.ByLanguage), StringComparer.Ordinal));
        var reads = functions.Values.ToDictionary(function => function, Reads);
        bool grew;
        do
        {
            grew = false;
            foreach (var function in functions.Values)
            {
                var parameters = function.Parameters.Select(parameter => parameter.Name).ToList();
                var found = reads[function].Choices.SelectMany(condition => ReadCount.RootsIn(condition).Select(name => (Name: name, ByLanguage: true)))
                    .Concat(reads[function].Calls
                        .SelectMany(call => functions.TryGetValue(call.Name, out var callee) ? DecidedArguments(call, callee, decided[callee]) : [])
                        .SelectMany(argument => ReadCount.RootsIn(argument.Value).Select(name => (Name: name, argument.ByLanguage))))
                    .Where(read => parameters.Contains(read.Name))
                    .ToList();
                foreach (var (name, byLanguage) in found)
                {
                    if (!decided[function].TryGetValue(name, out var known) || (byLanguage && !known))
                    {
                        decided[function][name] = byLanguage;
                        grew = true;
                    }
                }
            }
        }
        while (grew);

        return decided
            .Where(pair => !pair.Key.IsExtern && pair.Value.Count > 0)
            .ToDictionary(pair => pair.Key.Name, pair => pair.Value, StringComparer.Ordinal);
    }

    // The conditions of the choices of strings a function leaves undecided, and the calls it makes.
    private static (IReadOnlyList<ExpressionSyntax> Choices, IReadOnlyList<FunctionCall> Calls) Reads(FunctionSyntax function) =>
        (ParameterSubstitution.UndecidedStringChoices(function.Block).Select(choice => choice.Condition).ToList(),
            ArgumentCapture.CallCollector.Collect(function.Block));

    // The arguments a call passes to the callee's decided parameters, each with whether the language decides its parameter.
    private static IEnumerable<(ExpressionSyntax Value, bool ByLanguage)> DecidedArguments(FunctionCall call, FunctionSyntax callee, Dictionary<string, bool> decided)
    {
        var names = callee.Parameters.Select(parameter => parameter.Name).ToList();
        return ArgumentBinding.Slots(names, call.Parameters.ToList())
            .Where(slot => decided.ContainsKey(names[slot.Slot]))
            .Select(slot => (slot.Value, decided[names[slot.Slot]]));
    }

    private static bool ReadsAny(ExpressionSyntax expression, IReadOnlySet<string> names) =>
        ReadCount.RootsIn(expression).Overlaps(names);
}
