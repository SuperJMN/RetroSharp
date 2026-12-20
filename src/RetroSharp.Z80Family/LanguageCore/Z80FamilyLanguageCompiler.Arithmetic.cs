using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using static RetroSharp.Sdk.LocalStorageTypes;

namespace RetroSharp.Z80Family;

// Multiplication, division, remainder and shifts. A byte destination computes at 8 bits; a word
// destination or a comparison with a word operand computes at 16 bits with each leaf widened by its
// own type; a comparison that is a word only because an i8 meets an unsigned byte computes each
// side as a byte and widens it by its sign (OperandTypes.ByteComparand). `/`, `%` and `>>` read
// every bit of their operands, so a byte destination still computes them at 16 bits when an
// operand is a word. `/`, `%` are signed when either operand is signed storage, and `>>` when its
// left operand is.
internal sealed partial class Z80FamilyLanguageCompiler
{
    /// <summary>The runtime multiply, divide and shift loops emitted so far, by the function that holds each.</summary>
    internal IReadOnlyList<RuntimeArithmeticSequence> ArithmeticSequences => arithmeticRecorder.Sequences;

    /// <summary>The locals this compiler allocated for constructs it declared storage for, by the function that holds each.</summary>
    internal IReadOnlyList<CompilerStorageSlot> CompilerStorage => storageRecorder.Slots;

    private void EmitArithmeticExpressionToA(BinaryExpressionSyntax binary)
    {
        // The byte of a word in fixed storage shifted right by 8 is its high byte, read where it lives.
        if (binary.Operator.Symbol == ">>"
            && Operands.TryConstant(binary.Right, out var count) && count == 8
            && WordStorage(binary.Left) is { } high)
        {
            builder.LoadA(high);
            return;
        }

        if (Operands.ComputesAtWord(binary, binary.Left, inWord: false))
        {
            // An enclosing indexed compound store may keep a byte in C; the word path loads BC.
            var saveBc = !CanUseBcForWordOp;
            if (saveBc)
            {
                PushTemporaryBc();
            }

            EmitWordArithmeticToDe(binary);
            builder.LoadAFromE();
            if (saveBc)
            {
                PopTemporaryBc();
            }

            return;
        }

        switch (binary.Operator.Symbol)
        {
            case "*":
                EmitByteMultiplyToA(binary);
                return;
            case "/":
                EmitByteDivideToA(binary, remainder: false);
                return;
            case "%":
                EmitByteDivideToA(binary, remainder: true);
                return;
            default:
                EmitByteShiftToA(binary);
                return;
        }
    }

    // Strips casts between 16-bit word types (u16/i16), which keep the exact same 16-bit value.
    // Never strips byte casts (u8/i8/bool), which truncate and re-extend.
    private static ExpressionSyntax UnwrapWordCast(ExpressionSyntax expression)
    {
        while (expression is CastSyntax { Type: "u16" or "i16" } cast)
        {
            expression = cast.Expression;
        }

        return expression;
    }

    // The address of the high byte of a word variable, field or element in fixed storage, through casts between word
    // types; null for anything else.
    private ushort? WordStorage(ExpressionSyntax expression)
    {
        expression = UnwrapWordCast(expression);

        return expression is IdentifierSyntax or MemberAccessSyntax or IndexExpressionSyntax
               && !(expression is IdentifierSyntax identifier && transientCaptures.Contains(identifier.Identifier))
               && TryDirectStorageExpression(expression, out var address, out var type)
               && IsWordBackedType(type)
            ? HighAddress(address)
            : null;
    }

    private void EmitByteMultiplyToA(BinaryExpressionSyntax binary)
    {
        if (Operands.TryConstant(binary.Right, out var rightConstant))
        {
            EmitExpressionToA(binary.Left);
            EmitMultiplyAByConstant(rightConstant);
            return;
        }

        if (Operands.TryConstant(binary.Left, out var leftConstant))
        {
            EmitExpressionToA(binary.Right);
            EmitMultiplyAByConstant(leftConstant);
            return;
        }

        EmitVariableOperandsToAAndB(binary.Left, binary.Right);
        arithmeticRecorder.Record(binary.Operator.Symbol, word: false);
        builder.Emit(Z80FamilyArithmetic.MultiplyBytes());
    }

    private void EmitMultiplyAByConstant(int multiplier)
    {
        var value = multiplier & 0xFF;
        if (value == 0)
        {
            builder.XorA();
            return;
        }

        EmitMultiplyA(value);
    }

    // The frontend rejects a constant zero divisor. A zero a target substitutes into a helper argument
    // is a runtime value, so the byte and word divisions send it to the runtime loop and its result.
    private void EmitByteDivideToA(BinaryExpressionSyntax binary, bool remainder)
    {
        var signed = Operands.IsSignedArithmetic(binary.Left) || Operands.IsSignedArithmetic(binary.Right);
        if (Operands.TryConstant(binary.Right, out var divisor))
        {
            EmitExpressionToA(binary.Left);
            if (divisor == 1)
            {
                if (remainder)
                {
                    builder.XorA();
                }

                return;
            }

            if (int.IsPow2(divisor))
            {
                if (signed)
                {
                    builder.Emit(Z80FamilyArithmetic.DivideSignedByteByPowerOfTwo(int.Log2(divisor), remainder));
                }
                else if (remainder)
                {
                    builder.AndImmediate(divisor - 1);
                }
                else
                {
                    builder.Emit(Z80FamilyArithmetic.ShiftByteByConstant(int.Log2(divisor), left: false, arithmetic: false));
                }

                return;
            }

            builder.Emit(0x06, (byte)(divisor & 0xFF)); // LD B,divisor
        }
        else
        {
            EmitVariableOperandsToAAndB(binary.Left, binary.Right);
        }

        arithmeticRecorder.Record(binary.Operator.Symbol, word: false, signed);
        if (signed)
        {
            builder.Emit(Z80FamilyArithmetic.DivideSignedBytes(remainder));
            return;
        }

        builder.Emit(Z80FamilyArithmetic.DivideBytes());
        if (!remainder)
        {
            builder.LoadAFromE();
        }
    }

    // The frontend rejects a negative constant count. One a target substitutes into a helper argument is
    // a runtime value, so the byte and word shifts read it unsigned in the runtime loop, like any count.
    private void EmitByteShiftToA(BinaryExpressionSyntax binary)
    {
        var left = binary.Operator.Symbol == "<<";
        var arithmetic = Operands.IsArithmeticShift(binary);
        if (Operands.TryConstant(binary.Right, out var count) && count >= 0)
        {
            EmitExpressionToA(binary.Left);
            builder.Emit(Z80FamilyArithmetic.ShiftByteByConstant(count, left, arithmetic));
            return;
        }

        EmitVariableOperandsToAAndB(binary.Left, binary.Right);
        arithmeticRecorder.Record(binary.Operator.Symbol, word: false);
        builder.Emit(Z80FamilyArithmetic.ShiftByteByVariable(left, arithmetic));
    }

    /// <summary>
    /// Evaluates a word arithmetic or bitwise expression into DE. The loops save the BC and HL
    /// they use; operand evaluation may clobber B and C as the other word paths do.
    /// </summary>
    private void EmitWordArithmeticToDe(BinaryExpressionSyntax binary)
    {
        switch (binary.Operator.Symbol)
        {
            case "<<":
            case ">>":
                EmitWordShiftToDe(binary);
                return;
            case "&":
            case "|":
            case "^":
                EmitWordBitwiseToDe(binary);
                return;
            case "*":
                EmitWordMultiplyToDe(binary);
                return;
            default:
                EmitWordDivideToDe(binary, remainder: binary.Operator.Symbol == "%");
                return;
        }
    }

    private void EmitWordShiftToDe(BinaryExpressionSyntax binary)
    {
        var left = binary.Operator.Symbol == "<<";
        var arithmetic = Operands.IsArithmeticShift(binary);
        if (Operands.TryConstant(binary.Right, out var count) && count >= 0)
        {
            EmitWordOperandToDe(binary.Left);
            builder.Emit(Z80FamilyArithmetic.ShiftWordByConstant(count, left, arithmetic));
            return;
        }

        PushTemporaryBc();
        EmitWordOperandsToDeAndBc(binary.Left, binary.Right);
        arithmeticRecorder.Record(binary.Operator.Symbol, word: true);
        builder.Emit(Z80FamilyArithmetic.ShiftWordByVariable(left, arithmetic));
        PopTemporaryBc();
    }

    private void EmitWordBitwiseToDe(BinaryExpressionSyntax binary)
    {
        var op = binary.Operator.Symbol;
        var constantOperand = Operands.TryConstant(binary.Right, out var mask)
            ? binary.Left
            : Operands.TryConstant(binary.Left, out mask) ? binary.Right : null;
        if (constantOperand is not null)
        {
            EmitWordOperandToDe(constantOperand);
            EmitWordBitwiseConstantByte(op, mask & 0xFF, highByte: false);
            EmitWordBitwiseConstantByte(op, (mask >> 8) & 0xFF, highByte: true);
            return;
        }

        PushTemporaryBc();
        EmitWordOperandsToDeAndBc(binary.Left, binary.Right);
        builder.Emit(Z80FamilyArithmetic.BitwiseWords(op));
        PopTemporaryBc();
    }

    private void EmitWordBitwiseConstantByte(string op, int byteMask, bool highByte)
    {
        if ((op == "&" && byteMask == 0xFF) || (op is "|" or "^" && byteMask == 0x00))
        {
            return;
        }

        if (op == "&" && byteMask == 0x00)
        {
            if (highByte) builder.LoadDImmediate(0);
            else builder.LoadEImmediate(0);
            return;
        }

        if (op == "|" && byteMask == 0xFF)
        {
            if (highByte) builder.LoadDImmediate(0xFF);
            else builder.LoadEImmediate(0xFF);
            return;
        }

        if (highByte) builder.LoadAFromD();
        else builder.LoadAFromE();
        EmitBitwiseImmediate(op, byteMask);
        if (highByte) builder.LoadDFromA();
        else builder.LoadEFromA();
    }

    private void EmitWordMultiplyToDe(BinaryExpressionSyntax binary)
    {
        var constantOperand = Operands.TryConstant(binary.Right, out var multiplier)
            ? binary.Left
            : Operands.TryConstant(binary.Left, out multiplier) ? binary.Right : null;
        if (constantOperand is not null)
        {
            EmitWordOperandToDe(constantOperand);
            var value = multiplier & 0xFFFF;
            if (value != 0 && int.IsPow2(value))
            {
                builder.Emit(Z80FamilyArithmetic.ShiftWordByConstant(int.Log2(value), left: true, arithmetic: false));
                return;
            }

            PushTemporaryHl();
            builder.Emit(Z80FamilyArithmetic.MultiplyWordByConstant(value));
            builder.LoadDeFromHl();
            PopTemporaryHl();
            return;
        }

        PushTemporaryBc();
        PushTemporaryHl();
        EmitWordOperandsToDeAndBc(binary.Left, binary.Right);
        arithmeticRecorder.Record(binary.Operator.Symbol, word: true);
        builder.Emit(Z80FamilyArithmetic.MultiplyWords());
        builder.LoadDeFromHl();
        PopTemporaryHl();
        PopTemporaryBc();
    }

    private void EmitWordDivideToDe(BinaryExpressionSyntax binary, bool remainder)
    {
        var signed = Operands.IsSignedArithmetic(binary.Left) || Operands.IsSignedArithmetic(binary.Right);
        if (Operands.TryConstant(binary.Right, out var divisor))
        {
            var value = divisor & 0xFFFF;
            // A signed divisor of 32768 does not exist at 16 bits; it takes the general path.
            if (signed && int.IsPow2(value) && value <= 0x4000)
            {
                EmitWordOperandToDe(binary.Left);
                builder.Emit(Z80FamilyArithmetic.DivideSignedWordByPowerOfTwo(int.Log2(value), remainder));
                return;
            }

            if (!signed && int.IsPow2(value))
            {
                EmitWordOperandToDe(binary.Left);
                if (remainder)
                {
                    builder.LoadAFromE();
                    builder.AndImmediate((value - 1) & 0xFF);
                    builder.LoadEFromA();
                    builder.LoadAFromD();
                    builder.AndImmediate((value - 1) >> 8);
                    builder.LoadDFromA();
                }
                else
                {
                    builder.Emit(Z80FamilyArithmetic.ShiftWordByConstant(int.Log2(value), left: false, arithmetic: false));
                }

                return;
            }
        }

        PushTemporaryBc();
        PushTemporaryHl();
        EmitWordOperandsToDeAndBc(binary.Left, binary.Right);
        arithmeticRecorder.Record(binary.Operator.Symbol, word: true, signed);
        builder.Emit(signed ? Z80FamilyArithmetic.DivideSignedWords(remainder) : Z80FamilyArithmetic.DivideWords());
        if (remainder)
        {
            builder.LoadDeFromHl();
        }

        PopTemporaryHl();
        PopTemporaryBc();
    }

    private void EmitWordOperandsToDeAndBc(ExpressionSyntax left, ExpressionSyntax right)
    {
        if (Operands.TryConstant(right, out var constant))
        {
            EmitWordOperandToDe(left);
            builder.LoadBc((ushort)(constant & 0xFFFF));
            return;
        }

        if (TryDirectStorageExpression(right, out var address, out var type))
        {
            EmitWordOperandToDe(left);
            if (IsWordBackedType(type) && PreferBcWordLoad)
            {
                builder.LoadBcAbsolute(address);
                return;
            }

            builder.LoadA(address);
            builder.LoadCFromA();
            EmitLoadHighByteToB(address, type);
            return;
        }

        EmitWordOperandToDe(left);
        PushTemporaryDe();
        EmitWordOperandToDe(right);
        builder.LoadBcFromDe();
        PopTemporaryDe();
    }

    /// <summary>DE = <paramref name="expression"/> as a word, widened by its own type.</summary>
    internal void EmitWordOperandToDe(ExpressionSyntax expression)
    {
        expression = UnwrapWordCast(expression);
        if (Operands.TryConstant(expression, out var constant))
        {
            builder.LoadDe((ushort)(constant & 0xFFFF));
            return;
        }

        if (TryDirectStorageExpression(expression, out var address, out var type))
        {
            if (IsWordBackedType(type))
            {
                builder.LoadDeAbsolute(address);
                return;
            }

            builder.LoadA(address);
            builder.LoadEFromA();
            if (type == "i8")
            {
                EmitSignExtensionFromA();
                builder.LoadDFromA();
            }
            else
            {
                builder.LoadDImmediate(0);
            }

            return;
        }

        if (TryEmitRuntimeIndexedWordToDe(expression))
        {
            return;
        }

        if (expression is BinaryExpressionSyntax sum && IsSimpleWordSum(sum))
        {
            EmitSimpleWordSumToDe(sum);
            return;
        }

        if (expression is BinaryExpressionSyntax arith && LanguageFrontend.IsWordArithmeticOrBitwiseOperator(arith.Operator.Symbol))
        {
            EmitWordArithmeticToDe(arith);
            return;
        }

        EmitWordExpressionToStorage(expression, storageLayout.WordScratchLow, Operands.WordTypeOf(expression));
        builder.LoadDeAbsolute(storageLayout.WordScratchLow);
    }

    // A word sum or difference nested to the left whose first operand evaluates into DE without word
    // scratch (constant, fixed storage, runtime-indexed element, or word arithmetic/bitwise) and whose
    // right operands are constants or fixed storage.
    private bool IsSimpleWordSum(BinaryExpressionSyntax sum) =>
        sum.Operator.Symbol is "+" or "-"
        && IsConstantOrDirectStorage(UnwrapWordCast(sum.Right))
        && CanEmitSimpleWordSumLeft(sum.Left);

    private bool CanEmitSimpleWordSumLeft(ExpressionSyntax expression)
    {
        var unwrapped = UnwrapWordCast(expression);
        return IsConstantOrDirectStorage(unwrapped)
               || IsRuntimeIndexedWordOperand(unwrapped)
               || (unwrapped is BinaryExpressionSyntax binary
                   && (IsSimpleWordSum(binary) || LanguageFrontend.IsWordArithmeticOrBitwiseOperator(binary.Operator.Symbol)));
    }

    private bool IsConstantOrDirectStorage(ExpressionSyntax expression) =>
        Operands.TryConstant(expression, out _) || TryDirectStorageExpression(expression, out _, out _);

    private void EmitSimpleWordSumToDe(BinaryExpressionSyntax sum)
    {
        var subtract = sum.Operator.Symbol == "-";
        var left = UnwrapWordCast(sum.Left);
        var right = UnwrapWordCast(sum.Right);
        if (TryEmitDirectWordSumToHl(left, subtract, right))
        {
            builder.LoadDeFromHl();
            return;
        }

        if (left is BinaryExpressionSyntax leftSum && IsSimpleWordSum(leftSum))
        {
            EmitSimpleWordSumToDe(leftSum);
            EmitWordStepToDe(null, subtract, right);
            return;
        }

        // A left operand in storage that is not i8 is read byte by byte inside the step: its high
        // byte loads without touching the carry of the low-byte operation.
        if (!Operands.TryConstant(left, out _)
            && TryDirectStorageExpression(left, out _, out var leftType)
            && leftType != "i8")
        {
            EmitWordStepToDe(left, subtract, right);
            return;
        }

        EmitWordOperandToDe(left);
        EmitWordStepToDe(null, subtract, right);
    }

    // DE = left +/- right, where left is DE (null) or a non-i8 operand in fixed storage and right is a
    // constant or fixed storage.
    private void EmitWordStepToDe(ExpressionSyntax? left, bool subtract, ExpressionSyntax right) =>
        EmitWordStepToTarget(left, subtract, right, result: null);

    private void EmitWordStepToTarget(ExpressionSyntax? left, bool subtract, ExpressionSyntax right, WordSite? result)
    {
        WordSite? leftSite = null;
        if (left is not null && TryDirectStorageExpression(left, out var leftAddress, out var leftType))
        {
            leftSite = new WordSite(leftAddress, leftType);
        }

        if (Operands.TryConstant(right, out var constant))
        {
            EmitWordStep(leftSite, subtract, null, constant, result);
            return;
        }

        TryDirectStorageExpression(right, out var rightAddress, out var rightType);
        EmitWordStep(leftSite, subtract, new WordSite(rightAddress, rightType), 0, result);
    }

    // Whether TryEmitRuntimeIndexedWordToDe reads this expression with an index loaded from fixed
    // storage, so reading it uses no word scratch.
    private bool IsRuntimeIndexedWordOperand(ExpressionSyntax expression) => expression switch
    {
        MemberAccessSyntax memberAccess when storageAccess.TryRuntimeIndexedMemberAccess(memberAccess, out var indexedBase, out var fieldName) =>
            TryIndexStorage(indexedBase.Index, out _)
            && IsByteBackedType(scopes.VariableStorageType(LocalDeclarations.IndexedMemberName(LocalDeclarations.StorageName(indexedBase.Base), 0, fieldName))),
        IndexExpressionSyntax indexExpression when !Operands.TryConstant(indexExpression.Index, out _)
                                                   && !TryDirectStorageExpression(indexExpression, out _, out _) =>
            TryIndexStorage(indexExpression.Index, out _)
            && IsByteBackedType(scopes.VariableStorageType(LocalDeclarations.IndexedElementName(LocalDeclarations.StorageName(indexExpression.Base), 0))),
        _ => false,
    };

    // DE = a runtime-indexed element or field, read through HL without the word scratch.
    private bool TryEmitRuntimeIndexedWordToDe(ExpressionSyntax expression)
    {
        string type;
        switch (expression)
        {
            case MemberAccessSyntax memberAccess when storageAccess.TryRuntimeIndexedMemberAccess(memberAccess, out var indexedBase, out var fieldName):
                type = scopes.VariableStorageType(LocalDeclarations.IndexedMemberName(LocalDeclarations.StorageName(indexedBase.Base), 0, fieldName));
                if (!IsByteBackedType(type))
                {
                    return false;
                }

                EmitRuntimeIndexedMemberAddressToHl(indexedBase, fieldName);
                break;
            case IndexExpressionSyntax indexExpression when !Operands.TryConstant(indexExpression.Index, out _)
                                                              && !TryDirectStorageExpression(indexExpression, out _, out _):
                type = scopes.VariableStorageType(LocalDeclarations.IndexedElementName(LocalDeclarations.StorageName(indexExpression.Base), 0));
                if (!IsByteBackedType(type))
                {
                    return false;
                }

                EmitRuntimeIndexedAddressToHl(LocalDeclarations.StorageName(indexExpression.Base), indexExpression.Index);
                break;
            default:
                return false;
        }

        if (IsWordBackedType(type))
        {
            builder.LoadEFromHl();
            builder.IncrementHl();
            builder.LoadDFromHl();
            return true;
        }

        builder.LoadAFromHl();
        builder.LoadEFromA();
        if (type == "i8")
        {
            EmitSignExtensionFromA();
            builder.LoadDFromA();
        }
        else
        {
            builder.LoadDImmediate(0);
        }

        return true;
    }

    private void EmitStoreDeToWordStorage(ushort address) => builder.StoreDeAbsolute(address);
}
