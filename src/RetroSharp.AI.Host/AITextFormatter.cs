namespace RetroSharp.AI.Host;

using System.Globalization;
using System.Text;

/// <summary>Paginated dialogue buffers ready to write into ROM row <c>u8[N]</c> storage.</summary>
public sealed record PaginatedDialogue(
    IReadOnlyList<IReadOnlyList<string>> Pages,
    IReadOnlyList<string> Options);

/// <summary>
/// Normalizes Unicode text, adapts casing to an explicit <c>FontAsset</c> charset, word-wraps lines,
/// paginates dialogue pages/options, and writes a HUD bark as one line.
/// </summary>
public static class AITextFormatter
{
    public static string Normalize(string text, string charset)
    {
        var allowed = BuildAllowedSet(charset);
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var hasDash = allowed.Contains('-');
        var hasSingleQuote = allowed.Contains('\'');
        var hasDoubleQuote = allowed.Contains('"');
        var hasSpace = allowed.Contains(' ');

        var preprocessed = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '\u00A1': // ¡
                case '\u00BF': // ¿
                    continue;
                case '\u201C': // “
                case '\u201D': // ”
                    preprocessed.Append(hasSingleQuote ? '\'' : (hasDoubleQuote ? '"' : ' '));
                    break;
                case '\u2018': // ‘
                case '\u2019': // ’
                    preprocessed.Append(hasSingleQuote ? '\'' : ' ');
                    break;
                case '\u2013': // –
                case '\u2014': // —
                    preprocessed.Append(hasDash ? '-' : ' ');
                    break;
                default:
                    preprocessed.Append(ch);
                    break;
            }
        }

        var decomposed = preprocessed.ToString().Normalize(NormalizationForm.FormKD);
        var result = new StringBuilder(decomposed.Length);
        for (var i = 0; i < decomposed.Length; i++)
        {
            var ch = decomposed[i];
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (ch == '\r')
            {
                if (i + 1 < decomposed.Length && decomposed[i + 1] == '\n')
                {
                    i++;
                }

                result.Append('\n');
                continue;
            }

            if (ch == '\n')
            {
                result.Append('\n');
                continue;
            }

            if (ch == '\t')
            {
                result.Append(RequireSpaceFallback(hasSpace, ch));
                continue;
            }

            if (allowed.Contains(ch))
            {
                result.Append(ch);
                continue;
            }

            var upper = char.ToUpperInvariant(ch);
            if (allowed.Contains(upper))
            {
                result.Append(upper);
                continue;
            }

            var lower = char.ToLowerInvariant(ch);
            if (allowed.Contains(lower))
            {
                result.Append(lower);
                continue;
            }

            if (ch == '"' && hasSingleQuote)
            {
                result.Append('\'');
                continue;
            }

            if (ch is '/' or ';' or '(' or ')' or '[' or ']' && hasDash)
            {
                result.Append('-');
                continue;
            }

            result.Append(RequireSpaceFallback(hasSpace, ch));
        }

        return result.ToString();
    }

    public static IReadOnlyList<string> WrapLines(string text, int lineWidth, string charset)
    {
        if (lineWidth <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(lineWidth), "Line width must be positive.");
        }

        var normalized = Normalize(text, charset);
        var lines = new List<string>();
        var paragraphs = normalized.Split('\n');

        foreach (var paragraph in paragraphs)
        {
            var words = paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
            {
                continue;
            }

            var current = string.Empty;
            foreach (var rawWord in words)
            {
                var word = rawWord;
                while (word.Length > lineWidth)
                {
                    if (current.Length > 0)
                    {
                        lines.Add(current);
                        current = string.Empty;
                    }

                    lines.Add(word[..lineWidth]);
                    word = word[lineWidth..];
                }

                if (current.Length == 0)
                {
                    current = word;
                }
                else if (current.Length + 1 + word.Length <= lineWidth)
                {
                    current = $"{current} {word}";
                }
                else
                {
                    lines.Add(current);
                    current = word;
                }
            }

            if (current.Length > 0)
            {
                lines.Add(current);
            }
        }

        if (lines.Count == 0)
        {
            lines.Add(string.Empty);
        }

        return lines;
    }

    public static PaginatedDialogue Paginate(
        string text,
        int rows,
        int cols,
        string charset,
        IReadOnlyList<string>? explicitPages = null,
        IReadOnlyList<string>? options = null,
        int maxOptions = 3,
        int? optionChars = null,
        int? maxPages = null)
    {
        if (rows <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(rows), "Rows must be positive.");
        }

        if (cols <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(cols), "Cols must be positive.");
        }

        // Each segment, the text or each page the client split itself, starts a page and flows on to as many as its
        // lines fill: no line is cut.
        IReadOnlyList<string> segments = explicitPages is { Count: > 0 } ? explicitPages : [text];
        var pages = new List<IReadOnlyList<string>>();
        foreach (var segment in segments)
        {
            var lines = WrapLines(segment, cols, charset);
            for (var i = 0; i < lines.Count; i += rows)
            {
                pages.Add(PadPageRows([.. lines.Skip(i).Take(rows)], rows, cols));
            }
        }

        if (pages.Count > (maxPages ?? int.MaxValue))
        {
            throw new ArgumentException(
                $"The reply fills {pages.Count} pages of {rows} rows of {cols} characters; a reply has at most {maxPages} pages.",
                nameof(text));
        }

        var packedOptions = PackOptions(options, maxOptions, optionChars ?? cols, charset);
        return new PaginatedDialogue(pages, packedOptions);
    }

    /// <summary>
    /// The options of the menu, each one normalized line. An option longer than <paramref name="optionChars"/>, or more
    /// options than <paramref name="maxOptions"/>, is refused with an <see cref="ArgumentException"/> naming the limit,
    /// never cut; one longer than a menu row scrolls on the ROM while the cursor is on it.
    /// </summary>
    public static IReadOnlyList<string> PackOptions(
        IReadOnlyList<string>? options,
        int maxOptions,
        int optionChars,
        string charset)
    {
        _ = BuildAllowedSet(charset);
        if (options is null || options.Count == 0)
        {
            return [];
        }

        if (optionChars <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(optionChars), "Option length must be positive.");
        }

        if (options.Count > maxOptions)
        {
            throw new ArgumentException(
                $"The reply offers {options.Count} options; the menu shows at most {maxOptions}.",
                nameof(options));
        }

        var packed = new List<string>(options.Count);
        foreach (var option in options)
        {
            var line = NormalizeLine(option, charset);
            if (line.Length > optionChars)
            {
                throw new ArgumentException(
                    $"The option '{line}' is {line.Length} characters; an option is at most {optionChars} characters.",
                    nameof(options));
            }

            packed.Add(line);
        }

        return packed;
    }

    /// <summary>The text as one line the charset writes: normalized, with line breaks and runs of spaces as one space.</summary>
    public static string NormalizeLine(string text, string charset) =>
        string.Join(" ", Normalize(text, charset).Replace('\n', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries));

    public static byte[] EncodeFixedAscii(string text, int width)
    {
        var buffer = new byte[width];
        Array.Fill(buffer, (byte)' ');
        var len = Math.Min(text.Length, width);
        for (var i = 0; i < len; i++)
        {
            var ch = text[i];
            buffer[i] = ch is >= (char)0x20 and <= (char)0x7E ? (byte)ch : (byte)' ';
        }

        return buffer;
    }

    /// <summary>The text of ROM-written ASCII bytes, as <see cref="EncodeFixedAscii"/> writes them: any other byte is a space.</summary>
    public static string DecodeAscii(IEnumerable<byte> bytes) =>
        new([.. bytes.Select(b => b is >= 0x20 and <= 0x7E ? (char)b : ' ')]);

    private static char RequireSpaceFallback(bool hasSpace, char offending) =>
        hasSpace
            ? ' '
            : throw new ArgumentException(
                $"Character '{offending}' (U+{(int)offending:X4}) is not in the font charset, and the font charset does not include space (' ') as a blank fallback.",
                nameof(offending));

    // A page's rows: the wrapped lines, none longer than the width, each padded to it, and blank rows after them.
    private static IReadOnlyList<string> PadPageRows(IReadOnlyList<string> lines, int rows, int cols) =>
        [.. Enumerable.Range(0, rows).Select(r => (r < lines.Count ? lines[r] : string.Empty).PadRight(cols))];

    private static HashSet<char> BuildAllowedSet(string charset)
    {
        if (string.IsNullOrEmpty(charset))
        {
            throw new ArgumentException("Font charset must be non-empty.", nameof(charset));
        }

        var set = new HashSet<char>(charset.Length);
        foreach (var ch in charset)
        {
            set.Add(ch);
        }

        return set;
    }
}
