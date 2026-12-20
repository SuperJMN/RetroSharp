namespace RetroSharp.NES.Lowering;

/// <summary>
/// Inputs handed to <see cref="NesMachineExtension.PrepareCellWrites"/> during NES compilation: what writes cells
/// through the hardware queue (<see cref="NesCellWriteQueue"/>) and the hardware's runs of the split rows' cells.
/// </summary>
public sealed class NesCellWriteSetup
{
    internal NesCellWriteSetup(
        int mapCount,
        bool waitsForFrames,
        bool activatesMaps,
        bool setsVBlankScroll,
        bool hasScrollSplit,
        IReadOnlyList<(ushort Address, int Offset, int Count)> splitRuns)
    {
        MapCount = mapCount;
        WaitsForFrames = waitsForFrames;
        ActivatesMaps = activatesMaps;
        SetsVBlankScroll = setsVBlankScroll;
        HasScrollSplit = hasScrollSplit;
        SplitRuns = splitRuns;
    }

    public int MapCount { get; }

    public bool WaitsForFrames { get; }

    public bool ActivatesMaps { get; }

    public bool SetsVBlankScroll { get; }

    /// <summary>Whether a scroll split shows the bottom rows from name-table rows of their own (<see cref="SplitRuns"/>).</summary>
    public bool HasScrollSplit { get; }

    /// <summary>The name-table runs of the split rows' cells, each with its first cell's offset and its count.</summary>
    public IReadOnlyList<(ushort Address, int Offset, int Count)> SplitRuns { get; }
}
