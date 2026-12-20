namespace RetroSharp.TestSupport;

/// <summary>
/// The one search for byte sequences in the tests: a ROM, a PRG, an asset's data or a span of
/// code. A codegen test checks what the compiled program does (<c>CodegenRun</c>),
/// not the instructions it emits; keep an exact sequence only where the sequence is the contract,
/// such as a data encoding, a builder peephole or a branch encoding, and search the bytes a build
/// report's symbols name (<see cref="SymbolBytes"/>) rather than the whole ROM at an absolute address.
/// The test projects import it with a global static using.
/// </summary>
internal static class ByteSequences
{
    /// <summary>The offset of the first <paramref name="sequence"/> at or after <paramref name="start"/>, or -1.</summary>
    public static int IndexOfSequence(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> sequence, int start = 0)
    {
        if (start > bytes.Length)
        {
            return -1;
        }

        var index = bytes[start..].IndexOf(sequence);
        return index < 0 ? -1 : start + index;
    }

    public static bool ContainsSequence(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> sequence) =>
        IndexOfSequence(bytes, sequence) >= 0;

    /// <summary>How many times <paramref name="sequence"/> occurs, overlapping occurrences included.</summary>
    public static int CountSequence(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> sequence)
    {
        var count = 0;
        for (var index = IndexOfSequence(bytes, sequence); index >= 0; index = IndexOfSequence(bytes, sequence, index + 1))
        {
            count++;
        }

        return count;
    }

    /// <summary>
    /// The offset of the first match of an opcode pattern at or after <paramref name="start"/>, or -1;
    /// a null entry matches any operand byte.
    /// </summary>
    public static int IndexOfPattern(ReadOnlySpan<byte> bytes, ReadOnlySpan<int?> pattern, int start = 0)
    {
        for (var offset = start; offset <= bytes.Length - pattern.Length; offset++)
        {
            var index = 0;
            while (index < pattern.Length && (pattern[index] is not { } expected || bytes[offset + index] == expected))
            {
                index++;
            }

            if (index == pattern.Length)
            {
                return offset;
            }
        }

        return -1;
    }

    public static bool ContainsPattern(ReadOnlySpan<byte> bytes, ReadOnlySpan<int?> pattern) =>
        IndexOfPattern(bytes, pattern) >= 0;

    /// <summary>How many times an opcode pattern occurs, overlapping matches included; a null entry matches any byte.</summary>
    public static int CountPattern(ReadOnlySpan<byte> bytes, ReadOnlySpan<int?> pattern)
    {
        var count = 0;
        for (var index = IndexOfPattern(bytes, pattern); index >= 0; index = IndexOfPattern(bytes, pattern, index + 1))
        {
            count++;
        }

        return count;
    }

    /// <summary>
    /// The bytes a build report's symbols delimit: from where it placed <paramref name="start"/> up
    /// to where it placed <paramref name="end"/>, or up to the next symbol it placed after
    /// <paramref name="start"/> when <paramref name="end"/> is null, whatever addresses the build gave
    /// them. <paramref name="symbols"/> are the report's labels with their offsets in
    /// <paramref name="bytes"/>, which each target's tests read from its own report.
    /// </summary>
    public static ArraySegment<byte> SymbolBytes(
        byte[] bytes,
        IEnumerable<(string Name, int Offset)> symbols,
        string start,
        string? end = null)
    {
        var placed = symbols.ToArray();
        var from = Placed(placed, start);
        var to = end is null
            ? placed.Select(symbol => symbol.Offset).Where(offset => offset > from).DefaultIfEmpty(bytes.Length).Min()
            : Placed(placed, end);
        if (to < from)
        {
            throw new InvalidOperationException($"The build report places '{end}' before '{start}': the test no longer finds the code it checks.");
        }

        return new ArraySegment<byte>(bytes, from, to - from);
    }

    private static int Placed((string Name, int Offset)[] symbols, string name)
    {
        var matches = symbols.Where(symbol => symbol.Name == name).ToArray();
        return matches.Length == 1
            ? matches[0].Offset
            : throw new InvalidOperationException(
                $"The build report places {matches.Length} symbols named '{name}', not one: the test no longer finds the code it checks.");
    }
}
