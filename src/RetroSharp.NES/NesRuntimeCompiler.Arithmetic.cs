using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using static RetroSharp.Sdk.LocalStorageTypes;

namespace RetroSharp.NES;

// Multiplication, division, remainder and shifts. A byte destination computes at 8 bits; a word
// destination or a comparison with a word operand computes at 16 bits with each leaf widened by its
// own type; a comparison that is a word only because an i8 meets an unsigned byte computes each
// side as a byte and widens it by its sign (OperandTypes.ByteComparand). `/`, `%` and `>>` read
// every bit of their operands, so a byte destination still computes them at 16 bits when an
// operand is a word. `/`, `%` are signed when either operand is signed storage, and `>>` when its
// left operand is. Loops run a fixed number of iterations (8 for bytes, 16 for words).
internal sealed partial class NesRuntimeCompiler
{
    // Seven bytes reserved from the user locals the first time an operation needs them:
    // the left operand (and quotient), the right operand (and shift count), the accumulator
    // (product and remainder) and the loop counter. Operands are evaluated before a sequence
    // fills these bytes, so nested operations share them.
    private ushort? arithmeticArea;

    private ushort ArithmeticLeft => arithmeticArea ??= ReservePinnedStorage(7, UserStorageRequest.Scratch(7));

    private ushort ArithmeticRight => checked((ushort)(ArithmeticLeft + 2));

    private ushort ArithmeticAccumulator => checked((ushort)(ArithmeticLeft + 4));

    private ushort ArithmeticCounter => checked((ushort)(ArithmeticLeft + 6));

    /// <summary>The runtime multiply, divide and shift loops emitted so far, by the function that holds each.</summary>
    internal IReadOnlyList<RuntimeArithmeticSequence> ArithmeticSequences => arithmeticRecorder.Sequences;

    /// <summary>The locals this compiler allocated for constructs it declared storage for, by the function that holds each.</summary>
    internal IReadOnlyList<CompilerStorageSlot> CompilerStorage => storageRecorder.Slots;

    private void EmitArithmeticExpressionToA(BinaryExpressionSyntax binary)
    {
        // The byte of a word in fixed storage shifted right by 8 is its high byte, read where it lives.
        if (binary.Operator.Symbol == ">>"
            && operands.TryConstant(binary.Right, out var count) && count == 8
            && WordStorage(binary.Left) is { } high)
        {
            builder.LoadA(high);
            return;
        }

        if (operands.ComputesAtWord(binary, binary.Left, inWord: false))
        {
            EmitWordArithmeticToStorage(binary, NesRuntimeMemoryLayout.Runtime.IndexScratch);
            builder.LoadAZeroPage(NesRuntimeMemoryLayout.Runtime.IndexScratch);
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

    // The address of the high byte of a word variable, field or element in fixed storage, through casts between word
    // types; null for anything else.
    private ushort? WordStorage(ExpressionSyntax expression)
    {
        while (expression is CastSyntax { Type: "u16" or "i16" } cast)
        {
            expression = cast.Expression;
        }

        return expression is IdentifierSyntax or MemberAccessSyntax or IndexExpressionSyntax
               && !(expression is IdentifierSyntax identifier && transientCaptures.Contains(identifier.Identifier))
               && TryDirectStorageExpression(expression, out var address, out var type)
               && IsWordBackedType(type)
            ? HighAddress(address)
            : null;
    }

    private void EmitByteMultiplyToA(BinaryExpressionSyntax binary)
    {
        if (operands.TryConstant(binary.Right, out var rightConstant))
        {
            EmitExpressionToA(binary.Left);
            EmitMultiplyAByConstant(rightConstant);
            return;
        }

        if (operands.TryConstant(binary.Left, out var leftConstant))
        {
            EmitExpressionToA(binary.Right);
            EmitMultiplyAByConstant(leftConstant);
            return;
        }

        EmitByteOperandsToArea(binary.Left, binary.Right);
        arithmeticRecorder.Record(binary.Operator.Symbol, word: false);
        var loop = builder.CreateLabel("multiply_loop");
        var skip = builder.CreateLabel("multiply_skip");
        builder.LoadAImmediate(8);
        builder.StoreA(ArithmeticCounter);
        builder.LoadAImmediate(0);
        builder.Label(loop);
        builder.ShiftLeftA();
        builder.ShiftLeft(ArithmeticRight);
        builder.BranchRelative(0x90, skip); // BCC
        builder.ClearCarry();
        builder.Add(ArithmeticLeft);
        builder.Label(skip);
        builder.Decrement(ArithmeticCounter);
        builder.BranchRelative(0xD0, loop); // BNE
    }

    private void EmitMultiplyAByConstant(int multiplier)
    {
        var value = multiplier & 0xFF;
        if (value == 0)
        {
            builder.LoadAImmediate(0);
            return;
        }

        EmitMultiplyA(value);
    }

    // The frontend rejects a constant zero divisor. A zero a target substitutes into a helper argument
    // is a runtime value, so the byte and word divisions send it to the runtime loop and its result.
    private void EmitByteDivideToA(BinaryExpressionSyntax binary, bool remainder)
    {
        var signed = operands.IsSignedArithmetic(binary.Left) || operands.IsSignedArithmetic(binary.Right);
        if (operands.TryConstant(binary.Right, out var divisor))
        {
            if (divisor == 1)
            {
                EmitExpressionToA(binary.Left);
                if (remainder)
                {
                    builder.LoadAImmediate(0);
                }

                return;
            }

            if (signed && int.IsPow2(divisor))
            {
                EmitExpressionToA(binary.Left);
                EmitSignedByteDivideByPowerOfTwo(int.Log2(divisor), remainder);
                return;
            }

            if (!signed && int.IsPow2(divisor))
            {
                EmitExpressionToA(binary.Left);
                if (remainder)
                {
                    builder.AndImmediate(divisor - 1);
                }
                else
                {
                    EmitShiftAByConstant(int.Log2(divisor), left: false, arithmetic: false);
                }

                return;
            }
        }

        EmitByteOperandsToArea(binary.Left, binary.Right);
        arithmeticRecorder.Record(binary.Operator.Symbol, word: false, signed);
        if (signed)
        {
            EmitSignedByteDivide(remainder);
            return;
        }

        EmitUnsignedByteDivide();
        if (!remainder)
        {
            builder.LoadA(ArithmeticLeft);
        }
    }

    // Truncates toward zero: a negative dividend is biased before the arithmetic shift, and a
    // nonzero masked remainder of a negative dividend takes the high bits back.
    private void EmitSignedByteDivideByPowerOfTwo(int shift, bool remainder)
    {
        var mask = (1 << shift) - 1;
        var done = builder.CreateLabel("signed_power_done");
        if (remainder)
        {
            builder.StoreAZeroPage(NesRuntimeMemoryLayout.Runtime.ExpressionScratch);
            builder.AndImmediate(mask);
            builder.BranchRelative(0xF0, done); // BEQ
            builder.BitZeroPage(NesRuntimeMemoryLayout.Runtime.ExpressionScratch);
            builder.BranchRelative(0x10, done); // BPL
            builder.OrImmediate(~mask & 0xFF);
            builder.Label(done);
            return;
        }

        builder.CompareImmediate(0x80); // carry = sign
        builder.BranchRelative(0x90, done); // BCC
        builder.AddImmediate(mask - 1); // the set carry adds the last 1
        builder.Label(done);
        EmitShiftAByConstant(shift, left: false, arithmetic: true);
    }

    // Left / right: the quotient replaces the left operand and A holds the remainder. Dividing by
    // zero gives the quotient $FF and leaves the dividend as the remainder.
    private void EmitUnsignedByteDivide()
    {
        var loop = builder.CreateLabel("divide_loop");
        var subtract = builder.CreateLabel("divide_subtract");
        var skip = builder.CreateLabel("divide_skip");
        builder.LoadAImmediate(8);
        builder.StoreA(ArithmeticCounter);
        builder.LoadAImmediate(0);
        builder.Label(loop);
        builder.ShiftLeft(ArithmeticLeft);
        builder.RotateLeftA();
        builder.BranchRelative(0xB0, subtract); // BCS: the partial remainder passed 255
        builder.Compare(ArithmeticRight);
        builder.BranchRelative(0x90, skip); // BCC
        builder.Label(subtract);
        builder.Subtract(ArithmeticRight); // carry is set on both paths here
        builder.Increment(ArithmeticLeft);
        builder.Label(skip);
        builder.Decrement(ArithmeticCounter);
        builder.BranchRelative(0xD0, loop); // BNE
    }

    // Truncates toward zero; the remainder takes the dividend's sign.
    private void EmitSignedByteDivide(bool remainder)
    {
        builder.LoadA(ArithmeticLeft);
        builder.PushA(); // the dividend sign
        builder.Xor(ArithmeticRight);
        builder.PushA(); // the quotient sign
        builder.LoadA(ArithmeticRight);
        EmitNegateAIfNegative();
        builder.StoreA(ArithmeticRight);
        builder.LoadA(ArithmeticLeft);
        EmitNegateAIfNegative();
        builder.StoreA(ArithmeticLeft);
        EmitUnsignedByteDivide();
        builder.StoreA(ArithmeticAccumulator);
        builder.PullA();
        if (!remainder)
        {
            var positive = builder.CreateLabel("quotient_positive");
            builder.BranchRelative(0x10, positive); // BPL
            EmitNegateByte(ArithmeticLeft);
            builder.Label(positive);
            builder.PullA();
            builder.LoadA(ArithmeticLeft);
            return;
        }

        builder.PullA();
        var negative = builder.CreateLabel("remainder_negative");
        var done = builder.CreateLabel("remainder_done");
        builder.BranchRelative(0x30, negative); // BMI
        builder.LoadA(ArithmeticAccumulator);
        builder.JumpAbsolute(done);
        builder.Label(negative);
        builder.LoadAImmediate(0);
        builder.SetCarry();
        builder.Subtract(ArithmeticAccumulator);
        builder.Label(done);
    }

    // Expects N from loading A.
    private void EmitNegateAIfNegative()
    {
        var positive = builder.CreateLabel("positive");
        builder.BranchRelative(0x10, positive); // BPL
        builder.XorImmediate(0xFF);
        builder.ClearCarry();
        builder.AddImmediate(1);
        builder.Label(positive);
    }

    private void EmitNegateByte(ushort address)
    {
        builder.LoadAImmediate(0);
        builder.SetCarry();
        builder.Subtract(address);
        builder.StoreA(address);
    }

    // The frontend rejects a negative constant count. One a target substitutes into a helper argument is
    // a runtime value, so the byte and word shifts read it unsigned in the runtime loop, like any count.
    private void EmitByteShiftToA(BinaryExpressionSyntax binary)
    {
        var left = binary.Operator.Symbol == "<<";
        var arithmetic = operands.IsArithmeticShift(binary);
        if (operands.TryConstant(binary.Right, out var count) && count >= 0)
        {
            EmitExpressionToA(binary.Left);
            EmitShiftAByConstant(count, left, arithmetic);
            return;
        }

        // A count of 8 or more shifts 8 times, which leaves no bits, or only sign bits.
        EmitByteOperandsToArea(binary.Left, binary.Right);
        arithmeticRecorder.Record(binary.Operator.Symbol, word: false);
        var counted = builder.CreateLabel("shift_counted");
        var loop = builder.CreateLabel("shift_loop");
        var done = builder.CreateLabel("shift_done");
        builder.LoadA(ArithmeticRight);
        builder.CompareImmediate(8);
        builder.BranchRelative(0x90, counted); // BCC
        builder.LoadAImmediate(8);
        builder.StoreA(ArithmeticRight);
        builder.Label(counted);
        builder.LoadA(ArithmeticRight);
        builder.BranchRelative(0xF0, done); // BEQ
        builder.Label(loop);
        if (left)
        {
            builder.ShiftLeft(ArithmeticLeft);
        }
        else if (arithmetic)
        {
            builder.LoadA(ArithmeticLeft);
            builder.ShiftLeftA();
            builder.RotateRight(ArithmeticLeft);
        }
        else
        {
            builder.ShiftRight(ArithmeticLeft);
        }

        builder.Decrement(ArithmeticRight);
        builder.BranchRelative(0xD0, loop); // BNE
        builder.Label(done);
        builder.LoadA(ArithmeticLeft);
    }

    // A count of 8 or more leaves no bits, or only sign bits for an arithmetic right shift.
    private void EmitShiftAByConstant(int count, bool left, bool arithmetic)
    {
        if (count >= 8 && !arithmetic)
        {
            builder.LoadAImmediate(0);
            return;
        }

        for (var step = 0; step < Math.Min(count, 7); step++)
        {
            if (left)
            {
                builder.ShiftLeftA();
            }
            else if (arithmetic)
            {
                builder.CompareImmediate(0x80);
                builder.RotateRightA();
            }
            else
            {
                builder.ShiftRightA();
            }
        }
    }

    private void EmitByteOperandsToArea(ExpressionSyntax left, ExpressionSyntax right)
    {
        if (operands.TryConstant(right, out var constant))
        {
            EmitExpressionToA(left);
            builder.StoreA(ArithmeticLeft);
            builder.LoadAImmediate(constant & 0xFF);
            builder.StoreA(ArithmeticRight);
            return;
        }

        EmitExpressionToA(left);
        PushTemporaryA();
        EmitExpressionToA(right);
        builder.StoreA(ArithmeticRight);
        PopTemporaryA();
        builder.StoreA(ArithmeticLeft);
    }

    /// <summary>Evaluates a word arithmetic or bitwise expression into the word at <paramref name="address"/>.</summary>
    private void EmitWordArithmeticToStorage(BinaryExpressionSyntax binary, ushort address)
    {
        switch (binary.Operator.Symbol)
        {
            case "<<":
            case ">>":
                EmitWordShiftToStorage(binary, address);
                return;
            case "&":
            case "|":
            case "^":
                EmitWordBitwiseToStorage(binary, address);
                return;
            case "*":
                EmitWordMultiplyToStorage(binary, address);
                return;
            default:
                EmitWordDivideToStorage(binary, address, remainder: binary.Operator.Symbol == "%");
                return;
        }
    }

    private void EmitWordShiftToStorage(BinaryExpressionSyntax binary, ushort address)
    {
        var left = binary.Operator.Symbol == "<<";
        var arithmetic = operands.IsArithmeticShift(binary);
        if (operands.TryConstant(binary.Right, out var count) && count >= 0)
        {
            EmitWordExpressionToStorage(binary.Left, address, operands.WordTypeOf(binary.Left));
            EmitShiftWordByConstant(address, count, left, arithmetic);
            return;
        }

        // A count of 16 or more (any high byte) shifts 16 times.
        EmitWordOperandsToArea(binary.Left, binary.Right);
        arithmeticRecorder.Record(binary.Operator.Symbol, word: true);
        var clamp = builder.CreateLabel("shift_clamp");
        var counted = builder.CreateLabel("shift_counted");
        var loop = builder.CreateLabel("shift_loop");
        var done = builder.CreateLabel("shift_done");
        builder.LoadA(HighAddress(ArithmeticRight));
        builder.BranchRelative(0xD0, clamp); // BNE
        builder.LoadA(ArithmeticRight);
        builder.CompareImmediate(16);
        builder.BranchRelative(0x90, counted); // BCC
        builder.Label(clamp);
        builder.LoadAImmediate(16);
        builder.StoreA(ArithmeticRight);
        builder.Label(counted);
        builder.LoadA(ArithmeticRight);
        builder.BranchRelative(0xF0, done); // BEQ
        builder.Label(loop);
        EmitShiftWordOnce(ArithmeticLeft, left, arithmetic);
        builder.Decrement(ArithmeticRight);
        builder.BranchRelative(0xD0, loop); // BNE
        builder.Label(done);
        EmitCopyToWordStorage(ArithmeticLeft, "u16", address);
    }

    // A count of 16 or more leaves no bits, or only sign bits for an arithmetic right shift.
    private void EmitShiftWordByConstant(ushort address, int count, bool left, bool arithmetic)
    {
        var high = HighAddress(address);
        if (count >= 16 && !arithmetic)
        {
            EmitStoreWordImmediate(address, 0);
            return;
        }

        count = Math.Min(count, 15);
        if (count >= 8)
        {
            if (left)
            {
                builder.LoadA(address);
                builder.StoreA(high);
                builder.LoadAImmediate(0);
                builder.StoreA(address);
            }
            else if (arithmetic)
            {
                builder.LoadA(high);
                builder.StoreA(address);
                builder.ShiftLeftA(); // carry = sign
                builder.LoadAImmediate(0);
                builder.AddImmediate(0xFF);
                builder.XorImmediate(0xFF);
                builder.StoreA(high);
            }
            else
            {
                builder.LoadA(high);
                builder.StoreA(address);
                builder.LoadAImmediate(0);
                builder.StoreA(high);
            }

            for (var step = 8; step < count; step++)
            {
                if (left)
                {
                    builder.ShiftLeft(high);
                }
                else if (arithmetic)
                {
                    builder.LoadA(high);
                    builder.ShiftLeftA();
                    builder.RotateRight(address);
                }
                else
                {
                    builder.ShiftRight(address);
                }
            }

            return;
        }

        for (var step = 0; step < count; step++)
        {
            EmitShiftWordOnce(address, left, arithmetic);
        }
    }

    private void EmitShiftWordOnce(ushort address, bool left, bool arithmetic)
    {
        var high = HighAddress(address);
        if (left)
        {
            builder.ShiftLeft(address);
            builder.RotateLeft(high);
            return;
        }

        if (arithmetic)
        {
            builder.LoadA(high);
            builder.ShiftLeftA();
            builder.RotateRight(high);
        }
        else
        {
            builder.ShiftRight(high);
        }

        builder.RotateRight(address);
    }

    private void EmitWordBitwiseToStorage(BinaryExpressionSyntax binary, ushort address)
    {
        var op = binary.Operator.Symbol;
        var constantOperand = operands.TryConstant(binary.Right, out var mask)
            ? binary.Left
            : operands.TryConstant(binary.Left, out mask) ? binary.Right : null;
        if (constantOperand is not null)
        {
            EmitWordExpressionToStorage(constantOperand, address, operands.WordTypeOf(constantOperand));
            builder.LoadA(address);
            EmitBitwiseImmediate(op, mask);
            builder.StoreA(address);
            builder.LoadA(HighAddress(address));
            EmitBitwiseImmediate(op, mask >> 8);
            builder.StoreA(HighAddress(address));
            return;
        }

        EmitWordOperandsToArea(binary.Left, binary.Right);
        builder.LoadA(ArithmeticLeft);
        EmitBitwise(op, ArithmeticRight);
        builder.StoreA(address);
        builder.LoadA(HighAddress(ArithmeticLeft));
        EmitBitwise(op, HighAddress(ArithmeticRight));
        builder.StoreA(HighAddress(address));
    }

    private void EmitWordMultiplyToStorage(BinaryExpressionSyntax binary, ushort address)
    {
        var constantOperand = operands.TryConstant(binary.Right, out var multiplier)
            ? binary.Left
            : operands.TryConstant(binary.Left, out multiplier) ? binary.Right : null;
        if (constantOperand is not null)
        {
            var value = multiplier & 0xFFFF;
            if (value == 0 || int.IsPow2(value))
            {
                EmitWordExpressionToStorage(constantOperand, address, operands.WordTypeOf(constantOperand));
                if (value == 0)
                {
                    EmitStoreWordImmediate(address, 0);
                }
                else
                {
                    EmitShiftWordByConstant(address, int.Log2(value), left: true, arithmetic: false);
                }

                return;
            }

            // Shift and add over the constant's bits, from the highest.
            EmitWordOperandToArea(constantOperand, ArithmeticLeft);
            EmitCopyToWordStorage(ArithmeticLeft, "u16", ArithmeticAccumulator);
            for (var bit = int.Log2(value) - 1; bit >= 0; bit--)
            {
                EmitShiftWordOnce(ArithmeticAccumulator, left: true, arithmetic: false);
                if ((value & (1 << bit)) != 0)
                {
                    EmitAddAreaLeftToAccumulator();
                }
            }

            EmitCopyToWordStorage(ArithmeticAccumulator, "u16", address);
            return;
        }

        EmitWordOperandsToArea(binary.Left, binary.Right);
        arithmeticRecorder.Record(binary.Operator.Symbol, word: true);
        var loop = builder.CreateLabel("multiply_loop");
        var skip = builder.CreateLabel("multiply_skip");
        EmitStoreWordImmediate(ArithmeticAccumulator, 0);
        builder.LoadAImmediate(16);
        builder.StoreA(ArithmeticCounter);
        builder.Label(loop);
        EmitShiftWordOnce(ArithmeticAccumulator, left: true, arithmetic: false);
        EmitShiftWordOnce(ArithmeticRight, left: true, arithmetic: false);
        builder.BranchRelative(0x90, skip); // BCC
        EmitAddAreaLeftToAccumulator();
        builder.Label(skip);
        builder.Decrement(ArithmeticCounter);
        builder.BranchRelative(0xD0, loop); // BNE
        EmitCopyToWordStorage(ArithmeticAccumulator, "u16", address);
    }

    private void EmitAddAreaLeftToAccumulator()
    {
        builder.ClearCarry();
        builder.LoadA(ArithmeticAccumulator);
        builder.Add(ArithmeticLeft);
        builder.StoreA(ArithmeticAccumulator);
        builder.LoadA(HighAddress(ArithmeticAccumulator));
        builder.Add(HighAddress(ArithmeticLeft));
        builder.StoreA(HighAddress(ArithmeticAccumulator));
    }

    private void EmitWordDivideToStorage(BinaryExpressionSyntax binary, ushort address, bool remainder)
    {
        var signed = operands.IsSignedArithmetic(binary.Left) || operands.IsSignedArithmetic(binary.Right);
        if (operands.TryConstant(binary.Right, out var divisor))
        {
            var value = divisor & 0xFFFF;
            // A signed divisor of 32768 does not exist at 16 bits; it takes the general path.
            if (signed && int.IsPow2(value) && value <= 0x4000)
            {
                EmitWordExpressionToStorage(binary.Left, address, operands.WordTypeOf(binary.Left));
                EmitSignedWordDivideByPowerOfTwo(address, int.Log2(value), remainder);
                return;
            }

            if (!signed && int.IsPow2(value))
            {
                EmitWordExpressionToStorage(binary.Left, address, operands.WordTypeOf(binary.Left));
                if (remainder)
                {
                    builder.LoadA(address);
                    builder.AndImmediate((value - 1) & 0xFF);
                    builder.StoreA(address);
                    builder.LoadA(HighAddress(address));
                    builder.AndImmediate((value - 1) >> 8);
                    builder.StoreA(HighAddress(address));
                }
                else
                {
                    EmitShiftWordByConstant(address, int.Log2(value), left: false, arithmetic: false);
                }

                return;
            }
        }

        EmitWordOperandsToArea(binary.Left, binary.Right);
        arithmeticRecorder.Record(binary.Operator.Symbol, word: true, signed);
        if (signed)
        {
            EmitSignedWordDivide(remainder);
        }
        else
        {
            EmitUnsignedWordDivide();
        }

        EmitCopyToWordStorage(remainder ? ArithmeticAccumulator : ArithmeticLeft, "u16", address);
    }

    // In place: truncates toward zero, and the remainder takes the dividend's sign.
    private void EmitSignedWordDivideByPowerOfTwo(ushort address, int shift, bool remainder)
    {
        var mask = (1 << shift) - 1;
        var high = HighAddress(address);
        var done = builder.CreateLabel("signed_power_done");
        builder.LoadA(high);
        if (!remainder)
        {
            var positive = builder.CreateLabel("signed_power_positive");
            builder.BranchRelative(0x10, positive); // BPL
            builder.ClearCarry();
            builder.LoadA(address);
            builder.AddImmediate(mask & 0xFF);
            builder.StoreA(address);
            builder.LoadA(high);
            builder.AddImmediate(mask >> 8);
            builder.StoreA(high);
            builder.Label(positive);
            EmitShiftWordByConstant(address, shift, left: false, arithmetic: true);
            return;
        }

        var negative = builder.CreateLabel("signed_power_negative");
        builder.BranchRelative(0x30, negative); // BMI
        EmitMaskWord(address, mask);
        builder.JumpAbsolute(done);
        builder.Label(negative);
        EmitMaskWord(address, mask);
        builder.LoadA(address);
        builder.Or(high);
        builder.BranchRelative(0xF0, done); // BEQ
        builder.LoadA(address);
        builder.OrImmediate(~mask & 0xFF);
        builder.StoreA(address);
        builder.LoadA(high);
        builder.OrImmediate((~mask >> 8) & 0xFF);
        builder.StoreA(high);
        builder.Label(done);
    }

    private void EmitMaskWord(ushort address, int mask)
    {
        builder.LoadA(address);
        builder.AndImmediate(mask & 0xFF);
        builder.StoreA(address);
        builder.LoadA(HighAddress(address));
        builder.AndImmediate(mask >> 8);
        builder.StoreA(HighAddress(address));
    }

    // Left / right: the quotient replaces the left operand and the accumulator holds the remainder.
    // Dividing by zero gives the quotient $FFFF and leaves the dividend as the remainder.
    private void EmitUnsignedWordDivide()
    {
        var loop = builder.CreateLabel("divide_loop");
        var subtract = builder.CreateLabel("divide_subtract");
        var skip = builder.CreateLabel("divide_skip");
        EmitStoreWordImmediate(ArithmeticAccumulator, 0);
        builder.LoadAImmediate(16);
        builder.StoreA(ArithmeticCounter);
        builder.Label(loop);
        EmitShiftWordOnce(ArithmeticLeft, left: true, arithmetic: false);
        builder.RotateLeft(ArithmeticAccumulator);
        builder.RotateLeft(HighAddress(ArithmeticAccumulator));
        builder.BranchRelative(0xB0, subtract); // BCS: the partial remainder passed 65535
        builder.LoadA(ArithmeticAccumulator);
        builder.Compare(ArithmeticRight);
        builder.LoadA(HighAddress(ArithmeticAccumulator));
        builder.Subtract(HighAddress(ArithmeticRight));
        builder.BranchRelative(0x90, skip); // BCC
        builder.Label(subtract);
        builder.LoadA(ArithmeticAccumulator);
        builder.SetCarry();
        builder.Subtract(ArithmeticRight);
        builder.StoreA(ArithmeticAccumulator);
        builder.LoadA(HighAddress(ArithmeticAccumulator));
        builder.Subtract(HighAddress(ArithmeticRight));
        builder.StoreA(HighAddress(ArithmeticAccumulator));
        builder.Increment(ArithmeticLeft);
        builder.Label(skip);
        builder.Decrement(ArithmeticCounter);
        builder.BranchRelative(0xD0, loop); // BNE
    }

    // Truncates toward zero; the remainder takes the dividend's sign.
    private void EmitSignedWordDivide(bool remainder)
    {
        builder.LoadA(HighAddress(ArithmeticLeft));
        builder.PushA(); // the dividend sign
        builder.Xor(HighAddress(ArithmeticRight));
        builder.PushA(); // the quotient sign
        builder.LoadA(HighAddress(ArithmeticRight));
        EmitNegateWordIfNegative(ArithmeticRight);
        builder.LoadA(HighAddress(ArithmeticLeft));
        EmitNegateWordIfNegative(ArithmeticLeft);
        EmitUnsignedWordDivide();
        builder.PullA();
        if (!remainder)
        {
            EmitNegateWordIfNegative(ArithmeticLeft);
        }

        builder.PullA();
        if (remainder)
        {
            EmitNegateWordIfNegative(ArithmeticAccumulator);
        }
    }

    // Expects N from loading or pulling the sign into A.
    private void EmitNegateWordIfNegative(ushort address)
    {
        var positive = builder.CreateLabel("positive");
        builder.BranchRelative(0x10, positive); // BPL
        builder.SetCarry();
        builder.LoadAImmediate(0);
        builder.Subtract(address);
        builder.StoreA(address);
        builder.LoadAImmediate(0);
        builder.Subtract(HighAddress(address));
        builder.StoreA(HighAddress(address));
        builder.Label(positive);
    }

    private void EmitWordOperandsToArea(ExpressionSyntax left, ExpressionSyntax right)
    {
        EmitWordOperandToArea(left, ArithmeticLeft);
        if (operands.TryConstant(right, out _) || TryDirectStorageExpression(right, out _, out _))
        {
            EmitWordOperandToArea(right, ArithmeticRight);
            return;
        }

        builder.LoadA(ArithmeticLeft);
        PushTemporaryA();
        builder.LoadA(HighAddress(ArithmeticLeft));
        PushTemporaryA();
        EmitWordOperandToArea(right, ArithmeticRight);
        PopTemporaryA();
        builder.StoreA(HighAddress(ArithmeticLeft));
        PopTemporaryA();
        builder.StoreA(ArithmeticLeft);
    }

    // A computed operand goes through the word scratch, whose users preserve it across nested
    // evaluation; computing it in place would let a nested operation overwrite a partial result.
    private void EmitWordOperandToArea(ExpressionSyntax expression, ushort target)
    {
        if (operands.TryConstant(expression, out var constant))
        {
            EmitStoreWordImmediate(target, constant);
            return;
        }

        if (TryDirectStorageExpression(expression, out var address, out var type))
        {
            EmitCopyToWordStorage(address, type, target);
            return;
        }

        EmitWordExpressionToStorage(expression, NesRuntimeMemoryLayout.Runtime.IndexScratch, operands.WordTypeOf(expression));
        EmitCopyToWordStorage(NesRuntimeMemoryLayout.Runtime.IndexScratch, "u16", target);
    }
}
