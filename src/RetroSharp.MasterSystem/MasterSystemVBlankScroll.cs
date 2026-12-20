namespace RetroSharp.MasterSystem;

using RetroSharp.Core;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Parser;
using RetroSharp.Z80Family;
using Layout = MasterSystemRuntimeMemoryLayout;

/// <summary>
/// Target-owned hardware work for <c>vblank_scroll_set(u8 x, u8 y)</c> on the Master System and Game Gear
/// (#1183, #3346, #4818): computes VDP scroll registers 8 and 9 and keeps them in RAM so every frame wait writes them
/// first thing in VBlank alongside the sprites (or writes them directly under DI/EI in a program that never waits).
/// </summary>
internal sealed class MasterSystemVBlankScroll(
    SmsBuilder builder,
    MasterSystemProfile profile,
    bool waitsForFrames,
    bool setsScroll,
    bool usesShadow,
    Action<string> emitScrollOverride)
{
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

        core.EmitExpressionToA(args[0]);
        core.PushTemporaryAf();
        core.EmitExpressionToA(args[1]);
        EmitRegister9FromY();
        builder.StoreA(Layout.VBlankScroll.Register9);
        core.PopTemporaryAf();
        EmitRegister8FromX();
        builder.StoreA(Layout.VBlankScroll.Register8);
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
        builder.LoadA(Layout.VBlankScroll.Register8);
        MasterSystemRomBuilder.EmitRegisterFromA(builder, 8);
        builder.LoadA(Layout.VBlankScroll.Register9);
        MasterSystemRomBuilder.EmitRegisterFromA(builder, 9);
        builder.Label(done);
    }

    // Without a frame wait both arguments are evaluated left-to-right first; the control-port pairs then run with
    // interrupts off.
    private void EmitSetAtOnce(ExpressionSyntax[] args, Z80FamilyLanguageCompiler core)
    {
        core.EmitExpressionToA(args[0]);
        core.PushTemporaryAf();
        core.EmitExpressionToA(args[1]);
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
