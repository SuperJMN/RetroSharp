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

// The bands of Portable2DZ80FamilyBands on this console: register 8 from their first lines on, and the cells of a column as
// the bytes the VDP takes. RAM holds the rows' movers a fixed distance past the staged column's tiles, in their page.
public sealed partial class Portable2DMasterSystemCamera
{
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

    private void ReserveBands()
    {
        if (HasBands)
        {
            ram.ReserveBands(ramAllocator, MostBands, Scenes.Max(scene => scene.Work.Cells));
        }
    }

    private Portable2DZ80FamilyBands FamilyBands => familyBands ??= new(new BandPrimitives(this));

    private Portable2DZ80FamilyBands? familyBands;

    private MasterSystemLoweringContext bandContext = null!;

    private void EmitBandRoutines(MasterSystemLoweringContext context)
    {
        bandContext = context;
        FamilyBands.EmitRoutines();
        EmitBandRowPositionRoutine();
    }

    internal void EmitJumpIfRowStays(string stays) => FamilyBands.EmitJumpIfRowStays(stays);

    private sealed class BandPrimitives(Portable2DMasterSystemCamera camera) : IPortable2DZ80FamilyBandPrimitives
    {
        public IZ80FamilyCodeBuilder Builder => camera.builder;

        public IReadOnlyList<Portable2DZ80FamilyBandScene> Scenes { get; } =
        [
            .. camera.Scenes.Where(scene => scene.World.Bands.Count != 0)
                .Select(scene => new Portable2DZ80FamilyBandScene(scene.Id, scene.World.Height, scene.World.Bands)),
        ];

        public ushort? ActiveScene => camera.activatesWorlds ? camera.Activation.ActiveWorld : null;

        public Portable2DZ80FamilyBandState State => camera.Bands.State(camera.RowMovers);

        public int RingRows => camera.NameTableRows;

        public int VisibleRows => camera.VisibleRows + 1;

        public int TrailingColumn => camera.Plan.Columns.TrailingEdge;

        public int LeadingColumn => camera.Plan.Columns.LeadingEdge;

        public void EmitRuntime(RuntimeRoutine routine) => camera.bandContext.Expressions.EmitRuntime(routine);

        public void EmitCameraXToHl() => Builder.LoadHlAbsolute(camera.Cam.XLow);

        public void EmitTopRowToA()
        {
            if (camera.Features.StreamsRows)
            {
                Builder.LoadA(camera.Cam.TopSlot);
            }
            else
            {
                Builder.XorA();
            }
        }

        public void EmitSecondRowLineToA()
        {
            if (!camera.Features.StreamsRows)
            {
                Builder.LoadAImmediate((byte)(camera.profile.WindowY + 8));
                return;
            }

            Builder.LoadA(camera.Cam.YLow);
            Builder.AndImmediate(7);
            Builder.Emit(0xED, 0x44); // NEG
            Builder.AddAImmediate((byte)(camera.profile.WindowY + 8));
        }

        public void EmitStartPicture()
        {
            EmitRegister8ToA();
            Builder.StoreA(Scroll.Register8);
            camera.bandContext.Video.EmitStartScrollSplits();
        }

        public void EmitSplit()
        {
            EmitRegister8ToA();
            camera.bandContext.Video.EmitScrollSplit();
        }

        // A = register 8 for the position of mover D.
        private void EmitRegister8ToA()
        {
            camera.FamilyBands.EmitPositionOfDToA();
            Builder.Emit(0xED, 0x44); // NEG
            Builder.AddAImmediate((byte)camera.profile.WindowX);
        }

        public void EmitFirstRowToHlAndA()
        {
            if (camera.Features.StreamsRows)
            {
                camera.EmitCameraTopRowToHl();
                Builder.LoadA(camera.Cam.TopSlot);
                return;
            }

            Builder.XorA();
            camera.EmitSubtractImageRowFromA();
            Builder.LoadLFromA();
            Builder.AddAFromA();
            Builder.SbcAFromA(); // $FF for a negative one
            Builder.LoadHFromA();
            Builder.XorA();
        }

        // The column goes through the staged column before the scene's own takes it.
        public void EmitColumnEntered()
        {
            var blank = $"{Portable2DZ80FamilyBands.ColumnsLabel}_blank";
            var staged = $"{Portable2DZ80FamilyBands.ColumnsLabel}_staged";
            Builder.LoadAFromL();
            camera.EmitStoreBandPlace();
            if (camera.tilemapWrites is { HoldsScenePrints: true } prints)
            {
                Builder.PushHl();
                Builder.LoadAFromL();
                Builder.AndImmediate((byte)(camera.Plan.Columns.RingCells - 1));
                prints.EmitForgetColumnCall();
                Builder.PopHl();
            }

            camera.EmitLoadWidthToDe();
            Builder.PushHl();
            Builder.Emit(0xB7);       // OR A
            Builder.Emit(0xED, 0x52); // SBC HL,DE: carry for a column of the scene
            Builder.PopHl();
            Builder.JumpRelative(0x30, blank); // JR NC
            Builder.Call(StageColumnLabel);
            Builder.JumpRelative(0x18, staged); // JR
            Builder.Label(blank);
            Builder.Call(StageBlankColumnLabel);
            Builder.Label(staged);
            Builder.LoadA(camera.Bands.Band);
            Builder.Call(Portable2DZ80FamilyBands.CellsLabel);
        }

        public void EmitAfterColumn(string again, string next) => Builder.JumpAbsolute(again);

        public void EmitStagedRowToA() => stagedRows = camera.EmitColumnFirstRowToA();

        public void EmitStagedRowsToB() => camera.EmitColumnRowsToB(stagedRows);

        private int stagedRows;

        public void EmitFindRow(string find, string none)
        {
            Builder.Emit(0x06, 0);    // LD B,0
            Builder.Emit(0xED, 0xB1); // CPIR
            Builder.JumpRelative(0x20, none); // JR NZ
        }

        public void EmitLoopWhileRowsLeft(string find) => Builder.JumpAbsolute(0xEA, find); // JP PE

        // Its write command, its tile and its attributes.
        public void EmitStoreCell()
        {
            Builder.PushHl();
            Builder.LoadAFromL();
            Builder.DecrementA();
            Builder.Emit(0x0F, 0x0F); // RRCA twice: the row's low bits over the column's, and the others at the bottom
            Builder.LoadBFromA();
            Builder.AndImmediate(0xC0);
            Builder.LoadHl(camera.Bands.Place);
            Builder.OrAFromHl();
            EmitStoreAToDe();
            Builder.LoadAFromB();
            Builder.AndImmediate(7);
            Builder.AddAImmediate((byte)(camera.NameTableWrite >> 8));
            EmitStoreAToDe();
            Builder.PopHl();
            Builder.LoadAFromL();
            Builder.SubtractAImmediate((byte)(camera.RowMovers - camera.StagedColumnStart + 1));
            Builder.LoadLFromA();
            Builder.LoadAFromHl();
            EmitStoreAToDe();
            camera.hardware.EmitTileAttributeToA();
            EmitStoreAToDe();

            void EmitStoreAToDe()
            {
                Builder.Emit(0x12); // LD (DE),A
                Builder.Emit(0x13); // INC DE
            }
        }

        public void EmitClearCells() => camera.EmitClearBandCells();
    }

    private void EmitClearBandCells()
    {
        builder.XorA();
        builder.StoreA(Bands.Count);
        builder.StoreA(Bands.SecondColumn);
        builder.LoadHl(Bands.Cells);
        builder.StoreHlAbsolute(Bands.NextCell);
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
        builder.Call(Portable2DZ80FamilyBands.CellsLabel);
        builder.Label(none);
        builder.LoadA(Bands.Count);
        builder.SubtractAImmediate((byte)(NameTableRows + 1));
        builder.SbcAFromA();
        builder.Emit(0x2F); // CPL: 0 for the cells of one column at most
        builder.StoreA(Bands.SecondColumn);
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

    // The step crossed into a row: who moves it. The row counts from the camera's top, and the slot holds its place.
    private void EmitBandRowCrossed(int offset, ushort slot)
    {
        EmitCameraTopRowToHl();
        builder.LoadDe((ushort)offset);
        builder.AddHlDe();
        builder.LoadA(slot);
        builder.LoadCFromA();
        builder.Call(Portable2DZ80FamilyBands.RowLabel);
    }

    // The position of who moves the name table's row A, and the scene's column the staged row starts at for it.
    private void EmitBandRowPositionRoutine()
    {
        builder.Label(BandRowPositionLabel);
        builder.Call(Portable2DZ80FamilyBands.RowPlaceLabel);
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
