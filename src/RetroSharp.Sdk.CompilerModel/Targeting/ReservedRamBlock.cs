namespace RetroSharp.Sdk.CompilerModel;

/// <summary>
/// One named byte offset inside a library-reserved RAM block, published to debugger symbols (<c>.sym</c>) and the
/// runtime ABI (<c>.runtime-abi.json</c>) without keeping the library's names in a target's fixed layout.
/// </summary>
public readonly record struct RamBlockSymbol(string Name, int Offset);

/// <summary>
/// One contiguous RAM block reserved by a library from a target's memory class, shown under the reserving library in
/// the build's storage and build reports.
/// </summary>
public sealed record ReservedRamBlock(
    string Library,
    string Name,
    string MemoryClass,
    ushort Address,
    int Bytes,
    int Alignment)
{
    public int EndExclusive => checked(Address + Bytes);

    public ushort EndInclusive => checked((ushort)(EndExclusive - 1));

    /// <summary>The build report's <c>libraryRam</c> section when at least one library block was reserved; empty otherwise.</summary>
    public static IEnumerable<BuildReportSection> ReportSection(IReadOnlyList<ReservedRamBlock> blocks) =>
        blocks.Count > 0 ? [new BuildReportSection("libraryRam", blocks)] : [];
}
