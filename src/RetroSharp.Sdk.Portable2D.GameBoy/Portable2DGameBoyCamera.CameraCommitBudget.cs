using RetroSharp.Core;

namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

// Upper bounds, in DMG T-cycles, of the camera edges the unpacked commit streams into VRAM, and
// the LY guard that admits an edge only while the rest of the vertical blank still holds it.
// Each bound follows the instructions its streamer emits (StreamingRuntime.cs and the banked
// copy helpers of GameBoyRuntimeCompiler.cs) on their slowest path; a change to a streamer
// changes its bound here. The guard reads LY once per edge, so an edge it admits ends its VRAM
// writes before line 0 however late the commit started or whatever edge went first. With the
// LCD off, VRAM is always open and LY reads 0, so the guard admits every edge.
// The packed commit (CameraPackedCommit.cs) enters the vertical blank once per Apply, and its
// entry admits a start from the same bound: the work from that entry to its last tilemap write.
// No bound counts a bank continuation (about 116 T-cycles) or a jump's far transfer: each
// guard requires that the code it admits cannot continue in another bank (IZ80FamilyCodeBuilder.RequireOneBank),
// which holds in the fixed region's routines and where the emitter declares the work with InOneBank (#1823).
internal sealed partial class Portable2DGameBoyCamera
{
    private const int WramAccessTCycles = 16;
    private const int MapRowPointerTCycles = 88;
    private const int TilemapColumnAddressTCycles = 92;
    private const int BackgroundTileAddressTCycles = 144;
    private const int BankedMapCopyCallTCycles = 156;
    private const int CameraCommitStartLine = 146;

    // The last line on which the packed commit's entry admits a start without waiting for the next
    // vertical blank: the line limit the unpacked guard applies to the entry's publication and an edge of
    // the same bound, and no later than the commit window (hardware.PackedCommitWindowLastLine).
    // An entry that waits for the next vertical blank publishes the frame first (GameBoyRomBuilder.EmitEnterVBlank),
    // so the work must also fit what the frame plan leaves after that publication; a bound that does
    // not is a compiler defect, as for the unpacked guard (#1512).
    private int PackedCommitLatestStartLine(int workTCycleBound)
    {
        if (workTCycleBound + PackedCommitVBlankEntryTCycles > setup.VideoSafeCyclesAfterPublication)
        {
            throw new InternalCompilerError(
                $"A Game Boy packed camera commit bounded at {workTCycleBound} T-cycles does not fit one vertical blank; " +
                "its copy must be made cheaper before it can commit without writing VRAM while the LCD draws.");
        }

        var admittedWork = workTCycleBound + PackedCommitVBlankEntryTCycles + (int)setup.PublicationCycles;
        return Math.Min(hardware.PackedCommitWindowLastLine, LatestSafeEdgeStartLine(admittedWork));
    }

    // A bound of the commit's entry, from the admission's read of LY to the publication, on its slower path, the
    // admitted one: CP n and the JP C that falls through, CP n and the JP NC that falls through, then JR (52 T,
    // GameBoyRomBuilder.EmitEnterVBlank). It keeps the margin of the old 116 T bound for the frame wait's
    // yield (#2089), which the animated tiles' figures per vertical blank were measured with (ADR 0017, CommitReadLine),
    // less the retired four-cycle test marker. This covers the return to the frame wait (RET, 16 T) before its jobs.
    internal const int PackedCommitVBlankEntryTCycles = 112;

    // EmitCopyPreparedPackedEdge up to its last tilemap write: the three POPs, LD A,B/OR A and the JP Z that falls
    // through (56), then the copy.
    // The packed camera's edges always carry the diagonal slack; the unpacked camera's bound without diagonal streaming
    // is the same copy without it.
    internal static int PackedEdgeCopyTCycleBound(byte axis, bool diagonal)
    {
        const int pops = (3 * 12) + 4 + 4 + 12;
        return pops + EdgeCopyLoopTCycles(
            axis,
            axis == GameBoyPackedCameraRuntime.Column
                ? GameBoyWorldPackRuntimeEmitter.MaximumColumnPayloadTiles - (diagonal ? 0 : 2 * GameBoyWorldPackRuntimeEmitter.DiagonalColumnRowSlack)
                : GameBoyWorldPackRuntimeEmitter.RowPayloadTiles - (diagonal ? 0 : 2 * GameBoyWorldPackRuntimeEmitter.DiagonalRowColumnSlack));
    }

    // EmitEdgeCopyLoop over an edge of `tiles` tiles, up to its last tilemap write.
    private static int EdgeCopyLoopTCycles(byte axis, int tiles)
    {
        if (axis == GameBoyPackedCameraRuntime.Column)
        {
            // Per tile LD A,(DE)/LD (HL),A/INC DE, L+32 and the taken JR NC, DEC B/JR NZ: HL carries into H at most
            // once every eight steps, through the 0x9C wrap test (28 more). The last tile ends with its write.
            var steps = tiles - 1;
            return steps * 68 + (steps + 7) / 8 * 28 + 16;
        }

        // The run up to column 31 and the remainder, 40 a tile (LD A,(DE)/LD (HL+),A/INC DE/DEC B/JR NZ), the test
        // of the remainder and the step back to the row's start between them (48), less what follows the last write.
        return 48 + tiles * 40 - 20;
    }

    // The diagonal commit after its entry: the scroll unless frame waits publish it, then both copies and, between
    // them, the tail of the row: INC DE, DEC B and the JR NZ that falls through (20), which the row's bound leaves out
    // as it ends with its last write.
    private const int PackedRowTailTCycles = 8 + 4 + 8;

    internal static int PackedDiagonalCommitTCycleBound(bool publishesCameraScroll) =>
        (publishesCameraScroll ? 0 : 2 * (WramAccessTCycles + 12))
        + PackedEdgeCopyTCycleBound(GameBoyPackedCameraRuntime.Row, diagonal: true)
        + PackedRowTailTCycles
        + PackedEdgeCopyTCycleBound(GameBoyPackedCameraRuntime.Column, diagonal: true);

    // The commit in a program with bands, whose row the cells of every mover's columns follow.
    private static int BandCommitTCycleBound(SdkCameraStreamingFeatures features, Portable2DGameBoyBandScenes bands) =>
        (features.StreamsRows ? PackedEdgeCopyTCycleBound(GameBoyPackedCameraRuntime.Row, diagonal: true) + PackedRowTailTCycles : 0)
        + BandCellsTCycleBound(bands.Cells);

    private int ColumnEdgeCommitTCycleBound(GameBoyCameraConfig config) =>
        ShownOnceScene is { } scene ? NarrowSceneColumnTCycleBound(config, scene) : VisibleWorldStreamColumnTCycleBound(config);

    // EmitVisibleWorldStreamColumnFromAddresses.
    private int VisibleWorldStreamColumnTCycleBound(GameBoyCameraConfig config)
    {
        var rows = VisibleWorldStreamColumnRows(config);
        var banked = setup.MapDataPlacement is not null;
        // The first source and tilemap rows: kept inside the world, or, where the rows outside the scene are blank, the
        // span's, which camera_column_span keeps: its count's load, OR A and the JP Z that falls through.
        var firstRows = BlanksRowsPastScene ? WramAccessTCycles + 4 + 12 : ColumnTopRowsInsideTheWorldTCycles;
        if (!banked && !config.Plan.RepeatsVertically)
        {
            return firstRows
                   + MapRowPointerTCycles
                   + AddSourceColumnToHlTCycles(config)
                   + TilemapColumnAddressTCycles
                   + (BlanksRowsPastScene ? WramAccessTCycles + MapColumnCopyCountTCycles : 12) // LD BC,stride
                   + MapColumnCopyTCycles(rows);
        }

        var rowSetup = (config.Plan.RepeatsVertically ? 2 * WramAccessTCycles : firstRows) // source row scratch
                       + (banked ? BankedMapRowPointerTCycles(MapDataStride) : MapRowPointerTCycles)
                       + SourceColumnOffsetTCycles(config)
                       + WramAccessTCycles + 4 // target column into C
                       + BackgroundTileAddressTCycles
                       + (BlanksRowsPastScene ? WramAccessTCycles + 4 : 8); // LD C,rows, or the span's count
        // HL steps 32 bytes a row, so it carries into H at most once every eight rows; the carry
        // path (INC H and the 0x9C wrap test) costs 32 more than the taken JP NC.
        var targetCarries = rows / 8 + 1;
        if (banked)
        {
            // copy_banked_map_column_to_vram: tile 16, source step 32, target step 32, DEC C/JR 16.
            return rowSetup + BankedMapCopyCallTCycles + rows * 96 + targetCarries * 32;
        }

        // A repeating world: tile 16, source step 32, target step 32, DEC C/JP NZ 20, and B counts
        // rows to the source wrap: DEC B/JP NZ each row, the rewind on a wrap.
        var perRow = 100 + 20;
        rowSetup += WramAccessTCycles + 4 + 8 + 4 + 4;
        var sourceWraps = rows / Math.Max(1, config.SourceHeight) + 1;
        rowSetup += sourceWraps * 36;
        return rowSetup + rows * perRow + targetCarries * 32;
    }

    // The CALL into copy_map_column_rows_n and the rows it copies: every row but the last writes its
    // tile (16), steps the source (ADD HL,BC 8) and the target (LD A,E/ADD A,32/LD E,A 16 and the
    // taken JR NC 12); a target carry into D costs 8 more (JR NC 8, INC D 4, RES 2,D 8) and comes at
    // most once every eight steps. The last row writes its tile and returns.
    private static int MapColumnCopyTCycles(int rows)
    {
        var steps = rows - 1;
        var carries = (steps + 7) / 8;
        return 24 + steps * 52 + carries * 8 + 16 + 16;
    }

    // LD A,(nn)/ADD A,L/LD L,A, then a JR NC over INC H, or the high byte's LD A,(nn)/ADC A,H/LD H,A.
    private static int AddSourceColumnToHlTCycles(GameBoyCameraConfig config) =>
        WramAccessTCycles + 4 + 4 + (config.Plan.WideColumnCursor ? WramAccessTCycles + 4 + 4 : 12);

    // EmitMapStreamRowFromSourceRowAddress and EmitMapStreamRowFromSelectedSourceRow.
    private int RowEdgeCommitTCycleBound(GameBoyCameraConfig config) => RowEdgeCommitTCycleBound(config.MapWidth);

    // A committed row outside the scene (EmitCommitPendingRows): its tilemap row's load, camera_blank_row and its CALL
    // (AND, LD L,A, LD H,0, five ADD HL,HL, LD DE,nn, ADD HL,DE, XOR A, LD B,n, then four passes of eight LD (HL+),A and
    // DEC B, with three JR NZ taken and one not, and the RET) and the JP past the row in the scene.
    private const int BlankRowCommitTCycles =
        WramAccessTCycles + 24 + 8 + 4 + 8 + 5 * 8 + 12 + 8 + 4 + 8 + 4 * (8 * 8 + 4) + 3 * 12 + 8 + 16 + 16;

    private int RowEdgeCommitTCycleBound(int mapWidth)
    {
        var banked = setup.MapDataPlacement is not null;
        var rowPointer = (banked ? BankedMapRowPointerTCycles(MapDataStride) : MapRowPointerTCycles)
                         + 40; // row data pointer saved for the source wrap

        // Over scenes that activate, of both kinds, the slower of a shown-once scene's row and a repeating one's,
        // after the repeat flag test that chooses.
        if (ShownOnceScene is { } scene)
        {
            var shownOnceRow = rowPointer + ShownOnceRowTCycleBound(banked, scene);
            return ActivatesSceneThatRepeats
                ? ActiveSceneRepeatTestTCycles + Math.Max(shownOnceRow, RepeatingRowTCycleBound(mapWidth, banked, rowPointer))
                : shownOnceRow;
        }

        return RepeatingRowTCycleBound(mapWidth, banked, rowPointer);
    }

    private int RepeatingRowTCycleBound(int mapWidth, bool banked, int rowPointer)
    {
        var rowTiles = ResidentColumns;
        var narrow = mapWidth <= byte.MaxValue;
        var setup = rowPointer
                    + 216 // first target column and segment lengths
                    + (CameraWalksActiveWorld
                        ? 440 // EmitActiveWorldRowFirstTile
                        : 40 + 8 // source row pointer into DE and HL
                          + (narrow ? 16 : 72) // logical source column
                          + 16 // DE = first source tile
                          + (narrow ? 16 : 112)) // tiles before the source wraps
                    + WramAccessTCycles + 4 + BackgroundTileAddressTCycles + WramAccessTCycles + 4
                    + 40 // second segment test
                    + 8 + BackgroundTileAddressTCycles + WramAccessTCycles + 4;
        if (banked)
        {
            // copy_banked_map_row_to_vram, once per segment: LD A,n/CALL, bank switch both ways,
            // the wrap split, and 40 per tile.
            return setup + 2 * 340 + rowTiles * 40;
        }

        // Tile 24, DEC B/JR NZ 16, DEC C/JR NZ 16; reloading B and DE on a wrap costs 44, or 56 when B reloads the
        // active world's width. A row wraps at the narrowest world it may stream.
        var wrapWidth = CameraWalksActiveWorld ? NarrowestWorldColumns : mapWidth;
        var sourceWraps = rowTiles / Math.Max(1, wrapWidth) + 1;
        return setup + rowTiles * 56 + sourceWraps * (CameraWalksActiveWorld ? 56 : 44);
    }

    // A column writes the camera's rows from its top row (#1800): every vertical step writes the row it brings into
    // view, down to the screen's bottom (SdkCameraStreamPlan.BottomRowOffset), so the columns follow the camera even
    // in a world the tilemap holds whole.
    // EmitColumnTopRowsInsideTheWorld, capping: four WRAM accesses, LD B,A/LD C,A/LD A,B/SUB C/LD B,A/LD A,B,
    // CP/SUB/AND/LD A,n and the JR C that falls through.
    private const int ColumnTopRowsInsideTheWorldTCycles = 4 * WramAccessTCycles + 6 * 4 + 4 * 8 + 8;

    // copy_map_column_rows_a before it enters the copy: the CALL, DEC A, LD C,A, four additions and LD C,A, PUSH HL,
    // LD HL,nn, LD A,L, SUB C, LD L,A, the JR NC taken (or DEC H after it), POP BC, PUSH HL, LD H,B, LD L,C, LD BC,nn and
    // the RET into the copy, whose CALL MapColumnCopyTCycles counts as well.
    private const int MapColumnCopyCountTCycles = 24 + 4 + 4 + 4 * 4 + 4 + 16 + 12 + 4 + 4 + 4 + 12 + 12 + 16 + 4 + 4 + 12 + 16;

    private static int VisibleWorldStreamColumnRows(GameBoyCameraConfig config) => config.Plan.CameraColumnRows;

    private int MapDataStride => setup.MapDataStride;

    // Source column into DE and the add to the row pointer: LD A,(nn)/LD E,A, then LD D,0 or the
    // high byte, ADD HL,DE and LD D,H/LD E,L.
    private static int SourceColumnOffsetTCycles(GameBoyCameraConfig config) =>
        WramAccessTCycles + 4 + (config.Plan.WideColumnCursor ? WramAccessTCycles + 4 : 8) + 8 + 4 + 4;

    // EmitLoadBankedMapRowPointerToHl: row times stride by shift-and-add, plus the bank base.
    private static int BankedMapRowPointerTCycles(int physicalRowStride)
    {
        var cycles = WramAccessTCycles + 4 + 8 + 4 + 4;
        var mask = 1;
        while (mask <= physicalRowStride / 2)
        {
            mask <<= 1;
        }

        for (mask >>= 1; mask > 0; mask >>= 1)
        {
            cycles += 8 + ((physicalRowStride & mask) != 0 ? 8 : 0);
        }

        return cycles + 12 + 8;
    }
}
