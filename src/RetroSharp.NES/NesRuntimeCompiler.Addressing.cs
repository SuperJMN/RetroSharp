using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Core;
using RetroSharp.Sdk;

namespace RetroSharp.NES;

internal sealed partial class NesRuntimeCompiler
{
    private void EmitBitwiseImmediate(string op, int value)
    {
        var mask = value & 0xFF;
        switch (op)
        {
            case "&":
                builder.AndImmediate(mask);
                return;
            case "|":
                builder.OrImmediate(mask);
                return;
            case "^":
                builder.XorImmediate(mask);
                return;
            default:
                throw new InternalCompilerError($"Unsupported NES bitwise operator '{op}'.");
        }
    }

    private void EmitBitwise(string op, ushort address)
    {
        switch (op)
        {
            case "&":
                builder.And(address);
                return;
            case "|":
                builder.Or(address);
                return;
            case "^":
                builder.Xor(address);
                return;
            default:
                throw new InternalCompilerError($"Unsupported NES bitwise operator '{op}'.");
        }
    }

    private void EmitWideWordAccess(ushort address, Action<ushort> access)
    {
        var upper = builder.CreateLabel("word_upper");
        var end = builder.CreateLabel("word_end");
        builder.ShiftLeftA();
        builder.TransferAToX();
        builder.BranchRelative(0xB0, upper); // BCS
        access(address);
        builder.JumpAbsolute(end);
        builder.Label(upper);
        access(checked((ushort)(address + 256)));
        builder.Label(end);
    }

    private void EmitRuntimeMemberIndexToX(string baseIdentifier, SdkByteExpression index)
    {
        var layout = storageAccess.StructArrayLayoutFor(baseIdentifier);
        sdkOperationLowerer.EmitSdkByteExpressionToA(index);
        EmitMultiplyA(layout.Stride);
        builder.TransferAToX();
    }

    private void EmitMultiplyA(int multiplier)
    {
        if (multiplier <= 1)
        {
            return;
        }

        var highestBit = 0;
        for (var remaining = multiplier; remaining > 1; remaining >>= 1)
        {
            highestBit++;
        }

        if ((multiplier & (multiplier - 1)) == 0)
        {
            for (var bit = 0; bit < highestBit; bit++)
            {
                builder.ShiftLeftA();
            }

            return;
        }

        builder.StoreAZeroPage(NesRuntimeMemoryLayout.Runtime.IndexScratch);
        for (var bit = highestBit - 1; bit >= 0; bit--)
        {
            builder.ShiftLeftA();
            if ((multiplier & (1 << bit)) != 0)
            {
                builder.ClearCarry();
                builder.AddZeroPage(NesRuntimeMemoryLayout.Runtime.IndexScratch);
            }
        }
    }

    private int RawVariableAddress(string name)
    {
        var scopedName = scopes.ScopedVariableName(name);
        if (!variables.TryGetValue(scopedName, out var address))
        {
            throw LocalScopes.NoStorage(name);
        }

        return address;
    }
}
