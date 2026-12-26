namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

using RetroSharp.Parser;
using RetroSharp.Sdk.Portable2D;

// The unpacked camera's commit: in a vertical blank, it streams the columns and rows the camera
// movement queued straight from the resident map, or, in a program whose tiles change, copies them
// from the slots camera_stage built them in (StagedEdges.cs).
internal sealed partial class Portable2DGameBoyCamera
{
    internal const string CommitLabel = "camera_commit";

    // A program that applies an unpacked camera that scrolls commits its queued edges in one routine, which the camera
    // application calls after its walk and every frame wait calls right after its publication (#3677).
    internal bool CommitsUnpackedCamera { get; }

    // camera_commit: streams the edges the camera's walk queued, each while the rest of the vertical blank holds it,
    // for the camera the boot sets up, as the other camera routines do. Changes every register.
    internal void EmitCommitRoutine()
    {
        if (!CommitsUnpackedCamera)
        {
            return;
        }

        var config = SetupCamera();
        EmitStageRoutine(config);
        builder.Label(CommitLabel);
        EmitCommitPendingStream(config);
        builder.Emit(0xC9); // RET
        EmitShownOnceSceneRowRoutine(config);
    }

    // An edge the camera application left queued commits first in the next vertical blank, before the frame wait's
    // jobs: the bounds admit an edge from CameraCommitStartLine, which the publication ends before, while the jobs, the
    // walk and anything else a program runs between its frame wait and the camera application may take the vertical
    // blank past it, so the edge would wait for ever (#3677).
    internal void EmitFrameWaitCommit() => builder.JumpAbsolute(0xCD, CommitLabel); // CALL

    // An axis that commits at least one edge hands the next VBlank to the other axis, so a
    // deferred second edge waits its turn instead of starving the other axis. An axis that
    // commits nothing keeps its turn.
    private void EmitCommitPendingStream(GameBoyCameraConfig config)
    {
        var takesTurns = CameraStep(config).EdgesTakeTurns;
        EmitForPendingStream(
            config,
            (queue, done) =>
            {
                EmitCommitPendingColumns(queue, config, done);
                if (takesTurns)
                {
                    builder.LoadAImmediate(PendingStreamRow);
                    builder.StoreA(Stream.PendingDiagonalNextStreamKind);
                }
            },
            (queue, done) =>
            {
                EmitCommitPendingRows(queue, config, done);
                if (takesTurns)
                {
                    builder.LoadAImmediate(PendingStreamColumn);
                    builder.StoreA(Stream.PendingDiagonalNextStreamKind);
                }
            });
    }

    // The edges the next vertical blank takes, which the commit streams and, before it, the stage builds: the columns
    // or the rows the one queue holds, or, where a column and a row wait together in a queue each, those of the axis
    // whose turn it is. Each emitter gets its axis's queue and the label past both axes.
    private void EmitForPendingStream(
        GameBoyCameraConfig config,
        Action<PendingEdgeQueue, string> emitColumns,
        Action<PendingEdgeQueue, string> emitRows)
    {
        var rowLabel = builder.CreateLabel("camera_pending_row");
        var doneLabel = builder.CreateLabel("camera_pending_done");
        if (CameraStep(config).EdgesTakeTurns)
        {
            var checkRowLabel = builder.CreateLabel("camera_pending_check_row");
            var columnLabel = builder.CreateLabel("camera_pending_column");
            builder.LoadA(Stream.PendingDiagonalColumnKind);
            builder.CompareImmediate(PendingStreamNone);
            builder.JumpAbsolute(0xCA, checkRowLabel); // JP Z,checkRowLabel
            builder.LoadA(Stream.PendingDiagonalRowKind);
            builder.CompareImmediate(PendingStreamNone);
            builder.JumpAbsolute(0xCA, columnLabel); // JP Z,columnLabel
            builder.LoadA(Stream.PendingDiagonalNextStreamKind);
            builder.CompareImmediate(PendingStreamRow);
            builder.JumpAbsolute(0xCA, rowLabel); // JP Z,rowLabel

            builder.Label(columnLabel);
            emitColumns(
                new PendingEdgeQueue(
                    Stream.PendingDiagonalColumnKind,
                    Ext.PendingDiagonalColumnCount,
                    Stream.PendingDiagonalColumnTarget,
                    Stream.PendingDiagonalColumnSource,
                    Ext.PendingDiagonalColumnSourceHigh,
                    Ext.PendingDiagonalColumnSecondTarget,
                    Ext.PendingDiagonalColumnSecondSource,
                    Ext.PendingDiagonalColumnSecondSourceHigh),
                doneLabel);
            builder.JumpAbsolute(doneLabel);

            builder.Label(checkRowLabel);
            builder.LoadA(Stream.PendingDiagonalRowKind);
            builder.CompareImmediate(PendingStreamNone);
            builder.JumpAbsolute(0xCA, doneLabel); // JP Z,doneLabel

            builder.Label(rowLabel);
            emitRows(
                new PendingEdgeQueue(
                    Stream.PendingDiagonalRowKind,
                    Ext.PendingDiagonalRowCount,
                    Stream.PendingDiagonalRowTarget,
                    Stream.PendingDiagonalRowSource,
                    null,
                    Ext.PendingDiagonalRowSecondTarget,
                    Ext.PendingDiagonalRowSecondSource,
                    null),
                doneLabel);
            builder.Label(doneLabel);
            return;
        }

        // The camera queues columns only where it moves horizontally and rows only where it moves vertically, so each
        // streamer is emitted only for its axis.
        var streamsColumns = Streaming.StreamsColumns;
        var streamsRows = ProgramQueuesRowStreaming();
        builder.LoadA(Stream.PendingStreamKind);
        builder.CompareImmediate(PendingStreamNone);
        builder.JumpAbsolute(0xCA, doneLabel);      // JP Z,doneLabel: nothing queued
        if (streamsColumns && streamsRows)
        {
            builder.CompareImmediate(PendingStreamRow);
            builder.JumpAbsolute(0xCA, rowLabel);   // JP Z,rowLabel
        }

        if (streamsColumns)
        {
            // Column crossing: the queued background and visible-world column(s).
            emitColumns(
                new PendingEdgeQueue(
                    Stream.PendingStreamKind,
                    Ext.PendingStreamCount,
                    Stream.PendingStreamTarget,
                    Stream.PendingStreamSource,
                    Ext.PendingStreamSourceHigh,
                    Ext.PendingStreamSecondTarget,
                    Ext.PendingStreamSecondSource,
                    Ext.PendingStreamSecondSourceHigh),
                doneLabel);
        }

        if (streamsRows)
        {
            if (streamsColumns)
            {
                builder.JumpAbsolute(doneLabel);
                builder.Label(rowLabel);
            }

            emitRows(
                new PendingEdgeQueue(
                    Stream.PendingStreamKind,
                    Ext.PendingStreamCount,
                    Stream.PendingStreamTarget,
                    Stream.PendingStreamSource,
                    null,
                    Ext.PendingStreamSecondTarget,
                    Ext.PendingStreamSecondSource,
                    null),
                doneLabel);
        }

        builder.Label(doneLabel);
    }

    // A staged column is copied from its slot and frees its list, which went into the slot before the vertical blank.
    private void EmitCommitPendingColumns(PendingEdgeQueue queue, GameBoyCameraConfig config, string nothingCommitted) =>
        EmitCommitPendingEdges(
            queue,
            (position, target, source, sourceHigh, noRoom) =>
            {
                if (StagesUnpackedColumns)
                {
                    EmitRequireVBlankRoom(StagedColumnCommitTCycleBound(config), noRoom);
                    EmitCopyStagedEdge(GameBoyPackedCameraRuntime.Column, UnpackedStagedEdge(position));
                    EmitCollectibleEdgeFree(source, ColumnWord(config) ? sourceHigh : null);
                    return;
                }

                EmitRequireVBlankRoom(ColumnEdgeCommitTCycleBound(config), noRoom);
                EmitVisibleWorldStreamColumnFromAddresses(target, source, sourceHigh!.Value, config, stage: null);
            },
            copySourceHigh: ColumnWord(config),
            nothingCommitted);

    // A row outside the scene, whose tilemap row has bit 7 set, is the blank tile in every column (#3640): the test
    // comes before the vertical blank's room for the row, so that each kind of row asks for its own. A staged row is
    // copied from its slot and frees its list.
    private void EmitCommitPendingRows(PendingEdgeQueue queue, GameBoyCameraConfig config, string nothingCommitted) =>
        EmitCommitPendingEdges(
            queue,
            (position, target, source, _, noRoom) =>
            {
                string? written = null;
                if (BlanksRowsPastScene)
                {
                    var inScene = builder.CreateLabel("camera_commit_row_in_scene");
                    written = builder.CreateLabel("camera_commit_row_written");
                    builder.LoadA(target);
                    builder.Emit(0x17); // RLA: bit 7, outside the scene, into the carry
                    builder.JumpAbsolute(0xD2, inScene); // JP NC
                    EmitRequireVBlankRoom(BlankRowCommitTCycles, noRoom);
                    builder.LoadA(target);
                    builder.JumpAbsolute(0xCD, BlankRowLabel); // CALL
                    builder.JumpAbsolute(written);
                    builder.Label(inScene);
                }

                if (StagesUnpackedRows)
                {
                    EmitRequireVBlankRoom(StagedRowCommitTCycleBound, noRoom);
                    EmitCopyStagedEdge(GameBoyPackedCameraRuntime.Row, UnpackedStagedEdge(position));
                    EmitCollectibleRowFree(source);
                }
                else
                {
                    EmitRequireVBlankRoom(RowEdgeCommitTCycleBound(config), noRoom);
                    EmitMapStreamRowFromSourceRowAddress(target, source, config, stage: null);
                }

                if (written is not null)
                {
                    builder.Label(written);
                }
            },
            copySourceHigh: false,
            nothingCommitted);

    // Streams the queued edge, and the second one when two are queued, each, with its place in the queue, only while
    // the rest of the vertical blank still holds it. A first edge that does not fit leaves the queue as it is
    // and jumps to `nothingCommitted`; a second edge that does not fit moves to the front of the
    // queue for a later VBlank. Edges keep their queued order.
    private void EmitCommitPendingEdges(
        PendingEdgeQueue queue,
        Action<int, ushort, ushort, ushort?, string> emitEdge,
        bool copySourceHigh,
        string nothingCommitted)
    {
        var drainedLabel = builder.CreateLabel("camera_commit_drained");
        var deferSecondLabel = builder.CreateLabel("camera_commit_defer_second");
        var doneLabel = builder.CreateLabel("camera_commit_edges_done");

        emitEdge(0, queue.Target, queue.Source, queue.SourceHigh, nothingCommitted);

        builder.LoadA(queue.Count);
        builder.CompareImmediate(PendingStreamDouble);
        builder.JumpAbsolute(0xC2, drainedLabel); // JP NZ,drainedLabel
        emitEdge(1, queue.SecondTarget, queue.SecondSource, queue.SecondSourceHigh, deferSecondLabel);
        builder.JumpAbsolute(drainedLabel);

        builder.Label(deferSecondLabel);
        EmitCopyByte(queue.SecondTarget, queue.Target);
        EmitCopyByte(queue.SecondSource, queue.Source);
        if (copySourceHigh && queue.SourceHigh is { } high && queue.SecondSourceHigh is { } secondHigh)
        {
            EmitCopyByte(secondHigh, high);
        }

        builder.LoadAImmediate(PendingStreamSingle);
        builder.StoreA(queue.Count);
        builder.JumpAbsolute(doneLabel);

        builder.Label(drainedLabel);
        builder.LoadAImmediate(PendingStreamNone);
        builder.StoreA(queue.Kind);
        builder.StoreA(queue.Count);
        builder.Label(doneLabel);
    }

    private readonly record struct PendingEdgeQueue(
        ushort Kind,
        ushort Count,
        ushort Target,
        ushort Source,
        ushort? SourceHigh,
        ushort SecondTarget,
        ushort SecondSource,
        ushort? SecondSourceHigh);
}
