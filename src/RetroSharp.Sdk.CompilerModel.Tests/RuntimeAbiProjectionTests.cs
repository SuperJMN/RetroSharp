namespace RetroSharp.Sdk.CompilerModel.Tests;

using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

public sealed class RuntimeAbiProjectionTests
{
    private sealed record Variable(string Name, ushort Address);

    private static class Constants
    {
        internal const int Zeta = 3;
        internal const byte Alpha = 7;
        internal const ushort NotSelected = 9;
    }

    private static readonly byte[] Rom = [1, 2, 3];

    private static readonly Variable[] Variables = [new("playerX", 0x0000), new("grounded", 0x0002)];

    private static string Serialize(byte[] rom, Variable[] variables) =>
        RuntimeAbiProjection.Serialize(
            "t",
            RuntimeMemoryMapTests.Map(),
            RuntimeAbiProjection.Constants("c", typeof(Constants), typeof(int), typeof(byte)),
            Array.Empty<object>(),
            variables,
            rom);

    [Fact]
    public void Contract_publishes_the_map_constants_and_variables_in_a_fixed_shape()
    {
        var json = Serialize(Rom, Variables);

        Assert.Equal(json, Serialize(Rom, Variables));
        Assert.EndsWith("}\n", json, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal(
            ["contract", "version", "target", "abiFingerprint", "romSha256", "ranges", "addresses", "rangeAliases", "addressAliases", "constants", "runtimeRegions", "userVariables"],
            root.EnumerateObject().Select(property => property.Name));
        Assert.Equal("retrosharp.t.runtime-abi", root.GetProperty("contract").GetString());
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        Assert.Equal("t", root.GetProperty("target").GetString());
        Assert.Matches("^[0-9a-f]{64}$", root.GetProperty("abiFingerprint").GetString());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Rom)), root.GetProperty("romSha256").GetString());
        Assert.Equal(
            [("Locals", "user locals", 0x00, 16), ("State", "runtime state", 0x10, 16), ("Echo", "state echo", 0x40, 16)],
            root.GetProperty("ranges").EnumerateArray().Select(range => (
                range.GetProperty("id").GetString(),
                range.GetProperty("name").GetString(),
                range.GetProperty("start").GetInt32(),
                range.GetProperty("length").GetInt32())));
        Assert.Equal(
            [("audio", "Tick", 0x10, "State"), ("audio", "Volume", 0x11, "State"), ("video", "Flags", 0x11, "State"), ("video", "Mode", 0x12, "State")],
            root.GetProperty("addresses").EnumerateArray().Select(address => (
                address.GetProperty("domain").GetString(),
                address.GetProperty("name").GetString(),
                address.GetProperty("address").GetInt32(),
                address.GetProperty("owner").GetString())));
        var alias = Assert.Single(root.GetProperty("rangeAliases").EnumerateArray());
        Assert.Equal(
            ("state echo", 0x10, 16, 0x40, 16),
            (alias.GetProperty("name").GetString(),
                alias.GetProperty("canonicalStart").GetInt32(),
                alias.GetProperty("canonicalLength").GetInt32(),
                alias.GetProperty("aliasStart").GetInt32(),
                alias.GetProperty("aliasLength").GetInt32()));
        var addressAlias = Assert.Single(root.GetProperty("addressAliases").EnumerateArray());
        Assert.Equal(0x11, addressAlias.GetProperty("address").GetInt32());
        Assert.Equal(
            [("c.Alpha", 7), ("c.Zeta", 3)],
            root.GetProperty("constants").EnumerateArray().Select(constant => (
                constant.GetProperty("name").GetString(),
                constant.GetProperty("value").GetInt32())));
        Assert.Equal(
            ["playerX", "grounded"],
            root.GetProperty("userVariables").EnumerateArray().Select(variable => variable.GetProperty("name").GetString()));
    }

    [Fact]
    public void Fingerprint_follows_the_variables_but_not_the_rom()
    {
        var fingerprint = Fingerprint(Serialize(Rom, Variables));

        Assert.Equal(fingerprint, Fingerprint(Serialize([4, 5], Variables)));
        Assert.NotEqual(fingerprint, Fingerprint(Serialize(Rom, Variables[..1])));
    }

    private static string Fingerprint(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("abiFingerprint").GetString()!;
    }
}
