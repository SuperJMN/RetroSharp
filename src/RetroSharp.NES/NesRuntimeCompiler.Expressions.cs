using System.Globalization;
using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using static RetroSharp.Sdk.LocalStorageTypes;

namespace RetroSharp.NES;

internal sealed partial class NesRuntimeCompiler
{
    private void EmitExpressionToA(ExpressionSyntax expression) => expressions.EmitToA(expression);

    public void EmitBinaryExpressionToA(BinaryExpressionSyntax binary)
    {
        switch (binary.Operator.Symbol)
        {
            // Byte contexts (mask, byte store, cast, byte argument or return) keep only the low byte, so a wide
            // constant is taken as its low byte, as the Z80 targets' byte immediates do.
            case "+":
                if (operands.TryConstant(binary.Right, out var addRight))
                {
                    EmitExpressionToA(binary.Left);
                    builder.ClearCarry();
                    builder.AddImmediate(addRight & 0xFF);
                    return;
                }

                if (operands.TryConstant(binary.Left, out var addLeft))
                {
                    EmitExpressionToA(binary.Right);
                    builder.ClearCarry();
                    builder.AddImmediate(addLeft & 0xFF);
                    return;
                }

                if (TryAddress(binary.Left, out var addAddress) && storageAccess.IsSideEffectFree(binary.Right))
                {
                    EmitExpressionToA(binary.Right);
                    builder.ClearCarry();
                    builder.Add(addAddress);
                    return;
                }

                if (TryAddress(binary.Right, out var addRightAddress))
                {
                    EmitExpressionToA(binary.Left);
                    builder.ClearCarry();
                    builder.Add(addRightAddress);
                    return;
                }

                EmitVariableOperandsToAAndScratch(binary.Left, binary.Right);
                builder.ClearCarry();
                builder.AddZeroPage(NesRuntimeMemoryLayout.Runtime.ExpressionScratch);
                return;
            case "-":
                if (operands.TryConstant(binary.Right, out var subtractRight))
                {
                    EmitExpressionToA(binary.Left);
                    builder.SetCarry();
                    builder.SubtractImmediate(subtractRight & 0xFF);
                    return;
                }

                if (TryAddress(binary.Right, out var subtractAddress))
                {
                    EmitExpressionToA(binary.Left);
                    builder.SetCarry();
                    builder.Subtract(subtractAddress);
                    return;
                }

                EmitVariableOperandsToAAndScratch(binary.Left, binary.Right);
                builder.SetCarry();
                builder.SubtractZeroPage(NesRuntimeMemoryLayout.Runtime.ExpressionScratch);
                return;
            case "&":
            case "|":
            case "^":
                if (!EmitBitwiseBinaryExpressionToA(binary))
                {
                    EmitVariableOperandsToAAndScratch(binary.Left, binary.Right);
                    EmitBitwise(binary.Operator.Symbol, NesRuntimeMemoryLayout.Runtime.ExpressionScratch);
                }

                return;
            case "*":
            case "/":
            case "%":
            case "<<":
            case ">>":
                EmitArithmeticExpressionToA(binary);
                return;
        }

        throw new InternalCompilerError($"Unsupported NES binary expression '{binary.Operator.Symbol}'.");
    }

    private bool EmitBitwiseBinaryExpressionToA(BinaryExpressionSyntax binary)
    {
        if (operands.TryConstant(binary.Right, out var rightConstant))
        {
            EmitExpressionToA(binary.Left);
            EmitBitwiseImmediate(binary.Operator.Symbol, rightConstant);
            return true;
        }

        if (operands.TryConstant(binary.Left, out var leftConstant))
        {
            EmitExpressionToA(binary.Right);
            EmitBitwiseImmediate(binary.Operator.Symbol, leftConstant);
            return true;
        }

        if (TryAddress(binary.Right, out var rightAddress))
        {
            EmitExpressionToA(binary.Left);
            EmitBitwise(binary.Operator.Symbol, rightAddress);
            return true;
        }

        if (TryAddress(binary.Left, out var leftAddress) && storageAccess.IsSideEffectFree(binary.Right))
        {
            EmitExpressionToA(binary.Right);
            EmitBitwise(binary.Operator.Symbol, leftAddress);
            return true;
        }

        return false;
    }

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

    private bool TryAddress(ExpressionSyntax expression, out ushort address)
    {
        return TryDirectAddress(expression, out address);
    }

    private bool TryDirectAddress(ExpressionSyntax expression, out ushort address)
    {
        switch (expression)
        {
            case CastSyntax cast:
                declarations.RequireByteBackedCast(cast);
                return TryDirectAddress(cast.Expression, out address);
            case IdentifierSyntax identifier:
                address = VariableAddress(identifier.Identifier);
                return true;
            case MemberAccessSyntax memberAccess:
                if (storageAccess.TryRuntimeIndexedMemberAccess(memberAccess, out _, out _))
                {
                    address = 0;
                    return false;
                }

                address = VariableAddress(LocalDeclarations.StorageName(memberAccess, "NES"));
                return true;
            case IndexExpressionSyntax indexExpression when operands.TryConstant(indexExpression.Index, out _):
                address = VariableAddress(LocalDeclarations.ElementName(indexExpression.Base, indexExpression.Index));
                return true;
            default:
                address = 0;
                return false;
        }
    }

    // Element 128 is the first word whose byte offset does not fit in X.
    private bool NeedsWideOffset(string array, string type) =>
        IsWordBackedType(type) && variables.ContainsKey(LocalDeclarations.IndexedElementName(scopes.ScopedVariableName(array), 128));

    private void EmitRuntimeArrayRead(string array, ExpressionSyntax index, Action<ushort, string> read)
    {
        var type = scopes.VariableStorageType(LocalDeclarations.IndexedElementName(array, 0));
        var address = ArrayBaseAddress(array);
        if (NeedsWideOffset(array, type))
        {
            EmitExpressionToA(index);
            EmitWideWordAccess(address, page => read(page, type));
            return;
        }

        EmitRuntimeIndexToX(index, StorageSize(type));
        read(address, type);
    }

    // A holds the original byte index. ASL leaves bit 8 of the offset in carry,
    // which TAX preserves. Only the final memory operation depends on the page.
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

    private void EmitRuntimeIndexToX(ExpressionSyntax index, int stride)
    {
        if (TryLoadHeldElementOffsetToX(index, stride))
        {
            return;
        }

        EmitExpressionToA(index);
        EmitMultiplyA(stride);
        builder.TransferAToX();
    }

    private void EmitRuntimeMemberIndexToX(IndexExpressionSyntax indexExpression)
    {
        var layout = storageAccess.StructArrayLayoutFor(LocalDeclarations.StorageName(indexExpression.Base));
        EmitRuntimeIndexToX(indexExpression.Index, layout.Stride);
    }

    private void EmitRuntimeMemberIndexToX(string baseIdentifier, SdkByteExpression index)
    {
        var layout = storageAccess.StructArrayLayoutFor(baseIdentifier);
        if (TryLoadHeldElementOffsetToX(index, layout.Stride))
        {
            return;
        }

        if (index is SdkByteExpression.Variable { Location: SdkStorageLocation.Local local }
            && transientCaptures.Contains(local.Name))
        {
            EmitTransientCaptureToA(local.Name);
        }
        else
        {
            sdkOperationLowerer.EmitSdkByteExpressionToA(index);
        }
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

    private ushort ArrayBaseAddress(string baseIdentifier)
    {
        return VariableAddress(LocalDeclarations.IndexedElementName(baseIdentifier, 0));
    }

    private ushort RuntimeIndexedMemberBaseAddress(IndexExpressionSyntax indexExpression, string fieldName)
    {
        _ = storageAccess.StructArrayLayoutFor(LocalDeclarations.StorageName(indexExpression.Base)).FieldOffsets[fieldName];
        return VariableAddress(LocalDeclarations.IndexedMemberName(LocalDeclarations.StorageName(indexExpression.Base), 0, fieldName));
    }

    private bool PreservesX(ExpressionSyntax expression)
    {
        if (operands.TryConstant(expression, out _))
        {
            return true;
        }

        return expression switch
        {
            IdentifierSyntax => true,
            MemberAccessSyntax memberAccess => !storageAccess.TryRuntimeIndexedMemberAccess(memberAccess, out _, out _),
            IndexExpressionSyntax indexExpression => operands.TryConstant(indexExpression.Index, out _),
            CastSyntax cast => PreservesX(cast.Expression),
            ConditionalExpressionSyntax conditional => PreservesX(conditional.Condition) && PreservesX(conditional.WhenTrue) && PreservesX(conditional.WhenFalse),
            BinaryExpressionSyntax binary => PreservesX(binary.Left) && PreservesX(binary.Right),
            _ => false,
        };
    }

    private ushort VariableAddress(string name) => EmitAddress(RawVariableAddress(name));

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
