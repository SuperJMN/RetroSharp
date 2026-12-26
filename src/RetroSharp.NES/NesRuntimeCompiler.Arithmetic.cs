using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.NES;

// FunctionLowering chooses each operand's width and signedness. The 6502
// sequences below implement those operations on A or little-endian pairs.
internal sealed partial class NesRuntimeCompiler
{
    // Six bytes reserved before emitting the first function that needs them:
    // the left operand (and quotient), the right operand (and shift count), the accumulator
    // (product and remainder). X counts the loop iterations. Operands are evaluated before a sequence
    // fills these bytes, so nested operations share them.
    private ushort? arithmeticArea;

    // A forwarded read can outlive its binding. Reserve scratch before
    // emission can release that binding and reuse its address.
    private void ReserveArithmeticArea(IReadOnlyList<Instruction> code)
    {
        if (arithmeticArea is null && code.Any(op => op is Instruction.Arithmetic a && DirectConstant(a) is null))
        {
            arithmeticArea = ReservePinnedStorage(6, UserStorageRequest.Scratch(6));
        }
    }

    private ushort ArithmeticLeft => arithmeticArea!.Value;

    private ushort ArithmeticRight => checked((ushort)(ArithmeticLeft + 2));

    private ushort ArithmeticAccumulator => checked((ushort)(ArithmeticLeft + 4));

    /// <summary>The runtime multiply, divide and shift loops emitted so far, by the function that holds each.</summary>
    internal IReadOnlyList<RuntimeArithmeticSequence> ArithmeticSequences => arithmeticRecorder.Sequences;

    /// <summary>The locals this compiler allocated for constructs it declared storage for, by the function that holds each.</summary>
    internal IReadOnlyList<CompilerStorageSlot> CompilerStorage => storageRecorder.Slots;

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
        builder.LoadXImmediate(8);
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
        builder.DecrementX();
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
        builder.LoadXImmediate(16);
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
        builder.DecrementX();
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
}
