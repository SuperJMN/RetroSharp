namespace RetroSharp.GameBoy;

using RetroSharp.Core;

/// <summary>
/// Game Boy VBlank LY timing bounds and guards shared by every target- and extension-owned VBlank writer
/// (tilemap writes, tile changes, paged sprites, tile animation, and camera edge commits).
/// </summary>
internal static class GameBoyVBlankBudget
{
    internal const int ScanlineTCycles = 456;
    internal const int FirstVBlankLine = 144;
    internal const int LastVBlankLine = 153;

    // LDH A,(LCDC), AND n and a JR Z that falls through; then LDH A,(LY) (counted whole, wherever
    // in it LY is sampled), SUB n, CP n and the JP NC that falls through into the edge.
    internal const int VBlankRoomCheckTCycles = 12 + 8 + 8 + 12 + 8 + 8 + 12;

    // EmitWritesWithRoomToA from its LY read, counted whole, to its end: SUB n, CP n and the taken JR C (28), LD HL,nn,
    // ADD A,L, LD L,A and JR NC or INC H (32), LD A,(HL) and JR (20); then, at most, a drain's take of the writes that
    // fit (LD B,A, LD A,(nn), CP B, JR C or LD A,B, OR A, RET Z, LD C,A, LD A,(nn), SUB C and LD (nn),A) and the
    // LD HL,nn of the first write.
    private const int QueueRoomTakeTCycles = 12 + 28 + 32 + 20 + 88 + 12;

    /// <summary>
    /// The last LY at which an edge of <paramref name="edgeTCycleBound"/> cycles may start and still
    /// finish inside the vertical blank: the read can fall at the end of that line, so only the
    /// whole lines after it count. Below <see cref="FirstVBlankLine"/> the edge never fits.
    /// </summary>
    internal static int LatestSafeEdgeStartLine(int edgeTCycleBound)
    {
        var lines = (edgeTCycleBound + VBlankRoomCheckTCycles + ScanlineTCycles - 1) / ScanlineTCycles;
        return LastVBlankLine - lines;
    }

    // Jumps to `noRoom` unless the LCD is off or LY is a vertical-blank line early enough for the
    // edge to finish before line 0. A visible line (LY < 144) wraps past the threshold after the
    // subtraction. An edge whose bound exceeds the vertical blank could never be admitted safely,
    // so a streamer that grows past it is a compiler defect, not a runtime decision (#1339).
    internal static void EmitRequireVBlankRoom(GbBuilder builder, int edgeTCycleBound, string noRoom)
    {
        var latestStartLine = LatestSafeEdgeStartLine(edgeTCycleBound);
        if (latestStartLine < FirstVBlankLine)
        {
            throw new InternalCompilerError(
                $"A Game Boy column transfer bounded at {edgeTCycleBound} T-cycles does not fit one vertical blank; " +
                "its streamer must be made cheaper before it can commit without writing VRAM while the LCD draws.");
        }

        builder.RequireOneBank("an edge the LY guard admits into the vertical blank");
        var room = builder.CreateLabel("transfer_vblank_room");
        builder.LoadHighRamA(0x40); // LDH A,(LCDC)
        builder.AndImmediate(0x80);
        builder.JumpRelative(0x28, room); // JR Z,room: the LCD is off
        builder.LoadHighRamA(0x44); // LDH A,(LY)
        builder.SubtractAImmediate(FirstVBlankLine);
        builder.CompareImmediate(latestStartLine - FirstVBlankLine + 1);
        builder.JumpAbsolute(0xD2, noRoom); // JP NC,noRoom
        builder.Label(room);
    }

    // Returns from the drain, keeping its queue whole, unless the rest of the vertical blank holds every write the
    // queue's count at countAddress holds (EmitWritesWithRoomToA); INC A, LD B,A, LD A,(nn), CP B and RET NC, then the
    // drain's LD A,(nn), LD C,A and LD HL,nn take less than the take QueueRoomTakeTCycles counts (#1714).
    internal static void EmitRequireRoomForQueue(GbBuilder builder, ushort countAddress, int writeTCycles, int capacity)
    {
        EmitWritesWithRoomToA(builder, setupTCycles: 0, writeTCycles, capacity);
        builder.IncrementA();
        builder.LoadBFromA();
        builder.LoadA(countAddress);
        builder.CompareB();
        builder.Emit(0xD0); // RET NC: more writes than the room
    }

    // The writes the table grants a read of LY on a vertical blank line: the whole lines after it, less the take and the setup.
    internal static int QueueRoomAt(int line, int setupTCycles, int writeTCycles, int capacity) =>
        Math.Clamp((((LastVBlankLine - line) * ScanlineTCycles) - QueueRoomTakeTCycles - setupTCycles) / writeTCycles, 0, capacity);

    internal static void EmitWritesWithRoomToA(GbBuilder builder, int setupTCycles, int writeTCycles, int capacity)
    {
        var on = builder.CreateLabel("queue_room_lcd_off");
        var vblank = builder.CreateLabel("queue_room_vblank");
        var read = builder.CreateLabel("queue_room_read");
        var table = builder.CreateLabel("queue_room_table");
        var done = builder.CreateLabel("queue_room_done");
        const int lines = LastVBlankLine - FirstVBlankLine + 1;
        var room = Enumerable.Range(FirstVBlankLine, lines)
            .Select(line => (byte)QueueRoomAt(line, setupTCycles, writeTCycles, capacity))
            .ToArray();
        builder.RequireOneBank("a queue's writes in the room the vertical blank has left");
        builder.LoadHighRamA(0x44); // LDH A,(LY)
        builder.SubtractAImmediate(FirstVBlankLine);
        builder.CompareImmediate(lines);
        builder.JumpRelative(0x38, vblank); // JR C: a vertical blank line, the usual case
        builder.LoadHighRamA(0x40); // LDH A,(LCDC): a line the picture draws wraps past the table; the LCD off reads LY 0
        builder.AndImmediate(0x80);
        builder.JumpRelative(0x28, on); // JR Z: the LCD is off
        builder.XorA();
        builder.JumpRelative(0x18, done); // JR
        builder.Label(on);
        builder.LoadAImmediate(capacity);
        builder.JumpRelative(0x18, done); // JR
        builder.Label(vblank);
        builder.LoadHl(table);
        builder.Emit(0x85); // ADD A,L
        builder.LoadLFromA();
        builder.JumpRelative(0x30, read); // JR NC
        builder.Emit(0x24); // INC H
        builder.Label(read);
        builder.LoadAFromHl();
        builder.JumpRelative(0x18, done); // JR
        builder.Label(table);
        builder.Emit(room);
        builder.Label(done);
    }
}
