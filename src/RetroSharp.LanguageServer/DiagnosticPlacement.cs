namespace RetroSharp.LanguageServer;

/// <summary>A diagnostic ready to publish: the file and range the protocol needs, with the message shown there.</summary>
internal sealed record LocatedDiagnostic(string Path, TextRange Range, string Message, DiagnosticSeverity Severity)
{
    /// <summary>The secondary places that explain it, passed through as the diagnostic carries them.</summary>
    public IReadOnlyList<CheckNote> Notes { get; init; } = [];
}

/// <summary>
/// Puts what a check reported where the protocol needs it. A diagnostic keeps the place the compiler gave it: its file
/// and range, or the start of its file when it has a path alone. One that has no place at all, such as an error the
/// compiler words as text, goes to the start of the program's file (<see cref="WorkspaceLayout.Key"/>: the project
/// manifest, or the source of a standalone file) and says so; a position is never guessed from its message.
/// </summary>
internal static class DiagnosticPlacement
{
    internal const string NoPosition = " (the compiler gives no source position for this diagnostic)";

    private static readonly TextRange Start = new(new TextPosition(0, 0), new TextPosition(0, 0));

    internal static IReadOnlyList<LocatedDiagnostic> Place(CheckReport report, WorkspaceLayout layout)
    {
        var reported = report.Error is { } error ? [new CheckDiagnostic("", DiagnosticSeverity.Error, error)] : Array.Empty<CheckDiagnostic>();
        return reported.Concat(report.Diagnostics).Concat(report.TargetDiagnostics()).Select(diagnostic => Place(diagnostic, layout)).ToArray();
    }

    private static LocatedDiagnostic Place(CheckDiagnostic diagnostic, WorkspaceLayout layout) =>
        new(diagnostic.Path ?? layout.Key, diagnostic.Range ?? Start, diagnostic.Path is null ? diagnostic.Message + NoPosition : diagnostic.Message, diagnostic.Severity)
        {
            Notes = diagnostic.Notes,
        };
}
