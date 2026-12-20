namespace RetroSharp.AI.Host;

using System.Buffers.Binary;

/// <summary>
/// Resolves addresses and decodes or writes manifest <see cref="AIStorageNode"/> leaf values (scalars, constants, and
/// array elements by slot), shared by <see cref="AIStateReader"/>, <see cref="GamePlayer"/>, and
/// <see cref="GameBoyScreen"/>.
/// </summary>
internal static class AIStorageCodec
{
    public static ushort ResolveLeafAddress(AIStorageNode node, int? arrayIndex = null)
    {
        var baseAddress = node.Address
            ?? throw new AIManifestException($"Scalar storage '{node.Type}' is missing its RAM address.");
        if (arrayIndex is not { } index || index == 0)
        {
            return baseAddress;
        }

        var stride = node.Stride ?? node.Size;
        var computed = baseAddress + (index * stride);
        if (computed < 0 || computed > 0xFFFF)
        {
            throw new AIManifestException($"Computed array leaf address 0x{computed:X} exceeds 16-bit bus space.");
        }

        return (ushort)computed;
    }

    public static AIScalarValue ReadScalar(AIStorageNode node, Func<ushort, byte> read, int? arrayIndex = null) => node.Kind switch
    {
        AIStorageKind.Constant => new AIScalarValue(
            node.Type,
            node.Value ?? 0,
            EnumName: node.EnumValues.TryGetValue(node.Value ?? 0, out var constantName) ? constantName : null,
            IsEnum: node.EnumValues.Count > 0),
        AIStorageKind.Scalar => DecodeScalar(node, read, arrayIndex),
        _ => throw new AIManifestException($"Expected scalar or constant storage, got '{node.Kind}' for '{node.Type}'."),
    };

    public static void WriteScalar(AIStorageNode node, int value, Action<ushort, byte> write, int? arrayIndex = null)
    {
        if (node.Kind != AIStorageKind.Scalar)
        {
            throw new AIManifestException($"Cannot write to non-scalar storage '{node.Kind}' for '{node.Type}'.");
        }

        var address = ResolveLeafAddress(node, arrayIndex);
        for (var i = 0; i < node.Size; i++)
        {
            write((ushort)(address + i), unchecked((byte)(value >> (8 * i))));
        }
    }

    private static AIScalarValue DecodeScalar(AIStorageNode node, Func<ushort, byte> read, int? arrayIndex)
    {
        var address = ResolveLeafAddress(node, arrayIndex);
        Span<byte> slice = stackalloc byte[node.Size];
        for (var i = 0; i < slice.Length; i++)
        {
            slice[i] = read((ushort)(address + i));
        }

        var wireType = node.WireType ?? "u8";
        long raw = wireType switch
        {
            "u8" => slice[0],
            "i8" => unchecked((sbyte)slice[0]),
            "bool" => slice[0] != 0 ? 1L : 0L,
            "u16" => BinaryPrimitives.ReadUInt16LittleEndian(slice),
            "i16" => BinaryPrimitives.ReadInt16LittleEndian(slice),
            _ => throw new AIManifestException($"Unsupported scalar wireType '{wireType}'."),
        };

        bool? boolValue = string.Equals(wireType, "bool", StringComparison.Ordinal) ? raw != 0 : null;
        var isEnum = node.EnumValues.Count > 0;
        string? enumName = isEnum && node.EnumValues.TryGetValue(raw, out var label) ? label : null;

        return new AIScalarValue(wireType, raw, boolValue, enumName, isEnum);
    }
}
