namespace RetroSharp.NES;

using RetroSharp.Core;

/// <summary>
/// Target-owned hardware work for <c>vblank_palette_write(u8 entry, u8 color)</c> on the NES (#3346, #4825): entry 0 to
/// 31 is <c>$3F00 + entry</c> (the entry wraps at 32) and the color a hardware color. The program's 32 palette bytes stay
/// in a RAM shadow, which boot and every scene activation load with what the palette shows, and a call changes. The
/// shadow is uploaded whole, in palette order, so a call that writes a backdrop entry (a multiple of 4) writes its
/// mirror 16 entries away too, which the upload writes after it or before it. The next frame boundary uploads the shadow
/// in its vertical blank when a call changed it; in a program that never
/// waits for a frame, a call that changes it waits for the next vertical blank and uploads it there.
/// </summary>
internal sealed partial class NesSdkOperationLowerer
{
    /// <summary>The colors of the palette, then the byte that marks the shadow changed.</summary>
    internal const int PaletteWriteStateBytes = PaletteColors + 1;

    /// <summary>
    /// A frame boundary's upload of 32 changed colors (<see cref="EmitPaletteUploadJob"/>), from its JSR to its RTS: the
    /// dirty test and clear, the jump, the latch reset and the palette address, the loop (an indexed load that crosses a
    /// page, the store, INX and BNE) and the shown scroll's rewrite, the camera's at most.
    /// </summary>
    internal const long PaletteUploadJobCycles = 6 + 4 + 2 + 2 + 4 + 3 + 4 + 2 + 4 + 2 + 4 + 2 + (PaletteColors * (5 + 4 + 2 + 3)) - 1 + 28 + 6;

    private const int PaletteColors = 32;
    private const string PaletteWriteLabel = "nes_palette_write";
    private const string PaletteWriteJobLabel = "nes_palette_write_job";

    /// <summary>
    /// The shadow of the 32 palette bytes and its dirty byte, which the ROM builder reserves for a program that calls
    /// vblank_palette_write.
    /// </summary>
    internal ushort? PaletteWriteState { get; set; }

    private bool WritesPalette => program.WritesPalette;

    /// <summary>Where boot copies the palette it uploads: the shadow of the written palette.</summary>
    internal IEnumerable<ushort> PaletteCopies => WritesPalette ? [PaletteWriteShadow] : [];

    private ushort PaletteWriteShadow => PaletteWriteState
        ?? throw new InternalCompilerError("The NES palette write shadow was not reserved before emission.");

    private ushort PaletteWriteDirty => checked((ushort)(PaletteWriteShadow + PaletteColors));

    /// <summary>A = the entry, Y = the color: the call's write. Clobbers A and X.</summary>
    internal void EmitPaletteWriteCall()
    {
        if (!WritesPalette)
        {
            throw new InternalCompilerError("A NES vblank_palette_write call was not found before emission.");
        }

        builder.CallSubroutine(PaletteWriteLabel);
    }

    // A raw palette writer keeps partial edits in this shadow across frame waits.
    internal ushort? PaletteShadow => WritesPalette ? PaletteWriteShadow : null;

    private void EmitPaletteWriteJobCall()
    {
        if (frameScheduler.UploadsPalette)
        {
            builder.CallSubroutine(PaletteWriteJobLabel);
        }
    }

    // A = the entry, Y = the color: nothing when the shadow holds it already, else the color to the shadow, and to the
    // backdrop's mirror for an entry that is a multiple of 4; then marked for the next frame boundary, or uploaded in the
    // next vertical blank by a program that never waits for one.
    private void EmitPaletteWriteRoutines()
    {
        if (!WritesPalette)
        {
            return;
        }

        var marked = builder.CreateLabel("nes_palette_write_marked");
        var unchanged = builder.CreateLabel("nes_palette_write_unchanged");
        builder.Label(PaletteWriteLabel);
        builder.AndImmediate(PaletteColors - 1);
        builder.TransferAToX();
        builder.TransferYToA();
        builder.CompareAbsoluteX(PaletteWriteShadow);
        builder.BranchRelative(0xF0, unchanged); // BEQ
        builder.StoreAAbsoluteX(PaletteWriteShadow);
        builder.TransferXToA();
        builder.AndImmediate(0x03);
        builder.BranchRelative(0xD0, marked); // BNE: not a backdrop entry
        builder.TransferXToA();
        builder.XorImmediate(0x10);
        builder.TransferAToX();
        builder.TransferYToA();
        builder.StoreAAbsoluteX(PaletteWriteShadow);
        builder.Label(marked);
        builder.LoadAImmediate(1);
        builder.StoreAAbsolute(PaletteWriteDirty);
        if (!frameScheduler.UsesFrameSignal)
        {
            // No frame boundary will upload it.
            frameScheduler.EmitAwaitVerticalBlank();
            builder.JumpAbsolute(PaletteWriteJobLabel);
        }

        builder.Label(unchanged);
        builder.Return();

        EmitPaletteUploadJob(PaletteWriteJobLabel, "nes_palette_write", PaletteWriteDirty, PaletteWriteShadow);
    }

    // In a vertical blank: the 32 colors at colors, when the dirty byte is set, to the palette, then the shown scroll,
    // which the palette's address overwrote. Its cost is PaletteUploadJobCycles.
    private void EmitPaletteUploadJob(string label, string prefix, ushort dirty, ushort colors)
    {
        var upload = builder.CreateLabel($"{prefix}_upload");
        var loop = builder.CreateLabel($"{prefix}_upload_loop");
        builder.Label(label);
        builder.LoadAAbsolute(dirty);
        builder.BranchRelative(0xD0, upload); // BNE
        builder.Return();
        builder.Label(upload);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(dirty);
        builder.LoadAAbsolute(0x2002); // reset the PPU address latch
        builder.LoadAImmediate(0x3F);
        builder.StoreAAbsolute(0x2006);
        builder.LoadAImmediate(0x00);
        builder.StoreAAbsolute(0x2006);

        // X from $E0 up to its wrap to 0 counts the 32 colors without a compare.
        builder.LoadXImmediate(0x100 - PaletteColors);
        builder.Label(loop);
        builder.LoadAAbsoluteX((ushort)(colors - (0x100 - PaletteColors)));
        builder.StoreAAbsolute(0x2007);
        builder.IncrementX();
        builder.BranchRelative(0xD0, loop); // BNE
        EmitRestoreScrollAfterVideoWrites();
        builder.Return();
    }
}
