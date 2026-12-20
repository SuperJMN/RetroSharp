namespace RetroSharp.Sdk.CompilerModel;

public static class SdkCpuWorkContributorIds
{
    public const string FrameBoundaryActive = "frame.boundary.active";
    public const string SpritePublish = "sprite.publish";
    public const string SpritePublishTransfer = "sprite.publish.transfer";
    public const string UserDynamicLoop = "user.dynamic-loop";
    public const string RuntimeUncalibratedState = "runtime.uncalibrated-state";
}

public static class SdkCpuWorkContributorCategories
{
    public const string Generated = "generated";
    public const string SdkRuntime = "sdk-runtime";
    public const string TargetRuntime = "target-runtime";
    public const string User = "user";
}

public static class SdkCpuWorkStatuses
{
    public const string Fits = "fits";
    public const string Crosses = "crosses";
    public const string Exceeds = "exceeds";
    public const string Incomplete = "incomplete";
}

public static class SdkCpuWorkWindowIds
{
    public const string Frame = "frame";
    public const string VideoSafe = "video-safe";
}

public sealed record SdkCpuWorkContributor(
    string Id,
    string Category,
    string Basis,
    int Count,
    long UnitLower,
    long? UnitUpper,
    long TotalLower,
    long? TotalUpper,
    string Calibration,
    string? DetailOf = null)
{
    public static SdkCpuWorkContributor Create(
        string id,
        string category,
        string basis,
        int count,
        long unitLower,
        long? unitUpper,
        string calibration,
        string? detailOf = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        ArgumentException.ThrowIfNullOrWhiteSpace(basis);
        ArgumentException.ThrowIfNullOrWhiteSpace(calibration);
        if (count < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(count), count, "CPU-work contributor count must be non-negative.");
        }

        if (unitLower < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(unitLower), unitLower, "CPU-work contributor lower unit cost must be non-negative.");
        }

        if (unitUpper is { } upper && upper < unitLower)
        {
            throw new ArgumentOutOfRangeException(nameof(unitUpper), unitUpper, "CPU-work contributor upper unit cost must be greater than or equal to the lower unit cost.");
        }

        return new SdkCpuWorkContributor(
            id,
            category,
            basis,
            count,
            unitLower,
            unitUpper,
            checked(unitLower * count),
            unitUpper is { } finiteUpper ? checked(finiteUpper * count) : null,
            calibration,
            detailOf);
    }
}

public sealed record SdkCpuWorkUnknown(string Id, string Reason);

public sealed record SdkCpuWorkWindowReport(
    string Id,
    long Capacity,
    long KnownLower,
    long? KnownUpper,
    string Status,
    IReadOnlyList<SdkCpuWorkContributor> Contributors,
    IReadOnlyList<SdkCpuWorkUnknown> Unknowns)
{
    public static SdkCpuWorkWindowReport Create(
        string id,
        long capacity,
        IEnumerable<SdkCpuWorkContributor> contributors,
        IEnumerable<SdkCpuWorkUnknown> unknowns)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (capacity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "CPU-work window capacity must be non-negative.");
        }

        var orderedContributors = contributors.ToArray();
        var orderedUnknowns = unknowns.ToArray();
        var (knownLower, knownUpper, status) = SdkCpuWorkRangeComposition.Compose(
            capacity,
            orderedContributors,
            orderedUnknowns);

        return new SdkCpuWorkWindowReport(
            id,
            capacity,
            knownLower,
            knownUpper,
            status,
            orderedContributors,
            orderedUnknowns);
    }
}

public sealed record SdkCpuWorkReport(
    string Target,
    string Profile,
    string Unit,
    long FrameWindow,
    long KnownLower,
    long? KnownUpper,
    string Status,
    IReadOnlyList<SdkCpuWorkContributor> Contributors,
    IReadOnlyList<SdkCpuWorkUnknown> Unknowns)
{
    public IReadOnlyList<SdkCpuWorkWindowReport> Windows { get; init; } = [];

    public static SdkCpuWorkReport Create(
        string target,
        string profile,
        string unit,
        long frameWindow,
        IEnumerable<SdkCpuWorkContributor> contributors,
        IEnumerable<SdkCpuWorkUnknown> unknowns,
        IEnumerable<SdkCpuWorkWindowReport>? windows = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(unit);
        if (frameWindow < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameWindow), frameWindow, "CPU-work frame window must be non-negative.");
        }

        var orderedContributors = contributors.ToArray();
        var orderedUnknowns = unknowns.ToArray();

        var (knownLower, knownUpper, status) = SdkCpuWorkRangeComposition.Compose(
            frameWindow,
            orderedContributors,
            orderedUnknowns);

        return new SdkCpuWorkReport(
            target,
            profile,
            unit,
            frameWindow,
            knownLower,
            knownUpper,
            status,
            orderedContributors,
            orderedUnknowns)
        {
            Windows = windows?.ToArray() ?? [],
        };
    }
}

internal static class SdkCpuWorkRangeComposition
{
    internal static (long KnownLower, long? KnownUpper, string Status) Compose(
        long capacity,
        IReadOnlyCollection<SdkCpuWorkContributor> contributors,
        IReadOnlyCollection<SdkCpuWorkUnknown> unknowns)
    {
        var knownLower = SumLower(contributors);
        var knownUpper = SumUpper(contributors);
        return (knownLower, knownUpper, Classify(capacity, knownLower, knownUpper, unknowns));
    }

    private static long SumLower(IEnumerable<SdkCpuWorkContributor> contributors)
    {
        var result = 0L;
        foreach (var contributor in contributors)
        {
            result = checked(result + contributor.TotalLower);
        }

        return result;
    }

    private static long? SumUpper(IEnumerable<SdkCpuWorkContributor> contributors)
    {
        var result = 0L;
        foreach (var contributor in contributors)
        {
            if (contributor.TotalUpper is not { } upper)
            {
                return null;
            }

            result = checked(result + upper);
        }

        return result;
    }

    private static string Classify(
        long capacity,
        long knownLower,
        long? knownUpper,
        IReadOnlyCollection<SdkCpuWorkUnknown> unknowns)
    {
        if (knownLower > capacity)
        {
            return SdkCpuWorkStatuses.Exceeds;
        }

        if (knownUpper is { } finiteUpper)
        {
            if (finiteUpper > capacity)
            {
                return SdkCpuWorkStatuses.Crosses;
            }

            return unknowns.Count == 0 ? SdkCpuWorkStatuses.Fits : SdkCpuWorkStatuses.Incomplete;
        }

        return SdkCpuWorkStatuses.Incomplete;
    }
}

public static class SdkCpuWorkReportFactory
{
    private static readonly SdkCpuWorkUnknown[] PortableUnknownCoverageBeforeLibraries =
    [
        Unknown(SdkCpuWorkContributorIds.FrameBoundaryActive, "Frame-boundary active setup, handler, commit, and return work is not yet calibrated."),
    ];

    private static readonly SdkCpuWorkUnknown[] PortableUnknownCoverageBeforeTargetSpecific =
    [
        Unknown(SdkCpuWorkContributorIds.SpritePublish, "The complete retained sprite publication boundary is not yet calibrated; only the transfer detail is numeric."),
    ];

    private static readonly SdkCpuWorkUnknown[] PortableUnknownCoverageAfterTargetSpecific =
    [
        Unknown(SdkCpuWorkContributorIds.UserDynamicLoop, "Arbitrary user loops are outside the compiler-known finite CPU-work subtotal."),
        Unknown(SdkCpuWorkContributorIds.RuntimeUncalibratedState, "Compiler/runtime-owned state-dependent work without accepted finite descriptors remains explicitly unknown."),
    ];

    /// <summary>
    /// A frame's CPU-work report: <paramref name="libraryUnknowns"/> is the coverage of the contributors the program's
    /// libraries declare, which follows the frame boundary's, and <paramref name="targetSpecificUnknowns"/> the target's own.
    /// </summary>
    public static SdkCpuWorkReport Create(
        string target,
        string profile,
        string unit,
        long frameWindow,
        IEnumerable<SdkCpuWorkContributor> contributors,
        IEnumerable<SdkCpuWorkUnknown> libraryUnknowns,
        IEnumerable<SdkCpuWorkUnknown> targetSpecificUnknowns)
    {
        var orderedContributors = contributors.ToArray();
        var unknowns = PortableUnknownCoverageBeforeLibraries
            .Concat(libraryUnknowns)
            .Concat(PortableUnknownCoverageBeforeTargetSpecific)
            .Concat(targetSpecificUnknowns)
            .Concat(PortableUnknownCoverageAfterTargetSpecific)
            .ToArray();
        var frame = SdkCpuWorkWindowReport.Create(
            SdkCpuWorkWindowIds.Frame,
            frameWindow,
            orderedContributors,
            unknowns);

        return SdkCpuWorkReport.Create(
            target,
            profile,
            unit,
            frameWindow,
            orderedContributors,
            unknowns,
            [frame]);
    }

    private static SdkCpuWorkUnknown Unknown(string id, string reason) => new(id, reason);
}
