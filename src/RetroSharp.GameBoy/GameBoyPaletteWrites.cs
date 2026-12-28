namespace RetroSharp.GameBoy;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Z80Family;
using Writes = GameBoyRuntimeMemoryLayout.PaletteWrites;

/// <summary>
/// Target-owned hardware work for <c>vblank_palette_write(u8 entry, u8 color)</c> on the Game Boy (#3346, #4825): entry
/// 0, 1 and 2 are BGP, OBP0 and OBP1 (entry 3 is dropped, and the entry wraps at 4). A program that waits for frames
/// keeps the three registers in a WRAM shadow, which the next frame wait writes in its vertical blank when a call
/// changed it. Programs using scene palettes seed the shadow from static data. Programs without frame waits
/// write the registers immediately.
/// </summary>
internal static class GameBoyPaletteWrites
{
    private const string RoutineLabel = "palette_write";
    private const string JobLabel = "palette_write_job";
    private const byte FirstRegister = 0x47; // BGP, then OBP0 and OBP1

    internal static void EmitCall(GbBuilder builder, FunctionCall call, Z80FamilyLanguageCompiler core, GameBoyFramePlan boundary)
    {
        SdkCallReader.RequireArity(call, 2);
        if (boundary.WaitsForFrames && !boundary.PublishesPalette)
        {
            throw new InternalCompilerError("A Game Boy vblank_palette_write call was not found before emission.");
        }

        var args = call.Parameters.ToArray();
        core.LoadByteArgument(args[0]);
        core.PushTemporaryAf();
        core.LoadByteArgument(args[1]);
        builder.LoadBFromA();
        core.PopTemporaryAf();
        builder.JumpAbsolute(0xCD, RoutineLabel); // CALL
    }

    /// <summary>The fixed-region routines: the call's (A = entry, B = color) and, with frame waits, the job's.</summary>
    internal static void EmitRoutines(GbBuilder builder, GameBoyFramePlan boundary)
    {
        builder.Label(RoutineLabel);
        builder.AndImmediate(Writes.Registers);
        builder.CompareImmediate(Writes.Registers);
        builder.Emit(0xC8); // RET Z: entry 3
        if (!boundary.PublishesPalette)
        {
            builder.AddAImmediate(FirstRegister);
            builder.LoadCFromA();
            builder.LoadAFromB();
            builder.StoreHighRamCFromA(); // LDH (C),A
            builder.Emit(0xC9); // RET
            return;
        }

        builder.AddAImmediate(Writes.Shadow & 0xFF);
        builder.LoadLFromA();
        builder.LoadHImmediate(Writes.Shadow >> 8);
        builder.LoadAFromB();
        builder.StoreHlA();
        builder.LoadAImmediate(1);
        builder.StoreA(Writes.Dirty);
        builder.Emit(0xC9); // RET

        // The job: the shadow's registers when a call changed it.
        builder.Label(JobLabel);
        builder.LoadA(Writes.Dirty);
        builder.OrAFromA();
        builder.Emit(0xC8); // RET Z
        builder.XorA();
        builder.StoreA(Writes.Dirty);
        for (var register = 0; register < Writes.Registers; register++)
        {
            builder.LoadA((ushort)(Writes.Shadow + register));
            builder.StoreHighRamA((byte)(FirstRegister + register)); // LDH (BGP/OBP0/OBP1),A
        }

        builder.Emit(0xC9); // RET
    }

    internal static void EmitJobCall(GbBuilder builder) => builder.JumpAbsolute(0xCD, JobLabel); // CALL

    /// <summary>
    /// A raw writer needs the new scene's three bytes from HL in the shadow as well as the registers.
    /// Publish while the LCD is still off.
    /// </summary>
    internal static void EmitActivated(GbBuilder activation, GameBoyFramePlan boundary)
    {
        var shadowed = boundary.PublishesPalette;
        for (var register = 0; register < Writes.Registers; register++)
        {
            if (register != 0)
            {
                activation.IncrementHl();
            }

            activation.Emit(0x7E); // LD A,(HL)
            if (shadowed)
            {
                activation.StoreA((ushort)(Writes.Shadow + register));
            }
            else
            {
                activation.StoreHighRamA((byte)(FirstRegister + register)); // LDH (BGP/OBP0/OBP1),A
            }
        }

        if (shadowed)
        {
            activation.LoadAImmediate(1);
            activation.StoreA(Writes.Dirty);
            EmitJobCall(activation);
        }
    }

    // Keep the raw writer's boot mirror for programs like hardware-board that update single registers.
    // With ROM palettes, seed both destinations directly from the same immediate bytes.
    internal static void EmitBootInitialization(GbBuilder builder, Lowering.GameBoyBackgroundImage image, GameBoyFramePlan frame)
    {
        byte[] colors = [image.Bgp, image.Obp0, image.Obp1];
        for (var register = 0; register < Writes.Registers; register++)
        {
            builder.Emit(0x3E, colors[register]);
            builder.StoreHighRamA((byte)(FirstRegister + register));
            if (frame.PublishesPalette && frame.UsesRomPalette) builder.StoreA((ushort)(Writes.Shadow + register));
        }
        if (!frame.PublishesPalette || frame.UsesRomPalette) return;
        for (var register = 0; register < Writes.Registers; register++)
        {
            builder.LoadHighRamA((byte)(FirstRegister + register));
            builder.StoreA((ushort)(Writes.Shadow + register));
        }
    }
}
