using RetroSharp.Core;

namespace RetroSharp.Sdk.CompilerModel;

/// <summary>
/// Calls for which only other targets have candidates. A target reports one here when it emits the call,
/// so an unreachable function or a branch folded away never gives an error.
/// </summary>
public sealed class TargetFunctionSelection(
    string targetId,
    IReadOnlyDictionary<string, (string Name, bool IsAuthored)> missingVariants,
    Func<string, string> spell)
{
    /// <summary>
    /// The error for a call of <paramref name="callee"/>, in <paramref name="caller"/>, that the target cannot emit: a
    /// diagnostic at <paramref name="at"/> when target selection removed the function. The frontend rejects a call of a
    /// function the program does not declare, so any other callee is a compiler defect.
    /// </summary>
    public Exception UnsupportedCall(SourceSpan at, string callee, string caller)
    {
        if (!missingVariants.TryGetValue(callee, out var missing))
        {
            return InternalError(targetId, callee);
        }

        return Diagnostics.Error(at, DiagnosticCodes.TargetVariantMissing,
            $"'{spell(missing.Name)}' has no variant for target '{targetId}', called in function '{caller}'. " +
            (missing.IsAuthored
                ? $"Add a [target(\"{targetId}\")] variant of it or remove '{targetId}' from the project's targets."
                : $"Call it only where the target has it or remove '{targetId}' from the project's targets."));
    }

    /// <summary>The error for a call a target meets that no function of the program or lowering of the target takes.</summary>
    public static Exception InternalError(string targetId, string callee) => new InternalCompilerError(
        $"Internal compiler error: target '{targetId}' met a call of '{callee}', which the program does not declare and the target does not lower.");
}
