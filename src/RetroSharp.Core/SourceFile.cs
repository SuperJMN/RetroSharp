namespace RetroSharp.Core;

/// <summary>
/// A source file's path and text, with its line starts indexed once. A line starts after each '\n'; a '\r'
/// belongs to the line it ends. Offsets and columns count UTF-16 code units.
/// </summary>
public sealed class SourceFile
{
    private readonly int[] lineStarts;

    public SourceFile(string path, string text)
    {
        Path = path;
        Text = text;
        var starts = new List<int> { 0 };
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] == '\n')
            {
                starts.Add(index + 1);
            }
        }

        lineStarts = starts.ToArray();
    }

    public string Path { get; }

    /// <summary>Whether the file is the SDK's or a plugin's source rather than code the author wrote.</summary>
    public bool IsLibrary { get; init; }

    /// <summary>Whether the document is text the compiler made or composed rather than a file on disk, so it is no place for an editor.</summary>
    public bool IsVirtual { get; init; }

    public string Text { get; }

    /// <summary>The offset of a position, which must lie in the text.</summary>
    public int OffsetOf(TextPosition position) => lineStarts[position.Line] + position.Column;

    public TextPosition PositionOf(int offset)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, Text.Length);
        var index = Array.BinarySearch(lineStarts, offset);
        var line = index >= 0 ? index : ~index - 1;
        return new TextPosition(line, offset - lineStarts[line]);
    }
}
