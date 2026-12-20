using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using RetroSharp.Core;

namespace RetroSharp.Sdk.Portable2D.Tiled;

/// <summary>
/// A Tiled file being imported, with the place of every error in it: the line for TMX and TSX, the JSON path for
/// TMJ and TSJ (<see cref="JsonLocations"/>), never found by searching the text.
/// </summary>
internal sealed class TiledFile
{
    private TiledFile(string path)
    {
        var fullPath = Path.GetFullPath(path);
        DisplayName = Path.GetFileName(fullPath);
        try
        {
            Source = new SourceFile(fullPath, InputFiles.ReadAllText(fullPath));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw ResourceFiles.Error(fullPath, DiagnosticCodes.ResourceFileInvalid, $"Tiled file '{DisplayName}' cannot be read: {error.Message}");
        }
    }

    public string DisplayName { get; }

    /// <summary>What an error calls the file: a tileset file is not a map.</summary>
    public string Subject => Path.GetExtension(DisplayName).ToLowerInvariant() is ".tsx" or ".tsj"
        ? $"Tiled tileset file '{DisplayName}'"
        : $"Tiled map '{DisplayName}'";

    public SourceFile Source { get; }

    public SourceSpan Whole => SourceSpan.WholeFile(Source);

    public static TiledFile Open(string path) => new(path);

    public XElement ParseXml()
    {
        try
        {
            using var reader = new StringReader(Source.Text);
            return XDocument.Load(reader, LoadOptions.SetLineInfo).Root
                ?? throw Diagnostics.Error(Whole, DiagnosticCodes.ResourceFileInvalid, $"Tiled file '{DisplayName}' is empty.");
        }
        catch (XmlException error)
        {
            throw Diagnostics.Error(Line(error.LineNumber), DiagnosticCodes.ResourceFileInvalid, $"Tiled file '{DisplayName}' is not valid XML: {error.Message}");
        }
    }

    // The document lives as long as the import; its elements are read after this returns.
    public JsonAt ParseJson() => new(ResourceFiles.ParseJson(Source, "Tiled file").RootElement, this, []);

    public SourceSpan At(XObject node) => node is IXmlLineInfo { LineNumber: > 0 } info ? Line(info.LineNumber) : Whole;

    public SourceSpan At(params object[] jsonPath) => JsonLocations.Of(Source, jsonPath);

    public CompilerDiagnosticException Error(SourceSpan at, string message) =>
        Diagnostics.Error(at, DiagnosticCodes.ResourceContentInvalid, message);

    private SourceSpan Line(int number)
    {
        var text = Source.Text;
        var start = Source.OffsetOf(new TextPosition(Math.Max(number - 1, 0), 0));
        var end = text.IndexOf('\n', start);
        end = end < 0 ? text.Length : end;
        if (end > start && text[end - 1] == '\r')
        {
            end--;
        }

        return new SourceSpan(Source, start, end - start);
    }
}

/// <summary>A value of a Tiled JSON file with its path, so that an error in it is placed on it.</summary>
internal readonly record struct JsonAt(JsonElement Element, TiledFile File, object[] Path)
{
    public JsonValueKind Kind => Element.ValueKind;

    public SourceSpan Span => File.At(Path);

    public bool TryGetProperty(string name, out JsonAt property)
    {
        if (Element.ValueKind == JsonValueKind.Object && Element.TryGetProperty(name, out var value))
        {
            property = new JsonAt(value, File, [.. Path, name]);
            return true;
        }

        property = default;
        return false;
    }

    public IEnumerable<JsonAt> Items()
    {
        var index = 0;
        foreach (var item in Element.EnumerateArray())
        {
            yield return new JsonAt(item, File, [.. Path, index++]);
        }
    }

    public CompilerDiagnosticException Error(string message) => File.Error(Span, message);
}
