using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace RetroSharp.Core;

/// <summary>
/// Where a JSON file says something, for a diagnostic about a file that is data rather than a program: found by
/// walking the JSON structure, never by searching the text. Offsets count UTF-16 code units, as <see cref="SourceSpan"/> does.
/// </summary>
public static class JsonLocations
{
    private static readonly JsonReaderOptions Options = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>
    /// A value parsed from the file's UTF-8 bytes with JsonDocument.Parse(ReadOnlyMemory&lt;byte&gt;).
    /// The element views the original bytes, so even repeated properties have their own unambiguous spans.
    /// </summary>
    public static SourceSpan OfValue(SourceFile file, ReadOnlySpan<byte> utf8, JsonElement element) =>
        OfToken(file, utf8, JsonMarshal.GetRawUtf8Value(element), 0);

    /// <summary>A malformed property name, including the quotes that JsonMarshal leaves off the raw name.</summary>
    public static SourceSpan OfInvalidName(SourceFile file, ReadOnlySpan<byte> utf8, JsonProperty property) =>
        OfToken(file, utf8, JsonMarshal.GetRawUtf8PropertyName(property), 1);

    private static SourceSpan OfToken(SourceFile file, ReadOnlySpan<byte> utf8, ReadOnlySpan<byte> token, int quotes)
    {
        if (!utf8.Overlaps(token, out var start))
        {
            throw new InternalCompilerError("The JSON token belongs to another document.");
        }

        return new SourceSpan(file, Encoding.UTF8.GetCharCount(utf8[..start]) - quotes, Encoding.UTF8.GetCharCount(token) + 2 * quotes);
    }

    /// <summary>A name matched exactly, as in a dictionary or a case-sensitive metadata object.</summary>
    public sealed record Key(string Name);

    /// <summary>
    /// The value at <paramref name="path"/>. A string matches a property ignoring case, a <see cref="Key"/> matches
    /// its exact spelling, and an integer selects an array element.
    /// A value that is not there is placed on the opening brace or bracket of the nearest container that exists.
    /// </summary>
    public static SourceSpan Of(SourceFile file, params object[] path)
    {
        var bytes = Encoding.UTF8.GetBytes(file.Text);
        var reader = new Utf8JsonReader(bytes, Options);
        try
        {
            if (!reader.Read())
            {
                return new SourceSpan(file, 0, 0);
            }

            var (start, length) = Walk(ref reader, path, 0);
            var first = Encoding.UTF8.GetCharCount(bytes, 0, start);
            return new SourceSpan(file, first, Encoding.UTF8.GetCharCount(bytes, start, length));
        }
        catch (JsonException)
        {
            return new SourceSpan(file, 0, 0);
        }
    }

    /// <summary>
    /// The place a JSON syntax or type error reports: its line and byte position, converted to the text's offset. A type
    /// error is reported just after the value that has the wrong type; when the text is well-formed JSON and a value ends
    /// exactly there, that value is the place.
    /// </summary>
    public static SourceSpan Of(SourceFile file, JsonException error)
    {
        if (error.LineNumber is not { } line || error.BytePositionInLine is not { } column)
        {
            return new SourceSpan(file, 0, 0);
        }

        var bytes = Encoding.UTF8.GetBytes(file.Text);
        var offset = 0;
        for (var current = 0; current < line; current++)
        {
            var newline = Array.IndexOf(bytes, (byte)'\n', offset);
            offset = newline < 0 ? bytes.Length : newline + 1;
        }

        var position = (int)Math.Min(offset + column, bytes.Length);
        var (start, length) = ValueEndingAt(bytes, position) ?? (position, position < bytes.Length ? 1 : 0);
        var first = Encoding.UTF8.GetCharCount(bytes, 0, start);
        return new SourceSpan(file, first, Encoding.UTF8.GetCharCount(bytes, start, length));
    }

    private static (int Start, int Length)? ValueEndingAt(byte[] bytes, int position)
    {
        var reader = new Utf8JsonReader(bytes, Options);
        (int, int)? found = null;
        try
        {
            while (reader.Read())
            {
                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray &&
                    (int)reader.BytesConsumed == position)
                {
                    var start = (int)reader.TokenStartIndex;
                    reader.Skip();
                    found = (start, (int)reader.BytesConsumed - start);
                }
                else if (reader.TokenType is JsonTokenType.String or JsonTokenType.Number or JsonTokenType.True or JsonTokenType.False or JsonTokenType.Null &&
                    (int)reader.BytesConsumed == position)
                {
                    found = ((int)reader.TokenStartIndex, position - (int)reader.TokenStartIndex);
                }
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return found;
    }

    private static (int Start, int Length) Walk(ref Utf8JsonReader reader, object[] path, int depth)
    {
        var start = (int)reader.TokenStartIndex;
        var container = reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray;
        if (!container || depth == path.Length)
        {
            if (container)
            {
                reader.Skip();
            }

            return (start, (int)reader.BytesConsumed - start);
        }

        var array = reader.TokenType == JsonTokenType.StartArray;
        (int Start, int Length)? last = null;
        for (var index = 0; reader.Read() && reader.TokenType is not (JsonTokenType.EndObject or JsonTokenType.EndArray); index++)
        {
            var match = path[depth] switch
            {
                int wanted => array && wanted == index,
                Key key => !array && reader.ValueTextEquals(key.Name),
                string name => !array && string.Equals(name, reader.GetString(), StringComparison.OrdinalIgnoreCase),
                _ => false,
            };
            if (!array)
            {
                reader.Read();
            }

            if (match)
            {
                // The serializer keeps the last of a repeated property, so the whole object is scanned and the last match located.
                var inside = reader;
                last = Walk(ref inside, path, depth + 1);
                if (array)
                {
                    return last.Value;
                }
            }

            reader.Skip();
        }

        if (last is { } kept)
        {
            return kept;
        }

        return (start, 1);
    }
}
