namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.NES;

/// <summary>
/// The animated cells of one activated world that are collectibles (#1444). The NES animates a placement by
/// rewriting its name-table run on every frame change, which would draw a collected coin again; so each such
/// cell of a run checks its collectible's bit, and writes the replacement tile while the bit is set. Runs
/// without collectibles stay as they were.
/// </summary>
internal sealed class NesAnimatedCollectibles
{
    // Upper bound of what a collectible cell adds to the commit's eight-cycle tile write: the bit's load, mask
    // and branch, and the jump past the other load.
    public const int CellCycles = 12;

    private readonly IReadOnlyList<NesAnimatedCollectibleCell?>[] runs;

    /// <summary>The collectible of each cell of each run, null for a cell that is none.</summary>
    public NesAnimatedCollectibles(IReadOnlyList<NesAnimatedCollectibleCell?>[] runs)
    {
        this.runs = runs;
        Cells = runs.Sum(run => run.Count(cell => cell is not null));
    }

    /// <summary>The cells of every run that are collectibles.</summary>
    public int Cells { get; }

    /// <summary>The collectible of each cell of run <paramref name="index"/>, null for a cell that is none.</summary>
    public IReadOnlyList<NesAnimatedCollectibleCell?> Run(int index) => runs[index];
}

/// <summary>An animated cell that is a collectible: its bit's byte among the bits and its mask, and the tile it shows once collected.</summary>
internal sealed record NesAnimatedCollectibleCell(int StateByte, byte Mask, byte ReplacementTile);
