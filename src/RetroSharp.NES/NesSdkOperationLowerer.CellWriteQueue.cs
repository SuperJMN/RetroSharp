namespace RetroSharp.NES;

using RetroSharp.NES.Lowering;
using Writes = NesRuntimeMemoryLayout.TilemapWrites;

/// <summary>
/// The NES's deferred cell writes (<c>vblank_cell_write</c>, <c>vblank_cell_room</c>, <c>vblank_cell_flush</c>, #3346):
/// the PPU must not be written while the picture is drawn, so a write joins a queue of
/// <see cref="Writes.Capacity"/> name-table writes that the next frame boundary writes in its vertical blank
///. A write that finds the queue full waits for a vertical blank and
/// empties the queue there first, so a loop that writes more cells than the queue holds takes an extra frame instead of
/// writing in the picture; a program that never waits for a frame writes each cell where it sets it, in the next
/// vertical blank. A row past the name table is dropped. A machine extension writes its own cells through the same
/// queue (<see cref="NesCellWriteQueue"/>), may emit the cell routine in place of the plain one, and runs its own code
/// before a checked write joins (<see cref="NesSdkLowererExtensionHooks.EmitBeforeCellQueueWrite"/>).
/// </summary>
internal sealed partial class NesSdkOperationLowerer
{
    private const string TilemapDrainLabel = "nes_tilemap_drain";
    private const string TilemapDrainNowLabel = "nes_tilemap_drain_now";
    private const string TilemapWaitDrainLabel = "nes_tilemap_wait_drain";

    /// <summary>
    /// The frame boundary's drain of a full queue, from its JSR to its RTS: the count's test, the latch reset, each
    /// write of the loop (three indexed loads, a page crossing each at worst, three stores, three INX, the CPX and
    /// the BNE), the count's clear and the shown scroll's rewrite, the camera's at most.
    /// </summary>
    internal const long TilemapDrainCycles = 6 + 4 + 3 + 4 + 2 + (Writes.Capacity * (3 * 5 + 3 * 4 + 6 + 4 + 3)) + 2 + 4 + 28 + 6;

    private bool WritesTilemapAtRunTime => program.CellWrites.IsUsed;

    /// <summary>
    /// vblank_cell_flush: the queues of cell writes the program keeps, written now, while rendering is off as the
    /// intrinsic asks, each followed by the shown scroll, which the writes' addresses overwrote.
    /// </summary>
    internal void EmitFlushCellWrites()
    {
        if (extensionHooks.EmitCellFlush())
        {
            EmitRestoreScrollAfterVideoWrites();
        }

        if (WritesTilemapAtRunTime)
        {
            builder.CallSubroutine(TilemapDrainLabel);
        }
    }

    /// <summary>
    /// vblank_cell_room (#3346): A = how many more writes the queue takes before one waits, its capacity less the
    /// entries it holds, whose count is their bytes, three an entry.
    /// </summary>
    internal void EmitCellRoomToA()
    {
        var loop = builder.CreateLabel("nes_cell_room_loop");
        var done = builder.CreateLabel("nes_cell_room_done");
        builder.LoadAAbsolute(Writes.Count);
        builder.LoadXImmediate(0);
        builder.Label(loop);
        builder.CompareImmediate(Writes.Capacity * Writes.EntryBytes);
        builder.BranchRelative(0xB0, done); // BCS: no room past here
        builder.AddImmediate(Writes.EntryBytes); // carry clear
        builder.IncrementX();
        builder.BranchRelative(0xD0, loop); // BNE: always
        builder.Label(done);
        builder.TransferXToA();
    }

    /// <summary>The frame boundary's job, right after its vertical blank begins: the queued writes go to the name table.</summary>
    private void EmitTilemapDrainCall()
    {
        if (frameScheduler.DrainsCells)
        {
            builder.CallSubroutine(TilemapDrainLabel);
        }
    }

    // The cell routines and the queue's in the fixed region: a machine extension's cell routines, which call the queue's
    // in their place, or the plain cell's of vblank_cell_write, then the queue's.
    private void EmitTilemapWriteRoutines()
    {
        if (!WritesTilemapAtRunTime || extensionHooks.TryEmitCellWriteRoutines(EmitCellQueueRoutines))
        {
            return;
        }

        builder.MeasureResidentRoutines("tilemap write routines", () =>
        {
            if (program.CellWrites.WritesCells)
            {
                var codeBuilder = new NesCodeBuilderAdapter(builder);
                builder.Label(NesCellWriteQueue.CellLabel);
                builder.PushA();
                NesCellWriteQueue.EmitQueueStackCell(codeBuilder, shift: 0, column: 0, row: 0, translateTile: null);
                builder.PullA();
                builder.Return();
            }

            EmitCellQueueRoutines();
        });
    }

    // A = the tile, X = the name-table address's low byte, Y its high byte: the write joins the queue, after the queue
    // is emptied in a vertical blank when it is full. An address past the name table's last row is dropped; one within
    // it first runs what a machine extension asks before a write joins, which keeps A, X and Y. Writes that are checked
    // already join past that, at the queue's cell label, keeping Y.
    private void EmitCellQueueRoutines()
    {
        var keep = builder.CreateLabel("nes_tilemap_queue_keep");
        var room = builder.CreateLabel("nes_tilemap_queue_room");
        var drop = builder.CreateLabel("nes_tilemap_queue_drop");
        builder.Label(NesCellWriteQueue.CheckedWriteLabel);
        builder.Emit(0xC0, 0x23); // CPY #$23
        builder.BranchRelative(0x90, keep); // BCC
        builder.BranchRelative(0xD0, drop); // BNE: past the attribute table's row
        builder.CompareXImmediate(0xC0);
        builder.BranchRelative(0xB0, drop); // BCS: the attribute table
        builder.Label(keep);
        extensionHooks.EmitBeforeCellQueueWrite();
        builder.Label(NesCellWriteQueue.WriteLabel);
        builder.PushA();
        builder.TransferXToA();
        builder.PushA();
        builder.LoadXAbsolute(Writes.Count);
        builder.CompareXImmediate(Writes.Capacity * Writes.EntryBytes);
        builder.BranchRelative(0x90, room); // BCC
        builder.TransferYToA();
        builder.PushA();
        builder.CallSubroutine(TilemapWaitDrainLabel);
        builder.PullA();
        builder.TransferAToY();
        builder.LoadXImmediate(0);
        builder.Label(room);
        builder.TransferYToA();
        builder.StoreAAbsoluteX(Writes.Entries);
        builder.PullA();
        builder.StoreAAbsoluteX((ushort)(Writes.Entries + 1));
        builder.PullA();
        builder.StoreAAbsoluteX((ushort)(Writes.Entries + 2));
        builder.IncrementX();
        builder.IncrementX();
        builder.IncrementX();
        builder.StoreXAbsolute(Writes.Count);
        if (!frameScheduler.UsesFrameSignal)
        {
            // No frame boundary will write it.
            builder.JumpAbsolute(TilemapWaitDrainLabel);
        }

        builder.Label(drop);
        builder.Return();

        // The wait of a write that cannot wait for a frame boundary, which drains in the vertical blank it waits for.
        builder.Label(TilemapWaitDrainLabel);
        frameScheduler.EmitAwaitVerticalBlank();
        builder.JumpAbsolute(TilemapDrainNowLabel);

        // The frame boundary's drain, which its vertical blank's budget holds (NesFramePlan), and the shown scroll,
        // which the writes' addresses overwrote.
        var loop = builder.CreateLabel("nes_tilemap_drain_loop");
        builder.Label(TilemapDrainLabel);
        builder.LoadAAbsolute(Writes.Count);
        builder.BranchRelative(0xD0, TilemapDrainNowLabel); // BNE
        builder.Return();
        builder.Label(TilemapDrainNowLabel);
        builder.LoadAAbsolute(0x2002); // reset the PPU address latch
        builder.LoadXImmediate(0);
        builder.Label(loop);
        builder.LoadAAbsoluteX(Writes.Entries);
        builder.StoreAAbsolute(0x2006);
        builder.LoadAAbsoluteX((ushort)(Writes.Entries + 1));
        builder.StoreAAbsolute(0x2006);
        builder.LoadAAbsoluteX((ushort)(Writes.Entries + 2));
        builder.StoreAAbsolute(0x2007);
        builder.IncrementX();
        builder.IncrementX();
        builder.IncrementX();
        builder.Emit(0xEC, (byte)(Writes.Count & 0xFF), (byte)(Writes.Count >> 8)); // CPX count
        builder.BranchRelative(0xD0, loop); // BNE
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Writes.Count);
        EmitRestoreScrollAfterVideoWrites();
        builder.Return();
    }

    // After a frame boundary's job wrote the PPU through its address: the shown scroll, which the address overwrote,
    // the camera's or the fixed one. In a program that waits for frames, the boundary's camera restore writes the scroll
    // last; in one that does not, the job's write is the vertical blank's last.
    internal void EmitRestoreScrollAfterVideoWrites()
    {
        if (scrollEmitter.ControlsScroll)
        {
            scrollEmitter.EmitRestoreScroll(lastWrite: !frameScheduler.UsesFrameSignal);
            return;
        }

        if (program.SetsVBlankScroll)
        {
            EmitWriteVBlankScroll(frameScheduler.UsesFrameSignal ? null : scrollSchedule);
            return;
        }

        builder.LoadAAbsolute(0x2002);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(0x2005);
        builder.StoreAAbsolute(0x2005);
        builder.LoadAImmediate(PpuControlBase);
        builder.StoreAAbsolute(0x2000);
    }
}
