namespace RetroSharp.Z80Family;

using System.Numerics;
using RetroSharp.Core;
using RetroSharp.Parser;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Hardware queue layout for deferred background cell writes (<c>vblank_cell_write</c>, <c>vblank_cell_room</c>,
/// <c>vblank_cell_flush</c>): entries holding a cell's VRAM/VDP address (low byte first) and tile from the start of a
/// 256-byte page, their count, the address of cell (0, 0), and the tilemap's rows and bytes per cell (32 cells a row).
/// </summary>
public sealed record Z80FamilyCellWriteQueueLayout(
    ushort Entries,
    ushort Count,
    int Capacity,
    ushort CellZero,
    int Rows,
    int CellBytes,
    string TargetName)
{
    public const int EntryBytes = 3;
    public const int Columns = 32;

    /// <summary>The high byte of the first place past the tilemap's last row, whose low byte is 0.</summary>
    public byte EndHigh => checked((byte)((CellZero + (Rows * Columns * CellBytes)) >> 8));
}

/// <summary>
/// Hardware primitives required by <see cref="Z80FamilyCellWriteQueue"/> from a Z80-family target: where its queue and
/// tilemap lie, how it writes one cell, and how it admits or waits for a vertical blank with room for the queue.
/// </summary>
internal interface IZ80FamilyCellWriteQueuePrimitives
{
    Z80FamilyBuilder Builder { get; }

    Z80FamilyCellWriteQueueLayout Layout { get; }

    /// <summary>A = a tile, DE = a cell's place: the cell shows the tile. Keeps C and HL.</summary>
    void EmitCellWriteAtDe();

    /// <summary>
    /// At the frame boundary, with queued writes: falls through when the vertical blank has room for the whole queue,
    /// else jumps to <paramref name="noRoom"/> (or returns, keeping the queue for a later boundary). May clobber A, B, HL.
    /// </summary>
    void EmitAdmitDrain(string noRoom);

    /// <summary>Returns in a vertical blank with room for the whole queue, waiting for the next one when needed. May clobber A.</summary>
    void EmitWaitForRoom();
}

/// <summary>
/// Pure hardware deferred cell-write queue shared by Z80-family targets (<c>vblank_cell_write</c>,
/// <c>vblank_cell_room</c>, <c>vblank_cell_flush</c>, #3346): buffers cell writes outside VBlank and drains them in
/// VBlank. A full queue waits for a vertical blank with room and drains first; a program without frame waits drains
/// each write immediately in the next vertical blank.
/// </summary>
public sealed class Z80FamilyCellWriteQueue
{
    public const string QueueCheckedLabel = "tilemap_queue_set";
    public const string QueueCellLabel = "tilemap_queue_cell";
    public const string CellLabel = "tilemap_cell";
    internal const string DrainLabel = "tilemap_drain";
    internal const string WaitDrainLabel = "tilemap_wait_drain";

    private readonly IZ80FamilyCellWriteQueuePrimitives target;
    private readonly bool isUsed;
    private readonly bool writesCells;

    internal Z80FamilyCellWriteQueue(
        IZ80FamilyCellWriteQueuePrimitives target,
        bool isUsed,
        bool writesCells = false)
    {
        this.target = target;
        this.isUsed = isUsed;
        this.writesCells = writesCells;
    }

    internal Z80FamilyBuilder Builder => target.Builder;

    internal Z80FamilyCellWriteQueueLayout Layout => target.Layout;

    internal bool IsUsed => isUsed;

    /// <summary>
    /// Evaluates <paramref name="call"/>'s <c>(x, y, tile)</c> arguments into <c>HL = y</c>, <c>DE = x</c>,
    /// <c>C = tile</c> and calls <paramref name="label"/>. Shared by hardware <c>vblank_cell_write</c> and library
    /// emitters built over this queue.
    /// </summary>
    public static void EmitXyTileCall(
        IZ80FamilyCodeBuilder builder,
        IZ80FamilyExpressionEmitter expressions,
        FunctionCall call,
        string label)
    {
        var args = call.Parameters.ToList();
        expressions.EmitSourceExpressionToA(args[1]);
        builder.LoadLFromA();
        builder.LoadHImmediate(0);
        expressions.PushTemporaryHl();
        expressions.EmitSourceExpressionToA(args[0]);
        builder.LoadLFromA();
        builder.LoadHImmediate(0);
        expressions.PushTemporaryHl();
        expressions.EmitSourceExpressionToA(args[2]);
        builder.LoadCFromA();
        expressions.PopTemporaryHl();
        builder.LoadDeFromHl();
        expressions.PopTemporaryHl();
        builder.JumpAbsolute(0xCD, label); // CALL
    }

    /// <summary>
    /// Computes <c>HL = the place of cell (x * scale, y * scale)</c> from <c>HL = y</c>, <c>DE = x (D = 0)</c> for
    /// <paramref name="layout"/>.
    /// </summary>
    public static void EmitPlace(IZ80FamilyCodeBuilder builder, Z80FamilyCellWriteQueueLayout layout, int scale = 1)
    {
        var shift = BitOperations.TrailingZeroCount(scale);
        var cellShift = BitOperations.TrailingZeroCount(layout.CellBytes);
        for (var doubling = 0; doubling < 5 + cellShift + shift; doubling++)
        {
            builder.Emit(0x29); // ADD HL,HL
        }

        builder.LoadAFromE();
        builder.AndImmediate(Z80FamilyCellWriteQueueLayout.Columns / scale - 1);
        for (var doubling = 0; doubling < cellShift + shift; doubling++)
        {
            builder.AddAFromA();
        }

        builder.LoadEFromA();
        builder.AddHlDe();
        builder.LoadDe(layout.CellZero);
        builder.AddHlDe();
    }

    /// <summary>
    /// <c>vblank_cell_write</c> (#3346): the cell at column (wrapping at 32) and row (past the map: dropped) shows the
    /// machine's own tile at the next frame boundary through this queue.
    /// </summary>
    internal void EmitCellWrite(FunctionCall call, Z80FamilyLanguageCompiler core)
    {
        if (!writesCells)
        {
            throw new InternalCompilerError($"A {Layout.TargetName} vblank_cell_write was not found before emission.");
        }

        EmitXyTileCall(new Z80FamilyCodeBuilderAdapter(Builder), new Z80FamilyExpressionEmitterAdapter(core), call, CellLabel);
    }

    /// <summary><c>vblank_cell_room</c> (#3346): A = how many more writes the queue takes before one waits.</summary>
    internal void EmitCellRoomToA()
    {
        Builder.LoadA(Layout.Count);
        Builder.Emit(0x2F); // CPL: -count - 1
        Builder.AddAImmediate(Layout.Capacity + 1);
    }

    /// <summary>Drops all queued cell writes (at boot or before replacing the background map).</summary>
    internal void EmitDiscard()
    {
        Builder.XorA();
        Builder.StoreA(Layout.Count);
    }

    /// <summary>
    /// HL = a cell's VRAM/VDP address, C = a tile: enqueues the write directly, bypassing bounds check and pre-write
    /// hooks. Clobbers A, DE and HL (and BC without frame waits).
    /// </summary>
    internal void EmitQueueCall() => Builder.JumpAbsolute(0xCD, QueueCellLabel); // CALL

    /// <summary>Drains the queue in VBlank when admitted.</summary>
    internal void EmitDrainCall() => Builder.JumpAbsolute(0xCD, DrainLabel); // CALL

    /// <summary>
    /// Emits the plain-cell routine (<c>HL = y</c>, <c>DE = x</c>, <c>C = tile</c> → <see cref="QueueCheckedLabel"/>),
    /// defining <see cref="CellLabel"/> when the program calls <c>vblank_cell_write</c>. Sole owner of <see cref="CellLabel"/>.
    /// </summary>
    internal void EmitCellRoutine()
    {
        if (writesCells)
        {
            Builder.Label(CellLabel);
        }

        EmitPlace(new Z80FamilyCodeBuilderAdapter(Builder), Layout, scale: 1);
        Builder.JumpAbsolute(QueueCheckedLabel);
    }

    /// <summary>
    /// Emits the queue, drain, wait, and either the extension's cell-write routines (<paramref name="tryEmitExtensionRoutines"/>)
    /// or the standalone hardware <c>vblank_cell_write</c> routine when no extension emits them.
    /// </summary>
    internal void EmitRoutines(bool waitsForFrames, Action emitBeforeWrite, Func<bool>? tryEmitExtensionRoutines = null)
    {
        if ((Layout.Entries & 0xFF) != 0
            || Layout.Entries + (Layout.Capacity * Z80FamilyCellWriteQueueLayout.EntryBytes) > Layout.Count
            || Layout.Capacity * Z80FamilyCellWriteQueueLayout.EntryBytes > 0xFF)
        {
            throw new InternalCompilerError($"The {Layout.TargetName} tilemap write queue must fill the start of one page, before its count.");
        }

        EmitQueueRoutine(waitsForFrames, emitBeforeWrite);
        EmitDrainRoutines();
        if (tryEmitExtensionRoutines?.Invoke() != true && writesCells)
        {
            EmitCellRoutine();
        }
    }

    private void EmitQueueRoutine(bool waitsForFrames, Action emitBeforeWrite)
    {
        var room = Builder.CreateLabel($"{QueueCheckedLabel}_room");
        Builder.Label(QueueCheckedLabel);
        Builder.LoadAFromH();
        Builder.CompareImmediate(Layout.EndHigh);
        Builder.Emit(0xD0); // RET NC: past the last row
        emitBeforeWrite();
        Builder.Label(QueueCellLabel);
        Builder.LoadDeFromHl();
        Builder.LoadA(Layout.Count);
        Builder.CompareImmediate(Layout.Capacity);
        Builder.JumpRelative(0x38, room); // JR C
        Builder.PushBc();
        Builder.PushDe();
        Builder.JumpAbsolute(0xCD, WaitDrainLabel); // CALL
        Builder.PopDe();
        Builder.PopBc();
        Builder.XorA();
        Builder.Label(room);
        Builder.LoadLFromA();
        Builder.AddAFromA();
        Builder.Emit(0x85); // ADD A,L: three bytes an entry
        Builder.LoadLFromA();
        Builder.LoadHImmediate(checked((byte)(Layout.Entries >> 8)));
        Builder.Emit(0x73); // LD (HL),E
        Builder.Emit(0x2C); // INC L
        Builder.Emit(0x72); // LD (HL),D
        Builder.Emit(0x2C); // INC L
        Builder.Emit(0x71); // LD (HL),C
        Builder.LoadHl(Layout.Count);
        Builder.Emit(0x34); // INC (HL)
        if (waitsForFrames)
        {
            Builder.Emit(0xC9); // RET
        }
        else
        {
            Builder.JumpAbsolute(WaitDrainLabel); // JP: no frame boundary will write it
        }
    }

    private void EmitDrainRoutines()
    {
        var now = Builder.CreateLabel($"{DrainLabel}_now");
        var loop = Builder.CreateLabel($"{DrainLabel}_loop");
        Builder.Label(DrainLabel);
        Builder.LoadA(Layout.Count);
        Builder.Emit(0xB7); // OR A
        Builder.Emit(0xC8); // RET Z
        target.EmitAdmitDrain(WaitDrainLabel);
        Builder.Label(now);
        Builder.LoadA(Layout.Count);
        Builder.LoadCFromA();
        Builder.LoadHl(Layout.Entries);
        EmitWriteLoop(loop);
        Builder.XorA();
        Builder.StoreA(Layout.Count);
        Builder.Emit(0xC9); // RET

        Builder.Label(WaitDrainLabel);
        target.EmitWaitForRoom();
        Builder.JumpAbsolute(now);
    }

    private void EmitWriteLoop(string loop)
    {
        Builder.Label(loop);
        Builder.LoadAFromHlIncrement();
        Builder.LoadEFromA();
        Builder.LoadAFromHlIncrement();
        Builder.LoadDFromA();
        Builder.LoadAFromHlIncrement();
        target.EmitCellWriteAtDe();
        Builder.Emit(0x0D); // DEC C
        Builder.JumpRelative(0x20, loop); // JR NZ
    }
}
