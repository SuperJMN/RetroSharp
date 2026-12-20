namespace RetroSharp.Sdk.CompilerModel;

using System.Reflection;
using RetroSharp.Core;

public readonly record struct RuntimeRamRange(string Name, ushort Start, int Length)
{
    public int EndExclusive => checked(Start + Length);

    public ushort EndInclusive => checked((ushort)(EndExclusive - 1));

    public bool Contains(int address) => address >= Start && address < EndExclusive;

    public bool Overlaps(RuntimeRamRange other) => Start < other.EndExclusive && other.Start < EndExclusive;
}

internal sealed record RuntimeMemoryAddress(string Domain, string Name, ushort Address, RuntimeRamRange Owner);

// A hardware mirror: Alias is a reserved range that shows the same bytes as Canonical.
internal sealed record RuntimeMemoryRangeAlias(string Name, RuntimeRamRange Canonical, RuntimeRamRange Alias);

// One address that several named addresses share on purpose, with every role it plays.
internal sealed record RuntimeMemoryAddressAlias(string Name, ushort Address, IReadOnlyList<string> Roles);

/// <summary>
/// The RAM a target's runtime reserves, checked once for every target. A target declares its ranges and the
/// nested classes of address constants (its domains) on one static layout class; the map names each range after
/// the layout field that holds it, finds each address's owner and checks that the ranges never overlap, that the
/// user locals end where runtime state begins, that mirrors are complete and that only declared aliases share an
/// address. A target's own placement rules run as <c>validateTarget</c>.
/// </summary>
internal sealed class RuntimeMemoryMap
{
    private const BindingFlags StaticFields = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private readonly Type layout;
    private readonly string userLocalsReserve;
    private readonly IReadOnlyList<(string Name, Type Type)> domains;
    private readonly Type[] addressTypes;
    private readonly Action? validateTarget;
    private readonly Dictionary<RuntimeRamRange, string> rangeIds;

    /// <param name="target">The machine every error names, such as "Game Boy".</param>
    /// <param name="layout">The static class whose <see cref="RuntimeRamRange"/> fields name the reserved ranges.</param>
    /// <param name="userLocalsReserve">The memory the user locals use, as the capacity error names it.</param>
    /// <param name="domains">Each nested class of address constants, with the domain name the ABI gives it.</param>
    /// <param name="addressTypes">The constant types that hold addresses: a byte is a zero-page address on the NES.</param>
    internal RuntimeMemoryMap(
        string target,
        Type layout,
        IReadOnlyList<RuntimeRamRange> reservedRanges,
        RuntimeRamRange userLocals,
        string userLocalsReserve,
        IReadOnlyList<(string Name, Type Type)> domains,
        Type[] addressTypes,
        IReadOnlyList<RuntimeMemoryRangeAlias> rangeAliases,
        IReadOnlyList<RuntimeMemoryAddressAlias>? addressAliases = null,
        Action? validateTarget = null,
        RuntimeRamRange? userStorage = null,
        RuntimeRamRange? userFastLocals = null)
    {
        Target = target;
        this.layout = layout;
        ReservedRanges = reservedRanges;
        UserLocals = userLocals;
        UserStorage = userStorage;
        UserFastLocals = userFastLocals;
        this.userLocalsReserve = userLocalsReserve;
        this.domains = domains;
        this.addressTypes = addressTypes;
        RangeAliases = rangeAliases;
        AddressAliases = addressAliases ?? [];
        this.validateTarget = validateTarget;
        rangeIds = layout
            .GetFields(StaticFields)
            .Where(field => field.FieldType == typeof(RuntimeRamRange))
            .Select(field => (field.Name, Range: (RuntimeRamRange)field.GetValue(null)!))
            .Where(item => reservedRanges.Contains(item.Range))
            .ToDictionary(item => item.Range, item => item.Name);
        NamedAddresses = DescribeNamedAddresses();
    }

    internal string Target { get; }

    internal IReadOnlyList<RuntimeRamRange> ReservedRanges { get; }

    internal RuntimeRamRange UserLocals { get; }

    /// <summary>The optional second user RAM range for whole-program arrays, pools, library state and overflow scalars.</summary>
    internal RuntimeRamRange? UserStorage { get; }

    /// <summary>The optional fast range of the user locals, which scoped locals take first (#4505).</summary>
    internal RuntimeRamRange? UserFastLocals { get; }

    internal string UserLocalsReserve => userLocalsReserve;

    internal bool IsUserRange(ushort address, int size) =>
        size > 0 && (ContainsSpan(UserLocals, address, size) || (UserStorage is { } storage && ContainsSpan(storage, address, size)));

    private static bool ContainsSpan(RuntimeRamRange range, ushort address, int size) =>
        range.Contains(address) && address + size <= range.EndExclusive;

    internal IReadOnlyList<RuntimeMemoryRangeAlias> RangeAliases { get; }

    internal IReadOnlyList<RuntimeMemoryAddressAlias> AddressAliases { get; }

    // Every address constant of every domain with its owning range, by address, domain and name.
    internal IReadOnlyList<RuntimeMemoryAddress> NamedAddresses { get; }

    // The layout field that declares a reserved range: its id in the runtime ABI and the debugger symbols.
    internal string RangeId(RuntimeRamRange range) => rangeIds[range];

    // The debugger labels of the reserved ranges and named addresses.
    internal IEnumerable<(string Name, ushort Address)> Symbols() =>
        ReservedRanges
            .Select(range => (Name: RangeId(range), Address: range.Start))
            .Concat(NamedAddresses.Select(address => (Name: $"{address.Domain}.{address.Name}", address.Address)));

    internal void Validate()
    {
        for (var index = 0; index < ReservedRanges.Count; index++)
        {
            var range = ReservedRanges[index];
            if (range.Length <= 0)
            {
                throw new InternalCompilerError($"{Target} runtime range '{range.Name}' must have a positive length.");
            }

            foreach (var other in ReservedRanges.Skip(index + 1).Where(range.Overlaps))
            {
                throw new InternalCompilerError(
                    $"{Target} runtime range {range.Name} {range.Start:X4}-{range.EndInclusive:X4} overlaps {other.Name} {other.Start:X4}-{other.EndInclusive:X4}.");
            }
        }

        if (!ReservedRanges.Any(range => range.Start == UserLocals.EndExclusive))
        {
            throw new InternalCompilerError($"{Target} user locals must end where target-owned runtime state begins.");
        }

        if (UserStorage is { } storage && (!ReservedRanges.Contains(storage) || storage == UserLocals))
        {
            throw new InternalCompilerError($"{Target} user storage must be a distinct reserved range.");
        }

        if (UserFastLocals is { } fast && (!ReservedRanges.Contains(fast) || fast == UserLocals || fast == UserStorage))
        {
            throw new InternalCompilerError($"{Target} user fast locals must be a distinct reserved range.");
        }

        foreach (var alias in RangeAliases)
        {
            if (alias.Canonical.Length != alias.Alias.Length
                || alias.Canonical.Overlaps(alias.Alias)
                || !ReservedRanges.Contains(alias.Alias))
            {
                throw new InternalCompilerError(
                    $"{Target} runtime range alias '{alias.Name}' is not a complete, disjoint mirror held by a reserved range.");
            }
        }

        ValidateSharedAddresses();
        ValidateDomains();
        validateTarget?.Invoke();
    }

    internal RuntimeRamRange ValidateUserLocalBytes(int bytes, string? target = null)
    {
        if (bytes < 0)
        {
            throw new InternalCompilerError(
                $"{Target} user locals require 0..{UserLocals.Length} bytes, but {bytes} were requested.");
        }

        if (bytes > UserLocals.Length)
        {
            throw CapacityExceededException.UserLocals(target ?? Target, userLocalsReserve, bytes, UserLocals.Length);
        }

        return UserLocals with { Length = bytes };
    }


    private void ValidateSharedAddresses()
    {
        var declared = AddressAliases.ToDictionary(
            alias => alias.Address,
            alias => alias.Roles.Order(StringComparer.Ordinal).ToArray());
        foreach (var shared in NamedAddresses.GroupBy(address => address.Address))
        {
            var roles = shared.Select(address => $"{address.Domain}.{address.Name}").Order(StringComparer.Ordinal).ToArray();
            var isDeclared = declared.Remove(shared.Key, out var declaredRoles);
            if (roles.Length > 1 ? !isDeclared || !roles.SequenceEqual(declaredRoles!) : isDeclared)
            {
                throw new InternalCompilerError(
                    $"{Target} runtime address {shared.Key:X4} is named {string.Join(", ", roles)}: only an address alias that lists every role may share an address.");
            }
        }

        foreach (var unused in declared.Keys)
        {
            throw new InternalCompilerError($"{Target} runtime address alias at {unused:X4} names no address.");
        }
    }

    // A nested class of address constants that is not a declared domain would leave its addresses out of the ABI.
    private void ValidateDomains()
    {
        foreach (var type in layout.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (AddressFields(type).Any() && !domains.Any(domain => domain.Type == type))
            {
                throw new InternalCompilerError($"{Target} runtime layout class {type.Name} holds addresses but is not a declared domain.");
            }
        }
    }

    private IReadOnlyList<RuntimeMemoryAddress> DescribeNamedAddresses() =>
        domains
            .SelectMany(domain => AddressFields(domain.Type).Select(field =>
            {
                var address = Convert.ToUInt16(field.GetRawConstantValue());
                var owners = ReservedRanges.Where(range => range.Contains(address)).ToArray();
                if (owners.Length != 1)
                {
                    throw new InternalCompilerError(
                        $"{Target} runtime address {domain.Name}.{field.Name} at {address:X4} must belong to exactly one reserved range.");
                }

                return new RuntimeMemoryAddress(domain.Name, field.Name, address, owners[0]);
            }))
            .OrderBy(address => address.Address)
            .ThenBy(address => address.Domain, StringComparer.Ordinal)
            .ThenBy(address => address.Name, StringComparer.Ordinal)
            .ToArray();

    private IEnumerable<FieldInfo> AddressFields(Type type) =>
        type.GetFields(StaticFields).Where(field => field.IsLiteral && addressTypes.Contains(field.FieldType));
}
