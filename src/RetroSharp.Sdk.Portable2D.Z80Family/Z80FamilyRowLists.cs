namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// The edge lists of the rows a Z80-family camera queues over a world taller than the screen, emitted once for the
/// family (ADR 0016 D3.2) beside the column lists (<see cref="Z80FamilyColumnLists"/>), whose pieces they share through
/// <see cref="Z80FamilyEdgeLists"/>. When the camera queues a row, one of two lists (one, for a camera that commits a
/// row before it queues the next) takes the replacement tiles of the row's collected cells and the tiles of its changed
/// cells in the span of columns the row streams; a write a call queues for a cell of a queued row joins it too. A plain
/// camera's commit writes the list right after the row, in the same vertical blank; the patch of a camera that stages
/// its rows copies it into the row's staged bytes before the commit.
/// </summary>
/// <remarks>
/// When the camera streams diagonally a column and a row may wait together, and the commit of either may write their
/// shared cell last. So a row's write also joins the list of each column that waits, and a column's the list of each row
/// that waits (<see cref="CrossLabel"/>), without a list holding a cell twice (<see cref="PutLabel"/>); a camera that
/// commits a column and a row together, the row last, with a row span that includes the column's step, needs neither. The source row is a byte; the tilemap row a list's header keeps
/// is the one the target's camera computed, so a target whose tilemap wraps at another row count keeps that wrap in its
/// camera.
/// </remarks>
public sealed class Z80FamilyRowLists
{
    /// <summary>E = the source row the camera just queued, C = its tilemap row, the span in the layout's Span.</summary>
    public const string ListLabel = "collect_row_list";

    /// <summary>SourceRow = a source row: HL = the list that waits for it, carry set when none does. Keeps C, D and E.</summary>
    public const string FindLabel = "collect_row_find";

    public const string CellLabel = "collect_row_cell";
    public const string FillLabel = "collect_row_fill";
    public const string ApplyLabel = "collect_row_apply";
    public const string FreeLabel = "collect_row_free";

    /// <summary>HL = the count of a list, DE = a tilemap address, C = a tile, Capacity = the writes it holds at most: a
    /// write of that address the list holds takes the tile, else the write joins the list while it has room.</summary>
    public const string PutLabel = "collect_put";

    /// <summary>
    /// SourceRow, LocalColumn/High = a cell, the column lists' SourceLow/High = its source column, C = its tile: when a
    /// row waits for the cell's row, its list takes the write if the row's span holds the column, or the target's
    /// column cursors do. Sets Joined. Keeps C.
    /// </summary>
    public const string EnqueueLabel = "collect_enqueue_row";

    /// <summary>SourceRow = the row of a cell a column's list just took, AddressLow/High = its tilemap address, C = its
    /// tile: the list of a row that waits for that row takes it too.</summary>
    public const string CrossLabel = "collect_cross_row";

    public const string ChangeFillLabel = "settile_row_fill";

    // A list's header: its source row, its tilemap row, its span (four bytes) and its count; then its writes.
    private const int TargetRowOffset = 1;
    private const int SpanOffset = 2;

    // The byte of a list's count, from its first.
    private const int CountOffset = 6;

    /// <summary>The bytes of a list's header, before its writes.</summary>
    public const int HeaderBytes = CountOffset + 1;

    private readonly IZ80FamilyRowListPrimitives target;
    private readonly Z80FamilyTileChanges cells;
    private readonly Z80FamilyCollectibles? collectibles;
    private readonly bool changes;

    /// <param name="target">The target's lists, camera and tilemap.</param>
    /// <param name="cells">The tile-change emitter, whose layout and world table the fills read.</param>
    /// <param name="collectibles">The collectibles a queued row redraws, or none when the program collects nothing.</param>
    /// <param name="changes">Whether the program changes tiles, so a queued row redraws its changed cells.</param>
    public Z80FamilyRowLists(
        IZ80FamilyRowListPrimitives target,
        Z80FamilyTileChanges cells,
        Z80FamilyCollectibles? collectibles,
        bool changes)
    {
        this.target = target;
        this.cells = cells;
        this.collectibles = collectibles;
        this.changes = changes;
        if (CrossesColumns && target.RowLists.AddressLow is null)
        {
            throw new InternalCompilerError("A camera that queues rows apart crosses its rows' cells into the columns' lists, which needs the row lists' AddressLow.");
        }
    }

    private IZ80FamilyCodeBuilder Builder => cells.Builder;

    private Z80FamilyRowListLayout Rows => target.RowLists;

    private Z80FamilyColumnListLayout Columns => target.Lists;

    // Read only under a camera that crosses its rows' cells into the columns' lists, which the constructor checks has it.
    private ushort AddressLow => Rows.AddressLow!.Value;

    private Z80FamilyTileChangeLayout Cells => cells.Layout;

    // A camera that queues one row at a time and commits it before the next keeps one list, the first.
    private bool HasOneList => target.QueuedRows is null;

    // Whether a column and a row may wait for their commits together, so that a cell of either joins the other's list
    // too (CrossLabel): under a camera that queues its rows apart. A camera that keeps one list commits a column and a
    // row together (CommitsColumnAndRowTogether), the row after the column, and takes the row's span after the column's
    // step, so the row's list holds the cells they share and ends them right.
    private bool CrossesColumns => !HasOneList;

    private Z80FamilyEdgeListAxis Axis => AxisOf(Rows, Columns.Free, HasOneList);

    /// <summary>A world activation, and boot, free the lists.</summary>
    public static void EmitClear(IZ80FamilyCodeBuilder builder, Z80FamilyRowListLayout rows, byte free) =>
        Z80FamilyEdgeLists.EmitClear(builder, AxisOf(rows, free, oneList: false));

    /// <summary>The camera's reset frees the lists.</summary>
    public void EmitClear() => Z80FamilyEdgeLists.EmitClear(Builder, Axis);

    private static Z80FamilyEdgeListAxis AxisOf(Z80FamilyRowListLayout rows, byte free, bool oneList) =>
        new(rows.List0, rows.List1, oneList, WordSource: false, CountOffset, free);

    /// <summary>
    /// The camera queued a row whose span the layout's Span holds: <paramref name="sourceRowAddress"/> holds its source
    /// row and <paramref name="targetRowAddress"/> its tilemap row. Its list is taken and filled.
    /// </summary>
    public void EmitQueued(ushort targetRowAddress, ushort sourceRowAddress)
    {
        Builder.LoadA(targetRowAddress);
        Builder.LoadCFromA();
        Builder.LoadA(sourceRowAddress);
        Builder.LoadEFromA();
        Builder.CallBanked(ListLabel);
    }

    /// <summary>The camera committed a row in the vertical blank: its list goes to the tilemap right after it.</summary>
    public void EmitCommitted(ushort sourceRowAddress) => EmitSourceToBAndCall(sourceRowAddress, ApplyLabel);

    /// <summary>The camera committed a row it staged: its list, already copied into the staged bytes, goes free.</summary>
    public void EmitPackedCommitted(ushort sourceRowAddress) => EmitSourceToBAndCall(sourceRowAddress, FreeLabel);

    /// <summary>
    /// The routines of the lists and each world's row tables: a camera that stages its rows
    /// (<paramref name="stagesRows"/>) frees a committed row's list, another writes it to the tilemap.
    /// </summary>
    public void EmitRoutines(bool stagesRows)
    {
        if (collectibles is not null)
        {
            foreach (var world in collectibles.Worlds)
            {
                var prefix = Z80FamilyCollectibles.WorldPrefix(world.Id);
                Builder.Label($"{prefix}_row_starts");
                Builder.Emit(world.Collectibles.RowStarts.ToArray());
                Builder.Label($"{prefix}_row_order");
                Builder.Emit(world.Collectibles.RowOrder.Count == 0 ? [0] : world.Collectibles.RowOrder.ToArray());
                Builder.Label($"{prefix}_row_columns");
                Builder.Emit(world.Collectibles.RowColumns.Count == 0 ? [0] : world.Collectibles.RowColumns.ToArray());
            }

            // A queued row runs the fills and the list's take, and a queued row or column or a change the writes
            // into a list, not a frame (Z80FamilyBankingModel.EmitBankedRoutine).
            Builder.BankedRoutine(() =>
            {
                collectibles.EmitWorldDispatch(FillLabel, "row_fill", carryWhenNone: true);
                foreach (var world in collectibles.Worlds)
                {
                    EmitCollectFillRoutine(world);
                }
            });
        }

        Builder.BankedRoutine(EmitListRoutine);
        EmitFindRoutine();
        Builder.BankedRoutine(() =>
        {
            EmitCellRoutine();
            if (CrossesColumns)
            {
                EmitCrossRoutine();
            }

            EmitPutRoutine();
        });
        if (stagesRows)
        {
            EmitFreeRoutine();
        }
        else
        {
            Z80FamilyEdgeLists.EmitApplyRoutine(Builder, Axis, ApplyLabel, target.EmitRowListWriteAtDe);
        }

        if (changes)
        {
            Builder.BankedRoutine(EmitChangeFillRoutine);
        }
    }

    /// <summary>
    /// In the room check of a cell about to change, Row = its authored row: jumps to <paramref name="noRoom"/> when a
    /// row that waits for one of its 8x8 rows has no room for the cell's tiles, or holds them already.
    /// </summary>
    public void EmitRoom(string noRoom)
    {
        var plan = cells.Plan;
        for (var y = 0; y < plan.CellHeight; y++)
        {
            var fits = Builder.CreateLabel("settile_room_row_fits");
            Builder.LoadA(Cells.Row);
            for (var shift = 0; shift < plan.ShiftY; shift++)
            {
                Builder.AddAFromA();
            }

            if (y + target.EdgeListRowPadding != 0)
            {
                Builder.AddAImmediate(y + target.EdgeListRowPadding);
            }

            Builder.StoreA(Rows.SourceRow);
            Builder.JumpAbsolute(0xCD, FindLabel); // CALL
            Builder.JumpRelative(0x38, fits); // JR C: its row waits for no commit
            Builder.LoadA(Cells.Mask);
            Builder.Emit(0xB7); // OR A
            Builder.JumpAbsolute(0xCA, noRoom); // JP Z: the queued row holds the cell's tiles already
            Z80FamilyEdgeLists.EmitListToCount(Builder, Axis);
            Builder.LoadAFromHl();
            Builder.CompareImmediate(target.RowListTiles - plan.CellWidth + 1);
            Builder.JumpAbsolute(0xD2, noRoom); // JP NC: no room for the cell's tiles
            Builder.Label(fits);
        }
    }

    /// <summary>
    /// In the staged edges' patch, after the columns': each list's writes go into the bytes of the resident row slot
    /// of its source row, a write placed by its tilemap column.
    /// </summary>
    public void EmitPatchLists(IZ80FamilyPackedColumnListPrimitives packed, Z80FamilyPackedColumnSlots slots) =>
        Z80FamilyEdgeLists.EmitPatchLists(
            Builder,
            Axis,
            slots,
            PackedCameraStateProtocol.Row,
            target.TilemapColumns,
            Columns.Tile,
            () =>
            {
                // B = the write's tilemap column, Tile = its tile.
                Builder.LoadAFromHlIncrement();
                packed.EmitTilemapColumnFromAddressLow();
                Builder.LoadBFromA();
                Builder.IncrementHl();
                Builder.LoadAFromHlIncrement();
                Builder.StoreA(Columns.Tile);
            },
            "collect_patch_row");

    /// <summary>The byte that holds the local row of the cell the enqueue redraws, once <see cref="EmitStoreEnqueuedCell"/> stored it.</summary>
    public ushort EnqueuedRow => Rows.SourceRow;

    /// <summary>
    /// In the enqueue, HL = a cell's local column, E = its local row: <see cref="EnqueueLabel"/>'s cell is that one, and
    /// no row's list has taken its write yet. Keeps every register but A.
    /// </summary>
    public void EmitStoreEnqueuedCell()
    {
        Builder.LoadAFromE();
        Builder.StoreA(Rows.SourceRow);
        Builder.LoadAFromL();
        Builder.StoreA(Rows.LocalColumn);
        Builder.LoadAFromH();
        Builder.StoreA(Rows.LocalColumnHigh);
        Builder.XorA();
        Builder.StoreA(Rows.Joined);
    }

    /// <summary>In the enqueue, after <see cref="EnqueueLabel"/>: jumps to <paramref name="joined"/> when a row's list took the write.</summary>
    public void EmitJumpWhenJoined(string joined)
    {
        Builder.LoadA(Rows.Joined);
        Builder.Emit(0xB7); // OR A
        Builder.JumpAbsolute(0xC2, joined); // JP NZ
    }

    /// <summary>
    /// In a queued column's fill, HL = the tilemap place of the 8x8 row <paramref name="y"/> below the local row at
    /// <paramref name="firstRow"/>, about to join the column's list: under a camera whose rows and columns wait together,
    /// the write is kept for <see cref="EmitCrossFromColumn"/>. Keeps C and HL.
    /// </summary>
    public void EmitBeforeColumnAdd(ushort firstRow, int y)
    {
        if (!CrossesColumns)
        {
            return;
        }

        Builder.StoreHlAbsolute(AddressLow);
        Builder.LoadA(firstRow);
        if (y != 0)
        {
            Builder.AddAImmediate(y);
        }

        Builder.StoreA(Rows.SourceRow);
    }

    /// <summary>
    /// In a queued column's fill, after the column's list took the write <see cref="EmitBeforeColumnAdd"/> kept: the list
    /// of a row that waits for its row takes it too (<see cref="CrossLabel"/>). Keeps C.
    /// </summary>
    public void EmitCrossFromColumn()
    {
        if (CrossesColumns)
        {
            Builder.JumpAbsolute(0xCD, CrossLabel); // CALL
        }
    }

    /// <summary>
    /// <see cref="EnqueueLabel"/>: a write a call queues joins the list of the row that waits for its cell's row.
    /// </summary>
    public void EmitEnqueueRoutine()
    {
        var spanColumn = Builder.CreateLabel("collect_enqueue_row_span");
        var join = Builder.CreateLabel("collect_enqueue_row_join");
        Builder.Label(EnqueueLabel);
        Builder.JumpAbsolute(0xCD, FindLabel); // CALL
        Builder.Emit(0xD8); // RET C
        Builder.LoadAFromL();
        Builder.StoreA(Rows.ListLow);
        Builder.LoadAFromH();
        Builder.StoreA((ushort)(Rows.ListLow + 1));
        target.EmitJumpWhenCursorsHoldColumn(join);

        // The span's columns are the map's: a camera that counts its columns round an active world streams columns,
        // and its cursors hold each column a waiting row's span holds (#1786).
        Builder.Label(spanColumn);
        EmitListFieldToHl(SpanOffset);
        Builder.LoadAFromHlIncrement(); // the span's first column
        Builder.LoadEFromA();
        Builder.LoadAFromHlIncrement();
        Builder.LoadDFromA();
        Builder.LoadA(Rows.LocalColumn);
        Builder.Emit(0x93); // SUB E
        Builder.LoadBFromA();
        Builder.LoadA(Rows.LocalColumnHigh); // keeps the borrow
        Builder.Emit(0x9A); // SBC A,D
        Builder.Emit(0xB7); // OR A
        Builder.Emit(0xC0); // RET NZ: outside the span
        Builder.LoadAFromHlIncrement(); // the span's tilemap column
        Builder.LoadEFromA();
        Builder.LoadAFromHl(); // its length
        Builder.CompareB();
        Builder.Emit(0xC8); // RET Z
        Builder.Emit(0xD8); // RET C: past the span
        Builder.LoadAFromE();
        Builder.AddAFromB();
        Builder.AndImmediate(target.TilemapColumns - 1);
        Builder.Label(join);
        Builder.StoreA(Columns.TargetColumn);
        Builder.LoadA(Rows.ListLow);
        Builder.LoadLFromA();
        Builder.LoadA((ushort)(Rows.ListLow + 1));
        Builder.LoadHFromA();
        for (var step = 0; step < TargetRowOffset; step++)
        {
            Builder.IncrementHl();
        }

        Builder.LoadAFromHl(); // the row's tilemap row
        Builder.LoadEFromA();
        target.EmitTilemapAddressToHl();
        Builder.Emit(0x54); // LD D,H
        Builder.Emit(0x5D); // LD E,L
        EmitListFieldToHl(CountOffset);
        Builder.LoadAImmediate(target.RowListTiles);
        Builder.StoreA(Rows.Capacity);
        Builder.JumpAbsolute(0xCD, PutLabel); // CALL
        Builder.LoadAImmediate(1);
        Builder.StoreA(Rows.Joined);
        Builder.Emit(0xC9); // RET
    }

    private void EmitSourceToBAndCall(ushort sourceRowAddress, string label)
    {
        Builder.LoadA(sourceRowAddress);
        Builder.LoadBFromA();
        Builder.JumpAbsolute(0xCD, label); // CALL
    }

    // HL = a local column, DE = the first local column of a row's span, B = how many columns it holds, C = a tile:
    // calls `place` with A = the offset of each place the span shows the column at, one active world's width apart
    // (EmitCountColumnRound), keeping C, then returns.
    private void EmitEachSpanPlace(string place)
    {
        var next = Builder.CreateLabel("collect_span_next");
        target.EmitCountColumnRound(); // HL = the cell's first place from the span's first column, DE = the width
        Builder.Label(next);
        Builder.LoadAFromH();
        Builder.Emit(0xB7); // OR A
        Builder.Emit(0xC0); // RET NZ: 256 columns past the span or more
        Builder.LoadAFromL();
        Builder.CompareB();
        Builder.Emit(0xD0); // RET NC: past the span
        Builder.PushBc();
        Builder.PushDe();
        Builder.PushHl();
        Builder.JumpAbsolute(0xCD, place); // CALL
        Builder.PopHl();
        Builder.PopDe();
        Builder.PopBc();
        Builder.AddHlDe(); // its next place, a width on
        Builder.JumpRelative(0x18, next); // JR
    }

    // HL = the byte of the list at ListLow at offset.
    private void EmitListFieldToHl(int offset)
    {
        Builder.LoadA(Rows.ListLow);
        Builder.AddAImmediate(offset);
        Builder.LoadLFromA();
        Builder.LoadA((ushort)(Rows.ListLow + 1));
        Builder.AdcAImmediate(0);
        Builder.LoadHFromA();
    }

    // E = the source row the camera just queued, C = its tilemap row, the span in Span: frees the lists of rows no
    // longer queued, takes a list for this one and fills it with its collected cells' replacement tiles and its changed
    // cells' tiles in the span. A camera that queues one row at a time committed the last one, so its one list is taken
    // whatever it held.
    private void EmitListRoutine()
    {
        var take = Builder.CreateLabel("collect_row_list_take");
        Builder.Label(ListLabel);
        Builder.LoadAFromE();
        Builder.StoreA(Rows.SourceRow);
        Builder.LoadAFromC();
        Builder.StoreA(Rows.TargetRow);
        if (target.QueuedRows is { } queued)
        {
            Z80FamilyEdgeLists.EmitFreeStaleList(Builder, Axis, queued, Rows.List0);
            Z80FamilyEdgeLists.EmitFreeStaleList(Builder, Axis, queued, Rows.List1);
            Z80FamilyEdgeLists.EmitTakeList(Builder, Axis, FindLabel, take, Rows.ListLow);
        }
        else
        {
            Builder.LoadHl(Rows.List0);
            Builder.LoadAFromL();
            Builder.StoreA(Rows.ListLow);
            Builder.LoadAFromH();
            Builder.StoreA((ushort)(Rows.ListLow + 1));
        }
        foreach (var field in new[] { Rows.SourceRow, Rows.TargetRow, Rows.Span, (ushort)(Rows.Span + 1), (ushort)(Rows.Span + 2), (ushort)(Rows.Span + 3) })
        {
            Builder.LoadA(field);
            Builder.StoreAToHlIncrement();
        }

        Builder.XorA();
        Builder.StoreHlA(); // no write yet
        if (collectibles is not null)
        {
            Builder.JumpAbsolute(0xCD, FillLabel); // CALL
        }

        if (changes)
        {
            Builder.JumpAbsolute(ChangeFillLabel);
        }
        else
        {
            Builder.Emit(0xC9); // RET
        }
    }

    private void EmitFindRoutine()
    {
        var second = Builder.CreateLabel("collect_row_find_second");
        var none = Builder.CreateLabel("collect_row_find_none");
        Builder.Label(FindLabel);
        Builder.LoadA(Rows.SourceRow);
        Builder.LoadBFromA();
        var lists = Axis.Lists;
        for (var index = 0; index < lists.Count; index++)
        {
            var list = lists[index];
            var next = index == lists.Count - 1 ? none : second;
            Builder.LoadHl(list);
            Builder.LoadA((ushort)(list + CountOffset));
            Builder.CompareImmediate(Columns.Free);
            Builder.JumpRelative(0x28, next); // JR Z: free
            Builder.LoadAFromHl();
            Builder.CompareB();
            Builder.Emit(0xC8); // RET Z: carry clear
            if (next == second)
            {
                Builder.Label(second);
            }
        }

        Builder.Label(none);
        Builder.Emit(0x37); // SCF
        Builder.Emit(0xC9); // RET
    }

    // HL = a local 8x8 column of the row a list fills, C = the tile its cell shows: the write joins the list when the
    // span holds the column, and, under a camera that may queue a column with the row, the list of a column that waits
    // for that column too.
    private void EmitCellRoutine()
    {
        Builder.Label(CellLabel);
        Builder.LoadAFromL();
        Builder.StoreA(Rows.LocalColumn);
        Builder.LoadAFromH();
        Builder.StoreA(Rows.LocalColumnHigh);
        if (target.SpanCountsRound)
        {
            var place = Builder.CreateLabel("collect_row_cell_place");
            Builder.LoadA(Rows.Span);
            Builder.LoadEFromA();
            Builder.LoadA((ushort)(Rows.Span + 1));
            Builder.LoadDFromA();
            Builder.LoadA((ushort)(Rows.Span + 3));
            Builder.LoadBFromA();
            EmitEachSpanPlace(place);
            Builder.Label(place);
            EmitCellAt();
            return;
        }

        Builder.LoadA(Rows.Span);
        Builder.LoadEFromA();
        Builder.LoadAFromL();
        Builder.Emit(0x93); // SUB E
        Builder.LoadLFromA();
        Builder.LoadA((ushort)(Rows.Span + 1));
        Builder.LoadEFromA();
        Builder.LoadAFromH();
        Builder.Emit(0x9B); // SBC A,E
        Builder.Emit(0xB7); // OR A
        Builder.Emit(0xC0); // RET NZ: before the span, or 256 columns past it
        Builder.LoadA((ushort)(Rows.Span + 3));
        Builder.LoadBFromA();
        Builder.LoadAFromL();
        Builder.CompareB();
        Builder.Emit(0xD0); // RET NC: past the span
        EmitCellAt();
    }

    // A = the offset in the row's span of a place of the cell, C = its tile: the write joins the list, and that of a
    // column that waits.
    private void EmitCellAt()
    {
        Builder.LoadBFromA();
        Builder.LoadA((ushort)(Rows.Span + 2));
        Builder.AddAFromB();
        Builder.AndImmediate(target.TilemapColumns - 1);
        Builder.StoreA(Columns.TargetColumn);
        Builder.LoadA(Rows.TargetRow);
        Builder.LoadEFromA();
        target.EmitTilemapAddressToHl();
        if (CrossesColumns)
        {
            Builder.LoadAFromL();
            Builder.StoreA(AddressLow);
            Builder.LoadAFromH();
            Builder.StoreA((ushort)(AddressLow + 1));
        }

        Builder.Emit(0x54); // LD D,H
        Builder.Emit(0x5D); // LD E,L
        EmitListFieldToHl(CountOffset);
        Builder.LoadAImmediate(target.RowListTiles);
        Builder.StoreA(Rows.Capacity);
        if (!CrossesColumns)
        {
            Builder.JumpAbsolute(PutLabel);
            return;
        }

        Builder.JumpAbsolute(0xCD, PutLabel); // CALL

        // The list of a column that waits takes the cell too.
        Builder.LoadA(Rows.LocalColumn);
        Builder.LoadLFromA();
        Builder.LoadA(Rows.LocalColumnHigh);
        Builder.LoadHFromA();
        Z80FamilyEdgeLists.EmitAddOriginToHl(Builder, target.WorldOriginColumnLow);
        Builder.LoadAFromL();
        Builder.StoreA(Columns.SourceLow);
        Builder.LoadAFromH();
        Builder.StoreA((ushort)(Columns.SourceLow + 1));
        Builder.JumpAbsolute(0xCD, Z80FamilyColumnLists.FindLabel); // CALL
        Builder.Emit(0xD8); // RET C
        Z80FamilyColumnLists.EmitListToCount(Builder, Columns);
        Builder.LoadAImmediate(target.ColumnListTiles);
        EmitPutAtAddress();
    }

    private void EmitCrossRoutine()
    {
        Builder.Label(CrossLabel);
        Builder.JumpAbsolute(0xCD, FindLabel); // CALL
        Builder.Emit(0xD8); // RET C
        Z80FamilyEdgeLists.EmitListToCount(Builder, Axis);
        Builder.LoadAImmediate(target.RowListTiles);
        EmitPutAtAddress();
    }

    // HL = the count of a list, A = the writes it holds at most: the write at AddressLow/High joins it, through
    // collect_put.
    private void EmitPutAtAddress()
    {
        Builder.StoreA(Rows.Capacity);
        Builder.LoadA(AddressLow);
        Builder.LoadEFromA();
        Builder.LoadA((ushort)(AddressLow + 1));
        Builder.LoadDFromA();
        Builder.JumpAbsolute(PutLabel);
    }

    private void EmitPutRoutine()
    {
        var scan = Builder.CreateLabel("collect_put_scan");
        var skipAddressHigh = Builder.CreateLabel("collect_put_skip_high");
        var skipTile = Builder.CreateLabel("collect_put_skip_tile");
        var append = Builder.CreateLabel("collect_put_append");
        var full = Builder.CreateLabel("collect_put_full");
        Builder.Label(PutLabel);
        Builder.LoadAFromL();
        Builder.StoreA(Rows.CountLow);
        Builder.LoadAFromH();
        Builder.StoreA((ushort)(Rows.CountLow + 1));
        Builder.LoadAFromHlIncrement();
        Builder.LoadBFromA();
        Builder.Emit(0xB7); // OR A
        Builder.JumpRelative(0x28, append); // JR Z: no write yet
        Builder.Label(scan);
        Builder.LoadAFromHlIncrement();
        Builder.Emit(0xBB); // CP E
        Builder.JumpRelative(0x20, skipAddressHigh); // JR NZ
        Builder.LoadAFromHlIncrement();
        Builder.Emit(0xBA); // CP D
        Builder.JumpRelative(0x20, skipTile); // JR NZ
        Builder.LoadAFromC();
        Builder.StoreHlA(); // the write it holds takes the tile
        Builder.Emit(0xC9); // RET
        Builder.Label(skipAddressHigh);
        Builder.IncrementHl();
        Builder.Label(skipTile);
        Builder.IncrementHl();
        Builder.Emit(0x05); // DEC B
        Builder.JumpRelative(0x20, scan); // JR NZ
        Builder.Label(append);
        Builder.PushHl();
        Builder.LoadA(Rows.CountLow);
        Builder.LoadLFromA();
        Builder.LoadA((ushort)(Rows.CountLow + 1));
        Builder.LoadHFromA();
        Builder.LoadA(Rows.Capacity);
        Builder.LoadBFromA();
        Builder.LoadAFromHl();
        Builder.CompareB();
        Builder.JumpRelative(0x30, full); // JR NC: no room
        Builder.Emit(0x34); // INC (HL)
        Builder.PopHl();
        Builder.LoadAFromE();
        Builder.StoreAToHlIncrement();
        Builder.LoadAFromD();
        Builder.StoreAToHlIncrement();
        Builder.LoadAFromC();
        Builder.StoreHlA();
        Builder.Emit(0xC9); // RET
        Builder.Label(full);
        Builder.PopHl();
        Builder.Emit(0xC9); // RET
    }

    // B = the source row of a staged row the camera committed: its list goes free.
    private void EmitFreeRoutine()
    {
        var second = Builder.CreateLabel("collect_row_free_second");
        Builder.Label(FreeLabel);
        foreach (var list in new[] { Rows.List0, Rows.List1 })
        {
            Builder.LoadA(list);
            Builder.CompareB();
            if (list == Rows.List0)
            {
                Builder.JumpRelative(0x20, second); // JR NZ
            }
            else
            {
                Builder.Emit(0xC0); // RET NZ
            }

            Builder.LoadAImmediate(Columns.Free);
            Builder.StoreA((ushort)(list + CountOffset));
            if (list == Rows.List0)
            {
                Builder.Label(second);
            }
        }

        Builder.Emit(0xC9); // RET
    }

    // A = the world row of the list's SourceRow, which counts the rows above the world; a row above it wraps past the
    // world's rows, which the fills' bounds test turns away.
    private void EmitSourceWorldRowToA()
    {
        Builder.LoadA(Rows.SourceRow);
        if (target.EdgeListRowPadding != 0)
        {
            Builder.SubtractAImmediate(target.EdgeListRowPadding);
        }
    }

    // SourceRow = the local row a list fills: the list gets the replacement tile of each collected cell of the row in its
    // span, walked through the world's row tables.
    private void EmitCollectFillRoutine(WorldCollectiblePlan.World world)
    {
        var collectibles = world.Collectibles;
        var layout = cells.Target.CollectibleLayout;
        var prefix = Z80FamilyCollectibles.WorldPrefix(world.Id);
        var loop = Builder.CreateLabel($"{prefix}_row_fill_loop");
        var next = Builder.CreateLabel($"{prefix}_row_fill_next");
        var noCarry = Builder.CreateLabel($"{prefix}_row_fill_no_carry");
        Builder.Label($"{prefix}_row_fill");
        EmitSourceWorldRowToA();
        for (var shift = 0; shift < collectibles.ShiftY; shift++)
        {
            Builder.ShiftRightLogicalA();
        }

        Builder.CompareImmediate(collectibles.AuthoredRows);
        Builder.Emit(0xD0); // RET NC: a row past the world
        Builder.LoadEFromA();
        Builder.LoadDImmediate(0);
        Builder.LoadHl($"{prefix}_row_starts");
        Builder.AddHlDe();
        Builder.LoadAFromHlIncrement();
        Builder.StoreA(layout.Index);
        Builder.LoadBFromA();
        Builder.LoadAFromHl();
        Builder.StoreA(layout.End);
        Builder.CompareB();
        Builder.Emit(0xC8); // RET Z: no collectible in the row
        EmitSourceWorldRowToA();
        Builder.AndImmediate(collectibles.CellHeight - 1);
        Builder.StoreA(Rows.SubRow);

        Builder.Label(loop);
        Builder.LoadA(layout.Index);
        Builder.LoadEFromA();
        Builder.LoadDImmediate(0);
        Builder.LoadHl($"{prefix}_row_order");
        Builder.AddHlDe();
        Builder.LoadAFromHl();
        Builder.LoadEFromA();
        Builder.JumpAbsolute(0xCD, Z80FamilyCollectibles.BitLabel); // CALL: keeps E, the collectible's index
        Builder.LoadAFromHl();
        Builder.AndAFromB();
        Builder.JumpAbsolute(0xCA, next); // JP Z: still there

        // TilesLow/High = the replacement tiles of its kind on the row's 8x8 row.
        if (collectibles.Kinds.Count > 1)
        {
            Builder.LoadDImmediate(0);
            Builder.LoadHl($"{prefix}_kinds");
            Builder.AddHlDe();
            Builder.LoadAFromHl();
            for (var shift = 0; shift < collectibles.ShiftX + collectibles.ShiftY; shift++)
            {
                Builder.AddAFromA();
            }
        }
        else
        {
            Builder.XorA();
        }

        Builder.LoadBFromA();
        Builder.LoadA(Rows.SubRow);
        for (var shift = 0; shift < collectibles.ShiftX; shift++)
        {
            Builder.AddAFromA();
        }

        Builder.AddAFromB();
        Builder.LoadHl($"{prefix}_tiles");
        Builder.Emit(0x85); // ADD A,L
        Builder.LoadLFromA();
        Builder.JumpRelative(0x30, noCarry); // JR NC
        Builder.Emit(0x24); // INC H
        Builder.Label(noCarry);
        Builder.LoadAFromL();
        Builder.StoreA(Rows.TilesLow);
        Builder.LoadAFromH();
        Builder.StoreA((ushort)(Rows.TilesLow + 1));

        // LocatedColumnLow/High = its first 8x8 column.
        Builder.LoadA(layout.Index);
        Builder.LoadEFromA();
        Builder.LoadDImmediate(0);
        Builder.LoadHl($"{prefix}_row_columns");
        Builder.AddHlDe();
        Builder.LoadAFromHl();
        EmitCellColumnToHl(collectibles.ShiftX);
        Builder.StoreHlAbsolute(Cells.LocatedColumnLow);
        EmitCells(collectibles.CellWidth);

        Builder.Label(next);
        Builder.LoadA(layout.Index);
        Builder.IncrementA();
        Builder.StoreA(layout.Index);
        Builder.LoadBFromA();
        Builder.LoadA(layout.End);
        Builder.CompareB();
        Builder.JumpAbsolute(0xC2, loop); // JP NZ
        Builder.Emit(0xC9); // RET
    }

    // LocatedColumnLow/High = a cell's first 8x8 column, TilesLow/High = its tiles on the row: each of its 8x8 columns,
    // through collect_row_cell.
    private void EmitCells(int cellWidth)
    {
        for (var x = 0; x < cellWidth; x++)
        {
            Builder.LoadA(Rows.TilesLow);
            Builder.LoadLFromA();
            Builder.LoadA((ushort)(Rows.TilesLow + 1));
            Builder.LoadHFromA();
            for (var step = 0; step < x; step++)
            {
                Builder.IncrementHl();
            }

            Builder.Emit(0x4E); // LD C,(HL)
            Builder.LoadHlAbsolute(Cells.LocatedColumnLow);
            if (x != 0)
            {
                // Below the cell's width, whose low bits the cell's first column leaves clear, so adding it never carries.
                Builder.LoadAFromL();
                Builder.AddAImmediate(x);
                Builder.LoadLFromA();
            }

            Builder.JumpAbsolute(0xCD, CellLabel); // CALL
        }
    }

    // A = an authored cell column: HL = its first local 8x8 column, a word, for cells 2^shift 8x8 columns wide.
    private void EmitCellColumnToHl(int shift)
    {
        Builder.LoadLFromA();
        Builder.LoadHImmediate(0);
        for (var step = 0; step < shift; step++)
        {
            Builder.Emit(0x29); // ADD HL,HL
        }
    }

    // SourceRow = the local row a list fills: the list gets the tile of each changed cell of the row in its span.
    private void EmitChangeFillRoutine()
    {
        var plan = cells.Plan;
        var loop = Builder.CreateLabel("settile_row_fill_loop");
        var next = Builder.CreateLabel("settile_row_fill_next");
        Builder.Label(ChangeFillLabel);
        Builder.LoadA(Cells.Count);
        Builder.Emit(0xB7); // OR A
        Builder.Emit(0xC8); // RET Z
        Builder.JumpAbsolute(0xCD, Z80FamilyTileChanges.WorldLabel); // CALL
        Builder.Emit(0xD8); // RET C
        Builder.LoadDe(checked((ushort)cells.TileNames));
        Builder.AddHlDe();
        Builder.LoadAFromL();
        Builder.StoreA(Cells.TilesLow);
        Builder.LoadAFromH();
        Builder.StoreA((ushort)(Cells.TilesLow + 1));
        EmitSourceWorldRowToA();
        Builder.AndImmediate(plan.CellHeight - 1);
        Builder.StoreA(Rows.SubRow);
        EmitSourceWorldRowToA();
        for (var shift = 0; shift < plan.ShiftY; shift++)
        {
            Builder.ShiftRightLogicalA();
        }

        Builder.StoreA(Cells.Row);
        Builder.LoadA(Cells.Count);
        Builder.StoreA(Columns.Left);
        Builder.LoadHl(Cells.Entries);
        Builder.Label(loop);
        Builder.IncrementHl();
        Builder.LoadA(Cells.Row);
        Builder.LoadBFromA();
        Builder.LoadAFromHl(); // its row
        Builder.DecrementHl();
        Builder.CompareB();
        Builder.JumpAbsolute(0xC2, next); // JP NZ: another row
        Builder.PushHl();
        Builder.LoadAFromHlIncrement(); // its column
        Builder.StoreA(Cells.Column);
        Builder.IncrementHl();
        Builder.LoadAFromHl(); // its tile
        for (var shift = 0; shift < plan.ShiftX + plan.ShiftY; shift++)
        {
            Builder.AddAFromA();
        }

        Builder.LoadBFromA();
        Builder.LoadA(Rows.SubRow);
        for (var shift = 0; shift < plan.ShiftX; shift++)
        {
            Builder.AddAFromA();
        }

        Builder.AddAFromB();
        Builder.LoadEFromA();
        Builder.LoadDImmediate(0);
        Builder.LoadA(Cells.TilesLow);
        Builder.LoadLFromA();
        Builder.LoadA((ushort)(Cells.TilesLow + 1));
        Builder.LoadHFromA();
        Builder.AddHlDe();
        Builder.LoadAFromL();
        Builder.StoreA(Rows.TilesLow);
        Builder.LoadAFromH();
        Builder.StoreA((ushort)(Rows.TilesLow + 1));
        Builder.LoadA(Cells.Column);
        EmitCellColumnToHl(plan.ShiftX);
        Builder.StoreHlAbsolute(Cells.LocatedColumnLow);
        EmitCells(plan.CellWidth);
        Builder.PopHl();
        Builder.Label(next);
        Builder.IncrementHl();
        Builder.IncrementHl();
        Builder.IncrementHl();
        Builder.LoadA(Columns.Left);
        Builder.DecrementA();
        Builder.StoreA(Columns.Left);
        Builder.JumpAbsolute(0xC2, loop); // JP NZ
        Builder.Emit(0xC9); // RET
    }
}
