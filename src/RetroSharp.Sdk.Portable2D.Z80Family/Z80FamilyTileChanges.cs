namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// The tile-change queries of a Z80-family target, emitted once for the Game Boy, the Master System and the Game Gear
/// (ADR 0016 D3.2): the change of one cell, the guards of the box, kind and flag reads, and the routines they call,
/// <c>settile_world</c>, <c>settile_cell</c>, <c>settile_lookup</c>, <c>settile_read</c>, <c>settile_kind_at</c>,
/// <c>settile_box</c>, <c>settile_split</c> and <c>settile_set</c>, with the world and flag tables; and the routines it shares with the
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
/// change past it; a box over changed cells goes in bands, one an authored row, each cut by the changes of its row into
/// runs of columns the target's own box walk answers and changed cells their tiles answer (#4127). Each world whose
/// tilesets name the program's tiles gets one ROM table: whether it has each tile, then each tile's picture, cell by
/// cell, row by row. One table gives every tile's flags byte. The change routine also keeps the first and the last
/// world pixel row and column the changed cells cover, and a box query or a walk's rows read the list only while a
/// change lies in those bounds (#3933, #4161); a read of one cell reads it while it holds a change.
/// </remarks>
public sealed class Z80FamilyTileChanges
{
    public const string SetLabel = "settile_set";
    public const string ChangeLabel = "settile_change";
    public const string CellLabel = "settile_cell";
    public const string LookupLabel = "settile_lookup";
    private const string LookupRowLabel = "settile_lookup_row";
    public const string ReadLabel = "settile_read";
    public const string KindAtLabel = "settile_kind_at";
    public const string BoxLabel = "settile_box";
    public const string WorldLabel = "settile_world";
    public const string FlagsLabel = "settile_flags";

    /// <summary>
    /// XLow, YLow = a world pixel: LocatedColumnLow and LocatedRow = the local 8x8 cell under it, carry clear; carry
    /// set when the pixel is outside the active world or past its 255th 8x8 row. Clobbers A, B, C, H and L.
    /// </summary>
    public const string LocateLabel = "world_cell_locate";

    /// <summary>XLow, YLow = a world pixel: A = the flags byte of the active world's cell under it, as the world holds it.</summary>
    public const string WorldFlagsLabel = "world_cell_flags";

    /// <summary>The routine that answers a box from its parts while a change lies under it (#4127), settile_split.</summary>
    public const string SplitLabel = "settile_split";

    /// <summary>The bytes of the split's scratch (<see cref="Z80FamilyTileChangeLayout.Parts"/>).</summary>
    public const int PartsBytes = 12;

    /// <summary>The mode of a split that answers the rows of a walk's box (<see cref="Z80FamilyTileTouch"/>).</summary>
    public const int BoxRowsMode = 2;

    // The modes settile_box answers in.
    private const int BoxAnyMode = 0;
    private const int BoxHitTopMode = 1;

    // A mode bit of a camera box whose columns count round the scene's (SdkAabbBoxCoordinates.CountsColumnsRound).
    private const int BoxRoundMode = 0x80;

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

    /// <summary>The word of the last pixel column of the box settile_split answers.</summary>
    public ushort EndXLow => Layout.Parts;

    /// <summary>The word of its last pixel row.</summary>
    public ushort EndYLow => (ushort)(Layout.Parts + 2);

    // The rest of the split's scratch: the band's first and last pixel row and its next part's first pixel column, a
    // word each, the rows of a walk its bands marked, and the low byte of the change the split reads.
    private ushort BandTopLow => (ushort)(Layout.Parts + 4);

    private ushort BandEndLow => (ushort)(Layout.Parts + 6);

    private ushort PartXLow => (ushort)(Layout.Parts + 8);

    private ushort Found => (ushort)(Layout.Parts + 10);

    private ushort PartChange => (ushort)(Layout.Parts + 11);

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

    /// <summary>
    /// Whether a box query or the rows of a walk may split a box over changed cells (#4127), so settile_split and the
    /// target's world box routine, which it asks for the runs between them, are emitted.
    /// </summary>
    public bool SplitsBoxes => QueriesReadList && (target.AsksBoxQueries || target.WalksBoxRows);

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
    /// A box query at a world corner plus its offset: while a change lies on the box's rows and columns,
    /// <c>settile_box</c> answers when a change lies under the box; otherwise the query reads the world as it does
    /// without changes, evaluating <paramref name="x"/> and <paramref name="y"/> at most once on every path (#4161).
    /// <paramref name="emitWorldBoxCall"/> is entered with HL = X and either DE = Y (when
    /// <see cref="IZ80FamilyTileChangePrimitives.WorldBoxOriginYLow"/> is null) or Y stored in that RAM word.
    /// </summary>
    public void EmitWorldBoxGuard(SdkWordExpression x, int xOffset, SdkWordExpression y, int yOffset, SdkAabbProbePlan probes, WorldTileFlags mask, bool hitTop, Action emitWorldBoxCall)
    {
        if (!QueriesReadList)
        {
            target.EmitWorldBoxCorner(x, xOffset, y, yOffset);
            emitWorldBoxCall();
            return;
        }

        var world = Builder.CreateLabel("settile_box_world");
        var worldWithY = Builder.CreateLabel("settile_box_world_y");
        var worldWithXY = Builder.CreateLabel("settile_box_world_xy");
        var loadYAndCall = Builder.CreateLabel("settile_box_load_y");
        var callWorldBox = Builder.CreateLabel("settile_box_call_world");
        var end = Builder.CreateLabel("settile_box_end");

        EmitJumpWithoutChange(world);
        target.EmitWordExpressionToDe(y, yOffset);
        EmitJumpUnlessChangeInRange(Layout.ChangeTopLow, ChangeBottomLow, probes.Height - 1, worldWithY);
        Builder.StoreDeAbsolute(Layout.CornerYLow);
        target.EmitWordExpressionToDe(x, xOffset);
        EmitJumpUnlessChangeInRange(ChangeLeftLow, ChangeRightLow, probes.Width - 1, worldWithXY);
        Builder.StoreDeAbsolute(Layout.CornerXLow);
        Builder.LoadBc((ushort)(((probes.Width - 1) << 8) | (probes.Height - 1)));
        Builder.LoadDe((ushort)(((int)mask << 8) | (hitTop ? BoxHitTopMode : BoxAnyMode)));
        Builder.JumpAbsolute(0xCD, BoxLabel); // CALL
        Builder.JumpAbsolute(0xD2, end); // JP NC: answered

        // Carry: no changed cell lies under the box, and CornerXLow/CornerYLow still hold the box's corner.
        Builder.LoadHlAbsolute(Layout.CornerXLow);
        Builder.JumpRelative(0x18, loadYAndCall); // JR
        Builder.Label(worldWithXY);
        Builder.Emit(0x62, 0x6B); // LD H,D; LD L,E
        Builder.Label(loadYAndCall);
        Builder.LoadDeAbsolute(Layout.CornerYLow);
        target.EmitWorldBoxYFromDe();
        Builder.JumpAbsolute(callWorldBox);

        Builder.Label(world);
        target.EmitWordExpressionToDe(y, yOffset);
        Builder.Label(worldWithY);
        target.EmitWorldBoxXWithYInDe(x, xOffset);

        Builder.Label(callWorldBox);
        emitWorldBoxCall();
        Builder.Label(end);
    }

    /// <summary>
    /// A box query at a signed screen X over a world Y: its world X is the screen's left edge, as the target scrolls it,
    /// plus the screen X, a word (#4030), with column wrap read from <paramref name="coordinates"/>.
    /// </summary>
    public void EmitCameraBoxGuard(SdkWordExpression screenX, SdkWordExpression y, int yOffset, SdkAabbProbePlan probes, WorldTileFlags mask, bool hitTop, SdkAabbBoxCoordinates coordinates, Action emitWorldQuery)
    {
        if (!QueriesReadList)
        {
            emitWorldQuery();
            return;
        }

        var round = coordinates.CountsColumnsRound;
        var world = Builder.CreateLabel("settile_box_world");
        var end = Builder.CreateLabel("settile_box_end");
        EmitJumpWithoutChange(world);
        target.EmitWordExpressionToDe(y, yOffset);
        EmitJumpUnlessChangeInRange(Layout.ChangeTopLow, ChangeBottomLow, probes.Height - 1, world);
        Builder.StoreDeAbsolute(Layout.CornerYLow);
        if (round)
        {
            // Keep the signed pixel until settile_box can add the camera in full precision.
            target.EmitWordExpressionToDe(screenX);
        }
        else
        {
            target.EmitCameraLeftToHl();
            Builder.LoadDeFromHl();
            target.EmitWordExpressionToHl(screenX, keepDe: true);
            Builder.AddHlDe();
            Builder.LoadDeFromHl();
            EmitJumpUnlessChangeInRange(ChangeLeftLow, ChangeRightLow, probes.Width - 1, world);
        }

        Builder.StoreDeAbsolute(Layout.CornerXLow);
        Builder.LoadBc((ushort)(((probes.Width - 1) << 8) | (probes.Height - 1)));
        Builder.LoadDe((ushort)(((int)mask << 8) | (hitTop ? BoxHitTopMode : BoxAnyMode) | (round ? BoxRoundMode : 0)));
        Builder.JumpAbsolute(0xCD, BoxLabel); // CALL
        Builder.JumpAbsolute(0xD2, end); // JP NC: answered
        Builder.Label(world);
        emitWorldQuery();
        Builder.Label(end);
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
            if (SplitsBoxes)
            {
                if (target.AsksBoxQueries)
                {
                    EmitBoxRoutine();
                }
                else
                {
                    EmitSplitRoutine();
                }
            }
        }

        Builder.BankedRoutine(EmitSetRoutine); // on a change
    }

    /// <summary>
    /// DE = the first world pixel row of a box, signed, <paramref name="heightLess1"/> its height less one: jumps to
    /// <paramref name="none"/> unless a changed cell may lie on its rows, from the first and the last row the changes
    /// cover. Clobbers A and B; keeps C, DE and HL.
    /// </summary>
    public void EmitJumpUnlessChangeOnRows(int heightLess1, string none) =>
        EmitJumpUnlessChangeInRange(Layout.ChangeTopLow, ChangeBottomLow, heightLess1, none);

    /// <summary>
    /// DE = the first world pixel of a box on one axis, signed, <paramref name="spanLess1"/> its span less one: jumps
    /// to <paramref name="none"/> unless a changed cell may lie in its span, from the inclusive bounds at
    /// <paramref name="minLow"/> and <paramref name="maxLow"/>. With T = min less DE, every change lies past the box
    /// when T is past its span, and every change lies before it when T is negative and max less DE is too. A box so
    /// far before the world that T overflows ends before pixel 0, where no change is. Clobbers A and B; keeps C, DE
    /// and HL.
    /// </summary>
    public void EmitJumpUnlessChangeInRange(ushort minLow, ushort maxLow, int spanLess1, string none)
    {
        var pastMin = Builder.CreateLabel("settile_range_past_min");
        var on = Builder.CreateLabel("settile_range_on");
        Builder.LoadA(minLow);
        Builder.Emit(0x93); // SUB E
        Builder.LoadBFromA();
        Builder.LoadA((ushort)(minLow + 1));
        Builder.Emit(0x9A); // SBC A,D
        Builder.AddAFromA(); // carry = T's sign; Z for a T below 256
        Builder.JumpRelative(0x38, pastMin); // JR C: the box starts past the changes' first pixel
        Builder.JumpAbsolute(0xC2, none); // JP NZ: they all start 256 pixels or more past it
        if (spanLess1 < 0xFF)
        {
            Builder.LoadAFromB();
            Builder.CompareImmediate(spanLess1 + 1);
            Builder.JumpAbsolute(0xD2, none); // JP NC: past its last pixel
        }

        Builder.JumpRelative(0x18, on); // JR
        Builder.Label(pastMin);
        Builder.LoadA(maxLow);
        Builder.Emit(0x93); // SUB E
        Builder.LoadA((ushort)(maxLow + 1));
        Builder.Emit(0x9A); // SBC A,D
        Builder.AddAFromA(); // carry = the sign
        Builder.JumpAbsolute(0xDA, none); // JP C: they all end before it
        Builder.Label(on);
    }

    /// <summary>
    /// HL = <see cref="EndXLow"/> and <see cref="Z80FamilyTileChangeLayout.CornerXLow"/> = the box's first pixel
    /// column, signed: jumps to <paramref name="none"/> unless [<c>CornerXLow</c>, <c>EndXLow</c>] overlaps
    /// [<see cref="ChangeLeftLow"/>, <see cref="ChangeRightLow"/>]; otherwise falls through to
    /// <paramref name="overlap"/>. Clobbers A, DE and HL.
    /// </summary>
    public void EmitJumpUnlessRangeOverlapsChangeColumns(string none, string overlap)
    {
        Builder.Emit(0xCB, 0x7C); // BIT 7,H
        Builder.JumpAbsolute(0xC2, none); // JP NZ: box ends before pixel 0
        Builder.LoadDeAbsolute(ChangeLeftLow);
        Builder.LoadAFromL();
        Builder.Emit(0x93); // SUB E
        Builder.LoadAFromH();
        Builder.Emit(0x9A); // SBC A,D
        Builder.JumpAbsolute(0xDA, none); // JP C: EndX < ChangeLeft
        Builder.LoadHlAbsolute(Layout.CornerXLow);
        Builder.Emit(0xCB, 0x7C); // BIT 7,H
        Builder.JumpRelative(0x20, overlap); // JR NZ: CornerX < 0 and EndX >= ChangeLeft >= 0
        Builder.LoadDeAbsolute(ChangeRightLow);
        Builder.LoadAFromE();
        Builder.Emit(0x95); // SUB L
        Builder.LoadAFromD();
        Builder.Emit(0x9C); // SBC A,H
        Builder.JumpAbsolute(0xDA, none); // JP C: ChangeRight < CornerX
    }

    // The remaining three words of the four-word change bounds block: bottom row, left column, right column.
    private ushort ChangeBottomLow => (ushort)(Layout.ChangeTopLow + 2);

    private ushort ChangeLeftLow => (ushort)(Layout.ChangeTopLow + 4);

    private ushort ChangeRightLow => (ushort)(Layout.ChangeTopLow + 6);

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
        for (var shift = 0; shift < plan.ShiftY; shift++)
        {
            Builder.ShiftRightLogicalA();
        }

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
        var stepEntries = 1;
        while (stepEntries * 2 < WorldTileChanges.Capacity)
        {
            stepEntries *= 2;
        }

        for (; stepEntries >= 1; stepEntries >>= 1)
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
        for (var shift = 0; shift < WorldTileKinds.Shift; shift++)
        {
            Builder.ShiftRightLogicalA();
        }
    }

    // The corner in CornerXLow and CornerYLow, B = the box's width less one, C = its height less one, D = the flags
    // it asks for, E = its mode: carry set when no change lies under the box, so the world answers as it holds it;
    // else settile_split's answer, A = 1 or 0, or, for a hit top, HL = the top of the first row with a hit, or -1. A
    // camera box whose columns count round the scene's wraps into one or two unwrapped boxes over settile_split
    // (EmitRoundSplit).
    private void EmitBoxRoutine()
    {
        Builder.Label(BoxLabel);
        Builder.LoadAFromB();
        Builder.StoreA(Layout.WidthLess1);
        Builder.LoadAFromC();
        Builder.StoreA(Layout.HeightLess1);
        Builder.LoadAFromD();
        Builder.StoreA(Layout.Mask);
        Builder.LoadAFromE();
        Builder.StoreA(Layout.Mode);
        var round = target.BoxColumnWrap != SdkAabbColumnWrap.Bounded ? Builder.CreateLabel("settile_box_round") : null;
        var unwrapped = target.BoxColumnWrap == SdkAabbColumnWrap.PerActiveScene ? Builder.CreateLabel("settile_box_unwrapped") : null;
        if (round is not null)
        {
            Builder.Emit(0xCB, 0x7B); // BIT 7,E
            Builder.JumpAbsolute(0xC2, round); // JP NZ: wrap camera box into 1 or 2 pieces over settile_split
        }

        if (unwrapped is not null)
        {
            Builder.Label(unwrapped);
            Builder.LoadA(Layout.WidthLess1);
            Builder.LoadBFromA();
            Builder.LoadA(Layout.HeightLess1);
            Builder.LoadCFromA();
        }

        Builder.LoadHlAbsolute(Layout.CornerXLow);
        Builder.LoadDImmediate(0);
        Builder.Emit(0x58); // LD E,B: WidthLess1
        Builder.AddHlDe();
        Builder.StoreHlAbsolute(EndXLow);
        Builder.LoadHlAbsolute(Layout.CornerYLow);
        Builder.Emit(0x59); // LD E,C: HeightLess1 (D is still 0)
        Builder.AddHlDe();
        Builder.StoreHlAbsolute(EndYLow);
        EmitSplitRoutine();
        if (round is not null)
        {
            EmitRoundSplit(round, unwrapped);
        }
    }

    // settile_split: CornerXLow, CornerYLow = a box's first world pixel, EndXLow, EndYLow its last, Mask = the flags it
    // asks for and Mode = how it answers: carry set when no change lies under the box, so the world answers the whole
    // box; else the answer of its parts (EmitPartsRoutine), carry clear. Computes the box's authored rows first and
    // finds the first change on or below BoxTop through settile_lookup_row; if none lies on [BoxTop..BoxBottom], returns
    // carry set without computing authored columns (#4285).
    private void EmitSplitRoutine()
    {
        var none = Builder.CreateLabel("settile_split_none");
        var nonePop = Builder.CreateLabel("settile_split_none_pop");
        var scan = Builder.CreateLabel("settile_split_scan");
        var scanNext = Builder.CreateLabel("settile_split_scan_next");
        var parts = Builder.CreateLabel("settile_parts");
        Builder.Label(SplitLabel);
        EmitBoxRange(Layout.CornerYLow, EndYLow, 3 + plan.ShiftY, Layout.BoxTop, Layout.BoxBottom, none);
        Builder.LoadA(Layout.BoxTop);
        Builder.LoadDFromA();
        Builder.JumpAbsolute(0xCD, LookupRowLabel); // CALL: HL = first entry >= BoxTop, E = ListEnd
        Builder.LoadAFromL();
        Builder.Emit(0xBB); // CP E
        Builder.JumpAbsolute(0xCA, none); // JP Z: every change lies above the box
        Builder.LoadA(Layout.BoxBottom);
        Builder.Emit(0x2C); // INC L: entry.row
        Builder.Emit(0xBE); // CP (HL): BoxBottom vs entry.row
        Builder.Emit(0x2D); // DEC L, keeps the carry
        Builder.JumpAbsolute(0xDA, none); // JP C: first entry >= BoxTop is already below BoxBottom

        Builder.PushHl();
        Builder.PushDe();
        EmitBoxRange(Layout.CornerXLow, EndXLow, 3 + plan.ShiftX, Layout.BoxLeft, Layout.BoxRight, nonePop);
        Builder.PopDe();
        Builder.PopHl();

        Builder.LoadA(Layout.BoxBottom);
        Builder.LoadDFromA();
        Builder.LoadA(Layout.BoxLeft);
        Builder.LoadCFromA();
        Builder.LoadA(Layout.BoxRight);
        Builder.LoadBFromA();
        Builder.Label(scan);
        Builder.Emit(0x2C); // INC L
        Builder.LoadAFromD();
        Builder.Emit(0xBE); // CP (HL): its row
        Builder.Emit(0x2D); // DEC L, keeps the carry
        Builder.JumpRelative(0x38, none); // JR C: below the box, and so are the changes after it
        Builder.LoadAFromHl(); // its column
        Builder.Emit(0xB9); // CP C
        Builder.JumpRelative(0x38, scanNext); // JR C: left of the box
        Builder.LoadAFromB();
        Builder.Emit(0xBE); // CP (HL)
        Builder.JumpRelative(0x30, parts); // JR NC: under the box
        Builder.Label(scanNext);
        EmitNextChange();
        Builder.LoadAFromL();
        Builder.Emit(0xBB); // CP E
        Builder.JumpRelative(0x20, scan); // JR NZ
        Builder.JumpRelative(0x18, none);
        Builder.Label(nonePop);
        Builder.PopDe();
        Builder.PopHl();
        Builder.Label(none);
        Builder.Emit(0x37); // SCF
        Builder.Emit(0xC9); // RET
        EmitPartsRoutine(parts);
    }

    // The parts of a box over changed cells (#4127), with HL at the first change under the box: the box, its
    // columns from CornerXLow to EndXLow and its rows from CornerYLow to EndYLow, goes in bands, one an authored
    // row it covers, from the top. The band's changes under the box, in order of column, cut it into parts: each run of
    // columns before, between and after them the world answers (the part routine), each changed cell its tile's flags
    // byte. Adjacent changed cells on the same band skip PartXLow/cellLeft recomputation (#4285). Mode answers: any,
    // A = 1 at the first part with a flag asked, else 0; hit top, HL = the top of the first band with one, its first
    // row of 8x8 cells, else -1; rows, H = which of the box's first eight rows of 8x8 cells, from CornerYLow's, hold a
    // kind, the rows of each band with one, L = 0, the box's first column (#4773). Carry clear.
    private void EmitPartsRoutine(string parts)
    {
        var xKept = Builder.CreateLabel("settile_parts_x_kept");
        var yKept = Builder.CreateLabel("settile_parts_y_kept");
        var band = Builder.CreateLabel("settile_parts_band");
        var endKept = Builder.CreateLabel("settile_parts_end_kept");
        var changes = Builder.CreateLabel("settile_parts_changes");
        var cell = Builder.CreateLabel("settile_parts_cell");
        var changed = Builder.CreateLabel("settile_parts_changed");
        var changedFromList = Builder.CreateLabel("settile_parts_changed_list");
        var next = Builder.CreateLabel("settile_parts_next");
        var rest = Builder.CreateLabel("settile_parts_rest");
        var restNoSave = Builder.CreateLabel("settile_parts_rest_nosave");
        var restAfterSave = Builder.CreateLabel("settile_parts_rest_after");
        var nextBand = Builder.CreateLabel("settile_parts_next_band");
        var nextBandContinue = Builder.CreateLabel("settile_parts_next_band_cont");
        var bandRowReady = Builder.CreateLabel("settile_parts_band_row_ready");
        var bandsDone = Builder.CreateLabel("settile_parts_bands_done");
        var rowsDone = Builder.CreateLabel("settile_parts_rows_done");
        var hit = Builder.CreateLabel("settile_parts_hit");
        var notAny = Builder.CreateLabel("settile_parts_not_any");
        var fill = Builder.CreateLabel("settile_parts_fill");
        var shift = Builder.CreateLabel("settile_parts_shift");
        var shifted = Builder.CreateLabel("settile_parts_shifted");
        var world = Builder.CreateLabel("settile_parts_world");
        var wide = Builder.CreateLabel("settile_parts_wide");
        var bandHeight = (8 << plan.ShiftY) - 1;
        var cellWidth = checked((ushort)(8 << plan.ShiftX));
        if (bandHeight > 0xFF)
        {
            throw new InternalCompilerError("A box's split takes an authored cell of at most 256 pixel rows.");
        }

        Builder.Label(parts);
        Builder.LoadAFromL();
        Builder.StoreA(PartChange);
        Builder.LoadAFromE();
        Builder.StoreA(Layout.Column); // ListEnd: Layout.Column is unused once LookupLabel returned
        Builder.LoadA((ushort)(Layout.CornerXLow + 1));
        Builder.Emit(0x17); // RLA: the sign into carry
        Builder.JumpRelative(0x30, xKept); // JR NC
        Builder.XorA();
        Builder.StoreA(Layout.CornerXLow);
        Builder.StoreA((ushort)(Layout.CornerXLow + 1));
        Builder.Label(xKept);
        Builder.XorA();
        Builder.StoreA(Found); // no row of a walk yet
        Builder.LoadHlAbsolute(Layout.CornerYLow);
        Builder.Emit(0xCB, 0x7C); // BIT 7,H
        Builder.JumpRelative(0x28, yKept); // JR Z
        Builder.LoadHl(0);
        Builder.Label(yKept);
        Builder.StoreHlAbsolute(BandTopLow);
        Builder.LoadA(Layout.BoxTop);
        Builder.StoreA(Layout.Row);

        // A band: its last pixel row, the box's or its authored row's, and its first part from the box's first column.
        Builder.Label(band);
        Builder.LoadHlAbsolute(BandTopLow);
        Builder.LoadAFromL();
        Builder.OrImmediate(bandHeight);
        Builder.LoadLFromA();
        Builder.LoadDeAbsolute(EndYLow);
        Builder.LoadAFromE();
        Builder.Emit(0x95); // SUB L
        Builder.LoadAFromD();
        Builder.Emit(0x9C); // SBC A,H
        Builder.JumpRelative(0x30, endKept); // JR NC: the box goes on past the authored row
        Builder.Emit(0x62, 0x6B); // LD H,D; LD L,E
        Builder.Label(endKept);
        Builder.StoreHlAbsolute(BandEndLow);
        Builder.LoadHlAbsolute(Layout.CornerXLow);
        Builder.StoreHlAbsolute(PartXLow);
        EmitPartChangeToHl();
        Builder.LoadA(Layout.Column);
        Builder.LoadEFromA();

        // The changes before the band's row, then those on it, from the left. HL = current change, E = ListEnd.
        Builder.Label(changes);
        Builder.LoadAFromL();
        Builder.Emit(0xBB); // CP E
        Builder.JumpAbsolute(0xCA, rest); // JP Z: the list's end
        EmitRowToA();
        Builder.LoadBFromA();
        Builder.LoadA(Layout.Row);
        Builder.CompareB();
        Builder.JumpAbsolute(0xDA, rest); // JP C: past the band's row
        Builder.JumpRelative(0x28, cell); // JR Z: on it
        EmitNextChange();
        Builder.JumpRelative(0x18, changes);

        // A change on the band's row: none of the box's when left of its columns, nor any after it when right of them.
        Builder.Label(cell);
        Builder.LoadAFromHl(); // its column
        Builder.LoadCFromA();
        Builder.LoadA(Layout.BoxLeft);
        Builder.LoadBFromA();
        Builder.LoadAFromC();
        Builder.CompareB();
        Builder.JumpAbsolute(0xDA, next); // JP C: left of the box
        Builder.LoadA(Layout.BoxRight);
        Builder.Emit(0xB9); // CP C
        Builder.JumpAbsolute(0xDA, rest); // JP C: right of it

        // The run of columns before it, from the part's first: DE = the cell's first pixel column.
        Builder.LoadAFromL();
        Builder.StoreA(PartChange);
        Builder.Emit(0x69); // LD L,C
        Builder.LoadHImmediate(0);
        EmitShiftHlLeft(3 + plan.ShiftX);
        Builder.Emit(0x54, 0x5D); // LD D,H; LD E,L
        Builder.LoadHlAbsolute(PartXLow);
        Builder.LoadAFromL();
        Builder.Emit(0x93); // SUB E
        Builder.LoadAFromH();
        Builder.Emit(0x9A); // SBC A,D
        Builder.JumpRelative(0x30, changed); // JR NC: no column before it
        Builder.Emit(0x1B); // DEC DE: the run's last
        Builder.PushDe();
        Builder.JumpAbsolute(0xCD, world); // CALL: carry on hit
        Builder.PopDe();
        Builder.JumpAbsolute(0xDA, hit); // JP C: a flag asked
        Builder.Emit(0x13); // INC DE: restore cellLeft

        // The changed cell: DE = cellLeft, PartChange = its entry. Check its tile's flags, advance PartChange and
        // DE += cellWidth; if the next entry is immediately adjacent on this band, loop straight back without
        // recomputing cellLeft or reloading PartXLow (#4285).
        Builder.Label(changed);
        EmitPartChangeToHl();
        Builder.Label(changedFromList);
        Builder.Emit(0x46); // LD B,(HL): this cell's authored column
        Builder.Emit(0x2C, 0x2C); // INC L x2: tile
        Builder.Emit(0x4E); // LD C,(HL)
        Builder.Emit(0x2C); // INC L: next change
        Builder.LoadAFromL();
        Builder.StoreA(PartChange);
        Builder.PushBc(); // saves B = prevCol
        Builder.Emit(0x06, 0x00); // LD B,0
        Builder.LoadHl(FlagsLabel);
        Builder.Emit(0x09); // ADD HL,BC
        Builder.LoadAFromHl();
        Builder.PopBc(); // B = prevCol
        Builder.LoadCFromA();
        Builder.LoadA(Layout.Mask);
        Builder.AndAFromC();
        Builder.JumpAbsolute(0xC2, hit); // JP NZ: a flag asked
        // Fast check: when prevCol == BoxRight (< 255), nextPartX > EndX so this band is done.
        var notAtRight = Builder.CreateLabel("settile_parts_not_right");
        Builder.LoadA(Layout.BoxRight);
        Builder.CompareB();
        Builder.JumpRelative(0x20, notAtRight); // JR NZ: prevCol < BoxRight -> nextPartX <= EndX
        Builder.CompareImmediate(0xFF);
        Builder.JumpAbsolute(0xC2, nextBand); // JP NZ: BoxRight < 255 -> exact end of band
        Builder.LoadHl(cellWidth);
        Builder.AddHlDe();
        Builder.LoadDeAbsolute(EndXLow);
        Builder.LoadAFromE();
        Builder.Emit(0x95); // SUB L
        Builder.LoadAFromD();
        Builder.Emit(0x9C); // SBC A,H
        Builder.JumpAbsolute(0xDA, nextBand); // JP C: past the box's last column
        Builder.Emit(0x54, 0x5D); // LD D,H; LD E,L
        Builder.JumpRelative(0x18, restNoSave); // prevCol == 255 cannot have another entry on the same row
        Builder.Label(notAtRight);
        Builder.LoadHl(cellWidth);
        Builder.AddHlDe(); // HL = nextPartX = cellLeft + cellWidth (<= EndX)
        Builder.Emit(0x54, 0x5D); // LD D,H; LD E,L: DE = nextPartX

        // Check if the next change in Entries is adjacent (same row, col == prevCol + 1 <= BoxRight).
        Builder.LoadA(Layout.Column); // ListEnd
        Builder.LoadCFromA();
        EmitPartChangeToHl();
        Builder.LoadAFromL();
        Builder.Emit(0xB9); // CP C (ListEnd)
        Builder.JumpRelative(0x28, restNoSave); // JR Z: list end -> save PartX = DE and finish band
        EmitRowToA();
        Builder.LoadCFromA();
        Builder.LoadA(Layout.Row);
        Builder.Emit(0xB9); // CP C
        Builder.JumpRelative(0x20, restNoSave); // JR NZ: next entry is on a later row -> finish band
        Builder.LoadAFromB();
        Builder.IncrementA(); // prevCol + 1
        Builder.Emit(0xBE); // CP (HL): next.col == prevCol + 1?
        Builder.JumpRelative(0x28, changedFromList); // JR Z: adjacent changed cell (within BoxRight since nextPartX <= EndX)!

        // Gap before the next change on this band: store PartXLow = DE and resume at cell:.
        Builder.StoreDeAbsolute(PartXLow);
        Builder.LoadA(Layout.Column);
        Builder.LoadEFromA();
        Builder.JumpAbsolute(cell);

        Builder.Label(restNoSave);
        Builder.StoreDeAbsolute(PartXLow);
        Builder.JumpAbsolute(restAfterSave);

        Builder.Label(next);
        EmitNextChange();
        Builder.JumpAbsolute(changes);

        // A part with a flag asked: any answers 1, a hit top the band's first row of 8x8 cells, and a walk marks the
        // band's rows and goes on to the next band.
        Builder.Label(hit);
        Builder.LoadA(Layout.Mode);
        Builder.Emit(0xB7); // OR A: clears carry
        Builder.JumpRelative(0x20, notAny); // JR NZ
        Builder.IncrementA();
        Builder.Emit(0xC9); // RET: A = 1
        Builder.Label(notAny);
        Builder.CompareImmediate(BoxHitTopMode);
        Builder.JumpRelative(0x20, fill); // JR NZ: the rows of a walk
        Builder.LoadHlAbsolute(BandTopLow);
        Builder.LoadAFromL();
        Builder.AndImmediate(0xF8); // clears carry
        Builder.LoadLFromA();
        Builder.Emit(0xC9); // RET

        // The band's rows of 8x8 cells as bits, shifted to rows from CornerYLow's.
        Builder.Label(fill);
        Builder.LoadA(BandTopLow);
        Builder.LoadBFromA();
        Builder.LoadA(BandEndLow);
        Builder.SubtractB();
        Builder.IncrementA();
        Builder.ShiftRightLogicalA();
        Builder.ShiftRightLogicalA();
        Builder.ShiftRightLogicalA();
        Builder.LoadBFromA(); // its rows, 1 to 8
        Builder.XorA();
        var bit = Builder.CreateLabel("settile_parts_bit");
        Builder.Label(bit);
        Builder.Emit(0x37); // SCF
        Builder.Emit(0x17); // RLA
        Builder.Emit(0x05); // DEC B
        Builder.JumpRelative(0x20, bit); // JR NZ
        Builder.LoadCFromA();
        Builder.LoadA(Layout.CornerYLow);
        Builder.LoadBFromA();
        Builder.LoadA(BandTopLow);
        Builder.SubtractB();
        Builder.ShiftRightLogicalA();
        Builder.ShiftRightLogicalA();
        Builder.ShiftRightLogicalA();
        Builder.LoadBFromA();
        Builder.Emit(0x04); // INC B
        Builder.LoadAFromC();
        Builder.Label(shift);
        Builder.Emit(0x05); // DEC B
        Builder.JumpRelative(0x28, shifted); // JR Z
        Builder.AddAFromA();
        Builder.JumpRelative(0x18, shift); // JR
        Builder.Label(shifted);
        Builder.LoadBFromA();
        Builder.LoadA(Found);
        Builder.OrAFromB();
        Builder.StoreA(Found);
        Builder.JumpAbsolute(nextBand);

        // The run after the band's last change under the box, to the box's last column.
        Builder.Label(rest);
        Builder.LoadAFromL();
        Builder.StoreA(PartChange);
        Builder.Label(restAfterSave);
        Builder.LoadDeAbsolute(EndXLow);
        Builder.LoadHlAbsolute(PartXLow);
        Builder.LoadAFromE();
        Builder.Emit(0x95); // SUB L
        Builder.LoadAFromD();
        Builder.Emit(0x9C); // SBC A,H
        Builder.JumpRelative(0x38, nextBand); // JR C: none left
        Builder.JumpAbsolute(0xCD, world); // CALL: carry on hit
        Builder.JumpAbsolute(0xDA, hit); // JP C: a flag asked

        // The next band, while the box has rows left. Fast exit when Row == BoxBottom < 255.
        Builder.Label(nextBand);
        Builder.LoadA(Layout.Row);
        Builder.LoadBFromA();
        Builder.LoadA(Layout.BoxBottom);
        Builder.CompareB();
        Builder.JumpRelative(0x20, nextBandContinue); // JR NZ: more bands
        Builder.CompareImmediate(0xFF);
        Builder.JumpRelative(0x20, bandsDone); // JR NZ: BoxBottom < 255 -> exact last band
        Builder.Label(nextBandContinue);
        Builder.LoadHlAbsolute(BandEndLow);
        Builder.IncrementHl();
        Builder.StoreHlAbsolute(BandTopLow);
        Builder.LoadDeAbsolute(EndYLow);
        Builder.LoadAFromE();
        Builder.Emit(0x95); // SUB L
        Builder.LoadAFromD();
        Builder.Emit(0x9C); // SBC A,H
        Builder.JumpRelative(0x38, bandsDone); // JR C: past the box's last row
        Builder.LoadA(Layout.Row);
        Builder.IncrementA();
        Builder.StoreA(Layout.Row);
        Builder.JumpRelative(0x20, bandRowReady); // JR NZ: still <= 255
        Builder.LoadA(Layout.Column);
        Builder.StoreA(PartChange); // past row 255: no change lies here
        Builder.Label(bandRowReady);
        Builder.JumpAbsolute(band);

        // No part had a flag asked: A = 0, or HL = -1; a walk's rows those its bands marked.
        Builder.Label(bandsDone);
        Builder.LoadA(Layout.Mode);
        Builder.Emit(0xB7); // OR A: clears carry
        Builder.Emit(0xC8); // RET Z
        Builder.CompareImmediate(BoxHitTopMode);
        Builder.JumpRelative(0x20, rowsDone); // JR NZ
        Builder.LoadHl(0xFFFF);
        Builder.Emit(0xC9); // RET: Z, no carry
        Builder.Label(rowsDone);
        Builder.LoadA(Found);
        Builder.LoadHFromA();
        Builder.Emit(0x2E, 0x00); // LD L,0: from the box's first column, since a run's read says only that it has a kind
        Builder.Emit(0xB7); // OR A: clears carry
        Builder.Emit(0xC9); // RET

        // The part routine: HL = PartX, DE = run's last pixel X (HL <= DE), over [BandTop..BandEnd], as the world
        // holds it, 256 pixel columns at a time (fast path for a single piece <= 256 px). Answers carry on hit.
        Builder.Label(world);
        Builder.LoadAFromE();
        Builder.Emit(0x95); // SUB L
        Builder.LoadBFromA(); // B = width less one (when <= 256 px)
        Builder.LoadAFromD();
        Builder.Emit(0x9C); // SBC A,H
        Builder.JumpRelative(0x20, wide); // JR NZ: wider than 256 pixels
        Builder.LoadDeAbsolute(BandTopLow);
        Builder.LoadA(BandEndLow);
        Builder.Emit(0x93); // SUB E
        Builder.LoadCFromA(); // C = height less one
        Builder.LoadA(Layout.Mask);
        target.EmitCallWorldBox();
        Builder.Emit(0xC9); // RET: carry from world box

        Builder.Label(wide);
        Builder.StoreHlAbsolute(Layout.XLow);
        Builder.PushDe();
        Builder.LoadDeAbsolute(BandTopLow);
        Builder.LoadA(BandEndLow);
        Builder.Emit(0x93); // SUB E
        Builder.LoadCFromA(); // C = height less one
        Builder.Emit(0x06, 0xFF); // LD B,255: 256 pixels
        Builder.LoadA(Layout.Mask);
        target.EmitCallWorldBox();
        Builder.PopDe();
        Builder.Emit(0xD8); // RET C: a flag asked
        Builder.LoadHlAbsolute(Layout.XLow);
        Builder.Emit(0x24); // INC H: 256 pixels on
        Builder.JumpRelative(0x18, world); // JR: handle the rest
    }

    // HL = the change at PartChange, in the list's page.
    private void EmitPartChangeToHl()
    {
        Builder.LoadA(PartChange);
        Builder.LoadLFromA();
        Builder.LoadHImmediate(Layout.Entries >> 8);
    }

    /// <summary>HL = HL shifted left <paramref name="shift"/> times.</summary>
    private void EmitShiftHlLeft(int shift)
    {
        for (var step = 0; step < shift; step++)
        {
            Builder.Emit(0x29); // ADD HL,HL
        }
    }

    // Unified changed-cell split for a repeating-scene camera box (#4820): wraps CornerX once into [0, P - 1]
    // (falling back to unwrapped settile_split when a mixed program's active scene shows once). If the wrapped span
    // fits within [0, P - 1] (or covers the whole scene width P), answers through a single settile_split call. If it
    // crosses the wrap seam, splits into two contiguous unwrapped boxes Piece 1 = [xStart .. P - 1] and Piece 2 =
    // [0 .. wrapEnd] (each at most 255 px wide), answering changed pieces via settile_split and unchanged pieces via
    // world_box (or returning carry set when neither piece holds a change).
    private void EmitRoundSplit(string round, string? unwrapped)
    {
        var twoPieces = Builder.CreateLabel("settile_round_two");
        var clampY = Builder.CreateLabel("settile_round_clamp_y");
        var yReady = Builder.CreateLabel("settile_round_y_ready");
        var p1NoChange = Builder.CreateLabel("settile_round_p1_none");
        var p1HitTop = Builder.CreateLabel("settile_round_p1_top");
        var p1AnyMiss = Builder.CreateLabel("settile_round_p1_any_miss");
        var p1NeedP2Top = Builder.CreateLabel("settile_round_p1_need_p2_top");
        var p2TopUncapped = Builder.CreateLabel("settile_round_p2_top_uncapped");
        var p2TopWorld = Builder.CreateLabel("settile_round_p2_top_world");
        var returnHlNc = Builder.CreateLabel("settile_round_ret_hl");
        var returnDeNc = Builder.CreateLabel("settile_round_ret_de");
        var p2HadChange = Builder.CreateLabel("settile_round_p2_change");
        var p2HitTop = Builder.CreateLabel("settile_round_p2_top");
        var p2AnyMiss = Builder.CreateLabel("settile_round_p2_any_miss");
        var p1WorldAnyDone = Builder.CreateLabel("settile_round_p1_world_any_done");
        var p2NeedP1Top = Builder.CreateLabel("settile_round_p2_need_p1_top");
        var p1TopUncapped = Builder.CreateLabel("settile_round_p1_top_uncapped");
        var evalP2Any = Builder.CreateLabel("settile_round_eval_p2_any");
        var evalP2AnyDone = Builder.CreateLabel("settile_round_eval_p2_any_done");
        var callWorldBoxPiece = Builder.CreateLabel("settile_round_world_box");
        var isTopRowHit = Builder.CreateLabel("settile_round_is_top");
        var worldBoxRowToHl = Builder.CreateLabel("settile_round_row_to_hl");

        Builder.Label(round);
        Builder.LoadA(Layout.Mode);
        Builder.AndImmediate(~BoxRoundMode & 0xFF);
        Builder.StoreA(Layout.Mode);
        target.EmitCameraLeftToHl();
        Builder.LoadDeAbsolute(Layout.CornerXLow);
        Portable2DZ80FamilyLowering.EmitCameraColumn(Builder, unwrapped is null ? null : Layout.CornerXLow);
        Builder.LoadAFromD();
        Builder.AndImmediate(7);
        Builder.LoadBFromA();
        target.EmitWrapColumnAndWidthToDe(unwrapped);
        Builder.Emit(0x29, 0x29, 0x29); // ADD HL,HL three times: the column's pixel
        Builder.LoadAFromL();
        Builder.Emit(0xB0); // OR B: restore the pixel within the column
        Builder.LoadLFromA();
        Builder.StoreHlAbsolute(Layout.CornerXLow);
        Builder.PushHl();
        Builder.Emit(0x62, 0x6B); // LD H,D / LD L,E
        Builder.Emit(0x29, 0x29, 0x29); // ADD HL,HL three times: the period in pixels
        Builder.LoadDeFromHl();
        Builder.PopHl();

        // HL = xStart in [0, P - 1] (stored in CornerXLow), DE = P (activeWidth * 8).
        Builder.PushDe(); // save P
        Builder.LoadA(Layout.WidthLess1);
        Builder.LoadEFromA();
        Builder.LoadDImmediate(0);
        Builder.AddHlDe(); // HL = xEnd = xStart + WidthLess1
        Builder.StoreHlAbsolute(EndXLow);
        Builder.LoadHlAbsolute(Layout.CornerYLow);
        Builder.LoadA(Layout.HeightLess1);
        Builder.LoadEFromA();
        Builder.LoadDImmediate(0);
        Builder.AddHlDe(); // HL = EndY = CornerY + HeightLess1
        Builder.StoreHlAbsolute(EndYLow);

        // Compare xEnd against P: wrapEnd = xEnd - P.
        Builder.PopDe(); // DE = P
        Builder.LoadHlAbsolute(EndXLow);
        Builder.LoadAFromL();
        Builder.Emit(0x93); // SUB E
        Builder.LoadCFromA(); // C = low(xEnd - P)
        Builder.LoadAFromH();
        Builder.Emit(0x9A); // SBC A,D
        Builder.JumpRelative(0x30, twoPieces); // JR NC: xEnd >= P -> two disjoint pieces (RS1602 + RS1700 guarantee boxWidth <= P, so wrapEnd < xStart)
        Builder.JumpAbsolute(SplitLabel);

        // Two disjoint pieces: Piece 1 = [xStart .. P - 1], Piece 2 = [0 .. wrapEnd].
        // Clamp negative CornerY so both split and world_box see non-negative Y and top-row comparison holds.
        Builder.Label(twoPieces);
        Builder.LoadA((ushort)(Layout.CornerYLow + 1));
        Builder.Emit(0x17); // RLA
        Builder.JumpRelative(0x30, yReady); // JR NC: CornerY >= 0
        Builder.LoadA((ushort)(EndYLow + 1));
        Builder.Emit(0x17); // RLA
        Builder.JumpRelative(0x30, clampY); // JR NC: EndY >= 0
        Builder.Emit(0x37); // SCF: box lies wholly above row 0; camera query returns miss
        Builder.Emit(0xC9); // RET
        Builder.Label(clampY);
        Builder.XorA();
        Builder.StoreA(Layout.CornerYLow);
        Builder.StoreA((ushort)(Layout.CornerYLow + 1));
        Builder.Label(yReady);

        Builder.DecrementDe(); // DE = P - 1
        Builder.Emit(0x62, 0x6B); // LD H,D; LD L,E
        Builder.StoreHlAbsolute(EndXLow);
        Builder.LoadHlAbsolute(Layout.CornerXLow);
        Builder.PushHl(); // [SP+4] = xStart
        Builder.PushDe(); // [SP+2] = P - 1
        Builder.PushBc(); // [SP+0] = BC (C = wrapEnd)

        // Piece 1: [xStart .. P - 1]
        Builder.JumpAbsolute(0xCD, SplitLabel); // CALL
        Builder.JumpAbsolute(0xDA, p1NoChange); // JP C: no change under Piece 1

        // Piece 1 had a change (carry clear).
        Builder.LoadBFromA();
        Builder.LoadA(Layout.Mode);
        Builder.Emit(0xB7); // OR A
        Builder.JumpRelative(0x20, p1HitTop); // JR NZ: BoxHitTopMode

        Builder.LoadAFromB();
        Builder.Emit(0xB7); // OR A
        Builder.JumpRelative(0x28, p1AnyMiss); // JR Z: Piece 1 missed, check Piece 2
        Builder.PopBc();
        Builder.PopDe();
        Builder.PopHl();
        Builder.Emit(0xB7); // OR A: A = 1, carry clear
        Builder.Emit(0xC9); // RET

        Builder.Label(p1AnyMiss);
        Builder.PopBc(); // C = wrapEnd
        Builder.PopDe();
        Builder.PopHl();
        Builder.JumpAbsolute(evalP2Any);

        Builder.Label(p1HitTop);
        Builder.JumpAbsolute(0xCD, isTopRowHit); // CALL
        Builder.JumpRelative(0x20, p1NeedP2Top); // JR NZ
        Builder.PopDe();
        Builder.PopDe();
        Builder.PopDe(); // clean stack keeping HL
        Builder.Emit(0xB7); // OR A: clear carry
        Builder.Emit(0xC9); // RET

        Builder.Label(p1NeedP2Top);
        Builder.PopBc(); // C = wrapEnd
        Builder.PopDe();
        Builder.PopDe();
        Builder.PushHl(); // save hitTop1
        Builder.Emit(0xCB, 0x7C); // BIT 7,H
        Builder.JumpRelative(0x20, p2TopUncapped); // JR NZ: hitTop1 == 0xFFFF
        Builder.DecrementHl();
        Builder.StoreHlAbsolute(EndYLow);
        Builder.Label(p2TopUncapped);
        Builder.XorA();
        Builder.StoreA(Layout.CornerXLow);
        Builder.StoreA((ushort)(Layout.CornerXLow + 1));
        Builder.LoadAFromC();
        Builder.StoreA(EndXLow);
        Builder.XorA();
        Builder.StoreA((ushort)(EndXLow + 1));
        Builder.PushBc(); // save C = wrapEnd
        Builder.JumpAbsolute(0xCD, SplitLabel); // CALL
        Builder.PopBc(); // keeps flags
        Builder.JumpRelative(0x38, p2TopWorld); // JR C: Piece 2 had no change -> world_box
        Builder.PopDe(); // DE = hitTop1
        Builder.Emit(0xCB, 0x7C); // BIT 7,H
        Builder.JumpRelative(0x28, returnHlNc); // JR Z: Piece 2 hit strictly above hitTop1
        Builder.Label(returnDeNc);
        Builder.Emit(0x62, 0x6B); // LD H,D; LD L,E
        Builder.Label(returnHlNc);
        Builder.Emit(0xB7); // OR A: clear carry
        Builder.Emit(0xC9); // RET

        Builder.Label(p2TopWorld);
        Builder.LoadHl(0);
        Builder.Emit(0x41); // LD B,C
        Builder.JumpAbsolute(0xCD, callWorldBoxPiece); // CALL
        Builder.PopDe(); // DE = hitTop1 (keeps carry)
        Builder.JumpRelative(0x30, returnDeNc); // JR NC: Piece 2 world_box missed
        Builder.JumpAbsolute(0xCD, worldBoxRowToHl); // CALL
        Builder.Emit(0xB7); // OR A: clear carry
        Builder.Emit(0xC9); // RET

        // Piece 1 had no change; test Piece 2 [0 .. wrapEnd].
        Builder.Label(p1NoChange);
        Builder.PopBc(); // C = wrapEnd
        Builder.PushBc();
        Builder.XorA();
        Builder.StoreA(Layout.CornerXLow);
        Builder.StoreA((ushort)(Layout.CornerXLow + 1));
        Builder.LoadAFromC();
        Builder.StoreA(EndXLow);
        Builder.XorA();
        Builder.StoreA((ushort)(EndXLow + 1));
        Builder.JumpAbsolute(0xCD, SplitLabel); // CALL
        Builder.JumpRelative(0x30, p2HadChange); // JR NC: Piece 2 had a change
        Builder.PopBc();
        Builder.PopDe();
        Builder.PopHl();
        Builder.Emit(0x37); // SCF: neither piece had a change
        Builder.Emit(0xC9); // RET

        Builder.Label(p2HadChange);
        Builder.LoadBFromA();
        Builder.LoadA(Layout.Mode);
        Builder.Emit(0xB7); // OR A
        Builder.JumpRelative(0x20, p2HitTop); // JR NZ: BoxHitTopMode

        Builder.LoadAFromB();
        Builder.Emit(0xB7); // OR A
        Builder.JumpRelative(0x28, p2AnyMiss); // JR Z: Piece 2 missed, check Piece 1 in world
        Builder.PopBc();
        Builder.PopDe();
        Builder.PopHl();
        Builder.Emit(0xB7); // OR A: A = 1, carry clear
        Builder.Emit(0xC9); // RET

        Builder.Label(p2AnyMiss);
        Builder.PopBc(); // discard wrapEnd
        Builder.PopDe(); // DE = P - 1
        Builder.PopHl(); // HL = xStart
        Builder.LoadAFromE();
        Builder.Emit(0x95); // SUB L
        Builder.LoadBFromA(); // B = (P - 1) - xStart
        Builder.JumpAbsolute(0xCD, callWorldBoxPiece); // CALL
        Builder.LoadAImmediate(0);
        Builder.JumpRelative(0x30, p1WorldAnyDone); // JR NC
        Builder.LoadAImmediate(1);
        Builder.Label(p1WorldAnyDone);
        Builder.Emit(0xB7); // OR A: clear carry
        Builder.Emit(0xC9); // RET

        Builder.Label(p2HitTop);
        Builder.JumpAbsolute(0xCD, isTopRowHit); // CALL
        Builder.JumpRelative(0x20, p2NeedP1Top); // JR NZ
        Builder.PopDe();
        Builder.PopDe();
        Builder.PopDe(); // clean stack keeping HL
        Builder.Emit(0xB7); // OR A: clear carry
        Builder.Emit(0xC9); // RET

        Builder.Label(p2NeedP1Top);
        Builder.PopDe(); // discard wrapEnd
        Builder.PopBc(); // BC = P - 1
        Builder.PopDe(); // DE = xStart
        Builder.PushHl(); // save hitTop2
        Builder.Emit(0xCB, 0x7C); // BIT 7,H
        Builder.JumpRelative(0x20, p1TopUncapped); // JR NZ: hitTop2 == 0xFFFF
        Builder.DecrementHl();
        Builder.StoreHlAbsolute(EndYLow);
        Builder.Label(p1TopUncapped);
        Builder.LoadAFromC();
        Builder.Emit(0x93); // SUB E
        Builder.LoadBFromA(); // B = (P - 1) - xStart
        Builder.Emit(0x62, 0x6B); // LD H,D; LD L,E (xStart)
        Builder.JumpAbsolute(0xCD, callWorldBoxPiece); // CALL
        Builder.PopDe(); // DE = hitTop2 (keeps carry)
        Builder.JumpAbsolute(0xD2, returnDeNc); // JP NC: Piece 1 missed
        Builder.JumpAbsolute(0xCD, worldBoxRowToHl); // CALL
        Builder.Emit(0xB7); // OR A: clear carry
        Builder.Emit(0xC9); // RET

        // Helper: C = wrapEnd: evaluates Piece 2 [0 .. wrapEnd] in BoxAnyMode via split or world_box.
        Builder.Label(evalP2Any);
        Builder.XorA();
        Builder.StoreA(Layout.CornerXLow);
        Builder.StoreA((ushort)(Layout.CornerXLow + 1));
        Builder.LoadAFromC();
        Builder.StoreA(EndXLow);
        Builder.XorA();
        Builder.StoreA((ushort)(EndXLow + 1));
        Builder.PushBc();
        Builder.JumpAbsolute(0xCD, SplitLabel); // CALL
        Builder.PopBc(); // keeps A and carry
        Builder.Emit(0xD0); // RET NC
        Builder.LoadHl(0);
        Builder.Emit(0x41); // LD B,C
        Builder.JumpAbsolute(0xCD, callWorldBoxPiece); // CALL
        Builder.LoadAImmediate(0);
        Builder.JumpRelative(0x30, evalP2AnyDone); // JR NC
        Builder.LoadAImmediate(1);
        Builder.Label(evalP2AnyDone);
        Builder.Emit(0xB7); // OR A: clear carry
        Builder.Emit(0xC9); // RET

        // Helper: HL = piece X, B = piece width - 1 -> calls target world_box on [CornerY .. EndY].
        Builder.Label(callWorldBoxPiece);
        Builder.LoadDeAbsolute(Layout.CornerYLow);
        Builder.LoadA(EndYLow);
        Builder.Emit(0x93); // SUB E
        Builder.LoadCFromA();
        Builder.LoadA(Layout.Mask);
        target.EmitCallWorldBox();
        Builder.Emit(0xC9); // RET

        // Helper: Z iff HL == (CornerY & ~7), preserving HL.
        Builder.Label(isTopRowHit);
        Builder.LoadA(Layout.CornerYLow);
        Builder.AndImmediate(0xF8);
        Builder.Emit(0xBD); // CP L
        Builder.Emit(0xC0); // RET NZ
        Builder.LoadA((ushort)(Layout.CornerYLow + 1));
        Builder.Emit(0xBC); // CP H
        Builder.Emit(0xC9); // RET

        // Helper: A = hit row from world_box -> HL = world pixel top of hit row.
        Builder.Label(worldBoxRowToHl);
        Builder.LoadLFromA();
        Builder.LoadHImmediate(0);
        EmitShiftHlLeft(3);
        if (target.WorldBoxReturnsRelativeRow)
        {
            Builder.LoadDeAbsolute(Layout.CornerYLow);
            Builder.LoadAFromE();
            Builder.AndImmediate(0xF8);
            Builder.LoadEFromA();
            Builder.AddHlDe();
        }

        Builder.Emit(0xC9); // RET
    }

    // The authored cells a box covers on one axis, from the word at `start` to the word at `end`, as EmitCellRange
    // answers them.
    private void EmitBoxRange(ushort start, ushort end, int shift, ushort first, ushort last, string none)
    {
        Builder.LoadHlAbsolute(end);
        Builder.Emit(0x54, 0x5D); // LD D,H; LD E,L
        Builder.LoadHlAbsolute(start);
        EmitCellRange(shift, first, last, none);
    }

    /// <summary>
    /// HL = the first and DE = the last position a box covers on one axis, signed: first and last = the authored cells
    /// they lie in, each shifted right by <paramref name="shift"/>, a position before the world counting as its first
    /// and one past 255 cells as the 255th. Jumps to <paramref name="none"/> when the box ends before the world or
    /// starts past 255 cells. Clobbers A, DE and HL.
    /// </summary>
    public void EmitCellRange(int shift, ushort first, ushort last, string none)
    {
        var started = Builder.CreateLabel("settile_box_started");
        var ends = Builder.CreateLabel("settile_box_ends");
        Builder.Emit(0xCB, 0x7A); // BIT 7,D
        Builder.JumpAbsolute(0xC2, none); // JP NZ: the box ends before the world
        Builder.Emit(0xCB, 0x7C); // BIT 7,H
        Builder.JumpRelative(0x28, started); // JR Z
        Builder.LoadHl(0);
        Builder.Label(started);
        if (shift == 4)
        {
            var clampLast = Builder.CreateLabel("settile_box_clamp_last");
            Builder.LoadAFromH();
            Builder.CompareImmediate(16);
            Builder.JumpAbsolute(0xD2, none); // JP NC: start >= 4096 (past 255 cells)
            Builder.LoadAFromL();
            Builder.AndImmediate(0xF0);
            Builder.Emit(0xB4); // OR H: [L7..L4 | H3..H0]
            Builder.Emit(0x0F, 0x0F, 0x0F, 0x0F); // RRCA x4 -> [H3..H0 | L7..L4] = HL >> 4
            Builder.StoreA(first);
            Builder.LoadAFromD();
            Builder.CompareImmediate(16);
            Builder.JumpRelative(0x30, clampLast); // JR NC: end >= 4096
            Builder.LoadAFromE();
            Builder.AndImmediate(0xF0);
            Builder.Emit(0xB2); // OR D: [E7..E4 | D3..D0]
            Builder.Emit(0x0F, 0x0F, 0x0F, 0x0F); // RRCA x4 -> [D3..D0 | E7..E4] = DE >> 4
            Builder.JumpRelative(0x18, ends); // JR
            Builder.Label(clampLast);
            Builder.LoadAImmediate(0xFF);
            Builder.Label(ends);
            Builder.StoreA(last);
            return;
        }

        for (var step = 0; step < shift; step++)
        {
            Builder.Emit(0xCB, 0x3C); // SRL H
            Builder.Emit(0xCB, 0x1D); // RR L
            Builder.Emit(0xCB, 0x3A); // SRL D
            Builder.Emit(0xCB, 0x1B); // RR E
        }

        Builder.LoadAFromH();
        Builder.Emit(0xB7); // OR A
        Builder.JumpAbsolute(0xC2, none); // JP NZ: it starts past every change
        Builder.LoadAFromL();
        Builder.StoreA(first);
        Builder.LoadAFromD();
        Builder.Emit(0xB7); // OR A
        Builder.LoadAFromE();
        Builder.JumpRelative(0x28, ends); // JR Z
        Builder.LoadAImmediate(0xFF);
        Builder.Label(ends);
        Builder.StoreA(last);
    }

    // The inclusive world-pixel Y and X bounds of the changed cells take in the cell at (Column, Row): those of the
    // cell alone for the list's first change (#3933, #4161). Clobbers A, DE and HL.
    private void EmitWidenChangeBounds()
    {
        var count = Builder.CreateLabel("settile_bounds_count");
        Builder.LoadA(Layout.Count);
        Builder.Emit(0xB7); // OR A
        Builder.JumpRelative(0x20, count); // JR NZ: the list holds a change
        Builder.LoadAImmediate(0xFF);
        Builder.StoreA(Layout.ChangeTopLow);
        Builder.StoreA((ushort)(Layout.ChangeTopLow + 1));
        Builder.StoreA(ChangeLeftLow);
        Builder.StoreA((ushort)(ChangeLeftLow + 1));
        Builder.XorA();
        Builder.StoreA(ChangeBottomLow);
        Builder.StoreA((ushort)(ChangeBottomLow + 1));
        Builder.StoreA(ChangeRightLow);
        Builder.StoreA((ushort)(ChangeRightLow + 1));
        Builder.Label(count);

        EmitWidenChangeAxis(Layout.Row, plan.ShiftY, Layout.ChangeTopLow, ChangeBottomLow);
        EmitWidenChangeAxis(Layout.Column, plan.ShiftX, ChangeLeftLow, ChangeRightLow);
    }

    private void EmitWidenChangeAxis(ushort cellCoord, int shift, ushort minLow, ushort maxLow)
    {
        var minKept = Builder.CreateLabel("settile_bounds_min_kept");
        var maxKept = Builder.CreateLabel("settile_bounds_max_kept");

        // HL = the cell's first pixel on this axis.
        Builder.LoadA(cellCoord);
        Builder.LoadLFromA();
        Builder.LoadHImmediate(0);
        for (var step = 0; step < 3 + shift; step++)
        {
            Builder.Emit(0x29); // ADD HL,HL
        }

        Builder.LoadDeAbsolute(minLow);
        Builder.LoadAFromL();
        Builder.Emit(0x93); // SUB E
        Builder.LoadAFromH();
        Builder.Emit(0x9A); // SBC A,D
        Builder.JumpRelative(0x30, minKept); // JR NC: at or past the first pixel
        Builder.StoreHlAbsolute(minLow);
        Builder.Label(minKept);

        // HL = its last pixel on this axis.
        Builder.LoadDe(checked((ushort)((8 << shift) - 1)));
        Builder.AddHlDe();
        Builder.LoadA(maxLow);
        Builder.Emit(0x95); // SUB L
        Builder.LoadA((ushort)(maxLow + 1));
        Builder.Emit(0x9C); // SBC A,H
        Builder.JumpRelative(0x30, maxKept); // JR NC: at or before the last pixel
        Builder.StoreHlAbsolute(maxLow);
        Builder.Label(maxKept);
    }

    // The change with the pixel in XLow, YLow and Tile = the tile's number: A = 1 after the cell takes the tile and
    // its redraw is queued, or 0, changing nothing, when a world activation is pending (where the plan refuses it), the
    // pixel is outside the active world, the world lacks the tile, the queue, the list or a streamed edge has no room,
    // or the list is full.
    private void EmitSetRoutine()
    {
        var zero = Builder.CreateLabel("settile_set_zero");
        var found = Builder.CreateLabel("settile_set_found");
        var draw = Builder.CreateLabel("settile_set_draw");
        var move = Builder.CreateLabel("settile_set_move");
        var put = Builder.CreateLabel("settile_set_put");
        Builder.Label(SetLabel);
        if (plan.RefusedWhileActivating)
        {
            Builder.LoadA(Layout.PendingWorld);
            Builder.Emit(0xB7); // OR A
            Builder.JumpAbsolute(0xC2, zero); // JP NZ: an activation is pending
        }

        Builder.JumpAbsolute(0xCD, CellLabel); // CALL
        Builder.JumpAbsolute(0xDA, zero); // JP C: outside the world
        Builder.JumpAbsolute(0xCD, WorldLabel); // CALL
        Builder.JumpAbsolute(0xDA, zero); // JP C: the world has no tile the program draws
        Builder.LoadA(Layout.Tile);
        Builder.LoadEFromA();
        Builder.LoadDImmediate(0);
        Builder.PushHl();
        Builder.AddHlDe();
        Builder.LoadAFromHl();
        Builder.PopHl();
        Builder.Emit(0xB7); // OR A
        Builder.JumpAbsolute(0xCA, zero); // JP Z: not this one
        Builder.LoadDe(checked((ushort)tileNames));
        Builder.AddHlDe();
        Builder.StoreHlAbsolute(Layout.TilesLow);
        Z80FamilyRedrawQueue.EmitJumpUnlessRoom(target, plan.Cells, zero);
        if (target.RoomLabel is { } room)
        {
            // Mask = 0 when the cell changed already, which the room check reads (box queries own the byte otherwise).
            Builder.JumpAbsolute(0xCD, LookupLabel); // CALL
            Builder.Emit(0x9F); // SBC A,A: 0 when found
            Builder.StoreA(Layout.Mask);
            Builder.JumpAbsolute(0xCD, room); // CALL
            Builder.JumpAbsolute(0xDA, zero); // JP C: a streamed edge has no room for it
        }

        Builder.JumpAbsolute(0xCD, LookupLabel); // CALL
        Builder.JumpAbsolute(0xD2, found); // JP NC: the cell changed already
        Builder.LoadA(Layout.Count);
        Builder.CompareImmediate(WorldTileChanges.Capacity);
        Builder.JumpAbsolute(0xD2, zero); // JP NC: the list is full

        // A new change in its place in the list's order (#4071), on rows and columns the changes then cover: the
        // changes past it move one place on, from the last.
        EmitWidenChangeBounds();
        Builder.JumpAbsolute(0xCD, LookupLabel); // CALL: HL = its place, E = the list's end
        Builder.LoadAFromE();
        Builder.Emit(0x95); // SUB L: the bytes past its place
        Builder.JumpRelative(0x28, put); // JR Z: at the end
        Builder.LoadBFromA();
        Builder.PushHl();
        Builder.Emit(0x6B); // LD L,E
        Builder.Label(move);
        Builder.Emit(0x2D); // DEC L
        Builder.LoadAFromHl();
        Builder.Emit(0x2C, 0x2C, 0x2C); // INC L x3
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
        Builder.JumpRelative(0x18, draw);

        Builder.Label(found);
        Builder.IncrementHl();
        Builder.IncrementHl();
        Builder.LoadA(Layout.Tile);
        Builder.StoreHlA();

        // Each 8x8 tile of the cell, through the shared enqueue: HL = its local column, E = its row, C = the tile.
        Builder.Label(draw);
        for (var y = 0; y < plan.CellHeight; y++)
        {
            for (var x = 0; x < plan.CellWidth; x++)
            {
                Builder.LoadA(Layout.Tile);
                for (var shift = 0; shift < plan.ShiftX + plan.ShiftY; shift++)
                {
                    Builder.AddAFromA();
                }

                if (y * plan.CellWidth + x != 0)
                {
                    Builder.AddAImmediate(y * plan.CellWidth + x);
                }

                Builder.LoadEFromA();
                Builder.LoadDImmediate(0);
                Builder.LoadHlAbsolute(Layout.TilesLow);
                Builder.AddHlDe();
                Builder.Emit(0x4E); // LD C,(HL)
                Builder.LoadA(Layout.Row);
                for (var shift = 0; shift < plan.ShiftY; shift++)
                {
                    Builder.AddAFromA();
                }

                if (y != 0)
                {
                    Builder.AddAImmediate(y);
                }

                Builder.LoadEFromA();
                Builder.LoadA(Layout.Column);
                Builder.LoadLFromA();
                Builder.LoadHImmediate(0);
                for (var shift = 0; shift < plan.ShiftX; shift++)
                {
                    Builder.Emit(0x29); // ADD HL,HL
                }

                if (x != 0)
                {
                    // The cell's first column leaves its low bits clear, so adding x never carries.
                    Builder.LoadAFromL();
                    Builder.AddAImmediate(x);
                    Builder.LoadLFromA();
                }

                Builder.JumpAbsolute(0xCD, Z80FamilyRedrawQueue.EnqueueLabel); // CALL
            }
        }

        Builder.LoadAImmediate(1);
        Builder.Emit(0xC9); // RET
        Builder.Label(zero);
        Builder.XorA();
        Builder.Emit(0xC9); // RET
    }
}
