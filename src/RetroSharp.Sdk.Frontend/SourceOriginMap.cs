namespace RetroSharp.Sdk;

using RetroSharp.Core;

/// <summary>The origins of produced texts: each places a range of the text at a span of a document (a file or a virtual one), or at <c>default</c> for an unknown place.</summary>
public static class SourceOrigin
{
    /// <summary>The origin of text that is <paramref name="document"/>.</summary>
    public static Func<int, int, SourceSpan> InDocument(SourceFile document) =>
        (offset, length) => new SourceSpan(document, offset, length);

    /// <summary>
    /// The span <paramref name="origin"/> places a range of a text at in a document. A range with no document is not
    /// placed: the parser keeps it where it stands in the text it reads.
    /// </summary>
    public static Func<int, int, SourceSpan> Placed(Func<int, int, SourceSpan> origin) =>
        (start, length) => origin(start, length) is { Document: not null } span ? span : default;
}

/// <summary>
/// Where each part of a text a producer built (the concatenation of a plain project's files) comes from. Offsets and
/// lengths count UTF-16 code units; a query that crosses parts answers for the part it starts in, and one outside every
/// part for an unknown origin.
/// </summary>
public sealed class SourceOriginMap
{
    private readonly record struct Part(int Start, int Length, Func<int, int, SourceSpan> Origin);

    private readonly List<Part> parts = [];
    private int length;

    /// <summary>Appends text whose origin <paramref name="origin"/> answers for, given a range relative to the part.</summary>
    public SourceOriginMap Append(int partLength, Func<int, int, SourceSpan> origin)
    {
        parts.Add(new Part(length, partLength, origin));
        length += partLength;
        return this;
    }

    public SourceSpan ToOrigin(int start, int count)
    {
        var part = parts.FindLast(part => part.Start <= start && start < part.Start + part.Length);
        return part.Origin is null
            ? default
            : part.Origin(start - part.Start, Math.Min(count, part.Start + part.Length - start));
    }
}
