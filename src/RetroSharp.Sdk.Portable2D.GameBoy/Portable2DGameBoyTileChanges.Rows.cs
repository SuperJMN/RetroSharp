namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Scene.Collect and SetTile under a camera that streams rows on the Game Boy (#1503, #3651). When the camera queues a
/// row, one of two row edge lists (<c>Portable2DGameBoyRam.CollectibleRows</c>)
/// takes the replacement tiles of the row's collected cells and the tiles of its changed cells, in the span of columns
/// the row streams. Either camera writes the list into the row's staged bytes before it commits, as it does a
/// column's list, which adds nothing to the vertical blank. Each world with collectibles gets three more ROM tables:
/// where each authored row's collectibles start, their indexes row by row and their authored columns.
///
/// The shared enqueue (<see cref="RetroSharp.Sdk.Portable2D.Z80Family.Z80FamilyRedrawQueue"/>) hands a write a call queues for a
/// cell of a queued row to the row's list, one for a cell of a queued column to the column's, and one for a cell of
/// both to both; only a cell the background holds, in neither, joins the queue, which carries the camera's top source
/// row with each write and drops one whose row the camera has since scrolled out of the tilemap
/// (<see cref="WorldCollectiblePlan.RowStaleness"/>). A column's list takes the cells of the rows the column streams,
/// counted from the camera's top source row.
///
/// When the camera queues its columns and rows apart (the packed camera always does) a column and a row wait together,
/// and the commit of either may write their shared cell last. So a row's list also goes into the list of each column
/// that waits, and a column's into the list of each row that waits, without writing a cell twice.
/// </summary>
internal sealed partial class Portable2DGameBoyTileChanges
{
    // The world rows the 32 tilemap rows hold at once under a camera that streams rows: the 19 a column holds and a
    // row above and below for staged slack.
    private const int CollectResidentRows = VisibleScreenTileHeight + 1 + 2;

    /// <summary>Whether the camera streams rows over a world whose tiles change (#1503, #3651).</summary>
    internal bool CollectStreamsRows => camera.CollectStreamsRows;

    // The rows above and below the camera's window that a column carries: a packed column carries one more on each
    // side so a diagonal step does not reveal an unpatched tile.
    private int CollectColumnRowSlack =>
        camera.UsesPackedCameraRuntime ? GameBoyWorldPackRuntimeEmitter.DiagonalColumnRowSlack : 0;

    // The 8x8 columns a streamed row's list covers: the plain row's 21, and, when columns and rows queue apart, one
    // more on each side, for a column that enters while the row waits; the packed row's staged span.
    private int CollectRowWindow =>
        camera.UsesPackedCameraRuntime
            ? GameBoyWorldPackRuntimeEmitter.RowPayloadTiles
            : ResidentColumns + (camera.QueuesDiagonalEdges ? 2 : 0);

    // The writes a streamed column's list holds at most: the most collected tiles a column of the program's worlds
    // holds, and the changed tiles a program that sets tiles keeps room for.
    private int CollectColumnListTiles => CollectPlan.MaxColumnTiles + (SetsTiles ? ColumnChangedTiles : 0);

    // The width the camera's column cursors wrap at: the world's, as the camera's initialisation takes it.
    private int CollectCameraMapWidth =>
        CameraSetup.MultiMap?.CompositeWidth ?? CameraSetup.SingleWorldWidth ?? 0;

    // A plain camera's queued row: the span of the 21 columns from the camera's left one, which it stages.
    internal void EmitCollectibleRowList(ushort targetRowAddress, ushort sourceRowAddress)
    {
        if (!CollectStreamsRows)
        {
            return;
        }

        Primitives.EmitScreenRowSpan();
        RowLists.EmitQueued(targetRowAddress, sourceRowAddress);
    }

    // A packed camera's queued row: the span its staged slot holds. A row outside the scene takes none
    // (EmitQueuePreparedPackedRow), and its commit frees none either, since the rows near the camera then are the
    // scene's first or the ones past its last, which no row outside it shares its low byte with (#3644).
    internal void EmitCollectiblePackedRowList(ushort targetRowAddress, ushort sourceRowAddress)
    {
        if (!CollectStreamsRows)
        {
            return;
        }

        Primitives.EmitWithPackedRowSpan(() => RowLists.EmitQueued(targetRowAddress, sourceRowAddress));
    }

    // A committed row: its list already went into the staged bytes, and goes free.
    internal void EmitCollectibleRowFree(ushort sourceRowAddress)
    {
        if (!CollectStreamsRows)
        {
            return;
        }

        RowLists.EmitPackedCommitted(sourceRowAddress);
    }

    // The rows the map data holds above the world, which the camera's row cursors count.
    private int CollectRowPadding => CameraSetup.MapRowPadding;

    private sealed partial class GameBoyTileChangePrimitives
    {
        // TargetColumn = a queued column's tilemap column: HL = the tilemap address of the 8x8 row `y` below the local
        // row at `row` when the column streams that row, from its first source row; otherwise jumps to `skip`. Keeps C.
        private void EmitCollectColumnRowPlace(ushort row, int y, string skip)
        {
            var relative = owner.ram.CollectibleRows?.Relative ?? Col.Scratch;
            var builder = owner.Builder;
            builder.LoadA(owner.camera.ColumnFirstSourceRowAddress);
            builder.LoadBFromA();
            builder.LoadA(row);
            if (y != 0)
            {
                builder.AddAImmediate(y);
            }

            builder.SubtractB();
            builder.StoreA(relative);
            EmitCollectRelativeInColumn(relative, skip);
            builder.LoadA(relative);
            builder.LoadEFromA();
            builder.LoadA(owner.camera.ColumnFirstTilemapRowAddress);
            builder.Emit(0x83); // ADD A,E
            builder.AndImmediate(BackgroundTileMapWidth - 1);
            builder.LoadEFromA();
            builder.JumpAbsolute(0xCD, CollectVramLabel); // CALL
        }

        // Falls through when the row at `relative` (a row less the column's first source row) is one a column streams:
        // the rows from its first source row the columns hold, and the rows a packed column carries above and below
        // them; otherwise jumps to `outside`. Keeps C, E and HL.
        private void EmitCollectRelativeInColumn(ushort relative, string outside)
        {
            var builder = owner.Builder;
            var slack = owner.CollectColumnRowSlack;
            builder.LoadA(owner.camera.ColumnRowCountAddress);
            if (slack != 0)
            {
                builder.AddAImmediate(2 * slack);
            }

            builder.LoadBFromA();
            builder.LoadA(relative);
            if (slack != 0)
            {
                builder.AddAImmediate(slack);
            }

            builder.CompareB();
            builder.JumpAbsolute(0xD2, outside); // JP NC
        }

        // A plain camera's queued row spans the 21 columns from the camera's left one.
        internal void EmitScreenRowSpan()
        {
            var cam = owner.ram.Camera.Required();
            var builder = owner.Builder;
            EmitRowSpanStart(cam.ScreenLeftColumn, owner.CollectWideCursor ? owner.ram.ExtendedCameraStreaming.Required().ScreenLeftColumnHigh : null);
            builder.LoadA(cam.LeftBackgroundColumn);
            builder.IncrementA();
            builder.AndImmediate(BackgroundTileMapWidth - 1);
            builder.StoreA(Rows.SpanTarget);
            builder.LoadAImmediate(owner.ResidentColumns);
            builder.StoreA(Rows.SpanLength);
        }

        // A packed camera's queued row spans what its prepared slot stages; with no slot prepared, nothing is queued.
        internal void EmitWithPackedRowSpan(Action emitQueued)
        {
            var packed = owner.ram.PackedCamera.Required();
            var builder = owner.Builder;
            var slot1 = builder.CreateLabel("collect_packed_row_slot1");
            var spanReady = builder.CreateLabel("collect_packed_row_span");
            var done = builder.CreateLabel("collect_packed_row_done");
            builder.LoadA(packed.PreparedSlot);
            builder.CompareImmediate(1);
            builder.JumpAbsolute(0xCA, slot1); // JP Z
            builder.Emit(0xB7); // OR A
            builder.JumpAbsolute(0xC2, done); // JP NZ: no slot
            EmitPackedRowSpan(GameBoyPackedCameraRuntime.SlotMetadata(packed, 0));
            builder.JumpAbsolute(spanReady);
            builder.Label(slot1);
            EmitPackedRowSpan(GameBoyPackedCameraRuntime.SlotMetadata(packed, 1));
            builder.Label(spanReady);
            emitQueued();
            builder.Label(done);
        }

        private void EmitPackedRowSpan(ushort metadata)
        {
            var builder = owner.Builder;
            EmitRowSpanStart(
                (ushort)(metadata + GameBoyPackedCameraRuntime.SlotMap.OffsetOf(PackedCameraSlotField.OrthogonalLow)),
                (ushort)(metadata + GameBoyPackedCameraRuntime.SlotMap.OffsetOf(PackedCameraSlotField.OrthogonalHigh)));
            builder.LoadA((ushort)(metadata + GameBoyPackedCameraRuntime.SlotMap.OffsetOf(PackedCameraSlotField.TargetStart)));
            builder.StoreA(Rows.SpanTarget);
            builder.LoadA((ushort)(metadata + GameBoyPackedCameraRuntime.SlotMap.OffsetOf(PackedCameraSlotField.PayloadLength)));
            builder.StoreA(Rows.SpanLength);
        }

        // The span's first column, a source column, as a local column of the active world.
        private void EmitRowSpanStart(ushort sourceLow, ushort? sourceHigh)
        {
            var builder = owner.Builder;
            if (owner.HasMultiMap)
            {
                var activation = owner.ram.WorldActivation.Required();
                builder.LoadA(activation.OriginTileXLow);
                builder.LoadBFromA();
                builder.LoadA(sourceLow);
                builder.SubtractB();
                builder.StoreA(Rows.SpanLow);
                builder.LoadA(activation.OriginTileXHigh);
                builder.LoadBFromA();
                if (sourceHigh is { } high)
                {
                    builder.LoadA(high);
                }
                else
                {
                    builder.LoadAImmediate(0); // keeps the borrow
                }

                builder.SbcB();
                builder.StoreA(Rows.SpanHigh);
                return;
            }

            builder.LoadA(sourceLow);
            builder.StoreA(Rows.SpanLow);
            if (sourceHigh is { } sourceHighAddress)
            {
                builder.LoadA(sourceHighAddress);
            }
            else
            {
                builder.XorA();
            }

            builder.StoreA(Rows.SpanHigh);
        }
    }
}
