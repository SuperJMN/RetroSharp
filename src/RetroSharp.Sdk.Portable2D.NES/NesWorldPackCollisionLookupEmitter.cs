namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Sdk.CompilerModel;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.Portable2D;

internal sealed class NesWorldPackCollisionLookupEmitter(Portable2DNesRam.WorldPackRam worldPack)
{
    private Portable2DNesRam.WorldPackBlock Wp => worldPack.State.Required();

    private Portable2DNesRam.WorldPackTablesBlock Tables => worldPack.Tables.Required();

    private Portable2DNesRam.CellQueryBlock Query => worldPack.Query.Required();

    // What the read of a box's rows keeps for its walk (EmitCollisionRows): bytes of the column prepare and of the generic
    // lookup, neither of which runs during a read. Of the first cell of the row it reads: its place in its chunk, its
    // subcell, its chunk, the chunk's column, its metatile row in the chunk, the chunk's width in metatiles and the
    // metatiles left in the chunk from it; the metatiles left in the chunk of the cell it reads, and the chunk whose
    // collision plane the pointer and the bank give.
    private ushort RowCell => Wp.TempIdLow;
    private ushort RowSub => Wp.TempIdHigh;
    private ushort RowChunk => Wp.MetatileXLow;
    private ushort RowChunkX => Wp.MetatileXHigh;
    private ushort RowLocalY => Wp.MetatileYLow;
    private ushort RowWidth => Wp.MetatileYHigh;
    private ushort RowMetatilesLeft => Wp.SubcellX;
    private ushort MetatilesLeft => Wp.SubcellY;
    private ushort PlacedChunk => Wp.IdLow;

    private const int BankedRawCollisionSubcellCacheEntries = 16;
    private const int BankedRawCollisionMetatileCacheEntries = 16;

    public void EmitCollisionLookup(
        INesCodeBuilder builder,
        INesHardwarePrimitives hardware,
        NesWorldPackRuntimePlan plan,
        NesR6PagedPlacement? placement,
        bool optimizeBankedRawAccess,
        string coordinates,
        string fastCoordinates,
        NesCellRowsEntries? rows)
    {
        if (rows is { } entries)
        {
            if (!ReadsRowsInPlace(plan, placement is not null))
            {
                throw new InternalCompilerError("NES rows of a box were asked of a WorldPack that cannot read them in place.");
            }

            EmitCollisionRows(builder, hardware, plan, entries);
        }

        builder.Label(NesWorldPackRuntimeEmitter.WorldPackCollisionLookupLabel);
        if (plan.UsesFastLookup)
        {
            EmitFastCollisionLookup(
                builder,
                hardware,
                plan,
                placement,
                fastCoordinates,
                optimizeBankedRawAccess);
        }
        else
        {
            EmitStandardCollisionLookup(
                builder,
                plan,
                coordinates);
        }
    }

    /// <summary>
    /// Whether the pack's cells can be read in place a row at a time (<see cref="EmitCollisionRows"/>): a fast lookup
    /// whose collision planes are raw, placed in banks and each within one, so a chunk's ids are an address away.
    /// </summary>
    internal bool ReadsRowsInPlace(NesWorldPackRuntimePlan plan, bool placed) =>
        placed && plan.UsesFastLookup && NesWorldPackRuntimeEmitter.SupportsDirectRawCollisionRead(plan);

    /// <summary>
    /// Where worldpack_collision_rows takes the first column already known and answers the first column of a walk's
    /// rows: a byte nothing else of the pack's runtime uses.
    /// </summary>
    internal ushort RowsFirstColumn => Wp.ChunkYHigh;

    /// <summary>Where worldpack_collision_rows takes a box.</summary>
    internal NesCellRowsBox RowsBox => new(Query.HardwareXLow, Query.HardwareXHigh, Query.HardwareYLow, Query.HardwareYHigh, Wp.MathCountLow, Wp.MathCountHigh);

    // The read of a box's rows over a pack read in place (#3925, #3753), with the entries its program asks
    // (NesCellRowsEntries). HardwareX, HardwareY = a box's first column and row, signed words; MathCountLow = its
    // columns and MathCountHigh its rows; MathValueHigh = the flags looked for, which the entries set, and in a program
    // with both entries WorkLow = whether a row with one ends the read (the column prepare's, which never runs during it).
    // worldpack_collision_rows, for Scene.TouchTiles, reads the first eight rows and takes ResultTile = the rows already
    // known and RowsFirstColumn = the first column already known: A = ResultTile with the bit of each row, bit 0 for the
    // first, one of whose cells inside the pack has a kind, and RowsFirstColumn the smaller of it and the column of each
    // such row's first one, counted from the first the read reaches, the row ending there (#4773); every row from
    // column 0 when the pack is malformed. worldpack_collision_box, for a box query, takes A = the flags asked and
    // HardwareX, HardwareY, MathCountLow and MathCountHigh = the box's first pixel, its width and height less one: the
    // first row, from the top, with a cell that has one of them answers carry, HardwareY left at it; none, or a
    // malformed pack, answers no carry. No active world has no row. The box's columns are clipped to the pack once. The
    // first cell of the first row inside the pack, and of each chunk row the walk enters, is placed by the cell lookup's
    // coordinates; another row's is the row above's, in the same metatile or the one below it, and a row's next chunk is
    // the one right of its chunk. Each cell is its metatile's id, read in place, and that id's profile byte for the cell,
    // whose flags looked for, when it has one, mark the row and, in the rows of a walk, the cell's column.
    // The caller's R6 bank is selected again before the return.
    private void EmitCollisionRows(INesCodeBuilder builder, INesHardwarePrimitives hardware, NesWorldPackRuntimePlan plan, NesCellRowsEntries entries)
    {
        var descriptor = plan.Pack.Descriptor;
        var width = descriptor.HardwareWidth;
        var lastChunkColumn = descriptor.ChunkColumns - 1;
        var lastWidth = plan.Geometry.LastChunkWidth;
        string Label(string name) => builder.CreateLabel("worldpack_collision_rows_" + name);
        var walk = Label("walk");
        var none = Label("none");
        var validated = Label("validated");
        var right = Label("right");
        var fits = Label("fits");
        var row = Label("row");
        var regularWidth = Label("regular_width");
        var restore = Label("restore");
        var rowPlaced = Label("row_placed");
        var cell = Label("cell");
        var rightColumn = Label("right_column");
        var odd = Label("odd");
        var lastChunk = Label("last_chunk");
        var crossed = Label("crossed");
        var rowRead = Label("row_read");
        var mark = Label("mark");
        var rowMissed = Label("row_missed");
        var sameRowHigh = Label("same_row_high");
        var nextRow = Label("next_row");
        var chunkRow = Label("chunk_row");
        var hit = Label("hit");
        var done = Label("done");
        var restored = Label("restored");
        var place = Label("place");
        var bankReady = Label("bank_ready");

        if (entries.MarksRows)
        {
            var capped = Label("capped");
            builder.Label(NesWorldPackRuntimeEmitter.WorldPackCollisionRowsLabel);
            builder.LoadAAbsolute(Wp.MathCountHigh);
            builder.CompareImmediate(SdkWorldTileKindScanCall.RowsAnswered + 1);
            builder.BranchRelative(0x90, capped); // BCC
            builder.LoadAImmediate(SdkWorldTileKindScanCall.RowsAnswered);
            builder.StoreAAbsolute(Wp.MathCountHigh);
            builder.Label(capped);
            builder.LoadAImmediate(WorldTileKinds.Mask);
            builder.StoreAAbsolute(Wp.MathValueHigh);
            if (entries.ChoosesAtRunTime)
            {
                builder.LoadAImmediate(0);
                builder.StoreAAbsolute(Wp.WorkLow);
                builder.BranchRelative(0xF0, walk); // BEQ: always
            }
        }

        if (entries.EndsAtHit)
        {
            builder.Label(NesWorldPackRuntimeEmitter.WorldPackCollisionBoxLabel);
            RowsBox.EmitBoxCells(builder, Wp.MathValueHigh);
            if (entries.ChoosesAtRunTime)
            {
                builder.LoadAImmediate(1);
                builder.StoreAAbsolute(Wp.WorkLow);
            }
        }

        builder.Label(walk);
        if (entries.ActiveWorld is { } activeWorld)
        {
            // No world is active before the program's first activation commits: no cell has a flag.
            builder.LoadAAbsolute(activeWorld);
            builder.CompareImmediate(NesMapActivationRam.NoMap);
            builder.BranchRelative(0xF0, none); // BEQ
        }

        builder.CallSubroutine(NesWorldPackRuntimeEmitter.WorldPackValidateLabel);
        builder.CompareImmediate((byte)WorldPackRuntimeResult.Success);
        builder.BranchRelative(0xF0, validated); // BEQ
        if (entries.MarksRows)
        {
            builder.LoadAImmediate(0); // from the box's first column
            builder.StoreAAbsolute(RowsFirstColumn);
        }

        builder.LoadAImmediate(0xFF);

        builder.ClearCarry();
        builder.Return();
        builder.Label(none);
        builder.LoadAAbsolute(Wp.ResultTile);
        builder.ClearCarry();
        builder.Return();

        // The box's columns inside the pack, once: HardwareX = the first, MathCountLow = how many.
        builder.Label(validated);
        builder.LoadAAbsolute(Wp.MathCountLow);
        builder.BranchRelative(0xF0, none); // BEQ: no column
        builder.LoadXAbsolute(Query.HardwareXHigh);
        builder.BranchRelative(0x10, right); // BPL: at or right of the pack's first column
        builder.IncrementX();
        builder.BranchRelative(0xD0, none); // BNE: 256 columns or more left of it
        builder.LoadAAbsolute(Query.HardwareXLow);
        builder.ClearCarry();
        builder.AddAbsolute(Wp.MathCountLow); // the columns less those left of the pack
        builder.BranchRelative(0x90, none); // BCC: none reaches it
        builder.BranchRelative(0xF0, none); // BEQ
        builder.StoreAAbsolute(Wp.MathCountLow);
        builder.StoreXAbsolute(Query.HardwareXLow); // X = 0
        builder.StoreXAbsolute(Query.HardwareXHigh);
        builder.Label(right);
        builder.LoadAImmediate(width & 0xFF);
        builder.SetCarry();
        builder.SubtractAbsolute(Query.HardwareXLow);
        builder.TransferAToX();
        builder.LoadAImmediate(width >> 8);
        builder.SubtractAbsolute(Query.HardwareXHigh);
        builder.BranchRelative(0x90, none); // BCC: past the pack's last column
        builder.BranchRelative(0xD0, fits); // BNE: 256 columns or more inside
        builder.TransferXToA();
        builder.BranchRelative(0xF0, none); // BEQ: at the pack's width
        builder.CompareAbsolute(Wp.MathCountLow);
        builder.BranchRelative(0xB0, fits); // BCS
        builder.StoreAAbsolute(Wp.MathCountLow);
        builder.Label(fits);
        builder.LoadAAbsolute(Wp.MathCountHigh);
        builder.BranchRelative(0xF0, none); // BEQ: no row
        builder.LoadAImmediate(1);
        builder.StoreAAbsolute(Wp.ResultMetadata);
        builder.LoadAAbsolute(NesLoweringMemory.Banking.Mmc3R6Shadow);
        builder.StoreAAbsolute(Wp.WorkHigh);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Wp.PlaneKind); // no row placed yet
        builder.LoadAImmediate(0xFF);
        builder.StoreAAbsolute(PlacedChunk); // no chunk is

        // Each row inside the pack: its first cell placed by the coordinates while none is (PlaneKind = 0), else from the
        // row above's.
        builder.Label(row);
        builder.LoadAAbsolute(Query.HardwareYHigh);
        builder.BranchRelative(0x30, rowMissed); // BMI: above the pack
        builder.JumpIf(0xD0, done); // BNE: below it
        builder.LoadAAbsolute(Query.HardwareYLow);
        builder.CompareImmediate(descriptor.HardwareHeight);
        builder.JumpIf(0xB0, done); // BCS: below it
        builder.LoadAAbsolute(Wp.MathCountLow);
        builder.StoreAAbsolute(Wp.ValidWidth);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Wp.ResultCollision);
        builder.LoadAAbsolute(Wp.PlaneKind);
        builder.BranchRelative(0xD0, restore); // BNE: placed from the row above
        builder.CallSubroutine(NesWorldPackCoordinateEmitter.FastCoordinatesInsideLabel);
        builder.LoadAAbsolute(Wp.CellIndex);
        builder.StoreAAbsolute(RowCell);
        builder.LoadAAbsolute(Wp.SubcellIndexLow);
        builder.StoreAAbsolute(RowSub);
        builder.LoadAAbsolute(Wp.ChunkIndexLow);
        builder.StoreAAbsolute(RowChunk);
        builder.LoadAAbsolute(Wp.LocalY);
        builder.StoreAAbsolute(RowLocalY);
        builder.LoadXImmediate(8);
        builder.LoadAAbsolute(Wp.ChunkXLow);
        builder.StoreAAbsolute(RowChunkX);
        builder.CompareImmediate(lastChunkColumn);
        builder.BranchRelative(0xD0, regularWidth); // BNE
        builder.LoadXImmediate(lastWidth);
        builder.Label(regularWidth);
        builder.StoreXAbsolute(RowWidth);
        builder.TransferXToA();
        builder.SetCarry();
        builder.SubtractAbsolute(Wp.LocalX);
        builder.StoreAAbsolute(RowMetatilesLeft);
        builder.IncrementAbsolute(Wp.PlaneKind);
        builder.Label(restore);
        builder.LoadAAbsolute(RowSub);
        builder.AndImmediate(2);
        builder.StoreAAbsolute(Wp.SubcellIndexLow); // the row's subcell row; each metatile from its left column
        builder.LoadAAbsolute(RowChunkX);
        builder.StoreAAbsolute(Wp.ChunkXLow);
        builder.LoadAAbsolute(RowMetatilesLeft);
        builder.StoreAAbsolute(MetatilesLeft);
        builder.LoadAAbsolute(RowChunk);
        builder.StoreAAbsolute(Wp.ChunkIndexLow);
        builder.CompareAbsolute(PlacedChunk);
        builder.BranchRelative(0xF0, rowPlaced); // BEQ: its chunk is placed
        builder.CallSubroutine(place);
        builder.Label(rowPlaced);
        builder.LoadYAbsolute(RowCell);
        builder.LoadAAbsolute(RowSub);
        builder.ShiftRightA();
        builder.BranchRelative(0xB0, odd); // BCS: the row starts at a metatile's right column

        // Each metatile: its id, at Y in the chunk, and that id's profile byte for each of its subcells in the row; then
        // the next metatile, past the chunk's last the first of the chunk right.
        var leftMissed = Label("left_missed");
        var rightMissed = Label("right_missed");
        builder.Label(cell);
        builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.OrAbsolute(Wp.SubcellIndexLow);
        builder.TransferAToX();
        builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.CollisionProfilesLabel);
        EmitCellFlags(leftMissed);
        builder.Label(leftMissed);
        builder.DecrementAbsolute(Wp.ValidWidth);
        builder.BranchRelative(0xF0, rowRead); // BEQ: the row is read
        builder.Label(rightColumn);
        builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.CollisionProfilesLabel, 1);
        EmitCellFlags(rightMissed);
        builder.Label(rightMissed);
        builder.DecrementAbsolute(Wp.ValidWidth);
        builder.BranchRelative(0xF0, rowRead); // BEQ: the row is read
        builder.IncrementY();
        builder.DecrementAbsolute(MetatilesLeft);
        builder.BranchRelative(0xD0, cell); // BNE: the same chunk
        builder.IncrementAbsolute(Wp.ChunkIndexLow);
        builder.IncrementAbsolute(Wp.ChunkXLow);
        builder.LoadXImmediate(8);
        builder.LoadAAbsolute(Wp.ChunkXLow);
        builder.CompareImmediate(lastChunkColumn);
        builder.BranchRelative(0xF0, lastChunk); // BEQ
        builder.StoreXAbsolute(MetatilesLeft);
        builder.LoadAAbsolute(RowLocalY);
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.BranchRelative(0x90, crossed); // BCC: always, a metatile row under 8
        builder.Label(lastChunk);
        builder.LoadXImmediate(lastWidth);
        builder.StoreXAbsolute(MetatilesLeft);
        builder.LoadAAbsolute(RowLocalY);
        NesWorldPackPrgHelpers.EmitMultiplyByteByConstant(builder, RowLocalY, lastWidth);
        builder.Label(crossed);
        builder.TransferAToY();
        builder.CallSubroutine(place);
        builder.JumpAbsolute(cell);
        builder.Label(odd);
        builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.OrAbsolute(Wp.SubcellIndexLow);
        builder.TransferAToX();
        builder.JumpAbsolute(rightColumn);

        // The row is read: a cell with one of the flags marks its bit or ends the read.
        builder.Label(rowRead);
        builder.LoadAAbsolute(Wp.ResultCollision);
        builder.BranchRelative(0xF0, rowMissed); // BEQ
        if (entries.ChoosesAtRunTime)
        {
            builder.LoadAAbsolute(Wp.WorkLow);
            builder.BranchRelative(0xF0, mark); // BEQ: the rows of Scene.TouchTiles
        }

        if (entries.EndsAtHit)
        {
            builder.SetCarry();
            builder.BranchRelative(0xB0, hit); // BCS: always
        }

        builder.Label(mark);
        if (entries.MarksRows)
        {
            builder.LoadAAbsolute(Wp.ResultTile);
            builder.OrAbsolute(Wp.ResultMetadata);
            builder.StoreAAbsolute(Wp.ResultTile);
        }

        // The next row, its first cell placed from this one's once the walk has placed one: the same metatile's other
        // subcell row, else the metatile below, else the chunk below, which the coordinates place.
        builder.Label(rowMissed);
        if (entries.MarksRows)
        {
            builder.ShiftLeftAbsolute(Wp.ResultMetadata);
        }

        builder.IncrementAbsolute(Query.HardwareYLow);
        builder.BranchRelative(0xD0, sameRowHigh);
        builder.IncrementAbsolute(Query.HardwareYHigh);
        builder.Label(sameRowHigh);
        builder.DecrementAbsolute(Wp.MathCountHigh);
        builder.BranchRelative(0xF0, done); // BEQ
        builder.LoadAAbsolute(Wp.PlaneKind);
        builder.BranchRelative(0xF0, nextRow); // BEQ: none placed yet
        builder.LoadAAbsolute(RowSub);
        builder.XorImmediate(2);
        builder.StoreAAbsolute(RowSub);
        builder.AndImmediate(2);
        builder.BranchRelative(0xD0, nextRow); // BNE: the same metatile's other subcell row
        builder.IncrementAbsolute(RowLocalY);
        builder.LoadAAbsolute(RowLocalY);
        builder.CompareImmediate(8);
        builder.BranchRelative(0xF0, chunkRow); // BEQ: the chunk below
        builder.LoadAAbsolute(RowCell);
        builder.ClearCarry();
        builder.AddAbsolute(RowWidth);
        builder.StoreAAbsolute(RowCell);
        builder.Label(nextRow);
        builder.JumpAbsolute(row);
        builder.Label(chunkRow);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Wp.PlaneKind);
        builder.JumpAbsolute(row);

        // The caller's bank again, with the carry the read answers.
        builder.Label(done);
        builder.ClearCarry();
        builder.Label(hit);
        builder.PushStatus();
        builder.LoadAAbsolute(Wp.WorkHigh);
        builder.CompareAbsolute(NesLoweringMemory.Banking.Mmc3R6Shadow);
        builder.BranchRelative(0xF0, restored); // BEQ
        builder.CallSubroutine(hardware.Mmc3SelectR6Label);
        builder.Label(restored);
        builder.PullStatus();
        builder.LoadAAbsolute(Wp.ResultTile);
        builder.Return();

        // ChunkIndexLow = a chunk: PointerLow = its collision plane's address, its bank selected only when another is,
        // and PlacedChunk = it. Keeps Y.
        builder.Label(place);
        builder.LoadXAbsolute(Wp.ChunkIndexLow);
        builder.StoreXAbsolute(PlacedChunk);
        builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.FastCollisionAddressLowLabel);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.FastCollisionAddressHighLabel);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.FastCollisionSegmentLabel);
        builder.TransferAToX();
        builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.R6BankTableLabel);
        builder.CompareAbsolute(NesLoweringMemory.Banking.Mmc3R6Shadow);
        builder.BranchRelative(0xF0, bankReady); // BEQ
        builder.JumpAbsolute(hardware.Mmc3SelectR6Label);
        builder.Label(bankReady);
        builder.Return();

        // A = a cell's profile byte: with a flag looked for, the row has one, in the rows of a walk the cell's column, its
        // place from the first the row reads, is kept if it is the first (NesCellRowsEntries.EmitFirstColumn), and the
        // row ends there; else `missed`, which follows.
        void EmitCellFlags(string missed)
        {
            builder.And(Wp.MathValueHigh);
            builder.BranchRelative(0xF0, missed); // BEQ
            builder.StoreAAbsolute(Wp.ResultCollision);
            if (entries.MarksRows)
            {
                builder.LoadAAbsolute(Wp.MathCountLow);
                builder.SetCarry();
                builder.SubtractAbsolute(Wp.ValidWidth);
                NesCellRowsEntries.EmitFirstColumn(builder, RowsFirstColumn);
            }

            builder.JumpAbsolute(rowRead);
        }
    }

    private void EmitStandardCollisionLookup(
        INesCodeBuilder builder,
        NesWorldPackRuntimePlan plan,
        string coordinates)
    {
        var descriptor = plan.Pack.Descriptor;
        var collisionContinue = builder.CreateLabel("worldpack_collision_lookup_continue");
        var malformed = builder.CreateLabel("worldpack_standard_collision_malformed");

        builder.CallSubroutine(coordinates);
        builder.CompareImmediate((byte)WorldPackRuntimeResult.Success);
        builder.BranchRelative(0xF0, collisionContinue);
        builder.Return();
        builder.Label(collisionContinue);
        var collisionRawValidated = builder.CreateLabel("worldpack_collision_raw_validated");
        builder.CallSubroutine(NesWorldPackRuntimeEmitter.WorldPackValidateLabel);
        builder.CompareImmediate((byte)WorldPackRuntimeResult.Success);
        builder.JumpIf(0xF0, collisionRawValidated);
        builder.Return();
        builder.Label(collisionRawValidated);
        new NesWorldPackPrgHelpers(worldPack).EmitLoadChunkTableValue(builder, NesWorldPackRuntimeEmitter.CollisionPlaneOffset0Label, Wp.SourceOffset0);
        new NesWorldPackPrgHelpers(worldPack).EmitLoadChunkTableValue(builder, NesWorldPackRuntimeEmitter.CollisionPlaneOffset1Label, Wp.SourceOffset1);
        new NesWorldPackPrgHelpers(worldPack).EmitLoadChunkTableValue(builder, NesWorldPackRuntimeEmitter.CollisionPlaneOffset2Label, Wp.SourceOffset2);
        new NesWorldPackPrgHelpers(worldPack).EmitLoadChunkTableValue(builder, NesWorldPackRuntimeEmitter.CollisionPlaneOffset3Label, Wp.SourceOffset3);
        builder.LoadAAbsolute(Wp.CellIndex);
        if (descriptor.CollisionIdBytes == 2)
        {
            builder.ShiftLeftA();
        }

        builder.StoreAAbsolute(Wp.MathResultLow);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Wp.MathResultHigh);
        builder.ClearCarry();
        builder.LoadAAbsolute(Wp.SourceOffset0);
        builder.AddAbsolute(Wp.MathResultLow);
        builder.StoreAAbsolute(Wp.SourceOffset0);
        builder.LoadAAbsolute(Wp.SourceOffset1);
        builder.AddAbsolute(Wp.MathResultHigh);
        builder.StoreAAbsolute(Wp.SourceOffset1);
        builder.LoadAAbsolute(Wp.SourceOffset2);
        builder.AddImmediate(0);
        builder.StoreAAbsolute(Wp.SourceOffset2);
        builder.LoadAAbsolute(Wp.SourceOffset3);
        builder.AddImmediate(0);
        builder.StoreAAbsolute(Wp.SourceOffset3);
        builder.CallSubroutine(NesWorldPackRuntimeEmitter.ReadAdvanceLabel);
        builder.JumpIf(0xB0, malformed);
        builder.StoreAAbsolute(Wp.IdLow);
        if (descriptor.CollisionIdBytes == 2)
        {
            builder.CallSubroutine(NesWorldPackRuntimeEmitter.ReadAdvanceLabel);
            builder.JumpIf(0xB0, malformed);
            builder.StoreAAbsolute(Wp.IdHigh);
        }
        else
        {
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(Wp.IdHigh);
        }

        new NesWorldPackPrgHelpers(worldPack).EmitExpansionOffset(builder, descriptor.CollisionProfilesOffset, WorldPackRuntimeGeometry.MetatileCellsOf(descriptor), stride: 1);
        builder.CallSubroutine(NesWorldPackRuntimeEmitter.ReadAdvanceLabel);
        builder.JumpIf(0xB0, malformed);
        builder.StoreAAbsolute(Wp.ResultCollision);
        builder.LoadAImmediate((byte)WorldPackRuntimeResult.Success);
        builder.Return();

        builder.Label(malformed);
        builder.LoadAImmediate((byte)WorldPackRuntimeResult.Malformed);
        builder.Return();
    }

    private void EmitFastCollisionLookup(
        INesCodeBuilder builder,
        INesHardwarePrimitives hardware,
        NesWorldPackRuntimePlan plan,
        NesR6PagedPlacement? placement,
        string coordinates,
        bool optimizeBankedRawAccess)
    {
        var descriptor = plan.Pack.Descriptor;
        var useDirectRawRead = placement is not null && NesWorldPackRuntimeEmitter.SupportsDirectRawCollisionRead(plan);
        var useRawCaches = optimizeBankedRawAccess && useDirectRawRead;
        var rawSubcellCacheMiss = builder.CreateLabel("worldpack_fast_collision_raw_subcell_cache_miss");
        var rawMetatileCacheMiss = builder.CreateLabel("worldpack_fast_collision_raw_metatile_cache_miss");
        var rawMetatileLoaded = builder.CreateLabel("worldpack_fast_collision_raw_metatile_loaded");
        var coordinateReady = builder.CreateLabel("worldpack_fast_collision_coordinate_ready");
        var rawValidated = builder.CreateLabel("worldpack_fast_collision_raw_validated");
        var idReady = builder.CreateLabel("worldpack_fast_collision_id_ready");
        var cellMiss = builder.CreateLabel("worldpack_fast_collision_cell_miss");
        var malformed = builder.CreateLabel("worldpack_fast_collision_malformed");

        if (useRawCaches)
        {
            EmitBankedRawCollisionSubcellCacheLookup(builder, plan, rawSubcellCacheMiss);
            builder.Label(rawSubcellCacheMiss);
        }

        if (!useRawCaches)
        {
            builder.LoadAAbsolute(Query.HardwareYHigh);
            builder.BranchRelative(0xD0, cellMiss);
            builder.LoadAAbsolute(Query.HardwareYLow);
            builder.ClearCarry();
            builder.AddImmediate(1);
            builder.CompareAbsolute(Wp.CollisionCellYTag);
            builder.BranchRelative(0xD0, cellMiss);
            builder.LoadAAbsolute(Query.HardwareXLow);
            builder.CompareAbsolute(Wp.CollisionCellXLow);
            builder.BranchRelative(0xD0, cellMiss);
            builder.LoadAAbsolute(Query.HardwareXHigh);
            builder.CompareAbsolute(Wp.CollisionCellXHigh);
            builder.BranchRelative(0xD0, cellMiss);
            builder.LoadAAbsolute(Wp.CollisionCellResult);
            builder.StoreAAbsolute(Wp.ResultCollision);
            builder.LoadAImmediate((byte)WorldPackRuntimeResult.Success);
            builder.Return();
        }

        builder.Label(cellMiss);
        builder.CallSubroutine(coordinates);
        builder.CompareImmediate((byte)WorldPackRuntimeResult.Success);
        builder.JumpIf(0xF0, coordinateReady);
        builder.Return();
        builder.Label(coordinateReady);

        if (useRawCaches)
        {
            // Startup has normally validated the immutable pack already. Preserve lazy
            // validation and malformed-state behavior, but keep the hot cached-RAW miss
            // path from paying for a subroutine round trip on every queried subcell.
            builder.LoadAAbsolute(Wp.ValidationState);
            builder.CompareImmediate(1);
            builder.JumpIf(0xF0, rawValidated);
        }
        builder.CallSubroutine(NesWorldPackRuntimeEmitter.WorldPackValidateLabel);
        builder.CompareImmediate((byte)WorldPackRuntimeResult.Success);
        builder.JumpIf(0xF0, rawValidated);
        builder.Return();
        builder.Label(rawValidated);
        if (useDirectRawRead)
        {
            if (useRawCaches)
            {
                EmitBankedRawCollisionMetatileCacheLookup(
                    builder,
                    plan,
                    rawMetatileCacheMiss,
                    idReady);
                builder.Label(rawMetatileCacheMiss);
                EmitDirectRawCollisionRead(builder, hardware, rawMetatileLoaded);
                builder.Label(rawMetatileLoaded);
                EmitBankedRawCollisionMetatileCacheStore(builder, plan);
                builder.JumpAbsolute(idReady);
            }
            else
            {
                EmitDirectRawCollisionRead(builder, hardware, idReady);
            }
        }
        else
        {
            builder.LoadAImmediate(1);
            builder.StoreAAbsolute(Wp.PlaneKind);
            builder.CallSubroutine(NesWorldPackRuntimeEmitter.FastLoadPlaneDescriptorLabel);
            NesWorldPackPrgHelpers.CopyAbsolute(builder, Wp.PlaneOffset0, Wp.SourceOffset0, count: 4);
            builder.LoadAAbsolute(Wp.CellIndex);
            builder.StoreAAbsolute(Wp.MathResultLow);
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(Wp.MathResultHigh);
            builder.ClearCarry();
            builder.LoadAAbsolute(Wp.SourceOffset0);
            builder.AddAbsolute(Wp.MathResultLow);
            builder.StoreAAbsolute(Wp.SourceOffset0);
            builder.LoadAAbsolute(Wp.SourceOffset1);
            builder.AddAbsolute(Wp.MathResultHigh);
            builder.StoreAAbsolute(Wp.SourceOffset1);
            builder.LoadAAbsolute(Wp.SourceOffset2);
            builder.AddImmediate(0);
            builder.StoreAAbsolute(Wp.SourceOffset2);
            builder.LoadAAbsolute(Wp.SourceOffset3);
            builder.AddImmediate(0);
            builder.StoreAAbsolute(Wp.SourceOffset3);
            builder.CallSubroutine(NesWorldPackRuntimeEmitter.ReadAdvanceLabel);
            builder.JumpIf(0xB0, malformed);
        }

        builder.Label(idReady);
        builder.CompareImmediate(descriptor.CollisionProfileCount);
        builder.JumpIf(0xB0, malformed);
        builder.StoreAAbsolute(Wp.IdLow);
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.ClearCarry();
        builder.AddAbsolute(Wp.SubcellIndexLow);
        builder.TransferAToX();
        builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.CollisionProfilesLabel);
        builder.StoreAAbsolute(Wp.ResultCollision);
        if (useRawCaches)
        {
            EmitBankedRawCollisionSubcellCacheStore(builder, plan);
        }
        else
        {
            builder.StoreAAbsolute(Wp.CollisionCellResult);
            builder.LoadAAbsolute(Query.HardwareXLow);
            builder.StoreAAbsolute(Wp.CollisionCellXLow);
            builder.LoadAAbsolute(Query.HardwareXHigh);
            builder.StoreAAbsolute(Wp.CollisionCellXHigh);
            builder.LoadAAbsolute(Query.HardwareYLow);
            builder.ClearCarry();
            builder.AddImmediate(1);
            builder.StoreAAbsolute(Wp.CollisionCellYTag);
        }
        builder.LoadAImmediate((byte)WorldPackRuntimeResult.Success);
        builder.Return();

        builder.Label(malformed);
        builder.LoadAImmediate((byte)WorldPackRuntimeResult.Malformed);
        builder.Return();
    }

    private void EmitDirectRawCollisionRead(INesCodeBuilder builder, INesHardwarePrimitives hardware, string idReady)
    {
        var bankReady = builder.CreateLabel("worldpack_fast_collision_bank_ready");
        var bankRestored = builder.CreateLabel("worldpack_fast_collision_bank_restored");

        builder.LoadAAbsolute(Wp.ChunkIndexLow);
        builder.TransferAToX();
        builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.FastCollisionSegmentLabel);
        builder.TransferAToX();
        builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.R6BankTableLabel);
        builder.StoreAAbsolute(Wp.Codec);
        builder.LoadAAbsolute(NesLoweringMemory.Banking.Mmc3R6Shadow);
        builder.CompareAbsolute(Wp.Codec);
        builder.JumpIf(0xF0, bankReady);
        builder.PushA();
        builder.LoadAAbsolute(Wp.Codec);
        hardware.EmitMmc3SelectR6FromA();
        builder.LoadAImmediate(1);
        builder.StoreAAbsolute(Wp.PlaneKind);
        var addressReady = builder.CreateLabel("worldpack_fast_collision_address_ready");
        builder.JumpAbsolute(addressReady);
        builder.Label(bankReady);
        builder.LoadAImmediate(0);
        builder.StoreAAbsolute(Wp.PlaneKind);
        builder.Label(addressReady);

        builder.LoadAAbsolute(Wp.ChunkIndexLow);
        builder.TransferAToX();
        builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.FastCollisionAddressLowLabel);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.IndexScratch);
        builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.FastCollisionAddressHighLabel);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.LoadYAbsolute(Wp.CellIndex);
        builder.LoadAIndirectY(NesLoweringMemory.Runtime.IndexScratch);
        builder.StoreAAbsolute(Wp.ReadValue);

        builder.LoadAAbsolute(Wp.PlaneKind);
        builder.JumpIf(0xF0, bankRestored);
        builder.PullA();
        hardware.EmitMmc3SelectR6FromA();
        builder.Label(bankRestored);
        builder.LoadAAbsolute(Wp.ReadValue);
        builder.JumpAbsolute(idReady);
    }

    private void EmitBankedRawCollisionSubcellCacheLookup(
        INesCodeBuilder builder,
        NesWorldPackRuntimePlan plan,
        string miss)
    {
        var cache = BankedRawCollisionSubcellCache(plan);
        var indexedMiss = builder.CreateLabel("worldpack_fast_collision_raw_subcell_indexed_miss");
        builder.LoadAAbsolute(Query.HardwareYHigh);
        builder.JumpIf(0xD0, miss);
        EmitBankedRawCollisionSubcellCacheIndex(builder);
        builder.LoadAAbsoluteX(cache.Valid);
        builder.JumpIf(0xF0, indexedMiss);
        builder.LoadAAbsoluteX(cache.XLow);
        builder.CompareAbsolute(Query.HardwareXLow);
        builder.JumpIf(0xD0, indexedMiss);
        builder.LoadAAbsoluteX(cache.XHigh);
        builder.CompareAbsolute(Query.HardwareXHigh);
        builder.JumpIf(0xD0, indexedMiss);
        builder.LoadAAbsoluteX(cache.YLow);
        builder.CompareAbsolute(Query.HardwareYLow);
        builder.JumpIf(0xD0, indexedMiss);
        builder.LoadAAbsoluteX(cache.Result);
        builder.StoreAAbsolute(Wp.ResultCollision);
        builder.LoadAImmediate((byte)WorldPackRuntimeResult.Success);
        builder.Return();
        builder.Label(indexedMiss);
        builder.StoreXAbsolute(Wp.CollisionCellXLow);
        builder.JumpAbsolute(miss);
    }

    private void EmitBankedRawCollisionSubcellCacheStore(
        INesCodeBuilder builder,
        NesWorldPackRuntimePlan plan)
    {
        var cache = BankedRawCollisionSubcellCache(plan);
        builder.LoadXAbsolute(Wp.CollisionCellXLow);
        builder.StoreAAbsoluteX(cache.Result);
        builder.LoadAAbsolute(Query.HardwareXLow);
        builder.StoreAAbsoluteX(cache.XLow);
        builder.LoadAAbsolute(Query.HardwareXHigh);
        builder.StoreAAbsoluteX(cache.XHigh);
        builder.LoadAAbsolute(Query.HardwareYLow);
        builder.StoreAAbsoluteX(cache.YLow);
        builder.LoadAImmediate(1);
        builder.StoreAAbsoluteX(cache.Valid);
        builder.LoadAAbsolute(Wp.ResultCollision);
    }

    private void EmitBankedRawCollisionSubcellCacheIndex(INesCodeBuilder builder)
    {
        // AABB probes cover adjacent columns and several rows. XOR aliases those
        // neighbours; retain a 4x4 neighbourhood in the existing sixteen entries.
        builder.LoadAAbsolute(Query.HardwareYLow);
        builder.AndImmediate(3);
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.StoreAAbsolute(Wp.MathResultLow);
        builder.LoadAAbsolute(Query.HardwareXLow);
        builder.AndImmediate(3);
        builder.OrAbsolute(Wp.MathResultLow);
        builder.TransferAToX();
    }

    private static BankedRawCollisionSubcellCacheLayout BankedRawCollisionSubcellCache(
        NesWorldPackRuntimePlan plan)
    {
        var start = BankedRawCollisionCacheStorageStart(plan);
        return new BankedRawCollisionSubcellCacheLayout(
            start,
            checked((ushort)(start + BankedRawCollisionSubcellCacheEntries)),
            checked((ushort)(start + BankedRawCollisionSubcellCacheEntries * 2)),
            checked((ushort)(start + BankedRawCollisionSubcellCacheEntries * 3)),
            checked((ushort)(start + BankedRawCollisionSubcellCacheEntries * 4)));
    }

    private static ushort BankedRawCollisionCacheStorageStart(NesWorldPackRuntimePlan plan)
    {
        var slot0 = plan.Layout.CollisionSlots[0];
        var slot1 = plan.Layout.CollisionSlots[1];
        var requiredBytes = BankedRawCollisionSubcellCacheEntries * 5
                            + BankedRawCollisionMetatileCacheEntries * 3;
        if (slot1.Start != slot0.Start + slot0.Length
            || slot0.Length + slot1.Length < requiredBytes)
        {
            throw new InternalCompilerError(
                $"NES banked raw collision caches require {requiredBytes} contiguous bytes; "
                + $"collision staging provides {slot0.Length + slot1.Length}.");
        }

        return slot0.Start;
    }

    private readonly record struct BankedRawCollisionSubcellCacheLayout(
        ushort Result,
        ushort XLow,
        ushort XHigh,
        ushort YLow,
        ushort Valid);

    private void EmitBankedRawCollisionMetatileCacheLookup(
        INesCodeBuilder builder,
        NesWorldPackRuntimePlan plan,
        string miss,
        string hit)
    {
        var cache = BankedRawCollisionMetatileCache(plan);
        EmitBankedRawCollisionMetatileCacheIndex(builder);
        builder.LoadAAbsoluteX(cache.IdTag);
        builder.JumpIf(0xF0, miss);
        builder.LoadAAbsoluteX(cache.Chunk);
        builder.CompareAbsolute(Wp.ChunkIndexLow);
        builder.JumpIf(0xD0, miss);
        builder.LoadAAbsoluteX(cache.Cell);
        builder.CompareAbsolute(Wp.CellIndex);
        builder.JumpIf(0xD0, miss);
        builder.LoadAAbsoluteX(cache.IdTag);
        builder.SetCarry();
        builder.SubtractImmediate(1);
        builder.JumpAbsolute(hit);
    }

    private void EmitBankedRawCollisionMetatileCacheStore(
        INesCodeBuilder builder,
        NesWorldPackRuntimePlan plan)
    {
        var cache = BankedRawCollisionMetatileCache(plan);
        builder.StoreAAbsolute(Wp.ReadValue);
        EmitBankedRawCollisionMetatileCacheIndex(builder);
        builder.LoadAAbsolute(Wp.ChunkIndexLow);
        builder.StoreAAbsoluteX(cache.Chunk);
        builder.LoadAAbsolute(Wp.CellIndex);
        builder.StoreAAbsoluteX(cache.Cell);
        builder.LoadAAbsolute(Wp.ReadValue);
        builder.ClearCarry();
        builder.AddImmediate(1);
        builder.StoreAAbsoluteX(cache.IdTag);
        builder.LoadAAbsolute(Wp.ReadValue);
    }

    private void EmitBankedRawCollisionMetatileCacheIndex(INesCodeBuilder builder)
    {
        builder.LoadAAbsolute(Wp.CellIndex);
        builder.AndImmediate(BankedRawCollisionMetatileCacheEntries - 1);
        builder.TransferAToX();
    }

    private static BankedRawCollisionMetatileCacheLayout BankedRawCollisionMetatileCache(
        NesWorldPackRuntimePlan plan)
    {
        var start = checked((ushort)(
            BankedRawCollisionCacheStorageStart(plan)
            + BankedRawCollisionSubcellCacheEntries * 5));
        return new BankedRawCollisionMetatileCacheLayout(
            start,
            checked((ushort)(start + BankedRawCollisionMetatileCacheEntries)),
            checked((ushort)(start + BankedRawCollisionMetatileCacheEntries * 2)));
    }

    private readonly record struct BankedRawCollisionMetatileCacheLayout(
        ushort IdTag,
        ushort Chunk,
        ushort Cell);
}
