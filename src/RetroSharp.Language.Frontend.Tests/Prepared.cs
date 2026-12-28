namespace RetroSharp.Language.Frontend.Tests;

// A parsed program bound, its types lowered and prepared with that bind, as the SDK's preparation runs them.
internal static class Prepared
{
    public static AuthoredProgramPreparation Of(ProgramSyntax program, WholeProgram? whole = null)
    {
        var binding = LanguageFrontend.Bind(program, whole);
        return LanguageFrontend.Default.PrepareAuthoredProgram(LanguageFrontend.LowerAggregates(binding), binding);
    }

    // The program prepared as Of prepares it, then finalized with the same bind, as the SDK's finalization runs it.
    public static TargetProgramFinalization Finalized(ProgramSyntax program, WholeProgram? whole = null) =>
        Finalized(LanguageFrontend.Bind(program, whole));

    // The bound program prepared and finalized with its bind, which the caller keeps to ask it of the result.
    public static TargetProgramFinalization Finalized(NameBinding binding)
    {
        var prepared = LanguageFrontend.Default.PrepareAuthoredProgram(LanguageFrontend.LowerAggregates(binding), binding).Program;
        return LanguageFrontend.Default.FinalizeGeneratedProgram(prepared, binding);
    }

    // The program bound, its types lowered and finalized with that bind, unprepared: what the finalization alone judges.
    public static TargetProgramFinalization FinalizedUnprepared(ProgramSyntax program)
    {
        var binding = LanguageFrontend.Bind(program);
        return LanguageFrontend.Default.FinalizeGeneratedProgram(LanguageFrontend.LowerAggregates(binding), binding);
    }
}
