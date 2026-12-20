namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Sdk.CompilerModel;

using RetroSharp.NES.Lowering;

internal sealed class NesWorldPackPrgHelpers(Portable2DNesRam.WorldPackRam worldPack)
{
    private Portable2DNesRam.WorldPackBlock Wp => worldPack.State.Required();

    private Portable2DNesRam.WorldPackTablesBlock Tables => worldPack.Tables.Required();

    public static void EmitUnsigned16BoundsCheck(
        INesCodeBuilder builder,
        ushort valueLow,
        int limit,
        string bounds)
    {
        var inBounds = builder.CreateLabel("worldpack_coordinate_in_bounds");
        builder.LoadAAbsolute((ushort)(valueLow + 1));
        builder.CompareImmediate((limit >> 8) & 0xFF);
        builder.BranchRelative(0x90, inBounds);
        builder.JumpIf(0xD0, bounds);
        builder.LoadAAbsolute(valueLow);
        builder.CompareImmediate(limit & 0xFF);
        builder.JumpIf(0xB0, bounds);
        builder.Label(inBounds);
    }

    public void EmitDivide16ByConstant(
        INesCodeBuilder builder,
        ushort sourceLow,
        ushort quotientLow,
        ushort remainder,
        int divisor)
    {
        if (divisor == 1)
        {
            CopyAbsolute(builder, sourceLow, quotientLow, count: 2);
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(remainder);
            return;
        }

        if ((divisor & (divisor - 1)) == 0)
        {
            builder.LoadAAbsolute(sourceLow);
            builder.AndImmediate(divisor - 1);
            builder.StoreAAbsolute(remainder);
            CopyAbsolute(builder, sourceLow, quotientLow, count: 2);
            for (var shift = 1; shift < divisor; shift <<= 1)
            {
                builder.ShiftRightAbsolute(checked((ushort)(quotientLow + 1)));
                builder.RotateRightAbsolute(quotientLow);
            }

            return;
        }

        CopyAbsolute(builder, sourceLow, Wp.MathValueLow, count: 2);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(quotientLow);
        builder.StoreAAbsolute((ushort)(quotientLow + 1));
        var loop = builder.CreateLabel("worldpack_divide_loop");
        var subtract = builder.CreateLabel("worldpack_divide_subtract");
        var incremented = builder.CreateLabel("worldpack_divide_incremented");
        var done = builder.CreateLabel("worldpack_divide_done");
        builder.Label(loop);
        builder.LoadAAbsolute(Wp.MathValueHigh);
        builder.BranchRelative(0xD0, subtract);
        builder.LoadAAbsolute(Wp.MathValueLow);
        builder.CompareImmediate(divisor);
        builder.BranchRelative(0x90, done);
        builder.Label(subtract);
        builder.SetCarry();
        builder.LoadAAbsolute(Wp.MathValueLow);
        builder.SubtractImmediate(divisor);
        builder.StoreAAbsolute(Wp.MathValueLow);
        builder.LoadAAbsolute(Wp.MathValueHigh);
        builder.SubtractImmediate(0);
        builder.StoreAAbsolute(Wp.MathValueHigh);
        builder.IncrementAbsolute(quotientLow);
        builder.BranchRelative(0xD0, incremented);
        builder.IncrementAbsolute((ushort)(quotientLow + 1));
        builder.Label(incremented);
        builder.JumpAbsolute(loop);
        builder.Label(done);
        CopyAbsolute(builder, Wp.MathValueLow, remainder);
    }

    public static void EmitDivide16By8(
        INesCodeBuilder builder,
        ushort sourceLow,
        ushort quotientLow,
        ushort remainder)
    {
        builder.LoadAAbsolute(sourceLow);
        builder.AndImmediate(7);
        builder.StoreAAbsolute(remainder);
        CopyAbsolute(builder, sourceLow, quotientLow, count: 2);
        for (var shift = 0; shift < 3; shift++)
        {
            builder.ShiftRightAbsolute((ushort)(quotientLow + 1));
            builder.RotateRightAbsolute(quotientLow);
        }
    }

    // A is the byte at address value; leaves value times factor in A, which the caller keeps below 256: a shift for
    // each bit of the factor under its highest, and an add of the value for each bit set. Every partial product stays
    // below 256 too, so each shift and each add leaves the carry clear for the next add.
    public static void EmitMultiplyByteByConstant(INesCodeBuilder builder, ushort value, int factor)
    {
        for (var bit = int.Log2(factor) - 1; bit >= 0; bit--)
        {
            builder.ShiftLeftA();
            if ((factor & (1 << bit)) != 0)
            {
                builder.AddAbsolute(value);
            }
        }
    }

    public void EmitAddConstantForCount(INesCodeBuilder builder, int value)
    {
        var loop = builder.CreateLabel("worldpack_multiply_loop");
        var decrementLow = builder.CreateLabel("worldpack_multiply_decrement_low");
        var done = builder.CreateLabel("worldpack_multiply_done");
        builder.Label(loop);
        builder.LoadAAbsolute(Wp.MathCountLow);
        builder.OrAbsolute(Wp.MathCountHigh);
        builder.BranchRelative(0xF0, done);
        builder.ClearCarry();
        builder.LoadAAbsolute(Wp.MathResultLow);
        builder.AddImmediate(value & 0xFF);
        builder.StoreAAbsolute(Wp.MathResultLow);
        builder.LoadAAbsolute(Wp.MathResultHigh);
        builder.AddImmediate((value >> 8) & 0xFF);
        builder.StoreAAbsolute(Wp.MathResultHigh);
        builder.LoadAAbsolute(Wp.MathCountLow);
        builder.BranchRelative(0xD0, decrementLow);
        builder.DecrementAbsolute(Wp.MathCountHigh);
        builder.Label(decrementLow);
        builder.DecrementAbsolute(Wp.MathCountLow);
        builder.JumpAbsolute(loop);
        builder.Label(done);
    }

    public void EmitAddAbsoluteForCount(INesCodeBuilder builder, ushort valueAddress)
    {
        var loop = builder.CreateLabel("worldpack_add_count_loop");
        var done = builder.CreateLabel("worldpack_add_count_done");
        builder.Label(loop);
        builder.LoadAAbsolute(Wp.MathCountLow);
        builder.BranchRelative(0xF0, done);
        builder.ClearCarry();
        builder.LoadAAbsolute(Wp.MathResultLow);
        builder.AddAbsolute(valueAddress);
        builder.StoreAAbsolute(Wp.MathResultLow);
        builder.LoadAAbsolute(Wp.MathResultHigh);
        builder.AddImmediate(0);
        builder.StoreAAbsolute(Wp.MathResultHigh);
        builder.DecrementAbsolute(Wp.MathCountLow);
        builder.JumpAbsolute(loop);
        builder.Label(done);
    }

    public void EmitExpansionOffset(
        INesCodeBuilder builder,
        uint sectionOffset,
        int metatileCells,
        int stride)
    {
        CopyAbsolute(builder, Wp.SubcellIndexLow, Wp.MathResultLow, count: 2);
        CopyAbsolute(builder, Wp.IdLow, Wp.MathCountLow, count: 2);
        EmitAddConstantForCount(builder, metatileCells);
        if (stride == 2)
        {
            builder.ClearCarry();
            builder.LoadAAbsolute(Wp.MathResultLow);
            builder.AddAbsolute(Wp.MathResultLow);
            builder.StoreAAbsolute(Wp.MathResultLow);
            builder.LoadAAbsolute(Wp.MathResultHigh);
            builder.AddAbsolute(Wp.MathResultHigh);
            builder.StoreAAbsolute(Wp.MathResultHigh);
        }

        SetSourceOffset(builder, sectionOffset);
        builder.ClearCarry();
        builder.LoadAAbsolute(Wp.SourceOffset0);
        builder.AddAbsolute(Wp.MathResultLow);
        builder.StoreAAbsolute(Wp.SourceOffset0);
        builder.LoadAAbsolute(Wp.SourceOffset1);
        builder.AddAbsolute(Wp.MathResultHigh);
        builder.StoreAAbsolute(Wp.SourceOffset1);
        builder.LoadAAbsolute(Wp.SourceOffset2);
        builder.AddImmediate(0);
        builder.StoreAAbsolute(Wp.SourceOffset2);
        builder.LoadAAbsolute(Wp.SourceOffset3);
        builder.AddImmediate(0);
        builder.StoreAAbsolute(Wp.SourceOffset3);
    }

    public void EmitLoadChunkTableValue(INesCodeBuilder builder, string tableLabel, ushort destination)
    {
        EmitLoadPointer(builder, tableLabel, Wp.ChunkIndexLow, Wp.ChunkIndexHigh);
        builder.LoadYImmediate(0);
        builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
        builder.StoreAAbsolute(destination);
    }

    public static void EmitLoadPointer(INesCodeBuilder builder, string tableLabel, ushort offsetLow, ushort offsetHigh)
    {
        builder.LoadAImmediateLabelLowByte(tableLabel);
        builder.ClearCarry();
        builder.AddAbsolute(offsetLow);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.LoadAImmediateLabelHighByte(tableLabel);
        builder.AddAbsolute(offsetHigh);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
    }

    public void SetSourceOffset(INesCodeBuilder builder, uint offset)
    {
        for (var index = 0; index < 4; index++)
        {
            builder.LoadAImmediate((byte)(offset >> (index * 8)));
            builder.StoreAAbsolute((ushort)(Wp.SourceOffset0 + index));
        }
    }

    public static void CopyAbsolute(INesCodeBuilder builder, ushort source, ushort destination, int count = 1)
    {
        for (var index = 0; index < count; index++)
        {
            builder.LoadAAbsolute((ushort)(source + index));
            builder.StoreAAbsolute((ushort)(destination + index));
        }
    }

    public void EmitOffsetEqualityCheck(
        INesCodeBuilder builder,
        uint value,
        string equal,
        string notEqual)
    {
        var bytes = new[]
        {
            (byte)value,
            (byte)(value >> 8),
            (byte)(value >> 16),
            (byte)(value >> 24),
        };
        var addresses = new[]
        {
            Wp.SourceOffset0,
            Wp.SourceOffset1,
            Wp.SourceOffset2,
            Wp.SourceOffset3,
        };
        for (var index = 3; index >= 0; index--)
        {
            builder.LoadAAbsolute(addresses[index]);
            builder.CompareImmediate(bytes[index]);
            builder.BranchRelative(0xD0, notEqual);
        }

        builder.JumpAbsolute(equal);
    }

    public void EmitIncrementSourceOffset(INesCodeBuilder builder, string done)
    {
        foreach (var address in new[]
                 {
                     Wp.SourceOffset0,
                     Wp.SourceOffset1,
                     Wp.SourceOffset2,
                     Wp.SourceOffset3,
                 })
        {
            builder.IncrementAbsolute(address);
            builder.BranchRelative(0xD0, done);
        }
    }

    public void RestoreSourceOffsetFromStack(INesCodeBuilder builder)
    {
        for (var index = 3; index >= 0; index--)
        {
            builder.PullA();
            builder.StoreAAbsolute((ushort)(Wp.SourceOffset0 + index));
        }
    }

    public void EmitOffsetBoundsCheck(
        INesCodeBuilder builder,
        uint length,
        string inBounds,
        string boundsError)
    {
        var bytes = new[]
        {
            (byte)length,
            (byte)(length >> 8),
            (byte)(length >> 16),
            (byte)(length >> 24),
        };
        var addresses = new[]
        {
            Wp.SourceOffset0,
            Wp.SourceOffset1,
            Wp.SourceOffset2,
            Wp.SourceOffset3,
        };
        for (var index = 3; index >= 0; index--)
        {
            builder.LoadAAbsolute(addresses[index]);
            builder.CompareImmediate(bytes[index]);
            builder.BranchRelative(0x90, inBounds);   // BCC: a lower high-order byte proves offset < length.
            builder.BranchRelative(0xD0, boundsError); // BNE with carry: offset > length.
        }

        builder.JumpAbsolute(boundsError);            // Equality is also out of bounds.
    }

    public static ushort ComputeCrc16(ReadOnlySpan<byte> bytes)
    {
        ushort crc = 0xFFFF;
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0
                    ? (ushort)((crc >> 1) ^ 0xA001)
                    : (ushort)(crc >> 1);
            }
        }

        return crc;
    }

    public static void EmitPlaneByteTable(
        INesCodeBuilder builder,
        string label,
        IReadOnlyList<NesWorldPackPlaneRuntimeDescriptor> planes,
        Func<NesWorldPackPlaneRuntimeDescriptor, byte> selector)
    {
        builder.Label(label);
        builder.Emit(planes.Select(selector).ToArray());
    }
}
