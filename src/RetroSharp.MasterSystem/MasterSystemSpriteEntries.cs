namespace RetroSharp.MasterSystem;

using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Z80Family;
using Layout = MasterSystemRuntimeMemoryLayout;

/// <summary>
/// Target-owned hardware work on the sprite attribute table (SAT) of the Master System and Game Gear: the raw
/// <c>sprite_entry_set(u8 index, u8 x, u8 y, u8 tile, u8 attrs)</c> (#3346, #4823), which writes one entry to the
/// shadow SAT (<c>$C100..$C1BF</c>) and hides unused shadow entries at boot/activation with <c>$E0</c>, and the
/// shadow's uploads in VBlank: all 64 entries, or only those up to a count the logical sprites' table keeps.
/// </summary>
internal static class MasterSystemSpriteEntries
{
    internal const string RoutineLabel = "sprite_entry_set";

    /// <summary>The routine each frame wait calls in VBlank to publish the shadow SAT.</summary>
    internal const string FrameEndLabel = "sprite_frame_end";

    // A Y above the visible lines hides a sprite; $D0 would end the list instead.
    internal const byte HiddenY = 0xE0;
    internal const byte EndOfList = 0xD0;

    private const int OutiSteps = 8;
    private const byte VdpData = 0xBE;
    private const byte VdpControl = 0xBF;

    internal static void EmitCall(SmsBuilder builder, FunctionCall call, Z80FamilyLanguageCompiler core, bool isUsed)
    {
        if (!isUsed)
        {
            throw new InternalCompilerError("A Master System sprite_entry_set call was not found before emission.");
        }

        // Hardware SAT has no attributes byte; Z80FamilySpriteEntry still evaluates attrs for side effects into E.
        Z80FamilySpriteEntry.EmitCall(core, builder, call, RoutineLabel);
    }

    // Fixed-bank routine: A = index, B = x, C = y, D = tile (E = attrs, ignored).
    // Writes y to $C100 + index and (x, tile) to $C140 + index * 2; drops index >= 64.
    internal static void EmitRoutine(SmsBuilder builder)
    {
        builder.Label(RoutineLabel);
        builder.CompareImmediate(Layout.Sprites.HardwareSpriteCount);
        builder.Emit(0xD0); // RET NC
        builder.LoadHImmediate(Layout.Sprites.ShadowPage);
        builder.LoadLFromA();
        builder.Emit(0x71); // LD (HL),C: Y
        builder.AddAFromA();
        builder.AddAImmediate(checked((byte)(Layout.Sprites.XPatternTableStart - Layout.Sprites.YTableStart)));
        builder.LoadLFromA();
        builder.Emit(0x70); // LD (HL),B: X
        builder.Emit(0x2C); // INC L
        builder.Emit(0x72); // LD (HL),D: tile
        builder.Emit(0xC9); // RET
    }

    // Initializes shadow SAT Y entries from firstEntry to 63 to HiddenY ($E0) so sparse entries leave unused slots
    // hidden without truncating higher indices with $D0 (and activation preserves HUD sprites in 0..firstEntry-1).
    internal static void EmitHideShadowSprites(SmsBuilder builder, int firstEntry = 0)
    {
        var count = Layout.Sprites.HardwareSpriteCount - firstEntry;
        if (count <= 0)
        {
            return;
        }

        var loop = builder.CreateLabel("sprite_shadow_hide");
        builder.LoadHl(checked((ushort)(Layout.Sprites.YTableStart + firstEntry)));
        builder.Emit(0x06, checked((byte)count)); // LD B,count
        builder.LoadAImmediate(HiddenY);
        builder.Label(loop);
        builder.StoreHlA();
        builder.Emit(0x2C); // INC L
        builder.DecrementBJumpIfNotZero(loop);
    }

    // Standalone VBlank SAT upload routine for programs that write entries with sprite_entry_set without logical sprites.
    internal static void EmitFullSpriteTableUploadRoutine(SmsBuilder builder)
    {
        builder.Label(FrameEndLabel);
        EmitFullSpriteTableUpload(builder);
        builder.Emit(0xC9); // RET
    }

    // Uploads all 64 Y bytes ($C100 -> $3F00) and all 128 X/pattern bytes ($C140 -> $3F80) in runs of eight OUTI,
    // without writing $D0 at Cursor so raw sprite_entry_set entries at arbitrary indices remain visible.
    internal static void EmitFullSpriteTableUpload(SmsBuilder builder)
    {
        builder.Emit(0x06, Layout.Sprites.HardwareSpriteCount); // LD B,64
        EmitVramWriteAddress(builder, MasterSystemVram.SpriteAttributeTable);
        builder.LoadHl(Layout.Sprites.YTableStart);
        builder.Emit(0x0E, VdpData); // LD C,data port
        EmitOutiRuns(builder, $"{FrameEndLabel}_y");
        builder.Emit(0x06, Layout.Sprites.HardwareSpriteCount * 2); // LD B,128
        EmitVramWriteAddress(builder, MasterSystemVram.SpriteAttributeTable + 0x80);
        builder.LoadHl(Layout.Sprites.XPatternTableStart);
        EmitOutiRuns(builder, $"{FrameEndLabel}_x_pattern");
    }

    // Uploads the entries up to the count at countAddress: the HUD's and those the draws took since the last frame
    // end. The VDP reads the sprites up to the end of the list, so the Y bytes go to $3F00 with that end after them,
    // unless the table is full, and the X and tile pairs to $3F80. Each copy goes in whole runs of eight OUTI, 16
    // T-states a byte where OTIR takes 21 (#1165), so it may write up to seven bytes past the end of the list, which
    // the VDP does not read; entries past them are never uploaded, so nothing has to hide them.
    internal static void EmitSpriteTableUpload(SmsBuilder builder, ushort countAddress)
    {
        var full = $"{FrameEndLabel}_full";
        var none = $"{FrameEndLabel}_none";
        builder.LoadA(countAddress);
        builder.LoadLFromA();
        builder.LoadHImmediate(Layout.Sprites.ShadowPage); // the Y table starts the page
        builder.CompareImmediate(Layout.Sprites.HardwareSpriteCount);
        builder.JumpRelative(0x30, full); // JR NC: every sprite is taken
        builder.Emit(0x36, EndOfList);    // LD (HL),$D0
        builder.Emit(0x3C);               // INC A
        builder.Label(full);
        EmitWholeRunsToB(builder);
        EmitVramWriteAddress(builder, MasterSystemVram.SpriteAttributeTable);
        builder.LoadHl(Layout.Sprites.YTableStart);
        builder.Emit(0x0E, VdpData);      // LD C,data port
        EmitOutiRuns(builder, $"{FrameEndLabel}_y");
        builder.LoadA(countAddress);
        builder.AddAFromA();
        builder.JumpRelative(0x28, none); // JR Z: no entry
        EmitWholeRunsToB(builder);
        EmitVramWriteAddress(builder, MasterSystemVram.SpriteAttributeTable + 0x80);
        builder.LoadHl(Layout.Sprites.XPatternTableStart);
        EmitOutiRuns(builder, $"{FrameEndLabel}_x_pattern");
        builder.Label(none);
    }

    // A = a count of bytes, from 1 to a multiple of eight the table holds: B = the bytes of the whole runs that hold them.
    private static void EmitWholeRunsToB(SmsBuilder builder)
    {
        builder.AddAImmediate(OutiSteps - 1);
        builder.AndImmediate(~(OutiSteps - 1) & 0xFF);
        builder.LoadBFromA();
    }

    // OUTI B times from HL to port C, B a multiple of eight from 8: OUTI leaves Z set at the end of the run that
    // empties B.
    private static void EmitOutiRuns(SmsBuilder builder, string loop)
    {
        builder.Label(loop);
        for (var step = 0; step < OutiSteps; step++)
        {
            builder.Emit(0xED, 0xA3); // OUTI
        }

        builder.JumpAbsolute(0xC2, loop); // JP NZ
    }

    private static void EmitVramWriteAddress(SmsBuilder builder, int address)
    {
        builder.LoadAImmediate(address & 0xFF);
        builder.Emit(0xD3, VdpControl);
        builder.LoadAImmediate(0x40 | (address >> 8));
        builder.Emit(0xD3, VdpControl);
    }
}
