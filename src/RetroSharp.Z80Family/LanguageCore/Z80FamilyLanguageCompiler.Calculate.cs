namespace RetroSharp.Z80Family;

using RetroSharp.Sdk;

// Inputs are already evaluated. Arithmetic sequences use A and B for bytes,
// DE and BC for words and may clobber all other registers. Load the right
// operand first since DE can still hold it. No scalar is allocated in B or BC.
internal sealed partial class Z80FamilyLanguageCompiler
{
    private void Calculate(Instruction.Arithmetic arithmetic, Action<ScalarValue, bool> load, Action<ScalarValue, bool> moveWord)
    {
        var (op, left, right, result) = arithmetic;
        var word = result.Word;
        var signed = result.Signed;
        var remainder = op == "%";
        var shift = op is "<<" or ">>";
        var constant = right.Constant;
        var power = constant is { } divisor && int.IsPow2(divisor) &&
            (!signed || divisor < (word ? 32768 : 128));

        if (constant is null || (!shift && op != "*" && !power))
        {
            if (word)
            {
                moveWord(right, true);
            }
            else
            {
                load(right, false);
                builder.LoadBFromA();
            }
            arithmeticRecorder.Record(op, word, !shift && signed);
        }

        if (word)
        {
            moveWord(left, false);
        }
        else
        {
            load(left, false);
        }

        if (shift)
        {
            builder.Emit((word, constant) switch
            {
                (true, int count) => Z80FamilyArithmetic.ShiftWordByConstant(count, op == "<<", signed),
                (false, int count) => Z80FamilyArithmetic.ShiftByteByConstant(count, op == "<<", signed),
                (true, null) => Z80FamilyArithmetic.ShiftWordByVariable(op == "<<", signed),
                (false, null) => Z80FamilyArithmetic.ShiftByteByVariable(op == "<<", signed),
            });
        }
        else if (op == "*")
        {
            if (word && power)
            {
                builder.Emit(Z80FamilyArithmetic.ShiftWordByConstant(int.Log2(constant!.Value), true, false));
            }
            else if (word)
            {
                builder.Emit(constant is { } factor
                    ? Z80FamilyArithmetic.MultiplyWordByConstant(factor) : Z80FamilyArithmetic.MultiplyWords());
                builder.LoadDeFromHl();
            }
            else if (constant is { } multiplier)
            {
                EmitMultiplyAByConstant(multiplier);
            }
            else
            {
                builder.Emit(Z80FamilyArithmetic.MultiplyBytes());
            }
        }
        else if (power)
        {
            DivideByPowerOfTwo(constant!.Value, word, signed, remainder);
        }
        else if (word)
        {
            builder.Emit(signed ? Z80FamilyArithmetic.DivideSignedWords(remainder) : Z80FamilyArithmetic.DivideWords());
            if (remainder)
            {
                builder.LoadDeFromHl();
            }
        }
        else if (signed)
        {
            builder.Emit(Z80FamilyArithmetic.DivideSignedBytes(remainder));
        }
        else
        {
            builder.Emit(Z80FamilyArithmetic.DivideBytes());
            if (!remainder)
            {
                builder.LoadAFromE();
            }
        }
    }

    private void DivideByPowerOfTwo(int divisor, bool word, bool signed, bool remainder)
    {
        var count = int.Log2(divisor);
        if (signed)
        {
            builder.Emit(word ? Z80FamilyArithmetic.DivideSignedWordByPowerOfTwo(count, remainder)
                : Z80FamilyArithmetic.DivideSignedByteByPowerOfTwo(count, remainder));
        }
        else if (!remainder)
        {
            builder.Emit(word ? Z80FamilyArithmetic.ShiftWordByConstant(count, false, false)
                : Z80FamilyArithmetic.ShiftByteByConstant(count, false, false));
        }
        else if (word)
        {
            EmitWordBitwiseConstantByte("&", (divisor - 1) & 255, false);
            EmitWordBitwiseConstantByte("&", (divisor - 1) >> 8, true);
        }
        else
        {
            builder.AndImmediate(divisor - 1);
        }
    }
}
