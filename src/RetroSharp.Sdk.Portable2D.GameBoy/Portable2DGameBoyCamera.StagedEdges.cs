namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;
using RetroSharp.Z80Family.Sdk;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// The unpacked camera's staged edges (#4716). In a program whose tiles change, a column or a row the camera queued is
/// built in WRAM before the vertical blank, where its edge list goes into it (<c>collect_patch_slots</c>), and the
/// vertical blank only copies it: the list costs the vertical blank nothing, so it holds every collected and changed
/// cell the edge shows. The edge is staged in the slots the packed camera stages its own in
/// (<see cref="GameBoyPackedCameraRuntime.SlotMap"/>), which a program with the unpacked camera leaves unused, so the
/// edge lists and the copy are the packed camera's. A program that changes no tile has no list, and its commit streams
/// each edge straight from the map.
/// </summary>
internal sealed partial class Portable2DGameBoyCamera
{
    internal const string StageLabel = "camera_stage";

    // The tiles a slot's payload holds: an edge of the tilemap.
    private const int StagedEdgeBytes = BackgroundTileMapWidth;

    /// <summary>
    /// Whether the unpacked camera stages its columns: they have edge lists, which a program that changes tiles fills.
    /// </summary>
    internal bool StagesUnpackedColumns => CommitsUnpackedCamera && ChangesTiles;

    // Whether the unpacked camera stages its rows: they have edge lists, over a world whose tiles change.
    private bool StagesUnpackedRows => CommitsUnpackedCamera && CollectStreamsRows;

    // The slots the program's camera stages its edges in, which the edge lists are copied into before a commit: the
    // packed camera's, or the same metadata over two payloads of the staging range for the unpacked camera's.
    internal Z80FamilyPackedColumnSlots? StagedSlots =>
        usesPackedCameraRuntime
            ? new(
                GameBoyPackedCameraRuntime.SlotMap,
                Enumerable.Range(0, GameBoyPackedCameraRuntime.SlotCount)
                    .Select(slot => GameBoyPackedCameraRuntime.SlotMetadata(Packed, slot))
                    .ToArray(),
                setup.PackedEdgeSlotStarts,
                BackgroundTileMapWidth)
            : StagesUnpackedColumns
                ? new(
                    GameBoyPackedCameraRuntime.SlotMap,
                    Enumerable.Range(0, QueuedEdgesPerAxis).Select(position => UnpackedStagedEdge(position).Metadata).ToArray(),
                    Enumerable.Range(0, QueuedEdgesPerAxis).Select(position => UnpackedStagedEdge(position).Payload).ToArray(),
                    BackgroundTileMapWidth)
                : null;

    // The slot of the edge at a place of its queue, the first or the second: a vertical blank commits the edges of one
    // queue, so two slots hold them.
    private GameBoyStagedEdge UnpackedStagedEdge(int position) => new(
        StagedEdges.SlotMetadata(position),
        StagedEdges.Payload(position));

    // Each place that commits stages first, outside the vertical blank it commits in: the camera application, before
    // the vertical blank it waits for in a program without frame waits, and the frame wait, before its own.
    internal void EmitStageCall()
    {
        if (StagesUnpackedColumns)
        {
            builder.JumpAbsolute(0xCD, StageLabel); // CALL
        }
    }

    // camera_stage: on the main thread, the edges the next commit takes go into the slots, each from the map as the
    // camera holds it now, and then the edge lists into them. It runs again before every commit, so a staged edge that
    // waited shows the rows and columns the camera has since moved to and the cells changed since. Changes every
    // register.
    private void EmitStageRoutine(GameBoyCameraConfig config)
    {
        if (!StagesUnpackedColumns)
        {
            return;
        }

        if (StagedColumnRows(config) > StagedEdgeBytes)
        {
            throw new InternalCompilerError($"A Game Boy column of {StagedColumnRows(config)} rows does not fit the {StagedEdgeBytes} tiles a staged edge holds.");
        }

        builder.Label(StageLabel);
        EmitForPendingStream(
            config,
            (queue, _) => EmitForQueuedEdges(queue, (position, target, source, sourceHigh) =>
            {
                var edge = UnpackedStagedEdge(position);
                EmitVisibleWorldStreamColumnFromAddresses(target, source, sourceHigh!.Value, config, edge);
                EmitStagedEdgeResident(edge, GameBoyPackedCameraRuntime.Column, target, source, ColumnWord(config) ? sourceHigh : null);
            }),
            (queue, _) =>
            {
                if (!StagesUnpackedRows)
                {
                    return;
                }

                EmitForQueuedEdges(queue, (position, target, source, _) =>
                {
                    // A row outside the scene has no list, and its commit writes it blank (#3640).
                    var outside = builder.CreateLabel("camera_stage_row_outside");
                    if (BlanksRowsPastScene)
                    {
                        builder.LoadA(target);
                        builder.Emit(0x17); // RLA: bit 7, outside the scene, into the carry
                        builder.JumpAbsolute(0xDA, outside); // JP C
                    }

                    var edge = UnpackedStagedEdge(position);
                    EmitMapStreamRowFromSourceRowAddress(target, source, config, edge);
                    EmitStagedEdgeResident(edge, GameBoyPackedCameraRuntime.Row, target, source, sourceHigh: null);
                    builder.Label(outside);
                });
            });
        EmitCollectiblePatchSlots();
        builder.Emit(0xC9); // RET
    }

    // The queue's first edge, and its second when two are queued, each with its place in the queue.
    private void EmitForQueuedEdges(PendingEdgeQueue queue, Action<int, ushort, ushort, ushort?> emitEdge)
    {
        var single = builder.CreateLabel("camera_stage_single");
        emitEdge(0, queue.Target, queue.Source, queue.SourceHigh);
        builder.LoadA(queue.Count);
        builder.CompareImmediate(PendingStreamDouble);
        builder.JumpAbsolute(0xC2, single); // JP NZ
        emitEdge(1, queue.SecondTarget, queue.SecondSource, queue.SecondSourceHigh);
        builder.Label(single);
    }

    // A staged edge's identity, after its streamer left its tiles, first place and length: its axis, the source edge
    // its list names, and the tilemap column or row it is copied to. Resident, the lists' copy finds it.
    private void EmitStagedEdgeResident(GameBoyStagedEdge edge, byte axis, ushort target, ushort source, ushort? sourceHigh)
    {
        EmitCopyByte(target, edge.Field(PackedCameraSlotField.Target));
        EmitCopyByte(source, edge.Field(PackedCameraSlotField.WorldEdgeLow));
        if (sourceHigh is { } high)
        {
            builder.LoadA(high);
        }
        else
        {
            builder.XorA();
        }

        builder.StoreA(edge.Field(PackedCameraSlotField.WorldEdgeHigh));
        builder.LoadAImmediate(axis);
        builder.StoreA(edge.Field(PackedCameraSlotField.Axis));
        builder.LoadAImmediate(GameBoyPackedCameraRuntime.Resident);
        builder.StoreA(edge.Field(PackedCameraSlotField.State));
    }

    // A staged edge's first place along the tilemap, from the byte at the address, and its length, from A.
    private void EmitStagedEdgeSpan(GameBoyStagedEdge edge, ushort firstPlaceAddress)
    {
        builder.StoreA(edge.Field(PackedCameraSlotField.PayloadLength));
        EmitCopyByte(firstPlaceAddress, edge.Field(PackedCameraSlotField.TargetStart));
    }

    // In the vertical blank: a staged edge goes from its slot to the tilemap.
    private void EmitCopyStagedEdge(byte axis, GameBoyStagedEdge edge)
    {
        var done = builder.CreateLabel("camera_commit_staged_done");
        EmitLoadEdgeCopy(
            axis,
            edge.Field(PackedCameraSlotField.Target),
            edge.Field(PackedCameraSlotField.TargetStart),
            edge.Field(PackedCameraSlotField.PayloadLength));
        builder.LoadDe(edge.Payload);
        builder.Emit(0x78); // LD A,B
        builder.Emit(0xB7); // OR A
        builder.JumpAbsolute(0xCA, done); // JP Z: a column with no row in the scene
        EmitEdgeCopyLoop(axis, done);
        builder.Label(done);
    }

    // The rows a staged column holds at most: those a column streams, or the screen's and the one its fine scroll
    // shows, which a blank column outside a scene the screen shows once writes.
    private static int StagedColumnRows(GameBoyCameraConfig config) =>
        Math.Max(VisibleWorldStreamColumnRows(config), VisibleScreenTileHeight + 1);

    // EmitCopyStagedEdge up to its last tilemap write: EmitLoadEdgeCopy (a column's two loads and LD r,A around the
    // tile address, 40 more; a row's runs, 80 more), LD DE,nn, LD A,B, OR A and the JP Z that falls through, then the
    // copy.
    private static int StagedEdgeCopyTCycleBound(byte axis, int tiles) =>
        BackgroundTileAddressTCycles
        + (axis == GameBoyPackedCameraRuntime.Column ? 2 * (WramAccessTCycles + 4) : 2 * (WramAccessTCycles + 4) + 40)
        + 12 + 4 + 4 + 12
        + EdgeCopyLoopTCycles(axis, tiles);

    private int StagedColumnCommitTCycleBound(GameBoyCameraConfig config) =>
        StagedEdgeCopyTCycleBound(GameBoyPackedCameraRuntime.Column, StagedColumnRows(config));

    private static int StagedRowCommitTCycleBound => StagedEdgeCopyTCycleBound(GameBoyPackedCameraRuntime.Row, ResidentColumns);

    /// <summary>A slot an edge is staged in: its metadata and its tiles, one per place along the edge from its first.</summary>
    private readonly record struct GameBoyStagedEdge(ushort Metadata, ushort Payload)
    {
        internal ushort Field(PackedCameraSlotField field) =>
            checked((ushort)(Metadata + GameBoyPackedCameraRuntime.SlotMap.OffsetOf(field)));
    }
}
