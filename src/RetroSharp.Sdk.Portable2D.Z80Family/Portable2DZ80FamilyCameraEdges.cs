namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// The camera's cursor step and edge queue of a Z80-family target, emitted once for the Game Boy, the Master System
/// and the Game Gear (ADR 0016 D3.2, ADR 0019 D4): a step that crosses a tile moves each cursor of its axis one cell,
/// wrapping it in the plan's ring or world (<see cref="SdkCameraStreamPlan.Columns"/>, <see cref="SdkCameraStreamPlan.Rows"/>),
/// and queues the edge it brought into view for the commit; a crossing whose queue is full waits. The target says
/// where its cursors and queues live through <see cref="IPortable2DZ80FamilyCameraEdgePrimitives"/>, and how many edges a queue
/// holds, which is its own fact. Everything here keeps to the instructions both CPUs share and touches only A and the
/// flags.
/// </summary>
public sealed class Portable2DZ80FamilyCameraEdges(IPortable2DZ80FamilyCameraEdgePrimitives target)
{
    private const byte JrNz = 0x20;
    private const byte JrZ = 0x28;
    private const byte JrC = 0x38;
    private const byte JrNc = 0x30;
    private const byte Jr = 0x18;

    private IZ80FamilyCodeBuilder Builder => target.Builder;

    /// <summary>
    /// A step across a column: each column cursor one column forward or back. The source cursors wrap in the world's
    /// width, or in the little-endian word at <paramref name="sourceCells"/>, the active world's, when the worlds a
    /// program activates differ in size (the plan is then the widest's).
    /// </summary>
    public void EmitStepColumns(SdkCameraStreamPlan plan, bool forward, ushort? sourceCells = null) =>
        EmitStepAxis(target.Columns, plan.Columns, plan.WideColumnCursor, forward, sourceCells);

    /// <summary>A step across a row: each row cursor one row down or up, the source ones as the columns' do.</summary>
    public void EmitStepRows(SdkCameraStreamPlan plan, bool forward, ushort? sourceCells = null) =>
        EmitStepAxis(target.Rows, plan.Rows, plan.WideRowCursor, forward, sourceCells);

    /// <summary>
    /// The cursor = (cursor + 1) mod <paramref name="cells"/>, or (cursor - 1) mod <paramref name="cells"/>: a word
    /// when <paramref name="word"/>, else a byte; <paramref name="size"/>, when set, holds the cells at run time.
    /// </summary>
    public void EmitStep(Portable2DZ80FamilyCameraCursor cursor, int cells, bool forward, bool word = false, ushort? size = null)
    {
        if (!word)
        {
            EmitStepByte(cursor.Low, cells, forward, size);
            return;
        }

        if (cursor.High is not { } high)
        {
            throw new InternalCompilerError($"The word cursor at ${cursor.Low:X4} has no high byte.");
        }

        if (forward)
        {
            EmitStepWordForward(cursor.Low, high, cells, size);
        }
        else
        {
            EmitStepWordBack(cursor.Low, high, cells, size);
        }
    }

    /// <summary>
    /// Before a crossing on <paramref name="axis"/> queues an edge of <paramref name="kind"/>: when its queue has no
    /// room, <paramref name="hold"/>, which jumps away, undoes the step and ends the walk for the frame, so the camera
    /// waits for the commit instead of dropping the edge. A queue holds edges of one kind: holding the other kind, as
    /// a queue the two axes share may, it has no room either.
    /// </summary>
    public void EmitHoldWhileFull(Portable2DZ80FamilyCameraAxis axis, byte kind, Action hold)
    {
        var queue = Checked(axis.Queue);
        var open = Builder.CreateLabel("camera_edge_queue_open");
        Builder.LoadA(queue.Kind);
        Builder.OrAFromA();
        Builder.JumpRelative(JrZ, open); // JR Z: nothing waits
        if (queue.Count is { } count)
        {
            var full = Builder.CreateLabel("camera_edge_queue_full");
            Builder.CompareImmediate(kind);
            Builder.JumpRelative(JrNz, full); // JR NZ: the other kind waits
            Builder.LoadA(count);
            Builder.CompareImmediate((byte)queue.Capacity);
            Builder.JumpRelative(JrC, open); // JR C: room for one more
            Builder.Label(full);
        }

        hold();
        Builder.Label(open);
    }

    /// <summary>
    /// The edge of <paramref name="kind"/> waits in <paramref name="axis"/>'s queue with its
    /// <paramref name="fields"/>: first when none waits, else second. The crossing made room for it
    /// (<see cref="EmitHoldWhileFull"/>, or a check of the target's own).
    /// </summary>
    public void EmitEnqueue(Portable2DZ80FamilyCameraAxis axis, byte kind, IReadOnlyList<Portable2DZ80FamilyEdgeField> fields)
    {
        var queue = Checked(axis.Queue);
        if (queue.Count is not { } count)
        {
            EmitFields(fields, second: false);
            Builder.LoadAImmediate(kind);
            Builder.StoreA(queue.Kind);
            return;
        }

        var second = Builder.CreateLabel("camera_edge_queue_second");
        var done = Builder.CreateLabel("camera_edge_queue_done");
        Builder.LoadA(queue.Kind);
        Builder.OrAFromA();
        Builder.JumpRelative(JrNz, second); // JR NZ: one waits already
        EmitFields(fields, second: false);
        Builder.LoadAImmediate(kind);
        Builder.StoreA(queue.Kind);
        Builder.LoadAImmediate(1);
        Builder.StoreA(count);
        Builder.JumpRelative(Jr, done);
        Builder.Label(second);
        EmitFields(fields, second: true);
        Builder.LoadAImmediate(2);
        Builder.StoreA(count);
        Builder.Label(done);
    }

    private void EmitStepAxis(Portable2DZ80FamilyCameraAxis axis, SdkCameraCursorAxis cells, bool wide, bool forward, ushort? sourceCells)
    {
        foreach (var cursor in axis.Ring)
        {
            EmitStep(cursor, cells.RingCells, forward);
        }

        foreach (var cursor in axis.Source)
        {
            EmitStep(cursor, cells.SourceCells, forward, word: wide && cursor.High is not null, sourceCells);
        }
    }

    // CP A with a byte of the cells: the constant's, or the one at size. Keeps every register.
    private void EmitCompareCells(int cells, ushort? size, bool high)
    {
        if (size is not { } address)
        {
            Builder.CompareImmediate((byte)((high ? cells >> 8 : cells) & 0xFF));
            return;
        }

        Builder.Emit(0xE5); // PUSH HL
        Builder.LoadHl((ushort)(high ? address + 1 : address));
        Builder.Emit(0xBE); // CP (HL)
        Builder.Emit(0xE1); // POP HL
    }

    private void EmitStepByte(ushort address, int cells, bool forward, ushort? size)
    {
        if (cells is < 1 or > 256)
        {
            throw new InternalCompilerError($"A byte cursor cannot wrap in {cells} cells.");
        }

        var stored = Builder.CreateLabel("camera_cursor_stepped");
        Builder.LoadA(address);
        if (forward)
        {
            Builder.IncrementA();
            EmitCompareCells(cells, size, high: false);
            Builder.JumpRelative(JrNz, stored); // JR NZ: still inside
            Builder.XorA();
        }
        else
        {
            Builder.OrAFromA();
            Builder.JumpRelative(JrNz, stored); // JR NZ: past the first cell, A - 1 below
            if (size is { } cellsAddress)
            {
                Builder.LoadA(cellsAddress);
            }
            else
            {
                Builder.LoadAImmediate((byte)(cells & 0xFF));
            }

            Builder.Label(stored);
            Builder.DecrementA();
            Builder.StoreA(address);
            return;
        }

        Builder.Label(stored);
        Builder.StoreA(address);
    }

    private void EmitStepWordForward(ushort low, ushort high, int cells, ushort? size)
    {
        var stepped = Builder.CreateLabel("camera_word_cursor_stepped");
        Builder.LoadA(low);
        Builder.AddAImmediate(1);
        Builder.StoreA(low);
        Builder.LoadA(high);
        Builder.AdcAImmediate(0);
        Builder.StoreA(high);
        EmitCompareCells(cells, size, high: true);
        Builder.JumpRelative(JrNz, stepped); // JR NZ: still inside
        Builder.LoadA(low);
        EmitCompareCells(cells, size, high: false);
        Builder.JumpRelative(JrNz, stepped); // JR NZ
        Builder.XorA();
        Builder.StoreA(low);
        Builder.StoreA(high);
        Builder.Label(stepped);
    }

    private void EmitStepWordBack(ushort low, ushort high, int cells, ushort? size)
    {
        var stepped = Builder.CreateLabel("camera_word_cursor_stepped");
        Builder.LoadA(low);
        Builder.SubtractAImmediate(1);
        Builder.StoreA(low);
        Builder.LoadA(high);
        Builder.SbcAImmediate(0);
        Builder.StoreA(high);
        Builder.JumpRelative(JrNc, stepped); // JR NC: it was past the first cell
        if (size is { } address)
        {
            Builder.LoadA(address);
            Builder.SubtractAImmediate(1);
            Builder.StoreA(low);
            Builder.LoadA((ushort)(address + 1));
            Builder.SbcAImmediate(0);
            Builder.StoreA(high);
            Builder.Label(stepped);
            return;
        }

        Builder.LoadAImmediate((byte)((cells - 1) & 0xFF));
        Builder.StoreA(low);
        Builder.LoadAImmediate((byte)((cells - 1) >> 8));
        Builder.StoreA(high);
        Builder.Label(stepped);
    }

    private void EmitFields(IReadOnlyList<Portable2DZ80FamilyEdgeField> fields, bool second)
    {
        foreach (var field in fields)
        {
            var at = second
                ? field.Second ?? throw new InternalCompilerError($"The queue field at ${field.First:X4} has no second edge.")
                : field.First;
            if (field.From is { } from)
            {
                Builder.LoadA(from);
            }
            else
            {
                Builder.LoadAImmediate(field.Value);
            }

            Builder.StoreA(at);
        }
    }

    private static Portable2DZ80FamilyEdgeQueue Checked(Portable2DZ80FamilyEdgeQueue queue) =>
        (queue.Capacity, queue.Count) is (1, null) or (2, not null)
            ? queue
            : throw new InternalCompilerError($"An edge queue holds one edge, or two with a count, not {queue.Capacity}.");
}
