namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

internal static class NesPackedCameraRuntime
{
    internal const int SlotMetadataBytes = 16;

    // The number of packed-camera prepare/commit slots. Slot0 and Slot1 of Portable2DNesRam.PackedCameraBlock
    // are laid out contiguously with a SlotMetadataBytes stride (Slot1 == Slot0 + SlotMetadataBytes), so its
    // SlotMetadata follows the Start + slot pattern. This is the single, queryable slot-count constant.
    internal const int SlotCount = 2;

    // A streamed column restores every world row the camera can reveal, because a
    // world band that fits the four-screen height keeps a static row-to-nametable
    // mapping and therefore never streams rows. Sixty rows, the height of the four-screen nametables, is the tallest band the
    // staging layout carries; whether a given band still fits VBlank once the
    // retained-OAM publication is added is a per-program question, answered by
    // NesFramePlan.RequireVideoSafeBudget rather than by this cap.
    internal const int MaximumColumnPayloadLength = FourScreenRows;

    // Attribute bytes follow the tile payload at a fixed staging offset. A band of 60 rows touches at most
    // sixteen blocks: eight in each of the two vertical nametables.
    internal const int AttributeStagingOffset = MaximumColumnPayloadLength;
    internal const int MaximumAttributeBytes = 16;
    internal const int ColumnSlotBytes = MaximumColumnPayloadLength + MaximumAttributeBytes;

    internal const int NameTableRows = 30;
    internal const int FourScreenRows = 60;
    // Two horizontal nametables: the columns the camera's nametable ring holds at once.
    internal const int RingColumns = 64;
    // The columns one attribute byte colours: a commit writes them all.
    internal const int AttributeBlockColumns = 4;

    internal const int StateOffset = 0;
    internal const int AxisOffset = 1;
    internal const int DirectionOffset = 2;
    internal const int WorldEdgeLowOffset = 3;
    internal const int WorldEdgeHighOffset = 4;
    internal const int TargetOffset = 5;
    internal const int OrthogonalLowOffset = 6;
    internal const int OrthogonalHighOffset = 7;
    internal const int PayloadLengthOffset = 8;
    // The linear (unwrapped) column low byte stored beside a column's wrapped scene edge on repeating scenes (#4035).
    internal const int WindowColumnOffset = 9;
    internal const int CommitPhaseOffset = 13;
    internal const int TargetStartOffset = 14;

    // NES compares the whole descriptor before a commit and sizes every request to stay inside the
    // world. The commit phase and the window column are NES-private slot bytes; bytes 10-12 are unused.
    internal static PackedCameraSlotMap SlotMap { get; } = PackedCameraSlotMap.Create(
        "NES",
        SlotMetadataBytes,
        new Dictionary<PackedCameraSlotField, int>
        {
            [PackedCameraSlotField.State] = StateOffset,
            [PackedCameraSlotField.Axis] = AxisOffset,
            [PackedCameraSlotField.Direction] = DirectionOffset,
            [PackedCameraSlotField.WorldEdgeLow] = WorldEdgeLowOffset,
            [PackedCameraSlotField.WorldEdgeHigh] = WorldEdgeHighOffset,
            [PackedCameraSlotField.Target] = TargetOffset,
            [PackedCameraSlotField.TargetStart] = TargetStartOffset,
            [PackedCameraSlotField.OrthogonalLow] = OrthogonalLowOffset,
            [PackedCameraSlotField.OrthogonalHigh] = OrthogonalHighOffset,
            [PackedCameraSlotField.PayloadLength] = PayloadLengthOffset,
        },
        PackedCameraSlotValidation.Descriptor,
        PackedCameraEdgeIteration.InsideWorld);

    // The pending-request copy and the resident-slot restore walk these fields with one index
    // register, so their slot bytes and their staging bytes must both be consecutive.
    internal static IReadOnlyList<PackedCameraSlotField> IndexedDescriptorRun { get; } =
    [
        PackedCameraSlotField.Axis,
        PackedCameraSlotField.Direction,
        PackedCameraSlotField.WorldEdgeLow,
        PackedCameraSlotField.WorldEdgeHigh,
        PackedCameraSlotField.Target,
        PackedCameraSlotField.OrthogonalLow,
        PackedCameraSlotField.OrthogonalHigh,
        PackedCameraSlotField.PayloadLength,
    ];

    internal static void RequireIndexedDescriptorRun(Portable2DNesRam.PackedCameraBlock packed)
    {
        var staging = IndexedDescriptorRun.Select(packed.StagingAddress).ToArray();
        var stagingIsConsecutive = staging.Select((address, index) => address - index).Distinct().Count() == 1;
        if (!SlotMap.AreContiguous(IndexedDescriptorRun) || !stagingIsConsecutive)
        {
            throw new InternalCompilerError(
                "NES packed-camera indexed descriptor copies need consecutive slot and staging bytes from Axis to PayloadLength.");
        }
    }

    // State/axis/direction/sentinel values are the shared packed-camera protocol
    // vocabulary in RetroSharp.Sdk.Portable2D.PackedCameraStateProtocol; only the offsets and
    // slot size above are NES specific.
    internal const byte Empty = PackedCameraStateProtocol.Empty;
    internal const byte Requested = PackedCameraStateProtocol.Requested;
    internal const byte Preparing = PackedCameraStateProtocol.Preparing;
    internal const byte Resident = PackedCameraStateProtocol.Resident;
    internal const byte Released = PackedCameraStateProtocol.Released;

    internal const byte Column = PackedCameraStateProtocol.Column;
    internal const byte Row = PackedCameraStateProtocol.Row;
    internal const byte Negative = PackedCameraStateProtocol.Negative;
    internal const byte Positive = PackedCameraStateProtocol.Positive;
    internal const byte NoSlot = PackedCameraStateProtocol.NoSlot;

    // The frame waits the collectible queue waits for its drain while a static band has a column ready
    // for every vertical blank (ADR 0015, migration step 5): it then drains before that blank's column.
    internal const int DrainWaitFrames = 4;

    internal static int AttributeAddress(int row) => 0x23C0 + row / NameTableRows * 0x800 + row % NameTableRows / 4 * 8;

    internal static void EmitCommitAttributeGroups(INesCodeBuilder builder, IEnumerable<NesPackedColumnRun> groups, ushort attrBase, byte select, byte attributeColumn)
    {
        var attributeHighByte = -1;
        foreach (var group in groups)
        {
            var address = AttributeAddress(group.Row);
            var high = address >> 8;
            if (high != attributeHighByte)
            {
                builder.LoadAImmediate(checked((byte)high));
                builder.OrZeroPage(select);
                builder.TransferAToY();
                attributeHighByte = high;
            }

            builder.StoreYAbsolute(0x2006);
            builder.LoadAImmediate(checked((byte)(address & 0xFF)));
            builder.OrZeroPage(attributeColumn);
            builder.StoreAAbsolute(0x2006);
            builder.LoadAAbsoluteX(checked((ushort)(attrBase + group.PayloadIndex)));
            builder.StoreAAbsolute(0x2007);
        }
    }
}

/// <summary>
/// The commits of readied static-band columns a program's frame boundaries call, by the most columns each
/// commits, the count of the redraw queue whose drain the stage before the frame wait decides, if any (ADR 0015,
/// migration step 5), the routine it ends with that flags the queued writes the drain skips (step 6), and,
/// for a lead that prepares its columns in pairs, the committed window's fold the settling calls (#1589).
/// </summary>
internal sealed record NesStaticColumnCommitRoutines(
    IReadOnlyList<int> Commits,
    ushort? DrainedQueueCount,
    string? QueueFilter = null,
    string? PairFold = null,
    bool TracksWindowColumn = false);

/// <summary>The packed camera's prepare, commit and release routines, over the build's <see cref="Portable2DNesRam.PackedCameraBlock"/>.</summary>
internal sealed class NesPackedCameraRuntimeEmitter(Portable2DNesRam.PackedCameraBlock packed)
{
    private Portable2DNesRam.PackedCameraBlock Packed => packed;

    internal const string WorldPackPrepareEdgeLabel = "worldpack_prepare_edge";
    internal const string WorldPackCommitEdgeLabel = "worldpack_commit_edge";
    internal const string WorldPackReleaseReversedEdgeLabel = "worldpack_release_reversed_edge";

    // Where a prepare call starts its cell work and its attribute copy; a cost probe brackets them.
    internal const string PrepareBeginLookupsLabelPrefix = "nes_packed_edge_begin_lookups";
    internal const string PrepareAttributesLabelPrefix = "nes_packed_edge_prepare_attributes";

    // Where a column's one-call prepare starts.
    internal const string PrepareWholeColumnLabel = "nes_packed_edge_prepare_whole_column";

    // A static band's commit (ADR 0015, migration step 5): the main thread readies the columns before the
    // frame wait, the vertical blank writes them, and the bookkeeping settles them after its last write.
    internal const string StageStaticColumnsLabel = "nes_packed_stage_static_columns";
    internal const string SettleStaticColumnsLabel = "nes_packed_settle_static_columns";

    // Where the unrolled writes of one static-band column start; a cost probe brackets the call.
    internal const string CommitStaticColumnLabel = "nes_packed_commit_static_column";

    private const string SettleStaticColumnLabel = "nes_packed_settle_static_column";

    /// <summary>The vertical blank's commit of up to <paramref name="maximumColumns"/> readied static-band columns.</summary>
    internal static string CommitStaticColumnsLabel(int maximumColumns) => $"nes_packed_commit_static_columns_{maximumColumns}";

    internal void Emit(
        INesCodeBuilder builder,
        INesHardwarePrimitives hardware,
        NesWorldPackRuntimePlan plan,
        NesPackedColumnCommit? columnCommit,
        bool preparesColumns,
        NesPackedBlankColumns blankColumns,
        Portable2DNesRam.WorldActivationBlock? activation,
        NesStaticColumnCommitRoutines? staticColumnCommits = null,
        bool emitsColumnAnimationTables = false,
        NesPackedWrappedAttributes? wrappedAttributes = null,
        bool usesSeparateTables = false,
        bool hasStraddlingVisualPlanes = false)
    {
        var commitRoutines = staticColumnCommits ?? new NesStaticColumnCommitRoutines([], DrainedQueueCount: null);
        // Only a camera that keeps a lead requests columns, so another one never has one pending: it prepares
        // none, and without a band its frame boundary's commit finds none either.
        if (columnCommit is null)
        {
            builder.Label(WorldPackCommitEdgeLabel);
        }

        if (columnCommit is { } prepared && preparesColumns)
        {
            EmitPrepareEdge(builder, hardware, plan, prepared, blankColumns, activation, emitsColumnAnimationTables, commitRoutines.TracksWindowColumn, wrappedAttributes, usesSeparateTables, hasStraddlingVisualPlanes);
        }
        else
        {
            builder.Label(WorldPackPrepareEdgeLabel);
            builder.LoadAImmediate((byte)WorldPackRuntimeResult.Miss);
            builder.Return();
        }

        if (columnCommit is { } commit)
        {
            EmitStaticColumnCommit(builder, plan, commit, commitRoutines);
        }

        EmitReleaseReversedEdges(builder);
    }

    private void EmitReleaseReversedEdges(INesCodeBuilder builder)
    {
        builder.Label(WorldPackReleaseReversedEdgeLabel);
        EmitReleaseReversedSlot(builder, Packed.Slot0, "nes_packed_reverse_slot_0");
        EmitReleaseReversedSlot(builder, Packed.Slot1, "nes_packed_reverse_slot_1");
        builder.LoadAImmediate((byte)WorldPackRuntimeResult.Success);
        builder.Return();
    }

    private void EmitReleaseReversedSlot(INesCodeBuilder builder, ushort slot, string prefix)
    {
        var checkResident = builder.CreateLabel($"{prefix}_check_resident");
        var checkTags = builder.CreateLabel($"{prefix}_check_tags");
        var done = builder.CreateLabel($"{prefix}_done");
        builder.LoadAAbsolute(checked((ushort)(slot + NesPackedCameraRuntime.StateOffset)));
        builder.CompareImmediate(NesPackedCameraRuntime.Preparing);
        builder.JumpIf(0xD0, checkResident);
        builder.JumpAbsolute(checkTags);
        builder.Label(checkResident);
        builder.CompareImmediate(NesPackedCameraRuntime.Resident);
        builder.JumpIf(0xD0, done);
        builder.Label(checkTags);
        builder.LoadAAbsolute(checked((ushort)(slot + NesPackedCameraRuntime.AxisOffset)));
        builder.CompareAbsolute(Packed.CommitAxis);
        builder.JumpIf(0xD0, done);
        builder.LoadAAbsolute(checked((ushort)(slot + NesPackedCameraRuntime.DirectionOffset)));
        builder.CompareAbsolute(Packed.CommitDirection);
        builder.JumpIf(0xF0, done);
        builder.LoadAImmediate(NesPackedCameraRuntime.Released);
        builder.StoreAAbsolute(checked((ushort)(slot + NesPackedCameraRuntime.StateOffset)));
        builder.Label(done);
    }

    // Static column band commit (ADR 0015, migration step 5). The band always lands on the same
    // nametable rows, so both the nametable split and the attribute rows are known while emitting.
    // Selecting the slot and validating it against the pending descriptor run on the main thread
    // before the frame wait (the stage), the vertical blank writes the readied columns, unrolled
    // straight into PPUDATA, and the counters move after its last write (the settling), so two
    // columns fit one vertical blank beside the OAM DMA.
    private void EmitStaticColumnCommit(
        INesCodeBuilder builder,
        NesWorldPackRuntimePlan plan,
        NesPackedColumnCommit columnCommit,
        NesStaticColumnCommitRoutines routines)
    {
        EmitStageStaticColumns(builder, routines.DrainedQueueCount, routines.QueueFilter, pairs: routines.PairFold is not null);
        foreach (var columns in routines.Commits.Append(1).Distinct().Order())
        {
            EmitCommitStaticColumns(builder, plan, columns);
        }

        EmitCommitStaticColumnWrites(builder, plan, columnCommit);
        EmitSettleStaticColumns(builder, columnCommit, routines.PairFold, routines.TracksWindowColumn);

        // One call commits the pending column, the commit edge's contract for a caller outside a frame
        // boundary.
        var miss = builder.CreateLabel("nes_packed_commit_static_miss");
        builder.Label(WorldPackCommitEdgeLabel);
        builder.CallSubroutine(StageStaticColumnsLabel);
        builder.LoadAAbsolute(Packed.ReadyColumns);
        builder.BranchRelative(0xF0, miss); // BEQ
        builder.CallSubroutine(CommitStaticColumnsLabel(1));
        builder.CallSubroutine(SettleStaticColumnsLabel);
        builder.LoadAImmediate((byte)WorldPackRuntimeResult.Success);
        builder.Return();
        builder.Label(miss);
        builder.LoadAImmediate((byte)WorldPackRuntimeResult.Miss);
        builder.Return();
    }

    // Main thread, before the frame wait: the slot that holds the pending column, validated as the
    // vertical blank's commit edge used to validate it, sets its bit in ReadyColumns; and, for a program
    // that changes tiles, whether this vertical blank drains the collectible queue: when no column is
    // ready, or once the queue has waited DrainWaitFrames frame waits. A camera that keeps a lead then
    // flags the queued writes this drain must skip (ADR 0015, migration step 6).
    //
    // A lead that prepares its columns in pairs (#1589) leaves both slots resident only for a pair: the
    // pending column in slot 0, which the lead prepares when no column is pending and so both slots are
    // free, and the column after it in slot 1. Both become ready, slot 0 first, so a vertical blank that
    // commits one column commits the pending one.
    private void EmitStageStaticColumns(INesCodeBuilder builder, ushort? drainedQueueCount, string? queueFilter, bool pairs)
    {
        var notReady = builder.CreateLabel("nes_packed_stage_not_ready");
        void EmitEnd()
        {
            if (queueFilter is null)
            {
                builder.Return();
            }
            else
            {
                builder.JumpAbsolute(queueFilter);
            }
        }

        builder.Label(StageStaticColumnsLabel);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Packed.ReadyColumns);

        // A static band's slot becomes Resident in the request that stores its pending descriptor, so with no
        // column pending no slot holds one to commit.
        builder.LoadAAbsolute(Packed.PendingAxes);
        builder.AndImmediate(NesPackedCameraRuntime.Column);
        builder.JumpIf(0xF0, notReady); // BEQ
        var slot0State = checked((ushort)(Packed.SlotMetadata(0) + NesPackedCameraRuntime.StateOffset));
        var slot1State = checked((ushort)(Packed.SlotMetadata(1) + NesPackedCameraRuntime.StateOffset));
        var selected = builder.CreateLabel("nes_packed_stage_selected");
        var select = builder.CreateLabel("nes_packed_stage_select");
        if (pairs)
        {
            builder.LoadAAbsolute(slot0State);
            builder.CompareImmediate(NesPackedCameraRuntime.Resident);
            builder.BranchRelative(0xD0, select); // BNE
            builder.LoadAAbsolute(slot1State);
            builder.CompareImmediate(NesPackedCameraRuntime.Resident);
            builder.BranchRelative(0xD0, select); // BNE
            builder.LoadAImmediate(0); // a pair: the pending column is slot 0's
            builder.StoreAAbsolute(Packed.SelectedSlot);
            builder.JumpAbsolute(selected);
        }

        builder.Label(select);
        EmitSelectSlotForCommit(builder, notReady);
        builder.Label(selected);
        EmitLoadPendingExpectedTags(builder);
        EmitValidateSelectedSlot(builder, notReady);
        EmitValidatePayloadLength(builder, notReady);
        builder.LoadAAbsolute(Packed.CommitAxis);
        builder.CompareImmediate(NesPackedCameraRuntime.Column);
        builder.JumpIf(0xD0, notReady);
        builder.LoadXAbsolute(Packed.SelectedSlot);
        builder.IncrementX(); // slot 0 -> bit 0, slot 1 -> bit 1
        builder.StoreXAbsolute(Packed.ReadyColumns);
        if (pairs)
        {
            // Slot 0 ready with slot 1 resident: the pair's second column is ready too.
            builder.DecrementX();
            builder.BranchRelative(0xD0, notReady); // BNE: slot 1 holds the pending column
            builder.LoadAAbsolute(slot1State);
            builder.CompareImmediate(NesPackedCameraRuntime.Resident);
            builder.BranchRelative(0xD0, notReady); // BNE
            builder.LoadAImmediate(3);
            builder.StoreAAbsolute(Packed.ReadyColumns);
        }

        builder.Label(notReady);
        if (drainedQueueCount is { } queueCount)
        {
            var queued = builder.CreateLabel("nes_packed_stage_drain_queued");
            var due = builder.CreateLabel("nes_packed_stage_drain_due");
            builder.LoadAAbsolute(queueCount);
            builder.BranchRelative(0xD0, queued); // BNE
            builder.StoreAAbsolute(Packed.DrainWait);
            builder.Return();
            builder.Label(queued);
            builder.LoadAAbsolute(Packed.DrainWait);
            builder.AndImmediate(0x7F);
            builder.CompareImmediate(NesPackedCameraRuntime.DrainWaitFrames);
            builder.BranchRelative(0xB0, due); // BCS: it waited a vertical blank the animation took
            builder.AddImmediate(1); // carry clear
            builder.CompareImmediate(NesPackedCameraRuntime.DrainWaitFrames);
            builder.BranchRelative(0xB0, due); // BCS: this is its last wait
            builder.LoadXAbsolute(Packed.ReadyColumns);
            builder.BranchRelative(0xF0, due); // BEQ: no column takes this vertical blank
            builder.StoreAAbsolute(Packed.DrainWait);
            EmitEnd();
            builder.Label(due);
            builder.OrImmediate(0x80);
            builder.StoreAAbsolute(Packed.DrainWait);
        }

        EmitEnd();
    }

    // Vertical blank: up to maximumColumns readied columns, slot 0's first; then the pending column is
    // in the nametables, so its axis is no longer pending. The second column of a pair that a one-column
    // commit leaves goes pending again in the settling (#1589).
    private void EmitCommitStaticColumns(INesCodeBuilder builder, NesWorldPackRuntimePlan plan, int maximumColumns)
    {
        var done = builder.CreateLabel("nes_packed_commit_static_done");
        var second = builder.CreateLabel("nes_packed_commit_static_second");
        var committed = builder.CreateLabel("nes_packed_commit_static_committed");
        var payloadStride = checked((byte)(plan.Layout.EdgeSlots[1].Start - plan.Layout.EdgeSlots[0].Start));
        builder.Label(CommitStaticColumnsLabel(maximumColumns));
        builder.LoadAAbsolute(Packed.ReadyColumns);
        builder.BranchRelative(0xF0, done); // BEQ: no column is ready
        builder.Emit(0x2C, 0x02, 0x20); // BIT $2002: reset the shared PPUSCROLL/PPUADDR write latch
        builder.ShiftRightA();
        builder.BranchRelative(0x90, second); // BCC: slot 0 is not ready
        EmitCallStaticColumnWrites(builder, slot: 0, payloadOffset: 0);
        if (maximumColumns == 1)
        {
            builder.JumpAbsolute(committed);
        }

        builder.Label(second);
        builder.LoadAAbsolute(Packed.ReadyColumns);
        builder.AndImmediate(2);
        builder.BranchRelative(0xF0, committed); // BEQ: slot 1 is not ready
        EmitCallStaticColumnWrites(builder, slot: 1, payloadOffset: payloadStride);
        builder.Label(committed);
        EmitClearPendingAxis(builder, NesPackedCameraRuntime.Column);
        builder.Label(done);
        builder.Return();
    }

    // The slot becomes Released with its column's last write; the settling counts it.
    private void EmitCallStaticColumnWrites(INesCodeBuilder builder, int slot, byte payloadOffset)
    {
        builder.LoadYImmediate(slot * NesPackedCameraRuntime.SlotMetadataBytes);
        builder.LoadXImmediate(payloadOffset);
        builder.CallSubroutine(CommitStaticColumnLabel);
        builder.LoadAImmediate(NesPackedCameraRuntime.Released);
        builder.StoreAAbsolute(checked((ushort)(Packed.SlotMetadata(slot) + NesPackedCameraRuntime.StateOffset)));
    }

    // One column's writes, Y the slot's metadata offset and X its payload offset. Every destination
    // address is a compile-time constant combined with two fields of the slot's target, the horizontal
    // nametable select (bit 5) and the column, decoded once into zero page so each address byte costs
    // an immediate load and an ORA of a disjoint bit field.
    private void EmitCommitStaticColumnWrites(
        INesCodeBuilder builder,
        NesWorldPackRuntimePlan plan,
        NesPackedColumnCommit columnCommit)
    {
        var slot0Start = plan.Layout.EdgeSlots[0].Start;
        var target = checked((ushort)(Packed.Slot0 + NesPackedCameraRuntime.TargetOffset));

        // The zero-page scratch the target is decoded into: the horizontal nametable select as bit 2 of the
        // high address byte, the tile column and the attribute column.
        var select = NesLoweringMemory.Runtime.ByteScratch;
        var tileColumn = NesLoweringMemory.Runtime.IndexScratch;
        var attributeColumn = NesLoweringMemory.Runtime.ExpressionScratch;
        builder.Label(CommitStaticColumnLabel);
        builder.LoadAAbsoluteY(target);
        builder.AndImmediate(0x20);
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.StoreAZeroPage(select);
        builder.LoadAAbsoluteY(target);
        builder.AndImmediate(0x1F);
        builder.StoreAZeroPage(tileColumn);
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.StoreAZeroPage(attributeColumn);
        builder.LoadAImmediate(0x8C);  // NMI enabled, sprite table $1000, PPUDATA increments vertically by 32.
        builder.StoreAAbsolute(0x2000);

        foreach (var run in columnCommit.TileRuns)
        {
            var address = TileRowAddress(run.Row);
            builder.LoadAImmediate(checked((byte)(address >> 8)));
            builder.OrZeroPage(select);
            builder.StoreAAbsolute(0x2006);
            if ((address & 0xFF) == 0)
            {
                builder.LoadAZeroPage(tileColumn);
            }
            else
            {
                builder.LoadAImmediate(checked((byte)(address & 0xFF)));
                builder.OrZeroPage(tileColumn);
            }

            builder.StoreAAbsolute(0x2006);
            for (var offset = 0; offset < run.Rows; offset++)
            {
                builder.LoadAAbsoluteX(checked((ushort)(slot0Start + run.PayloadIndex + offset)));
                builder.StoreAAbsolute(0x2007);
            }
        }

        // Each tile PPUADDR pair leaves the shared PPUSCROLL/PPUADDR latch in its first-write phase,
        // so the attribute stream can continue without a second PPUSTATUS read.
        builder.LoadAImmediate(0x88);  // Restore sprite table $1000 and horizontal PPUDATA increment before sparse attributes.
        builder.StoreAAbsolute(0x2000);
        NesPackedCameraRuntime.EmitCommitAttributeGroups(
            builder,
            columnCommit.AttributeGroups,
            checked((ushort)(slot0Start + NesPackedCameraRuntime.AttributeStagingOffset)),
            select,
            attributeColumn);
        builder.Return();
    }

    // Main thread, after the vertical blank's last PPU and OAM write: the counters of each readied column
    // the vertical blank committed, which it left Released, then no column is ready any more.
    //
    // A pair (#1589) whose first column the vertical blank committed hands the pending descriptor to its
    // second: the window folds the first, which the commit took off the pending axis, and the descriptor
    // takes the second's column, window column and ring target, its other fields being the first's. The
    // second stays pending when the vertical blank had room for one column only; otherwise the window folds
    // it as it folds any committed column.
    private void EmitSettleStaticColumns(INesCodeBuilder builder, NesPackedColumnCommit columnCommit, string? pairFold, bool tracksWindowColumn)
    {
        builder.Label(SettleStaticColumnsLabel);
        for (var slot = 0; slot < NesPackedCameraRuntime.SlotCount; slot++)
        {
            var next = builder.CreateLabel("nes_packed_settle_static_next");
            builder.LoadAAbsolute(Packed.ReadyColumns);
            builder.AndImmediate(1 << slot);
            builder.BranchRelative(0xF0, next); // BEQ: not readied
            builder.LoadAAbsolute(checked((ushort)(Packed.SlotMetadata(slot) + NesPackedCameraRuntime.StateOffset)));
            builder.CompareImmediate(NesPackedCameraRuntime.Released);
            builder.BranchRelative(0xD0, next); // BNE: not committed in this vertical blank
            builder.CallSubroutine(SettleStaticColumnLabel);
            builder.Label(next);
        }

        if (pairFold is not null)
        {
            var settled = builder.CreateLabel("nes_packed_settle_pair_done");
            var slot1 = Packed.SlotMetadata(1);
            var pending = Packed.PendingColumn;
            builder.LoadAAbsolute(Packed.ReadyColumns);
            builder.CompareImmediate(3);
            builder.BranchRelative(0xD0, settled); // BNE: no pair was ready
            builder.LoadAAbsolute(checked((ushort)(Packed.SlotMetadata(0) + NesPackedCameraRuntime.StateOffset)));
            builder.CompareImmediate(NesPackedCameraRuntime.Released);
            builder.BranchRelative(0xD0, settled); // BNE: the vertical blank committed neither
            builder.CallSubroutine(pairFold);
            int[] handed = tracksWindowColumn
                ? [NesPackedCameraRuntime.WorldEdgeLowOffset, NesPackedCameraRuntime.WorldEdgeHighOffset, NesPackedCameraRuntime.TargetOffset, NesPackedCameraRuntime.WindowColumnOffset]
                : [NesPackedCameraRuntime.WorldEdgeLowOffset, NesPackedCameraRuntime.WorldEdgeHighOffset, NesPackedCameraRuntime.TargetOffset];
            foreach (var offset in handed)
            {
                builder.LoadAAbsolute(checked((ushort)(slot1 + offset)));
                builder.StoreAAbsolute(checked((ushort)(pending + offset)));
            }

            builder.LoadAAbsolute(checked((ushort)(slot1 + NesPackedCameraRuntime.StateOffset)));
            builder.CompareImmediate(NesPackedCameraRuntime.Released);
            builder.BranchRelative(0xF0, settled); // BEQ: the second is committed too
            builder.LoadAAbsolute(Packed.PendingAxes);
            builder.OrImmediate(NesPackedCameraRuntime.Column);
            builder.StoreAAbsolute(Packed.PendingAxes);
            builder.Label(settled);
        }

        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Packed.ReadyColumns);
        builder.Return();

        builder.Label(SettleStaticColumnLabel);
        builder.LoadAImmediate(NesPackedCameraRuntime.Row);
        builder.StoreAAbsolute(Packed.NextAxis);
        builder.Return();
    }

    // Nametable address of the first tile of a four-screen row. The low five bits are always
    // clear, so a tile column can be merged in with ORA; bit 2 of the high byte is always clear,
    // so the horizontal nametable select can be merged in the same way.
    private int TileRowAddress(int row) =>
        0x2000
        + row / NesPackedCameraRuntime.NameTableRows * 0x800
        + row % NesPackedCameraRuntime.NameTableRows * 32;

    private void EmitSelectSlotForCommit(INesCodeBuilder builder, string invalid)
    {
        var slot0Resident = builder.CreateLabel("nes_packed_select_slot_0_resident");
        var bothResident = builder.CreateLabel("nes_packed_select_both_resident");
        var desiredReady = builder.CreateLabel("nes_packed_select_desired_ready");
        var selectSlot0 = builder.CreateLabel("nes_packed_select_slot_0");
        var selectSlot1 = builder.CreateLabel("nes_packed_select_slot_1");
        var done = builder.CreateLabel("nes_packed_select_done");

        builder.LoadAAbsolute(checked((ushort)(Packed.Slot0 + NesPackedCameraRuntime.StateOffset)));
        builder.CompareImmediate(NesPackedCameraRuntime.Resident);
        builder.JumpIf(0xF0, slot0Resident);
        builder.LoadAAbsolute(checked((ushort)(Packed.Slot1 + NesPackedCameraRuntime.StateOffset)));
        builder.CompareImmediate(NesPackedCameraRuntime.Resident);
        builder.JumpIf(0xF0, selectSlot1);
        builder.JumpAbsolute(invalid);

        builder.Label(slot0Resident);
        builder.LoadAAbsolute(checked((ushort)(Packed.Slot1 + NesPackedCameraRuntime.StateOffset)));
        builder.CompareImmediate(NesPackedCameraRuntime.Resident);
        builder.JumpIf(0xF0, bothResident);
        builder.JumpAbsolute(selectSlot0);

        builder.Label(bothResident);
        builder.LoadAAbsolute(Packed.NextAxis);
        builder.JumpIf(0xD0, desiredReady);
        builder.LoadAImmediate(NesPackedCameraRuntime.Column);
        builder.Label(desiredReady);
        builder.CompareAbsolute(checked((ushort)(Packed.Slot0 + NesPackedCameraRuntime.AxisOffset)));
        builder.JumpIf(0xF0, selectSlot0);
        builder.JumpAbsolute(selectSlot1);

        builder.Label(selectSlot0);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Packed.SelectedSlot);
        builder.JumpAbsolute(done);
        builder.Label(selectSlot1);
        builder.LoadAImmediate(1);
        builder.StoreAAbsolute(Packed.SelectedSlot);
        builder.Label(done);
    }

    private void EmitLoadPendingExpectedTags(INesCodeBuilder builder)
    {
        var done = builder.CreateLabel("nes_packed_pending_tags_done");
        builder.LoadAAbsolute(Packed.PendingAxes);
        builder.JumpIf(0xF0, done);
        builder.LoadAImmediate(Packed.PendingColumn & 0xFF);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.LoadAImmediate(Packed.PendingColumn >> 8);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        var slotMap = NesPackedCameraRuntime.SlotMap;
        foreach (var field in slotMap.InSlotOrder(PackedCameraSlotSchema.DescriptorFields))
        {
            builder.LoadYImmediate(slotMap.OffsetOf(field));
            builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
            builder.StoreAAbsolute(Packed.StagingAddress(field));
        }

        builder.Label(done);
    }

    private void EmitClearPendingAxis(INesCodeBuilder builder, byte axis)
    {
        builder.LoadAAbsolute(Packed.PendingAxes);
        builder.AndImmediate(axis == NesPackedCameraRuntime.Column ? 0xFE : 0xFD);
        builder.StoreAAbsolute(Packed.PendingAxes);
    }

    private void EmitValidateSelectedSlot(INesCodeBuilder builder, string invalid)
    {
        var slot1 = builder.CreateLabel("nes_packed_validate_slot_1");
        var validate = builder.CreateLabel("nes_packed_validate_tags");
        builder.LoadAAbsolute(Packed.SelectedSlot);
        builder.CompareImmediate(1);
        builder.JumpIf(0xF0, slot1);
        builder.LoadAImmediate(Packed.Slot0 & 0xFF);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.LoadAImmediate(Packed.Slot0 >> 8);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.JumpAbsolute(validate);
        builder.Label(slot1);
        builder.LoadAImmediate(Packed.Slot1 & 0xFF);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.LoadAImmediate(Packed.Slot1 >> 8);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.Label(validate);
        builder.LoadYImmediate(NesPackedCameraRuntime.StateOffset);
        builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
        builder.CompareImmediate(NesPackedCameraRuntime.Resident);
        builder.JumpIf(0xD0, invalid);
        var slotMap = NesPackedCameraRuntime.SlotMap;
        foreach (var field in slotMap.ValidatedFields)
        {
            EmitCompareIndirectMetadata(builder, slotMap.OffsetOf(field), Packed.StagingAddress(field), invalid);
        }
    }

    private void EmitCompareIndirectMetadata(INesCodeBuilder builder, int offset, ushort expectedAddress, string invalid)
    {
        builder.LoadYImmediate(offset);
        builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
        builder.CompareAbsolute(expectedAddress);
        builder.JumpIf(0xD0, invalid);
    }

    // A column prepares in one call (NesPackedWholeColumnPrepareEmitter): the request claims a free
    // slot, the column is staged into it, and the slot turns resident or is released on failure.
    private void EmitPrepareEdge(
        INesCodeBuilder builder,
        INesHardwarePrimitives hardware,
        NesWorldPackRuntimePlan plan,
        NesPackedColumnCommit columnCommit,
        NesPackedBlankColumns blankColumns,
        Portable2DNesRam.WorldActivationBlock? activation,
        bool emitsColumnAnimationTables,
        bool tracksWindowColumn,
        NesPackedWrappedAttributes? wrappedAttributes,
        bool usesSeparateTables,
        bool hasStraddlingVisualPlanes)
    {
        // Preparation walks the request without wrapping; an out-of-world column is a bounds error, or blank where
        // the camera walks past a narrow active scene that shows once.
        NesPackedCameraRuntime.SlotMap.RequireEdgeIteration(PackedCameraEdgeIteration.InsideWorld, "edge preparation");
        var selectSlot0 = builder.CreateLabel("nes_packed_edge_select_slot_0");
        var selectSlot1 = builder.CreateLabel("nes_packed_edge_select_slot_1");
        var prepare = builder.CreateLabel("nes_packed_edge_prepare");
        var failed = builder.CreateLabel("nes_packed_edge_prepare_failed");
        var success = builder.CreateLabel("nes_packed_edge_prepare_success");
        var noSlot = builder.CreateLabel("nes_packed_edge_no_slot");
        var invalidRequest = builder.CreateLabel("nes_packed_edge_invalid_request");

        // The NES camera streams no packed rows: a request of any other axis is malformed.
        builder.Label(WorldPackPrepareEdgeLabel);
        builder.LoadAAbsolute(Packed.CommitAxis);
        builder.CompareImmediate(NesPackedCameraRuntime.Column);
        builder.JumpIf(0xD0, invalidRequest);
        EmitValidatePayloadLength(builder, invalidRequest);
        EmitJumpIfSlotAvailable(builder, Packed.Slot0, selectSlot0);
        EmitJumpIfSlotAvailable(builder, Packed.Slot1, selectSlot1);
        builder.JumpAbsolute(noSlot);

        builder.Label(selectSlot0);
        EmitSelectSlot(builder, plan.Layout.EdgeSlots[0], slot: 0);
        EmitInitializeSelectedMetadata(builder, Packed.Slot0, tracksWindowColumn);
        builder.JumpAbsolute(prepare);

        builder.Label(selectSlot1);
        EmitSelectSlot(builder, plan.Layout.EdgeSlots[1], slot: 1);
        EmitInitializeSelectedMetadata(builder, Packed.Slot1, tracksWindowColumn);

        builder.Label(prepare);
        EmitSetSelectedState(builder, NesPackedCameraRuntime.Preparing);
        builder.Label(builder.CreateLabel(PrepareBeginLookupsLabelPrefix));
        new NesPackedWholeColumnPrepareEmitter(packed, plan.Ram).Emit(builder, hardware, plan, columnCommit, blankColumns, activation, PrepareAttributesLabelPrefix, failed, success, emitsColumnAnimationTables, wrappedAttributes, usesSeparateTables, hasStraddlingVisualPlanes);

        builder.Label(failed);
        builder.StoreAAbsolute(Packed.Status);
        EmitSetSelectedState(builder, NesPackedCameraRuntime.Released);
        builder.LoadAAbsolute(Packed.Status);
        builder.Return();

        builder.Label(success);
        EmitSetSelectedState(builder, NesPackedCameraRuntime.Resident);
        builder.LoadAImmediate((byte)WorldPackRuntimeResult.Success);
        builder.Return();

        builder.Label(noSlot);
        builder.LoadAImmediate(NesPackedCameraRuntime.NoSlot);
        builder.Return();

        builder.Label(invalidRequest);
        builder.LoadAImmediate((byte)WorldPackRuntimeResult.Miss);
        builder.Return();
    }

    private void EmitJumpIfSlotAvailable(INesCodeBuilder builder, ushort slot, string target)
    {
        builder.LoadAAbsolute(checked((ushort)(slot + NesPackedCameraRuntime.StateOffset)));
        builder.CompareImmediate(NesPackedCameraRuntime.Empty);
        builder.JumpIf(0xF0, target);
        builder.CompareImmediate(NesPackedCameraRuntime.Released);
        builder.JumpIf(0xF0, target);
    }

    // The bound is the edge slot capacity, not the configured band: a request is rejected
    // only when it cannot physically be staged.
    private void EmitValidatePayloadLength(INesCodeBuilder builder, string invalid)
    {
        builder.LoadAAbsolute(Packed.CommitPayloadLength);
        builder.JumpIf(0xF0, invalid);
        builder.CompareImmediate(NesPackedCameraRuntime.MaximumColumnPayloadLength + 1);
        builder.JumpIf(0xB0, invalid);
    }

    private void EmitSelectSlot(INesCodeBuilder builder, RuntimeRamRange edge, int slot)
    {
        builder.LoadAImmediate(slot);
        builder.StoreAAbsolute(Packed.SelectedSlot);
        builder.LoadAImmediate(edge.Start & 0xFF);
        builder.StoreAAbsolute(Packed.DestinationLow);
        builder.LoadAImmediate(edge.Start >> 8);
        builder.StoreAAbsolute(Packed.DestinationHigh);
    }

    private void EmitInitializeSelectedMetadata(INesCodeBuilder builder, ushort metadata, bool tracksWindowColumn)
    {
        var slotMap = NesPackedCameraRuntime.SlotMap;
        foreach (var field in slotMap.InSlotOrder(PackedCameraSlotSchema.DescriptorFields))
        {
            EmitCopy(builder, Packed.StagingAddress(field), checked((ushort)(metadata + slotMap.OffsetOf(field))));
        }

        if (tracksWindowColumn)
        {
            EmitCopy(builder, Packed.CommitWindowColumn, checked((ushort)(metadata + NesPackedCameraRuntime.WindowColumnOffset)));
        }

        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(checked((ushort)(metadata + NesPackedCameraRuntime.CommitPhaseOffset)));
    }

    private void EmitSetSelectedState(INesCodeBuilder builder, byte state)
    {
        var slot1 = builder.CreateLabel("nes_packed_state_slot_1");
        var done = builder.CreateLabel("nes_packed_state_done");
        builder.LoadAAbsolute(Packed.SelectedSlot);
        builder.CompareImmediate(1);
        builder.JumpIf(0xF0, slot1);
        builder.LoadAImmediate(state);
        builder.StoreAAbsolute(checked((ushort)(Packed.Slot0 + NesPackedCameraRuntime.StateOffset)));
        builder.JumpAbsolute(done);
        builder.Label(slot1);
        builder.LoadAImmediate(state);
        builder.StoreAAbsolute(checked((ushort)(Packed.Slot1 + NesPackedCameraRuntime.StateOffset)));
        builder.Label(done);
    }

    private void EmitCopy(INesCodeBuilder builder, ushort source, ushort destination)
    {
        builder.LoadAAbsolute(source);
        builder.StoreAAbsolute(destination);
    }

}
