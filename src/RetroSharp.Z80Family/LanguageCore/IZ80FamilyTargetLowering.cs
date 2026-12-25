namespace RetroSharp.Z80Family;

using RetroSharp.Parser;
using RetroSharp.Sdk;

/// <summary>
/// What the Z80-family language core asks of its target (ADR 0004): hardware-backed calls, values
/// the target keeps in fixed memory or knows at compile time, and where subroutines and placed tables
/// are reached. Bank switching and restoring stays
/// behind these members. <see cref="Z80FamilyLanguageCompiler"/> reaches target hardware only
/// through this port; the opposite direction, the core services the target's SDK lowerers use, is
/// the target's own lowering context.
/// </summary>
internal interface IZ80FamilyTargetLowering : ICallExpansion
{
    /// <summary>Runtime parameters of a resource declaration, or null for an ordinary function.</summary>
    IReadOnlyList<int>? ResourceOperands(FunctionSyntax function) => null;

    /// <summary>
    /// Lowers a statement call the target owns: SDK, audio and world calls and target intrinsics.
    /// Returns <see langword="false"/> when the call is not the target's, and throws for a target
    /// intrinsic the target does not lower.
    /// </summary>
    bool TryEmitCall(FunctionCall call);

    /// <summary>
    /// Lowers a value call the target owns that returns a byte, leaving it in A. The core asks for a word intrinsic
    /// through <see cref="TryEmitWordValueCall"/> instead, in a byte context too.
    /// </summary>
    bool TryEmitValueCall(FunctionCall call);

    /// <summary>Lowers a word-returning target intrinsic, leaving its result in HL.</summary>
    bool TryEmitWordValueCall(FunctionCall call);

    /// <summary>Rejects storing a target value in a destination type too narrow for it.</summary>
    void ValidateNarrowing(ExpressionSyntax expression, string destinationType);

    /// <summary>Whether the target placed this table out of direct view.</summary>
    bool RequiresTableReader(string label) => false;

    /// <summary>Read through the target's placement helper, index and result in A.</summary>
    void EmitPlacedTableByteRead(string label) =>
        throw new RetroSharp.Core.InternalCompilerError("Missing reader for a table outside direct view.");

    /// <summary>
    /// Intercepts a call that passes text to a sink, emitting its children through <paramref name="emit"/> when an
    /// extension handles it; returns <see langword="false"/> to use the shared default order (#3404).
    /// </summary>
    bool TryEmitTextSinkCall(TextSinkCallSyntax call, Action emit);
}
