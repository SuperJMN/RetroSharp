using RetroSharp.Core;
using RetroSharp.Parser;

namespace RetroSharp.Language.Frontend;

/// <summary>
/// Owns target-neutral language validation, normalization, specialization, and erasure.
/// </summary>
public interface ILanguageFrontend
{
    /// <summary>
    /// Closes and erases authored language abstractions before SDK processing needs concrete identities and layouts.
    /// <paramref name="specializations"/> gives the program's explicit specializations, as C++'s: by the name of a
    /// function of the program, the generic function it specializes for the types its own signature closes the
    /// generic's to, whose call that closes the generic to them runs its body; such a function is not emitted itself.
    /// <paramref name="binding"/> is the bind of the program the types of <paramref name="program"/> were lowered from:
    /// each of its calls, steps, functions and elements stands for a node of that program (<see cref="NameBinding.BoundNodeOf"/>),
    /// and the preparation records in it the instance each closed generic body was closed under (<see cref="NameBinding.InstanceOf"/>)
    /// and the ref methods it lowers, whose bodies the finalization judges (<see cref="NameBinding.RefMethods"/>).
    /// <paramref name="validateCalls"/> checks calls once each names its concrete function and before its result
    /// participates in type inference, so a misplaced compile-time call can be diagnosed at the call itself.
    /// </summary>
    AuthoredProgramPreparation PrepareAuthoredProgram(
        ProgramSyntax program,
        NameBinding binding,
        IReadOnlyDictionary<string, string>? specializations = null,
        Action<ProgramSyntax>? validateCalls = null);

    /// <summary>
    /// Validates and normalizes code generated or rewritten by the SDK into the target-ready language subset.
    /// <paramref name="binding"/> is the bind the program was prepared with: each call, step, function and element of the
    /// finalized program stands for a node of the bound program or is one a pass generated.
    /// </summary>
    TargetProgramFinalization FinalizeGeneratedProgram(ProgramSyntax program, NameBinding binding);
}

/// <summary>
/// A concrete authored program whose generic templates, interface conformance, nominal unions,
/// and statement-bodied value helper calls have been erased.
/// </summary>
public sealed class AuthoredProgramPreparation
{
    internal AuthoredProgramPreparation(
        ProgramSyntax program,
        IReadOnlyList<Diagnostic> warnings,
        ConstantNames? names,
        IReadOnlyDictionary<string, TrackedStorageLayout>? trackedStorageLayouts = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        Program = program;
        Warnings = warnings;
        TrackedStorageLayouts = trackedStorageLayouts ?? new Dictionary<string, TrackedStorageLayout>(StringComparer.Ordinal);
        LanguageFrontendPostconditions.AssertErasedLanguageAbstractions(Program, names);
    }

    public ProgramSyntax Program { get; }

    /// <summary>The constructs that compile but cost enough to name, one warning at each, in the order the program spells them.</summary>
    public IReadOnlyList<Diagnostic> Warnings { get; }

    /// <summary>Source storage layouts recorded before union erasure for tracked static storage roots.</summary>
    public IReadOnlyDictionary<string, TrackedStorageLayout> TrackedStorageLayouts { get; }
}

/// <summary>
/// A target-ready program that satisfies the complete target-neutral language contract: generic
/// templates, interface conformance, nominal unions, and statement-bodied value helper
/// calls are absent.
/// </summary>
public sealed class TargetProgramFinalization
{
    internal TargetProgramFinalization(ProgramSyntax program, IReadOnlyDictionary<string, IReadOnlyList<byte>> constArrayTables)
    {
        ArgumentNullException.ThrowIfNull(program);
        Program = program;
        ConstArrayTables = constArrayTables;
        LanguageFrontendPostconditions.AssertErasedLanguageAbstractions(Program, names: null);
    }

    public ProgramSyntax Program { get; }

    /// <summary>
    /// The bytes of each const array a runtime index reads, by the name of the lookup the program calls
    /// with the index: a target places them in ROM and reads the element there.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<byte>> ConstArrayTables { get; }
}

/// <summary>
/// One parsed language source used by repository-wide semantic audits.
/// </summary>
public sealed record LanguageSourceProgram(string Name, ProgramSyntax Program, bool IsGenerated = false);
