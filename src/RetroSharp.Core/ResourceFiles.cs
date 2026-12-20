using System.Text.Json;

namespace RetroSharp.Core;

/// <summary>
/// Where an error of a resource file lies: for a binary format the file as a whole, with no range, as clang reports
/// an error in a file that is not source text; for malformed JSON the place where the parser stopped.
/// </summary>
public static class ResourceFiles
{
    public static CompilerDiagnosticException Error(string path, string code, string message) =>
        Diagnostics.Error(Whole(path), code, message);

    /// <summary>The resource file at <paramref name="path"/> as a whole, with no range.</summary>
    public static SourceSpan Whole(string path) => SourceSpan.WholeFile(new SourceFile(Path.GetFullPath(path), ""));

    /// <summary>
    /// The JSON document of a resource file, or the error of malformed JSON placed where the parser stopped
    /// (<see cref="JsonLocations"/>) in the file itself.
    /// </summary>
    public static JsonDocument ParseJson(string path, string description) =>
        ParseJson(new SourceFile(Path.GetFullPath(path), InputFiles.ReadAllText(path)), description);

    public static JsonDocument ParseJson(SourceFile file, string description)
    {
        try
        {
            return JsonDocument.Parse(file.Text);
        }
        catch (JsonException error)
        {
            throw Diagnostics.Error(
                JsonLocations.Of(file, error),
                DiagnosticCodes.ResourceFileInvalid,
                $"{description} '{Path.GetFileName(file.Path)}' is not valid JSON: {error.Message}");
        }
    }

    /// <summary>
    /// Runs <paramref name="read"/>, which reads the files that <paramref name="namingFile"/> names (a music envelope
    /// names the track of each target): an error in them also notes the naming file, which the declaration that brought
    /// it in then notes in turn. With no naming file, the files were read from the declaration itself.
    /// </summary>
    public static T ReadNamedBy<T>(string? namingFile, Func<T> read)
    {
        if (namingFile is null)
        {
            return read();
        }

        try
        {
            return read();
        }
        catch (CompilerDiagnosticException error)
        {
            throw error.WithNotes([new DiagnosticNote(Whole(namingFile), "the file is named here")]);
        }
    }
}
