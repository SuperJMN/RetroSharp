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
}
