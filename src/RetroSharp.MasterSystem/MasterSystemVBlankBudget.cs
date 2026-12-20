namespace RetroSharp.MasterSystem;

using Layout = MasterSystemRuntimeMemoryLayout;

/// <summary>
/// The VDP allows two transfers of about 20 lines each beside fixed work (#1514).
/// Count mandatory transfers first, then admit optional writes while slots remain.
/// </summary>
internal static class MasterSystemVBlankBudget
{
    internal const int Jobs = 2;

    internal static void EmitOpen(SmsBuilder builder, IReadOnlyList<ushort> flags)
    {
        builder.Emit(0x0E, 0); // LD C,0
        foreach (var flag in flags)
        {
            EmitCountPending(builder, flag);
        }

        builder.LoadAFromC();
        builder.StoreA(Layout.VBlank.Jobs);
    }

    /// <summary>With the display off, where the writes owe the vertical blank nothing: every job is free. Clobbers A.</summary>
    internal static void EmitFree(SmsBuilder builder)
    {
        builder.XorA();
        builder.StoreA(Layout.VBlank.Jobs);
    }

    /// <summary>A job that can wait: returns when the blank has none left, else takes one. Clobbers A and HL.</summary>
    internal static void EmitTakeOrReturn(SmsBuilder builder)
    {
        builder.LoadHl(Layout.VBlank.Jobs);
        builder.Emit(0x7E);           // LD A,(HL)
        builder.CompareImmediate(Jobs);
        builder.Emit(0xD0);           // RET NC: no job left
        builder.Emit(0x34);           // INC (HL)
    }

    private static void EmitCountPending(SmsBuilder builder, ushort pending)
    {
        var none = builder.CreateLabel("vblank_no_edge");
        builder.LoadA(pending);
        builder.Emit(0xB7);                // OR A
        builder.JumpRelative(0x28, none);  // JR Z
        builder.Emit(0x0C);                // INC C
        builder.Label(none);
    }
}
