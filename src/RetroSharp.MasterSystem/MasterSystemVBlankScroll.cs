namespace RetroSharp.MasterSystem;

using RetroSharp.Core;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family;
using RetroSharp.Z80Family.Lowering;
using Layout = MasterSystemRuntimeMemoryLayout;

/// <summary>
/// Target-owned hardware work for <c>vblank_scroll_set(u8 x, u8 y)</c> on the Master System and Game Gear
/// (#1183, #3346, #4818): computes VDP scroll registers 8 and 9 and keeps them in RAM so every frame wait writes them
/// first thing in VBlank alongside the sprites (or writes them directly under DI/EI in a program that never waits).
/// An extension that shows the screen in bands, each with a value of register 8, asks for the splits between them
/// (<see cref="MasterSystemMachineExtension.ScrollSplits"/>), and the interrupt then writes the register at their lines.
/// </summary>
internal sealed class MasterSystemVBlankScroll(
    SmsBuilder builder,
    MasterSystemProfile profile,
    bool waitsForFrames,
    bool setsScroll,
    bool usesShadow,
    int splits,
    IZ80FamilyRamAllocator ram,
    Action<string> emitScrollOverride)
{
    private const string StartLabel = "scroll_splits_start";
    private const string SplitLabel = "scroll_split";
    private const string ShowLabel = "scroll_splits_show";

    // A register 10 that no line reaches: the vertical blank loads the counter again first.
    private const byte NoLine = 0xFF;

    private readonly SplitsBlock? schedule = splits == 0 ? null : ram.Reserve(fields => new SplitsBlock(fields, splits));

    /// <summary>Whether register 8 may change between two lines of the screen, which takes the line interrupt.</summary>
    internal bool HasSplits => schedule is not null;

    private SplitsBlock Splits => schedule.Required();

    /// <summary>Whether the program waits for frames and calls vblank_scroll_set, keeping the scroll in RAM.</summary>
    internal bool IsUsed => waitsForFrames && setsScroll;

    /// <summary>
    /// Whether the commits write the shadow to the scroll registers: vblank_scroll_set keeps its scroll there, or the
    /// extension does (#1566), in a program with or without frame waits (#2158). Both share it, and the last of them
    /// before a commit wins.
    /// </summary>
    internal bool WritesShadow => IsUsed || usesShadow;

    // Register 8 shifts the background right, so it takes the screen's corner less x; register 9
    // scrolls the 224-line name table up from the corner's line, by y. The Game Gear's corner is its
    // LCD window's (ADR 0013).
    internal void EmitSet(FunctionCall call, Z80FamilyLanguageCompiler core)
    {
        SdkCallReader.RequireArity(call, 2);
        if (waitsForFrames && !IsUsed)
        {
            throw new InternalCompilerError("Master System vblank_scroll_set was not found before emission.");
        }

        var args = call.Parameters.ToArray();
        if (!IsUsed)
        {
            EmitSetAtOnce(args, core);
            return;
        }

        core.LoadByteArgument(args[0]);
        core.PushTemporaryAf();
        core.LoadByteArgument(args[1]);
        EmitRegister9FromY();
        builder.StoreA(Layout.VBlankScroll.Register9);
        core.PopTemporaryAf();
        EmitRegister8FromX();
        builder.StoreA(Layout.VBlankScroll.Register8);
        if (HasSplits)
        {
            EmitStartSplits();
        }
    }

    /// <summary>Starts the shadow at the scroll boot gives the registers, the background's pixel (0, 0) at the corner.</summary>
    internal void EmitBootInitialization()
    {
        if (!WritesShadow)
        {
            return;
        }

        builder.LoadAImmediate(profile.WindowX);
        builder.StoreA(Layout.VBlankScroll.Register8);
        if (HasSplits)
        {
            EmitStartSplits();
            EmitShowSplits();
        }

        builder.LoadAImmediate(MasterSystemRomBuilder.WindowScrollY(profile));
        builder.StoreA(Layout.VBlankScroll.Register9);
    }

    /// <summary>
    /// The commit's write of the registers, at a frame wait or a scroll-only wait, with
    /// interrupts off: the frame interrupt's status read would break a control-port pair. An extension that shows another
    /// scroll writes it in place of the shadow's, which stays (<see cref="MasterSystemMachineExtension.EmitFrameScrollOverride"/>).
    /// </summary>
    internal void EmitFrameWork()
    {
        if (!WritesShadow)
        {
            return;
        }

        var done = builder.CreateLabel("scroll_written");
        emitScrollOverride(done);
        if (HasSplits)
        {
            EmitShowSplits();
        }
        else
        {
            builder.LoadA(Layout.VBlankScroll.Register8);
            MasterSystemRomBuilder.EmitRegisterFromA(builder, 8);
        }

        builder.LoadA(Layout.VBlankScroll.Register9);
        MasterSystemRomBuilder.EmitRegisterFromA(builder, 9);
        builder.Label(done);
    }

    /// <summary>A = register 8 for the whole next frame, until <see cref="EmitSplit"/> changes it at a line. Keeps BC and DE.</summary>
    internal void EmitStartSplits()
    {
        builder.LoadHl(Splits.Staged);
        builder.JumpAbsolute(0xCD, StartLabel); // CALL
    }

    /// <summary>
    /// A = register 8 from scanline C of the next frame on, C from 1 and at least two lines after the split before it,
    /// which was <see cref="EmitStartSplits"/>'s or this one's. Keeps DE.
    /// </summary>
    internal void EmitSplit() => builder.JumpAbsolute(0xCD, SplitLabel); // CALL

    /// <summary>With interrupts off, in the vertical blank or with the display off: shows the staged splits.</summary>
    internal void EmitShowSplits() => builder.JumpAbsolute(0xCD, ShowLabel); // CALL

    /// <summary>As <see cref="EmitShowSplits"/>, with one value of register 8 for the whole screen; the staged splits stay.</summary>
    internal void EmitShowUnsplit(byte register8)
    {
        builder.LoadAImmediate(register8);
        builder.LoadHl(Splits.Shown);
        builder.JumpAbsolute(0xCD, StartLabel); // CALL
        builder.LoadAImmediate(register8);
        MasterSystemRomBuilder.EmitRegisterFromA(builder, 8);
    }

    /// <summary>
    /// The interrupt's work with AF and HL kept: the status read tells the frame interrupt, which also starts the shown
    /// splits again, so a game that misses a frame shows a whole one, from a line's, which goes on with them. Each writes
    /// one entry, register 8 within the line the VDP raised it on, after that line took its own, so the next line is the
    /// first to show it.
    /// </summary>
    internal void EmitInterrupt()
    {
        var line = builder.CreateLabel("scroll_interrupt_line");
        var write = builder.CreateLabel("scroll_interrupt_write");
        builder.Emit(0xDB, MasterSystemRomBuilder.VdpControl); // IN A,($BF): acknowledges both interrupts
        builder.Emit(0x17); // RLA: carry for the frame's
        builder.JumpRelative(0x30, line); // JR NC
        builder.LoadAImmediate(1);
        builder.StoreA(Layout.Interrupts.FramePending);
        builder.LoadHl(Splits.Shown);
        builder.JumpRelative(0x18, write); // JR
        builder.Label(line);
        builder.LoadHlAbsolute(Splits.Next);
        builder.Label(write);
        foreach (var register in new[] { 8, 10 })
        {
            builder.LoadAFromHl();
            MasterSystemRomBuilder.EmitRegisterFromA(builder, register);
            builder.IncrementHl();
        }

        builder.StoreHlAbsolute(Splits.Next);
    }

    internal void EmitRoutines()
    {
        if (!HasSplits)
        {
            return;
        }

        // HL = a schedule: A through the frame. Its first entry goes out in the vertical blank and asks for an interrupt on
        // each of lines 0 and 1, which no split needs yet, and those ask for no other.
        builder.Label(StartLabel);
        foreach (var lines in new byte[] { 0, NoLine, NoLine })
        {
            builder.StoreHlA();
            builder.IncrementHl();
            builder.Emit(0x36, lines); // LD (HL),n
            builder.IncrementHl();
        }

        builder.StoreHlAbsolute(Splits.End);
        builder.LoadAImmediate(1);
        builder.StoreA(Splits.LastLine);
        builder.Emit(0xC9); // RET

        // The interrupt of line n serves line n + 1. The VDP loads its counter with register 10 as it raises one, so the
        // entry two before this one says how many lines lie between the one before and this.
        var free = builder.CreateLabel("scroll_split_free");
        builder.Label(SplitLabel);
        builder.LoadBFromA();
        builder.Emit(0x79); // LD A,C
        builder.DecrementA();
        builder.CompareImmediate(2);
        builder.JumpRelative(0x30, free); // JR NC
        builder.Emit(0xB7); // OR A: lines 0 and 1 have an interrupt already
        builder.LoadAFromB();
        builder.StoreA((ushort)(Splits.Staged + (2 * SplitsBlock.EntryBytes)));
        builder.Emit(0xC0); // RET NZ
        builder.StoreA((ushort)(Splits.Staged + SplitsBlock.EntryBytes));
        builder.Emit(0xC9); // RET
        builder.Label(free);
        builder.LoadHl(Splits.LastLine);
        builder.Emit(0x4E); // LD C,(HL)
        builder.StoreHlA();
        builder.Emit(0x91); // SUB C
        builder.DecrementA();
        builder.LoadHlAbsolute(Splits.End);
        builder.Emit(0x2B, 0x2B, 0x2B); // DEC HL: the lines of the entry two before
        builder.StoreHlA();
        builder.IncrementHl();
        builder.IncrementHl();
        builder.IncrementHl();
        builder.Emit(0x70); // LD (HL),B
        builder.IncrementHl();
        builder.Emit(0x36, NoLine); // LD (HL),n
        builder.IncrementHl();
        builder.StoreHlAbsolute(Splits.End);
        builder.Emit(0xC9); // RET

        builder.Label(ShowLabel);
        builder.LoadHl(Splits.Staged);
        builder.LoadDe(Splits.Shown);
        builder.Emit(0x01, (byte)SplitsBlock.ScheduleBytes(splits), 0); // LD BC,nn
        builder.Emit(0xED, 0xB0); // LDIR
        builder.LoadA(Splits.Shown);
        MasterSystemRomBuilder.EmitRegisterFromA(builder, 8);
        builder.Emit(0xC9); // RET
    }

    /// <summary>The RAM of the schedules for <paramref name="splits"/> lines; none for a program without.</summary>
    internal static int SplitBytes(int splits)
    {
        var fields = new RamBlockFields(SplitsBlock.Name);
        _ = splits == 0 ? null : new SplitsBlock(fields, splits);
        return fields.Bytes;
    }

    /// <summary>
    /// The values of register 8 down the screen, each with the register 10 that goes out with it: as the program stages
    /// them, and as the last frame wait left them for the interrupt; then where the next entry goes, the line of the last,
    /// and the entry the next interrupt writes.
    /// </summary>
    private sealed class SplitsBlock(RamBlockFields fields, int splits) : RamBlock(fields), IRamBlock
    {
        internal const int EntryBytes = 2;

        public static string Name => "scroll splits";

        internal RamField Staged { get; } = fields.Field(ScheduleBytes(splits));

        internal RamField Shown { get; } = fields.Field(ScheduleBytes(splits));

        internal RamField End { get; } = fields.Field(2);

        internal RamField LastLine { get; } = fields.Field(1);

        internal RamField Next { get; } = fields.Field(2);

        // The vertical blank's and those of lines 0 and 1 come first.
        internal static int ScheduleBytes(int splits) => (3 + splits) * EntryBytes;
    }

    // Without a frame wait both arguments are evaluated left-to-right first; the control-port pairs then run with
    // interrupts off.
    private void EmitSetAtOnce(ExpressionSyntax[] args, Z80FamilyLanguageCompiler core)
    {
        core.LoadByteArgument(args[0]);
        core.PushTemporaryAf();
        core.LoadByteArgument(args[1]);
        builder.Emit(0xF3); // DI
        EmitRegister9FromY();
        MasterSystemRomBuilder.EmitRegisterFromA(builder, 9);
        core.PopTemporaryAf();
        EmitRegister8FromX();
        MasterSystemRomBuilder.EmitRegisterFromA(builder, 8);
        builder.Emit(0xFB); // EI
    }

    private void EmitRegister8FromX()
    {
        builder.Emit(0xED, 0x44); // NEG
        if (profile.WindowX != 0)
        {
            builder.AddAImmediate(profile.WindowX);
        }
    }

    private void EmitRegister9FromY()
    {
        var corner = MasterSystemRomBuilder.WindowScrollY(profile);
        var wrapped = builder.CreateLabel("vblank_scroll_wrapped");
        var lines = MasterSystemVram.NameTableRows * 8;
        if (corner != 0)
        {
            var below = builder.CreateLabel("vblank_scroll_below_256");
            builder.AddAImmediate(corner);
            builder.JumpRelative(0x30, below); // JR NC
            builder.AddAImmediate(256 - lines); // past 256 is past 224 by 32 more
            builder.Label(below);
        }

        builder.CompareImmediate(lines);
        builder.JumpRelative(0x38, wrapped); // JR C: within the 224 lines
        builder.SubtractAImmediate(lines);
        builder.Label(wrapped);
    }
}
