namespace RetroSharp.GameBoy;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;

/// <summary>
/// One layout attempt's physical transfers. The intrinsic calls enable the hardware queues even without
/// extensions. Libraries register additional work before storage planning, after ROM placement chose the transfers.
/// </summary>
public sealed partial class GameBoyFramePlan
{
    internal GameBoyFramePlan() { }

    public bool WaitsForFrames { get; internal init; }
    public bool WritesSpriteEntries { get; internal init; }
    internal bool UsesSpriteTable { get; init; }
    public bool SetsVBlankScroll { get; internal init; }
    public bool WritesPalette { get; internal init; }
    public bool WritesCells { get; internal init; }
    public bool UploadsTiles { get; internal init; }
    public bool StreamsPackedMap { get; internal init; }

    internal static GameBoyFramePlan Create(GameBoyVideoProgram program, bool streamsPackedMap)
    {
        var frame = new GameBoyFramePlan
        {
            WaitsForFrames = program.WaitsForFrames,
            WritesSpriteEntries = program.WritesSpriteEntries,
            UsesSpriteTable = program.MachineExtensions.Extensions.Any(extension => extension.UsesSpriteTable),
            SetsVBlankScroll = program.SetsVBlankScroll,
            WritesPalette = program.WritesPalette,
            WritesCells = program.CellWrites.IsUsed,
            UploadsTiles = program.UploadsTiles,
            StreamsPackedMap = streamsPackedMap,
        };
        foreach (var extension in program.MachineExtensions.Extensions)
        {
            extension.PrepareFrame(frame);
        }

        frame.SecondMap = program.MachineExtensions.SelectSingleOrDefault(extension => extension.SecondMap, "Game Boy background map selection");
        frame.PendingTransfer = program.MachineExtensions.SelectSingleOrDefault(extension => extension.PendingTransfer, "Game Boy pending VBlank transfer");
        return frame;
    }

    internal bool PublishesVBlankScroll => WaitsForFrames && SetsVBlankScroll;
    public bool PublishesScroll => PublishesVBlankScroll || publishesScroll;
    internal bool RetainsSprites => WritesSpriteEntries || UsesSpriteTable;
    internal bool PublishesPalette => WaitsForFrames && WritesPalette;
    internal bool DrainsCells => WaitsForFrames && WritesCells;

    private bool publishesScroll;
    private GameBoySecondMap? SecondMap { get; set; }
    internal bool ShowsSecondMap => SecondMap is not null;
    internal bool SplitsMap => SecondMap?.Split == true;
    internal bool TurnsWindowOff => SecondMap?.TurnsWindowOff == true;
    internal bool CountsSteps { get; private set; }
    internal bool HoldsDisplayForPalettes { get; private set; }
    internal Action<GameBoyLoweringContext, string?>? PendingTransfer { get; private set; }
    internal Action<GameBoyLoweringContext>? AfterPublication { get; private set; }
    internal Action<GameBoyLoweringContext>? CellDrain { get; private set; }
    internal Action<GameBoyLoweringContext>? MapPublication => SecondMap?.Publish;

    public void PublishScroll() => publishesScroll = true;
    public void ObserveCompletedSteps() => CountsSteps = true;
    public void HoldDisplayForPalettes() => HoldsDisplayForPalettes = true;

    public void RegisterAfterPublication(Action<GameBoyLoweringContext> emit) => AfterPublication += emit;

    /// <summary>The additional writes follow the hardware cells and precede the uploads. An explicit flush also drains them.</summary>
    public void RegisterCellDrain(Action<GameBoyLoweringContext> emit) => CellDrain += emit;

    private readonly HashSet<string> videoWork = new(StringComparer.Ordinal);
    private readonly List<SdkCpuWorkUnknown> unknowns = [];

    /// <summary>Report one uncalibrated library contributor, and whether the physical blank must admit it.</summary>
    public void AddCpuWork(SdkCpuWorkUnknown unknown, bool videoSafe)
    {
        unknowns.Add(unknown);
        if (videoSafe)
        {
            videoWork.Add(unknown.Id);
        }
    }

    private const long DmgCyclesPerFrame = 70_224;
    private const long DmgCyclesPerVideoSafeWindow = 4_560;
    private const string CpuWorkTarget = "gb";
    private const string CpuWorkUnit = "t-cycles";
    private const long SpriteDmaCycles = 640;
    private const string SpriteDmaCalibration = "GameBoyTestCpu.SpriteDma/v1";

    // The frame wait leaves its LY poll at most one whole poll (LDH, CP, taken JR) after LY reaches 144, plus the
    // poll that sees it.
    private const long FrameWaitExitCycles = 32 + 28;

    // The sprite publication: the CALL into the high-RAM routine, its LD A,n/LDH/LD A,n setup, the DMA it
    // waits out (DEC A and a taken JR NZ per iteration, the last JR NZ falling through) and its RET.
    private const long SpritePublicationCycles =
        24 + 8 + 12 + 8 + (GameBoyRomBuilder.OamDmaWaitIterations * (4 + 12) - 4) + 16;

    // The scroll publication: LD A,(nn) and LDH (n),A for SCX, then for SCY.
    private const long ScrollPublicationCycles = 2 * (16 + 12);
    private const string TargetStructArrayAddressContributor = "target.struct-array-address";
    private static readonly SdkCpuWorkUnknown[] TargetSpecificUnknowns =
    [
        new(
            TargetStructArrayAddressContributor,
            "Target-owned struct-array address details must be composed below owning phase descriptors before charging."),
    ];

    /// <summary>
    /// The T-cycles of the video-safe window a frame wait leaves for the video work that follows its publication:
    /// the window less the wait's exit from its LY poll, the sprite publication and the scroll publication the
    /// program makes. Work after the publication writes video memory only while it ends inside this budget.
    /// </summary>
    public long VideoSafeCyclesAfterPublication => DmgCyclesPerVideoSafeWindow - FrameWaitExitCycles - PublicationCycles;

    /// <summary>The T-cycles from the start of the vertical blank to the end of the wait's publication.</summary>
    private long PublicationEndCycles => FrameWaitExitCycles + PublicationCycles;

    /// <summary>The publication of the sprites and of the scroll the program makes.</summary>
    public long PublicationCycles =>
        (RetainsSprites ? SpritePublicationCycles : 0)
        + (MapPublication is not null
            ? (SplitsMap ? GameBoyMapPublication.SplitPublicationTCycles : GameBoyMapPublication.PublicationTCycles)
              + (TurnsWindowOff ? GameBoyMapPublication.WindowChoiceTCycles : 0)
            : PublishesScroll ? ScrollPublicationCycles
            : 0);

    internal SdkCpuWorkReport CreateCpuWorkReport(string profile)
    {
        var transfersOam = RetainsSprites && WaitsForFrames;
        IReadOnlyList<SdkCpuWorkContributor> contributors = transfersOam
            ?
            [
                SdkCpuWorkContributor.Create(
                    SdkCpuWorkContributorIds.SpritePublishTransfer,
                    SdkCpuWorkContributorCategories.TargetRuntime,
                    "one retained sprite publication transfer",
                    count: 1,
                    unitLower: SpriteDmaCycles,
                    unitUpper: SpriteDmaCycles,
                    calibration: SpriteDmaCalibration,
                    detailOf: SdkCpuWorkContributorIds.SpritePublish),
            ]
            : [];
        var report = SdkCpuWorkReportFactory.Create(
            CpuWorkTarget,
            profile,
            CpuWorkUnit,
            DmgCyclesPerFrame,
            contributors,
            unknowns,
            TargetSpecificUnknowns);
        if (WaitsForFrames)
        {
            videoWork.Add(SdkCpuWorkContributorIds.FrameBoundaryActive);
        }

        if (transfersOam)
        {
            videoWork.Add(SdkCpuWorkContributorIds.SpritePublish);
        }

        var safe = SdkCpuWorkWindowReport.Create(
            SdkCpuWorkWindowIds.VideoSafe,
            DmgCyclesPerVideoSafeWindow,
            report.Contributors.Where(work => videoWork.Contains(work.Id) || work.DetailOf is { } parent && videoWork.Contains(parent)).ToArray(),
            report.Unknowns.Where(work => videoWork.Contains(work.Id)).ToArray());
        return report with { Windows = [.. report.Windows, safe] };
    }
}
