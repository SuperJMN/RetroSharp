namespace RetroSharp.Cli;

using System.Text.Json;
using RetroSharp.Core;

/// <summary>
/// A package's <c>retrosharp-package.json</c> as read, with its text, so that each error of its author's is placed at the
/// value that causes it (<see cref="JsonLocations"/>). Its values are read by the names of the properties that lead
/// to them; a value that is missing or of the wrong kind is an error there, worded by the reader's
/// <c>describe</c>.
/// </summary>
internal sealed class SdkPackageMetadata
{
    private readonly Func<string, string> describe;

    private SdkPackageMetadata(SourceFile file, JsonElement root, Func<string, string> describe)
    {
        File = file;
        Root = root;
        this.describe = describe;
    }

    public SourceFile File { get; }

    private JsonElement Root { get; }

    /// <summary>
    /// The metadata at <paramref name="path"/>: an error when it cannot be read, is not JSON or names a property twice in
    /// one object.
    /// </summary>
    public static SdkPackageMetadata Open(string path, Func<string, string> describe)
    {
        var fullPath = Path.GetFullPath(path);
        string text;
        try
        {
            text = InputFiles.ReadAllText(fullPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            var code = exception is FileNotFoundException or DirectoryNotFoundException ? DiagnosticCodes.SdkFileNotFound : DiagnosticCodes.SdkPackageMetadataInvalid;
            throw Diagnostics.Error(ResourceFiles.Whole(fullPath), code, describe(exception.Message));
        }

        var file = new SourceFile(fullPath, text);
        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(text);
            root = document.RootElement.Clone();
        }
        catch (JsonException exception)
        {
            throw Diagnostics.Error(JsonLocations.Of(file, exception), DiagnosticCodes.SdkPackageMetadataInvalid, describe(exception.Message));
        }

        var metadata = new SdkPackageMetadata(file, root, describe);
        metadata.RejectDuplicateProperties(root, []);
        return metadata;
    }

    /// <summary>The place of the value at <paramref name="path"/>, or of the nearest container that exists.</summary>
    public SourceSpan At(params object[] path) =>
        JsonLocations.Of(File, path.Select(part => part is string name ? new JsonLocations.Key(name) : part).ToArray());

    /// <summary>An error of the metadata at <paramref name="path"/>, worded by the reader.</summary>
    public CompilerDiagnosticException Error(string reason, params object[] path) =>
        Diagnostics.Error(At(path), DiagnosticCodes.SdkPackageMetadataInvalid, describe(reason));

    /// <summary>The value of the properties <paramref name="names"/>, each in the object of the one before, or none.</summary>
    private JsonElement? Find(string[] names)
    {
        var element = Root;
        foreach (var name in names)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out element))
            {
                return null;
            }
        }

        return element;
    }

    /// <summary>Whether there is a value other than <c>null</c> at <paramref name="names"/>.</summary>
    public bool Declares(params string[] names) => Find(names) is { ValueKind: not JsonValueKind.Null };

    /// <summary>The value at <paramref name="names"/>, which must be there.</summary>
    public JsonElement Element(params string[] names) => Find(names) ?? throw Error($"Required '{Name(names)}' is missing.", names);

    /// <summary>The non-empty string at <paramref name="names"/>.</summary>
    public string Text(params string[] names) =>
        Find(names) is { ValueKind: JsonValueKind.String } value && value.GetString() is { } text && !string.IsNullOrWhiteSpace(text)
            ? text
            : throw Error($"Required '{Name(names)}' must be a non-empty string.", names);

    /// <summary>The non-empty string at <paramref name="names"/> when there is a value there, else none.</summary>
    public string? OptionalText(params string[] names) => Find(names) is null ? null : Text(names);

    /// <summary>The integer at <paramref name="names"/>.</summary>
    public int Integer(params string[] names) =>
        Find(names) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var number)
            ? number
            : throw Error($"Required '{Name(names)}' must be an integer.", names);

    private static string Name(string[] names) => string.Join(".", names);

    private void RejectDuplicateProperties(JsonElement element, object[] path)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                object[] at = [.. path, property.Name];
                if (!names.Add(property.Name)) throw Error($"Duplicate metadata property '{property.Name}'.", at);
                RejectDuplicateProperties(property.Value, at);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in element.EnumerateArray()) RejectDuplicateProperties(item, [.. path, index++]);
        }
    }
}
