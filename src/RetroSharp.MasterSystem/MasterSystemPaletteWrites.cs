namespace RetroSharp.MasterSystem;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Z80Family;
using RetroSharp.Z80Family.Lowering;
using Ram = MasterSystemRuntimeMemoryLayout;

/// <summary>
/// Target-owned hardware work for <c>vblank_palette_write(u8 entry, u8 color)</c> on the Master System and the Game Gear
/// (#3346, #4825): the entry is a CRAM byte, 32 on the Master System and 64 on the Game Gear, where an entry's two bytes
/// are two entries of the call, and it wraps at their count. The CRAM bytes stay in a RAM shadow, which boot and every
/// bulk transfers load with what CRAM holds, and a call changes. The next frame wait writes the whole shadow to CRAM
/// in its vertical blank when a call changed it, in order, so the Game Gear's latch of an entry's two bytes holds; in a
/// program that never waits for a frame, the call waits for the next frame interrupt and writes it there.
/// <c>vblank_palette_read(u8 entry)</c> answers the shadow's byte, the entry wrapping as the write's (#4952): CRAM itself
/// cannot be read.
/// </summary>
internal sealed class MasterSystemPaletteWrites
{
    // The owner the build report names for the RAM the target reserves for its own hardware work.
    internal const string Library = "RetroSharp.MasterSystem";

    private const string RoutineLabel = "palette_write";
    private const string JobLabel = "palette_write_job";
    private const byte VdpData = 0xBE;

    private readonly SmsBuilder builder;
    private readonly bool waitsForFrames;
    private readonly ushort shadow;

    internal MasterSystemPaletteWrites(SmsBuilder builder, MasterSystemProfile profile, bool used, bool waitsForFrames, IZ80FamilyRamAllocator ram)
    {
        this.builder = builder;
        this.waitsForFrames = waitsForFrames;
        BytesPerColor = profile.CramBytesPerColor;
        ColorBytes = MasterSystemVram.CramEntries * BytesPerColor;
        IsUsed = used;
        if (IsUsed)
        {
            shadow = ram.Allocate("palette writes", ColorBytes + 1).Start;
        }
    }

    /// <summary>The program calls vblank_palette_write or vblank_palette_read.</summary>
    internal bool IsUsed { get; }

    // The CRAM bytes, the shadow's length.
    private int ColorBytes { get; }

    // The CRAM bytes of an entry: 1 on the Master System, 2 on the Game Gear.
    private int BytesPerColor { get; }

    private ushort Dirty => checked((ushort)(shadow + ColorBytes));

    /// <summary>The call: the entry, then the color, evaluated left to right; the routine takes A = entry, B = color.</summary>
    internal void EmitCall(FunctionCall call, Z80FamilyLanguageCompiler core)
    {
        SdkCallReader.RequireArity(call, 2);
        if (!IsUsed)
        {
            throw new InternalCompilerError("A Master System vblank_palette_write call was not found before emission.");
        }

        var args = call.Parameters.ToArray();
        core.EmitExpressionToA(args[0]);
        core.PushTemporaryAf();
        core.EmitExpressionToA(args[1]);
        builder.LoadBFromA();
        core.PopTemporaryAf();
        builder.JumpAbsolute(0xCD, RoutineLabel); // CALL
    }

    /// <summary>The read, inline: A = the shadow's byte of the entry. Clobbers DE and HL.</summary>
    internal void EmitRead(FunctionCall call, Z80FamilyLanguageCompiler core)
    {
        SdkCallReader.RequireArity(call, 1);
        if (!IsUsed)
        {
            throw new InternalCompilerError("A Master System vblank_palette_read call was not found before emission.");
        }

        core.EmitExpressionToA(call.Parameters.Single());
        builder.AndImmediate(ColorBytes - 1);
        builder.LoadEFromA();
        builder.Emit(0x16, 0x00); // LD D,0
        builder.LoadHl(shadow);
        builder.AddHlDe();
        builder.LoadAFromHl();
    }

    /// <summary>In the frame wait's vertical blank, with interrupts off: the shadow, when a call changed it.</summary>
    internal void EmitFrameWork()
    {
        if (IsUsed && waitsForFrames)
        {
            builder.JumpAbsolute(0xCD, JobLabel); // CALL
        }
    }

    /// <summary>
    /// At boot, after the CRAM upload: the shadow holds what CRAM does, white everywhere, as boot clears CRAM, in the bytes
    /// a read answers (%00111111, or $FF then $0F on the Game Gear), and the static colors from <paramref name="cramLabel"/>
    /// over them.
    /// </summary>
    internal void EmitBootInitialization(string? cramLabel, int cramBytes)
    {
        if (!IsUsed)
        {
            return;
        }

        builder.LoadAImmediate(BytesPerColor == 1 ? 0x3F : 0xFF);
        builder.StoreA(shadow);
        if (BytesPerColor == 2)
        {
            builder.LoadAImmediate(0x0F);
            builder.StoreA((ushort)(shadow + 1));
        }

        builder.LoadHl(shadow);
        builder.LoadDe((ushort)(shadow + BytesPerColor));
        builder.LoadBc((ushort)(ColorBytes - BytesPerColor));
        builder.Emit(0xED, 0xB0); // LDIR: each entry's white over the next
        if (cramLabel is not null)
        {
            builder.Emit(0x21); // LD HL,nn
            builder.EmitLabelLowByte(cramLabel);
            builder.EmitLabelHighByte(cramLabel);
            builder.LoadDe(shadow);
            builder.LoadBc((ushort)cramBytes);
            builder.Emit(0xED, 0xB0); // LDIR
        }
    }

    /// <summary>
    /// With interrupts and display off, copy the CRAM transfer at HL (bank, source, length and
    /// control word) to the shadow. Clobbers every register and restores the program's bank in slot 2.
    /// </summary>
    internal void EmitLoadPaletteShadow()
    {
        var none = builder.CreateLabel("activated_colors_none");
        builder.LoadAFromHl();
        builder.StoreA(MasterSystemSegaMapperBanking.Slot2Register);
        builder.IncrementHl();
        builder.Emit(0x5E); // LD E,(HL)
        builder.IncrementHl();
        builder.Emit(0x56); // LD D,(HL)
        builder.IncrementHl();
        builder.Emit(0x4E); // LD C,(HL)
        builder.IncrementHl();
        builder.Emit(0x46); // LD B,(HL)
        builder.LoadAFromB();
        builder.Emit(0xB1); // OR C: LDIR copies 64 KiB for a length of 0
        builder.JumpRelative(0x28, none); // JR Z
        builder.Emit(0xEB); // EX DE,HL
        builder.LoadDe(shadow);
        builder.Emit(0xED, 0xB0); // LDIR
        builder.Label(none);
        MasterSystemDataPlacement.EmitRestoreFlowBank(builder);
    }

    /// <summary>The routines, in the fixed region.</summary>
    internal void EmitRoutines()
    {
        if (!IsUsed)
        {
            return;
        }

        // A = the entry, B = the color: the color to the shadow, which is marked for the next frame wait, or written in
        // the next frame interrupt by a program that never waits for one.
        builder.Label(RoutineLabel);
        builder.AndImmediate(ColorBytes - 1);
        builder.LoadEFromA();
        builder.Emit(0x16, 0x00); // LD D,0
        builder.LoadHl(shadow);
        builder.AddHlDe();
        builder.LoadAFromB();
        builder.StoreHlA();
        builder.LoadAImmediate(1);
        builder.StoreA(Dirty);
        if (waitsForFrames)
        {
            builder.Emit(0xC9); // RET
        }
        else
        {
            builder.XorA();
            builder.StoreA(Ram.Interrupts.FramePending);
            MasterSystemRomBuilder.EmitAwaitFrameInterrupt(builder);
            builder.JumpAbsolute(0xCD, JobLabel); // CALL
            builder.Emit(0xFB); // EI
            builder.Emit(0xC9); // RET
        }

        // The upload, with interrupts off: the frame interrupt's status read would break the control port's pair.
        builder.Label(JobLabel);
        builder.LoadA(Dirty);
        builder.Emit(0xB7); // OR A
        builder.Emit(0xC8); // RET Z
        builder.XorA();
        builder.StoreA(Dirty);
        MasterSystemRomBuilder.EmitControlWord(builder, 0xC000);
        builder.LoadHl(shadow);
        builder.Emit(0x06, (byte)ColorBytes); // LD B,n
        builder.Emit(0x0E, VdpData); // LD C,$BE
        builder.Emit(0xED, 0xB3); // OTIR
        builder.Emit(0xC9); // RET
    }
}
