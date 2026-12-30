namespace RetroSharp.Sdk.CompilerModel;

using System.Globalization;

/// <summary>One scarce resource expressed with the common author-facing capacity vocabulary.</summary>
internal sealed record CapacityResource(
    string Name,
    string Unit,
    long Used,
    long Capacity,
    long Headroom,
    double UsedPercent,
    bool IsBindingConstraint,
    string NextUnit,
    long NextUnitCost,
    string Remedy);

/// <summary>The resource currently closest to its own capacity.</summary>
internal sealed record CapacityBindingConstraint(
    string Name,
    string Unit,
    long Used,
    long Capacity,
    long Headroom,
    double UsedPercent,
    string Remedy,
    string Message);

/// <summary>A resource close enough to full that the next change is likely to move placement or fail.</summary>
internal sealed record CapacityWarning(
    string Category,
    string Resource,
    string Unit,
    long Headroom,
    long Capacity,
    double HeadroomPercent,
    double ThresholdPercent,
    string Message);

/// <summary>
/// The fixed RAM reserve that holds a program's locals, globals and the scratch the runtime reserves
/// from it. <see cref="UsedBytes"/> is the allocator's high-water mark, which is what the build checks
/// against <see cref="CapacityBytes"/>. <see cref="NamedVariableBytes"/> are the bytes covered by a
/// named storage slot; the rest (<see cref="UnnamedBytes"/>) is reserved without a name, such as
/// arithmetic scratch. <see cref="Breakdown"/> groups the same bytes by what they are for:
/// the pools and states its libraries declare, the program's variables and the temporaries of inlined calls.
/// </summary>
internal sealed record UserLocalsCapacity(
    int UsedBytes,
    int CapacityBytes,
    int HeadroomBytes,
    double UsedPercent,
    int NamedVariableBytes,
    int UnnamedBytes,
    string Attribution,
    UserStorageBreakdown Breakdown);

/// <summary>
/// A limit a library declares on what a program uses, which a capacity report shows as a resource by
/// <paramref name="Name"/>, counted in <paramref name="Unit"/> (one of which is <paramref name="NextUnit"/>), of
/// <paramref name="Capacity"/>, with the <paramref name="Note"/> that says what it counts and the
/// <paramref name="Remedy"/> a program past it takes.
/// </summary>
public sealed record CapacityLimit(string Name, string Unit, string NextUnit, int Capacity, string Note, string Remedy)
{
    /// <summary>A fixed RAM reserve of <paramref name="capacityBytes"/>, counted in bytes.</summary>
    public static CapacityLimit Bytes(string name, int capacityBytes, string note, string remedy) =>
        new(name, CapacityResources.ByteUnit, CapacityResources.ByteNextUnit, capacityBytes, note, remedy);
}

/// <summary>
/// Target-neutral rules every capacity report shares: how a resource is named and measured, which
/// one binds, and when headroom is low enough to warn. Reporting never fails a build; the failure a
/// target raises when a resource runs out is <see cref="CapacityExceededException"/>.
/// </summary>
internal static class CapacityResources
{
    /// <summary>Headroom below this share of a resource is reported as a near-cliff warning.</summary>
    internal const double NearCliffHeadroomPercent = 5.0;

    internal const string NearCliffCategory = "near-cliff";

    internal const string UserLocalsName = "user-locals";

    internal const string UserStorageName = "user-storage";

    internal const string StackName = "stack";

    internal const string ByteUnit = "bytes";

    internal const string CycleUnit = "cpu-cycles";

    internal const string BankUnit = "banks";

    internal const string ByteNextUnit = "byte";

    internal const string CycleNextUnit = "cpu-cycle";

    internal const string BankNextUnit = "bank";

    internal const string UserLocalsRemedy =
        "Declare fewer or narrower locals and globals, declare a local in the block that uses it so the " +
        "blocks after it reuse its bytes, or keep large tables in immutable data instead of RAM.";

    internal const string UserStorageRemedy =
        "Declare fewer or narrower arrays or static fields, or keep large tables in immutable data instead of RAM.";

    internal const string StackRemedy =
        "Mark deeply nested helpers inline, flatten the call chain, or store nested subexpressions in locals so fewer return addresses and temporaries sit on the hardware stack at once.";

    /// <summary>The note every capacity report gives about <see cref="UserLocalsCapacity.Breakdown"/>.</summary>
    internal const string UserLocalsBreakdownNote =
        "Each user RAM region's breakdown groups its used bytes by what they are for: in pools, each pool of a group a library " +
        "declares with its slots and bytes per slot; in states, library static fields and variables in groups " +
        "declared whole; the program's named variables, the temporaries of inlined calls and unnamed scratch; freeBytes " +
        "is what is left. A build past a user RAM region fails with an error that names the exhausted region " +
        "(user-locals or user-storage), its whole need, its capacity, how many bytes to free and the same groups " +
        "across the whole program, largest pools and library states first, in an author's words.";

    private const string UserLocalsAttribution =
        "breakdown groups the bytes by what they are for: the slots of each variable or field whose type a " +
        "library declares as a pool, the pool's own fields beside its slots, each variable or field whose type a " +
        "library declares in a group it shows whole, other library static fields as SDK state, the program's named variables, and temporaries " +
        "(the locals of inlined calls and those the compiler declares), which sibling blocks and inlined calls share. " +
        "A shared byte counts once, for a pool or a library's group first, then a variable. Which function needed a " +
        "temporary is not attributed here, and unnamed bytes are runtime scratch.";

    internal static CapacityResource Resource(
        string name,
        string unit,
        long used,
        long capacity,
        string nextUnit,
        long nextUnitCost,
        string remedy) =>
        new(
            name,
            unit,
            used,
            capacity,
            checked(capacity - used),
            Percent(used, capacity) ?? 0,
            false,
            nextUnit,
            nextUnitCost,
            remedy);

    /// <summary>
    /// Summarizes the user-local reserve from the allocator's high-water mark and the named slots of
    /// the storage plan. Slots outside the reserve (fixed runtime addresses) are not counted.
    /// </summary>
    internal static UserLocalsCapacity UserLocals(
        int usedBytes,
        int capacityBytes,
        int reserveStart,
        IEnumerable<UserStorageVariable> variables,
        IReadOnlyDictionary<string, StorageOrigin> storageOrigins)
    {
        ArgumentNullException.ThrowIfNull(variables);
        var breakdown = UserStorageBreakdown.Create(usedBytes, capacityBytes, reserveStart, variables, storageOrigins);
        return new UserLocalsCapacity(
            usedBytes,
            capacityBytes,
            checked(capacityBytes - usedBytes),
            Percent(usedBytes, capacityBytes) ?? 0,
            usedBytes - breakdown.UnnamedBytes,
            breakdown.UnnamedBytes,
            UserLocalsAttribution,
            breakdown);
    }

    /// <summary>The <paramref name="used"/> share a program takes of a limit a library declares, in the limit's unit.</summary>
    internal static CapacityResource LimitResource(CapacityLimit limit, int used) =>
        Resource(limit.Name, limit.Unit, used, limit.Capacity, limit.NextUnit, 1, limit.Remedy);

    internal static CapacityResource UserLocalsResource(UserLocalsCapacity locals) =>
        Resource(
            UserLocalsName,
            ByteUnit,
            locals.UsedBytes,
            locals.CapacityBytes,
            ByteNextUnit,
            1,
            UserLocalsRemedy);

    internal static CapacityResource UserStorageResource(UserLocalsCapacity storage) =>
        Resource(
            UserStorageName,
            ByteUnit,
            storage.UsedBytes,
            storage.CapacityBytes,
            ByteNextUnit,
            1,
            UserStorageRemedy);

    /// <summary>
    /// Marks the resource with the highest used share as binding; ties go to the one with less
    /// headroom, then to the name, so the choice is deterministic.
    /// </summary>
    internal static IReadOnlyList<CapacityResource> MarkBinding(IReadOnlyList<CapacityResource> resources)
    {
        ArgumentNullException.ThrowIfNull(resources);
        var binding = resources
            .OrderByDescending(resource => resource.UsedPercent)
            .ThenBy(resource => resource.Headroom)
            .ThenBy(resource => resource.Name, StringComparer.Ordinal)
            .First();
        return resources
            .Select(resource => resource with
            {
                IsBindingConstraint = string.Equals(resource.Name, binding.Name, StringComparison.Ordinal),
            })
            .ToArray();
    }

    internal static CapacityBindingConstraint BindingConstraint(
        string targetDisplayName,
        IReadOnlyList<CapacityResource> resources)
    {
        var resource = resources.Single(resource => resource.IsBindingConstraint);
        var message =
            $"Binding constraint: {targetDisplayName} {resource.Name} uses {Number(resource.Used)} of " +
            $"{Quantity(resource.Capacity, resource.Unit)} " +
            $"({resource.UsedPercent.ToString("0.##", CultureInfo.InvariantCulture)}%), leaving " +
            $"{Quantity(resource.Headroom, resource.Unit)}. Remedy: {resource.Remedy}";
        return new CapacityBindingConstraint(
            resource.Name,
            resource.Unit,
            resource.Used,
            resource.Capacity,
            resource.Headroom,
            resource.UsedPercent,
            resource.Remedy,
            message);
    }

    internal static IReadOnlyList<CapacityWarning> Warnings(
        string targetDisplayName,
        IReadOnlyList<CapacityResource> resources) =>
        resources
            .Select(resource => NearCliff(targetDisplayName, resource))
            .OfType<CapacityWarning>()
            .ToArray();

    /// <summary>The warnings' messages, for a host that repeats them on stderr.</summary>
    internal static IReadOnlyList<string> Messages(IEnumerable<CapacityWarning> warnings) =>
        warnings.Select(warning => warning.Message).ToArray();

    internal static double? Percent(long value, long capacity) =>
        capacity <= 0 ? null : Math.Round(value * 100.0 / capacity, 2, MidpointRounding.AwayFromZero);

    internal static string Quantity(long value, string unit) =>
        $"{Number(value)} {SingularizeUnit(value, unit)}";

    /// <summary>
    /// A resource whose remaining share has fallen under <see cref="NearCliffHeadroomPercent"/>. This
    /// is an early warning, never a gate: it only reports that a succeeding build is close to an
    /// existing resource limit.
    /// </summary>
    private static CapacityWarning? NearCliff(string targetDisplayName, CapacityResource resource)
    {
        if (resource.Capacity <= 0)
        {
            return null;
        }

        var headroomPercent = Percent(resource.Headroom, resource.Capacity) ?? 0;
        if (headroomPercent >= NearCliffHeadroomPercent)
        {
            return null;
        }

        return new CapacityWarning(
            NearCliffCategory,
            resource.Name,
            resource.Unit,
            resource.Headroom,
            resource.Capacity,
            headroomPercent,
            NearCliffHeadroomPercent,
            $"{targetDisplayName} {resource.Name} has {Quantity(resource.Headroom, resource.Unit)} of " +
            $"{Quantity(resource.Capacity, resource.Unit)} left " +
            $"({headroomPercent.ToString("0.##", CultureInfo.InvariantCulture)}%), below the " +
            $"{NearCliffHeadroomPercent.ToString("0.##", CultureInfo.InvariantCulture)}% near-cliff share. " +
            $"Next {resource.NextUnit} costs {Quantity(resource.NextUnitCost, resource.Unit)}. " +
            $"Remedy: {resource.Remedy} This is a warning, not an error: the build succeeded.");
    }

    private static string Number(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static string SingularizeUnit(long value, string unit) =>
        value is 1 or -1
            ? unit switch
            {
                ByteUnit => ByteNextUnit,
                CycleUnit => CycleNextUnit,
                BankUnit => BankNextUnit,
                _ => unit,
            }
            : unit;
}
