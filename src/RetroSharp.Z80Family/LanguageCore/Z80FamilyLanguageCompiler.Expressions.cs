using System.Globalization;
using System.Text;
using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Sdk;
using RetroSharp.Sdk.CompilerModel;
using static RetroSharp.Sdk.LocalStorageTypes;

namespace RetroSharp.Z80Family;

internal sealed partial class Z80FamilyLanguageCompiler
{
    internal void EmitExpressionToA(ExpressionSyntax expression) => expressions.EmitToA(expression);

    public void EmitValueCallToA(FunctionCall call)
    {
        // A target lowers a word intrinsic only as a word, in HL; a byte context takes its low byte, as it does any
        // word's (#3367).
        if (IsWordIntrinsicCall(call) && targetLowering.TryEmitWordValueCall(call))
        {
            builder.LoadAFromL();
            return;
        }

        if (targetLowering.TryEmitValueCall(call) || TryEmitUserValueFunction(call))
        {
            return;
        }

        throw UnsupportedCall(call);
    }

    private bool IsWordIntrinsicCall(FunctionCall call) =>
        program.Functions.TryGetValue(call.Name, out var function)
        && function.IsExtern
        && TargetIntrinsicResolver.TryResolve(function, program.TargetIntrinsics, out var intrinsic, out _)
        && intrinsic.ReturnKind == TargetIntrinsicReturnKind.I16;

    public void EmitBinaryExpressionToA(BinaryExpressionSyntax binary)
    {
        switch (binary.Operator.Symbol)
        {
            case "+":
                if (Operands.TryConstant(binary.Right, out var addRight))
                {
                    EmitExpressionToA(binary.Left);
                    builder.AddAImmediate(addRight);
                    return;
                }

                if (Operands.TryConstant(binary.Left, out var addLeft))
                {
                    EmitExpressionToA(binary.Right);
                    builder.AddAImmediate(addLeft);
                    return;
                }

                if (!PreservesB(binary.Left) || !storageAccess.IsSideEffectFree(binary.Right))
                {
                    EmitVariableOperandsToAAndB(binary.Left, binary.Right);
                    builder.AddAFromB();
                    return;
                }

                EmitExpressionToA(binary.Right);
                builder.LoadBFromA();
                EmitExpressionToA(binary.Left);
                builder.AddAFromB();
                return;
            case "-":
                if (Operands.TryConstant(binary.Right, out var subtractRight))
                {
                    EmitExpressionToA(binary.Left);
                    builder.SubtractAImmediate(subtractRight);
                    return;
                }

                EmitVariableOperandsToAAndB(binary.Left, binary.Right);
                builder.SubtractB();
                return;
            case "&":
            case "|":
            case "^":
                EmitBitwiseBinaryExpressionToA(binary);
                return;
            case "*":
            case "/":
            case "%":
            case "<<":
            case ">>":
                EmitArithmeticExpressionToA(binary);
                return;
        }

        throw new InternalCompilerError($"Unsupported {targetName} binary expression '{binary.Operator.Symbol}'.");
    }

    private void EmitBitwiseBinaryExpressionToA(BinaryExpressionSyntax binary)
    {
        if (Operands.TryConstant(binary.Right, out var rightConstant))
        {
            EmitExpressionToA(binary.Left);
            EmitBitwiseImmediate(binary.Operator.Symbol, rightConstant);
            return;
        }

        if (Operands.TryConstant(binary.Left, out var leftConstant))
        {
            EmitExpressionToA(binary.Right);
            EmitBitwiseImmediate(binary.Operator.Symbol, leftConstant);
            return;
        }

        if (!PreservesB(binary.Left) || !storageAccess.IsSideEffectFree(binary.Right))
        {
            EmitVariableOperandsToAAndB(binary.Left, binary.Right);
            EmitBitwiseAFromB(binary.Operator.Symbol);
            return;
        }

        EmitExpressionToA(binary.Right);
        builder.LoadBFromA();
        EmitExpressionToA(binary.Left);
        EmitBitwiseAFromB(binary.Operator.Symbol);
    }

    // Whether evaluating the expression into A leaves B untouched, so B can hold the other operand.
    private bool PreservesB(ExpressionSyntax expression)
    {
        if (Operands.TryConstant(expression, out _))
        {
            return true;
        }

        return expression switch
        {
            IdentifierSyntax => true,
            MemberAccessSyntax memberAccess => !storageAccess.TryRuntimeIndexedMemberAccess(memberAccess, out _, out _),
            IndexExpressionSyntax indexExpression => Operands.TryConstant(indexExpression.Index, out _),
            CastSyntax cast => PreservesB(cast.Expression),
            _ => false,
        };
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
                throw new InternalCompilerError($"Unsupported {targetName} bitwise operator '{op}'.");
        }
    }

    private void EmitBitwiseAFromB(string op)
    {
        switch (op)
        {
            case "&":
                builder.AndAFromB();
                return;
            case "|":
                builder.OrAFromB();
                return;
            case "^":
                builder.XorAFromB();
                return;
            default:
                throw new InternalCompilerError($"Unsupported {targetName} bitwise operator '{op}'.");
        }
    }

    private void EmitBitwiseAFromC(string op)
    {
        switch (op)
        {
            case "&":
                builder.AndAFromC();
                return;
            case "|":
                builder.OrAFromC();
                return;
            case "^":
                builder.XorAFromC();
                return;
            default:
                throw new InternalCompilerError($"Unsupported {targetName} bitwise operator '{op}'.");
        }
    }

    private void EmitRuntimeIndexedAddressToHl(string baseIdentifier, ExpressionSyntax index)
    {
        var element = ElementAddressOf(baseIdentifier, index, fieldName: null);
        if (TryMoveHeldElementAddress(element))
        {
            return;
        }

        var baseAddress = VariableAddress(LocalDeclarations.IndexedElementName(baseIdentifier, 0));
        var elementSize = StorageSize(scopes.VariableStorageType(LocalDeclarations.IndexedElementName(baseIdentifier, 0)));
        EmitExpressionToA(index);
        EmitMultiplyA(elementSize);
        builder.LoadHl(baseAddress);
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.AddHlDe();
        HoldElementAddress(element);
    }

    private void EmitRuntimeIndexedMemberAddressToHl(IndexExpressionSyntax indexExpression, string fieldName)
    {
        var element = ElementAddressOf(LocalDeclarations.StorageName(indexExpression.Base), indexExpression.Index, fieldName);
        if (TryMoveHeldElementAddress(element))
        {
            return;
        }

        var layout = storageAccess.StructArrayLayoutFor(LocalDeclarations.StorageName(indexExpression.Base));
        _ = layout.FieldOffsets[fieldName];
        var baseAddress = VariableAddress(LocalDeclarations.IndexedMemberName(LocalDeclarations.StorageName(indexExpression.Base), 0, fieldName));
        EmitExpressionToA(indexExpression.Index);
        EmitMultiplyA(layout.Stride);
        builder.LoadHl(baseAddress);
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.AddHlDe();
        HoldElementAddress(element);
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

        // An SDK argument reads a word field one byte at a time, so the element address HL holds is
        // followed here as in the language core: the high byte is then one INC HL away.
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
        EmitMultiplyA(layout.Stride);
        builder.LoadHl(baseAddress);
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.AddHlDe();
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
        && TryIndexStorage(new IdentifierSyntax(indexLocal.Name), out var indexAddress)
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

        builder.LoadBFromA();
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

    private bool PreservesHl(ExpressionSyntax expression)
    {
        if (Operands.TryConstant(expression, out _))
        {
            return true;
        }

        return expression switch
        {
            IdentifierSyntax => true,
            MemberAccessSyntax memberAccess => !storageAccess.TryRuntimeIndexedMemberAccess(memberAccess, out _, out _),
            IndexExpressionSyntax indexExpression => Operands.TryConstant(indexExpression.Index, out _),
            CastSyntax cast => PreservesHl(cast.Expression),
            ConditionalExpressionSyntax conditional => PreservesHl(conditional.Condition) && PreservesHl(conditional.WhenTrue) && PreservesHl(conditional.WhenFalse),
            BinaryExpressionSyntax binary => PreservesHl(binary.Left) && PreservesHl(binary.Right),
            _ => false,
        };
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
}
