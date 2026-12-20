using RetroSharp.Core;

namespace RetroSharp.Sdk.CompilerModel;

/// <summary>
/// A build that needs more of a fixed resource than the target has. The message names the exhausted
/// resource with the name the capacity report uses and gives its capacity, so the author knows which
/// budget failed without running the report. It derives from <see cref="CompilerDiagnosticException"/>
/// (and therefore <see cref="InvalidOperationException"/>), carrying <see cref="SourceSpan.Program"/>
/// and <see cref="DiagnosticCodes.TargetCapacityExceeded"/>.
/// </summary>
public sealed class CapacityExceededException : CompilerDiagnosticException
{
    internal CapacityExceededException(
        string target,
        string resource,
        string unit,
        long requested,
        long capacity,
        string remedy)
        : this(
            $"{target} {resource} is exhausted: the program needs at least {CapacityResources.Quantity(requested, unit)}, " +
            $"but its capacity is {CapacityResources.Quantity(capacity, unit)}.",
            string.Empty,
            remedy,
            resource,
            requested,
            capacity,
            null)
    {
    }

    private CapacityExceededException(
        string problem,
        string detail,
        string remedy,
        string resource,
        long requested,
        long capacity,
        UserStorageBreakdown? userStorage)
        : base(RetroSharp.Core.Diagnostics.At(
            SourceSpan.Program,
            DiagnosticCodes.TargetCapacityExceeded,
            string.Join(' ', new[] { problem, detail, remedy }.Where(part => part.Length != 0))))
    {
        Resource = resource;
        Requested = requested;
        Capacity = capacity;
        UserStorage = userStorage;
    }

    /// <summary>The capacity report's name for the exhausted resource.</summary>
    public string Resource { get; }

    /// <summary>
    /// What the program needed when the check failed. For user RAM (<see cref="UserStorage"/> non-null),
    /// this is the exhausted region's whole need across the entire program; for resources checked
    /// incrementally, it is a lower bound.
    /// </summary>
    public long Requested { get; }

    public long Capacity { get; }

    /// <summary>
    /// The whole-program breakdown across user RAM regions when user RAM ran out, or null when the
    /// exhausted resource is another one.
    /// </summary>
    public UserStorageBreakdown? UserStorage { get; }

    /// <summary>A library's reserve of <paramref name="capacity"/> bytes, called <paramref name="resource"/>, holds fewer than the program needs.</summary>
    /// <param name="target">The target's display name, such as "NES".</param>
    public static CapacityExceededException Bytes(string target, string resource, long requested, long capacity, string remedy) =>
        new(target, resource, CapacityResources.ByteUnit, requested, capacity, remedy);

    /// <summary>The user-local reserve a target's locals and globals live in has run out.</summary>
    /// <param name="target">The target's display name, such as "NES".</param>
    /// <param name="reserve">Where the reserve lives, such as "zero-page".</param>
    public static CapacityExceededException UserLocals(string target, string reserve, long requested, long capacity) =>
        new(
            target,
            CapacityResources.UserLocalsName,
            CapacityResources.ByteUnit,
            requested,
            capacity,
            $"{CapacityResources.UserLocalsName}, the {reserve} reserve for locals and globals, is the binding resource. " +
            CapacityResources.UserLocalsRemedy);

    /// <summary>The hardware stack bound exceeds the target's reserved stack capacity.</summary>
    public static CapacityExceededException Stack(string target, long requested, long capacity, string callChainDetail) =>
        new(
            $"{target} {CapacityResources.StackName} is exhausted: the program needs at least {CapacityResources.Quantity(requested, CapacityResources.ByteUnit)}, " +
            $"but its capacity is {CapacityResources.Quantity(capacity, CapacityResources.ByteUnit)}.",
            callChainDetail,
            CapacityResources.StackRemedy,
            CapacityResources.StackName,
            requested,
            capacity,
            userStorage: null);

    /// <summary>
    /// The shared failure raised once storage emission finishes after
    /// <see cref="ScopedLocalStorage.Allocate(int, StoragePlacement, UserStorageRequest, bool)"/> crossed
    /// a user RAM region's capacity. Both single-region and two-region targets report the program's whole
    /// need across every declaration, how many bytes to free, the whole-program breakdown (largest pools
    /// and library states first), the first request past the limit, and the remedy.
    /// </summary>
    public static CapacityExceededException UserRamExhausted(
        string target,
        string reserve,
        ScopedLocalStorage storage,
        IEnumerable<UserStorageVariable> allocated,
        IReadOnlyDictionary<string, StorageOrigin> storageOrigins)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(allocated);
        ArgumentNullException.ThrowIfNull(storageOrigins);
        var overflow = storage.FirstOverflow
            ?? throw new InternalCompilerError("User RAM did not overflow.");

        var localsUsed = storage.UsedBytes;
        var localsCapacity = storage.Capacity;
        var localsExcess = Math.Max(0, localsUsed - localsCapacity);
        var localsFree = Math.Max(0, localsCapacity - localsUsed);
        var request = overflow.Request;
        var (description, requestPool) = UserStorageBreakdown.Describe(request);

        UserStorageBreakdown breakdown;
        string resource;
        long requested;
        long capacity;
        string problem;
        string remedy;
        int totalUsed;

        if (!storage.HasExtended)
        {
            breakdown = UserStorageBreakdown.Create(
                [new UserStorageSlice(storage.Start, localsUsed, localsCapacity, ScopedLocalStorage.LocalsOverflowBase)],
                allocated,
                storageOrigins);
            resource = CapacityResources.UserLocalsName;
            requested = localsUsed;
            capacity = localsCapacity;
            totalUsed = localsUsed;
            problem =
                $"{target} {resource} is exhausted: the program needs {CapacityResources.Quantity(localsUsed, CapacityResources.ByteUnit)}, " +
                $"but its capacity is {CapacityResources.Quantity(localsCapacity, CapacityResources.ByteUnit)} " +
                $"({CapacityResources.Quantity(localsExcess, CapacityResources.ByteUnit)} to free).";
            remedy =
                $"{resource}, the {reserve} reserve for locals and globals, is the binding resource. " +
                CapacityResources.UserLocalsRemedy;
        }
        else
        {
            var extUsed = storage.ExtendedUsedBytes;
            var extCapacity = storage.ExtendedCapacity;
            var extExcess = Math.Max(0, extUsed - extCapacity);
            var extFree = Math.Max(0, extCapacity - extUsed);
            totalUsed = localsUsed + extUsed;
            breakdown = UserStorageBreakdown.Create(
                [
                    new UserStorageSlice(storage.Start, localsUsed, localsCapacity, ScopedLocalStorage.LocalsOverflowBase),
                    new UserStorageSlice(storage.ExtendedStart, extUsed, extCapacity, ScopedLocalStorage.ExtendedOverflowBase),
                ],
                allocated,
                storageOrigins);

            var primaryExtended = overflow.Region == StorageRegion.Extended;
            resource = primaryExtended ? CapacityResources.UserStorageName : CapacityResources.UserLocalsName;
            requested = primaryExtended ? extUsed : localsUsed;
            capacity = primaryExtended ? extCapacity : localsCapacity;

            if (storage.LocalsOverflowed && storage.ExtendedOverflowed)
            {
                var (primaryUsed, primaryCap, primaryExcess, secName, secUsed, secCap, secExcess) = primaryExtended
                    ? (extUsed, extCapacity, extExcess, CapacityResources.UserLocalsName, localsUsed, localsCapacity, localsExcess)
                    : (localsUsed, localsCapacity, localsExcess, CapacityResources.UserStorageName, extUsed, extCapacity, extExcess);
                problem =
                    $"{target} {resource} is exhausted: the program needs {CapacityResources.Quantity(primaryUsed, CapacityResources.ByteUnit)}, " +
                    $"but its capacity is {CapacityResources.Quantity(primaryCap, CapacityResources.ByteUnit)} " +
                    $"({CapacityResources.Quantity(primaryExcess, CapacityResources.ByteUnit)} to free); " +
                    $"{secName} is also exhausted: it needs {CapacityResources.Quantity(secUsed, CapacityResources.ByteUnit)}, " +
                    $"but its capacity is {CapacityResources.Quantity(secCap, CapacityResources.ByteUnit)} " +
                    $"({CapacityResources.Quantity(secExcess, CapacityResources.ByteUnit)} to free; " +
                    $"{CapacityResources.Quantity(totalUsed, CapacityResources.ByteUnit)} across both regions).";
            }
            else if (primaryExtended)
            {
                problem =
                    $"{target} {resource} is exhausted: the program needs {CapacityResources.Quantity(extUsed, CapacityResources.ByteUnit)}, " +
                    $"but its capacity is {CapacityResources.Quantity(extCapacity, CapacityResources.ByteUnit)} " +
                    $"({CapacityResources.Quantity(extExcess, CapacityResources.ByteUnit)} to free; " +
                    $"{CapacityResources.UserLocalsName} holds {CapacityResources.Quantity(localsUsed, CapacityResources.ByteUnit)} of " +
                    $"{CapacityResources.Quantity(localsCapacity, CapacityResources.ByteUnit)}, {CapacityResources.Quantity(localsFree, CapacityResources.ByteUnit)} left; " +
                    $"{CapacityResources.Quantity(totalUsed, CapacityResources.ByteUnit)} across both regions).";
            }
            else
            {
                var tempNote = overflow.Placement == StoragePlacement.Temporary
                    ? $"; temporaries stay in {CapacityResources.UserLocalsName}"
                    : string.Empty;
                problem =
                    $"{target} {resource} is exhausted: the program needs {CapacityResources.Quantity(localsUsed, CapacityResources.ByteUnit)}, " +
                    $"but its capacity is {CapacityResources.Quantity(localsCapacity, CapacityResources.ByteUnit)} " +
                    $"({CapacityResources.Quantity(localsExcess, CapacityResources.ByteUnit)} to free; " +
                    $"{CapacityResources.UserStorageName} holds {CapacityResources.Quantity(extUsed, CapacityResources.ByteUnit)} of " +
                    $"{CapacityResources.Quantity(extCapacity, CapacityResources.ByteUnit)}, {CapacityResources.Quantity(extFree, CapacityResources.ByteUnit)} left" +
                    $"{tempNote}; {CapacityResources.Quantity(totalUsed, CapacityResources.ByteUnit)} across both regions).";
            }

            remedy = primaryExtended
                ? $"{resource}, the {reserve} reserve for whole-program arrays, pools and library state, is the binding resource. {CapacityResources.UserStorageRemedy}"
                : $"{resource}, the {reserve} reserve for locals and globals, is the binding resource. {CapacityResources.UserLocalsRemedy}";
        }

        var summary =
            $"In all, {CapacityResources.Quantity(totalUsed, CapacityResources.ByteUnit)} " +
            $"{(totalUsed == 1 ? "is" : "are")} needed: {breakdown.Summary()}.";
        var crossing =
            $"The first request past the limit, {CapacityResources.Quantity(request.Bytes, CapacityResources.ByteUnit)} for {description}, did not fit.";
        var detail = $"{summary} {crossing}";
        var poolGroup = breakdown.PoolsLargestFirst()
            .Where(pool => pool.Slots != 0)
            .Select(pool => pool.Group)
            .FirstOrDefault() ?? requestPool?.Group.Name;
        var poolRemedy = poolGroup is not null
            ? $" Each {poolGroup} costs its slot bytes once per slot: fewer slots, or a smaller slot type, frees them."
            : string.Empty;
        return new CapacityExceededException(problem, detail, remedy + poolRemedy, resource, requested, capacity, breakdown);
    }
}
