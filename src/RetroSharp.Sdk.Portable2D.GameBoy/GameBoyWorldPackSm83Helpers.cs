namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family.Lowering;

internal static class GameBoyWorldPackSm83Helpers
{
    public static void CopyByte(IZ80FamilyCodeBuilder builder, ushort source, ushort target)
    {
        builder.LoadA(source);
        builder.StoreA(target);
    }

    public static void CopyByte(IZ80FamilyCodeBuilder builder, ushort source, int target) =>
        CopyByte(builder, source, checked((ushort)target));

    public static void EmitIncrementWordCounter(IZ80FamilyCodeBuilder builder, ushort lowAddress, ushort highAddress)
    {
        var done = builder.CreateLabel("worldpack_increment_word_done");
        builder.LoadA(lowAddress);
        builder.Emit(0x3C); // INC A
        builder.StoreA(lowAddress);
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, done);
        builder.LoadA(highAddress);
        builder.Emit(0x3C); // INC A
        builder.StoreA(highAddress);
        builder.Label(done);
    }

    public static void EmitIncrementIteratorModulo(IZ80FamilyCodeBuilder builder, Portable2DGameBoyRam.PackedCameraBlock packed, int modulo)
    {
        var noCarry = builder.CreateLabel("worldpack_edge_iterator_no_carry");
        var done = builder.CreateLabel("worldpack_edge_iterator_done");
        builder.LoadA(packed.IteratorLow);
        builder.AddAImmediate(1);
        builder.StoreA(packed.IteratorLow);
        builder.JumpAbsolute(0xD2, noCarry);
        builder.LoadA(packed.IteratorHigh);
        builder.AddAImmediate(1);
        builder.StoreA(packed.IteratorHigh);
        builder.Label(noCarry);
        builder.LoadA(packed.IteratorHigh);
        builder.CompareImmediate((modulo >> 8) & 0xFF);
        builder.JumpAbsolute(0xC2, done);
        builder.LoadA(packed.IteratorLow);
        builder.CompareImmediate(modulo & 0xFF);
        builder.JumpAbsolute(0xC2, done);
        builder.LoadAImmediate(0);
        builder.StoreA(packed.IteratorLow);
        builder.StoreA(packed.IteratorHigh);
        builder.Label(done);
    }

    public static void EmitJumpIfWordOutside(
        IZ80FamilyCodeBuilder builder,
        ushort lowAddress,
        ushort highAddress,
        int minimum,
        int maximumExclusive,
        string outside)
    {
        var aboveMinimum = builder.CreateLabel("worldpack_range_above_minimum");
        builder.LoadA(highAddress);
        builder.CompareImmediate((minimum >> 8) & 0xFF);
        builder.JumpAbsolute(0xDA, outside); // high < min high
        builder.JumpAbsolute(0xC2, aboveMinimum);
        builder.LoadA(lowAddress);
        builder.CompareImmediate(minimum & 0xFF);
        builder.JumpAbsolute(0xDA, outside);
        builder.Label(aboveMinimum);
        EmitJumpIfWordAtLeast(builder, lowAddress, highAddress, maximumExclusive, outside);
    }

    // Jumps to `outside` when the unsigned word at the addresses is at least `maximumExclusive`: a negative one, read
    // unsigned, too. Changes A.
    public static void EmitJumpIfWordAtLeast(
        IZ80FamilyCodeBuilder builder,
        ushort lowAddress,
        ushort highAddress,
        int maximumExclusive,
        string outside)
    {
        var belowMaximum = builder.CreateLabel("worldpack_range_below_maximum");
        builder.LoadA(highAddress);
        builder.CompareImmediate((maximumExclusive >> 8) & 0xFF);
        builder.JumpAbsolute(0xDA, belowMaximum);
        builder.JumpAbsolute(0xC2, outside);
        builder.LoadA(lowAddress);
        builder.CompareImmediate(maximumExclusive & 0xFF);
        builder.JumpAbsolute(0xD2, outside); // low >= max low
        builder.Label(belowMaximum);
    }

    public static void EmitJumpIfRegisterDoesNotMatch(
        IZ80FamilyCodeBuilder builder,
        char register,
        ushort address,
        string mismatch)
    {
        builder.LoadA(address);
        builder.LoadBFromA();
        LoadAFromRegister(builder, register);
        builder.CompareB();
        builder.JumpAbsolute(0xC2, mismatch);
    }

    public static void EmitJumpIfRegisterWordAtOrAbove(
        IZ80FamilyCodeBuilder builder,
        char highRegister,
        char lowRegister,
        int maximumExclusive,
        string outside)
    {
        var below = builder.CreateLabel("worldpack_fast_bounds_below");
        LoadAFromRegister(builder, highRegister);
        builder.CompareImmediate((maximumExclusive >> 8) & 0xFF);
        builder.JumpAbsolute(0xDA, below);
        builder.JumpAbsolute(0xC2, outside);
        if ((maximumExclusive & 0xFF) == 0)
        {
            builder.JumpAbsolute(outside);
        }
        else
        {
            LoadAFromRegister(builder, lowRegister);
            builder.CompareImmediate(maximumExclusive & 0xFF);
            builder.JumpAbsolute(0xD2, outside);
        }

        builder.Label(below);
    }

    public static void EmitJumpIfBytesDiffer(
        IZ80FamilyCodeBuilder builder,
        ushort left,
        ushort right,
        string mismatch)
    {
        builder.LoadA(left);
        builder.LoadBFromA();
        builder.LoadA(right);
        builder.CompareB();
        builder.JumpAbsolute(0xC2, mismatch);
    }

    public static void EmitJumpIfIdOutsideRange(
        IZ80FamilyCodeBuilder builder,
        int idBytes,
        int idCount,
        string malformed)
    {
        if (idBytes == 1)
        {
            if (idCount < 256)
            {
                builder.LoadAFromC();
                builder.CompareImmediate(idCount);
                builder.JumpAbsolute(0xD2, malformed);
            }

            return;
        }

        var highIsLower = builder.CreateLabel("worldpack_edge_id_high_lower");
        var highMatches = builder.CreateLabel("worldpack_edge_id_high_matches");
        builder.LoadAFromB();
        builder.CompareImmediate((idCount >> 8) & 0xFF);
        builder.JumpAbsolute(0xDA, highIsLower);
        builder.JumpAbsolute(0xCA, highMatches);
        builder.JumpAbsolute(malformed);
        builder.Label(highMatches);
        builder.LoadAFromC();
        builder.CompareImmediate(idCount & 0xFF);
        builder.JumpAbsolute(0xD2, malformed);
        builder.Label(highIsLower);
    }

    public static void LoadAFromRegister(IZ80FamilyCodeBuilder builder, char register)
    {
        switch (register)
        {
            case 'D':
                builder.LoadAFromD();
                break;
            case 'E':
                builder.LoadAFromE();
                break;
            case 'H':
                builder.LoadAFromH();
                break;
            case 'L':
                builder.LoadAFromL();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(register));
        }
    }

    public static void EmitMultiplyBcByConstantToHl(IZ80FamilyCodeBuilder builder, int multiplier)
    {
        builder.LoadHl(0);
        if (multiplier == 0)
        {
            return;
        }

        var highestBit = 31 - int.LeadingZeroCount(multiplier);
        for (var bit = highestBit; bit >= 0; bit--)
        {
            if (bit != highestBit)
            {
                builder.Emit(0x29); // ADD HL,HL
            }

            if ((multiplier & (1 << bit)) != 0)
            {
                builder.AddHlBc();
            }
        }
    }

    public static void EmitShiftRightDe(IZ80FamilyCodeBuilder builder)
    {
        builder.Emit(0xCB, 0x3A); // SRL D
        builder.Emit(0xCB, 0x1B); // RR E through D carry
    }

    public static void EmitShiftRightHl(IZ80FamilyCodeBuilder builder)
    {
        builder.Emit(0xCB, 0x3C); // SRL H
        builder.Emit(0xCB, 0x1D); // RR L through H carry
    }

    public static void EmitDivideDeByConstant(IZ80FamilyCodeBuilder builder, int divisor, ushort remainderAddress)
    {
        if (divisor == 1)
        {
            builder.XorA();
            builder.StoreA(remainderAddress);
            return;
        }

        if ((divisor & (divisor - 1)) == 0)
        {
            builder.LoadAFromE();
            builder.AndImmediate(divisor - 1);
            builder.StoreA(remainderAddress);
            for (var value = divisor; value > 1; value >>= 1)
            {
                EmitShiftRightDe(builder);
            }

            return;
        }

        var loop = builder.CreateLabel("worldpack_divide_loop");
        var subtract = builder.CreateLabel("worldpack_divide_subtract");
        var done = builder.CreateLabel("worldpack_divide_done");
        builder.LoadBc(0);
        builder.Label(loop);
        builder.LoadAFromD();
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xC2, subtract);
        builder.LoadAFromE();
        builder.CompareImmediate(divisor);
        builder.JumpAbsolute(0xDA, done);
        builder.Label(subtract);
        builder.LoadAFromE();
        builder.SubtractAImmediate(divisor);
        builder.LoadEFromA();
        builder.LoadAFromD();
        builder.SbcAImmediate(0);
        builder.LoadDFromA();
        builder.Emit(0x03); // INC BC
        builder.JumpAbsolute(loop);
        builder.Label(done);
        builder.LoadAFromE();
        builder.StoreA(remainderAddress);
        builder.Emit(0x50); // LD D,B
        builder.Emit(0x59); // LD E,C
    }

    public static void EmitIncrementScratchOnCarry(IZ80FamilyCodeBuilder builder, ushort address)
    {
        var noCarry = builder.CreateLabel("worldpack_offset_no_carry");
        builder.JumpAbsolute(0xD2, noCarry);
        builder.LoadA(address);
        builder.Emit(0x3C); // INC A
        builder.StoreA(address);
        builder.Label(noCarry);
    }

    public static void EmitStoreLookupCoordinates(IZ80FamilyCodeBuilder builder, Portable2DGameBoyRam.WorldPackStateBlock wp)
    {
        builder.LoadAFromE();
        builder.StoreA(wp.ScratchXLow);
        builder.LoadAFromD();
        builder.StoreA(wp.ScratchXHigh);
        builder.LoadAFromL();
        builder.StoreA(wp.ScratchYLow);
        builder.LoadAFromH();
        builder.StoreA(wp.ScratchYHigh);
    }

    public static void EmitPrepareLookupState(
        IZ80FamilyCodeBuilder builder,
        GameBoyWorldPackRuntimePlan plan,
        bool enableStagedCamera,
        bool guardLookupState)
    {
        var ram = plan.RequireRam();
        var wp = ram.WorldPackState.Required();
        var packed = enableStagedCamera ? ram.PackedCamera.Required() : null;
        var descriptor = plan.Pack.Descriptor;
        builder.LoadA(wp.ScratchXLow);
        builder.LoadEFromA();
        builder.LoadA(wp.ScratchXHigh);
        builder.LoadDFromA();
        EmitDivideDeByConstant(builder, descriptor.MetatileWidth, wp.ScratchSourceBank);

        builder.Emit(0xD5); // PUSH DE; preserve metatile X while dividing Y
        builder.LoadA(wp.ScratchYLow);
        builder.LoadEFromA();
        builder.LoadA(wp.ScratchYHigh);
        builder.LoadDFromA();
        EmitDivideDeByConstant(builder, descriptor.MetatileHeight, wp.ScratchReadByte);
        builder.Emit(0x62); // LD H,D
        builder.Emit(0x6B); // LD L,E
        builder.Emit(0xD1); // POP DE

        builder.LoadAFromE();
        builder.AndImmediate(0x07);
        builder.StoreA(wp.ScratchYHigh); // local metatile X
        if (packed is not null)
        {
            builder.StoreA(packed.EdgeLocalX);
        }
        builder.LoadAFromL();
        builder.AndImmediate(0x07);
        builder.StoreA(wp.ScratchStoredRemaining); // local metatile Y
        if (packed is not null)
        {
            builder.StoreA(packed.EdgeLocalY);
            builder.LoadA(wp.ScratchSourceBank);
            builder.StoreA(packed.EdgeSubcellX);
            builder.LoadA(wp.ScratchReadByte);
            builder.StoreA(packed.EdgeSubcellY);
        }
        for (var shift = 0; shift < 3; shift++)
        {
            EmitShiftRightDe(builder);
            EmitShiftRightHl(builder);
        }

        if (guardLookupState)
        {
            GameBoyPackedCameraRuntimeEmitter.EmitWaitOutsideVBlank(builder);
        }

        var lastChunkWidth = plan.Geometry.LastChunkWidth;
        EmitLoadClippedChunkDimensionToA(
            builder,
            highRegister: 'D',
            lowRegister: 'E',
            descriptor.ChunkColumns - 1,
            descriptor.ChunkWidth,
            lastChunkWidth,
            "worldpack_lookup_width");
        builder.StoreA(wp.ScratchCellIndex);
        if (packed is not null)
        {
            builder.StoreA(packed.EdgeValidWidth);

            var lastChunkHeight = plan.Geometry.LastChunkHeight;
            EmitLoadClippedChunkDimensionToA(
                builder,
                highRegister: 'H',
                lowRegister: 'L',
                descriptor.ChunkRows - 1,
                descriptor.ChunkHeight,
                lastChunkHeight,
                "worldpack_lookup_height");
            builder.StoreA(packed.EdgeValidHeight);
        }

        builder.Emit(0x44); // LD B,H (chunk Y high)
        builder.Emit(0x4D); // LD C,L (chunk Y low)
        EmitMultiplyBcByConstantToHl(builder, descriptor.ChunkColumns);

        builder.AddHlDe();
        builder.LoadAFromL();
        builder.StoreA(wp.ScratchXLow);
        builder.LoadAFromH();
        builder.StoreA(wp.ScratchXHigh);
        builder.LoadA(wp.ScratchCellIndex);
        builder.LoadBFromA();
        builder.LoadA(wp.ScratchStoredRemaining);
        builder.LoadCFromA();
        builder.XorA();
        builder.StoreA(wp.ScratchCellIndex);
        var cellLoop = builder.CreateLabel("worldpack_cell_index_loop");
        var cellDone = builder.CreateLabel("worldpack_cell_index_done");
        builder.Label(cellLoop);
        builder.LoadAFromC();
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, cellDone);
        builder.LoadA(wp.ScratchCellIndex);
        builder.AddAFromB();
        builder.StoreA(wp.ScratchCellIndex);
        builder.Emit(0x0D); // DEC C
        builder.JumpAbsolute(cellLoop);
        builder.Label(cellDone);
        builder.LoadA(wp.ScratchCellIndex);
        builder.LoadBFromA();
        builder.LoadA(wp.ScratchYHigh);
        builder.AddAFromB();
        builder.StoreA(wp.ScratchCellIndex);
        if (packed is not null)
        {
            builder.StoreA(packed.EdgeCellIndex);
        }

        builder.LoadA(wp.ScratchReadByte);
        builder.LoadCFromA();
        builder.Emit(0x06, 0x00); // LD B,0
        builder.LoadHl(0);
        for (var index = 0; index < descriptor.MetatileWidth; index++)
        {
            builder.AddHlBc();
        }

        builder.LoadA(wp.ScratchSourceBank);
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.AddHlDe();
        builder.LoadAFromL();
        builder.StoreA(wp.ScratchSubcellIndex);
        builder.LoadAFromH();
        builder.StoreA(wp.ScratchSubcellIndexHigh);
    }

    public static void EmitLoadClippedChunkDimensionToA(
        IZ80FamilyCodeBuilder builder,
        char highRegister,
        char lowRegister,
        int lastChunk,
        int fullDimension,
        int lastDimension,
        string labelPrefix)
    {
        if (lastDimension == fullDimension)
        {
            builder.LoadAImmediate(fullDimension);
            return;
        }

        var full = builder.CreateLabel($"{labelPrefix}_full");
        var ready = builder.CreateLabel($"{labelPrefix}_ready");
        LoadAFromRegister(builder, highRegister);
        builder.CompareImmediate((lastChunk >> 8) & 0xFF);
        builder.JumpAbsolute(0xC2, full);
        LoadAFromRegister(builder, lowRegister);
        builder.CompareImmediate(lastChunk & 0xFF);
        builder.JumpAbsolute(0xC2, full);
        builder.LoadAImmediate(lastDimension);
        builder.JumpAbsolute(ready);
        builder.Label(full);
        builder.LoadAImmediate(fullDimension);
        builder.Label(ready);
    }
}
