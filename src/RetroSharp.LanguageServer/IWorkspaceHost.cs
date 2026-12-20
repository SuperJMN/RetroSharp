namespace RetroSharp.LanguageServer;

public enum WorkspaceLayoutKind
{
    /// <summary>A file listed in the <c>sources</c> of a <c>retrosharp.json</c> project.</summary>
    Project,

    /// <summary>A file that no project lists; it compiles on its own for the default targets.</summary>
    StandaloneSource,

    /// <summary>A file listed in the <c>sources</c> of a <c>retrosharp-library.json</c> package. It is only parsed, never compiled alone.</summary>
    Library,
}

/// <summary>
/// The files that compile together with a source file: the program sources in project order and the
/// source files of the libraries they can reference.
/// </summary>
/// <param name="Key">The project or library manifest, or the source itself for a standalone file.</param>
public sealed record WorkspaceLayout(
    string Key,
    WorkspaceLayoutKind Kind,
    IReadOnlyList<string> SourcePaths,
    IReadOnlyList<string> LibrarySourcePaths)
{
    /// <summary>
    /// The namespace, name by name, that a project or library with <c>namespaceMode</c> <c>"physical"</c> gives each of its
    /// sources, by path; a source it does not list is in no namespace.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Namespaces { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>The root namespaces of the physical libraries, such as <c>RetroSharp.Portable2D</c>, which every source opens as an import opens its library.</summary>
    public IReadOnlyList<string> NamespaceRoots { get; init; } = [];
}

/// <summary>A secondary place of a diagnostic: the file and range, with what it explains.</summary>
public sealed record CheckNote(string Path, TextRange? Range, string Message)
{
    public static CheckNote? From(DiagnosticNote note) => Place(note.Location) is var (path, range) ? new(path, range, note.Message) : null;

    /// <summary>The file and range of a span in a file on disk; the range is null for a span that is the whole file. A virtual document (<see cref="SourceFile.IsVirtual"/>) is no place.</summary>
    internal static (string Path, TextRange? Range)? Place(SourceSpan span) =>
        span.Document is { IsVirtual: false } document
            ? (document.Path, span.IsWholeFile ? null : TextRange.Of(span))
            : null;
}

/// <summary>
/// A compiler diagnostic as the check reports it and the language server publishes it: its code and message, and
/// where the author wrote it when that is a real file (the full path and the exact range); a virtual document is no place.
/// A path without a range is the whole file: where a program diagnostic lies, in the file or manifest that was compiled,
/// or a resource file that is not text. <see cref="Notes"/> are the secondary places that explain it.
/// </summary>
public sealed record CheckDiagnostic(string Code, DiagnosticSeverity Severity, string Message, string? Path = null, TextRange? Range = null)
{
    public IReadOnlyList<CheckNote> Notes { get; init; } = [];

    /// <param name="programPath">The source or project that was compiled, where a diagnostic about the whole program lies.</param>
    public static CheckDiagnostic From(Diagnostic diagnostic, string? programPath = null)
    {
        var notes = diagnostic.Notes.Select(CheckNote.From).OfType<CheckNote>().ToArray();
        return CheckNote.Place(diagnostic.Location) is var (path, range)
            ? new(diagnostic.Code, diagnostic.Severity, diagnostic.Message, path, range) { Notes = notes }
            : new(diagnostic.Code, diagnostic.Severity, diagnostic.Message, diagnostic.Location.IsProgram ? programPath : null) { Notes = notes };
    }

    public bool Equals(CheckDiagnostic? other) =>
        other is not null && Code == other.Code && Severity == other.Severity && Message == other.Message && Path == other.Path
        && Range == other.Range && Notes.SequenceEqual(other.Notes);

    public override int GetHashCode() => HashCode.Combine(Code, Severity, Message, Path, Range, Notes.Count);
}

/// <summary>
/// The outcome of compiling a layout for one target: compiler errors as the compiler words them, and
/// <see cref="Diagnostics"/> for the errors and warnings that are born as diagnostics, which the list does not repeat.
/// </summary>
public sealed record TargetCheck(string Target, IReadOnlyList<string> Errors)
{
    public IReadOnlyList<CheckDiagnostic> Diagnostics { get; init; } = [];

    public bool HasErrors() => Errors.Count > 0 || Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
}

/// <param name="Error">A failure before any target compiled, such as an invalid project manifest.</param>
public sealed record CheckReport(IReadOnlyList<TargetCheck> Targets, string? Error)
{
    /// <summary>The errors before any target compiled that are born as diagnostics.</summary>
    public IReadOnlyList<CheckDiagnostic> Diagnostics { get; init; } = [];

    public bool Failed() => Error is not null || Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error) || Targets.Any(target => target.HasErrors());

    /// <summary>
    /// What the targets report, each once, in the order first reported: an error worded as text as a diagnostic with no
    /// code or place. One that only some of several targets report names them first, as in <c>[nes] message</c>.
    /// </summary>
    public IEnumerable<CheckDiagnostic> TargetDiagnostics() =>
        Targets
            .SelectMany(target => target.Errors.Select(message => new CheckDiagnostic("", DiagnosticSeverity.Error, message))
                .Concat(target.Diagnostics)
                .Select(diagnostic => (Diagnostic: diagnostic, target.Target)))
            .GroupBy(item => item.Diagnostic)
            .Select(group =>
            {
                var targets = group.Select(item => item.Target).Distinct(StringComparer.Ordinal).ToArray();
                return targets.Length < Targets.Count
                    ? group.Key with { Message = $"[{string.Join(", ", targets)}] {group.Key.Message}" }
                    : group.Key;
            });
}

/// <summary>
/// What the language server needs from the compiler host: which files compile with a source file, and
/// the result of compiling them. The server itself only parses.
/// </summary>
public interface IWorkspaceHost
{
    /// <summary>
    /// The files that compile with <paramref name="sourcePath"/>. Throws a <see cref="RetroSharp.Core.CompilerDiagnosticException"/>
    /// when a file it reads holds an error of the author's, and an <see cref="IOException"/> or
    /// <see cref="UnauthorizedAccessException"/> when a file it reads or writes is not available; the server then lays the
    /// file out alone.
    /// </summary>
    WorkspaceLayout ResolveLayout(string sourcePath);

    /// <param name="defaultTargets">The targets to compile a standalone source for; projects compile the targets they declare.</param>
    Task<CheckReport> CheckAsync(WorkspaceLayout layout, IReadOnlyList<string> defaultTargets, CancellationToken cancellationToken);
}
