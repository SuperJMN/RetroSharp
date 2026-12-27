namespace RetroSharp.GameBoy;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family;

internal sealed partial class GameBoySdkOperationLowerer
{
    internal const string FrameWaitEntryMark = BuildReportMark.FrameWaitEntry;
    internal const string FrameWaitEndMark = BuildReportMark.FrameWaitEnd;

    internal static void MarkFrameWaitEnd(GbBuilder builder, string? published = null) =>
        MarkBoundary(builder, FrameWaitEndMark, published);

    private static void MarkBoundary(GbBuilder builder, string kind, string? label = null)
    {
        label ??= builder.CreateLabel("frame_wait_boundary");
        builder.Mark(kind, label);
        builder.Label(label);
    }

    /// <summary>Library-neutral VBlank hook supplied by machine extensions.</summary>
    internal Action? OnVBlankWork { get; set; }

    /// <summary>The machine extensions have vertical-blank jobs after the tile uploads.</summary>
    internal Func<bool> HasTrailingVBlankJobs { get; set; } = () => false;

    /// <summary>The machine extensions' vertical-blank jobs after the tile uploads, the last of <see cref="EmitVBlankJobs"/>.</summary>
    internal Action? OnTrailingVBlankJobs { get; set; }

    /// <summary>Library-neutral display-hold release hook supplied by machine extensions.</summary>
    internal Func<string, string, bool>? TryEmitDisplayHoldRelease { get; set; }

    internal void EmitWaitFrame() => EmitUnlessDisplayHeld(
        EmitWaitFrameBody,
        framePlan.PendingTransfer is not null || HasTrailingVBlankJobs() ? EmitWhileHeld : null);

    // A wait for the vertical blank, `wait`, that the LCD may skip: a commit holds the LCD off until the program shows
    // its world (#1507). LY then stays 0 and no frame comes, so a wait returns at once instead of polling forever, after
    // `held`; video memory takes writes. A hold the frame wait itself ends, the boot's (#2370) or the palettes' (#4954),
    // turns the LCD on and waits.
    internal void EmitUnlessDisplayHeld(Action wait, Action? held = null)
    {
        if (!program.BackgroundImage.HoldsDisplay && !framePlan.HoldsDisplayForPalettes)
        {
            wait();
            return;
        }

        var lcdOff = builder.CreateLabel("wait_vblank_lcd_off");
        builder.LoadHighRamA(0x40); // LDH A,(LCDC)
        builder.AndImmediate(0x80);
        if (program.BackgroundImage.HoldsBootDisplay || framePlan.HoldsDisplayForPalettes)
        {
            var lcdOn = builder.CreateLabel("wait_vblank_lcd_on");
            builder.JumpAbsolute(0xC2, lcdOn); // JP NZ
            if (TryEmitDisplayHoldRelease?.Invoke(lcdOn, lcdOff) != true)
            {
                throw new InternalCompilerError("Game Boy display-hold release requires a registered machine extension.");
            }
            builder.Label(lcdOn);
        }
        else
        {
            builder.JumpAbsolute(0xCA, lcdOff); // JP Z
        }

        wait();
        if (held is null)
        {
            builder.Label(lcdOff);
            return;
        }

        var done = builder.CreateLabel("wait_vblank_held_done");
        builder.JumpAbsolute(done);
        builder.Label(lcdOff);
        held();
        builder.Label(done);
    }

    private void EmitWaitFrameBody()
    {
        MarkBoundary(builder, FrameWaitEntryMark);
        OnFrameWaitPreparation?.Invoke();
        var wait = builder.CreateLabel("wait_vblank");
        // With transfer preparation between the loops, the picture check and preparation are work.
        // Only the final loop (here or in the transfer) is idle, even if its first read finds line 144.
        GameBoyRomBuilder.EmitWaitForPicture(builder, wait, frameBoundary: framePlan.PendingTransfer is null);
        var published = builder.CreateLabel("frame_wait_published");
        framePlan.PendingTransfer?.Invoke(Context, published);
        GameBoyRomBuilder.EmitWaitForVBlankStart(builder, wait, frameBoundary: true);
        EmitFrameWaitPublication();
        MarkFrameWaitEnd(builder, published);

        framePlan.AfterPublication?.Invoke(Context);
        EmitVBlankJobs();
        OnVBlankWork?.Invoke();
        if (framePlan.CountsSteps)
        {
            builder.LoadA(GameBoyRuntimeMemoryLayout.Runtime.GameplayTickCount);
            builder.Emit(0x3C); // INC A
            builder.StoreA(GameBoyRuntimeMemoryLayout.Runtime.GameplayTickCount);
        }
    }

    internal void EmitFrameWaitPublication()
    {
        GameBoySpritePublication.EmitPublish(builder, framePlan.RetainsSprites, framePlan.PublishesScroll && framePlan.MapPublication is null);
        framePlan.MapPublication?.Invoke(Context);
    }

    // The LCD is off. Video memory is open and there is no frame to count.
    private void EmitWhileHeld()
    {
        framePlan.PendingTransfer?.Invoke(Context, null);
        EmitVBlankJobs();
    }

    // Shared by the wait and any transfer that enters its own blank. Each drain admits itself from LY (ADR 0017).
    internal void EmitVBlankJobs()
    {
        // With no explicit waits the transfer itself owns the boundary. All its publication
        // paths rejoin here, including one that entered an already open vertical blank.
        if (!framePlan.WaitsForFrames)
        {
            MarkFrameWaitEnd(builder);
        }

        if (framePlan.PublishesPalette)
        {
            GameBoyPaletteWrites.EmitJobCall(builder);
        }

        EmitTilemapDrainCall();
        framePlan.CellDrain?.Invoke(Context);
        TileUploads?.EmitDrainCall();
        OnTrailingVBlankJobs?.Invoke();
    }

    private const byte ButtonRow = 0x10;
    private const byte DirectionRow = 0x20;
    private const byte DeselectRows = 0x30;
    private const int SettleReads = 4;

    /// <summary>
    /// pad_read: A = the buttons held now, the buttons' row in the low nibble and the direction pad's in the high one,
    /// which is the portable order. The joypad register P1 selects the buttons' row with bit 4 low and the direction
    /// pad's with bit 5 low and reads the selected row active low in its low nibble; a row is read a few times after its
    /// selection so the lines settle, and the read leaves both rows deselected. Clobbers B.
    /// </summary>
    internal void EmitReadPad()
    {
        EmitReadPadRow(ButtonRow);
        builder.LoadBFromA();
        EmitReadPadRow(DirectionRow);
        builder.SwapA();
        builder.OrAFromB();
        builder.LoadBFromA();
        builder.LoadAImmediate(DeselectRows);
        builder.StoreHighRamA(0x00); // LDH (P1),A
        builder.LoadAFromB();
    }

    // A = the selected row's held buttons, set bits in the low nibble.
    private void EmitReadPadRow(byte row)
    {
        builder.LoadAImmediate(row);
        builder.StoreHighRamA(0x00);
        for (var read = 0; read < SettleReads; read++)
        {
            builder.LoadHighRamA(0x00);
        }

        builder.ComplementA();
        builder.AndImmediate(0x0F);
    }
}
