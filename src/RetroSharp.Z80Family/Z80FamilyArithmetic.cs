using RetroSharp.Core;

namespace RetroSharp.Z80Family;

/// <summary>
/// The runtime multiply, divide and shift sequences of the Z80-family language core. Every
/// instruction here encodes identically on the SM83 and the Z80, so both CPUs share the bytes.
/// Each sequence is one emission: its loop branches backward over itself, so the banking model
/// keeps it in one program bank. Loops run a fixed number of iterations (8 for bytes, 16 for
/// words), which bounds their cost whatever the operands are.
/// </summary>
internal static class Z80FamilyArithmetic
{
    private const int RegisterB = 0;
    private const int RegisterC = 1;
    private const int RegisterD = 2;
    private const int RegisterE = 3;
    private const int RegisterH = 4;
    private const int RegisterL = 5;
    private const int RegisterA = 7;

    /// <summary>A = A * B (low byte of the product). Clobbers B, D and E.</summary>
    public static byte[] MultiplyBytes()
    {
        var code = new Sequence();
        code.Emit(0x5F);       // LD E,A
        code.Emit(0xAF);       // XOR A
        code.Emit(0x16, 8);    // LD D,8
        code.Label("loop");
        code.Emit(0x87);       // ADD A,A
        code.Emit(0xCB, 0x20); // SLA B
        code.JumpRelative(0x30, "skip"); // JR NC
        code.Emit(0x83);       // ADD A,E
        code.Label("skip");
        code.Emit(0x15);       // DEC D
        code.JumpRelative(0x20, "loop"); // JR NZ
        return code.ToArray();
    }

    /// <summary>
    /// Unsigned A / B: E = quotient, A = remainder. Clobbers D. Dividing by zero gives the
    /// quotient $FF and leaves the dividend as the remainder.
    /// </summary>
    public static byte[] DivideBytes()
    {
        var code = new Sequence();
        code.Emit(0x5F);       // LD E,A
        code.Emit(0xAF);       // XOR A
        code.Emit(0x16, 8);    // LD D,8
        code.Label("loop");
        code.Emit(0xCB, 0x23); // SLA E
        code.Emit(0x17);       // RLA
        code.JumpRelative(0x38, "subtract"); // JR C: the partial remainder passed 255
        code.Emit(0xB8);       // CP B
        code.JumpRelative(0x38, "skip"); // JR C
        code.Label("subtract");
        code.Emit(0x90);       // SUB B
        code.Emit(0x1C);       // INC E
        code.Label("skip");
        code.Emit(0x15);       // DEC D
        code.JumpRelative(0x20, "loop"); // JR NZ
        return code.ToArray();
    }

    /// <summary>
    /// Signed A / B truncating toward zero: A = quotient, or the remainder with the dividend's
    /// sign. Clobbers B, D and E and uses two stack bytes.
    /// </summary>
    public static byte[] DivideSignedBytes(bool remainder)
    {
        var code = new Sequence();
        code.Emit(0x57);       // LD D,A
        code.Emit(0xA8);       // XOR B: bit 7 is the quotient sign
        code.Emit(0x5F);       // LD E,A
        code.Emit(0xD5);       // PUSH DE: D keeps the dividend sign
        code.Emit(0x78);       // LD A,B
        NegateAIfNegative(code);
        code.Emit(0x47);       // LD B,A
        code.Emit(0x7A);       // LD A,D
        NegateAIfNegative(code);
        code.Emit(DivideBytes());
        code.Emit(0x43);       // LD B,E: quotient
        code.Emit(0xD1);       // POP DE
        if (remainder)
        {
            code.Emit(0xCB, 0x7A); // BIT 7,D
        }
        else
        {
            code.Emit(0x78);       // LD A,B
            code.Emit(0xCB, 0x7B); // BIT 7,E
        }

        code.JumpRelative(0x28, "done"); // JR Z
        code.Emit(0x2F);       // CPL
        code.Emit(0x3C);       // INC A
        code.Label("done");
        return code.ToArray();
    }

    /// <summary>
    /// Signed A / 2^<paramref name="shift"/> truncating toward zero, or the remainder with the
    /// dividend's sign: a negative dividend is biased before the arithmetic shift, and a nonzero
    /// masked remainder of a negative dividend takes the high bits back. Clobbers D.
    /// </summary>
    public static byte[] DivideSignedByteByPowerOfTwo(int shift, bool remainder)
    {
        var code = new Sequence();
        var mask = (1 << shift) - 1;
        if (remainder)
        {
            code.Emit(0x57);           // LD D,A
            code.Emit(0xE6, mask);     // AND mask
            code.JumpRelative(0x28, "done"); // JR Z
            code.Emit(0xCB, 0x7A);     // BIT 7,D
            code.JumpRelative(0x28, "done"); // JR Z
            code.Emit(0xF6, ~mask & 0xFF); // OR ~mask
            code.Label("done");
            return code.ToArray();
        }

        code.Emit(0xCB, 0x7F);         // BIT 7,A
        code.JumpRelative(0x28, "positive"); // JR Z
        code.Emit(0xC6, mask);         // ADD A,mask
        code.Label("positive");
        code.Emit(ShiftByteByConstant(shift, left: false, arithmetic: true));
        return code.ToArray();
    }

    /// <summary>
    /// Signed DE / 2^<paramref name="shift"/> (1..14) truncating toward zero, or the remainder
    /// with the dividend's sign. Clobbers A.
    /// </summary>
    public static byte[] DivideSignedWordByPowerOfTwo(int shift, bool remainder)
    {
        var code = new Sequence();
        var mask = (1 << shift) - 1;
        if (remainder)
        {
            code.Emit(0xCB, 0x7A);     // BIT 7,D
            code.JumpRelative(0x20, "negative"); // JR NZ
            MaskPair(code, mask);
            code.JumpRelative(0x18, "done"); // JR
            code.Label("negative");
            MaskPair(code, mask);
            code.Emit(0x7A);           // LD A,D
            code.Emit(0xB3);           // OR E
            code.JumpRelative(0x28, "done"); // JR Z
            code.Emit(0x7B);           // LD A,E
            code.Emit(0xF6, ~mask & 0xFF); // OR ~mask low
            code.Emit(0x5F);           // LD E,A
            code.Emit(0x7A);           // LD A,D
            code.Emit(0xF6, (~mask >> 8) & 0xFF); // OR ~mask high
            code.Emit(0x57);           // LD D,A
            code.Label("done");
            return code.ToArray();
        }

        code.Emit(0xCB, 0x7A);         // BIT 7,D
        code.JumpRelative(0x28, "positive"); // JR Z
        code.Emit(0x7B);               // LD A,E
        code.Emit(0xC6, mask & 0xFF);  // ADD A,mask low
        code.Emit(0x5F);               // LD E,A
        code.Emit(0x7A);               // LD A,D
        code.Emit(0xCE, mask >> 8);    // ADC A,mask high
        code.Emit(0x57);               // LD D,A
        code.Label("positive");
        code.Emit(ShiftWordByConstant(shift, left: false, arithmetic: true));
        return code.ToArray();
    }

    /// <summary>HL = DE * BC (low word of the product). Clobbers A, B and C.</summary>
    public static byte[] MultiplyWords()
    {
        var code = new Sequence();
        code.Emit(0x21, 0, 0); // LD HL,0
        code.Emit(0x3E, 16);   // LD A,16
        code.Label("loop");
        code.Emit(0x29);       // ADD HL,HL
        code.Emit(0xCB, 0x21); // SLA C
        code.Emit(0xCB, 0x10); // RL B
        code.JumpRelative(0x30, "skip"); // JR NC
        code.Emit(0x19);       // ADD HL,DE
        code.Label("skip");
        code.Emit(0x3D);       // DEC A
        code.JumpRelative(0x20, "loop"); // JR NZ
        return code.ToArray();
    }

    /// <summary>HL = DE * <paramref name="multiplier"/> (low word) by shifts and adds.</summary>
    public static byte[] MultiplyWordByConstant(int multiplier)
    {
        var code = new Sequence();
        var value = multiplier & 0xFFFF;
        if (value == 0)
        {
            code.Emit(0x21, 0, 0); // LD HL,0
            return code.ToArray();
        }

        code.Emit(0x62);       // LD H,D
        code.Emit(0x6B);       // LD L,E
        var highestBit = 15;
        while ((value & (1 << highestBit)) == 0)
        {
            highestBit--;
        }

        for (var bit = highestBit - 1; bit >= 0; bit--)
        {
            code.Emit(0x29);   // ADD HL,HL
            if ((value & (1 << bit)) != 0)
            {
                code.Emit(0x19); // ADD HL,DE
            }
        }

        return code.ToArray();
    }

    /// <summary>
    /// Unsigned DE / BC: DE = quotient, HL = remainder. Clobbers A and uses two stack bytes.
    /// Dividing by zero gives the quotient $FFFF and leaves the dividend as the remainder.
    /// </summary>
    public static byte[] DivideWords()
    {
        var code = new Sequence();
        code.Emit(0x21, 0, 0); // LD HL,0
        code.Emit(0x3E, 16);   // LD A,16
        code.Label("loop");
        code.Emit(0xF5);       // PUSH AF: the loop count
        code.Emit(0xCB, 0x23); // SLA E
        code.Emit(0xCB, 0x12); // RL D
        code.Emit(0xCB, 0x15); // RL L
        code.Emit(0xCB, 0x14); // RL H
        code.JumpRelative(0x38, "subtract"); // JR C: the partial remainder passed 65535
        code.Emit(0x7D);       // LD A,L
        code.Emit(0x91);       // SUB C
        code.Emit(0x7C);       // LD A,H
        code.Emit(0x98);       // SBC A,B
        code.JumpRelative(0x38, "skip"); // JR C
        code.Label("subtract");
        code.Emit(0x7D);       // LD A,L
        code.Emit(0x91);       // SUB C
        code.Emit(0x6F);       // LD L,A
        code.Emit(0x7C);       // LD A,H
        code.Emit(0x98);       // SBC A,B
        code.Emit(0x67);       // LD H,A
        code.Emit(0x1C);       // INC E
        code.Label("skip");
        code.Emit(0xF1);       // POP AF
        code.Emit(0x3D);       // DEC A
        code.JumpRelative(0x20, "loop"); // JR NZ
        return code.ToArray();
    }

    /// <summary>
    /// Signed DE / BC truncating toward zero: DE = quotient, or HL = the remainder with the
    /// dividend's sign. Clobbers A, B and C and uses six stack bytes.
    /// </summary>
    public static byte[] DivideSignedWords(bool remainder)
    {
        var code = new Sequence();
        code.Emit(0x7A);       // LD A,D
        code.Emit(0xF5);       // PUSH AF: the dividend sign
        code.Emit(0xA8);       // XOR B
        code.Emit(0xF5);       // PUSH AF: the quotient sign
        code.Emit(0xCB, 0x78); // BIT 7,B
        NegatePairIfNegative(code, RegisterB, RegisterC);
        code.Emit(0xCB, 0x7A); // BIT 7,D
        NegatePairIfNegative(code, RegisterD, RegisterE);
        code.Emit(DivideWords());
        code.Emit(0xF1);       // POP AF: the quotient sign
        if (!remainder)
        {
            code.Emit(0xCB, 0x7F); // BIT 7,A
            NegatePairIfNegative(code, RegisterD, RegisterE);
        }

        code.Emit(0xF1);       // POP AF: the dividend sign
        if (remainder)
        {
            code.Emit(0xCB, 0x7F); // BIT 7,A
            NegatePairIfNegative(code, RegisterH, RegisterL);
        }

        return code.ToArray();
    }

    /// <summary>DE shifted by a constant count; a count of 16 or more leaves no bits (or only sign bits).</summary>
    public static byte[] ShiftWordByConstant(int count, bool left, bool arithmetic)
    {
        var code = new Sequence();
        if (count >= 16 && !(arithmetic && !left))
        {
            code.Emit(0x11, 0, 0); // LD DE,0
            return code.ToArray();
        }

        count = Math.Min(count, 15);
        if (count >= 8)
        {
            if (left)
            {
                code.Emit(0x53);    // LD D,E
                code.Emit(0x1E, 0); // LD E,0
            }
            else if (arithmetic)
            {
                code.Emit(0x5A);    // LD E,D
                code.Emit(0x7A);    // LD A,D
                code.Emit(0x17);    // RLA
                code.Emit(0x9F);    // SBC A,A
                code.Emit(0x57);    // LD D,A
            }
            else
            {
                code.Emit(0x5A);    // LD E,D
                code.Emit(0x16, 0); // LD D,0
            }

            for (var step = 8; step < count; step++)
            {
                code.Emit(0xCB, left ? 0x22 : arithmetic ? 0x2B : 0x3B); // SLA D / SRA E / SRL E
            }

            return code.ToArray();
        }

        for (var step = 0; step < count; step++)
        {
            ShiftPairOnce(code, left, arithmetic);
        }

        return code.ToArray();
    }

    /// <summary>
    /// DE shifted by the count in BC. A count of 16 or more (any high byte) shifts 16 times,
    /// which leaves no bits, or only sign bits for an arithmetic right shift. Clobbers A and C.
    /// </summary>
    public static byte[] ShiftWordByVariable(bool left, bool arithmetic)
    {
        var code = new Sequence();
        code.Emit(0x78);       // LD A,B
        code.Emit(0xB7);       // OR A
        code.JumpRelative(0x20, "clamp"); // JR NZ
        code.Emit(0x79);       // LD A,C
        code.Emit(0xFE, 16);   // CP 16
        code.JumpRelative(0x38, "counted"); // JR C
        code.Label("clamp");
        code.Emit(0x0E, 16);   // LD C,16
        code.Label("counted");
        code.Emit(0x79);       // LD A,C
        code.Emit(0xB7);       // OR A
        code.JumpRelative(0x28, "done"); // JR Z
        code.Label("loop");
        ShiftPairOnce(code, left, arithmetic);
        code.Emit(0x0D);       // DEC C
        code.JumpRelative(0x20, "loop"); // JR NZ
        code.Label("done");
        return code.ToArray();
    }

    /// <summary>
    /// A shifted by the count in B. A count of 8 or more shifts 8 times, which leaves no bits, or
    /// only sign bits for an arithmetic right shift. Clobbers B and D.
    /// </summary>
    public static byte[] ShiftByteByVariable(bool left, bool arithmetic)
    {
        var code = new Sequence();
        code.Emit(0x57);       // LD D,A
        code.Emit(0x78);       // LD A,B
        code.Emit(0xFE, 8);    // CP 8
        code.JumpRelative(0x38, "counted"); // JR C
        code.Emit(0x06, 8);    // LD B,8
        code.Label("counted");
        code.Emit(0x78);       // LD A,B
        code.Emit(0xB7);       // OR A
        code.Emit(0x7A);       // LD A,D
        code.JumpRelative(0x28, "done"); // JR Z
        code.Label("loop");
        ShiftAOnce(code, left, arithmetic);
        code.Emit(0x05);       // DEC B
        code.JumpRelative(0x20, "loop"); // JR NZ
        code.Label("done");
        return code.ToArray();
    }

    /// <summary>A shifted by a constant count; a count of 8 or more leaves no bits (or only sign bits).</summary>
    public static byte[] ShiftByteByConstant(int count, bool left, bool arithmetic)
    {
        var code = new Sequence();
        if (count >= 8 && !(arithmetic && !left))
        {
            code.Emit(0xAF);   // XOR A
            return code.ToArray();
        }

        for (var step = 0; step < Math.Min(count, 7); step++)
        {
            ShiftAOnce(code, left, arithmetic);
        }

        return code.ToArray();
    }

    /// <summary>DE = DE op BC for a bitwise operator.</summary>
    public static byte[] BitwiseWords(string op)
    {
        var code = new Sequence();
        var opcode = op switch
        {
            "&" => 0xA0,
            "|" => 0xB0,
            "^" => 0xA8,
            _ => throw new InternalCompilerError($"Unsupported bitwise operator '{op}'."),
        };
        code.Emit(0x7B);                         // LD A,E
        code.Emit((byte)(opcode + RegisterC));   // op C
        code.Emit(0x5F);                         // LD E,A
        code.Emit(0x7A);                         // LD A,D
        code.Emit((byte)(opcode + RegisterB));   // op B
        code.Emit(0x57);                         // LD D,A
        return code.ToArray();
    }

    private static void MaskPair(Sequence code, int mask)
    {
        code.Emit(0x7B);               // LD A,E
        code.Emit(0xE6, mask & 0xFF);  // AND mask low
        code.Emit(0x5F);               // LD E,A
        code.Emit(0x7A);               // LD A,D
        code.Emit(0xE6, mask >> 8);    // AND mask high
        code.Emit(0x57);               // LD D,A
    }

    private static void ShiftAOnce(Sequence code, bool left, bool arithmetic)
    {
        if (left)
        {
            code.Emit(0x87);       // ADD A,A
        }
        else
        {
            code.Emit(0xCB, arithmetic ? 0x2F : 0x3F); // SRA A / SRL A
        }
    }

    private static void ShiftPairOnce(Sequence code, bool left, bool arithmetic)
    {
        if (left)
        {
            code.Emit(0xCB, 0x23); // SLA E
            code.Emit(0xCB, 0x12); // RL D
        }
        else
        {
            code.Emit(0xCB, arithmetic ? 0x2A : 0x3A); // SRA D / SRL D
            code.Emit(0xCB, 0x1B); // RR E
        }
    }

    // BIT 7 has just set Z for a non-negative value.
    private static void NegateAIfNegative(Sequence code)
    {
        var label = code.CreateLabel("positive");
        code.Emit(0xCB, 0x7F); // BIT 7,A
        code.JumpRelative(0x28, label); // JR Z
        code.Emit(0x2F);       // CPL
        code.Emit(0x3C);       // INC A
        code.Label(label);
    }

    // Expects Z from a preceding BIT 7 of the pair's high register.
    private static void NegatePairIfNegative(Sequence code, int high, int low)
    {
        var label = code.CreateLabel("positive");
        code.JumpRelative(0x28, label);           // JR Z
        code.Emit(0xAF);                          // XOR A
        code.Emit((byte)(0x90 + low));            // SUB low
        code.Emit((byte)(0x47 + (low << 3)));     // LD low,A
        code.Emit(0x3E, 0);                       // LD A,0
        code.Emit((byte)(0x98 + high));           // SBC A,high
        code.Emit((byte)(0x47 + (high << 3)));    // LD high,A
        code.Label(label);
    }

    /// <summary>Assembles one self-contained sequence with forward and backward relative jumps.</summary>
    private sealed class Sequence
    {
        private readonly List<byte> bytes = [];
        private readonly Dictionary<string, int> labels = [];
        private readonly List<(int Offset, string Label)> fixups = [];
        private int nextLabel;

        public string CreateLabel(string prefix) => $"{prefix}_{nextLabel++}";

        public void Emit(params byte[] values) => bytes.AddRange(values);

        public void Emit(byte opcode, int operand) => bytes.AddRange([opcode, (byte)operand]);

        public void Emit(byte opcode, int low, int high) => bytes.AddRange([opcode, (byte)low, (byte)high]);

        public void Label(string name) => labels.Add(name, bytes.Count);

        public void JumpRelative(byte opcode, string label)
        {
            bytes.AddRange([opcode, 0]);
            fixups.Add((bytes.Count - 1, label));
        }

        public byte[] ToArray()
        {
            foreach (var (offset, label) in fixups)
            {
                var delta = labels[label] - (offset + 1);
                if (delta is < -128 or > 127)
                {
                    throw new InternalCompilerError($"Arithmetic sequence jump to '{label}' is out of range.");
                }

                bytes[offset] = unchecked((byte)(sbyte)delta);
            }

            return bytes.ToArray();
        }
    }
}
