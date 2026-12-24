using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk;
using static RetroSharp.Sdk.LocalStorageTypes;

namespace RetroSharp.Z80Family;

internal sealed partial class Z80FamilyLanguageCompiler
{
    internal void BeginRuntimeIndexedAddressReuse(Z80FamilyIndexedAddressReuse reuse)
    {
        if (runtimeIndexedAddressReuse is not null)
        {
            throw new InternalCompilerError($"{targetName} runtime indexed address reuse scopes cannot be nested.");
        }

        EmitRuntimeIndexedAddressReuseOffset(reuse);
        runtimeIndexedAddressReuse = reuse;
    }

    internal void EndRuntimeIndexedAddressReuse()
    {
        runtimeIndexedAddressReuse = null;
    }

    private void EmitRuntimeIndexedMemberAddressToHl(SdkStorageLocation location, bool keepDe = false)
    {
        var runtime = location.RuntimeAccess
                      ?? throw new InternalCompilerError($"SDK storage '{location.ToDisplayString()}' has no runtime index.");
        var layout = storageAccess.StructArrayLayoutFor(runtime.BaseName);
        var baseAddress = VariableAddress(location);
        if (MatchesRuntimeIndexedAddressReuse(runtime))
        {
            builder.LoadHl(baseAddress);
            builder.AddHlDe();
            return;
        }

        // SDK word fields are read one byte at a time. Remembering the low
        // byte's address in HL leaves the high byte one INC HL away.
        var element = SdkElementAddressOf(runtime.Index, baseAddress, layout.Stride);
        if (TryMoveHeldElementAddress(element, keepDe))
        {
            return;
        }

        if (keepDe)
        {
            PushTemporaryDe();
        }

        EmitSdkByteExpressionToA(runtime.Index);
        EmitElementAddressFromAToHl(baseAddress, layout.Stride);
        if (keepDe)
        {
            PopTemporaryDe();
        }

        HoldElementAddress(element);
    }

    private bool MatchesRuntimeIndexedAddressReuse(SdkStorageLocation.RuntimeIndexedField runtime) =>
        runtimeIndexedAddressReuse is
        {
            BaseName: var reuseBase,
            IndexName: var reuseIndex,
        }
        && reuseBase == runtime.BaseName
        && runtime.Index is SdkByteExpression.Variable { Location: SdkStorageLocation.Local local }
        && reuseIndex == local.Name;

    private Z80FamilyElementAddress? SdkElementAddressOf(SdkByteExpression index, ushort baseAddress, int stride) =>
        index is SdkByteExpression.Variable { Location: SdkStorageLocation.Local indexLocal }
        && TryIndexStorage(indexLocal.Name, out var indexAddress)
            ? new Z80FamilyElementAddress(indexAddress, baseAddress, stride)
            : null;

    private void EmitRuntimeIndexedAddressReuseOffset(Z80FamilyIndexedAddressReuse reuse)
    {
        EmitSdkStorageLocationToA(new SdkStorageLocation.Local(reuse.IndexName));
        EmitMultiplyA(storageAccess.StructArrayLayoutFor(reuse.BaseName).Stride);
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
    }

    private void EmitMultiplyA(int multiplier)
    {
        if (multiplier <= 1)
        {
            return;
        }

        if (!int.IsPow2(multiplier))
        {
            builder.LoadBFromA();
        }
        var highestBit = 1;
        while (highestBit <= multiplier / 2)
        {
            highestBit <<= 1;
        }

        for (var bit = highestBit >> 1; bit != 0; bit >>= 1)
        {
            builder.AddAFromA();
            if ((multiplier & bit) != 0)
            {
                builder.AddAFromB();
            }
        }
    }

    internal ushort VariableAddress(string name) => EmitAddress(RawVariableAddress(name));

    private int RawVariableAddress(string name)
    {
        var scopedName = scopes.ScopedVariableName(name);
        if (!variables.TryGetValue(scopedName, out var address))
        {
            throw LocalScopes.NoStorage(name);
        }

        return address;
    }

    private bool TryIndexStorage(string name, out ushort address)
    {
        address = 0;
        if (!variables.TryGetValue(scopes.ScopedVariableName(name), out var raw))
        {
            return false;
        }
        address = EmitAddress(raw);
        return true;
    }

    // Moves HL to this access's address when HL holds an address through the same index and stride.
    // Preserves DE when keepDe is true.
    private bool TryMoveHeldElementAddress(Z80FamilyElementAddress? address, bool keepDe = false)
    {
        if (address is null
            || builder.ElementAddresses.Hl is not { } held
            || held.IndexAddress != address.IndexAddress
            || held.Stride != address.Stride)
        {
            return false;
        }

        var distance = address.FieldBase - held.FieldBase;
        if (Math.Abs(distance) <= 3)
        {
            for (var step = 0; step < Math.Abs(distance); step++)
            {
                if (distance > 0)
                {
                    builder.IncrementHl();
                }
                else
                {
                    builder.DecrementHl();
                }
            }
        }
        else
        {
            if (keepDe)
            {
                PushTemporaryDe();
            }

            builder.LoadDe(unchecked((ushort)distance));
            builder.AddHlDe();
            if (keepDe)
            {
                PopTemporaryDe();
            }
        }

        HoldElementAddress(address);
        return true;
    }

    // Word arrays can span more than 256 bytes. Add the zero-extended index twice in HL
    // so the ninth bit survives. Larger strides belong to struct arrays, limited to 255 bytes.
    private void EmitElementAddressFromAToHl(ushort fieldBase, int stride)
    {
        if (stride > 2)
        {
            EmitMultiplyA(stride);
        }

        builder.LoadHl(fieldBase);
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.AddHlDe();
        if (stride == 2)
        {
            builder.AddHlDe();
        }
    }

    private void HoldElementAddress(Z80FamilyElementAddress? address)
    {
        if (address is not null)
        {
            builder.ElementAddresses.HoldHl(address);
        }
    }
}
