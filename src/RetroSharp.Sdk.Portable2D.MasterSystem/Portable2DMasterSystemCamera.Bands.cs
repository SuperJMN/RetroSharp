namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.Core;
using RetroSharp.MasterSystem;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Tiled;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;
using Scroll = RetroSharp.MasterSystem.Lowering.MasterSystemLoweringMemory.VBlankScroll;

// Bands of the background that move across at a speed of their own, by register 8 at their first lines. A table in the
// cartridge says for each scene who moves each of its rows, the scene or a band, and RAM holds the answer for the rows of
// the name table. Every question about a row reads it: the lines of the splits, the cells of a column, and the position a
// whole row is staged from. The rows above the scene are its first's, and those below it the scene's.
public sealed partial class Portable2DMasterSystemCamera
{
    private const string BandsLabel = "camera_bands";
    private const string BandsResetLabel = "camera_bands_reset";
    private const string BandColumnsLabel = "camera_band_columns";
    private const string BandCellsLabel = "camera_band_cells";
    private const string BandRowsLabel = "camera_band_rows";
    private const string BandRowLabel = "camera_band_row";
    private const string BandPositionLabel = "camera_band_position";
    private const string BandRowPositionLabel = "camera_band_row_position";

    private IReadOnlyList<(int Id, MasterSystemWorld World, BandWork Work)> Scenes => scenes ??=
    [
        .. from scene in background.Video.ActivatesWorlds
               ? background.Video.ActivatedWorlds.Select(scene => (scene.Id, scene.Tiled.World))
               : world is null ? [] : [(0, world)]
           select (scene.Item1, scene.Item2, new BandWork(scene.Item2.Bands)),
    ];

    private IReadOnlyList<(int Id, MasterSystemWorld World, BandWork Work)>? scenes;

    // A band that lies whole above its scene shows nowhere.
    internal bool HasBands => IsUsed && Scenes.Any(scene => scene.Work.Splits != 0);

    /// <summary>The most lines at which a frame changes register 8 (<see cref="MasterSystemMachineExtension.ScrollSplits"/>).</summary>
    internal int ScrollSplits => HasBands ? Scenes.Max(scene => scene.Work.Splits) : 0;

    private int MostBands => Scenes.Max(scene => scene.World.Bands.Count);

    private Portable2DMasterSystemRam.BandsBlock Bands => ram.Bands.Required();

    // The name table's rows by who moves them, which lie a fixed distance past the staged column's tiles in their page.
    private ushort RowMovers => ram.StagedColumn.Required().Movers;

    private static string SceneMoversLabel(int id) => $"camera_band_movers_{id}";

    private void ReserveBands()
    {
        if (HasBands)
        {
            ram.ReserveBands(ramAllocator, MostBands, Scenes.Max(scene => scene.Work.Cells));
        }
    }

    private void EmitBandRoutines(MasterSystemLoweringContext context)
    {
        EmitBandsRoutine(context);
        EmitBandsResetRoutine();
        EmitBandColumnsRoutine();
        EmitBandCellsRoutine();
        EmitBandRowRoutines();
        EmitBandPositionRoutines();
        foreach (var (id, scene, work) in Scenes.Where(scene => scene.World.Bands.Count != 0))
        {
            builder.Label(SceneMoversLabel(id));
            builder.Emit([.. from row in Enumerable.Range(0, Math.Min(scene.Height, byte.MaxValue))
                             select (byte)LayerStrip.At(work.Strips, row).Mover]);
        }
    }

    // The active scene's part of a routine, for each scene with bands, and then past it. A scene without bands does nothing.
    private void EmitForActiveBands(Action<int, MasterSystemWorld> emit)
    {
        var done = builder.CreateLabel("camera_bands_scene_done");
        foreach (var (id, scene, _) in Scenes.Where(scene => scene.World.Bands.Count != 0))
        {
            var other = builder.CreateLabel("camera_bands_scene_other");
            if (activatesWorlds)
            {
                builder.LoadA(Activation.ActiveWorld);
                builder.CompareImmediate((byte)id);
                builder.JumpAbsolute(0xC2, other); // JP NZ
            }

            emit(id, scene);
            builder.JumpAbsolute(done);
            builder.Label(other);
        }

        builder.Label(done);
    }

    // The bands' positions for the camera's, when it moved across, and the splits down the screen: register 8 from the line
    // of each row that another moves than the row above it.
    private void EmitBandsRoutine(MasterSystemLoweringContext context)
    {
        var placed = $"{BandsLabel}_placed";
        var row = $"{BandsLabel}_row";
        var next = $"{BandsLabel}_next";
        var inRing = $"{BandsLabel}_in_ring";
        builder.Label(BandsLabel);
        builder.LoadHlAbsolute(Cam.XLow);
        builder.LoadDeAbsolute(Bands.PlacedX);
        builder.Emit(0xB7);       // OR A
        builder.Emit(0xED, 0x52); // SBC HL,DE
        builder.JumpAbsolute(0xCA, placed); // JP Z
        builder.LoadHlAbsolute(Cam.XLow);
        builder.StoreHlAbsolute(Bands.PlacedX);
        builder.StoreHlAbsolute(Bands.Mover(0));
        EmitForActiveBands((_, scene) =>
        {
            foreach (var (band, index) in scene.Bands.Select((band, index) => (band, index)))
            {
                context.Expressions.EmitRuntime(band.X.Place(Word(Bands.PlacedX), Word(Bands.Mover(index + 1)), Bands.Placing));
            }
        });
        builder.Label(placed);

        if (Features.StreamsRows)
        {
            builder.LoadA(Cam.TopSlot);
            builder.AddAImmediate((byte)RowMovers);
        }
        else
        {
            builder.LoadAImmediate((byte)RowMovers);
        }

        builder.LoadLFromA();
        builder.LoadHImmediate((byte)(RowMovers >> 8));
        builder.LoadDFromHl(); // D = who moves the row
        EmitRegister8ToA();
        builder.StoreA(Scroll.Register8);
        builder.PushHl();
        context.Video.EmitStartScrollSplits();
        builder.PopHl();
        if (Features.StreamsRows)
        {
            builder.LoadA(Cam.YLow);
            builder.AndImmediate(7);
            builder.Emit(0xED, 0x44); // NEG
            builder.AddAImmediate((byte)(profile.WindowY + 8));
        }
        else
        {
            builder.LoadAImmediate((byte)(profile.WindowY + 8));
        }

        builder.LoadCFromA(); // C = the scanline of the second row
        builder.Emit(0x06, (byte)VisibleRows); // LD B,n
        builder.Label(row);
        builder.Emit(0x2C); // INC L
        builder.LoadAFromL();
        builder.CompareImmediate((byte)(RowMovers + NameTableRows));
        builder.JumpRelative(0x20, inRing); // JR NZ
        builder.Emit(0x2E, (byte)RowMovers); // LD L,n
        builder.Label(inRing);
        builder.LoadAFromHl();
        builder.Emit(0xBA); // CP D
        builder.JumpRelative(0x28, next); // JR Z
        builder.LoadDFromA();
        builder.PushHl();
        builder.PushBc();
        EmitRegister8ToA();
        context.Video.EmitScrollSplit();
        builder.PopBc();
        builder.PopHl();
        builder.Label(next);
        builder.LoadAFromC();
        builder.AddAImmediate(8);
        builder.LoadCFromA();
        builder.DecrementBJumpIfNotZero(row);
        builder.Emit(0xC9); // RET

        static RuntimeWord Word(ushort address) => new(address, (ushort)(address + 1));

        // A = register 8 for the position of mover D. Keeps the others.
        void EmitRegister8ToA()
        {
            builder.PushHl();
            builder.LoadAFromD();
            builder.JumpAbsolute(0xCD, BandPositionLabel); // CALL
            builder.LoadAFromHl();
            builder.PopHl();
            builder.Emit(0xED, 0x44); // NEG
            builder.AddAImmediate((byte)profile.WindowX);
        }
    }

    // After the camera was put somewhere: who moves every row, the bands' positions and the splits, for a name table that
    // holds or is about to hold every column of them.
    private void EmitBandsResetRoutine()
    {
        var held = $"{BandsResetLabel}_held";
        builder.Label(BandsResetLabel);
        builder.JumpAbsolute(0xCD, BandRowsLabel); // CALL
        builder.LoadA(Cam.XLow);
        builder.Emit(0x2F); // CPL: another position than the camera's
        builder.StoreA(Bands.PlacedX);
        builder.JumpAbsolute(0xCD, ScrollLabel); // CALL
        builder.LoadHl(Bands.Mover(0));
        builder.Emit(0x06, (byte)(MostBands + 1)); // LD B,n
        builder.Label(held);
        EmitPositionColumnToDe();
        builder.Emit(0x73); // LD (HL),E
        builder.IncrementHl();
        builder.Emit(0x72); // LD (HL),D
        builder.IncrementHl();
        builder.DecrementBJumpIfNotZero(held);
        EmitClearBandCells();
        builder.Emit(0xC9); // RET
    }

    private void EmitClearBandCells()
    {
        builder.XorA();
        builder.StoreA(Bands.Count);
        builder.StoreA(Bands.SecondColumn);
        builder.LoadHl(Bands.Cells);
        builder.StoreHlAbsolute(Bands.NextCell);
    }

    // HL = a mover: DE = the column its position is in, and HL = where its held column lies.
    private void EmitPositionColumnToDe()
    {
        builder.LoadEFromHl();
        builder.IncrementHl();
        builder.LoadDFromHl();
        builder.IncrementHl();
        for (var shift = 0; shift < 3; shift++)
        {
            builder.Emit(0xCB, 0x2A); // SRA D
            builder.Emit(0xCB, 0x1B); // RR E
        }
    }

    // The columns each band's own position brought into view since the name table took its last, listed for the commit. They
    // go through the staged column before the scene's own takes it.
    private void EmitBandColumnsRoutine()
    {
        var band = $"{BandColumnsLabel}_band";
        var column = $"{BandColumnsLabel}_column";
        var next = $"{BandColumnsLabel}_next";
        var back = $"{BandColumnsLabel}_back";
        var found = $"{BandColumnsLabel}_found";
        var blank = $"{BandColumnsLabel}_blank";
        var staged = $"{BandColumnsLabel}_staged";
        builder.Label(BandColumnsLabel);
        builder.LoadAImmediate(1);
        builder.Label(band);
        builder.StoreA(Bands.Band);
        builder.Label(column);
        builder.LoadA(Bands.Band);
        builder.JumpAbsolute(0xCD, BandPositionLabel); // CALL
        EmitPositionColumnToDe();
        builder.Emit(0x4E); // LD C,(HL)
        builder.IncrementHl();
        builder.Emit(0x46); // LD B,(HL): BC = the column held
        builder.LoadAFromE();
        builder.SubtractAFromC(); // at most two columns
        builder.JumpAbsolute(0xCA, next); // JP Z
        builder.LoadDe((ushort)Plan.Columns.LeadingEdge);
        builder.JumpAbsolute(0xFA, back); // JP M
        builder.Emit(0x03); // INC BC
        builder.JumpRelative(0x18, found); // JR
        builder.Label(back);
        builder.LoadDe((ushort)Plan.Columns.TrailingEdge);
        builder.Emit(0x0B); // DEC BC
        builder.Label(found);
        builder.Emit(0x70); // LD (HL),B
        builder.DecrementHl();
        builder.Emit(0x71); // LD (HL),C
        builder.Emit(0x60); // LD H,B
        builder.Emit(0x69); // LD L,C
        builder.AddHlDe();
        builder.LoadAFromL();
        EmitStoreBandPlace();
        if (tilemapWrites is { HoldsScenePrints: true } prints)
        {
            builder.PushHl();
            builder.LoadAFromL();
            builder.AndImmediate((byte)(Plan.Columns.RingCells - 1));
            prints.EmitForgetColumnCall();
            builder.PopHl();
        }

        EmitLoadWidthToDe();
        builder.PushHl();
        builder.Emit(0xB7);       // OR A
        builder.Emit(0xED, 0x52); // SBC HL,DE: carry for a column of the scene
        builder.PopHl();
        builder.JumpRelative(0x30, blank); // JR NC
        builder.JumpAbsolute(0xCD, StageColumnLabel); // CALL
        builder.JumpRelative(0x18, staged); // JR
        builder.Label(blank);
        builder.JumpAbsolute(0xCD, StageBlankColumnLabel); // CALL
        builder.Label(staged);
        builder.LoadA(Bands.Band);
        builder.JumpAbsolute(0xCD, BandCellsLabel); // CALL
        builder.JumpAbsolute(column);
        builder.Label(next);
        builder.LoadA(Bands.Band);
        builder.IncrementA();
        builder.CompareImmediate((byte)(MostBands + 1));
        builder.JumpAbsolute(0xDA, band); // JP C
        builder.Emit(0xC9); // RET
    }

    // A = a row of the name table: to the label when another than the mover whose column is being written moves it.
    internal void EmitJumpIfRowStays(string stays)
    {
        builder.AddAImmediate((byte)RowMovers);
        builder.LoadLFromA();
        builder.LoadHImmediate((byte)(RowMovers >> 8));
        builder.LoadA(Bands.Band);
        builder.Emit(0xBE); // CP (HL)
        builder.JumpRelative(0x20, stays); // JR NZ
    }

    // A = a column, by its low byte: its two bytes in a row of the name table, for the cells listed next.
    private void EmitStoreBandPlace()
    {
        builder.AndImmediate((byte)(Plan.Columns.RingCells - 1));
        builder.AddAFromA();
        builder.StoreA(Bands.Place);
    }

    // In the stage, where nothing changes the scene's staged column any more: its cells in the rows the scene moves.
    private void EmitStageSceneCells()
    {
        var left = builder.CreateLabel("camera_scene_cells_left");
        var place = builder.CreateLabel("camera_scene_cells_place");
        var none = builder.CreateLabel("camera_scene_cells_none");
        builder.LoadA(CamEdges.PendingColumn);
        builder.Emit(0xB7); // OR A
        builder.JumpRelative(0x28, none); // JR Z
        builder.DecrementA();
        builder.JumpRelative(0x20, left); // JR NZ
        EmitTileOfX(Plan.Columns.LeadingEdge);
        builder.JumpRelative(0x18, place); // JR
        builder.Label(left);
        EmitTileOfX(Plan.Columns.TrailingEdge);
        builder.Label(place);
        EmitStoreBandPlace();
        builder.XorA();
        builder.JumpAbsolute(0xCD, BandCellsLabel); // CALL
        builder.Label(none);
        builder.LoadA(Bands.Count);
        builder.SubtractAImmediate((byte)(NameTableRows + 1));
        builder.SbcAFromA();
        builder.Emit(0x2F); // CPL: 0 for the cells of one column at most
        builder.StoreA(Bands.SecondColumn);
    }

    // A = a mover: lists the staged column's cells in its rows of those the column holds, each as the bytes the VDP takes:
    // its write command, its tile and its attributes. The program's own tiles may lie in the other rows.
    private void EmitBandCellsRoutine()
    {
        var find = $"{BandCellsLabel}_find";
        var done = $"{BandCellsLabel}_done";
        var run = $"{BandCellsLabel}_run";
        builder.Label(BandCellsLabel);
        builder.LoadDFromA();
        var rows = EmitColumnFirstRowToA();
        builder.LoadEFromA();
        EmitColumnRowsToB(rows);
        if (Features.StreamsRows)
        {
            // Past the name table's last row, the others go on from its first.
            builder.LoadAImmediate((byte)NameTableRows);
            builder.Emit(0x93); // SUB E
            builder.CompareB();
            builder.JumpRelative(0x30, run); // JR NC
            builder.Emit(0x4F); // LD C,A
            builder.LoadAFromB();
            builder.Emit(0x91); // SUB C
            builder.Emit(0x41); // LD B,C
            builder.PushAf();
            builder.PushDe();
            builder.JumpAbsolute(0xCD, run); // CALL
            builder.PopDe();
            builder.PopAf();
            builder.LoadBFromA();
            builder.Emit(0x1E, 0); // LD E,0
        }

        builder.Label(run); // D = the mover, E = the first of B rows
        builder.LoadAFromE();
        builder.AddAImmediate((byte)RowMovers);
        builder.LoadLFromA();
        builder.LoadHImmediate((byte)(RowMovers >> 8));
        builder.Emit(0x48);    // LD C,B
        builder.Emit(0x06, 0); // LD B,0
        builder.LoadAFromD();
        builder.LoadDeAbsolute(Bands.NextCell);
        builder.Label(find);
        builder.Emit(0xED, 0xB1); // CPIR
        builder.JumpRelative(0x20, done); // JR NZ
        builder.PushAf();
        builder.PushHl();
        builder.LoadAFromL();
        builder.DecrementA();
        builder.Emit(0x0F, 0x0F); // RRCA twice: the row's low bits over the column's, and the others at the bottom
        builder.LoadBFromA();
        builder.AndImmediate(0xC0);
        builder.LoadHl(Bands.Place);
        builder.OrAFromHl();
        EmitStoreAToDe();
        builder.LoadAFromB();
        builder.AndImmediate(7);
        builder.AddAImmediate((byte)(NameTableWrite >> 8));
        EmitStoreAToDe();
        builder.PopHl();
        builder.PushHl();
        builder.LoadAFromL();
        builder.SubtractAImmediate((byte)(RowMovers - StagedColumnStart + 1));
        builder.LoadLFromA();
        builder.LoadAFromHl();
        EmitStoreAToDe();
        hardware.EmitTileAttributeToA();
        EmitStoreAToDe();
        builder.LoadHl(Bands.Count);
        builder.Emit(0x34); // INC (HL)
        builder.Emit(0x06, 0); // LD B,0
        builder.PopHl();
        builder.PopAf();
        builder.JumpAbsolute(0xEA, find); // JP PE: rows left
        builder.Label(done);
        builder.StoreDeAbsolute(Bands.NextCell);
        builder.Emit(0xC9); // RET

        void EmitStoreAToDe()
        {
            builder.Emit(0x12); // LD (DE),A
            builder.Emit(0x13); // INC DE
        }
    }

    // In the commit: the cells of every mover's columns.
    private void EmitWriteBandCells(string none)
    {
        var cell = $"{CommitLabel}_cell";
        builder.LoadA(Bands.Count);
        builder.Emit(0xB7); // OR A
        builder.JumpRelative(0x28, none); // JR Z
        builder.AddAFromA();
        builder.AddAFromA();
        builder.LoadBFromA(); // B = their bytes
        builder.LoadHl(Bands.Cells);
        hardware.EmitVdpCellsFromHlB(cell);
        EmitClearBandCells();
        if (HasColumnLists)
        {
            tileChanges!.ColumnLists!.EmitClear();
        }
    }

    // camera_band_rows: who moves each row of the name table. camera_band_row: who moves the scene's row HL, a signed word,
    // for the name table's row C.
    private void EmitBandRowRoutines()
    {
        var row = $"{BandRowsLabel}_row";
        var inRing = $"{BandRowsLabel}_in_ring";
        builder.Label(BandRowsLabel);
        if (Features.StreamsRows)
        {
            EmitCameraTopRowToHl();
            builder.LoadA(Cam.TopSlot);
        }
        else
        {
            builder.XorA();
            EmitSubtractImageRowFromA();
            EmitSignedAToHl();
            builder.XorA();
        }

        builder.LoadCFromA();
        builder.Emit(0x06, (byte)NameTableRows); // LD B,n
        builder.Label(row);
        builder.PushBc();
        builder.PushHl();
        builder.JumpAbsolute(0xCD, BandRowLabel); // CALL
        builder.PopHl();
        builder.PopBc();
        builder.IncrementHl();
        builder.Emit(0x0C); // INC C
        builder.LoadAFromC();
        builder.CompareImmediate((byte)NameTableRows);
        builder.JumpRelative(0x20, inRing); // JR NZ
        builder.Emit(0x0E, 0); // LD C,0
        builder.Label(inRing);
        builder.DecrementBJumpIfNotZero(row);
        builder.Emit(0xC9); // RET

        var first = $"{BandRowLabel}_first";
        var read = $"{BandRowLabel}_read";
        var scene = $"{BandRowLabel}_scene";
        var store = $"{BandRowLabel}_store";
        builder.Label(BandRowLabel);
        builder.Emit(0x06, 0); // LD B,0: no row of a scene without bands
        EmitForActiveBands((id, shown) =>
        {
            builder.LoadDeLabel(SceneMoversLabel(id));
            builder.Emit(0x06, (byte)Math.Min(shown.Height, byte.MaxValue)); // LD B,n
        });
        builder.LoadAFromB();
        builder.Emit(0xB7); // OR A
        builder.JumpRelative(0x28, scene); // JR Z
        builder.Emit(0xCB, 0x7C); // BIT 7,H
        builder.JumpRelative(0x20, first); // JR NZ: above the scene
        builder.LoadAFromH();
        builder.Emit(0xB7); // OR A
        builder.JumpRelative(0x20, scene); // JR NZ
        builder.LoadAFromL();
        builder.CompareB();
        builder.JumpRelative(0x38, read); // JR C
        builder.Label(scene);
        builder.XorA();
        builder.JumpRelative(0x18, store); // JR
        builder.Label(first);
        builder.LoadHl(0);
        builder.Label(read);
        builder.AddHlDe();
        builder.LoadAFromHl();
        builder.Label(store);
        builder.LoadBFromA();
        builder.LoadAFromC();
        builder.AddAImmediate((byte)RowMovers);
        builder.LoadLFromA();
        builder.LoadHImmediate((byte)(RowMovers >> 8));
        builder.Emit(0x70); // LD (HL),B
        builder.Emit(0xC9); // RET
    }

    private void EmitSignedAToHl()
    {
        builder.LoadLFromA();
        builder.AddAFromA();
        builder.SbcAFromA(); // $FF for a negative one
        builder.LoadHFromA();
    }

    // The step crossed into a row: who moves it. The row counts from the camera's top, and the slot holds its place.
    private void EmitBandRowCrossed(int offset, ushort slot)
    {
        EmitCameraTopRowToHl();
        builder.LoadDe((ushort)offset);
        builder.AddHlDe();
        builder.LoadA(slot);
        builder.LoadCFromA();
        builder.JumpAbsolute(0xCD, BandRowLabel); // CALL
    }

    // camera_band_position: HL = the place of mover A, its position first. Keeps BC and DE. camera_band_row_position: the
    // position of who moves the name table's row A, and the scene's column the staged row starts at for it.
    private void EmitBandPositionRoutines()
    {
        builder.Label(BandPositionLabel);
        builder.AddAFromA();
        builder.AddAFromA();
        builder.AddAImmediate((byte)Bands.Mover(0));
        builder.LoadLFromA();
        builder.LoadAImmediate((byte)(Bands.Mover(0) >> 8));
        builder.AdcAImmediate(0);
        builder.LoadHFromA();
        builder.Emit(0xC9); // RET

        builder.Label(BandRowPositionLabel);
        builder.AddAImmediate((byte)RowMovers);
        builder.LoadLFromA();
        builder.LoadHImmediate((byte)(RowMovers >> 8));
        builder.LoadAFromHl();
        builder.JumpAbsolute(0xCD, BandPositionLabel); // CALL
        builder.LoadAFromHlIncrement();
        builder.Emit(0x66); // LD H,(HL)
        builder.LoadLFromA();
        builder.StoreHlAbsolute(Bands.RowX);
        EmitHlPixelsToCells();
        builder.LoadDe((ushort)Plan.Columns.TrailingEdge);
        builder.AddHlDe();
        hardware.EmitHlModulo(Plan.Columns.SourceCells, RuntimeWidth, signed: true);
        builder.StoreHlAbsolute(Bands.RowLeft);
        builder.Emit(0xC9); // RET
    }

    // What the row being staged shows from: who moves it, or the camera in a program without bands.
    private ushort RowLeftSource => HasBands ? Bands.RowLeft : CamEdges.LeftSource;

    private void EmitRowTileOfX(int offset)
    {
        if (HasBands)
        {
            builder.LoadA(Bands.RowX);
            EmitTileOfA(offset);
        }
        else
        {
            EmitTileOfX(offset);
        }
    }

    private void EmitRowLeftTileToHl()
    {
        if (HasBands)
        {
            builder.LoadHlAbsolute(Bands.RowX);
            EmitHlPixelsToCells();
        }
        else
        {
            EmitCameraLeftTileToHl();
        }
    }

    // The column of the scene's picture that a row's mover starts at, for the image a scene starts with.
    private static int StartColumn(MasterSystemWorld world, int row, SdkCameraStreamingFeatures features)
    {
        var start = Start(world, features).Column;
        return LayerStrip.At(new BandWork(world.Bands).Strips, row).Band is { } band ? (int)(band.X.At(start * 8) >> 3) : start;
    }
}
