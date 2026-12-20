namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Core;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// The edge lists of the columns a Z80-family camera queues, emitted once for the family (ADR 0016 D3.2): the
/// routines that find a column's list, add a write to it, take and fill it when the camera queues the column, write it
/// to the tilemap when the column commits, free it, and copy it into the column a camera stages, with the fills
/// of a queued column's collected and changed cells. A collected or changed cell of a column the camera has queued and
/// not committed joins its list, so the commit draws the column as the program left it, and a cell never comes back
/// as the camera scrolls away and back. The target answers where the lists live, which columns its camera queues and
/// how a tile reaches its tilemap through <see cref="IZ80FamilyColumnListPrimitives"/>.
/// </summary>
public sealed class Z80FamilyColumnLists
{
    /// <summary>SourceLow/High = a source column: HL = its list, carry set when none holds it. Keeps C and E.</summary>
    public const string FindLabel = "collect_find_list";

    /// <summary>
    /// HL = a tilemap address, C = a tile: the write joins the list at ListLow while it has room, or, on a target that
    /// stages a column when it queues it, the tile goes into the staged column. Keeps C.
    /// </summary>
    public const string AddLabel = "collect_list_add";

    public const string QueuedLabel = "collect_edge_list";
    public const string ApplyLabel = "collect_edge_apply";
    public const string FreeLabel = "collect_edge_free";
    public const string PatchLabel = "collect_patch_slots";
    public const string CollectFillLabel = "collect_fill";
    public const string ChangeFillLabel = "settile_fill";
    public const string BothFillLabel = "change_fill";

    /// <summary>A list's header: its source column (a word), its tilemap column and its count; then its writes.</summary>
    public const int TargetColumnOffset = 2;

    // The byte of a list's count, from its first.
    private const int CountOffset = 3;

    /// <summary>The bytes of a list's header, before its writes.</summary>
    public const int HeaderBytes = 4;

    private readonly IZ80FamilyColumnListPrimitives target;
    private readonly IZ80FamilyPackedColumnListPrimitives? packed;
    private readonly Z80FamilyRowLists? rows;
    private readonly Z80FamilyTileChanges cells;
    private readonly Z80FamilyCollectibles? collectibles;
    private readonly bool changes;

    /// <param name="target">The target's lists and tilemap.</param>
    /// <param name="cells">The tile-change emitter, whose layout and world table the fills read.</param>
    /// <param name="collectibles">The collectibles a queued column redraws, or none when the program collects nothing.</param>
    /// <param name="changes">Whether the program changes tiles, so a queued column redraws its changed cells.</param>
    /// <param name="packed">The target's camera that stages its edges, or none for a target without one.</param>
    /// <param name="rows">The edge lists of the rows the camera queues, whose room and patch join the columns'; none for
    /// a camera that streams no row over a world whose tiles change.</param>
    public Z80FamilyColumnLists(
        IZ80FamilyColumnListPrimitives target,
        Z80FamilyTileChanges cells,
        Z80FamilyCollectibles? collectibles,
        bool changes,
        IZ80FamilyPackedColumnListPrimitives? packed = null,
        Z80FamilyRowLists? rows = null)
    {
        this.target = target;
        this.packed = packed;
        this.rows = rows;
        this.cells = cells;
        this.collectibles = collectibles;
        this.changes = changes;
    }

    private IZ80FamilyCodeBuilder Builder => cells.Builder;

    private Z80FamilyColumnListLayout Lists => target.Lists;

    private Z80FamilyTileChangeLayout Cells => cells.Layout;

    // A camera that queues one column at a time and commits it before the next keeps one list, the first.
    private bool HasOneList => target.QueuedColumns is null;

    private Z80FamilyEdgeListAxis Axis => AxisOf(Lists, HasOneList);

    // The routine a queued column's fill jumps to: the collected cells', the changed cells', or both.
    private string FillLabel => changes ? collectibles is not null ? BothFillLabel : ChangeFillLabel : CollectFillLabel;

    /// <summary>A world activation, and boot, free the lists.</summary>
    public static void EmitClear(IZ80FamilyCodeBuilder builder, Z80FamilyColumnListLayout lists) =>
        Z80FamilyEdgeLists.EmitClear(builder, AxisOf(lists, oneList: false));

    /// <summary>The camera's reset frees the lists.</summary>
    public void EmitClear() => Z80FamilyEdgeLists.EmitClear(Builder, Axis);

    /// <summary>After <see cref="FindLabel"/> found a list, HL = it: the list at ListLow is it, the one a write joins.</summary>
    public void EmitSelectList() => Builder.StoreHlAbsolute(Lists.ListLow);

    /// <summary>HL = a list: A = its tilemap column. HL moves.</summary>
    public static void EmitListTargetColumnToA(IZ80FamilyCodeBuilder builder)
    {
        for (var step = 0; step < TargetColumnOffset; step++)
        {
            builder.IncrementHl();
        }

        builder.LoadAFromHl();
    }

    /// <summary>HL = a list: HL = its count.</summary>
    public static void EmitListToCount(IZ80FamilyCodeBuilder builder, Z80FamilyColumnListLayout lists) =>
        Z80FamilyEdgeLists.EmitListToCount(builder, AxisOf(lists, oneList: false));

    private static Z80FamilyEdgeListAxis AxisOf(Z80FamilyColumnListLayout lists, bool oneList) =>
        new(lists.List0, lists.List1, oneList, WordSource: true, CountOffset, lists.Free);

    /// <summary>
    /// The camera queued a column: <paramref name="sourceAddress"/> (with <paramref name="sourceHighAddress"/>, or 0)
    /// holds its source column and <paramref name="targetAddress"/> its tilemap column. Its list is taken and filled.
    /// </summary>
    public void EmitQueued(ushort targetAddress, ushort sourceAddress, ushort? sourceHighAddress)
    {
        EmitSourceToDe(sourceAddress, sourceHighAddress);
        Builder.LoadA(targetAddress);
        Builder.LoadCFromA();
        Builder.CallBanked(QueuedLabel);
    }

    /// <summary>The camera committed a column it staged: its list, already copied into the staged bytes, goes free.</summary>
    public void EmitPackedCommitted(ushort sourceAddress, ushort? sourceHighAddress)
    {
        EmitSourceToDe(sourceAddress, sourceHighAddress);
        Builder.JumpAbsolute(0xCD, FreeLabel); // CALL
    }

    /// <summary>Before a camera that stages its edges commits one: each list goes into the staged edge it belongs to.</summary>
    public void EmitPatch() => Builder.CallBanked(PatchLabel);

    /// <summary>
    /// <c>collect_fill</c>, which jumps to the active world's fill, and each world's fill: LocatedColumnLow = a local
    /// column of the world, the list at ListLow gets the replacement tile of each of its collected cells the column
    /// holds, in tilemap column TargetColumn.
    /// </summary>
    public void EmitCollectFillRoutines()
    {
        if (collectibles is null)
        {
            return;
        }

        // A queued column runs them, not a frame (Z80FamilyBankingModel.EmitBankedRoutine).
        Builder.BankedRoutine(() =>
        {
            collectibles.EmitWorldDispatch(CollectFillLabel, "fill", carryWhenNone: true);
            foreach (var world in collectibles.Worlds)
            {
                EmitCollectFillRoutine(collectibles, world);
            }
        });
    }

    /// <summary>
    /// The routines that find, add to, take and fill a list, and the one that writes it: unless a camera that stages its columns frees
    /// it, or when <paramref name="redrawsColumns"/> asks for it, for <see cref="EmitRedrawColumns"/>. A target that
    /// stages a column when it queues it (<see cref="IZ80FamilyColumnListPrimitives.StagesQueuedColumns"/>) has no
    /// write to make later.
    /// </summary>
    public void EmitListRoutines(bool redrawsColumns)
    {
        EmitFindRoutine();
        EmitAddRoutine();
        Builder.BankedRoutine(EmitQueuedRoutine);
        if (target.StagesQueuedColumns)
        {
            if (redrawsColumns)
            {
                throw new InternalCompilerError("A target that stages a queued column keeps no list of writes to redraw its columns from.");
            }
        }
        else if (packed?.PackedSlots is null || redrawsColumns)
        {
            EmitApplyRoutine();
        }
    }

    /// <summary>
    /// With the display off, over a tilemap that shows the world's columns as the camera at its start or a scene that
    /// does not scroll holds them: source columns <paramref name="first"/> to <paramref name="columns"/> - 1 get the
    /// collected and changed cells they hold, as a queued column fills its list and a committed one writes it, each in
    /// the tilemap column <paramref name="targetOfSource"/> gives it (A = that column, from A = the source column;
    /// keeps BC and DE), or its own. A target whose tilemap does not start at the world's first column redraws from
    /// <paramref name="first"/>, and <see cref="EmitRedrawColumn"/> the columns before it.
    /// </summary>
    public void EmitRedrawColumns(int columns, int first = 0, Action? targetOfSource = null)
    {
        var loop = Builder.CreateLabel("collect_redraw_column");
        if (first == 0)
        {
            Builder.XorA();
        }
        else
        {
            Builder.LoadAImmediate(first);
        }

        // C = the source column, then its tilemap column for the fill.
        Builder.Label(loop);
        Builder.LoadCFromA();
        Builder.PushBc();
        Builder.LoadEFromA();
        Builder.LoadDImmediate(0);
        if (targetOfSource is not null)
        {
            targetOfSource();
            Builder.LoadCFromA();
        }

        Builder.CallBanked(QueuedLabel);
        Builder.PopBc();
        Builder.PushBc();
        Builder.LoadAFromC();
        Builder.LoadEFromA();
        Builder.LoadDImmediate(0);
        Builder.JumpAbsolute(0xCD, ApplyLabel); // CALL
        Builder.PopBc();
        Builder.LoadAFromC();
        Builder.IncrementA();
        Builder.CompareImmediate(columns);
        Builder.JumpRelative(0x20, loop); // JR NZ
    }

    /// <summary>
    /// With the display off: tilemap column <paramref name="target"/>, which holds the world's column
    /// <paramref name="source"/>, gets the collected and changed cells it holds, as <see cref="EmitRedrawColumns"/> does.
    /// </summary>
    public void EmitRedrawColumn(int target, int source)
    {
        Builder.LoadAImmediate(target);
        Builder.LoadCFromA();
        Builder.LoadAImmediate(source);
        Builder.LoadEFromA();
        Builder.LoadDImmediate(0);
        Builder.CallBanked(QueuedLabel);
        Builder.LoadAImmediate(source);
        Builder.LoadEFromA();
        Builder.LoadDImmediate(0);
        Builder.JumpAbsolute(0xCD, ApplyLabel); // CALL
    }

    /// <summary>The routines the commit of a camera that stages its edges calls, when the program has one.</summary>
    public void EmitPackedRoutines()
    {
        if (packed?.PackedSlots is not { } slots)
        {
            return;
        }

        EmitFreeRoutine();
        Builder.BankedRoutine(() => EmitPatchRoutine(packed, slots)); // before the wait for the vertical blank
    }

    /// <summary>
    /// <c>settile_fill</c>, the changed cells of a queued column, and, when the program also collects,
    /// <c>change_fill</c>, its collected cells and then its changed ones, which a changed collectible's cell shows.
    /// </summary>
    public void EmitChangeFillRoutines()
    {
        if (!changes)
        {
            return;
        }

        Builder.BankedRoutine(() =>
        {
            EmitChangeFillRoutine();
            if (collectibles is not null)
            {
                Builder.Label(BothFillLabel);
                Builder.JumpAbsolute(0xCD, CollectFillLabel); // CALL
                Builder.JumpAbsolute(ChangeFillLabel);
            }
        });
    }

    /// <summary>
    /// <paramref name="label"/>: Column = the authored column of a cell about to change, Mask = 0 when the cell changed
    /// already: carry set when the camera has queued one of the cell's 8x8 columns and that column's list holds the
    /// cell's tiles already (a cell changed again waits for the commit, so a list never holds a cell twice) or has no
    /// room for them below <paramref name="writes"/> writes. The target's <paramref name="prelude"/>, given the label
    /// of no room, comes first.
    /// </summary>
    public void EmitRoomRoutine(string label, int writes, Action<string>? prelude)
    {
        // SetTile's set calls it, on a change.
        Builder.BankedRoutine(() => EmitRoom(label, writes, prelude));
    }

    private void EmitRoom(string label, int writes, Action<string>? prelude)
    {
        var plan = cells.Plan;
        var noRoom = Builder.CreateLabel("settile_room_none");
        Builder.Label(label);
        rows?.EmitRoom(noRoom);
        prelude?.Invoke(noRoom);
        for (var x = 0; x < plan.CellWidth; x++)
        {
            // SourceLow/High = the source column of the cell's 8x8 column x.
            var fits = Builder.CreateLabel("settile_room_fits");
            Builder.LoadA(Cells.Column);
            Builder.LoadLFromA();
            Builder.LoadHImmediate(0);
            for (var step = 0; step < plan.ShiftX; step++)
            {
                Builder.Emit(0x29); // ADD HL,HL
            }

            if (x != 0)
            {
                Builder.LoadAFromL();
                Builder.AddAImmediate(x); // below the cell's width, whose low bits its first column leaves clear
                Builder.LoadLFromA();
            }

            Z80FamilyEdgeLists.EmitAddOriginToHl(Builder, target.WorldOriginColumnLow);
            Builder.LoadAFromL();
            Builder.StoreA(Lists.SourceLow);
            Builder.LoadAFromH();
            Builder.StoreA((ushort)(Lists.SourceLow + 1));
            Builder.JumpAbsolute(0xCD, FindLabel); // CALL
            Builder.JumpRelative(0x38, fits); // JR C: its column waits for no commit
            Builder.LoadA(Cells.Mask);
            Builder.Emit(0xB7); // OR A
            Builder.JumpRelative(0x28, noRoom); // JR Z: the queued column holds the cell's tiles already
            Z80FamilyEdgeLists.EmitListToCount(Builder, Axis);
            Builder.LoadAFromHl();
            Builder.CompareImmediate(writes - plan.CellHeight + 1);
            Builder.JumpRelative(0x30, noRoom); // JR NC: no room for the cell's tiles
            Builder.Label(fits);
        }

        Builder.Emit(0xB7); // OR A: clears carry
        Builder.Emit(0xC9); // RET
        Builder.Label(noRoom);
        Builder.Emit(0x37); // SCF
        Builder.Emit(0xC9); // RET
    }

    // DE = the source column at the address (and its high byte's, else 0).
    private void EmitSourceToDe(ushort sourceAddress, ushort? sourceHighAddress)
    {
        Builder.LoadA(sourceAddress);
        Builder.LoadEFromA();
        if (sourceHighAddress is { } high)
        {
            Builder.LoadA(high);
            Builder.LoadDFromA();
        }
        else
        {
            Builder.LoadDImmediate(0);
        }
    }

    // DE = a source column: SourceLow/High = it.
    private void EmitStoreSource()
    {
        Builder.LoadAFromE();
        Builder.StoreA(Lists.SourceLow);
        Builder.LoadAFromD();
        Builder.StoreA((ushort)(Lists.SourceLow + 1));
    }

    private void EmitFindRoutine()
    {
        var match = Builder.CreateLabel("collect_find_list_match");
        var none = Builder.CreateLabel("collect_find_list_none");
        Builder.Label(FindLabel);
        Builder.LoadHl(Lists.List0);
        if (!HasOneList)
        {
            Builder.JumpAbsolute(0xCD, match); // CALL
            Builder.Emit(0xD0); // RET NC
            Builder.LoadHl(Lists.List1);
        }

        Builder.Label(match);
        Builder.PushHl();
        Z80FamilyEdgeLists.EmitListToCount(Builder, Axis);
        Builder.LoadAFromHl();
        Builder.PopHl();
        Builder.CompareImmediate(Lists.Free);
        Builder.JumpRelative(0x28, none); // JR Z
        Builder.LoadA(Lists.SourceLow);
        Builder.Emit(0xBE); // CP (HL)
        Builder.JumpRelative(0x20, none); // JR NZ
        Builder.IncrementHl();
        Builder.LoadA((ushort)(Lists.SourceLow + 1));
        Builder.Emit(0xBE); // CP (HL)
        Builder.DecrementHl();
        Builder.JumpRelative(0x20, none); // JR NZ
        Builder.Emit(0xB7); // OR A: clears carry
        Builder.Emit(0xC9); // RET
        Builder.Label(none);
        Builder.Emit(0x37); // SCF
        Builder.Emit(0xC9); // RET
    }

    private void EmitAddRoutine()
    {
        var noCarry = Builder.CreateLabel("collect_list_add_no_carry");
        var full = Builder.CreateLabel("collect_list_add_full");
        Builder.Label(AddLabel);
        if (target.StagesQueuedColumns)
        {
            // The queued column is staged already: the tile goes into it, and the list keeps its header alone.
            target.EmitStagedColumnWrite();
            Builder.Emit(0xC9); // RET
            return;
        }

        Builder.PushHl();
        Builder.LoadA(Lists.ListLow);
        Builder.LoadLFromA();
        Builder.LoadA((ushort)(Lists.ListLow + 1));
        Builder.LoadHFromA();
        Z80FamilyEdgeLists.EmitListToCount(Builder, Axis);
        Builder.LoadAFromHl();
        Builder.CompareImmediate(Lists.Entries);
        Builder.JumpRelative(0x30, full); // JR NC
        Builder.Emit(0x34); // INC (HL)
        Builder.LoadBFromA();
        Builder.AddAFromA();
        Builder.AddAFromB();
        Builder.IncrementHl();
        Builder.Emit(0x85); // ADD A,L
        Builder.LoadLFromA();
        Builder.JumpRelative(0x30, noCarry); // JR NC
        Builder.Emit(0x24); // INC H
        Builder.Label(noCarry);
        Builder.PopDe();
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

    // DE = the source column the camera just queued, C = its tilemap column: frees the lists of columns no longer
    // queued, takes a list for this one and fills it. A camera that queues one column at a time committed the last
    // one, so its one list is taken whatever it held.
    private void EmitQueuedRoutine()
    {
        var take = Builder.CreateLabel("collect_edge_list_take");
        var past = Builder.CreateLabel("collect_edge_list_past");
        Builder.Label(QueuedLabel);
        EmitStoreSource();
        Builder.LoadAFromC();
        Builder.StoreA(Lists.TargetColumn);
        if (target.QueuedColumns is { } queued)
        {
            Z80FamilyEdgeLists.EmitFreeStaleList(Builder, Axis, queued, Lists.List0);
            Z80FamilyEdgeLists.EmitFreeStaleList(Builder, Axis, queued, Lists.List1);
            Z80FamilyEdgeLists.EmitTakeList(Builder, Axis, FindLabel, take, Lists.ListLow);
        }
        else
        {
            Builder.LoadHl(Lists.List0);
            Builder.Label(take);
            EmitSelectList();
        }

        Builder.LoadA(Lists.SourceLow);
        Builder.StoreAToHlIncrement();
        Builder.LoadA((ushort)(Lists.SourceLow + 1));
        Builder.StoreAToHlIncrement();
        Builder.LoadA(Lists.TargetColumn);
        Builder.StoreAToHlIncrement();
        Builder.XorA();
        Builder.StoreHlA();

        // LocatedColumnLow/High = the local column of the source column, in the active world.
        var column = Cells.LocatedColumnLow;
        if (target.WorldOriginColumnLow is { } origin)
        {
            Builder.LoadA(origin);
            Builder.LoadBFromA();
            Builder.LoadA(Lists.SourceLow);
            Builder.SubtractB();
            Builder.LoadLFromA();
            Builder.LoadA((ushort)(origin + 1));
            Builder.LoadBFromA();
            Builder.LoadA((ushort)(Lists.SourceLow + 1));
            Builder.SbcB();
            Builder.Emit(0xD8); // RET C: before the world
            Builder.LoadHFromA();
            Builder.StoreHlAbsolute(column);
            cells.Target.EmitJumpUnlessBelowWorldSize(rows: false, past);
        }
        else
        {
            Builder.LoadA(Lists.SourceLow);
            Builder.StoreA(column);
            Builder.LoadA((ushort)(Lists.SourceLow + 1));
            Builder.StoreA((ushort)(column + 1));
            if (target.QueuesColumnsPastWorld)
            {
                Builder.LoadHlAbsolute(column);
                cells.Target.EmitJumpUnlessBelowWorldSize(rows: false, past);
            }
        }

        Builder.JumpAbsolute(FillLabel);
        Builder.Label(past);
        Builder.Emit(0xC9); // RET: past the world
    }

    // LocatedColumnLow/High = a local column of the world: the list at ListLow gets the replacement tile of each of its
    // collected cells the column holds.
    private void EmitCollectFillRoutine(Z80FamilyCollectibles emitter, WorldCollectiblePlan.World world)
    {
        var collectibles = world.Collectibles;
        var layout = cells.Target.CollectibleLayout;
        var prefix = Z80FamilyCollectibles.WorldPrefix(world.Id);
        var loop = Builder.CreateLabel($"{prefix}_fill_loop");
        var next = Builder.CreateLabel($"{prefix}_fill_next");
        var noCarry = Builder.CreateLabel($"{prefix}_fill_no_carry");
        var done = Builder.CreateLabel($"{prefix}_fill_done");
        Builder.Label($"{prefix}_fill");

        // Scratch = the tile offset of the cell's column within its collectible.
        Builder.LoadA(Cells.LocatedColumnLow);
        Builder.AndImmediate(collectibles.CellWidth - 1);
        Builder.StoreA(Lists.Scratch);
        emitter.EmitAuthoredColumnToA(collectibles, done);
        Builder.LoadEFromA();
        Builder.LoadDImmediate(0);
        Builder.LoadHl($"{prefix}_columns");
        Builder.AddHlDe();
        Builder.LoadAFromHlIncrement();
        Builder.StoreA(layout.Index);
        Builder.LoadBFromA();
        Builder.LoadAFromHl();
        Builder.StoreA(layout.End);
        Builder.CompareB();
        Builder.Emit(0xC8); // RET Z: no collectible in the column

        Builder.Label(loop);
        Builder.LoadA(layout.Index);
        Builder.LoadEFromA();
        Builder.JumpAbsolute(0xCD, Z80FamilyCollectibles.BitLabel); // CALL
        Builder.LoadAFromHl();
        Builder.AndAFromB();
        Builder.JumpAbsolute(0xCA, next); // JP Z: still there

        // LocatedRow = its first cell row; HL walks its kind's replacement tiles down the column.
        Builder.LoadA(layout.Index);
        Builder.LoadEFromA();
        Builder.LoadDImmediate(0);
        Builder.LoadHl($"{prefix}_rows");
        Builder.AddHlDe();
        Builder.LoadAFromHl();
        for (var shift = 0; shift < collectibles.ShiftY; shift++)
        {
            Builder.AddAFromA();
        }

        Builder.StoreA(Cells.LocatedRow);
        if (collectibles.Kinds.Count > 1)
        {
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
        Builder.LoadA(Lists.Scratch);
        Builder.AddAFromB();
        Builder.LoadHl($"{prefix}_tiles");
        Builder.Emit(0x85); // ADD A,L
        Builder.LoadLFromA();
        Builder.JumpRelative(0x30, noCarry); // JR NC
        Builder.Emit(0x24); // INC H
        Builder.Label(noCarry);
        EmitFillRows(Cells.LocatedRow, collectibles.CellWidth, collectibles.CellHeight, $"{prefix}_fill_skip");

        Builder.Label(next);
        Builder.LoadA(layout.Index);
        Builder.IncrementA();
        Builder.StoreA(layout.Index);
        Builder.LoadBFromA();
        Builder.LoadA(layout.End);
        Builder.CompareB();
        Builder.JumpAbsolute(0xC2, loop); // JP NZ
        Builder.Label(done);
        Builder.Emit(0xC9); // RET
    }

    // HL = the first tile of a cell's column in a table of cells cellWidth tiles wide: each of its cellHeight rows the
    // queued column holds joins the list, the first at the local row at firstRow, and the list of a row that waits for
    // that row too.
    private void EmitFillRows(ushort firstRow, int cellWidth, int cellHeight, string skipName)
    {
        for (var y = 0; y < cellHeight; y++)
        {
            var skip = Builder.CreateLabel(skipName);
            Builder.LoadAFromHl();
            Builder.LoadCFromA();
            Builder.PushHl();
            var listRow = y + target.EdgeListRowPadding;
            target.EmitColumnPlaceToHl(firstRow, listRow, skip);
            rows?.EmitBeforeColumnAdd(firstRow, listRow);
            Builder.JumpAbsolute(0xCD, AddLabel); // CALL
            rows?.EmitCrossFromColumn();
            Builder.Label(skip);
            Builder.PopHl();
            for (var step = 0; step < cellWidth; step++)
            {
                Builder.IncrementHl();
            }
        }
    }

    // LocatedColumnLow/High = a local column of the active world: the list at ListLow gets the tile of each changed
    // cell of the column, in the rows the column holds.
    private void EmitChangeFillRoutine()
    {
        var plan = cells.Plan;
        var loop = Builder.CreateLabel("settile_fill_loop");
        var next = Builder.CreateLabel("settile_fill_next");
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
        Builder.LoadA(Cells.LocatedColumnLow);
        Builder.AndImmediate(plan.CellWidth - 1);
        Builder.StoreA(Lists.SubColumn);
        Builder.LoadHlAbsolute(Cells.LocatedColumnLow);
        cells.EmitShiftHlRight(plan.ShiftX);
        Builder.LoadAFromL(); // an authored column inside the world, below 256
        Builder.StoreA(Cells.Column);
        Builder.LoadA(Cells.Count);
        Builder.StoreA(Lists.Left);
        Builder.LoadHl(Cells.Entries);
        Builder.Label(loop);
        Builder.LoadA(Cells.Column);
        Builder.LoadBFromA();
        Builder.LoadAFromHl();
        Builder.CompareB();
        Builder.JumpAbsolute(0xC2, next); // JP NZ: another column
        Builder.PushHl();
        Builder.IncrementHl();
        Builder.LoadAFromHlIncrement(); // its row
        for (var shift = 0; shift < plan.ShiftY; shift++)
        {
            Builder.AddAFromA();
        }

        Builder.StoreA(Lists.CellRow);
        Builder.LoadAFromHl(); // its tile
        for (var shift = 0; shift < plan.ShiftX + plan.ShiftY; shift++)
        {
            Builder.AddAFromA();
        }

        Builder.LoadBFromA();
        Builder.LoadA(Lists.SubColumn);
        Builder.AddAFromB();
        Builder.LoadEFromA();
        Builder.LoadDImmediate(0);
        Builder.LoadA(Cells.TilesLow);
        Builder.LoadLFromA();
        Builder.LoadA((ushort)(Cells.TilesLow + 1));
        Builder.LoadHFromA();
        Builder.AddHlDe();
        EmitFillRows(Lists.CellRow, plan.CellWidth, plan.CellHeight, "settile_fill_skip");
        Builder.PopHl();
        Builder.Label(next);
        Builder.IncrementHl();
        Builder.IncrementHl();
        Builder.IncrementHl();
        Builder.LoadA(Lists.Left);
        Builder.DecrementA();
        Builder.StoreA(Lists.Left);
        Builder.JumpAbsolute(0xC2, loop); // JP NZ
        Builder.Emit(0xC9); // RET
    }

    // DE = the source column just committed, in the vertical blank: its list goes to the tilemap and goes free.
    private void EmitApplyRoutine() =>
        Z80FamilyEdgeLists.EmitApplyRoutine(Builder, Axis, ApplyLabel, target.EmitTilemapWriteAtDe);

    // DE = the source column of a staged column the camera committed: its list goes free.
    private void EmitFreeRoutine()
    {
        Builder.Label(FreeLabel);
        EmitStoreSource();
        Builder.JumpAbsolute(0xCD, FindLabel); // CALL
        Builder.Emit(0xD8); // RET C
        Z80FamilyEdgeLists.EmitListToCount(Builder, Axis);
        Builder.Emit(0x36, Lists.Free); // LD (HL),n
        Builder.Emit(0xC9); // RET
    }

    // On the main thread, before the camera commits a staged edge: each list's writes go into the bytes of the
    // resident slot of its source edge, so the commit's copy carries them, whenever the slot was staged. A list is
    // written again before each commit, so a write that joined it since counts too. A column's write is placed by its
    // tilemap row.
    private void EmitPatchRoutine(IZ80FamilyPackedColumnListPrimitives packed, Z80FamilyPackedColumnSlots slots)
    {
        Builder.Label(PatchLabel);
        Z80FamilyEdgeLists.EmitPatchLists(
            Builder,
            Axis,
            slots,
            PackedCameraStateProtocol.Column,
            slots.TilemapRows,
            Lists.Tile,
            () =>
            {
                // DE = the write's tilemap address, Tile = its tile; B = its tilemap row.
                Builder.LoadAFromHlIncrement();
                Builder.LoadEFromA();
                Builder.LoadAFromHlIncrement();
                Builder.LoadDFromA();
                Builder.LoadAFromHlIncrement();
                Builder.StoreA(Lists.Tile);
                packed.EmitTilemapRowFromDe();
                Builder.LoadBFromA();
            },
            "collect_patch");
        rows?.EmitPatchLists(packed, slots);
        Builder.Emit(0xC9); // RET
    }
}
