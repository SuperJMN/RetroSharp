namespace RetroSharp.GameBoy;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Z80Family;
using Writes = GameBoyRuntimeMemoryLayout.PaletteWrites;

/// <summary>
/// Target-owned hardware work for <c>vblank_palette_write(u8 entry, u8 color)</c> on the Game Boy (#3346, #4825): entry
/// 0, 1 and 2 are BGP, OBP0 and OBP1 (entry 3 is dropped, and the entry wraps at 4). A program that waits for frames
/// keeps the three registers in a WRAM shadow, which the next frame wait writes in its vertical blank when a call
/// changed it; boot loads the shadow with what the registers show, and a scene's activation with the scene's colors,
/// which the screen effect's source darkens before a frame wait shows them (#4954). A program that never
/// waits for a frame writes the register at once, which the CPU may do at any time. <c>vblank_palette_read(u8 entry)</c>
/// answers the shadow's byte, or the register's in a program that keeps no shadow, and 0 for entry 3 (#4952).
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
        core.EmitExpressionToA(args[0]);
        core.PushTemporaryAf();
        core.EmitExpressionToA(args[1]);
        builder.LoadBFromA();
        core.PopTemporaryAf();
        builder.JumpAbsolute(0xCD, RoutineLabel); // CALL
    }

    /// <summary>The read, inline: A = the byte entry shows from the next frame boundary. Clobbers HL.</summary>
    internal static void EmitRead(GbBuilder builder, FunctionCall call, Z80FamilyLanguageCompiler core, GameBoyFramePlan boundary)
    {
        SdkCallReader.RequireArity(call, 1);
        if (boundary.WaitsForFrames && !boundary.PublishesPalette)
        {
            throw new InternalCompilerError("A Game Boy vblank_palette_read call was not found before emission.");
        }

        var first = boundary.PublishesPalette ? Writes.Shadow : (ushort)(0xFF00 + FirstRegister);
        var read = builder.CreateLabel("palette_read");
        var done = builder.CreateLabel("palette_read_done");
        core.EmitExpressionToA(call.Parameters.Single());
        builder.AndImmediate(Writes.Registers);
        builder.CompareImmediate(Writes.Registers);
        builder.JumpRelative(0x20, read); // JR NZ
        builder.XorA(); // entry 3
        builder.JumpRelative(0x18, done); // JR
        builder.Label(read);
        builder.AddAImmediate((byte)(first & 0xFF));
        builder.LoadLFromA();
        builder.LoadHImmediate((byte)(first >> 8));
        builder.LoadAFromHl();
        builder.Label(done);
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
    /// A scene's activation, its three palettes at (HL): BGP, OBP0, OBP1 (#4570). A program that keeps the shadow loads
    /// only the shadow, for the frame wait that turns the LCD on to write, which the screen effect's source may darken
    /// first (#4954); one that keeps none writes the registers. Emits to <paramref name="activation"/>, the builder
    /// the activation emits with, which may be one that only measures it.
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
        }
    }

    /// <summary>At boot, after the palette registers: the shadow holds what they show.</summary>
    internal static void EmitBootInitialization(GbBuilder builder)
    {
        for (var register = 0; register < Writes.Registers; register++)
        {
            builder.LoadHighRamA((byte)(FirstRegister + register));
            builder.StoreA((ushort)(Writes.Shadow + register));
        }
    }
}
