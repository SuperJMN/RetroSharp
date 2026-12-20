namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;
using Banking = RetroSharp.GameBoy.Lowering.GameBoyLoweringMemory.Banking;

/// <summary>
/// The walk of a box of cells on the Game Boy (#3757), behind the world box queries (<c>world_box</c>: WorldAabbTiles,
/// WorldAabbHitTop) and the rows of Scene.TouchTiles (<c>world_kind_rows</c>, #3703): one routine clips the box to
/// the active scene once and reads each of its rows up to its first cell with one of the flags it looks for. A box
/// query ends at the first such row; the rows of a walk mark it and go on. Over a compiled collision plane the rows
/// are read in place, a row's cells a column's height apart and the next row a byte on, with the plane's bank
/// selected once for the walk; without one, or while the pack is not validated, each cell goes through the scene's
/// cell read. The rows of a walk also answer the first column of their first cells with a kind (#4773).
/// No interrupt switches banks or reads the plane on the Game Boy, so the walk reads it in the vertical
/// blank too, where a step that starts its queries does not wait for the blank to end.
/// </summary>
internal sealed partial class Portable2DGameBoyCollision
{
    internal const string WorldBoxLabel = "world_box";

    private const string WorldBoxWalkLabel = "world_box_walk";

    // The bit of each of a walk's first eight rows, which a marked row looks up.
    private const string WorldBoxBitsLabel = "world_box_bits";

    private static readonly byte[] WorldBoxRowBits = [0x01, 0x02, 0x04, 0x08, 0x10, 0x20, 0x40, 0x80];

    // In the rows of a walk, the first column found with a kind (#4773): once the walk has found the box's columns, which
    // only the range routine's calls before need RangeCount for.
    private ushort FirstColumn => ram.WorldBox.Required().RangeCount;

    // Whether a row with a flag asked marks the row and the walk goes on (the rows of Scene.TouchTiles), ends the walk
    // (a box query), or, in a program with both, which of the two MarksRows says at run time.
    private bool WalkMarksRows => ReadsKindRows;

    private bool WalkEnds => UsesWorldBoxRoutine;

    private bool WalkChoosesAtRunTime => WalkMarksRows && WalkEnds;

    // world_box, the entry of a box query (WorldAabbTiles, WorldAabbHitTop): HL = the corner's world X, DE = its world
    // Y, B = the box's width less one, C = its height less one, A = the flags it asks for. The first row, from the
    // top, with a cell that has one of them answers carry and A = that row; none answers no carry. Then the walk,
    // which every box shares. Clobbers BC, DE and HL.
    internal void EmitWorldBoxRoutine(GameBoyLoweringContext context)
    {
        if (!WalksWorldBoxes)
        {
            return;
        }

        var box = ram.WorldBox.Required();
        var builder = context.Builder;
        if (UsesWorldBoxRoutine)
        {
            builder.Label(WorldBoxLabel);
            builder.StoreA(box.Flags);
            if (WalkChoosesAtRunTime)
            {
                builder.XorA();
                builder.StoreA(box.MarksRows); // the first row with a hit ends the walk
            }

            builder.LoadAFromL();
            EmitCellsCovered(builder, 0x80); // ADD A,B
            builder.StoreA(box.Columns);
            builder.LoadAFromE();
            EmitCellsCovered(builder, 0x81); // ADD A,C
            builder.StoreA(box.RowEnd);
        }

        EmitWorldBoxWalk(context);
    }

    // A = the low byte of a box's first pixel on an axis: A = the cells it covers on that axis, 1 to 33, from its size
    // less one, which `add` (ADD A,B or ADD A,C) adds to the pixel's place in its first cell.
    private static void EmitCellsCovered(IZ80FamilyCodeBuilder builder, byte add)
    {
        builder.AndImmediate(7);
        builder.Emit(add);
        builder.Emit(0x1F); // RRA: the ninth bit of the sum comes in
        builder.ShiftRightLogicalA();
        builder.ShiftRightLogicalA();
        builder.IncrementA();
    }

    // world_kind_rows (Portable2DZ80FamilyTileTouch.RowsLabel), the entry of the rows of a walk: XLow, YLow = the world
    // pixel of a box's first cell, D = its rows, E = its columns: H = the rows among its first eight that hold a cell
    // with a kind, L = the first column, 0 for the box's first, of those rows' first cells with one.
    private void EmitWorldKindRows(IZ80FamilyCodeBuilder builder)
    {
        var box = ram.WorldBox.Required();
        var capped = builder.CreateLabel("world_kind_rows_capped");
        builder.XorA();
        builder.StoreA(box.Found);
        builder.LoadAImmediate(WorldTileKinds.Mask);
        builder.StoreA(box.Flags);
        if (WalkChoosesAtRunTime)
        {
            builder.StoreA(box.MarksRows); // not zero: a row with a kind is marked
        }

        builder.LoadAFromE();
        builder.StoreA(box.Columns);

        // The box's rows, at most those the answer has a bit for.
        builder.LoadAFromD();
        builder.CompareImmediate(SdkWorldTileKindScanCall.RowsAnswered + 1);
        builder.JumpRelative(0x38, capped); // JR C
        builder.LoadAImmediate(SdkWorldTileKindScanCall.RowsAnswered);
        builder.Label(capped);
        builder.StoreA(box.RowEnd);
        builder.LoadHlAbsolute(ram.TileTouchYLow);
        builder.Emit(0x54, 0x5D); // LD D,H; LD E,L
        builder.LoadHlAbsolute(ram.TileTouchXLow);
        builder.JumpAbsolute(WorldBoxWalkLabel);
    }

    // world_box_walk: HL = the world pixel of the box's first column, DE = that of its first row, Columns = its
    // columns and RowEnd = its rows, Flags = the flags it looks for and, in a program with both entries, MarksRows
    // whether a row with one is marked (zero: it ends the walk, and Found is not read). A row that ends the walk
    // answers carry and A = the row; else Found = the rows marked, bit 0 for the box's first, and FirstColumn = the
    // first column, 0 for the box's first, of those rows' first cells with one, answered as H = Found and
    // L = FirstColumn (0 with no row found), with no carry. A cell outside the active scene has no flag.
    private void EmitWorldBoxWalk(GameBoyLoweringContext context)
    {
        var box = ram.WorldBox.Required();
        var builder = context.Builder;
        var world = SdkAabbActiveWorld.Of(queryTarget, flagMaps);
        var range = builder.CreateLabel("world_box_range");
        var rangeInside = builder.CreateLabel("world_box_range_inside");
        var rangeBound = builder.CreateLabel("world_box_range_bound");
        var rangeFits = builder.CreateLabel("world_box_range_fits");
        var rangeNone = builder.CreateLabel("world_box_range_none");
        var done = builder.CreateLabel("world_box_done");
        var noRow = builder.CreateLabel("world_box_no_row");
        var cells = builder.CreateLabel("world_box_cells");
        var row = builder.CreateLabel("world_box_row");
        var nextRow = builder.CreateLabel("world_box_next_row");
        var hit = builder.CreateLabel("world_box_hit");
        var answer = builder.CreateLabel("world_box_answer");

        builder.Label(WorldBoxWalkLabel);
        if (world.MayBeNone)
        {
            // No world is active before the program's first activation commits: no cell has a flag (#3475).
            builder.LoadA(ram.WorldActivation.Required().ActiveWorld);
            builder.Emit(0xB7); // OR A
            builder.JumpAbsolute(0xCA, done); // JP Z
        }

        // The rows: Row = the first inside the scene, below 256, RowEnd = the one past its last, and RowBase = the
        // row of the box's first, for the bit a marked row sets.
        builder.PushHl();
        builder.Emit(0x62, 0x6B); // LD H,D; LD L,E
        EmitWorldBoxBound(builder, world, rows: true);
        builder.LoadA(box.RowEnd); // the box's rows, which become the row past its last
        builder.JumpAbsolute(0xCD, range);
        builder.JumpAbsolute(0xDA, noRow); // JP C: no row of the scene
        builder.LoadBFromA();
        builder.LoadAFromE();
        builder.StoreA(box.Row);
        builder.AddAFromB();
        builder.StoreA(box.RowEnd);
        if (WalkMarksRows)
        {
            builder.LoadA(box.RangeBefore);
            builder.LoadBFromA();
            builder.LoadAFromE();
            builder.Emit(0x90); // SUB B
            builder.StoreA(box.RowBase);
        }

        // The columns: HL = the first inside the scene, as a composite column.
        builder.PopHl();
        EmitWorldBoxBound(builder, world, rows: false);
        builder.LoadA(box.Columns);
        builder.JumpAbsolute(0xCD, range);
        builder.JumpAbsolute(0xDA, done); // JP C: no column of the scene
        builder.StoreA(box.Columns);
        if (WalkMarksRows)
        {
            // No column found yet.
            builder.LoadAImmediate(0xFF);
            builder.StoreA(FirstColumn);
        }

        builder.Emit(0x62, 0x6B); // LD H,D; LD L,E: the first column
        if (setup.HasMultiMap)
        {
            var activation = ram.WorldActivation.Required();
            builder.LoadA(activation.OriginTileXLow);
            builder.LoadEFromA();
            builder.LoadA(activation.OriginTileXHigh);
            builder.LoadDFromA();
            builder.AddHlDe();
        }

        // Each row is read up to its first cell with a flag asked.
        if (setup.UsesPackedMap && setup.CompiledFlagPlanePlacement is { } placement)
        {
            builder.LoadA(ram.WorldPackValidation.Required().ValidationState);
            builder.CompareImmediate(1);
            builder.JumpAbsolute(0xC2, cells); // JP NZ: the pack is not validated yet
            EmitPlaneRows(context, placement, done, answer);
        }

        // Through the scene's cell read, each row from FirstColumnLow/High.
        builder.Label(cells);
        builder.LoadAFromL();
        builder.StoreA(box.FirstColumnLow);
        builder.LoadAFromH();
        builder.StoreA(box.FirstColumnHigh);
        builder.Label(row);
        EmitCellRow(context, hit);
        builder.Label(nextRow);
        EmitNextRow(builder);
        builder.JumpAbsolute(0xC2, row); // JP NZ
        builder.Label(done);
        if (WalkMarksRows)
        {
            var columns = builder.CreateLabel("world_box_columns");
            builder.LoadA(box.Found);
            builder.LoadHFromA();
            builder.Emit(0xB7); // OR A
            builder.JumpRelative(0x28, columns); // JR Z: no row, nor column
            builder.LoadA(FirstColumn);
            builder.Label(columns);
            builder.LoadLFromA();
        }

        builder.Emit(0xB7); // OR A: no carry
        builder.Emit(0xC9); // RET
        builder.Label(noRow);
        builder.PopHl();
        builder.JumpRelative(0x18, done); // JR

        builder.Label(hit);
        if (WalkMarksRows)
        {
            // The row is marked, the cell's column kept if it is the first, and the row ends.
            EmitRowHit(builder, answer); // without the mark, the answer follows
            EmitMarkRow(builder);
            EmitFirstColumn(builder, 0x90); // SUB B: B = the cells left in the row
            builder.JumpAbsolute(nextRow);
        }

        if (WalkEnds)
        {
            builder.Label(answer);
            builder.LoadA(box.Row);
            builder.Emit(0x37); // SCF
            builder.Emit(0xC9); // RET
        }

        // HL = a box's first pixel on an axis, signed, A = its cells, BC = the scene's tiles on that axis: DE = the
        // first tile of the box inside the scene, A = how many of its cells are, and RangeBefore = its cells before
        // the scene, with carry clear; carry set when none is inside.
        builder.Label(range);
        builder.StoreA(box.RangeCount);
        for (var shift = 0; shift < SdkAabbWorldTiles.Shift; shift++)
        {
            builder.Emit(0xCB, 0x2C); // SRA H
            builder.Emit(0xCB, 0x1D); // RR L
        }

        builder.Emit(0xCB, 0x7C); // BIT 7,H
        builder.JumpRelative(0x28, rangeInside); // JR Z: at or past the scene's first tile
        builder.LoadAFromH();
        builder.IncrementA();
        builder.JumpRelative(0x20, rangeNone); // JR NZ: 256 tiles or more before the scene
        builder.LoadAFromL();
        builder.Emit(0x2F); // CPL
        builder.IncrementA(); // the tiles before the scene, 0 for 256
        builder.JumpRelative(0x28, rangeNone); // JR Z
        builder.LoadDFromA();
        builder.LoadA(box.RangeCount);
        builder.Emit(0x92); // SUB D
        builder.JumpRelative(0x38, rangeNone); // JR C
        builder.JumpRelative(0x28, rangeNone); // JR Z: the box ends before the scene
        builder.StoreA(box.RangeCount);
        builder.LoadAFromD();
        builder.LoadHl(0);
        builder.JumpRelative(0x18, rangeBound); // JR
        builder.Label(rangeInside);
        builder.XorA();
        builder.Label(rangeBound);
        builder.StoreA(box.RangeBefore);
        builder.LoadAFromL();
        builder.Emit(0x91); // SUB C
        builder.LoadAFromH();
        builder.SbcB();
        builder.JumpRelative(0x30, rangeNone); // JR NC: past the scene's last tile
        builder.LoadAFromC();
        builder.Emit(0x95); // SUB L
        builder.LoadEFromA();
        builder.LoadAFromB();
        builder.Emit(0x9C); // SBC A,H
        builder.LoadA(box.RangeCount); // keeps the flags
        builder.JumpRelative(0x20, rangeFits); // JR NZ: 256 tiles or more to the scene's far edge
        builder.Emit(0xBB); // CP E
        builder.JumpRelative(0x38, rangeFits); // JR C
        builder.LoadAFromE(); // the tiles to the scene's far edge
        builder.Label(rangeFits);
        builder.Emit(0x54, 0x5D); // LD D,H; LD E,L
        builder.Emit(0xB7); // OR A: carry clear
        builder.Emit(0xC9); // RET
        builder.Label(rangeNone);
        builder.Emit(0x37); // SCF
        builder.Emit(0xC9); // RET

        if (WalkMarksRows)
        {
            builder.Label(WorldBoxBitsLabel);
            builder.Emit(WorldBoxRowBits);
        }
    }

    // BC = the active world's tiles on an axis: its size, read at runtime where the activatable worlds differ.
    // Clobbers A.
    private void EmitWorldBoxBound(IZ80FamilyCodeBuilder builder, SdkAabbActiveWorld world, bool rows)
    {
        if (!world.SizeVaries)
        {
            builder.LoadBc(checked((ushort)(rows ? world.Height : world.Width)));
            return;
        }

        var activation = ram.WorldActivation.Required();
        builder.LoadA(rows ? activation.HeightLow : activation.WidthLow);
        builder.LoadCFromA();
        builder.LoadA(rows ? activation.HeightHigh : activation.WidthHigh);
        builder.LoadBFromA();
    }

    // A row has a cell with a flag asked: a walk that ends there jumps to `ends`; one that marks the row goes on to
    // the mark that follows.
    private void EmitRowHit(IZ80FamilyCodeBuilder builder, string ends)
    {
        if (WalkChoosesAtRunTime)
        {
            builder.LoadA(ram.WorldBox.Required().MarksRows);
            builder.Emit(0xB7); // OR A
            builder.JumpRelative(0x28, ends); // JR Z: the row ends the walk
        }
        else if (WalkEnds)
        {
            builder.JumpRelative(0x18, ends); // JR
        }
    }

    // Row = the next row, with Z when it is RowEnd, past the box's last. Clobbers A and HL.
    private void EmitNextRow(IZ80FamilyCodeBuilder builder)
    {
        var box = ram.WorldBox.Required();
        builder.LoadA(box.Row);
        builder.IncrementA();
        builder.StoreA(box.Row);
        builder.LoadHl(box.RowEnd);
        builder.Emit(0xBE); // CP (HL)
    }

    // Found = Found with the bit of Row, counted from RowBase, at most the seventh in a walk that marks rows. Clobbers
    // A and HL.
    private void EmitMarkRow(IZ80FamilyCodeBuilder builder)
    {
        var box = ram.WorldBox.Required();
        builder.LoadA(box.Row);
        builder.LoadHl(box.RowBase);
        builder.Emit(0x96); // SUB (HL)
        EmitMarkBit(builder, box.Found);
    }

    // FirstColumn = the column of the cell read if it is smaller, whose row has `subtract`'s register (SUB B or SUB D)
    // cells left, this one included (Portable2DZ80FamilyTileTouch.EmitFirstColumn). Clobbers A and HL.
    private void EmitFirstColumn(IZ80FamilyCodeBuilder builder, byte subtract) =>
        Portable2DZ80FamilyTileTouch.EmitFirstColumn(builder, ram.WorldBox.Required().Columns, subtract, FirstColumn);

    // A = a bit's number, 0 to 7: marks = marks with that bit. Clobbers A and HL.
    private static void EmitMarkBit(IZ80FamilyCodeBuilder builder, ushort marks)
    {
        var page = builder.CreateLabel("world_box_mark_page");
        builder.LoadHl(WorldBoxBitsLabel);
        builder.Emit(0x85); // ADD A,L
        builder.LoadLFromA();
        builder.JumpRelative(0x30, page); // JR NC
        builder.Emit(0x24); // INC H
        builder.Label(page);
        builder.LoadAFromHl();
        builder.LoadHl(marks);
        builder.Emit(0xB6); // OR (HL)
        builder.StoreHlA();
    }

    // HL = the box's first column. Its rows read in place from the compiled plane, with the plane's bank selected for
    // the whole walk: the address of the box's first cell, then each row's cells a column's height on, and the next
    // row a byte on. A row that ends the walk jumps to `answer`.
    private void EmitPlaneRows(GameBoyLoweringContext context, GameBoyBankedLocation placement, string done, string answer)
    {
        var box = ram.WorldBox.Required();
        var builder = context.Builder;
        var row = builder.CreateLabel("world_box_plane_row");
        var cell = builder.CreateLabel("world_box_plane_cell");
        var found = builder.CreateLabel("world_box_plane_found");
        var next = builder.CreateLabel("world_box_plane_next");
        var ends = builder.CreateLabel("world_box_plane_ends");
        builder.Emit(0x54, 0x5D); // LD D,H; LD E,L
        builder.LoadA(box.Row);
        builder.LoadLFromA();
        builder.LoadHImmediate(0);
        builder.JumpAbsolute(0xCD, setup.CompiledFlagAddressLabel!);
        builder.JumpAbsolute(0xDA, done); // JP C: no cell of the plane
        builder.LoadA(Banking.ActualVisibleBank);
        builder.PushAf();
        builder.LoadAImmediate(placement.Bank);
        context.Hardware.EmitSelectRomBankFromA();
        builder.LoadA(box.Flags);
        builder.LoadEFromA();

        // HL = the row's first cell, BC = a column's height and E = the flags, which every row keeps.
        builder.Label(row);
        builder.PushHl();
        builder.LoadA(box.Columns);
        builder.LoadDFromA();
        builder.Label(cell);
        builder.LoadAFromE();
        builder.Emit(0xA6); // AND (HL)
        builder.JumpRelative(0x20, found); // JR NZ
        builder.AddHlBc();
        builder.Emit(0x15); // DEC D
        builder.JumpRelative(0x20, cell); // JR NZ
        builder.JumpRelative(0x18, next); // JR: the row's last cell
        builder.Label(found);
        EmitRowHit(builder, ends);
        if (WalkMarksRows)
        {
            // The row is marked, the cell's column kept if it is the first, and the row ends.
            EmitMarkRow(builder);
            EmitFirstColumn(builder, 0x92); // SUB D: D = the cells left in the row
        }

        builder.Label(next);
        EmitNextRow(builder);
        builder.PopHl();
        builder.IncrementHl(); // the next row's first cell; keeps the flags
        builder.JumpAbsolute(0xC2, row); // JP NZ
        builder.PopAf();
        context.Hardware.EmitSelectRomBankFromA();
        builder.JumpAbsolute(done);
        if (WalkEnds)
        {
            builder.Label(ends);
            builder.PopHl();
            builder.PopAf();
            context.Hardware.EmitSelectRomBankFromA();
            builder.JumpAbsolute(answer);
        }
    }

    // A row read a cell at a time through the scene's cell read, up to its first cell with a flag asked, which jumps
    // to `hit` with B = the cells left in the row, this one included.
    private void EmitCellRow(GameBoyLoweringContext context, string hit)
    {
        var box = ram.WorldBox.Required();
        var builder = context.Builder;
        var cell = builder.CreateLabel("world_box_cell");
        builder.LoadA(box.FirstColumnLow);
        builder.LoadEFromA();
        builder.LoadA(box.FirstColumnHigh);
        builder.LoadDFromA();
        builder.LoadA(box.Columns);
        builder.LoadBFromA();
        builder.LoadA(box.Flags);
        builder.LoadCFromA();
        builder.Label(cell);
        builder.Emit(0xC5, 0xD5); // PUSH BC; PUSH DE: the cells left and the flags, the column
        builder.LoadA(box.Row);
        builder.LoadLFromA();
        EmitWorldCellFlags(context);
        builder.Emit(0xD1, 0xC1); // POP DE; POP BC
        builder.Emit(0xA1); // AND C
        builder.JumpAbsolute(0xC2, hit); // JP NZ
        builder.Emit(0x13); // INC DE: the next column
        builder.Emit(0x05); // DEC B
        builder.JumpAbsolute(0xC2, cell); // JP NZ
    }
}
