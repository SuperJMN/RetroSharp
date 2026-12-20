namespace RetroSharp.Sdk.CompilerModel;

using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

/// <summary>
/// The runtime ABI sidecar (`--runtime-abi-out`): the reserved RAM, named addresses, mirrors, aliases and
/// constants a target's runtime fixes, with the program's runtime regions and user variables. Its fingerprint
/// hashes everything but the ROM, so tools can tell when the ABI they were written against changed.
/// </summary>
internal static class RuntimeAbiProjection
{
    internal const int Version = 1;

    private static readonly JsonSerializerOptions CompactJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly JsonSerializerOptions IndentedJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    /// <param name="target">The short target id the contract carries, such as "gb".</param>
    internal static string Serialize<TRegion, TVariable>(
        string target,
        RuntimeMemoryMap map,
        IEnumerable<RuntimeAbiConstant> constants,
        IReadOnlyList<TRegion> runtimeRegions,
        IReadOnlyList<TVariable> userVariables,
        byte[] rom,
        IEnumerable<ReservedRamBlock>? reservedRamBlocks = null,
        IEnumerable<RuntimeAbiAddress>? reservedRamAddresses = null)
    {
        map.Validate();
        var ranges = map.ReservedRanges
            .Select(range => new RuntimeAbiRange(map.RangeId(range), range.Name, range.Start, range.Length))
            .Concat((reservedRamBlocks ?? []).Select(block => new RuntimeAbiRange($"{block.Library}.{block.Name}", block.Name, block.Address, block.Bytes)))
            .ToArray();
        var addresses = map.NamedAddresses
            .Select(address => new RuntimeAbiAddress(address.Domain, address.Name, address.Address, map.RangeId(address.Owner)))
            .Concat(reservedRamAddresses ?? [])
            .ToArray();
        var rangeAliases = map.RangeAliases
            .Select(alias => new RuntimeAbiRangeAlias(
                alias.Name,
                alias.Canonical.Start,
                alias.Canonical.Length,
                alias.Alias.Start,
                alias.Alias.Length))
            .ToArray();
        var sortedConstants = constants.OrderBy(constant => constant.Name, StringComparer.Ordinal).ToArray();
        var fingerprint = new RuntimeAbiFingerprint<TRegion, TVariable>(
            ranges,
            addresses,
            rangeAliases,
            map.AddressAliases,
            sortedConstants,
            runtimeRegions,
            userVariables);
        var contract = new RuntimeAbiContract<TRegion, TVariable>(
            $"retrosharp.{target}.runtime-abi",
            Version,
            target,
            Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(fingerprint, CompactJson))),
            Convert.ToHexStringLower(SHA256.HashData(rom)),
            ranges,
            addresses,
            rangeAliases,
            map.AddressAliases,
            sortedConstants,
            runtimeRegions,
            userVariables);
        return JsonSerializer.Serialize(contract, IndentedJson) + "\n";
    }

    // The integer constants of one class, named "{prefix}.{field}".
    internal static IEnumerable<RuntimeAbiConstant> Constants(string prefix, Type type, params Type[] fieldTypes) =>
        type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(field => field.IsLiteral && fieldTypes.Contains(field.FieldType))
            .Select(field => new RuntimeAbiConstant($"{prefix}.{field.Name}", Convert.ToInt32(field.GetRawConstantValue())));
}

internal sealed record RuntimeAbiFingerprint<TRegion, TVariable>(
    IReadOnlyList<RuntimeAbiRange> Ranges,
    IReadOnlyList<RuntimeAbiAddress> Addresses,
    IReadOnlyList<RuntimeAbiRangeAlias> RangeAliases,
    IReadOnlyList<RuntimeMemoryAddressAlias> AddressAliases,
    IReadOnlyList<RuntimeAbiConstant> Constants,
    IReadOnlyList<TRegion> RuntimeRegions,
    IReadOnlyList<TVariable> UserVariables);

internal sealed record RuntimeAbiContract<TRegion, TVariable>(
    string Contract,
    int Version,
    string Target,
    string AbiFingerprint,
    string RomSha256,
    IReadOnlyList<RuntimeAbiRange> Ranges,
    IReadOnlyList<RuntimeAbiAddress> Addresses,
    IReadOnlyList<RuntimeAbiRangeAlias> RangeAliases,
    IReadOnlyList<RuntimeMemoryAddressAlias> AddressAliases,
    IReadOnlyList<RuntimeAbiConstant> Constants,
    IReadOnlyList<TRegion> RuntimeRegions,
    IReadOnlyList<TVariable> UserVariables);

internal sealed record RuntimeAbiRange(string Id, string Name, ushort Start, int Length);

internal sealed record RuntimeAbiAddress(string Domain, string Name, ushort Address, string Owner);

internal sealed record RuntimeAbiRangeAlias(
    string Name,
    ushort CanonicalStart,
    int CanonicalLength,
    ushort AliasStart,
    int AliasLength);

internal sealed record RuntimeAbiConstant(string Name, int Value);
