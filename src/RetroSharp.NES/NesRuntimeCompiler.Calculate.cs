namespace RetroSharp.NES;

internal sealed partial class NesRuntimeCompiler
{
    private void Calculate(Instruction.Arithmetic binary, Action<ScalarValue, bool> load,
        Action<ScalarValue, bool> save, Func<ScalarValue, bool, ushort> slot)
    {
        void CopyWord(ScalarValue source, ushort target)
        {
            if (source.Constant is null && slot(source, false) == target) return;
            load(source, false);
            builder.StoreA(target);
            load(source, true);
            builder.StoreA(HighAddress(target));
        }

        void Prepare()
        {
            load(binary.Left, false);
            builder.StoreA(ArithmeticLeft);
            load(binary.Right, false);
            builder.StoreA(ArithmeticRight);
            if (binary.To.Word)
            {
                load(binary.Left, true);
                builder.StoreA(HighAddress(ArithmeticLeft));
                load(binary.Right, true);
                builder.StoreA(HighAddress(ArithmeticRight));
            }
        }

        var address = binary.To.Word ? slot(binary.To, false) : (ushort)0;
        var remainder = binary.Operator == "%";
        switch (binary.To.Word, binary.Operator)
        {
            case (true, "*"): MultiplyWord(); break;
            case (true, "/" or "%"): DivideWord(); break;
            case (true, _): ShiftWord(); break;
            case (false, "*"): MultiplyByte(); break;
            case (false, "/" or "%"): DivideByte(); break;
            default: ShiftByte(); break;
        }
        if (!binary.To.Word)
        {
            save(binary.To, false);
        }

        void MultiplyByte()
        {
            if (binary.Right.Constant is { } rightConstant)
            {
                load(binary.Left, false);
                EmitMultiplyAByConstant(rightConstant);
                return;
            }

            if (binary.Left.Constant is { } leftConstant)
            {
                load(binary.Right, false);
                EmitMultiplyAByConstant(leftConstant);
                return;
            }

            Prepare();
            arithmeticRecorder.Record(binary.Operator, word: false);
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

        void DivideByte()
        {
            var signed = binary.To.Signed;
            if (binary.Right.Constant is { } divisor)
            {
                if (divisor == 1)
                {
                    load(binary.Left, false);
                    if (remainder)
                    {
                        builder.LoadAImmediate(0);
                    }

                    return;
                }

                if (signed && divisor <= 64 && int.IsPow2(divisor))
                {
                    load(binary.Left, false);
                    EmitSignedByteDivideByPowerOfTwo(int.Log2(divisor), remainder);
                    return;
                }

                if (!signed && int.IsPow2(divisor))
                {
                    load(binary.Left, false);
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

            Prepare();
            arithmeticRecorder.Record(binary.Operator, word: false, signed);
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

        void ShiftByte()
        {
            var left = binary.Operator == "<<";
            var arithmetic = binary.To.Signed;
            if (binary.Right.Constant is { } count && count >= 0)
            {
                load(binary.Left, false);
                EmitShiftAByConstant(count, left, arithmetic);
                return;
            }

            // A count of 8 or more shifts 8 times, which leaves no bits, or only sign bits.
            Prepare();
            arithmeticRecorder.Record(binary.Operator, word: false);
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

        void MultiplyWord()
        {
            var multiplier = binary.Right.Constant ?? binary.Left.Constant;
            var constantOperand = binary.Right.Constant.HasValue ? binary.Left : binary.Right;
            if (multiplier is { } value)
            {
                if (value == 0 || int.IsPow2(value))
                {
                    CopyWord(constantOperand, address);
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
                CopyWord(constantOperand, ArithmeticLeft);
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

            Prepare();
            arithmeticRecorder.Record(binary.Operator, word: true);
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

        void DivideWord()
        {
            var signed = binary.To.Signed;
            if (binary.Right.Constant is { } divisor)
            {
                var value = divisor & 0xFFFF;
                // A signed divisor of 32768 does not exist at 16 bits; it takes the general path.
                if (signed && int.IsPow2(value) && value <= 0x4000)
                {
                    CopyWord(binary.Left, address);
                    EmitSignedWordDivideByPowerOfTwo(address, int.Log2(value), remainder);
                    return;
                }

                if (!signed && int.IsPow2(value))
                {
                    CopyWord(binary.Left, address);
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

            Prepare();
            arithmeticRecorder.Record(binary.Operator, word: true, signed);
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

        void ShiftWord()
        {
            var left = binary.Operator == "<<";
            var arithmetic = binary.To.Signed;
            if (binary.Right.Constant is { } count && count >= 0)
            {
                CopyWord(binary.Left, address);
                EmitShiftWordByConstant(address, count, left, arithmetic);
                return;
            }

            // A count of 16 or more (any high byte) shifts 16 times.
            Prepare();
            arithmeticRecorder.Record(binary.Operator, word: true);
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
    }
}
