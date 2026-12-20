namespace RetroSharp.GameBoy;

public sealed partial class GameBoyFramePlan
{
    // The routine reaches its LY read about this long after the last edge write (ADR 0017 D2: 200-330 T, depending on
    // the queues the program has), and the traces put that write up to this much later than the commit's bound.
    private const int UploadReachesLyTCycles = 330;
    private const int EdgeTraceSlackTCycles = 120;

    // With no prior transfer the upload follows the publication and the queues' drains: an empty drain call (CALL,
    // the check of its count, RET) and the job's own reach to its LY read (CALL, the hold and pending checks, the read).
    private const int EmptyDrainCallTCycles = 64;
    private const int JobReachesLyTCycles = 100;

    /// <summary>Whole tiles the upload queue can admit after a bounded transfer, or after the usual drains.</summary>
    public int TilesPerVBlank(int? transferTCycles)
    {
        // Writing all three palettes costs up to three empty drain calls.
        var drains = (PublishesPalette ? 3 : 0) + (DrainsCells ? 1 : 0) + (CellDrain?.GetInvocationList().Length ?? 0);
        var cycles = PublicationEndCycles + (transferTCycles is { } cost
            ? cost + EdgeTraceSlackTCycles + UploadReachesLyTCycles
            : drains * EmptyDrainCallTCycles + JobReachesLyTCycles);
        var line = GameBoyVBlankBudget.FirstVBlankLine + (int)(cycles / GameBoyVBlankBudget.ScanlineTCycles);
        return GameBoyTileUploads.RoomAt(line);
    }
}
