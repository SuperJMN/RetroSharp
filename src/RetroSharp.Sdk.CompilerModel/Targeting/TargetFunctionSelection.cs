using RetroSharp.Core;

namespace RetroSharp.Sdk.CompilerModel;

/// <summary>
/// The functions target selection removed from the program: declared, but only with <c>[target]</c> variants for other
/// targets, and the raw calls of other targets the program makes without a declaration. A target that meets a call of
/// one while it emits code, so code that runs, reports it here by the names its author wrote; code the target does not
/// emit never reaches it.
/// </summary>
public sealed class TargetFunctionSelection
{
    private readonly string targetId;
    private readonly IReadOnlySet<string> removed;
    private readonly Func<string, string> spell;
    private readonly Lazy<IReadOnlySet<string>> projectFunctions;

    /// <param name="spell">A function's name as its author calls it, from its lowered name.</param>
    /// <param name="projectFunctions">The lowered names of the functions the project declares itself; read only for an error.</param>
    public TargetFunctionSelection(
        string targetId,
        IReadOnlySet<string> removed,
        Func<string, string> spell,
        Func<IReadOnlySet<string>> projectFunctions)
    {
        this.targetId = targetId;
        this.removed = removed;
        this.spell = spell;
        this.projectFunctions = new Lazy<IReadOnlySet<string>>(projectFunctions);
    }

    /// <summary>
    /// The error for a call of <paramref name="callee"/>, in <paramref name="caller"/>, that the target cannot emit: a
    /// diagnostic at <paramref name="at"/> when target selection removed the function. The frontend rejects a call of a
    /// function the program does not declare, so any other callee is a compiler defect.
    /// </summary>
    public Exception UnsupportedCall(SourceSpan at, string callee, string caller)
    {
        if (!removed.Contains(callee))
        {
            return InternalError(targetId, callee);
        }

        return Diagnostics.Error(at, DiagnosticCodes.TargetVariantMissing,
            $"'{spell(callee)}' has no variant for target '{targetId}', called in function '{spell(caller)}'. " +
            (projectFunctions.Value.Contains(callee)
                ? $"Add a [target(\"{targetId}\")] variant of it or remove '{targetId}' from the project's targets."
                : $"Call it only where the target has it or remove '{targetId}' from the project's targets."));
    }

    /// <summary>The error for a call a target meets that no function of the program or lowering of the target takes.</summary>
    public static Exception InternalError(string targetId, string callee) => new InternalCompilerError(
        $"Internal compiler error: target '{targetId}' met a call of '{callee}', which the program does not declare and the target does not lower.");
}
