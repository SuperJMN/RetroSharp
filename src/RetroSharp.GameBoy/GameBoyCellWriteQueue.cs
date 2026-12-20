namespace RetroSharp.GameBoy;

using RetroSharp.Z80Family;
using Writes = GameBoyRuntimeMemoryLayout.TilemapWrites;

internal sealed partial class GameBoySdkOperationLowerer
{
    // The drain's work from its CALL to its RET, past the LY guard: the count's checks, the loop setup and the count's
    // clear, then each write of the shared loop (three loads and moves, LD (DE),A, DEC C and JR NZ).
    private const int TilemapDrainSetupTCycles = 24 + 16 + 4 + 8 + 16 + 4 + 12 + 4 + 16 + 16;
    internal const int TilemapDrainWriteTCycles = 8 + 4 + 8 + 4 + 8 + 8 + 4 + 12;

    private const int TilemapDrainTCycleBound = TilemapDrainSetupTCycles + Writes.Capacity * TilemapDrainWriteTCycles;

    /// <summary>The hardware window tile map at <c>$9C00</c>.</summary>
    internal const ushort WindowMap = 0x9C00;

    /// <summary>The LCDC bits enabling the window (bit 5) mapped at <see cref="WindowMap"/> (bit 6).</summary>
    internal const byte WindowLcdc = 0x60;

    /// <summary>The machine extensions' work at a frame wait before its wait for the vertical blank.</summary>
    internal Action? OnFrameWaitPreparation { get; set; }

    /// <summary>Library-neutral hook run before a checked cell write joins the hardware queue.</summary>
    internal Action? OnBeforeCellQueueWrite { get; set; }

    /// <summary>Library-neutral hook emitting extension cell-write routines right after the hardware queue routines.</summary>
    internal Func<bool>? TryEmitCellWriteRoutines { get; set; }

    /// <summary>The hardware deferred cell-write queue (<c>vblank_cell_write</c>, <c>vblank_cell_room</c>, <c>vblank_cell_flush</c>).</summary>
    internal Z80FamilyCellWriteQueue CellWriteQueue => cellWriteQueue ??= new(
        new GameBoyCellWriteQueuePrimitives(this),
        framePlan.WritesCells,
        program.CellWrites.WritesCells);

    private Z80FamilyCellWriteQueue? cellWriteQueue;

    /// <summary>The queue's routines (plus any extension cell-write routines) in the fixed region.</summary>
    internal void EmitTilemapWriteRoutines()
    {
        if (CellWriteQueue.IsUsed)
        {
            CellWriteQueue.EmitRoutines(
                framePlan.WaitsForFrames,
                () => OnBeforeCellQueueWrite?.Invoke(),
                TryEmitCellWriteRoutines);
        }
    }

    /// <summary>
    /// <c>vblank_cell_flush</c>: the queues of cell writes the program keeps, written now. With the LCD off, as the
    /// intrinsic asks, each drain's guard falls through to the writes.
    /// </summary>
    internal void EmitFlushCellWrites()
    {
        framePlan.CellDrain?.Invoke(Context);
        if (framePlan.WritesCells)
        {
            CellWriteQueue.EmitDrainCall();
        }
    }

    // The write of the queued cells, whole when the rest of the vertical blank holds them, at the frame wait and where
    // the program applies its camera.
    private void EmitTilemapDrainCall()
    {
        if (framePlan.DrainsCells)
        {
            CellWriteQueue.EmitDrainCall();
        }
    }

    internal static Z80FamilyCellWriteQueueLayout CellWriteQueueLayout { get; } = new(
        Writes.Entries,
        Writes.Count,
        Writes.Capacity,
        CellZero: 0x9800,
        Rows: 32,
        CellBytes: 1,
        "Game Boy");

    // The Game Boy's hardware cell-write queue primitives: background map at $9800, 1 byte/cell, VBlank room guard,
    // and LY-guarded wait for room when full.
    private sealed class GameBoyCellWriteQueuePrimitives(GameBoySdkOperationLowerer lowerer) : IZ80FamilyCellWriteQueuePrimitives
    {
        public Z80FamilyBuilder Builder => lowerer.builder;

        public Z80FamilyCellWriteQueueLayout Layout => CellWriteQueueLayout;

        public void EmitCellWriteAtDe() => lowerer.builder.Emit(0x12); // LD (DE),A

        // The frame boundary's drain, and the camera application's after its edges, write the whole queue when the
        // rest of the vertical blank holds it, and otherwise keep it whole for the next, without waiting: the cells a
        // frame sets show together, and the camera keeps its step (#1714).
        public void EmitAdmitDrain(string noRoom) =>
            GameBoyVBlankBudget.EmitRequireRoomForQueue(lowerer.builder, Writes.Count, TilemapDrainWriteTCycles, Writes.Capacity);

        // The guard falls through with the LCD off, whose video memory is open; otherwise a vertical blank too late
        // for the queue waits for the next one.
        public void EmitWaitForRoom()
        {
            var builder = lowerer.builder;
            var wait = builder.CreateLabel("tilemap_wait_vblank");
            var room = builder.CreateLabel("tilemap_wait_room");
            GameBoyVBlankBudget.EmitRequireVBlankRoom(builder, TilemapDrainTCycleBound, wait);
            builder.JumpRelative(0x18, room); // JR
            builder.Label(wait);
            GameBoyRomBuilder.EmitWaitVBlank(lowerer.builder, wait, frameBoundary: false);
            builder.Label(room);
        }
    }
}
