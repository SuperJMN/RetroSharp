namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// The queue of tilemap writes that redraw the collected and changed cells the tilemap holds, and the enqueue that
/// hands each write to an edge list or to the queue, emitted once for the family (ADR 0016 D3.2). A write first joins
/// the list of each queued edge that holds its cell: the row's that waits for the cell's row, and the column's that
/// waits for its column when that column holds the cell's row, both when both wait. An edge that waits for its commit
/// writes its cells over whatever the tilemap shows, so its list takes the write whatever the camera's cursors say. A
/// write no list takes joins the queue when the tilemap holds its cell, else it is dropped, as its edge is streamed in
/// with it. The next vertical blank with room for the queue writes every write that still holds its place: a write
/// whose place the camera has since scrolled off is dropped, as its edge is streamed again, collected and changed cells
/// and all: by the drain, from the entry's stamps, or, on a target whose entries carry none, by the camera route that
/// writes the place again, which first takes its writes out of the queue (<see cref="EmitDropRoutine"/>). A collect or a change that finds no room for its redraws in the queue leaves its cell for a later call, and
/// a world activation empties the queue. Which writes the drain drops is the plan's rule of each streamed axis
/// (<see cref="WorldCollectiblePlan.ColumnStaleness"/>, <see cref="WorldCollectiblePlan.RowStaleness"/>, ADR 0016
/// D2.2); the target answers where the queue lives, whether and where its tilemap holds a cell, how an entry is
/// stamped and where its stamps lie, and when the blank has room through <see cref="IZ80FamilyRedrawQueuePrimitives"/>.
/// </summary>
public sealed class Z80FamilyRedrawQueue(IZ80FamilyRedrawQueuePrimitives target, WorldCollectiblePlan plan)
{
    /// <summary>
    /// HL = a cell's local 8x8 column, E = its local 8x8 row, C = its tile: the write that redraws it joins the edge
    /// lists that wait for it, else the queue when the tilemap holds the cell. The caller found room in the queue.
    /// </summary>
    public const string EnqueueLabel = "collect_enqueue";

    /// <summary>
    /// HL = a tilemap place, C = a tile: the write joins the queue, which the caller found room in. May clobber A, B, DE
    /// and HL; keeps C.
    /// </summary>
    public const string AppendLabel = "collect_enqueue_queue";

    /// <summary>In the vertical blank: the queue's writes go to the tilemap when the blank has room for them.</summary>
    public const string DrainLabel = "collect_drain";

    private const string DropLabel = "collect_drop";

    private IZ80FamilyCodeBuilder Builder => target.Builder;

    private Z80FamilyRedrawQueueLayout Queue => target.Queue;

    /// <summary>
    /// A world activation, and boot, empty the queue and the change list at <paramref name="changes"/>, and put back
    /// every collectible of <paramref name="collectibles"/>; none for a program that changes or collects nothing.
    /// </summary>
    public static void EmitClear(IZ80FamilyCodeBuilder builder, Z80FamilyRedrawQueueLayout queue, ushort? changes, Z80FamilyCollectibleLayout? collectibles)
    {
        builder.XorA();
        builder.StoreA(queue.Count);
        if (changes is { } count)
        {
            builder.StoreA(count);
        }

        if (collectibles is { } layout)
        {
            var loop = builder.CreateLabel("collect_clear_loop");
            builder.LoadHl(layout.Bits);
            builder.Emit(0x06, checked((byte)layout.BitBytes)); // LD B,n
            builder.Label(loop);
            builder.StoreAToHlIncrement();
            builder.DecrementBJumpIfNotZero(loop);
        }
    }

    /// <summary>The frame's call of <see cref="DrainLabel"/>, where the target's frame work drains the queue.</summary>
    public static void EmitDrainCall(IZ80FamilyCodeBuilder builder) => builder.JumpAbsolute(0xCD, DrainLabel); // CALL

    /// <summary>A camera route's call of the drop routine (<see cref="EmitDropRoutine"/>), its mask and value stored.</summary>
    public static void EmitDropCall(IZ80FamilyCodeBuilder builder) => builder.JumpAbsolute(0xCD, DropLabel); // CALL

    /// <summary>
    /// For a target whose camera routes take out of the queue the writes of the tilemap places they write again, with
    /// each cell's current tile, instead of the drain testing stamps (#3389): each queued write whose place word AND the
    /// word at <paramref name="mask"/> equals the word at <paramref name="value"/> leaves the queue, and the others keep
    /// their order. Touches only work RAM; clobbers A, BC, DE and HL.
    /// </summary>
    public void EmitDropRoutine(ushort mask, ushort value)
    {
        var builder = Builder;
        var loop = builder.CreateLabel("collect_drop_loop");
        var keep = builder.CreateLabel("collect_drop_keep");
        var next = builder.CreateLabel("collect_drop_next");
        builder.Label(DropLabel);
        builder.LoadA(Queue.Count);
        builder.Emit(0xB7); // OR A
        builder.Emit(0xC8); // RET Z
        builder.LoadBFromA(); // the writes to read
        builder.Emit(0x0E, 0x00); // LD C,0: the writes kept
        builder.LoadHl(Queue.Entries); // the write read
        builder.LoadDe(Queue.Entries); // the place it is kept at
        builder.Label(loop);
        builder.Emit(0xD5); // PUSH DE
        builder.Emit(0xC5); // PUSH BC
        builder.Emit(0x7E); // LD A,(HL)
        builder.Emit(0x5F); // LD E,A
        builder.Emit(0x23); // INC HL
        builder.Emit(0x56); // LD D,(HL): DE = the write's place
        builder.Emit(0x2B); // DEC HL
        builder.LoadA(value);
        builder.Emit(0xAB); // XOR E
        builder.Emit(0x4F); // LD C,A
        builder.LoadA(mask);
        builder.Emit(0xA1); // AND C
        builder.Emit(0x4F); // LD C,A
        builder.LoadA((ushort)(value + 1));
        builder.Emit(0xAA); // XOR D
        builder.Emit(0x47); // LD B,A
        builder.LoadA((ushort)(mask + 1));
        builder.Emit(0xA0); // AND B
        builder.Emit(0xB1); // OR C
        builder.Emit(0xC1); // POP BC
        builder.Emit(0xD1); // POP DE
        builder.JumpRelative(0x20, keep); // JR NZ: its place is not one the route writes again
        for (var part = 0; part < Queue.EntryBytes; part++)
        {
            builder.Emit(0x23); // INC HL
        }

        builder.JumpRelative(0x18, next); // JR: dropped
        builder.Label(keep);
        for (var part = 0; part < Queue.EntryBytes; part++)
        {
            builder.Emit(0x7E); // LD A,(HL)
            builder.Emit(0x12); // LD (DE),A
            builder.Emit(0x23); // INC HL
            builder.Emit(0x13); // INC DE
        }

        builder.Emit(0x0C); // INC C
        builder.Label(next);
        builder.DecrementBJumpIfNotZero(loop);
        builder.LoadAFromC();
        builder.StoreA(Queue.Count);
        builder.Emit(0xC9); // RET
    }

    /// <summary>
    /// Jumps to <paramref name="full"/> unless the queue has room for the redraws of <paramref name="tiles"/> tiles, the
    /// cell a collect or a change is about to make, which then waits for a later call: a write for each tile at each
    /// place the tilemap holds the active world's columns at, one place or the queue's
    /// <see cref="Z80FamilyRedrawQueueLayout.WritesPerTile"/> (#3628). Changes only A.
    /// </summary>
    public static void EmitJumpUnlessRoom(IZ80FamilyTileChangePrimitives target, int tiles, string full)
    {
        var builder = target.Builder;
        var queue = target.Layout.Queue;
        var writes = tiles * queue.WritesPerTile;
        if (writes < 1 || writes > queue.Capacity)
        {
            throw new InternalCompilerError($"A cell's {writes} redraws do not fit the queue's {queue.Capacity} writes, which the plan checks.");
        }

        void EmitJumpUnlessRoomFor(int cellWrites)
        {
            builder.LoadA(queue.Count);
            builder.CompareImmediate(queue.Capacity - cellWrites + 1);
            builder.JumpAbsolute(0xD2, full); // JP NC
        }

        if (queue.WritesPerTile == 1)
        {
            EmitJumpUnlessRoomFor(tiles);
            return;
        }

        var once = builder.CreateLabel("redraw_queue_room_once");
        var room = builder.CreateLabel("redraw_queue_room");
        target.EmitJumpWhenActiveWorldHeldOnce(once);
        EmitJumpUnlessRoomFor(writes);
        builder.JumpRelative(0x18, room); // JR
        builder.Label(once);
        EmitJumpUnlessRoomFor(tiles);
        builder.Label(room);
    }

    /// <summary>
    /// <see cref="EnqueueLabel"/>, then <see cref="AppendLabel"/> and the rows' join: the write joins the list of the
    /// row that waits for its cell's row (<paramref name="rows"/>) and the list of the column that waits for its column
    /// when the column holds the cell's row (<paramref name="columns"/>); a write neither takes joins the queue when the
    /// target's tilemap holds the cell, else it is dropped. None of either for a target whose camera queues no such edge.
    /// <paramref name="beforeAppend"/> emits what a write that joins the queue does first, with HL = its place and C =
    /// its tile, keeping both: a redraw is the last write to its place, as a run-time tilemap write is.
    /// </summary>
    public void EmitEnqueueRoutine(Z80FamilyColumnLists? columns, Z80FamilyRowLists? rows, Action? beforeAppend = null) =>
        Builder.BankedRoutine(() => EmitEnqueue(columns, rows, beforeAppend)); // a collected or changed cell runs it

    private void EmitEnqueue(Z80FamilyColumnLists? columns, Z80FamilyRowLists? rows, Action? beforeAppend)
    {
        var lists = target.Lists;
        var keeps = columns is not null || rows is not null || target.WorldOriginColumnLow is not null;
        var notJoined = Builder.CreateLabel("collect_enqueue_not_joined");
        var joined = Builder.CreateLabel("collect_enqueue_joined");
        Builder.Label(EnqueueLabel);
        if (keeps)
        {
            Builder.PushHl();
            Builder.PushDe();
        }

        if ((columns is not null || rows is not null) && target.EdgeListRowPadding != 0)
        {
            Builder.LoadAFromE();
            Builder.AddAImmediate(target.EdgeListRowPadding);
            Builder.LoadEFromA();
        }

        rows?.EmitStoreEnqueuedCell();
        Z80FamilyEdgeLists.EmitAddOriginToHl(Builder, target.WorldOriginColumnLow);
        Builder.StoreHlAbsolute(lists.SourceLow);

        // The cell's local row, which the column's test reads: the rows' SourceRow, or the column lists' scratch byte.
        var row = rows?.EnqueuedRow ?? lists.Scratch;
        if (rows is null && columns is not null)
        {
            Builder.LoadAFromE();
            Builder.StoreA(row);
        }

        if (rows is not null)
        {
            Builder.JumpAbsolute(0xCD, Z80FamilyRowLists.EnqueueLabel); // CALL
        }

        if (columns is not null)
        {
            Builder.JumpAbsolute(0xCD, Z80FamilyColumnLists.FindLabel); // CALL
            Builder.JumpRelative(0x38, notJoined); // JR C: no column waits for the cell's column
            columns.EmitSelectList();
            Z80FamilyColumnLists.EmitListTargetColumnToA(Builder);
            Builder.StoreA(lists.TargetColumn);
            target.EmitColumnPlaceToHl(row, 0, notJoined);
            Builder.JumpAbsolute(0xCD, Z80FamilyColumnLists.AddLabel); // CALL
            if (Queue.WritesPerTile == 1)
            {
                Builder.JumpAbsolute(joined);
            }

            // Else the tilemap may show the waiting column at other places too, which take the write as well.
        }

        Builder.Label(notJoined);
        rows?.EmitJumpWhenJoined(joined);
        if (keeps)
        {
            Builder.PopDe();
            Builder.PopHl();
        }

        target.EmitResidentPlaceToHl();
        EmitAppendRoutine(beforeAppend);
        if (columns is not null || rows is not null)
        {
            Builder.Label(joined);
            Builder.PopDe();
            Builder.PopHl();
            Builder.Emit(0xC9); // RET
        }

        rows?.EmitEnqueueRoutine();
    }

    /// <summary>
    /// <see cref="AppendLabel"/>: HL = a tilemap place, C = a tile: the queue's next entry takes the place, the tile and
    /// the target's stamp. The enqueue falls through to it.
    /// </summary>
    private void EmitAppendRoutine(Action? beforeAppend)
    {
        var queue = Queue;
        if ((queue.Entries & 0xFF) + (queue.Capacity * queue.EntryBytes) > 0x100)
        {
            throw new InternalCompilerError("The redraw queue's entries must lie in one 256-byte page.");
        }

        Builder.Label(AppendLabel);
        beforeAppend?.Invoke();
        Builder.PushHl();
        Builder.LoadA(queue.Count);
        EmitTimes(queue.EntryBytes);
        Builder.AddAImmediate(queue.Entries & 0xFF);
        Builder.LoadLFromA();
        Builder.LoadHImmediate(queue.Entries >> 8);
        Builder.PopDe();
        Builder.LoadAFromE();
        Builder.StoreAToHlIncrement();
        Builder.LoadAFromD();
        Builder.StoreAToHlIncrement();
        Builder.LoadAFromC();
        Builder.StoreAToHlIncrement();
        target.EmitStampEntry();
        Builder.LoadHl(queue.Count);
        Builder.Emit(0x34); // INC (HL)
        Builder.Emit(0xC9); // RET
    }

    /// <summary>
    /// <see cref="DrainLabel"/>, in the vertical blank: an empty queue returns at once; else, when the blank has room,
    /// each entry whose place the camera still holds goes to the tilemap and the queue empties. Without room the queue
    /// waits for a later blank, whole; a target that drains what fits
    /// (<see cref="IZ80FamilyRedrawQueuePrimitives.DrainsWhatFits"/>) writes the oldest entries the blank has room for
    /// and keeps the rest, in order, for a later one.
    /// </summary>
    public void EmitDrainRoutine()
    {
        var queue = Queue;
        var wait = Builder.CreateLabel("collect_drain_wait");
        Builder.Label(DrainLabel);
        Builder.LoadA(queue.Count);
        Builder.Emit(0xB7); // OR A
        Builder.Emit(0xC8); // RET Z
        if (target.DrainsWhatFits)
        {
            target.EmitWritesWithRoomToA();
            EmitTake(queue.Count);
        }
        else
        {
            target.EmitAdmitDrain(wait);
            Builder.LoadA(queue.Count);
            Builder.LoadCFromA();
        }

        Builder.LoadHl(queue.Entries);
        var stamps = StampTests();
        Action<string>? emitJumpWhenStale = stamps.Count == 0 ? null : stale => EmitStampTests(stamps, stale);
        var stamped = Builder.CreateLabel("collect_drain_stamped");
        if (target.HoldsAllWhileZero is { } holds)
        {
            var all = Builder.CreateLabel("collect_drain_all");
            var done = Builder.CreateLabel("collect_drain_done");
            Builder.LoadA(holds);
            Builder.Emit(0xB7); // OR A
            Builder.JumpRelative(0x20, stamped); // JR NZ
            Z80FamilyEdgeLists.EmitWriteLoop(Builder, all, target.EmitTilemapWriteAtDe, queue.StampBytes, emitJumpWhenStale: null);
            Builder.JumpRelative(0x18, done); // JR
            Z80FamilyEdgeLists.EmitWriteLoop(Builder, stamped, target.EmitTilemapWriteAtDe, queue.StampBytes, emitJumpWhenStale);
            Builder.Label(done);
        }
        else
        {
            // A target whose queue drops no write here: the routes that write a place again took its writes out first.
            Z80FamilyEdgeLists.EmitWriteLoop(Builder, stamped, target.EmitTilemapWriteAtDe, queue.StampBytes, emitJumpWhenStale);
        }

        if (target.DrainsWhatFits)
        {
            EmitKeepRestAndReturn(queue);
            return;
        }

        Builder.XorA();
        Builder.StoreA(queue.Count);
        Builder.Label(wait);
        Builder.Emit(0xC9); // RET
    }

    // A stamp the drain tests under its axis's drop rule, at Offset in the entry's stamp bytes.
    private sealed record StampTest(Z80FamilyQueueStamp Stamp, WorldRedrawStaleness Rule, int Offset);

    // The stamps of the axes the plan gives a drop rule, in the entry's order.
    private IReadOnlyList<StampTest> StampTests()
    {
        var tests = new List<StampTest>();
        var offset = 0;
        foreach (var (axis, stamp, rule) in new[] { ("column", target.ColumnStamp, plan.ColumnStaleness), ("row", target.RowStamp, plan.RowStaleness) })
        {
            if (stamp is null)
            {
                if (rule is not null)
                {
                    throw new InternalCompilerError($"The plan drops a queued write by its {axis}, which its entry carries no stamp of.");
                }

                continue;
            }

            if (rule is not null)
            {
                tests.Add(new StampTest(stamp, rule, offset));
            }

            offset++;
        }

        if (offset > Queue.StampBytes)
        {
            throw new InternalCompilerError($"A redraw queue entry's stamps take {offset} bytes; it holds {Queue.StampBytes}.");
        }

        return tests;
    }

    // HL = the first stamp byte of an entry, DE = its place, B = its tile: jumps to `stale` when a stamp lies outside its
    // axis's rule, the camera having scrolled the place out of the tilemap since the entry was queued, else falls
    // through; either way HL = the entry's last byte. Each test jumps with HL at the entry's last byte, so a stamp tested
    // after the first lies in that byte. Keeps B, C and DE.
    private void EmitStampTests(IReadOnlyList<StampTest> tests, string stale)
    {
        var last = Queue.StampBytes - 1;
        var at = 0;
        void AdvanceTo(int offset)
        {
            if (offset < at)
            {
                throw new InternalCompilerError("The drain tests a stamp before the entry's last byte only first.");
            }

            for (; at < offset; at++)
            {
                Builder.IncrementHl();
            }
        }

        foreach (var test in tests)
        {
            // The stamp lies from the rule's Before cells before the camera's position to its After cells after it: the
            // camera's position less the stamp, plus After, below the rule's span.
            AdvanceTo(test.Offset);
            Builder.LoadA(test.Stamp.Camera);
            Builder.Emit(0x96); // SUB (HL)
            AdvanceTo(last);
            if (test.Rule.After != 0)
            {
                Builder.AddAImmediate(test.Rule.After);
            }

            Builder.CompareImmediate(test.Rule.Span);
            Builder.JumpRelative(0x30, stale); // JR NC
        }

        AdvanceTo(last);
    }

    // A = how many writes the vertical blank has room for: C = the entries the drain takes, the oldest, as many as the
    // queue holds or that room if smaller, and the count keeps the rest; returns from the drain when it takes none.
    // Clobbers B.
    private void EmitTake(ushort count)
    {
        var fewer = Builder.CreateLabel("collect_drain_fewer");
        Builder.LoadBFromA();
        Builder.LoadA(count);
        Builder.CompareB();
        Builder.JumpRelative(0x38, fewer); // JR C: the queue holds fewer entries than the room
        Builder.LoadAFromB();
        Builder.Label(fewer);
        Builder.OrAFromA();
        Builder.Emit(0xC8); // RET Z
        Builder.LoadCFromA();
        Builder.LoadA(count);
        Builder.SubtractAFromC();
        Builder.StoreA(count);
    }

    // HL = past the taken entries: the entries the queue kept move to its start, in order, and the drain returns.
    // Touches only work RAM.
    private void EmitKeepRestAndReturn(Z80FamilyRedrawQueueLayout queue)
    {
        Builder.LoadA(queue.Count);
        Builder.OrAFromA();
        Builder.Emit(0xC8); // RET Z
        EmitTimes(queue.EntryBytes);
        Builder.LoadBFromA();
        Builder.LoadDeFromHl();
        Builder.LoadHl(queue.Entries);
        Builder.CopyBBytesFromDeToHl();
        Builder.Emit(0xC9); // RET
    }

    // A = a count below 256 / factor: A = count * factor, by shifts and adds. Clobbers B.
    private void EmitTimes(int factor)
    {
        if (factor < 1)
        {
            throw new InternalCompilerError("A redraw queue's entry takes at least one byte.");
        }

        var top = 31 - int.LeadingZeroCount(factor);
        if (factor != 1 << top)
        {
            Builder.LoadBFromA();
        }

        for (var bit = top - 1; bit >= 0; bit--)
        {
            Builder.AddAFromA();
            if ((factor & (1 << bit)) != 0)
            {
                Builder.AddAFromB();
            }
        }
    }
}
