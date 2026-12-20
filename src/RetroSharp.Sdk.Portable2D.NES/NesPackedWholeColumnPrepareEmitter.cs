namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// The column prepare of a packed camera's static band (ADR 0015): one call stages a whole column.
/// The band holds the world's first <see cref="NesPackedColumnCommit.Length"/> rows, so the chunk
/// rows, the metatile rows and the attribute rows a column crosses are known while emitting. The
/// prepare walks the column down the raw visual planes, one chunk lookup and at most one bank select
/// per chunk row; it stages that chunk row's metatile ids and expands each to the column's subcells
/// of its metatile, gives the animated cells of a Tiled animation that rewrites tiles their current
/// frame (<see cref="Portable2DNesFrames.ColumnsTable"/>), and copies the attribute bytes. It checks
/// the pack once and the column against the world's width once, never a cell. It serves every
/// metatile shape and visual id width a raw pack has; the expansion takes the cheapest of three
/// reads the shape allows.
/// </summary>
internal enum NesPackedBlankColumns
{
    None,
    Always,
    ActiveScene,
}

/// <summary>
/// Split-half attribute block assembly on the main thread when a horizontally repeating packed scene's width is not
/// a multiple of 4 columns (#1563, #4035): each ring attribute block merges the left half (<c>$33</c>) of scene
/// column <c>s_L = (s - (target &amp; 3)) mod W</c> with the right half (<c>$CC</c>) of <c>s_R = (s_L + 2) mod W</c>.
/// </summary>
internal sealed record NesPackedWrappedAttributes(bool ActiveSceneOnly, int? ConstantWidth);

/// <summary>A column's one-call prepare, over the build's <see cref="Portable2DNesRam.PackedCameraBlock"/>.</summary>
internal sealed class NesPackedWholeColumnPrepareEmitter(Portable2DNesRam.PackedCameraBlock packed, Portable2DNesRam.WorldPackRam worldPack)
{
    private Portable2DNesRam.PackedCameraBlock Packed => packed;

    private Portable2DNesRam.WorldPackBlock Wp => worldPack.State.Required();

    private Portable2DNesRam.WorldPackTablesBlock Tables => worldPack.Tables.Required();

    // A raw chunk row is eight metatile rows of the chunk's width.
    internal const string WrappedBlockHalvesLabel = "nes_packed_wrapped_block_halves";
    internal ushort WrappedLeftColumnLow => MetatileColumnLow;
    internal ushort WrappedLeftColumnHigh => MetatileColumnHigh;
    internal ushort WrappedRightColumnLow => ChunkIndexLow;
    internal ushort WrappedRightColumnHigh => ChunkIndexHigh;

    private const int ChunkMetatiles = WorldPackDescriptor.V1ChunkWidth;

    // The prepare works in the WorldPack reader's scratch (Portable2DNesRam.WorldPackBlock),
    // free while it runs on the main thread; these name the role each byte plays here.
    private ushort SubcellByte => Wp.MathResultLow;
    private ushort SlotOffset => Wp.MathCountLow;
    private ushort EntryBank => Wp.MathValueLow;
    private ushort WrappedLeftHalfFlag => Wp.MathValueHigh;
    private ushort MetatileColumnLow => Wp.ChunkXLow;
    private ushort MetatileColumnHigh => Wp.ChunkXHigh;
    private ushort ChunkColumnLow => Wp.ChunkXLow;
    private ushort ChunkColumnHigh => Wp.ChunkXHigh;
    private ushort LocalColumn => Wp.LocalX;
    private ushort ChunkIndexLow => Wp.MetatileXLow;
    private ushort ChunkIndexHigh => Wp.MetatileXHigh;
    private ushort PlaneLow => Wp.TempIdLow;
    private ushort PlaneHigh => Wp.TempIdHigh;
    private ushort ExpansionLow => Wp.MetatileYLow;
    private ushort ExpansionHigh => Wp.MetatileYHigh;
    private ushort MultiplicandLow => Wp.IdLow;
    private ushort MultiplicandHigh => Wp.IdHigh;
    private ushort AttributeBlockHigh => Wp.WorkHigh;
    private ushort AnimatedListEnd => Wp.WorkLow;
    private ushort AnimatedCellCursor => Wp.WorkHigh;
    private static byte PlanePointer => NesLoweringMemory.Runtime.IndexScratch;
    private static byte PlanePointerHigh => NesLoweringMemory.Runtime.ExpressionScratch;
    // The second pointer, at an animated cell's frame tiles while the first walks its list.
    private static byte FramePointer => NesLoweringMemory.Runtime.TransferLow;
    private static byte FramePointerHigh => NesLoweringMemory.Runtime.TransferHigh;

    // A chunk row's ids, at most eight of two bytes, over the lookup's source and directory offsets.
    private ushort IdBuffer => Wp.SourceOffset0;
    private const int IdBufferBytes = Portable2DNesRam.WorldPackBlock.IdBufferBytes;

    /// <summary>
    /// Stages the column at <c>CommitWorldEdge</c> into the selected edge slot. The slot is already
    /// claimed and the selected slot is in <c>SelectedSlot</c>. Jumps to <paramref name="success"/>
    /// with the tiles and attributes staged and R6 back on the bank it entered with, or to
    /// <paramref name="failed"/> with the result in A. With <paramref name="stagesBlankColumns"/>, a column outside
    /// the packed scenes stages blank while the active scene shows once (#3540).
    /// </summary>
    internal void Emit(
        INesCodeBuilder builder,
        INesHardwarePrimitives hardware,
        NesWorldPackRuntimePlan plan,
        NesPackedColumnCommit columnCommit,
        NesPackedBlankColumns blankColumns,
        Portable2DNesRam.WorldActivationBlock? activation,
        string attributesLabelPrefix,
        string failed,
        string success,
        bool emitsColumnAnimationTables = false,
        NesPackedWrappedAttributes? wrappedAttributes = null,
        bool usesSeparateTables = false,
        bool hasStraddlingVisualPlanes = false)
    {
        var column = new ColumnShape(plan, columnCommit, emitsColumnAnimationTables);
        var slot0 = plan.Layout.EdgeSlots[0].Start;
        var slotStride = checked((byte)(plan.Layout.EdgeSlots[1].Start - slot0));
        var outOfWorld = builder.CreateLabel("nes_packed_whole_column_out_of_world");
        var packValid = builder.CreateLabel("nes_packed_whole_column_pack_valid");
        var chunkAddress = column.WideChunkIndex ? builder.CreateLabel("nes_packed_whole_column_chunk_address") : null;

        builder.Label(NesPackedCameraRuntimeEmitter.PrepareWholeColumnLabel);

        // One pack check per column: a malformed pack fails the request and releases its slot.
        builder.CallSubroutine(NesWorldPackRuntimeEmitter.WorldPackValidateLabel);
        builder.CompareImmediate((byte)WorldPackRuntimeResult.Success);
        builder.JumpIf(0xF0, packValid);
        builder.JumpAbsolute(failed);
        builder.Label(packValid);
        if (usesSeparateTables)
        {
            builder.LoadAAbsolute(NesLoweringMemory.Banking.Mmc3R6Shadow);
            builder.StoreAAbsolute(EntryBank);
        }

        NesWorldPackPrgHelpers.EmitUnsigned16BoundsCheck(
            builder,
            Packed.CommitWorldEdgeLow,
            plan.Pack.Descriptor.HardwareWidth,
            outOfWorld);

        EmitColumnCoordinates(builder, column, slotStride);
        if (!usesSeparateTables)
        {
            builder.LoadAAbsolute(NesLoweringMemory.Banking.Mmc3R6Shadow);
            builder.StoreAAbsolute(EntryBank);
        }

        for (var chunkRow = 0; chunkRow < column.ChunkRows; chunkRow++)
        {
            EmitSelectChunk(builder, hardware, column, chunkRow, chunkAddress, hasStraddlingVisualPlanes);
            EmitStageChunkRow(builder, column, chunkRow);
            EmitExpandChunkRow(builder, column, chunkRow, slot0);
        }

        if (usesSeparateTables)
        {
            if (column.Animated || wrappedAttributes is not null)
            {
                EmitSelectR6IfChanged(builder, hardware, Tables.ActiveTablesBank, "nes_packed_whole_column_tables_bank_ready");
            }
        }
        else
        {
            EmitSelectR6IfChanged(builder, hardware, EntryBank, "nes_packed_whole_column_bank_restored");
        }

        if (column.Animated)
        {
            EmitAnimatedCells(builder, column, slot0);
        }

        var attributesLabel = builder.CreateLabel(attributesLabelPrefix);
        var directAttributesLabel = wrappedAttributes is not null
            ? builder.CreateLabel($"{attributesLabelPrefix}_direct")
            : attributesLabel;
        var finishAttributes = usesSeparateTables
            ? builder.CreateLabel("nes_packed_whole_column_finish_attributes")
            : success;
        builder.Label(attributesLabel);
        if (wrappedAttributes is { } wrapped)
        {
            EmitCopyWrappedAttributes(builder, plan, column, slot0, wrapped, activation, directAttributesLabel, finishAttributes, usesSeparateTables);
            builder.Label(directAttributesLabel);
        }

        if (usesSeparateTables)
        {
            // Also entered from EmitStageBlankColumn's partial-last-block path, where ActiveTablesBank is not mapped yet.
            EmitSelectR6IfChanged(builder, hardware, Tables.ActiveTablesBank, "nes_packed_whole_column_tables_bank_ready");
        }

        EmitCopyAttributes(builder, plan, column, slot0, usesSeparateTables);
        if (usesSeparateTables)
        {
            builder.Label(finishAttributes);
            EmitSelectR6IfChanged(builder, hardware, EntryBank, "nes_packed_whole_column_bank_restored");
        }

        builder.JumpAbsolute(success);

        // A column outside every packed scene stages blank unconditionally when every scene shows once, or while the
        // active scene shows once in a mixed program (#3540, #3902). Over a repeating active scene it stays a bounds
        // error: the pair's second column, which the fill does not check, stops there.
        if (blankColumns == NesPackedBlankColumns.Always)
        {
            builder.Label(outOfWorld);
            EmitStageBlankColumn(builder, plan, column, slot0, slotStride, directAttributesLabel, success);
        }
        else
        {
            var blank = blankColumns == NesPackedBlankColumns.ActiveScene ? builder.CreateLabel("nes_packed_blank_column") : null;
            if (blank is not null)
            {
                builder.Label(blank);
                EmitStageBlankColumn(builder, plan, column, slot0, slotStride, directAttributesLabel, success);
            }

            builder.Label(outOfWorld);
            if (blank is not null)
            {
                builder.BitAbsolute(activation.Required().ActiveShowsOnce);
                builder.BranchRelative(0x30, blank); // BMI
            }

            builder.LoadAImmediate((byte)WorldPackRuntimeResult.BoundsError);
            builder.JumpAbsolute(failed);
        }

        if (chunkAddress is not null)
        {
            EmitChunkAddressSubroutine(builder, plan, chunkAddress, hasStraddlingVisualPlanes);
        }

        if (wrappedAttributes is { } wrappedHalves)
        {
            EmitWrappedBlockHalvesSubroutine(builder, wrappedHalves, activation);
        }
    }

    private static void EmitSelectR6IfChanged(INesCodeBuilder builder, INesHardwarePrimitives hardware, ushort bankAddress, string labelPrefix)
    {
        builder.LoadAAbsolute(bankAddress);
        EmitSelectR6FromAIfChanged(builder, hardware, labelPrefix);
    }

    private static void EmitSelectR6FromAIfChanged(INesCodeBuilder builder, INesHardwarePrimitives hardware, string labelPrefix)
    {
        var ready = builder.CreateLabel(labelPrefix);
        builder.CompareAbsolute(NesLoweringMemory.Banking.Mmc3R6Shadow);
        builder.BranchRelative(0xF0, ready);
        hardware.EmitMmc3SelectR6FromA();
        builder.Label(ready);
    }

    // In multi-scene shared-R7 builds (#4572), straddling visual planes carry their relative offset ($0000-$03FF,
    // bit 7 clear) inside the active scene's ColumnPlaneCopies rather than a fixed Bank 1 address; normal R6
    // addresses stay in $8000-$9FFF (bit 7 set). Expects PlanePointerHigh just stored from ADC #$00 so N holds bit 7.
    private void EmitResolveRelativePlaneCopyPointer(INesCodeBuilder builder)
    {
        var directR6 = builder.CreateLabel("nes_packed_whole_column_direct_r6");
        builder.BranchRelative(0x30, directR6); // BMI: $80-$9F is already an R6 window address
        builder.LoadAZeroPage(PlanePointer);
        builder.ClearCarry();
        builder.AddAbsolute(Tables.ActiveColumnPlaneCopiesLow);
        builder.StoreAZeroPage(PlanePointer);
        builder.LoadAZeroPage(PlanePointerHigh);
        builder.AddAbsolute(Tables.ActiveColumnPlaneCopiesHigh);
        builder.StoreAZeroPage(PlanePointerHigh);
        builder.Label(directR6);
    }

    // How a staged id becomes its subcells: an index register over at most 256 bytes of expansions,
    // the page of a power-of-two expansion over more, or a 16-bit product for any other.
    private enum ExpansionRead
    {
        Indexed,
        Paged,
        Wide,
    }

    // What the emitter knows of the column: the band's length, the metatile shape, the visual id
    // width, and the world's chunk columns, last chunk width and metatile count.
    private sealed class ColumnShape
    {
        internal ColumnShape(NesWorldPackRuntimePlan plan, NesPackedColumnCommit columnCommit, bool emitsColumnAnimationTables)
        {
            var descriptor = plan.Pack.Descriptor;
            MetatileWidth = descriptor.MetatileWidth;
            MetatileHeight = descriptor.MetatileHeight;
            IdBytes = descriptor.VisualIdBytes;
            Length = columnCommit.Length;
            BandAttributeRows = columnCommit.AttributeCount;
            AttributeRows = BandAttributeRows;
            var worldRows = WorldPackRuntimeGeometry.SourceHeightOf(descriptor);
            MetatileRows = (Length + MetatileHeight - 1) / MetatileHeight;
            if (MetatileRows > worldRows
                || plan.Attributes.ColumnBytes.Length / plan.Attributes.Columns < BandAttributeRows)
            {
                throw new InternalCompilerError("Every NES scene the packed camera streams holds the camera's band, as camera_init requires.");
            }

            TileRows = Length;
            ChunkColumns = descriptor.ChunkColumns;
            LastChunkWidth = plan.Geometry.LastChunkWidth;
            VisualMetatiles = descriptor.VisualMetatileCount;
            WideChunkIndex = plan.Pack.Chunks.Count > 256;
            ExpansionBytes = MetatileWidth * MetatileHeight * descriptor.TargetCellStride;
            Read = IdBytes == 1 && VisualMetatiles * ExpansionBytes <= 256
                ? ExpansionRead.Indexed
                : IdBytes == 1 && int.IsPow2(ExpansionBytes) && ExpansionBytes <= 256
                    ? ExpansionRead.Paged
                    : ExpansionRead.Wide;
            Animated = emitsColumnAnimationTables;
        }

        internal int MetatileWidth { get; }

        internal int MetatileHeight { get; }

        internal int IdBytes { get; }

        internal int Length { get; }

        // The column table's rows the band crosses, at most the world's own.
        internal int AttributeRows { get; }

        internal int BandAttributeRows { get; }

        // The band's rows the world holds.
        internal int TileRows { get; }

        internal int MetatileRows { get; }

        internal int ChunkRows => (MetatileRows + ChunkMetatiles - 1) / ChunkMetatiles;

        internal int ChunkColumns { get; }

        internal int LastChunkWidth { get; }

        internal int VisualMetatiles { get; }

        // Whether a chunk's index can pass 255, so the address tables take a pointer, not X.
        internal bool WideChunkIndex { get; }

        // The bytes of one metatile's expansion: its subcells, tile then palette metadata each.
        internal int ExpansionBytes { get; }

        // The expansion bytes from one subcell row of a metatile to the next.
        internal int SubcellRowBytes => 2 * MetatileWidth;

        internal ExpansionRead Read { get; }

        // Whether a world has animated cells whose tiles the prepare stamps.
        internal bool Animated { get; }

        // Whether the last chunk column's rows may be another width apart than the others'.
        internal bool NarrowLastChunkColumn => LastChunkWidth != ChunkMetatiles;
    }

    // The column's subcell byte in its metatile's expansion row, its metatile column inside its
    // chunk times the id width, its 16-bit chunk column, and the selected slot's offset from slot 0.
    private void EmitColumnCoordinates(INesCodeBuilder builder, ColumnShape column, byte slotStride)
    {
        builder.LoadAAbsolute(Packed.CommitWorldEdgeLow);
        builder.StoreAAbsolute(MetatileColumnLow);
        builder.LoadAAbsolute(Packed.CommitWorldEdgeHigh);
        builder.StoreAAbsolute(MetatileColumnHigh);
        var width = column.MetatileWidth;
        if (int.IsPow2(width))
        {
            if (width > 1)
            {
                builder.LoadAAbsolute(Packed.CommitWorldEdgeLow);
                builder.AndImmediate(width - 1);
                builder.ShiftLeftA();
                builder.StoreAAbsolute(SubcellByte);
                EmitShiftRight16(builder, MetatileColumnLow, int.Log2(width));
            }
        }
        else
        {
            EmitDivideColumnByMetatileWidth(builder, width);
        }

        builder.LoadAAbsolute(MetatileColumnLow);
        builder.AndImmediate(ChunkMetatiles - 1);
        if (column.IdBytes == 2)
        {
            builder.ShiftLeftA();
        }

        builder.StoreAAbsolute(LocalColumn);
        EmitShiftRight16(builder, MetatileColumnLow, int.Log2(ChunkMetatiles));

        var slotReady = builder.CreateLabel("nes_packed_whole_column_slot_ready");
        builder.LoadXImmediate(0);
        builder.LoadAAbsolute(Packed.SelectedSlot);
        builder.BranchRelative(0xF0, slotReady);
        builder.LoadXImmediate(slotStride);
        builder.Label(slotReady);
        builder.StoreXAbsolute(SlotOffset);
    }

    // A blank column is the backdrop: tile 0 on each of the band's rows and attribute bytes 0, as the activation leaves
    // the columns past a narrow scene.
    private void EmitStageBlankColumn(
        INesCodeBuilder builder,
        NesWorldPackRuntimePlan plan,
        ColumnShape column,
        ushort slot0,
        byte slotStride,
        string attributesLabel,
        string success)
    {
        var slot1 = builder.CreateLabel("nes_packed_blank_column_slot_1");
        var width = plan.Pack.Descriptor.HardwareWidth;
        var preservesLastPartialBlock = width % NesPackedCameraRuntime.AttributeBlockColumns != 0;
        var cleared = preservesLastPartialBlock ? builder.CreateLabel("nes_packed_blank_column_cleared") : success;

        // Y counts down the slot's bytes from its last attribute to its first tile; those between the band and the
        // attributes are unread.
        builder.LoadAImmediate(0);
        builder.LoadYImmediate((byte)checked((sbyte)(NesPackedCameraRuntime.AttributeStagingOffset + column.AttributeRows - 1)));
        builder.LoadXAbsolute(Packed.SelectedSlot);
        builder.BranchRelative(0xD0, slot1); // BNE
        EmitClear(slot0);
        builder.Label(slot1);
        EmitClear(checked((ushort)(slot0 + slotStride)));

        if (preservesLastPartialBlock)
        {
            // Blank columns right after an odd-width scene share the last partial 4-column attribute block with the
            // scene's final visible columns: keep that block's attributes instead of wiping them to palette 0 (#1563, #3902).
            var storeOffset = builder.CreateLabel("nes_packed_blank_column_attr_slot");
            builder.Label(cleared);
            builder.LoadAAbsolute(Packed.CommitWorldEdgeHigh);
            builder.CompareImmediate((width >> 8) & 0xFF);
            builder.JumpIf(0xD0, success);
            builder.LoadAAbsolute(Packed.CommitWorldEdgeLow);
            builder.AndImmediate(0xFC);
            builder.CompareImmediate(width & 0xFC);
            builder.JumpIf(0xD0, success);
            builder.LoadAImmediate(0);
            builder.LoadXAbsolute(Packed.SelectedSlot);
            builder.BranchRelative(0xF0, storeOffset); // BEQ slot 0
            builder.LoadAImmediate(slotStride);
            builder.Label(storeOffset);
            builder.StoreAAbsolute(SlotOffset);
            builder.JumpAbsolute(attributesLabel);
        }

        void EmitClear(ushort start)
        {
            var clear = builder.CreateLabel("nes_packed_blank_column_clear");
            builder.Label(clear);
            builder.StoreAAbsoluteY(start);
            builder.DecrementY();
            builder.BranchRelative(0x10, clear); // BPL
            builder.JumpAbsolute(cleared);
        }
    }

    private static void EmitShiftRight16(INesCodeBuilder builder, ushort low, int shifts)
    {
        for (var shift = 0; shift < shifts; shift++)
        {
            builder.ShiftRightAbsolute(checked((ushort)(low + 1)));
            builder.RotateRightAbsolute(low);
        }
    }

    // The metatile column and the subcell of a metatile width that is not a power of two: sixteen
    // steps of restoring division leave the quotient in the metatile column and the remainder in A.
    // A remainder that passes 255 before its subtraction carries out of A, and the subtraction with
    // that carry set still leaves the right remainder below the width.
    private void EmitDivideColumnByMetatileWidth(INesCodeBuilder builder, int width)
    {
        var step = builder.CreateLabel("nes_packed_whole_column_divide_step");
        var subtract = builder.CreateLabel("nes_packed_whole_column_divide_subtract");
        var next = builder.CreateLabel("nes_packed_whole_column_divide_next");
        builder.LoadAImmediate(0);
        builder.LoadXImmediate(16);
        builder.Label(step);
        builder.ShiftLeftAbsolute(MetatileColumnLow); // quotient low
        builder.RotateLeftAbsolute(MetatileColumnHigh); // quotient high
        builder.RotateLeftA();
        builder.BranchRelative(0xB0, subtract);
        builder.CompareImmediate(width);
        builder.BranchRelative(0x90, next);
        builder.Label(subtract);
        builder.SetCarry();
        builder.SubtractImmediate(width);
        builder.IncrementAbsolute(MetatileColumnLow);
        builder.Label(next);
        builder.DecrementX();
        builder.BranchRelative(0xD0, step);
        builder.ShiftLeftA();
        builder.StoreAAbsolute(SubcellByte);
    }

    // The chunk of this chunk row: its plane's address plus the column's offset in the plane pointer,
    // and its bank in R6 unless R6 holds it already.
    private void EmitSelectChunk(INesCodeBuilder builder, INesHardwarePrimitives hardware, ColumnShape column, int chunkRow, string? chunkAddress, bool hasStraddlingVisualPlanes)
    {
        if (chunkAddress is not null)
        {
            var offset = chunkRow * column.ChunkColumns;
            builder.LoadAAbsolute(ChunkColumnLow);
            builder.ClearCarry();
            builder.AddImmediate(offset & 0xFF);
            builder.StoreAAbsolute(ChunkIndexLow);
            builder.LoadAAbsolute(ChunkColumnHigh);
            builder.AddImmediate((offset >> 8) & 0xFF);
            builder.StoreAAbsolute(ChunkIndexHigh);
            builder.CallSubroutine(chunkAddress);
        }
        else
        {
            builder.LoadAAbsolute(ChunkColumnLow);
            if (chunkRow > 0)
            {
                builder.ClearCarry();
                builder.AddImmediate(checked((byte)(chunkRow * column.ChunkColumns)));
            }

            builder.TransferAToX();
            builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.FastVisualAddressLowLabel);
            builder.ClearCarry();
            builder.AddAbsolute(LocalColumn);
            builder.StoreAZeroPage(PlanePointer);
            builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.FastVisualAddressHighLabel);
            builder.AddImmediate(0);
            builder.StoreAZeroPage(PlanePointerHigh);
            if (hasStraddlingVisualPlanes)
            {
                EmitResolveRelativePlaneCopyPointer(builder);
            }

            builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.FastVisualSegmentLabel);
        }

        builder.TransferAToX();
        builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.R6BankTableLabel);
        EmitSelectR6FromAIfChanged(builder, hardware, "nes_packed_whole_column_bank_ready");
    }

    // The address tables of a world of more than 256 chunks, read through the plane pointer at the
    // chunk index: the plane's address plus the column's offset in the pointer, its segment in A.
    private void EmitChunkAddressSubroutine(INesCodeBuilder builder, NesWorldPackRuntimePlan plan, string label, bool hasStraddlingVisualPlanes)
    {
        var chunks = plan.Pack.Chunks.Count;
        builder.Label(label);
        builder.LoadAImmediateLabelLowByte(NesWorldPackRuntimeEmitter.FastVisualAddressLowLabel);
        builder.ClearCarry();
        builder.AddAbsolute(ChunkIndexLow);
        builder.StoreAZeroPage(PlanePointer);
        builder.LoadAImmediateLabelHighByte(NesWorldPackRuntimeEmitter.FastVisualAddressLowLabel);
        builder.AddAbsolute(ChunkIndexHigh);
        builder.StoreAZeroPage(PlanePointerHigh);
        builder.LoadYImmediate(0);
        builder.LoadAIndirectY(PlanePointer);
        builder.StoreAAbsolute(PlaneLow);
        EmitAdvancePlanePointer(builder, chunks);
        builder.LoadAIndirectY(PlanePointer);
        builder.StoreAAbsolute(PlaneHigh);
        EmitAdvancePlanePointer(builder, chunks);
        builder.LoadAIndirectY(PlanePointer);
        builder.PushA();
        builder.LoadAAbsolute(PlaneLow);
        builder.ClearCarry();
        builder.AddAbsolute(LocalColumn);
        builder.StoreAZeroPage(PlanePointer);
        builder.LoadAAbsolute(PlaneHigh);
        builder.AddImmediate(0);
        builder.StoreAZeroPage(PlanePointerHigh);
        if (hasStraddlingVisualPlanes)
        {
            EmitResolveRelativePlaneCopyPointer(builder);
        }

        builder.PullA();
        builder.Return();
    }

    private static void EmitAdvancePlanePointer(INesCodeBuilder builder, int bytes)
    {
        builder.LoadAZeroPage(PlanePointer);
        builder.ClearCarry();
        builder.AddImmediate(bytes & 0xFF);
        builder.StoreAZeroPage(PlanePointer);
        builder.LoadAZeroPage(PlanePointerHigh);
        builder.AddImmediate((bytes >> 8) & 0xFF);
        builder.StoreAZeroPage(PlanePointerHigh);
    }

    // The ids of this chunk row's metatile rows of the column into the id buffer. The last chunk
    // column's rows are its width apart.
    private void EmitStageChunkRow(INesCodeBuilder builder, ColumnShape column, int chunkRow)
    {
        var rows = Math.Min(ChunkMetatiles, column.MetatileRows - chunkRow * ChunkMetatiles);
        var rowBytes = ChunkMetatiles * column.IdBytes;
        if (!column.NarrowLastChunkColumn)
        {
            EmitStageIds(builder, column, rows, localRow => builder.LoadYImmediate(localRow * rowBytes));
            return;
        }

        var regular = builder.CreateLabel("nes_packed_whole_column_regular_rows");
        var staged = builder.CreateLabel("nes_packed_whole_column_rows_staged");
        var last = column.ChunkColumns - 1;
        builder.LoadAAbsolute(ChunkColumnLow);
        builder.CompareImmediate(last & 0xFF);
        builder.JumpIf(0xD0, regular);
        if (column.WideChunkIndex)
        {
            builder.LoadAAbsolute(ChunkColumnHigh);
            builder.CompareImmediate((last >> 8) & 0xFF);
            builder.JumpIf(0xD0, regular);
        }

        EmitStageIds(builder, column, rows, localRow => builder.LoadYImmediate(localRow * column.LastChunkWidth * column.IdBytes));
        builder.JumpAbsolute(staged);
        builder.Label(regular);
        EmitStageIds(builder, column, rows, localRow => builder.LoadYImmediate(localRow * rowBytes));
        builder.Label(staged);
    }

    // Each id read at the offset loadRowOffset puts in Y, low byte first.
    private void EmitStageIds(INesCodeBuilder builder, ColumnShape column, int rows, Action<int> loadRowOffset)
    {
        for (var localRow = 0; localRow < rows; localRow++)
        {
            loadRowOffset(localRow);
            for (var idByte = 0; idByte < column.IdBytes; idByte++)
            {
                if (idByte > 0)
                {
                    builder.IncrementY();
                }

                builder.LoadAIndirectY(PlanePointer);
                builder.StoreAAbsolute(BufferedId(localRow * column.IdBytes + idByte));
            }
        }
    }

    private ushort BufferedId(int index) =>
        index < IdBufferBytes
            ? checked((ushort)(IdBuffer + index))
            : throw new InternalCompilerError("A chunk row's ids fit the column prepare's id buffer.");

    // Each staged id of this chunk row becomes the column's subcells of its metatile, one per band
    // row it covers; a band that ends inside a metatile leaves out the subcell rows past its end.
    private void EmitExpandChunkRow(INesCodeBuilder builder, ColumnShape column, int chunkRow, ushort slot0)
    {
        var firstRow = chunkRow * ChunkMetatiles;
        var rows = Math.Min(ChunkMetatiles, column.MetatileRows - firstRow);
        switch (column.Read)
        {
            case ExpansionRead.Indexed:
                builder.LoadYAbsolute(SlotOffset);
                break;
            case ExpansionRead.Paged:
                builder.LoadXAbsolute(SlotOffset);
                builder.LoadAImmediateLabelLowByte(NesWorldPackRuntimeEmitter.TargetExpansionsLabel);
                builder.StoreAZeroPage(PlanePointer);
                break;
            default:
                builder.LoadXAbsolute(SlotOffset);
                break;
        }

        for (var localRow = 0; localRow < rows; localRow++)
        {
            var metatileRow = firstRow + localRow;
            var subcellRows = Enumerable.Range(0, column.MetatileHeight)
                .Where(subcellRow => metatileRow * column.MetatileHeight + subcellRow < column.Length)
                .ToArray();
            var id = BufferedId(localRow * column.IdBytes);
            switch (column.Read)
            {
                case ExpansionRead.Indexed:
                    EmitExpandIndexed(builder, column, id, metatileRow, subcellRows, slot0);
                    break;
                case ExpansionRead.Paged:
                    EmitExpandPaged(builder, column, id, metatileRow, subcellRows, slot0);
                    break;
                default:
                    EmitExpandWide(builder, column, id, metatileRow, subcellRows, slot0);
                    break;
            }
        }
    }

    private static ushort SlotByte(ushort slot0, ColumnShape column, int metatileRow, int subcellRow) =>
        checked((ushort)(slot0 + metatileRow * column.MetatileHeight + subcellRow));

    // X is the id's expansion plus the column's subcell; Y holds the slot offset.
    private void EmitExpandIndexed(
        INesCodeBuilder builder,
        ColumnShape column,
        ushort id,
        int metatileRow,
        int[] subcellRows,
        ushort slot0)
    {
        builder.LoadAAbsolute(id);
        if (int.IsPow2(column.ExpansionBytes))
        {
            for (var shift = 0; shift < int.Log2(column.ExpansionBytes); shift++)
            {
                builder.ShiftLeftA();
            }

            if (column.MetatileWidth > 1)
            {
                builder.OrAbsolute(SubcellByte);
            }
        }
        else
        {
            NesWorldPackPrgHelpers.EmitMultiplyByteByConstant(builder, id, column.ExpansionBytes);
            if (column.MetatileWidth > 1)
            {
                builder.ClearCarry();
                builder.AddAbsolute(SubcellByte);
            }
        }

        builder.TransferAToX();
        foreach (var subcellRow in subcellRows)
        {
            builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.TargetExpansionsLabel, subcellRow * column.SubcellRowBytes);
            builder.StoreAAbsoluteY(SlotByte(slot0, column, metatileRow, subcellRow));
        }
    }

    // The pointer's high byte selects the id's page of the table and Y its byte in the page; X holds
    // the slot offset. The subcells of a power-of-two expansion never carry out of their own bits.
    private void EmitExpandPaged(
        INesCodeBuilder builder,
        ColumnShape column,
        ushort id,
        int metatileRow,
        int[] subcellRows,
        ushort slot0)
    {
        var shifts = int.Log2(column.ExpansionBytes);
        builder.LoadAAbsolute(id);
        for (var shift = shifts; shift < 8; shift++)
        {
            builder.ShiftRightA();
        }

        builder.ClearCarry();
        builder.AddImmediateLabelHighByte(NesWorldPackRuntimeEmitter.TargetExpansionsLabel);
        builder.StoreAZeroPage(PlanePointerHigh);
        builder.LoadAAbsolute(id);
        for (var shift = 0; shift < shifts; shift++)
        {
            builder.ShiftLeftA();
        }

        if (column.MetatileWidth > 1)
        {
            builder.OrAbsolute(SubcellByte);
        }

        builder.StoreAAbsolute(PlaneLow);
        foreach (var subcellRow in subcellRows)
        {
            if (subcellRow > 0)
            {
                builder.LoadAAbsolute(PlaneLow);
                builder.OrImmediate(subcellRow * column.SubcellRowBytes);
            }

            builder.TransferAToY();
            builder.LoadAIndirectY(PlanePointer);
            builder.StoreAAbsoluteX(SlotByte(slot0, column, metatileRow, subcellRow));
        }
    }

    // The pointer is the table plus the id times the expansion size plus the column's subcell, then
    // steps a subcell row at a time; X holds the slot offset.
    private void EmitExpandWide(
        INesCodeBuilder builder,
        ColumnShape column,
        ushort id,
        int metatileRow,
        int[] subcellRows,
        ushort slot0)
    {
        builder.LoadAAbsolute(id);
        builder.StoreAAbsolute(ExpansionLow);
        builder.LoadAImmediate(0);
        if (column.IdBytes == 2)
        {
            builder.LoadAAbsolute(checked((ushort)(id + 1)));
        }

        builder.StoreAAbsolute(ExpansionHigh);
        var factor = column.ExpansionBytes;
        if (int.IsPow2(factor))
        {
            for (var shift = 0; shift < int.Log2(factor); shift++)
            {
                EmitShiftLeftExpansion(builder);
            }
        }
        else
        {
            builder.LoadAAbsolute(ExpansionLow);
            builder.StoreAAbsolute(MultiplicandLow);
            builder.LoadAAbsolute(ExpansionHigh);
            builder.StoreAAbsolute(MultiplicandHigh);
            for (var bit = int.Log2(factor) - 1; bit >= 0; bit--)
            {
                EmitShiftLeftExpansion(builder);
                if ((factor & (1 << bit)) != 0)
                {
                    builder.LoadAAbsolute(ExpansionLow);
                    builder.ClearCarry();
                    builder.AddAbsolute(MultiplicandLow);
                    builder.StoreAAbsolute(ExpansionLow);
                    builder.LoadAAbsolute(ExpansionHigh);
                    builder.AddAbsolute(MultiplicandHigh);
                    builder.StoreAAbsolute(ExpansionHigh);
                }
            }
        }

        builder.LoadAAbsolute(ExpansionLow);
        builder.ClearCarry();
        builder.AddImmediateLabelLowByte(NesWorldPackRuntimeEmitter.TargetExpansionsLabel);
        builder.StoreAZeroPage(PlanePointer);
        builder.LoadAAbsolute(ExpansionHigh);
        builder.AddImmediateLabelHighByte(NesWorldPackRuntimeEmitter.TargetExpansionsLabel);
        builder.StoreAZeroPage(PlanePointerHigh);
        if (column.MetatileWidth > 1)
        {
            EmitAddToPlanePointer(builder, () => builder.AddAbsolute(SubcellByte));
        }

        builder.LoadYImmediate(0);
        var previous = 0;
        foreach (var subcellRow in subcellRows)
        {
            if (subcellRow > previous)
            {
                var step = (subcellRow - previous) * column.SubcellRowBytes;
                EmitAdvancePlanePointer(builder, step);
            }

            previous = subcellRow;
            builder.LoadAIndirectY(PlanePointer);
            builder.StoreAAbsoluteX(SlotByte(slot0, column, metatileRow, subcellRow));
        }
    }

    private void EmitShiftLeftExpansion(INesCodeBuilder builder)
    {
        builder.ShiftLeftAbsolute(ExpansionLow); // product low
        builder.RotateLeftAbsolute(ExpansionHigh); // product high
    }

    private static void EmitAddToPlanePointer(INesCodeBuilder builder, Action addLow)
    {
        var samePage = builder.CreateLabel("nes_packed_whole_column_pointer_page");
        builder.LoadAZeroPage(PlanePointer);
        builder.ClearCarry();
        addLow();
        builder.StoreAZeroPage(PlanePointer);
        builder.BranchRelative(0x90, samePage);
        builder.IncrementZeroPage(PlanePointerHigh);
        builder.Label(samePage);
    }

    // The animated cells of the column, if it has any, take the tile of their animation's current
    // frame, frame times the metatile's cells past their subcell's tile in its first frame. The
    // column's list and the frames are in the active world's tables in the pinned R7 bank
    // (Portable2DNesFrames.ColumnsTable); R6 is back on its entry bank and reads nothing here.
    private void EmitAnimatedCells(INesCodeBuilder builder, ColumnShape column, ushort slot0)
    {
        var done = builder.CreateLabel("nes_packed_whole_column_animation_done");
        var loop = builder.CreateLabel("nes_packed_whole_column_animation_cell");
        Portable2DNesFrames.ColumnsTable.EmitFindColumnList(
            builder,
            Packed.CommitWorldEdgeLow,
            Packed.CommitWorldEdgeHigh,
            PlanePointer,
            done);
        builder.LoadAIndirectY(PlanePointer);
        builder.StoreAAbsolute(AnimatedListEnd);
        builder.IncrementY();

        // Y walks the list: each cell's row, the address of its tile in the first frame, and its animation.
        builder.Label(loop);
        builder.LoadAIndirectY(PlanePointer);
        builder.ClearCarry();
        builder.AddAbsolute(SlotOffset);
        builder.TransferAToX();
        builder.IncrementY();
        builder.LoadAIndirectY(PlanePointer);
        builder.StoreAZeroPage(FramePointer);
        builder.IncrementY();
        builder.LoadAIndirectY(PlanePointer);
        builder.StoreAZeroPage(FramePointerHigh);
        builder.IncrementY();
        builder.LoadAIndirectY(PlanePointer);
        builder.IncrementY();
        builder.StoreYAbsolute(AnimatedCellCursor);
        builder.TransferAToY();
        builder.LoadAAbsoluteY(worldPack.Frames.FrameBase);
        var cells = column.MetatileWidth * column.MetatileHeight;
        if (int.IsPow2(cells))
        {
            for (var shift = 0; shift < int.Log2(cells); shift++)
            {
                builder.ShiftLeftA();
            }
        }
        else
        {
            builder.StoreAAbsolute(MultiplicandLow);
            NesWorldPackPrgHelpers.EmitMultiplyByteByConstant(builder, MultiplicandLow, cells);
        }

        builder.TransferAToY();
        builder.LoadAIndirectY(FramePointer);
        builder.StoreAAbsoluteX(slot0);
        builder.LoadYAbsolute(AnimatedCellCursor);
        builder.CompareYAbsolute(AnimatedListEnd);
        builder.BranchRelative(0xD0, loop);
        builder.Label(done);
    }

    // Splits each 4-column ring attribute block into its left 2-column half ($33, from s_L = (s - (target & 3)) mod W)
    // and right 2-column half ($CC, from s_R = (s_L + 2) mod W), shifting each half by 2 bits when its scene-column
    // half disagrees with its ring-block half (#1563, #4035). Runs on the main thread; VBlank writes stay unchanged.
    private void EmitCopyWrappedAttributes(
        INesCodeBuilder builder,
        NesWorldPackRuntimePlan plan,
        ColumnShape column,
        ushort slot0,
        NesPackedWrappedAttributes wrapped,
        Portable2DNesRam.WorldActivationBlock? activation,
        string directAttributesLabel,
        string success,
        bool usesSeparateTables)
    {
        if (wrapped.ActiveSceneOnly)
        {
            builder.BitAbsolute(activation.Required().ActiveShowsOnce);
            builder.JumpIf(0x30, directAttributesLabel); // BMI: shown-once active scene copies one aligned block
        }

        builder.CallSubroutine(WrappedBlockHalvesLabel);

        // Bit 7 of WrappedLeftHalfFlag = (s_L & 2) != 0; bit 7 of PlaneLow = (s_R & 2) != 0 (tested via BIT without clobbering A/X/Y).
        builder.LoadAAbsolute(MetatileColumnLow);
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.LoadAImmediate(0);
        builder.RotateRightA();
        builder.StoreAAbsolute(WrappedLeftHalfFlag);
        builder.LoadAAbsolute(ChunkIndexLow);
        builder.ShiftRightA();
        builder.ShiftRightA();
        builder.LoadAImmediate(0);
        builder.RotateRightA();
        builder.StoreAAbsolute(PlaneLow);

        EmitShiftRight16(builder, MetatileColumnLow, 2);
        EmitShiftRight16(builder, ChunkIndexLow, 2);

        void EmitExtractLeftHalf()
        {
            var leftAligned = builder.CreateLabel("nes_packed_wrapped_attr_l_aligned");
            builder.BitAbsolute(WrappedLeftHalfFlag);
            builder.BranchRelative(0x10, leftAligned); // BPL: already left half ($33)
            builder.ShiftRightA();
            builder.ShiftRightA();
            builder.Label(leftAligned);
            builder.AndImmediate(0x33);
            builder.StoreAAbsolute(LocalColumn);
        }

        void EmitMergeRightHalf()
        {
            var rightAligned = builder.CreateLabel("nes_packed_wrapped_attr_r_aligned");
            builder.BitAbsolute(PlaneLow);
            builder.BranchRelative(0x30, rightAligned); // BMI: already right half ($CC)
            builder.ShiftLeftA();
            builder.ShiftLeftA();
            builder.Label(rightAligned);
            builder.AndImmediate(0xCC);
            builder.OrAbsolute(LocalColumn);
        }

        var wideBlock = plan.Attributes.Columns - 1 > 255;
        if (!wideBlock && !usesSeparateTables)
        {
            builder.LoadYAbsolute(SlotOffset);
            for (var row = 0; row < column.AttributeRows; row++)
            {
                var rowOffset = plan.Attributes.ColumnOffset + row * plan.Attributes.Columns;
                builder.LoadXAbsolute(MetatileColumnLow);
                builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.WorldPackAttributesLabel, rowOffset);
                EmitExtractLeftHalf();
                builder.LoadXAbsolute(ChunkIndexLow);
                builder.LdaAbsoluteX(NesWorldPackRuntimeEmitter.WorldPackAttributesLabel, rowOffset);
                EmitMergeRightHalf();
                builder.StoreAAbsoluteY(AttributeByte(slot0, row));
            }

            builder.JumpAbsolute(success);
            return;
        }

        void InitAttrPointer(ushort blockLow, ushort blockHigh, byte ptrLow, byte ptrHigh)
        {
            builder.LoadAAbsolute(blockLow);
            builder.ClearCarry();
            if (usesSeparateTables)
            {
                builder.AddAbsolute(Tables.ActiveColumnAttributesLow);
            }
            else
            {
                builder.AddImmediateLabelLowByte(NesWorldPackRuntimeEmitter.WorldPackAttributesLabel, plan.Attributes.ColumnOffset);
            }

            builder.StoreAZeroPage(ptrLow);
            builder.LoadAAbsolute(blockHigh);
            if (usesSeparateTables)
            {
                builder.AddAbsolute(Tables.ActiveColumnAttributesHigh);
            }
            else
            {
                builder.AddImmediateLabelHighByte(NesWorldPackRuntimeEmitter.WorldPackAttributesLabel, plan.Attributes.ColumnOffset);
            }

            builder.StoreAZeroPage(ptrHigh);
        }

        InitAttrPointer(MetatileColumnLow, MetatileColumnHigh, PlanePointer, PlanePointerHigh);
        InitAttrPointer(ChunkIndexLow, ChunkIndexHigh, FramePointer, FramePointerHigh);
        builder.LoadXAbsolute(SlotOffset);
        var baseOffset = 0;
        for (var row = 0; row < column.AttributeRows; row++)
        {
            var rowOffset = row * plan.Attributes.Columns;
            while (rowOffset - baseOffset >= 256)
            {
                builder.IncrementZeroPage(PlanePointerHigh);
                builder.IncrementZeroPage(FramePointerHigh);
                baseOffset += 256;
            }

            builder.LoadYImmediate(rowOffset - baseOffset);
            builder.LoadAIndirectY(PlanePointer);
            EmitExtractLeftHalf();
            builder.LoadAIndirectY(FramePointer);
            EmitMergeRightHalf();
            builder.StoreAAbsoluteX(AttributeByte(slot0, row));
        }

        builder.JumpAbsolute(success);
    }

    // Shared main-thread subroutine computing the left and right authored scene columns of a 4-column ring attribute
    // block from CommitWorldEdgeLow/High and CommitTarget (#1563, #4035):
    //   WrappedLeftColumnLow/High  = s_L = (edge - (target & 3)) mod W (unwrapped when ActiveShowsOnce is set)
    //   WrappedRightColumnLow/High = s_R = (s_L + 2) mod W (unwrapped when ActiveShowsOnce is set)
    private void EmitWrappedBlockHalvesSubroutine(
        INesCodeBuilder builder,
        NesPackedWrappedAttributes wrapped,
        Portable2DNesRam.WorldActivationBlock? activation)
    {
        void EmitWidth(bool high, Action<int> immediate, Action<ushort> absolute)
        {
            if (wrapped.ConstantWidth is { } constant)
            {
                immediate(high ? (constant >> 8) & 0xFF : constant & 0xFF);
            }
            else
            {
                absolute(high ? activation.Required().ActiveWidthHigh : activation.Required().ActiveWidthLow);
            }
        }

        var leftReady = builder.CreateLabel("nes_packed_wrapped_halves_left_ready");
        var rightWrap = builder.CreateLabel("nes_packed_wrapped_halves_right_wrap");
        var rightReady = builder.CreateLabel("nes_packed_wrapped_halves_right_ready");

        builder.Label(WrappedBlockHalvesLabel);
        builder.LoadAAbsolute(Packed.CommitTarget);
        builder.AndImmediate(NesPackedCameraRuntime.AttributeBlockColumns - 1);
        builder.StoreAAbsolute(SubcellByte);
        builder.LoadAAbsolute(Packed.CommitWorldEdgeLow);
        builder.SetCarry();
        builder.SubtractAbsolute(SubcellByte);
        builder.StoreAAbsolute(MetatileColumnLow);
        builder.LoadAAbsolute(Packed.CommitWorldEdgeHigh);
        builder.SubtractImmediate(0);
        builder.StoreAAbsolute(MetatileColumnHigh);
        builder.BranchRelative(0xB0, leftReady); // BCS: >= 0
        if (wrapped.ActiveSceneOnly)
        {
            builder.BitAbsolute(activation.Required().ActiveShowsOnce);
            builder.BranchRelative(0x30, leftReady); // BMI: shown-once active scene stays unwrapped
        }

        builder.LoadAAbsolute(MetatileColumnLow);
        builder.ClearCarry();
        EmitWidth(high: false, builder.AddImmediate, builder.AddAbsolute);
        builder.StoreAAbsolute(MetatileColumnLow);
        builder.LoadAAbsolute(MetatileColumnHigh);
        EmitWidth(high: true, builder.AddImmediate, builder.AddAbsolute);
        builder.StoreAAbsolute(MetatileColumnHigh);
        builder.Label(leftReady);

        builder.LoadAAbsolute(MetatileColumnLow);
        builder.ClearCarry();
        builder.AddImmediate(2);
        builder.StoreAAbsolute(ChunkIndexLow);
        builder.LoadAAbsolute(MetatileColumnHigh);
        builder.AddImmediate(0);
        builder.StoreAAbsolute(ChunkIndexHigh);
        if (wrapped.ActiveSceneOnly)
        {
            builder.BitAbsolute(activation.Required().ActiveShowsOnce);
            builder.BranchRelative(0x30, rightReady); // BMI: shown-once active scene stays unwrapped
        }

        EmitWidth(high: true, builder.CompareImmediate, builder.CompareAbsolute);
        builder.BranchRelative(0x90, rightReady); // BCC: high < width high
        builder.BranchRelative(0xD0, rightWrap);  // BNE: high > width high
        builder.LoadAAbsolute(ChunkIndexLow);
        EmitWidth(high: false, builder.CompareImmediate, builder.CompareAbsolute);
        builder.BranchRelative(0x90, rightReady); // BCC: low < width low
        builder.Label(rightWrap);
        builder.LoadAAbsolute(ChunkIndexLow);
        builder.SetCarry();
        EmitWidth(high: false, builder.SubtractImmediate, builder.SubtractAbsolute);
        builder.StoreAAbsolute(ChunkIndexLow);
        builder.LoadAAbsolute(ChunkIndexHigh);
        EmitWidth(high: true, builder.SubtractImmediate, builder.SubtractAbsolute);
        builder.StoreAAbsolute(ChunkIndexHigh);
        builder.Label(rightReady);
        builder.Return();
    }

    // The band holds the world's first rows and the column table's physical rows start at the band's
    // first attribute block, so its attribute bytes are the first AttributeCount physical rows, a row
    // of attribute blocks apart, at the column's block. A world of at most 256 blocks a row reads them
    // at constant offsets from the block in X; a wider one walks a pointer down the column table a row of
    // blocks at a time.
    private void EmitCopyAttributes(INesCodeBuilder builder, NesWorldPackRuntimePlan plan, ColumnShape column, ushort slot0, bool usesSeparateTables)
    {
        var lastBlock = plan.Attributes.Columns - 1;
        var wideBlock = lastBlock > 255;

        // A is the column's block, its high byte in AttributeBlockHigh for a wide world.
        if (wideBlock)
        {
            builder.LoadAAbsolute(Packed.CommitWorldEdgeHigh);
            builder.StoreAAbsolute(AttributeBlockHigh);
            builder.LoadAAbsolute(Packed.CommitWorldEdgeLow);
            builder.ShiftRightAbsolute(AttributeBlockHigh);
            builder.RotateRightA();
            builder.ShiftRightAbsolute(AttributeBlockHigh);
            builder.RotateRightA();
        }
        else
        {
            builder.LoadAAbsolute(Packed.CommitWorldEdgeHigh);
            builder.ShiftRightA();
            builder.LoadAAbsolute(Packed.CommitWorldEdgeLow);
            builder.RotateRightA();
            builder.ShiftRightA();
        }

        if (!wideBlock && !usesSeparateTables)
        {
            builder.TransferAToX();
            builder.LoadYAbsolute(SlotOffset);
            for (var row = 0; row < column.AttributeRows; row++)
            {
                builder.LdaAbsoluteX(
                    NesWorldPackRuntimeEmitter.WorldPackAttributesLabel,
                    plan.Attributes.ColumnOffset + row * plan.Attributes.Columns);
                builder.StoreAAbsoluteY(AttributeByte(slot0, row));
            }

            return;
        }

        builder.ClearCarry();
        if (usesSeparateTables)
        {
            builder.AddAbsolute(Tables.ActiveColumnAttributesLow);
        }
        else
        {
            builder.AddImmediateLabelLowByte(NesWorldPackRuntimeEmitter.WorldPackAttributesLabel, plan.Attributes.ColumnOffset);
        }

        builder.StoreAZeroPage(PlanePointer);
        if (wideBlock)
        {
            builder.LoadAAbsolute(AttributeBlockHigh);
        }
        else
        {
            builder.LoadAImmediate(0);
        }

        if (usesSeparateTables)
        {
            builder.AddAbsolute(Tables.ActiveColumnAttributesHigh);
        }
        else
        {
            builder.AddImmediateLabelHighByte(NesWorldPackRuntimeEmitter.WorldPackAttributesLabel, plan.Attributes.ColumnOffset);
        }

        builder.StoreAZeroPage(PlanePointerHigh);
        builder.LoadXAbsolute(SlotOffset);
        var baseOffset = 0;
        for (var row = 0; row < column.AttributeRows; row++)
        {
            var rowOffset = row * plan.Attributes.Columns;
            while (rowOffset - baseOffset >= 256)
            {
                builder.IncrementZeroPage(PlanePointerHigh);
                baseOffset += 256;
            }

            builder.LoadYImmediate(rowOffset - baseOffset);
            builder.LoadAIndirectY(PlanePointer);
            builder.StoreAAbsoluteX(AttributeByte(slot0, row));
        }
    }

    private static ushort AttributeByte(ushort slot0, int row) =>
        checked((ushort)(slot0 + NesPackedCameraRuntime.AttributeStagingOffset + row));
}
