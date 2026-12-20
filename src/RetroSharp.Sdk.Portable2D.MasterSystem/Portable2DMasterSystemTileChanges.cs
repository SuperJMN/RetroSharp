namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.Core;
using RetroSharp.MasterSystem;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Scene.SetTile on the Master System and the Game Gear (#1502). The program keeps its changes in a list of
/// <see cref="WorldTileChanges.Capacity"/> entries in a RAM block it reserves (<see cref="Portable2DMasterSystemRam.TileChangesBlock"/>),
/// each an authored cell and the number of the tile it shows, and shares Scene.Collect's queue of name-table writes.
/// Each world whose tilesets name the program's tiles gets one ROM table: whether it has each tile, then each tile's
/// picture, cell by cell, row by row, as the tileset draws it, whether the map places it or not. One table gives every tile's
/// flags byte.
/// <see cref="Z80FamilyTileChanges"/> emits the tables and the routines that read and change the list once for the
/// Z80 family (ADR 0016 D3.2); this lowering supplies Master System's primitives and the redraw behind the boundary.
/// </summary>
/// <remarks>
/// <para>
/// A change queues the redraw of the cells the name table holds, which the next frame wait writes in the VBlank
/// before the camera's commit. A column the camera queues is staged in RAM (#4715) and takes its edge list
/// (<see cref="Z80FamilyColumnLists"/>), whose fill writes its collected cells, then its changed ones, into the staged
/// column, as a change of that column does until the commit copies it, so a changed cell stays changed as the camera
/// scrolls away and back, however many its column holds. A change that does not fit the queue this frame changes
/// nothing and answers 0.
/// </para>
/// <para>
/// A box query reads the change list only while it holds a change: it tests the count, then whether a change lies
/// under the box, and only then walks the box's tiles one at a time, each read from its change or, without one,
/// through the one-pixel kind probe. Scene.TileKindAt, which the walk of Scene.TouchTiles reads its tiles through,
/// and Scene.Collect's probes read a changed cell from its change.
/// Activating a world empties the list.
/// </para>
/// </remarks>
internal sealed partial class Portable2DMasterSystemTileChanges
{
    private readonly IReadOnlyList<WorldSetTileName> setTileNames;
    private readonly IReadOnlyList<WorldTileFlags> setTileFlags;
    private readonly WorldTileChangePlan changePlan;
    private Z80FamilyTileChanges? tileChangeEmitter;
    private readonly Portable2DMasterSystemCollision collision;
    private Portable2DMasterSystemTilemapWrites? tilemapWrites;

    internal void AttachTilemapWrites(Portable2DMasterSystemTilemapWrites value) => tilemapWrites = value;

    internal bool ReadsTileChanges { get; }

    /// <summary>Whether the program changes tiles with Scene.SetTile (#1502), so the change runtime is emitted.</summary>
    internal bool SetsTiles => setTileNames.Count != 0;

    /// <summary>Whether the program redraws world cells at run time, so the queue and the column's edge list are emitted.</summary>
    internal bool UsesQueue => IsUsed || SetsTiles;

    private bool QueriesReadFlags => collision.IsUsed;

    private bool AsksBoxQueries => collision.AsksBoxQueries;

    private bool WalksBoxRows => collision.WalksCells;

    private SdkAabbColumnWrap BoxColumnWrap => collision.BoxColumnWrap;

    // The shared emission of the queries (ADR 0016 D3.2), over the Master System's primitives.
    private Z80FamilyTileChanges TileChangeEmitter =>
        tileChangeEmitter ??= new Z80FamilyTileChanges(new MasterSystemTileChangePrimitives(this), changePlan, setTileFlags, setTileNames.Count);

    /// <summary>Scene.SetTile: the pixel into the change scratch, the tile's number, then the change; A = 1 or 0.</summary>
    internal void EmitSetTile(SdkSetWorldTileCall operation) => TileChangeEmitter.EmitSetTile(operation);

    /// <summary>Reads a cell's current entry in the change list: its tile number plus 1, or 0 (#4074).</summary>
    internal void EmitReadTileChange(SdkReadWorldTileChangeCall operation) => TileChangeEmitter.EmitReadTileChange(operation);

    internal bool ReadsChangedCells => TileChangeEmitter.ReadsChangedCells;

    internal string? KindFixupLabel => IsUsed ? CollectibleEmitter.KindFixup : null;

    internal void EmitJumpUnlessChangeOnRows(int heightLess1, string none) =>
        TileChangeEmitter.EmitJumpUnlessChangeOnRows(heightLess1, none);

    internal void EmitJumpUnlessRangeOverlapsChangeColumns(string none, string overlap) =>
        TileChangeEmitter.EmitJumpUnlessRangeOverlapsChangeColumns(none, overlap);

    internal void EmitLocateAndFlagRoutines()
    {
        TileChangeEmitter.EmitLocateRoutine();
        TileChangeEmitter.EmitWorldFlagsRoutine();
    }

    /// <summary>
    /// A box query in a program that sets tiles: while the list holds a change, settile_box answers when a change lies
    /// under the box; otherwise the query reads the world as it does without Scene.SetTile. World queries take their
    /// corner as world pixels (evaluated once into OriginXLow/OriginYLow), camera queries the camera's X plus their
    /// screen X, both reading column wrap from <paramref name="queryPlan"/>.
    /// </summary>
    internal void EmitBoxGuard(SdkCollisionOperation operation, SdkAabbQueryPlan queryPlan, Action emitOrigin, Action emitCall)
    {
        if (!SetsTiles)
        {
            emitOrigin();
            emitCall();
            return;
        }

        var plan = queryPlan.Probes;
        var flags = queryPlan.Query.Flags;
        switch (operation)
        {
            case SdkWorldAabbCall query:
                TileChangeEmitter.EmitWorldBoxGuard(query.WorldX, query.WorldXOffset, query.WorldY, query.WorldYOffset, plan, flags, query.HitTop, emitCall);
                return;
            // A camera box's world X is the camera's plus its screen X, signed when a word (#4131).
            case SdkCameraAabbCall query:
                TileChangeEmitter.EmitCameraBoxGuard(query.ScreenX, query.WorldY, query.WorldYOffset, plan, flags, query.HitTop, queryPlan.Coordinates, () => { emitOrigin(); emitCall(); });
                return;
            default:
                emitOrigin();
                emitCall();
                return;
        }
    }

    // The Master System's side of the shared queries, collectibles and edge lists: its RAM, the collectibles' located
    // cell and queue, its world read through the one-pixel kind probe, its camera, and how a queued column's or row's
    // write reaches the staged column or row.
    private sealed partial class MasterSystemTileChangePrimitives(Portable2DMasterSystemTileChanges owner)
        : IZ80FamilyTileChangePrimitives, IZ80FamilyRowListPrimitives, IZ80FamilyRedrawQueuePrimitives
    {
        private Z80FamilyTileChangeLayout? layout;

        private Portable2DMasterSystemRam.WorldActivationBlock Activation => owner.ram.WorldActivation.Required();

        private Portable2DMasterSystemRam.CollisionBlock Box => owner.ram.Collision.Required();

        private Portable2DMasterSystemRam.TileChangeScratchBlock Scratch => owner.ram.TileChangeScratch.Required();

        private Portable2DMasterSystemRam.ColumnListBlock ColumnList => owner.ram.ColumnList.Required();

        public IZ80FamilyCodeBuilder Builder => owner.Builder;

        public Z80FamilyRedrawQueueLayout Queue => Layout.Queue;

        // Every write the queue holds holds its place: the routes that write a place again drop its writes first.
        public ushort? HoldsAllWhileZero => null;

        public void EmitStampEntry()
        {
        }

        // After the camera's commit, whose edges and redraws come first in the VBlank's budget, the drain takes a job.
        public void EmitAdmitDrain(string wait)
        {
            if (owner.DrainsAfterCamera)
            {
                owner.Context.Hardware.EmitAdmitVBlankJobOrReturn();
            }
        }

        public Z80FamilyQueueStamp? ColumnStamp => null;

        public Z80FamilyQueueStamp? RowStamp => null;

        // Built on the first read, so a Scene.Collect over worlds without collectibles, which answers 0, reads none.
        public Z80FamilyTileChangeLayout Layout => layout ??= owner.TileChangeLayout();

        // A repeating scene narrower than ResidentColumns holds a column at a second place a scene's width on (#3812);
        // a scene at least as wide as ResidentColumns, or one that shows once, holds each column at one place.
        public void EmitJumpWhenActiveWorldHeldOnce(string once)
        {
            if (owner.background.WorldSizes is not null)
            {
                Builder.LoadA(Activation.WidthLow);
                Builder.SubtractAImmediate(checked((byte)owner.camera.ResidentColumns));
                Builder.LoadA((ushort)(Activation.WidthLow + 1));
                Builder.SbcAImmediate(0);
                Builder.JumpRelative(0x30, once); // JR NC: active scene is at least ResidentColumns wide
            }

            if (owner.camera.MixesHorizontalRepeat)
            {
                owner.camera.EmitCarryWhenActiveSceneRepeats();
                Builder.JumpRelative(0x30, once); // JR NC: active scene shows once
            }
        }

        public bool QueriesReadFlags => owner.QueriesReadFlags;

        public bool ReadsTileChanges => owner.ReadsTileChanges;

        public bool AsksBoxQueries => owner.AsksBoxQueries;

        public bool WalksBoxRows => owner.WalksBoxRows;

        public Z80FamilyCollectibleLayout CollectibleLayout => owner.CollectibleLayout;

        // A change of a column the camera has queued goes into the staged column, and one of a row it has queued
        // replaces its write in the row's list: neither edge runs out of room.
        public string? RoomLabel => null;

        public void EmitByteExpressionToA(SdkByteExpression expression) => owner.Context.Expressions.EmitByteExpressionToA(expression);

        public void EmitWordExpressionToA(SdkWordExpression expression, bool highByte) =>
            owner.Context.Expressions.EmitWordExpressionToA(expression, highByte);

        public void EmitWordExpressionToDe(SdkWordExpression expression, int offset = 0) =>
            owner.Context.Expressions.EmitWordExpressionToDe(expression, offset);

        public void EmitWordExpressionToHl(SdkWordExpression expression, int offset = 0, bool keepDe = false) =>
            owner.Context.Expressions.EmitWordExpressionToHl(expression, offset, keepDe);

        public void EmitWorldBoxCorner(SdkWordExpression x, int xOffset, SdkWordExpression y, int yOffset)
        {
            owner.Context.Expressions.EmitWordExpressionToHl(y, yOffset);
            Builder.StoreHlAbsolute(Box.OriginYLow);
            owner.Context.Expressions.EmitWordExpressionToHl(x, xOffset);
        }

        public void EmitWorldBoxXWithYInDe(SdkWordExpression x, int xOffset)
        {
            Builder.StoreDeAbsolute(Box.OriginYLow);
            owner.Context.Expressions.EmitWordExpressionToHl(x, xOffset);
        }

        public void EmitWorldBoxYFromDe() =>
            Builder.StoreDeAbsolute(Box.OriginYLow);

        // The program's world's size, or the active world's when the worlds it activates differ in size (#2271).
        public void EmitJumpUnlessBelowWorldSize(bool rows, string outside)
        {
            if (owner.background.WorldSizes is not null)
            {
                var active = rows ? Activation.HeightLow : Activation.WidthLow;
                Builder.LoadA(active);
                Builder.LoadCFromA();
                Builder.LoadA((ushort)(active + 1));
                Builder.LoadBFromA();
                Builder.LoadAFromL();
                Builder.Emit(0x91); // SUB C
                Builder.LoadAFromH();
                Builder.Emit(0x98); // SBC A,B
                Builder.JumpRelative(0x30, outside); // JR NC
                return;
            }

            var size = rows ? owner.singleOrFirstMap!.Height : owner.singleOrFirstMap!.Width;
            Builder.LoadAFromL();
            Builder.SubtractAImmediate(checked((byte)(size & 0xFF)));
            Builder.LoadAFromH();
            Builder.SbcAImmediate(checked((byte)(size >> 8)));
            Builder.JumpRelative(0x30, outside); // JR NC
        }

        // The flags as the world holds them, through the one-pixel kind probe over every bit; 0 outside the world.
        public void EmitWorldFlags()
        {
            Builder.LoadHlAbsolute(Scratch.XLow);
            Builder.StoreHlAbsolute(Box.OriginXLow);
            Builder.LoadHlAbsolute(Scratch.YLow);
            Builder.StoreHlAbsolute(Box.OriginYLow);
            Builder.LoadDe(0);
            Builder.LoadAImmediate(0xFF);
            Builder.JumpAbsolute(0xCD, Portable2DMasterSystemCollision.KindProbeLabel); // CALL: carry and A = the flags
            Builder.Emit(0xD8); // RET C
            Builder.XorA();
            Builder.Emit(0xC9); // RET
        }

        // The world query routine over the box, with HL = its corner X, DE = its corner Y, B = width-1, C = height-1,
        // A = flags: StoreDeAbsolute on Z80 preserves A, B, C and HL.
        public void EmitCallWorldBox()
        {
            Builder.StoreDeAbsolute(Box.OriginYLow);
            Builder.Emit(0x51); // LD D,C
            Builder.Emit(0x58); // LD E,B
            Builder.JumpAbsolute(0xCD, Portable2DMasterSystemCollision.WorldBoxLabel); // CALL: carry for a hit
        }

        // The camera's X, which a camera query's screen X counts from.
        public void EmitCameraLeftToHl() => owner.camera.EmitPositionToHl(isX: true);

        public bool WorldBoxReturnsRelativeRow => true;

        public SdkAabbColumnWrap BoxColumnWrap => owner.BoxColumnWrap;

        // Wraps signed CornerXLow into [0, activeWidth * 8 - 1], stores it back into CornerXLow, and leaves HL = wrapped
        // CornerX and DE = activeWidth * 8 (pixel width). In a mixed program (unwrappedLabel != null), a shown-once
        // scene jumps to unwrappedLabel.
        public void EmitWrapCornerXAndPixelWidthToDe(string? unwrappedLabel)
        {
            if (unwrappedLabel is not null)
            {
                owner.camera.EmitCarryWhenActiveSceneRepeats();
                Builder.JumpAbsolute(0xD2, unwrappedLabel); // JP NC
            }

            Builder.LoadHlAbsolute(Scratch.CornerXLow);
            Builder.LoadAFromL();
            Builder.AndImmediate(7);
            Builder.LoadBFromA();
            for (var shift = 0; shift < 3; shift++)
            {
                Builder.Emit(0xCB, 0x2C); // SRA H
                Builder.Emit(0xCB, 0x1D); // RR L
            }

            owner.Context.Hardware.EmitHlModulo(
                owner.singleOrFirstMap!.Width,
                owner.background.WorldSizes is not null ? Activation.WidthLow : null,
                signed: true);
            Builder.Emit(0x29, 0x29, 0x29); // ADD HL,HL three times: the column's pixel
            Builder.LoadAFromL();
            Builder.Emit(0xB0); // OR B
            Builder.LoadLFromA();
            Builder.StoreHlAbsolute(Scratch.CornerXLow);

            Builder.PushHl();
            if (owner.background.WorldSizes is null)
            {
                Builder.LoadHl(checked((ushort)(owner.singleOrFirstMap!.Width * 8)));
            }
            else
            {
                Builder.LoadHlAbsolute(Activation.WidthLow);
                Builder.Emit(0x29, 0x29, 0x29); // ADD HL,HL three times
            }

            Builder.LoadDeFromHl();
            Builder.PopHl();
        }

        // The camera queues one column at a time and commits it at the next frame wait, before it queues another, so
        // one list holds it: its header alone, since its writes go into the staged column (StagesQueuedColumns).
        public Z80FamilyColumnListLayout Lists => new(
            ColumnList.List,
            ColumnList.List,
            0,
            Portable2DMasterSystemRam.ColumnListBlock.Free,
            ColumnList.ListLow,
            ColumnList.SourceLow,
            ColumnList.TargetColumn,
            ColumnList.Scratch,
            ColumnList.Tile,
            Scratch.SubColumn,
            Scratch.CellRow,
            Scratch.Left);

        // Every world the Master System activates has its own tables, whose source columns start at 0.
        public ushort? WorldOriginColumnLow => null;

        // Its camera's source columns count round the scene, whether it repeats or shows once.
        public bool QueuesColumnsPastWorld => false;

        public Z80FamilyQueuedEdges? QueuedColumns => null;

        // HL = the VDP command of the name-table row, in the queued column's name-table column TargetColumn.
        public void EmitColumnPlaceToHl(ushort firstRow, int y, string skip)
        {
            if (owner.StreamsRows)
            {
                // The row's name-table row from the camera's Y and the top slot, which wraps at 28 (#1503, #3374).
                owner.EmitFillRowSlot(firstRow, y, skip);
                EmitSlotCommandToHl();
            }
            else
            {
                Builder.LoadA(firstRow);
                if (y != 0)
                {
                    Builder.AddAImmediate(checked((byte)y));
                }

                Builder.CompareImmediate(checked((byte)owner.Rows));
                Builder.JumpRelative(0x30, skip); // JR NC: a row the column does not hold
                owner.camera.EmitAddImageRowToA();

                Builder.LoadLFromA();
                Builder.LoadHImmediate(0);
                for (var shift = 0; shift < 6; shift++)
                {
                    Builder.Emit(0x29); // ADD HL,HL
                }

                Builder.LoadA(ColumnList.TargetColumn);
                Builder.AddAFromA();
                Builder.Emit(0x85); // ADD A,L
                Builder.LoadLFromA();
                Builder.LoadDe(owner.Context.Hardware.VramWriteCommand(owner.Context.Hardware.NameTableVramAddress));
                Builder.AddHlDe();
            }
        }

        // HL = a world column, E = a world row: the one answer to which name-table place(s) show the cell now, if any
        // (#3389, #3812). The name table holds the rows the camera streams, counted from its Y, under a camera that
        // streams rows (#1503), else the world's rows from its image row (Portable2DMasterSystemCamera.ImageRow, #3635); and the
        // columns the camera holds (Portable2DMasterSystemCamera.EmitHeldColumnToA) under a camera that streams columns, else the
        // world's first 32, from the start where the image holds it (#3604, #3631). When a repeating scene is narrower
        // than ResidentColumns, queues every held place of the column and returns; otherwise leaves HL = the VDP
        // command of the cell's entry and falls through to AppendLabel.
        public void EmitResidentPlaceToHl()
        {
            if (owner.StreamsRows)
            {
                owner.EmitRowBelowTop(Builder.LoadAFromE);
                Builder.Emit(0xD0); // RET NC: a row the name table does not hold
                owner.EmitSlotOfRelativeRow();
            }
            else
            {
                Builder.LoadAFromE();
                Builder.CompareImmediate(checked((byte)owner.Rows));
                Builder.Emit(0xD0); // RET NC: a row the name table does not hold
                owner.camera.EmitAddImageRowToA();
            }

            Builder.LoadEFromA(); // E = name-table row

            if (!owner.StreamsColumns)
            {
                Builder.LoadAFromH();
                Builder.Emit(0xB7); // OR A
                Builder.Emit(0xC0); // RET NZ
                Builder.LoadAFromL();
                Builder.CompareImmediate(checked((byte)owner.Context.Hardware.NameTableColumns));
                Builder.Emit(0xD0); // RET NC: boot drew the world's first 32 columns
                owner.camera.EmitNameTableColumnToA();
                Builder.StoreA(ColumnList.TargetColumn);
                Builder.LoadAFromE();
                EmitSlotCommandToHl();
                return;
            }

            if (!owner.HoldsColumnCopies)
            {
                Builder.JumpAbsolute(0xCD, ResidentLabel); // CALL: keeps BC and DE
                Builder.Emit(0xD8); // RET C: the name table does not hold its column
                Builder.StoreA(ColumnList.TargetColumn);
                Builder.LoadAFromE();
                EmitSlotCommandToHl();
                return;
            }

            // Enqueue every place the name table holds the column (#3812), then return past AppendLabel.
            var copy = Builder.CreateLabel("collect_enqueue_copy");
            Builder.JumpAbsolute(0xCD, ResidentLabel); // CALL: keeps BC and DE; A = nt column, L = distance
            Builder.Emit(0xD8); // RET C: the name table does not hold its column
            Builder.Label(copy);
            Builder.StoreA(ColumnList.TargetColumn);
            Builder.PushHl(); // saves L (distance)
            Builder.LoadAFromE();
            EmitSlotCommandToHl(); // keeps C and DE
            Builder.PushDe(); // saves E (name-table row)
            Builder.JumpAbsolute(0xCD, Z80FamilyRedrawQueue.AppendLabel); // CALL: keeps C
            Builder.PopDe();
            Builder.PopHl();
            Builder.JumpAbsolute(0xCD, ResidentNextLabel); // CALL: keeps BC and DE
            Builder.JumpRelative(0x30, copy); // JR NC
            Builder.Emit(0xC9); // RET
        }

        // The camera queues one row at a time and commits it at the next frame wait, before it queues another, so one
        // list holds it: up to 32 tiles, one a name-table column. When a step queues a column and a row together, the
        // commit writes the row after the column and the row's span is taken after the X step (camera_apply steps X
        // before Y), so it holds the column's cells too: the row's list ends the shared cell right, and no cell crosses
        // into a column's list or needs its address.
        public Z80FamilyRowListLayout RowLists
        {
            get
            {
                var rows = owner.ram.CollectibleRows.Required();
                return new(
                    rows.List,
                    rows.List,
                    rows.ListLow,
                    rows.SourceRow,
                    rows.TargetRow,
                    rows.Span,
                    rows.LocalColumn,
                    rows.LocalColumnHigh,
                    rows.Joined,
                    rows.Capacity,
                    rows.CountLow,
                    null,
                    rows.TilesLow,
                    rows.SubRow);
            }
        }

        // The camera queues a row only once it committed the last.
        public Z80FamilyQueuedEdges? QueuedRows => null;

        public int RowListTiles => Portable2DMasterSystemRam.CollectibleRowsBlock.Entries;

        // One list holds the row the camera queued, which its commit writes before the next step queues another; a
        // cell of the column and the row queued together is in the row's list, which is written last.
        public int ColumnListTiles => 0;

        public int TilemapColumns => 32;

        // Under a column-streaming camera over a repeating scene, a queued or staged row's span counts its columns
        // round the active scene's width, so a column past the scene's edge (and every copy of a column in a scene
        // narrower than ResidentColumns, #3812) joins the row's list.
        public bool SpanCountsRound => owner.StreamsColumns && owner.camera.Features.RepeatsAnySceneHorizontally;

        // HL = local column, DE = span's first column: leaves HL = distance counted round active width and DE = active
        // width. Over a non-repeating scene in a mixed program, every wrapped offset outside [0, width) is cleared
        // right after RowLists.EmitCommitted by StageBlankOutsideLabel (BlanksStagedColumns is always true when
        // ShowsAnySceneOnce && WritesEdges && StagesRows), and RowListTiles = 32 holds a whole row, so one wrap path
        // covers both. Keeps BC.
        public void EmitCountColumnRound()
        {
            Builder.Emit(0xB7); // OR A
            Builder.Emit(0xED, 0x52); // SBC HL,DE
            owner.Context.Hardware.EmitHlModulo(
                owner.singleOrFirstMap!.Width,
                owner.background.WorldSizes is not null ? Activation.WidthLow : null,
                signed: true);
        }

        public void EmitTilemapAddressToHl()
        {
            Builder.LoadAFromE();
            EmitSlotCommandToHl();
        }

        // Under a column-streaming camera over repeating scenes, the queued row's span is the held columns, which may
        // wrap or hold a column at more than one place (#3812): resolve through collect_resident / collect_resident_next
        // and join each held place into the waiting row's list.
        public void EmitJumpWhenCursorsHoldColumn(string join)
        {
            if (!SpanCountsRound)
            {
                return;
            }

            Builder.LoadHlAbsolute(ColumnList.SourceLow);
            Builder.JumpAbsolute(0xCD, ResidentLabel); // CALL: keeps BC and DE
            Builder.Emit(0xD8); // RET C: outside the held columns (and the queued row's span)
            if (!owner.HoldsColumnCopies)
            {
                Builder.JumpAbsolute(join); // JP: A = name-table column
                return;
            }

            var copy = Builder.CreateLabel("collect_enqueue_row_copy");
            Builder.Label(copy);
            Builder.PushHl(); // saves L (distance)
            Builder.JumpAbsolute(0xCD, join); // CALL: keeps C, joins row list and sets Rows.Joined
            Builder.PopHl();
            Builder.JumpAbsolute(0xCD, ResidentNextLabel); // CALL: keeps BC and DE
            Builder.JumpRelative(0x30, copy); // JR NC
            Builder.Emit(0xC9); // RET
        }

        // A = a name-table row, TargetColumn = a name-table column: HL = the VDP command of their entry, each row 64
        // bytes on. Keeps C and DE.
        private void EmitSlotCommandToHl()
        {
            var nameTableWrite = owner.Context.Hardware.VramWriteCommand(owner.Context.Hardware.NameTableVramAddress);
            Builder.Emit(0x0F); // RRCA
            Builder.Emit(0x0F); // RRCA
            Builder.LoadHFromA();
            Builder.AndImmediate(0xC0);
            Builder.LoadLFromA();
            Builder.LoadA(ColumnList.TargetColumn);
            Builder.AddAFromA();
            Builder.Emit(0xB5); // OR L
            Builder.LoadLFromA();
            Builder.LoadAFromH();
            Builder.AndImmediate(0x3F);
            Builder.OrImmediate(checked((byte)(nameTableWrite >> 8)));
            Builder.LoadHFromA();
        }

        // DE = the VDP command of an entry in a row the camera staged, A = its tile: the staged row's byte of that name-table
        // column. The staged row is 32-aligned, so the byte lies in one page. Keeps HL and C.
        public void EmitRowListWriteAtDe()
        {
            Builder.LoadBFromA();
            Builder.LoadAFromE();
            Builder.AndImmediate(0x3E);
            Builder.Emit(0x0F); // RRCA: the name-table column
            Builder.AddAImmediate(checked((byte)(owner.ram.StagedRow.Required().Start & 0xFF)));
            Builder.LoadEFromA();
            Builder.LoadDImmediate(checked((byte)(owner.ram.StagedRow.Required().Start >> 8)));
            Builder.LoadAFromB();
            Builder.Emit(0x12); // LD (DE),A
        }

        // The camera stages a column when its step queues it (Portable2DMasterSystemCamera.EmitStageEdgeColumn).
        public bool StagesQueuedColumns => true;

        // HL = the VDP command of an entry in the queued column, C = its tile: the staged column's byte of that
        // name-table row, the command's bits 6 to 10. The staged column lies in one page. Keeps C.
        public void EmitStagedColumnWrite()
        {
            Builder.LoadAFromL();
            Builder.Emit(0x07); // RLCA
            Builder.Emit(0x07); // RLCA
            Builder.AndImmediate(0x03);
            Builder.LoadEFromA(); // the row's low two bits
            Builder.LoadAFromH();
            Builder.AndImmediate(0x07);
            Builder.AddAFromA();
            Builder.AddAFromA();
            Builder.Emit(0xB3); // OR E: the name-table row
            Builder.AddAImmediate(checked((byte)(owner.ram.StagedColumn.Required().Start & 0xFF)));
            Builder.LoadLFromA();
            Builder.LoadHImmediate(checked((byte)(owner.ram.StagedColumn.Required().Start >> 8)));
            Builder.Emit(0x71); // LD (HL),C
        }

        // DE = the VDP command, A = the tile.
        public void EmitTilemapWriteAtDe()
        {
            Builder.LoadBFromA();
            owner.Context.Hardware.EmitVdpControlWordFromDe();
            Builder.LoadAFromB();
            owner.Context.Hardware.EmitVdpTileEntryFromA();
        }
    }
}
