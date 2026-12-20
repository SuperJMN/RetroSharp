namespace RetroSharp.Core;

/// <summary>
/// The places of the authored program that warnings with no line of their own take (<see cref="SourceSpan.Program"/>):
/// the declaration of the resource a warning is about, otherwise the program's entry point. Resolved once from the
/// authored program; where there is none, as for source compiled from a string, such a warning stays without a place.
/// </summary>
public sealed class ProgramLocations(
    SourceSpan entry,
    IReadOnlyDictionary<string, SourceSpan> declarations,
    ILookup<string, DeclaredResourceFile>? files = null)
{
    public static ProgramLocations None { get; } = new(default, new Dictionary<string, SourceSpan>());

    public Diagnostic Place(Diagnostic diagnostic) =>
        !diagnostic.Location.IsProgram
            ? diagnostic
            : diagnostic with { Location = diagnostic.Subject is { } resource && declarations.TryGetValue(resource, out var declaration) ? declaration : entry };

    public IEnumerable<Diagnostic> Place(IEnumerable<Diagnostic> diagnostics) => diagnostics.Select(Place);

    /// <summary>
    /// An error in a resource file the program declares, with a note at the declaration that names the file, so that the
    /// author who reads the file's error finds the line of the program that brought it in. An error elsewhere is as it was.
    /// </summary>
    public CompilerDiagnosticException Annotate(CompilerDiagnosticException error)
    {
        var annotated = error.Diagnostics.Select(Annotate).ToList();
        return annotated.SequenceEqual(error.Diagnostics) ? error : new(annotated);
    }

    /// <summary>
    /// What <paramref name="read"/> makes of the program's resource files, such as a target's video program: an error in
    /// one of them also points at the declaration that names it.
    /// </summary>
    public T Read<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (CompilerDiagnosticException error)
        {
            throw Annotate(error);
        }
    }

    // A file read may be a variant of the declared path, or a tileset a declared map names: the declaration of each
    // file the diagnostic is in, as its place or a note's, is noted, once per declaration.
    private Diagnostic Annotate(Diagnostic diagnostic)
    {
        if (files is null)
        {
            return diagnostic;
        }

        var declared = new[] { diagnostic.Location }.Concat(diagnostic.Notes.Select(note => note.Location))
            .Select(location => location.Document?.Path)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .SelectMany(path => files[path])
            .Distinct()
            .Select(resource => new DiagnosticNote(resource.Declaration, $"resource '{resource.Name}' declared here"))
            .ToList();
        return declared.Count == 0 ? diagnostic : diagnostic with { Notes = [.. diagnostic.Notes, .. declared] };
    }
}

/// <summary>A resource of the program and the declaration that names its file, keyed by the file's full path.</summary>
public sealed record DeclaredResourceFile(string Name, SourceSpan Declaration);
