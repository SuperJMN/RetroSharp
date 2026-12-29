using RetroSharp.LanguageServer;

namespace RetroSharp.Cli;

/// <summary>
/// A build diagnostic as terminals and editor problem matchers read it: <c>path:line:column: error RS1234: message</c>,
/// <c>path: error RS1234: message</c> when it is about the whole program, and <c>error RS1234: message</c> when the
/// compiler gives it no place, never one guessed from its message. An error the compiler words as text has no code, so it
/// reads <c>error: message</c>. <c>warning</c> takes the place of <c>error</c> for a warning. Lines and columns count from 1.
/// </summary>
internal sealed record BuildDiagnostic(string? Path, TextPosition? Position, string Message, DiagnosticSeverity Severity = DiagnosticSeverity.Error, string Code = "")
{
    /// <summary>The secondary places that explain it, each printed under it as <c>path:line:column: note: message</c>.</summary>
    public IReadOnlyList<BuildDiagnostic> Notes { get; init; } = [];

    public override string ToString() => string.Join(Environment.NewLine, Notes.Select(note => note.ToString(note: true)).Prepend(ToString(note: false)));

    private string ToString(bool note)
    {
        var kind = note ? "note" : Severity == DiagnosticSeverity.Warning ? "warning" : "error";
        var label = Code.Length > 0 && !note ? $"{kind} {Code}" : kind;
        return Position is { } position
            ? $"{Path}:{position.Line + 1}:{position.Column + 1}: {label}: {Message}"
            : Path is null ? $"{label}: {Message}" : $"{Path}: {label}: {Message}";
    }
}

/// <summary>
/// Prints build errors and warnings where the compiler placed them, in the author's own files; a diagnostic without a
/// place is printed without one.
/// </summary>
internal static partial class BuildDiagnostics
{
    /// <summary>A diagnostic as a build prints it: at the place it carries, which is the author's own, or with none.</summary>
    internal static BuildDiagnostic Place(CheckDiagnostic diagnostic) =>
        new(diagnostic.Path is { } path ? DisplayPath(path) : null, diagnostic.Range?.Start, diagnostic.Message, diagnostic.Severity, diagnostic.Code)
        {
            Notes = diagnostic.Notes.Select(note => new BuildDiagnostic(DisplayPath(note.Path), note.Range?.Start, note.Message)).ToArray(),
        };

    /// <summary>
    /// Writes a failure a command ends with: the diagnostics of a <see cref="RetroSharp.Core.CompilerDiagnosticException"/>
    /// where they are placed, any other exception as its message.
    /// </summary>
    internal static void WriteCommandFailure(Exception error, string primaryPath, TextWriter writer, bool verbose = false)
    {
        if (error is RetroSharp.Core.CompilerDiagnosticException diagnosed)
        {
            Write(diagnosed.Diagnostics.Select(diagnostic => CheckDiagnostic.From(diagnostic, primaryPath)), writer);
            if (verbose && error.InnerException is { } cause) writer.WriteLine(cause);
        }
        else
        {
            writer.WriteLine(verbose ? error.ToString() : error.Message);
        }
    }

    /// <summary>Writes each diagnostic where it is placed (<see cref="Place"/>), one per line.</summary>
    internal static void Write(IEnumerable<CheckDiagnostic> diagnostics, TextWriter writer)
    {
        foreach (var diagnostic in diagnostics)
        {
            writer.WriteLine(Place(diagnostic));
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\s+")]
    private static partial System.Text.RegularExpressions.Regex Whitespace();

    /// <summary>
    /// Places each compiler storage slot at the node it reserves storage for, from the span the compiler kept: as
    /// <c>path:line:column</c> with the path relative to the directory of the source file or project built, so the
    /// report does not depend on where the checkout or the current directory is, and quotes the construct as the
    /// source spells it there. A slot whose span is not in one of the program's source files
    /// (<paramref name="sourcePaths"/>), such as the SDK's source, keeps no position and the construct as lowered.
    /// </summary>
    internal static Func<RetroSharp.Sdk.CompilerModel.CompilerStorageSlot, RetroSharp.Sdk.CompilerModel.CompilerStorageSlot> PlaceStorage(
        string primaryPath,
        IReadOnlyList<string>? sourcePaths)
    {
        var root = Path.GetDirectoryName(Path.GetFullPath(primaryPath))!;
        var own = (sourcePaths ?? []).Select(Path.GetFullPath).ToHashSet(StringComparer.Ordinal);
        return slot =>
        {
            if (slot.Span.Document is not { } file || !own.Contains(Path.GetFullPath(file.Path)))
            {
                return slot;
            }

            var start = file.PositionOf(slot.Span.Start);
            return slot with
            {
                Position = $"{Path.GetRelativePath(root, file.Path).Replace(Path.DirectorySeparatorChar, '/')}:{start.Line + 1}:{start.Column + 1}",
                Construct = Whitespace().Replace(file.Text.Substring(slot.Span.Start, slot.Span.Length), " "),
            };
        };
    }

    /// <summary>
    /// Writes what a target build did: the errors that carry their own place first, the outputs it wrote, each error
    /// the compiler worded as text as one error with no position, and its warnings.
    /// </summary>
    internal static void Write(TargetBuildResult build, string primaryPath, TextWriter stderr)
    {
        Write(build.Diagnostics.Select(diagnostic => CheckDiagnostic.From(diagnostic, primaryPath)), stderr);
        foreach (var output in build.Outputs)
        {
            stderr.WriteLine(output);
        }

        foreach (var error in build.Errors)
        {
            stderr.WriteLine(new BuildDiagnostic(null, null, error));
        }

        Write(build.Warnings.Select(diagnostic => CheckDiagnostic.From(diagnostic, primaryPath)), stderr);
    }

    /// <summary>A path inside the current directory relative to it, as typed paths already are; any other path whole.</summary>
    internal static string DisplayPath(string path)
    {
        if (!Path.IsPathRooted(path))
        {
            return path;
        }

        var relative = Path.GetRelativePath(Directory.GetCurrentDirectory(), path);
        return Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? path
            : relative;
    }
}
