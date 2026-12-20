namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;
using RetroSharp.Z80Family.Sdk;

using RetroSharp.Core;

// The Game Boy's camera cursors and edge queues, which the shared step and queue (Portable2DZ80FamilyCameraEdges) move and fill.
internal sealed partial class Portable2DGameBoyCamera
{
    // The edges an axis queue holds. Without diagonal streaming, columns and rows share one queue.
    private const int QueuedEdgesPerAxis = 2;

    private Portable2DZ80FamilyEdgeQueue SharedEdgeQueue =>
        new(Stream.PendingStreamKind, Ext.PendingStreamCount, QueuedEdgesPerAxis);

    private Portable2DZ80FamilyEdgeQueue DiagonalColumnQueue =>
        new(Stream.PendingDiagonalColumnKind, Ext.PendingDiagonalColumnCount, QueuedEdgesPerAxis);

    private Portable2DZ80FamilyEdgeQueue DiagonalRowQueue =>
        new(Stream.PendingDiagonalRowKind, Ext.PendingDiagonalRowCount, QueuedEdgesPerAxis);

    private GameBoyEdgeSlots SharedEdgeSlots => new(
        Stream.PendingStreamTarget,
        Ext.PendingStreamSecondTarget,
        Stream.PendingStreamSource,
        Ext.PendingStreamSecondSource,
        Ext.PendingStreamSourceHigh,
        Ext.PendingStreamSecondSourceHigh,
        null,
        null,
        null,
        null);

    private GameBoyEdgeSlots DiagonalColumnSlots => new(
        Stream.PendingDiagonalColumnTarget,
        Ext.PendingDiagonalColumnSecondTarget,
        Stream.PendingDiagonalColumnSource,
        Ext.PendingDiagonalColumnSecondSource,
        Ext.PendingDiagonalColumnSourceHigh,
        Ext.PendingDiagonalColumnSecondSourceHigh,
        usesPackedCameraRuntime ? Packed.PendingDiagonalColumnDirection : null,
        usesPackedCameraRuntime ? Packed.PendingDiagonalColumnSecondDirection : null,
        usesPackedCameraRuntime ? Packed.PendingDiagonalColumnSlot : null,
        usesPackedCameraRuntime ? Packed.PendingDiagonalColumnSecondSlot : null);

    private GameBoyEdgeSlots DiagonalRowSlots => new(
        Stream.PendingDiagonalRowTarget,
        Ext.PendingDiagonalRowSecondTarget,
        Stream.PendingDiagonalRowSource,
        Ext.PendingDiagonalRowSecondSource,
        null,
        null,
        usesPackedCameraRuntime ? Packed.PendingDiagonalRowDirection : null,
        usesPackedCameraRuntime ? Packed.PendingDiagonalRowSecondDirection : null,
        usesPackedCameraRuntime ? Packed.PendingDiagonalRowSlot : null,
        usesPackedCameraRuntime ? Packed.PendingDiagonalRowSecondSlot : null);

    private Portable2DZ80FamilyCameraEdges? cameraEdges;

    private Portable2DZ80FamilyCameraEdges CameraEdges => cameraEdges ??= new(CameraEdgePrimitives);

    private GameBoyCameraEdgePrimitives CameraEdgePrimitives => new(this);

    // The kind a queued column or row takes in its queue: the diagonal stream's queues hold one axis each.
    private byte ColumnEdgeKind => QueuesDiagonalEdges ? PendingStreamQueued : PendingStreamColumn;

    private byte RowEdgeKind => QueuesDiagonalEdges ? PendingStreamQueued : PendingStreamRow;

    // The queue and the slots of a column or a row: the diagonal stream queues each axis apart, else they share one.
    private Portable2DZ80FamilyEdgeQueue EdgeQueue(bool column) =>
        !QueuesDiagonalEdges ? SharedEdgeQueue : column ? DiagonalColumnQueue : DiagonalRowQueue;

    private GameBoyEdgeSlots EdgeSlots(bool column) =>
        !QueuesDiagonalEdges ? SharedEdgeSlots : column ? DiagonalColumnSlots : DiagonalRowSlots;

    // The edges an axis has queued, as its tile changes read them: a column's high source bytes only for a camera map
    // wider than 255 columns.
    internal Z80FamilyQueuedEdges QueuedEdges(bool column, bool wideCursor)
    {
        var queue = EdgeQueue(column);
        var slots = EdgeSlots(column);
        var wide = column && wideCursor;
        return new(
            queue.Kind,
            column ? ColumnEdgeKind : RowEdgeKind,
            slots.Source,
            wide ? slots.SourceHigh : null,
            queue.Count ?? throw new InternalCompilerError("A Game Boy edge queue holds two edges and their count."),
            PendingStreamDouble,
            slots.SecondSource,
            wide ? slots.SecondSourceHigh : null);
    }

    // The fields an edge keeps in its queue: its tilemap and source edges, and a column's high source byte for a
    // camera map wider than 255 columns; for the packed camera, its direction and the slot it was prepared in, and a
    // column's high source byte as 0 for a narrower map.
    private IReadOnlyList<Portable2DZ80FamilyEdgeField> QueuedEdgeFields(
        bool column,
        ushort target,
        ushort source,
        ushort? sourceHigh,
        byte? packedDirection = null)
    {
        var slots = EdgeSlots(column);
        var fields = new List<Portable2DZ80FamilyEdgeField>
        {
            new(slots.Target, slots.SecondTarget, target),
            new(slots.Source, slots.SecondSource, source),
        };
        if (column && slots.SourceHigh is { } high && (sourceHigh is not null || packedDirection is not null))
        {
            fields.Add(new(high, slots.SecondSourceHigh, sourceHigh));
        }

        if (packedDirection is { } direction)
        {
            const string Missing = "A packed edge is queued in a queue without direction and slot bytes.";
            fields.Add(new(
                slots.Direction ?? throw new InternalCompilerError(Missing),
                slots.SecondDirection ?? throw new InternalCompilerError(Missing),
                null,
                direction));
            fields.Add(new(
                slots.Slot ?? throw new InternalCompilerError(Missing),
                slots.SecondSlot ?? throw new InternalCompilerError(Missing),
                Packed.PreparedSlot));
        }

        return fields;
    }

    // Where one queue keeps the fields of its first edge and of its second.
    private sealed record GameBoyEdgeSlots(
        ushort Target,
        ushort SecondTarget,
        ushort Source,
        ushort SecondSource,
        ushort? SourceHigh,
        ushort? SecondSourceHigh,
        ushort? Direction,
        ushort? SecondDirection,
        ushort? Slot,
        ushort? SecondSlot);

    // The camera's cursors: the tilemap columns and rows of the edges, and the world columns and rows of the edges and
    // of the screen's left column, whose high bytes follow apart from them; a row's only where the rows are words
    // (BlanksRowsPastScene).
    private sealed class GameBoyCameraEdgePrimitives(Portable2DGameBoyCamera lowerer) : IPortable2DZ80FamilyCameraEdgePrimitives
    {
        private Portable2DZ80FamilyCameraCursor[] ColumnRing =>
        [
            new(lowerer.Cam.RightBackgroundColumn),
            new(lowerer.Cam.LeftBackgroundColumn),
        ];

        private Portable2DZ80FamilyCameraCursor[] ColumnSource =>
        [
            new(lowerer.Cam.ScreenLeftColumn, lowerer.Ext.ScreenLeftColumnHigh),
            new(lowerer.Cam.RightSourceColumn, lowerer.Ext.RightSourceColumnHigh),
            new(lowerer.Cam.LeftSourceColumn, lowerer.Ext.LeftSourceColumnHigh),
        ];

        private Portable2DZ80FamilyCameraCursor[] RowRing =>
        [
            new(lowerer.Cam.TopBackgroundRow),
            new(lowerer.Cam.BottomBackgroundRow),
        ];

        private Portable2DZ80FamilyCameraCursor[] RowSource =>
        [
            new(lowerer.Cam.TopSourceRow, lowerer.ram.CameraRowWords?.TopSourceRowHigh),
            new(lowerer.Cam.BottomSourceRow, lowerer.ram.CameraRowWords?.BottomSourceRowHigh),
        ];

        public IZ80FamilyCodeBuilder Builder => lowerer.builder;

        public Portable2DZ80FamilyCameraAxis Columns => new(ColumnRing, ColumnSource, lowerer.EdgeQueue(column: true));

        public Portable2DZ80FamilyCameraAxis Rows => new(RowRing, RowSource, lowerer.EdgeQueue(column: false));
    }
}
