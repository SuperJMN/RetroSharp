using RetroSharp.Core;

namespace RetroSharp.Language.Frontend;

internal static class FunctionContractValidator
{
    // A function marked pure with a body promises what its fact must show: it writes nothing its caller can see
    // (#3415), and so does the implementation of a pure requirement, marked or not. An extern's pure is the promise
    // itself, with no body to check.
    public static IReadOnlyList<Diagnostic> ValidateProgram(ProgramSyntax program, IReadOnlyList<PureImplementation> pureImplementations)
    {
        var effects = ProgramEffects.Of(program);
        var spellings = StaticMethodSpellings.Build(program);
        var marked = program.Functions
            .Where(function => function is { IsPure: true, IsExtern: false } && !effects.IsPure(function))
            .Select(function => Contract(
                effects.FirstVisibleWrite(function)?.Span ?? function.Span,
                $"pure function '{spellings.Spell(function.Name)}' writes outside its own locals here; a pure function writes only its locals and its by-value parameters, so write to a local and return it, or remove 'pure'."));
        return PureImplementation.Unmet(program, pureImplementations, effects).Concat(marked).Distinct().ToList();
    }

    private static Diagnostic Contract(SourceSpan location, string message) =>
        Diagnostics.At(location, DiagnosticCodes.FunctionContractViolation, message);
}
