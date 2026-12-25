namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// The tile-change queries of a Z80-family target, emitted once for the Game Boy, the Master System and the Game Gear
/// (ADR 0016 D3.2): the change of one cell, kind and flag reads, and the routines they call,
/// <c>settile_world</c>, <c>settile_cell</c>, <c>settile_lookup</c>, <c>settile_read</c>, <c>settile_kind_at</c>,
/// and <c>settile_set</c>, with the world and flag tables; and the routines it shares with the
/// collectibles (<see cref="Z80FamilyCollectibles"/>), <c>world_cell_locate</c>, which finds the 8x8 cell under a
/// pixel, and <c>world_cell_flags</c>, which reads the world's flags under it. The target answers the hardware
/// questions through <see cref="IZ80FamilyTileChangePrimitives"/>; the room in a streamed edge stays the target's, the
/// shared enqueue (<see cref="Z80FamilyRedrawQueue.EnqueueLabel"/>) redraws a change, and
/// <see cref="Z80FamilyColumnLists"/> fills the edge list of a column the camera queues on the targets that use it.
/// </summary>
/// <remarks>
/// The program keeps its changes in a list of <see cref="WorldTileChanges.Capacity"/> entries, each an authored
/// column, an authored row and the number of the tile it shows, in order of row, then column (#4071): a search of a
/// cell finds the first change on or past its row by unrolled fixed-step binary search (#4285), and stops at the first
/// change past it. Each world whose
/// tilesets name the program's tiles gets one ROM table: whether it has each tile, then each tile's picture, cell by
/// cell, row by row. One table gives every tile's flags byte.
/// </remarks>
public sealed class Z80FamilyTileChanges : IWorldTileChangePort
{
    public const string SetLabel = "settile_set";
    public const string ChangeLabel = "settile_change";
    public const string CellLabel = "settile_cell";
    public const string LookupLabel = "settile_lookup";
    private const string LookupRowLabel = "settile_lookup_row";
    public const string ReadLabel = "settile_read";
    public const string KindAtLabel = "settile_kind_at";
    public const string WorldLabel = "settile_world";
    public const string FlagsLabel = "settile_flags";

    /// <summary>
    /// XLow, YLow = a world pixel: LocatedColumnLow and LocatedRow = the local 8x8 cell under it, carry clear; carry
    /// set when the pixel is outside the active world or past its 255th 8x8 row. Clobbers A, B, C, H and L.
    /// </summary>
    public const string LocateLabel = "world_cell_locate";

    /// <summary>XLow, YLow = a world pixel: A = the flags byte of the active world's cell under it, as the world holds it.</summary>
    public const string WorldFlagsLabel = "world_cell_flags";

    private readonly IZ80FamilyTileChangePrimitives target;
    private readonly WorldTileChangePlan plan;
    private readonly IReadOnlyList<WorldTileFlags> flags;
    private readonly int tileNames;
    private bool emittedLocate;
    private bool emittedWorldFlags;

    public Z80FamilyTileChanges(IZ80FamilyTileChangePrimitives target, WorldTileChangePlan plan, IReadOnlyList<WorldTileFlags> flags, int tileNames)
    {
        this.target = target;
        this.plan = plan;
        this.flags = flags;
        this.tileNames = tileNames;
    }

    public IZ80FamilyTileChangePrimitives Target => target;

    public IZ80FamilyCodeBuilder Builder => target.Builder;

    public Z80FamilyTileChangeLayout Layout => target.Layout;

    /// <summary>The worlds whose tilesets name the program's tiles, and the cell a change covers.</summary>
    public WorldTileChangePlan Plan => plan;

    /// <summary>The tiles the program names, whose flags start a world's table.</summary>
    public int TileNames => tileNames;

    /// <summary>Whether some world holds a tile the program draws, so a cell may hold a change.</summary>
    public bool HasChanges => plan.Worlds.Count != 0;

    // Whether a query reads the list: a world holds a tile the program draws, and the routines that read a changed
    // world's tiles one at a time are emitted.
    private bool QueriesReadList => plan.Worlds.Count != 0 && target.QueriesReadFlags;

    /// <summary>Whether the read of a cell's kind reads the list while it holds a change, through <see cref="KindAtLabel"/>.</summary>
    public bool ReadsChangedCells => QueriesReadList;

    /// <summary>The label of a world's table.</summary>
    public static string WorldTableLabel(int id) => $"settile_w{id}";

    /// <summary>
    /// The change of one cell: the pixel into the scratch, the tile's number, a constant or a run-time value (#3329),
    /// then <c>settile_set</c>; A = 1 or 0.
    /// </summary>
    public void EmitSetTile(SdkSetWorldTileCall operation)
    {
        if (operation.RuntimeTile is null)
        {
            WorldTileChangePlan.RequireNamedTile(operation.TileIndex, tileNames);
        }

        if (plan.Worlds.Count == 0)
        {
            Builder.XorA();
            return;
        }

        EmitWord(operation.WorldX, operation.WorldXOffset, Layout.XLow);
        EmitWord(operation.WorldY, operation.WorldYOffset, Layout.YLow);
        if (operation.RuntimeTile is not { } tile)
        {
            Builder.LoadAImmediate(operation.TileIndex);
            Builder.StoreA(Layout.Tile);
            Builder.CallBanked(SetLabel);
            return;
        }

        // A run-time number (#3329) whose low byte no name has changes nothing, as a change the list refuses.
        var named = Builder.CreateLabel("settile_named");
        var done = Builder.CreateLabel("settile_runtime_done");
        target.EmitWordExpressionToA(tile, highByte: false);
        Builder.CompareImmediate(checked((byte)tileNames));
        Builder.JumpRelative(0x38, named); // JR C: a named tile
        Builder.XorA();
        Builder.JumpRelative(0x18, done); // JR
        Builder.Label(named);
        Builder.StoreA(Layout.Tile);
        Builder.CallBanked(SetLabel);
        Builder.Label(done);
    }

    // The list fits in one page. HL returns the row and column, A the count or flags.
    public void EmitReadChangeList(SdkReadChangeListCall read)
    {
        if (!HasChanges)
        {
            if (read.Kind == SdkTileChangeOperationKind.ChangeCell) Builder.LoadHl(0);
            else Builder.XorA();
            return;
        }

        if (read.Index is not { } index)
        {
            Builder.LoadA(Layout.Count);
            return;
        }

        if (read.Kind == SdkTileChangeOperationKind.ChangeRow)
        {
            target.EmitByteExpressionToA(index);
            Builder.LoadDFromA();
            Builder.JumpAbsolute(0xCD, LookupRowLabel);
            Builder.LoadAFromL();
            Builder.SubtractAImmediate(Layout.Entries & 255);
            // Entries are triples. Multiply the byte offset by 171,
            // the inverse of three modulo 256, to recover its index.
            Builder.LoadBFromA();
            Builder.AddAFromA();
            Builder.AddAFromA();
            Builder.AddAFromB();
            Builder.LoadCFromA();
            for (int i = 0; i < 4; ++i) Builder.AddAFromA();
            Builder.AddAFromC();
            Builder.AddAFromA();
            Builder.AddAFromB();
            return;
        }

        var valid = Builder.CreateLabel("change_valid");
        var done = Builder.CreateLabel("change_done");
        target.EmitByteExpressionToA(index);
        Builder.LoadHl(Layout.Count);
        Builder.Emit(0xBE); // CP (HL)
        Builder.JumpRelative(0x38, valid); // JR C
        if (read.Kind == SdkTileChangeOperationKind.ChangeCell) Builder.LoadHl(0);
        else Builder.XorA();
        Builder.JumpRelative(0x18, done);
        Builder.Label(valid);
        Builder.LoadBFromA();
        Builder.AddAFromA();
        Builder.AddAFromB();
        Builder.AddAImmediate(Layout.Entries & 0xFF);
        Builder.LoadLFromA();
        Builder.LoadHImmediate(Layout.Entries >> 8);
        if (read.Kind == SdkTileChangeOperationKind.ChangeCell)
        {
            Builder.LoadAFromHlIncrement();
            Builder.Emit(0x66); // LD H,(HL)
            Builder.LoadLFromA();
        }
        else
        {
            EmitChangeFlags();
        }
        Builder.Label(done);
    }

    /// <summary>
    /// Reads the change list entry of one cell through <c>settile_change</c> (#4074): A = its tile number plus 1, or 0
    /// when the cell has no change or lies outside the active world.
    /// </summary>
    public void EmitReadTileChange(SdkReadWorldTileChangeCall operation)
    {
        if (plan.Worlds.Count == 0)
        {
            Builder.XorA();
            return;
        }

        EmitWord(operation.WorldX, operation.WorldXOffset, Layout.XLow);
        EmitWord(operation.WorldY, operation.WorldYOffset, Layout.YLow);
        Builder.JumpAbsolute(0xCD, ChangeLabel); // CALL
    }

    /// <summary>
    /// Scene.TileFlagsAt at a byte pixel: while the list holds a change, <c>settile_read</c> answers the cell's flags,
    /// its change's for a changed cell; otherwise the world's read answers them.
    /// </summary>
    public void EmitFlagsGuard(SdkByteExpression x, SdkByteExpression y, Action emitWorldRead)
    {
        var world = Builder.CreateLabel("settile_flags_world");
        var end = Builder.CreateLabel("settile_flags_end");
        EmitJumpWithoutChange(world);
        EmitByteAsWord(x, Layout.XLow);
        EmitByteAsWord(y, Layout.YLow);
        Builder.JumpAbsolute(0xCD, ReadLabel); // CALL
        Builder.JumpAbsolute(end);
        Builder.Label(world);
        emitWorldRead();
        Builder.Label(end);
    }

    // The word at `word`, low byte first: the byte expression, with a high byte of 0.
    private void EmitByteAsWord(SdkByteExpression value, ushort word)
    {
        target.EmitByteExpressionToA(value);
        Builder.StoreA(word);
        Builder.XorA();
        Builder.StoreA((ushort)(word + 1));
    }

    /// <summary>
    /// The change runtime's routines and tables. A kind read of an unchanged cell jumps to
    /// <paramref name="kindFixupLabel"/> with A = the cell's kind, which answers a collected cell's replacement kind;
    /// none without collectibles.
    /// </summary>
    public void EmitRoutines(string? kindFixupLabel)
    {
        Builder.Label(FlagsLabel);
        Builder.Emit(flags.Select(tileFlags => (byte)tileFlags).ToArray());
        foreach (var world in plan.Worlds)
        {
            Builder.Label(WorldTableLabel(world.Id));
            Builder.Emit(world.Table.Bytes);
        }

        EmitWorldRoutine();
        EmitLocateRoutine();
        EmitCellRoutine();
        EmitLookupRoutine();
        if (target.ReadsTileChanges)
        {
            EmitChangeRoutine();
        }

        // The routines that read a changed world's tiles one at a time read its flags, which only a program whose
        // queries read them keeps.
        if (target.QueriesReadFlags)
        {
            EmitWorldFlagsRoutine();
            EmitReadRoutine();
            EmitKindAtRoutine(kindFixupLabel);
        }

        Builder.BankedRoutine(() => plan.EmitSet(SetLabel, Builder, this)); // on a change
    }

    private void EmitJumpWithoutChange(string world)
    {
        Builder.LoadA(Layout.Count);
        Builder.Emit(0xB7); // OR A
        Builder.JumpAbsolute(0xCA, world); // JP Z: no change
    }

    /// <summary>The word at <paramref name="word"/>, low byte first: the expression plus <paramref name="offset"/>.</summary>
    public void EmitWord(SdkWordExpression value, int offset, ushort word)
    {
        target.EmitWordExpressionToHl(value, offset);
        Builder.StoreHlAbsolute(word);
    }

    // HL = the active world's table, or carry set when the active world has none.
    private void EmitWorldRoutine()
    {
        Builder.Label(WorldLabel);
        if (plan.Worlds is [{ Id: 0 } only])
        {
            Builder.LoadHl(WorldTableLabel(only.Id));
            Builder.Emit(0xB7); // OR A: clears carry
            Builder.Emit(0xC9); // RET
            return;
        }

        Builder.LoadA(Layout.ActiveWorld);
        foreach (var world in plan.Worlds)
        {
            var other = Builder.CreateLabel("settile_world_other");
            Builder.CompareImmediate(world.Id);
            Builder.JumpRelative(0x20, other); // JR NZ
            Builder.LoadHl(WorldTableLabel(world.Id));
            Builder.Emit(0xB7); // OR A: clears carry
            Builder.Emit(0xC9); // RET
            Builder.Label(other);
        }

        Builder.Emit(0x37); // SCF
        Builder.Emit(0xC9); // RET
    }

    /// <summary>The routine that finds the 8x8 cell under a pixel (<see cref="LocateLabel"/>), once.</summary>
    public void EmitLocateRoutine()
    {
        if (emittedLocate)
        {
            return;
        }

        emittedLocate = true;
        var outside = Builder.CreateLabel("world_cell_outside");
        Builder.Label(LocateLabel);
        Builder.LoadHlAbsolute(Layout.XLow);
        Builder.Emit(0xCB, 0x7C); // BIT 7,H
        Builder.JumpRelative(0x20, outside); // JR NZ: left of the world
        EmitShiftHlRight(3);
        Builder.StoreHlAbsolute(Layout.LocatedColumnLow);
        target.EmitJumpUnlessBelowWorldSize(rows: false, outside); // right of it
        Builder.LoadHlAbsolute(Layout.YLow);
        Builder.Emit(0xCB, 0x7C); // BIT 7,H
        Builder.JumpRelative(0x20, outside); // JR NZ: above it
        EmitShiftHlRight(3);
        Builder.LoadAFromH();
        Builder.Emit(0xB7); // OR A
        Builder.JumpRelative(0x20, outside); // JR NZ: past the 255th row
        target.EmitJumpUnlessBelowWorldSize(rows: true, outside); // below it
        Builder.LoadAFromL();
        Builder.StoreA(Layout.LocatedRow);
        Builder.Emit(0xB7); // OR A: clears carry
        Builder.Emit(0xC9); // RET
        Builder.Label(outside);
        Builder.Emit(0x37); // SCF
        Builder.Emit(0xC9); // RET
    }

    /// <summary>The routine that reads the world's flags under a pixel (<see cref="WorldFlagsLabel"/>), once.</summary>
    public void EmitWorldFlagsRoutine()
    {
        if (emittedWorldFlags)
        {
            return;
        }

        emittedWorldFlags = true;
        Builder.Label(WorldFlagsLabel);
        target.EmitWorldFlags();
    }

    // XLow, YLow = a world pixel: LocatedColumnLow and LocatedRow = its local 8x8 cell, Column and Row its authored
    // cell; carry set when the pixel is outside the active world or past its 255th 8x8 row.
    private void EmitCellRoutine()
    {
        Builder.Label(CellLabel);
        Builder.JumpAbsolute(0xCD, LocateLabel); // CALL
        Builder.Emit(0xD8); // RET C: outside
        Builder.LoadHlAbsolute(Layout.LocatedColumnLow);
        EmitShiftHlRight(plan.ShiftX);
        Builder.LoadAFromL(); // an authored column inside the world, below 256
        Builder.StoreA(Layout.Column);
        Builder.LoadA(Layout.LocatedRow);
        Builder.ShiftARight(plan.ShiftY);
        Builder.StoreA(Layout.Row);
        Builder.Emit(0xB7); // OR A: clears carry
        Builder.Emit(0xC9); // RET
    }

    /// <summary>HL = HL shifted right <paramref name="shift"/> times, unsigned.</summary>
    public void EmitShiftHlRight(int shift)
    {
        for (var step = 0; step < shift; step++)
        {
            Builder.Emit(0xCB, 0x3C); // SRL H
            Builder.Emit(0xCB, 0x1D); // RR L
        }
    }

    // settile_lookup_row: D = an authored row: HL = the first change in Entries with entry.row >= D (or L == E when
    // every change lies above D), E = the list's end, low byte. Uses unrolled fixed-step binary search (steps of
    // 48, 24, 12, 6, 3 bytes) for constant O(log N) lookup regardless of world position (#4285). Clobbers A and B;
    // keeps C and D.
    // settile_lookup: Column, Row = an authored cell: HL = its change and carry clear, or carry set when it has none,
    // with HL = the place a change of the cell takes, the first change past it. E = the list's end, low byte.
    private void EmitLookupRoutine()
    {
        var columns = Builder.CreateLabel("settile_lookup_columns");
        var at = Builder.CreateLabel("settile_lookup_at");
        var none = Builder.CreateLabel("settile_lookup_none");
        if ((Layout.Entries & 0xFF) + (WorldTileChanges.Capacity * 3) > 0xFF)
        {
            throw new InternalCompilerError("The change list and its end must lie in one 256-byte page.");
        }

        var entriesLow = Layout.Entries & 0xFF;
        Builder.Label(LookupRowLabel);
        EmitEndToE();
        Builder.LoadHImmediate(Layout.Entries >> 8);
        Builder.Emit(0x2E, checked((byte)entriesLow)); // LD L,entriesLow
        Builder.LoadAFromL();
        Builder.Emit(0xBB); // CP E
        Builder.Emit(0xC8); // RET Z: list is empty (L == E)
        Builder.Emit(0x2C); // INC L: entry[0].row
        Builder.LoadAFromHl();
        Builder.Emit(0x2D); // DEC L: L = entriesLow (keeps A)
        Builder.Emit(0xBA); // CP D: entry[0].row vs D
        Builder.Emit(0xD0); // RET NC: entry[0].row >= D

        // Invariant: entry(L).row < D and L < E. Advance L by powers-of-two multiples of 3 while staying < E and < D.
        foreach (var stepEntries in WorldTileChanges.SearchSteps)
        {
            var skip = Builder.CreateLabel($"settile_lookup_step_{stepEntries}");
            var stepBytes = checked((byte)(stepEntries * 3));
            Builder.LoadAFromL();
            Builder.AddAImmediate(stepBytes);
            Builder.JumpRelative(0x38, skip); // JR C: past page
            Builder.Emit(0xBB); // CP E
            Builder.JumpRelative(0x30, skip); // JR NC: >= E
            Builder.Emit(0x45); // LD B,L: save current L
            Builder.LoadLFromA();
            Builder.Emit(0x2C); // INC L: cand.row
            Builder.LoadAFromHl();
            Builder.Emit(0xBA); // CP D: cand.row vs D
            Builder.Emit(0x2D); // DEC L: L = cand (keeps carry)
            Builder.JumpRelative(0x38, skip); // JR C: cand.row < D -> keep L = cand
            Builder.Emit(0x68); // LD L,B: restore L
            Builder.Label(skip);
        }

        // L is the largest entry with entry.row < D, so L + 3 is the first entry with entry.row >= D (or E).
        EmitNextChange();
        Builder.Emit(0xC9); // RET

        Builder.Label(LookupLabel);
        Builder.LoadA(Layout.Column);
        Builder.LoadCFromA();
        Builder.LoadA(Layout.Row);
        Builder.LoadDFromA();
        Builder.JumpAbsolute(0xCD, LookupRowLabel); // CALL: HL = first entry >= Row, E = ListEnd
        Builder.LoadAFromL();
        Builder.Emit(0xBB); // CP E
        Builder.JumpRelative(0x28, none); // JR Z: every entry lies above Row
        Builder.Emit(0x2C); // INC L: entry(L).row
        Builder.LoadAFromHl();
        Builder.Emit(0x2D); // DEC L: restore L (keeps A)
        Builder.Emit(0xBA); // CP D
        Builder.JumpRelative(0x20, none); // JR NZ: past Row
        Builder.Label(columns);
        Builder.LoadAFromHl(); // its column
        Builder.Emit(0xB9); // CP C
        Builder.JumpRelative(0x30, at); // JR NC: on or past Column
        EmitNextChange();
        Builder.LoadAFromL();
        Builder.Emit(0xBB); // CP E
        Builder.JumpRelative(0x28, none); // JR Z: the list's end
        EmitRowToA();
        Builder.Emit(0xBA); // CP D
        Builder.JumpRelative(0x28, columns); // JR Z: Row still
        Builder.JumpRelative(0x18, none);
        Builder.Label(at);
        Builder.Emit(0xC8); // RET Z: exact match, carry clear
        Builder.Label(none);
        Builder.Emit(0x37); // SCF
        Builder.Emit(0xC9); // RET
    }

    // E = the low byte of the list's end, past its last change. Clobbers A and B.
    private void EmitEndToE()
    {
        Builder.LoadA(Layout.Count);
        Builder.LoadBFromA();
        Builder.AddAFromA();
        Builder.AddAFromB();
        Builder.AddAImmediate(Layout.Entries & 0xFF);
        Builder.LoadEFromA();
    }

    // HL = a change: A = its row. Keeps the carry.
    private void EmitRowToA()
    {
        Builder.Emit(0x2C); // INC L
        Builder.LoadAFromHl();
        Builder.Emit(0x2D); // DEC L
    }

    // HL = a change: HL = the next, in the list's page.
    private void EmitNextChange() => Builder.Emit(0x2C, 0x2C, 0x2C); // INC L x3

    // HL = a change: A = the flags byte of its tile, DE = its tile.
    public void EmitChangeFlags()
    {
        Builder.IncrementHl();
        Builder.IncrementHl();
        Builder.LoadAFromHl();
        Builder.LoadEFromA();
        Builder.LoadDImmediate(0);
        Builder.LoadHl(FlagsLabel);
        Builder.AddHlDe();
        Builder.LoadAFromHl();
    }

    // XLow, YLow = a world pixel: A = the change's tile number plus 1 when the cell under it holds a change, else 0 (#4074).
    private void EmitChangeRoutine()
    {
        var zero = Builder.CreateLabel("settile_change_zero");
        Builder.Label(ChangeLabel);
        Builder.LoadA(Layout.Count);
        Builder.Emit(0xB7); // OR A
        Builder.Emit(0xC8); // RET Z: no change
        Builder.JumpAbsolute(0xCD, CellLabel); // CALL
        Builder.JumpRelative(0x38, zero); // JR C: outside the world
        Builder.JumpAbsolute(0xCD, LookupLabel); // CALL
        Builder.JumpRelative(0x38, zero); // JR C: unchanged
        Builder.IncrementHl();
        Builder.IncrementHl();
        Builder.LoadAFromHl();
        Builder.Emit(0x3C); // INC A
        Builder.Emit(0xC9); // RET
        Builder.Label(zero);
        Builder.XorA();
        Builder.Emit(0xC9); // RET
    }

    // XLow, YLow = a world pixel: A = the flags byte of the cell under it, its change's when it has one, else the
    // world's.
    private void EmitReadRoutine()
    {
        var world = Builder.CreateLabel("settile_read_world");
        Builder.Label(ReadLabel);
        Builder.JumpAbsolute(0xCD, CellLabel); // CALL
        Builder.JumpRelative(0x38, world); // JR C: no cell a change holds
        Builder.JumpAbsolute(0xCD, LookupLabel); // CALL
        Builder.JumpRelative(0x38, world); // JR C: unchanged
        EmitChangeFlags();
        Builder.Emit(0xC9); // RET
        Builder.Label(world);
        Builder.JumpAbsolute(WorldFlagsLabel);
    }

    // A cell's kind while the list holds a change, XLow, YLow = a world pixel: A = the kind of the cell under it,
    // its change's, else the world's, which `fixup` turns into a collected cell's replacement kind.
    private void EmitKindAtRoutine(string? fixup)
    {
        var unchanged = Builder.CreateLabel("settile_kind_at_unchanged");
        Builder.Label(KindAtLabel);
        Builder.JumpAbsolute(0xCD, CellLabel); // CALL
        Builder.JumpRelative(0x38, unchanged); // JR C: no cell a change holds
        Builder.JumpAbsolute(0xCD, LookupLabel); // CALL
        Builder.JumpRelative(0x38, unchanged); // JR C
        EmitChangeFlags();
        EmitKindFromFlags();
        Builder.Emit(0xC9); // RET
        Builder.Label(unchanged);
        Builder.JumpAbsolute(0xCD, WorldFlagsLabel); // CALL
        EmitKindFromFlags();
        if (fixup is not null)
        {
            Builder.JumpAbsolute(fixup);
        }
        else
        {
            Builder.Emit(0xC9); // RET
        }
    }

    /// <summary>A = the kind a flags byte in A holds.</summary>
    public void EmitKindFromFlags()
    {
        Builder.ShiftARight(WorldTileKinds.Shift);
    }

    // XLow, YLow = the pixel and Tile = the tile's number, on entry to settile_set: TilesLow = the world's first picture.
    void IWorldTileChangePort.EmitJumpUnlessDrawable(string refused)
    {
        if (plan.RefusedWhileActivating)
        {
            Builder.LoadA(Layout.PendingWorld);
            Builder.Emit(0xB7); // OR A
            Builder.JumpAbsolute(0xC2, refused); // JP NZ: an activation is pending
        }

        Builder.JumpAbsolute(0xCD, CellLabel); // CALL
        Builder.JumpAbsolute(0xDA, refused); // JP C: outside the world
        Builder.JumpAbsolute(0xCD, WorldLabel); // CALL
        Builder.JumpAbsolute(0xDA, refused); // JP C: the world has no tile the program draws
        Builder.LoadA(Layout.Tile);
        Builder.LoadEFromA();
        Builder.LoadDImmediate(0);
        Builder.PushHl();
        Builder.AddHlDe();
        Builder.LoadAFromHl();
        Builder.PopHl();
        Builder.Emit(0xB7); // OR A
        Builder.JumpAbsolute(0xCA, refused); // JP Z: not this one
        Builder.LoadDe(checked((ushort)tileNames));
        Builder.AddHlDe();
        Builder.StoreHlAbsolute(Layout.TilesLow);
    }

    void IWorldTileChangePort.EmitJumpUnlessRedrawFits(string refused)
    {
        Z80FamilyRedrawQueue.EmitJumpUnlessRoom(target, plan.Cells, refused);
        if (target.RoomLabel is { } room)
        {
            // Mask = 0 when the cell changed already, which the room check reads (box queries own the byte otherwise).
            Builder.JumpAbsolute(0xCD, LookupLabel); // CALL
            Builder.Emit(0x9F); // SBC A,A: 0 when found
            Builder.StoreA(Layout.Mask);
            Builder.JumpAbsolute(0xCD, room); // CALL
            Builder.JumpAbsolute(0xDA, refused); // JP C: a streamed edge has no room for it
        }
    }

    // The cursor is HL, with E = the list's end.
    void IWorldTileChangePort.EmitLookup(string found)
    {
        Builder.JumpAbsolute(0xCD, LookupLabel); // CALL
        Builder.JumpAbsolute(0xD2, found); // JP NC
    }

    void IWorldTileChangePort.EmitJumpIfCountAtLeast(int count, string label)
    {
        Builder.LoadA(Layout.Count);
        Builder.CompareImmediate(checked((byte)count));
        Builder.JumpAbsolute(0xD2, label); // JP NC
    }

    void IWorldTileChangePort.EmitInsert(string next)
    {
        var move = Builder.CreateLabel("settile_set_move");
        var put = Builder.CreateLabel("settile_set_put");
        Builder.LoadAFromE();
        Builder.Emit(0x95); // SUB L: the bytes past its place
        Builder.JumpRelative(0x28, put); // JR Z: at the end
        Builder.LoadBFromA();
        Builder.PushHl();
        Builder.Emit(0x6B); // LD L,E
        Builder.Label(move); // from the last byte
        Builder.Emit(0x2D); // DEC L
        Builder.LoadAFromHl();
        EmitNextChange();
        Builder.StoreHlA();
        Builder.Emit(0x2D, 0x2D, 0x2D); // DEC L x3
        Builder.DecrementBJumpIfNotZero(move);
        Builder.PopHl();
        Builder.Label(put);
        Builder.LoadA(Layout.Column);
        Builder.StoreAToHlIncrement();
        Builder.LoadA(Layout.Row);
        Builder.StoreAToHlIncrement();
        Builder.LoadA(Layout.Tile);
        Builder.StoreHlA();
        Builder.LoadHl(Layout.Count);
        Builder.Emit(0x34); // INC (HL)
        Builder.JumpRelative(0x18, next);
    }

    void IWorldTileChangePort.EmitReplace()
    {
        Builder.IncrementHl();
        Builder.IncrementHl();
        Builder.LoadA(Layout.Tile);
        Builder.StoreHlA();
    }

    // Through the shared enqueue: HL = the 8x8 tile's local column, E = its row, C = the target's tile.
    void IWorldTileChangePort.EmitRedraw(int x, int y)
    {
        Builder.LoadA(Layout.Tile);
        Builder.ShiftALeft(plan.ShiftX + plan.ShiftY, y * plan.CellWidth + x);
        Builder.LoadEFromA();
        Builder.LoadDImmediate(0);
        Builder.LoadHlAbsolute(Layout.TilesLow);
        Builder.AddHlDe();
        Builder.Emit(0x4E); // LD C,(HL)
        Builder.LoadA(Layout.Row);
        Builder.ShiftALeft(plan.ShiftY, y);
        Builder.LoadEFromA();
        Builder.LoadA(Layout.Column);
        Builder.LoadLFromA();
        Builder.LoadHImmediate(0);
        Builder.ShiftHlLeft(plan.ShiftX);
        if (x != 0)
        {
            // The cell's first column leaves its low bits clear, so adding x never carries.
            Builder.LoadAFromL();
            Builder.AddAImmediate(x);
            Builder.LoadLFromA();
        }

        Builder.JumpAbsolute(0xCD, Z80FamilyRedrawQueue.EnqueueLabel); // CALL
    }

    void IWorldTileChangePort.EmitReturn(bool changed)
    {
        if (changed)
        {
            Builder.LoadAImmediate(1);
        }
        else
        {
            Builder.XorA();
        }

        Builder.Emit(0xC9); // RET
    }
}
