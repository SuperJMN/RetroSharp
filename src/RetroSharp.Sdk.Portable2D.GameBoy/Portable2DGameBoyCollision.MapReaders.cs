namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Z80Family.Lowering;

internal sealed partial class Portable2DGameBoyCollision
{
    // DE = a column of the world the program shows, counted from the composite's first where worlds activate, L = a
    // row: A = the flags of that cell, as the world holds it, from its packed collision or its map. Clobbers BC, DE
    // and HL.
    internal void EmitWorldCellFlags(GameBoyLoweringContext context)
    {
        var builder = context.Builder;
        if (setup.UsesPackedMap)
        {
            builder.LoadHImmediate(0);
            builder.JumpAbsolute(0xCD, setup.PackedFlagLookupLabel!);
            return;
        }

        builder.Emit(0x43); // LD B,E
        builder.Emit(0x4D); // LD C,L
        EmitMapFlagsAtSourceColumnInBAndRowInC(context);
    }

    private void EmitCameraMapFlagsAtSourceColumnInA(GameBoyLoweringContext context, int row, int mapWidth)
    {
        if (setup.UsesPackedMap && mapWidth > byte.MaxValue)
        {
            var builder = context.Builder;
            builder.LoadEFromA();
            builder.LoadA(ram.ScreenTileFlagsColumnHigh);
            builder.LoadDFromA();
            builder.LoadHl(checked((ushort)row));
            builder.JumpAbsolute(0xCD, setup.PackedFlagLookupLabel!);
            return;
        }

        EmitMapFlagsAtSourceColumnInA(context, row);
    }

    private void EmitCameraMapFlagsAtSourceColumnInBAndRowInC(GameBoyLoweringContext context, int mapWidth)
    {
        if (setup.UsesPackedMap && mapWidth > byte.MaxValue)
        {
            var builder = context.Builder;
            builder.Emit(0x58); // LD E,B
            builder.LoadA(ram.ScreenTileFlagsColumnHigh);
            builder.LoadDFromA();
            builder.Emit(0x69); // LD L,C
            builder.LoadHImmediate(0);
            builder.JumpAbsolute(0xCD, setup.PackedFlagLookupLabel!);
            return;
        }

        EmitMapFlagsAtSourceColumnInBAndRowInC(context);
    }

    private void EmitMapFlagsAtSourceColumnInA(GameBoyLoweringContext context, int row)
    {
        var builder = context.Builder;
        if (setup.UsesPackedMap)
        {
            builder.LoadEFromA();
            builder.LoadDImmediate(0);
            builder.LoadHl(checked((ushort)row));
            builder.JumpAbsolute(0xCD, setup.PackedFlagLookupLabel!);
            return;
        }

        EmitReadOnlyMapFlagsByteAtSourceColumnInA(context, checked(row * setup.MapFlagColumnCount));
    }

    private void EmitReadOnlyMapFlagsByteAtSourceColumnInA(GameBoyLoweringContext context, int rowOffset)
    {
        if (setup.MapFlagDataPlacement is { } placement)
        {
            EmitMapDataAddressAtSourceColumnInA(context.Builder, placement.Address, rowOffset);
            EmitBankedMapRead(context, placement.Bank);
            return;
        }

        EmitMapDataByteAtSourceColumnInA(context.Builder, context.Hardware.MapFlagDataLabel, rowOffset);
    }

    private void EmitMapFlagsAtSourceColumnInBAndRowInC(GameBoyLoweringContext context)
    {
        var builder = context.Builder;
        if (setup.UsesPackedMap)
        {
            builder.Emit(0x58); // LD E,B
            builder.LoadDImmediate(0);
            builder.Emit(0x69); // LD L,C
            builder.LoadHImmediate(0);
            builder.JumpAbsolute(0xCD, setup.PackedFlagLookupLabel!);
            return;
        }

        if (setup.MapFlagDataPlacement is { } placement)
        {
            EmitMapDataAddressAtSourceColumnInBAndRowInC(builder, placement.Address, setup.MapFlagColumnCount);
            EmitBankedMapRead(context, placement.Bank);
            return;
        }

        EmitMapDataByteAtSourceColumnInBAndRowInC(builder, context.Hardware.MapFlagDataLabel, setup.MapFlagColumnCount);
    }

    private static void EmitMapDataAddressAtSourceColumnInA(IZ80FamilyCodeBuilder builder, ushort baseAddress, int rowOffset)
    {
        builder.LoadHl(baseAddress);
        EmitAddConstantToHl(builder, rowOffset);
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.AddHlDe();
    }

    private static void EmitMapDataByteAtSourceColumnInA(IZ80FamilyCodeBuilder builder, string baseLabel, int rowOffset)
    {
        builder.LoadHl(baseLabel);
        EmitAddConstantToHl(builder, rowOffset);
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.AddHlDe();
        builder.LoadAFromHl();
    }

    private static void EmitMapDataAddressAtSourceColumnInBAndRowInC(IZ80FamilyCodeBuilder builder, ushort baseAddress, int rowWidth)
    {
        builder.LoadHl(baseAddress);
        EmitAddRuntimeRowOffsetToHl(builder, rowWidth);
        builder.LoadAFromB();
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.AddHlDe();
    }

    private static void EmitMapDataByteAtSourceColumnInBAndRowInC(IZ80FamilyCodeBuilder builder, string baseLabel, int rowWidth)
    {
        builder.LoadHl(baseLabel);
        EmitAddRuntimeRowOffsetToHl(builder, rowWidth);
        builder.LoadAFromB();
        builder.LoadEFromA();
        builder.LoadDImmediate(0);
        builder.AddHlDe();
        builder.LoadAFromHl();
    }

    private static void EmitAddRuntimeRowOffsetToHl(IZ80FamilyCodeBuilder builder, int rowWidth)
    {
        if (rowWidth > 0 && (rowWidth & (rowWidth - 1)) == 0)
        {
            var shiftCount = 0;
            for (var value = rowWidth; value > 1; value >>= 1) shiftCount++;

            // Both callers need B/C intact and immediately replace A/DE and the flags. Preserve
            // the table base on the stack while HL becomes the 16-bit row offset, then add it back.
            builder.PushHl();
            builder.Emit(0x69); // LD L,C
            builder.LoadHImmediate(0);
            for (var shift = 0; shift < shiftCount; shift++) builder.Emit(0x29); // ADD HL,HL
            builder.Emit(0xD1); // POP DE
            builder.AddHlDe();
            return;
        }

        var doneLabel = builder.CreateLabel("map_flags_row_offset_done");
        var loopLabel = builder.CreateLabel("map_flags_row_offset_loop");

        builder.LoadAFromC();
        builder.CompareImmediate(0);
        builder.JumpAbsolute(0xCA, doneLabel); // JP Z,doneLabel
        builder.LoadDe((ushort)rowWidth);
        builder.Label(loopLabel);
        builder.AddHlDe();
        builder.DecrementA();
        builder.JumpAbsolute(0xC2, loopLabel); // JP NZ,loopLabel
        builder.Label(doneLabel);
    }

    private static void EmitBankedMapRead(GameBoyLoweringContext context, byte bank)
    {
        var builder = context.Builder;
        builder.LoadAImmediate(bank);
        if (context.Hardware.UsesBankedProgram)
        {
            builder.JumpAbsolute(0xCD, context.Hardware.ProgramBankReadOnlyDataByteReaderLabel); // CALL nn
            return;
        }

        context.Hardware.EmitSelectRomBankFromA();
        builder.LoadAFromHl();
    }

    private static void EmitAddConstantToHl(IZ80FamilyCodeBuilder builder, int offset)
    {
        if (offset == 0)
        {
            return;
        }

        builder.LoadDe((ushort)offset);
        builder.AddHlDe();
    }
}
