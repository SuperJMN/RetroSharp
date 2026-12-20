namespace RetroSharp.Sdk;

using RetroSharp.Core;

/// <summary>A target constant's value an analyzer declares (<c>SdkPluginProgramAnalysis.DeclareConstant</c>), by its lowered name, and where.</summary>
public sealed record SdkDeclaredConstant(string Name, int Value, SourceSpan At);

/// <summary>
/// The values of the target's constants the program is bound with, round by round, as its analyses decide them (#3370).
/// The first round binds the values the target gives; the next binds those with what the run over it declared, until a
/// run declares the values it was bound with, which hold. Roslyn's generators cannot change the compilation's constants;
/// here the playfield's height is a fact of the program that games read at no run-time cost, so the constants the
/// analyses decide settle by this one fixed point. Values that repeat an earlier round never hold, and nor do values
/// still changing after one round for each constant and one to confirm, the most an acyclic chain of constants needs.
/// </summary>
public sealed class SdkConstantRounds(TargetConstants constants, IReadOnlyDictionary<string, int> target)
{
    private readonly List<IReadOnlyDictionary<string, int>> rounds = [target];

    // The last declaration of each constant a run declared, which a run that no longer declares it leaves to the target.
    private readonly Dictionary<string, SourceSpan> declarations = new(StringComparer.Ordinal);

    /// <summary>The values the target gives the constants, which an analyzer reads (<c>SdkPluginProgramAnalysis.TargetConstant</c>).</summary>
    public IReadOnlyDictionary<string, int> Target => target;

    /// <summary>The values the program is bound with this round.</summary>
    public IReadOnlyDictionary<string, int> Bound => rounds[^1];

    /// <summary>
    /// Why the values never hold: an error at the last declaration of the constant that changed last, which names it, the
    /// values the runs gave it, and the constants whose values changed between the last two runs; null while they may.
    /// </summary>
    public CompilerDiagnosticException? Error { get; private set; }

    /// <summary>
    /// Takes what the run over <see cref="Bound"/> declared, in the order it declared them, and tells whether the program
    /// must be bound and analyzed again, with the new <see cref="Bound"/>: not when the values hold, nor when they never
    /// do (<see cref="Error"/>).
    /// </summary>
    public bool Again(IReadOnlyList<SdkDeclaredConstant> declared)
    {
        var next = target.ToDictionary(StringComparer.Ordinal);
        foreach (var constant in declared)
        {
            next[constant.Name] = constant.Value;
            declarations[constant.Name] = constant.At;
        }

        if (Same(next, Bound))
        {
            return false;
        }

        if (rounds.Any(round => Same(next, round)) || rounds.Count > target.Count)
        {
            Error = NeverHolds(next, declared);
            return false;
        }

        rounds.Add(next);
        return true;
    }

    // The constant that changed last: the last this run declared with another value, or else one it no longer declares,
    // which goes back to the target's value.
    private CompilerDiagnosticException NeverHolds(IReadOnlyDictionary<string, int> next, IReadOnlyList<SdkDeclaredConstant> declared)
    {
        var changed = declared.LastOrDefault(constant => constant.Value != Bound[constant.Name])?.Name
            ?? next.Keys.First(name => next[name] != Bound[name]);
        var values = rounds.Skip(1).Append(next).Select(round => round[changed]);
        var inputs = string.Join(" and ", Bound.Keys.Where(name => Bound[name] != rounds[^2][name]).Select(constants.Words));
        return Diagnostics.Error(
            declarations[changed],
            DiagnosticCodes.SdkArgumentForm,
            $"The program's analyses never settle {constants.Words(changed)}: they give it {string.Join(", then ", values)}, run by run, "
            + $"and {inputs} changed between the last two runs; decide it here from values that do not change with {inputs}.");
    }

    private static bool Same(IReadOnlyDictionary<string, int> one, IReadOnlyDictionary<string, int> other) =>
        one.All(entry => other[entry.Key] == entry.Value);
}
