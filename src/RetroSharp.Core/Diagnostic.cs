namespace RetroSharp.Core;

/// <summary>A place that explains a diagnostic without being where it happens, such as the declaration that names the resource file an error is in.</summary>
public sealed record DiagnosticNote(SourceSpan Location, string Message);

/// <summary>
/// A diagnostic: what it says and where. <paramref name="Subject"/> names the declared resource a warning about the
/// program (<see cref="SourceSpan.Program"/>) is about, so that <see cref="ProgramLocations"/> places it on that declaration.
/// <paramref name="Notes"/> are the secondary places that explain it.
/// </summary>
public sealed record Diagnostic(string Code, DiagnosticSeverity Severity, string Message, SourceSpan Location, string? Subject = null)
{
    public IReadOnlyList<DiagnosticNote> Notes { get; init; } = [];
}

/// <summary>A compile error that carries its diagnostics; its message is theirs, one per line.</summary>
public class CompilerDiagnosticException(IReadOnlyList<Diagnostic> diagnostics, Exception? inner = null)
    : InvalidOperationException(string.Join(Environment.NewLine, diagnostics.Select(diagnostic => diagnostic.Message)), inner)
{
    public CompilerDiagnosticException(Diagnostic diagnostic) : this([diagnostic])
    {
    }

    public IReadOnlyList<Diagnostic> Diagnostics { get; } = diagnostics;

    /// <summary>This error with <paramref name="notes"/> added to each of its diagnostics.</summary>
    public CompilerDiagnosticException WithNotes(IReadOnlyList<DiagnosticNote> notes) =>
        notes.Count == 0 ? this : new(Diagnostics.Select(diagnostic => diagnostic with { Notes = [.. diagnostic.Notes, .. notes] }).ToList(), InnerException);
}

/// <summary>A broken invariant of the compiler itself, not an error in the program being compiled.</summary>
public sealed class InternalCompilerError(string message) : InvalidOperationException(message);

public static class Diagnostics
{
    /// <summary>An error at a place, for a pass that collects several before it throws them together.</summary>
    public static Diagnostic At(SourceSpan location, string code, string message) =>
        new(code, DiagnosticSeverity.Error, message, location);

    /// <summary>A warning at a place, or at <see cref="SourceSpan.Program"/> when it describes the whole program.</summary>
    public static Diagnostic Warning(SourceSpan location, string code, string message) =>
        new(code, DiagnosticSeverity.Warning, message, location);

    /// <summary>A warning about the whole program, which no line of it causes.</summary>
    public static Diagnostic Warning(string code, string message) => Warning(SourceSpan.Program, code, message);

    /// <summary>
    /// A warning about one declared resource, placed on its declaration once the program is known;
    /// with no <paramref name="resource"/> it is a warning about the whole program, placed at its entry.
    /// </summary>
    public static Diagnostic ResourceWarning(string? resource, string code, string message) =>
        Warning(SourceSpan.Program, code, message) with { Subject = resource };

    public static CompilerDiagnosticException Error(SourceSpan location, string code, string message, Exception? inner = null) =>
        new([At(location, code, message)], inner);

    /// <summary>
    /// The error a pass throws when it found <paramref name="errors"/>, in the order found, each once; none is no error.
    /// A check that meets one tree in several places, such as an interface member's body in each type that takes it,
    /// finds the same error (place, code and message) each time.
    /// </summary>
    public static void ThrowIfAny(IReadOnlyCollection<Diagnostic> errors)
    {
        if (errors.Count != 0)
        {
            throw new CompilerDiagnosticException(errors.DistinctBy(error => (error.Location, error.Code, error.Message)).ToList());
        }
    }
}
