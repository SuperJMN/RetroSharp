namespace RetroSharp.TestSupport;

using RetroSharp.Sdk;

/// <summary>
/// A program that reads compiler-generated ROM tables, the lookups an SDK analyzer declares
/// (Tiled spawn columns of <c>ActorSlots</c>) and project immutable data use: each table is an
/// <c>inline u8 name(u8 index)</c> whose body the table replaces, read once by a runtime index.
/// </summary>
internal static class GeneratedRomTableLookupProgram
{
    /// <summary>Three columns of <paramref name="recordCount"/> records with distinct bytes.</summary>
    public static IReadOnlyDictionary<string, byte[]> Columns(int recordCount) =>
        new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["kind"] = Enumerable.Range(0, recordCount).Select(index => (byte)(index % 2 + 1)).ToArray(),
            ["x"] = Enumerable.Range(0, recordCount).Select(index => (byte)(index * 257)).ToArray(),
            ["health"] = Enumerable.Range(0, recordCount).Select(index => (byte)((index + 3) % 255)).ToArray(),
        };

    /// <summary>The tables of <see cref="Source"/>, one per column.</summary>
    public static IReadOnlyDictionary<string, CompilerGeneratedRomTable> Tables(IReadOnlyDictionary<string, byte[]> columns) =>
        columns.ToDictionary(
            column => $"table_{column.Key}",
            column => new CompilerGeneratedRomTable($"table_{column.Key}", column.Value),
            StringComparer.Ordinal);

    /// <summary>Reads every column once, at a runtime index.</summary>
    public static string Source(IReadOnlyDictionary<string, byte[]> columns, bool includeReturn)
    {
        var functions = string.Join(Environment.NewLine, columns.Keys.Select(column =>
            // The body stands in for the table the build supplies; it reads the index, so no call folds to a constant.
            $"inline u8 table_{column}(u8 index) => index;"));
        var reads = string.Join(Environment.NewLine, columns.Keys.Select((column, index) =>
            $"u8 result{index} = table_{column}(index);"));
        return $$"""
                 {{functions}}

                 void Main() {
                     u8 index = 0;
                     {{reads}}
                     {{(includeReturn ? "return;" : string.Empty)}}
                 }
                 """;
    }
}
