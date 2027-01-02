namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;
using VBlank = RetroSharp.GameBoy.Lowering.GameBoyLoweringMemory.VBlankScroll;

// The bands of Portable2DZ80FamilyBands on this console: SCX from their first lines on, as entries of the picture's list
// (Portable2DGameBoyPicture), and the cells of a column as tile map addresses and tiles. A band's column is prepared as the
// scene's are, in a slot of its own (worldpack_prepare_band_edge), before the vertical blank that shows it, and the packed
// commit writes the cells of every mover's columns there in place of the scene's whole column, each row of it once.
internal sealed partial class Portable2DGameBoyCamera
{
    private const string BandFrameLabel = "camera_band_frame";
    private const string WriteBandCellsLabel = "camera_band_write";

    private readonly Portable2DGameBoyBandScenes? bands;

    /// <summary>Whether a scene of the program shows bands, which the packed camera then moves.</summary>
    internal bool HasBands => bands is not null;

    private Portable2DGameBoyRam.BandsBlock Bands => ram.Bands.Required();

    private ushort RowMovers => ram.BandRows.Required().Movers;

    private Portable2DZ80FamilyBands FamilyBands => familyBands ??= new(new BandPrimitives(this, bands!));

    private Portable2DZ80FamilyBands? familyBands;

    private void EmitBandRoutines()
    {
        if (!HasBands)
        {
            return;
        }

        FamilyBands.EmitRoutines();
        EmitBandFrameRoutine();
        EmitWriteBandCellsRoutine();
    }

    /// <summary>
    /// The picture's entries of a scene with bands, with E their LCDC, which it leaves there, and A what the picture shows
    /// of the page where the program shows <paramref name="band"/>s of it: one starts above that band, and above the
    /// HUD. Changes every register.
    /// </summary>
    internal void EmitBandEntries(Portable2DGameBoyScenePage? band)
    {
        if (band is not null)
        {
            var whole = builder.CreateLabel("picture_bands_whole_playfield");
            var last = builder.CreateLabel("picture_bands_last_line");
            builder.CompareImmediate(Portable2DGameBoyScenePage.Band);
            builder.JumpRelative(0x20, whole); // JR NZ
            band.EmitLineToA(builder);
            builder.JumpRelative(0x18, last); // JR
            builder.Label(whole);
            builder.LoadAImmediate((PlayfieldRows * 8) - 1);
            builder.Label(last);
        }
        else
        {
            builder.LoadAImmediate((PlayfieldRows * 8) - 1);
        }

        builder.StoreA(Bands.LastLine);
        builder.LoadAFromE();
        builder.StoreA(Bands.Lcdc);
        builder.Call(Portable2DZ80FamilyBands.PictureLabel);
        builder.LoadA(Bands.Lcdc);
        builder.LoadEFromA();
    }

    /// <summary>A frame wait's transfer: the columns that enter now and those that wait, in the vertical blank of the publication.</summary>
    internal void EmitPendingTransfer(string? published)
    {
        if (HasBands)
        {
            builder.Call(BandFrameLabel);
        }

        EmitCallCommitIfEdgeWaits(published);
    }

    // camera_band_frame: before a commit, lists the columns the bands' positions brought into view. While the LCD is held
    // off no picture is composed, so it places the bands itself. Changes every register.
    private void EmitBandFrameRoutine()
    {
        builder.Label(BandFrameLabel);
        if (setup.HoldsDisplay)
        {
            var shown = builder.CreateLabel("camera_band_frame_shown");
            EmitJumpIfDisplayOn(shown);
            builder.Call(Portable2DZ80FamilyBands.PictureLabel);
            builder.Label(shown);
        }

        builder.XorA();
        builder.StoreA(Bands.Extra);
        builder.JumpAbsolute(Portable2DZ80FamilyBands.ColumnsLabel);
    }

    // camera_band_write: writes the listed cells, and lists none. From the vertical blank, which its last write must still
    // be in (BandCellsTCycleBound), or with the LCD off. Changes every register.
    private void EmitWriteBandCellsRoutine()
    {
        var pair = builder.CreateLabel("camera_band_write_pair");
        var odd = builder.CreateLabel("camera_band_write_odd");
        builder.Label(WriteBandCellsLabel);
        builder.LoadA(Bands.Count);
        builder.OrAFromA();
        builder.Emit(0xC8); // RET Z
        builder.IncrementA();
        builder.Emit(0xCB, 0x3F); // SRL A: the pairs, with carry where the last is whole
        builder.LoadBFromA();
        builder.LoadHl(Bands.Cells);
        builder.JumpRelative(0x30, odd); // JR NC
        builder.Label(pair);
        EmitWriteCell();
        builder.Label(odd);
        EmitWriteCell();
        builder.DecrementBJumpIfNotZero(pair);
        EmitClearBandCells();
        builder.Return();

        void EmitWriteCell()
        {
            builder.LoadAFromHlIncrement();
            builder.LoadEFromA();
            builder.LoadAFromHlIncrement();
            builder.LoadDFromA();
            builder.LoadAFromHlIncrement();
            builder.Emit(0x12); // LD (DE),A
        }
    }

    private void EmitClearBandCells()
    {
        builder.XorA();
        builder.StoreA(Bands.Count);
        builder.LoadHl(Bands.Cells);
        builder.StoreHlAbsolute(Bands.NextCell);
    }

    private void EmitJumpIfDisplayOn(string on)
    {
        hardware.LoadHighRamA(0x40); // LDH A,(LCDC)
        builder.AddAFromA();
        builder.JumpRelative(0x38, on); // JR C
    }

    // camera_band_write up to its last tile map write, with its CALL: LD A,(nn), OR A, RET Z, INC A, SRL A, LD B,A, LD HL,nn
    // and the taken JR NC; for each cell LD A,(HL+) three times, LD E,A, LD D,A and LD (DE),A; and after each pair but the
    // last DEC B and the taken JR NZ.
    private static int BandCellsTCycleBound(int cells) =>
        24 + 16 + 4 + 8 + 4 + 8 + 4 + 12 + 12 + (cells * 40) + (((cells + 1) / 2 - 1) * 16);

    // The camera was put somewhere: who moves the tile map's rows, and the bands' positions, over an image that shows them
    // there. Changes every register.
    internal void EmitResetBands()
    {
        if (!HasBands)
        {
            return;
        }

        EmitCopyWord(Cam.XLow, Cam.XHigh, Packed.VisibleCameraXLow, Packed.VisibleCameraXHigh);
        builder.Call(Portable2DZ80FamilyBands.ResetLabel);
    }

    /// <summary>
    /// With the LCD off, after the camera jumped away from what the tile map shows: the bands are placed for it, and each
    /// writes every column it shows there. Changes every register.
    /// </summary>
    internal void EmitRedrawBands()
    {
        if (!HasBands)
        {
            return;
        }

        EmitResetBands();
        var columns = RingPlan.Columns.LeadingEdge - RingPlan.Columns.TrailingEdge + 1;
        for (var band = 1; band <= bands!.MostBands; band++)
        {
            var held = (ushort)(Bands.Movers + (Portable2DZ80FamilyBands.MoverBytes * band) + 2);
            builder.LoadA(held);
            builder.SubtractAImmediate(columns);
            builder.StoreA(held);
            builder.LoadA((ushort)(held + 1));
            builder.SbcAImmediate(0);
            builder.StoreA((ushort)(held + 1));
        }

        builder.Call(BandFrameLabel);
    }

    // In the commit: the cells of the scene's own column, whose slot's fields are staged and whose tiles DE points to, in
    // the rows that no band moves. Changes every register.
    private void EmitListSceneCells()
    {
        builder.StoreDeAbsolute(Bands.Payload);
        EmitCopyByte(Packed.CommitTarget, Bands.Place);
        builder.XorA();
        builder.Call(Portable2DZ80FamilyBands.CellsLabel);
    }

    // The row word staged for a request and its tile map row: who moves it from now on. Goes on if the camera does; else
    // stages the row's start, a column left of the first the tile map holds of the band, and jumps to `staged`. Changes
    // every register.
    private void EmitStageBandRowStart(GameBoyCameraConfig config, string staged)
    {
        var scene = builder.CreateLabel("packed_camera_row_of_scene");
        builder.LoadA(Packed.CommitWorldEdgeLow);
        builder.SubtractAImmediate(setup.MapRowPadding);
        builder.LoadLFromA();
        builder.LoadA(Packed.CommitWorldEdgeHigh);
        builder.SbcAImmediate(0);
        builder.LoadHFromA();
        builder.LoadA(Packed.CommitTarget);
        builder.LoadCFromA();
        builder.Call(Portable2DZ80FamilyBands.RowLabel);
        builder.OrAFromA();
        builder.JumpAbsolute(0xCA, scene); // JP Z
        builder.LoadA(Packed.CommitTarget);
        builder.Call(Portable2DZ80FamilyBands.RowPlaceLabel);
        builder.IncrementHl();
        builder.IncrementHl();
        builder.LoadAFromHlIncrement();
        builder.Emit(0x66); // LD H,(HL)
        builder.LoadLFromA();
        builder.DecrementHl();
        builder.LoadAFromL();
        builder.AndImmediate((byte)(config.Plan.Columns.RingCells - 1));
        builder.StoreA(Packed.CommitTargetStart);
        EmitAddActiveOriginColumn();
        StoreHl(Packed.IteratorLow, Packed.IteratorHigh);
        builder.JumpAbsolute(staged);
        builder.Label(scene);
    }

    // HL = the map's column of the active scene's column HL. Changes A and DE.
    private void EmitAddActiveOriginColumn()
    {
        if (setup.MultiMap is not null)
        {
            builder.LoadA(Activation.OriginTileXLow);
            builder.LoadEFromA();
            builder.LoadA(Activation.OriginTileXHigh);
            builder.LoadDFromA();
            builder.AddHlDe();
        }
    }

    private sealed class BandPrimitives(Portable2DGameBoyCamera camera, Portable2DGameBoyBandScenes bands) : IPortable2DZ80FamilyBandPrimitives
    {
        private Portable2DGameBoyRam.BandsBlock Ram => camera.Bands;

        public IZ80FamilyCodeBuilder Builder => camera.builder;

        public IReadOnlyList<Portable2DZ80FamilyBandScene> Scenes { get; } = [.. bands.Scenes.Select(scene => scene.Scene)];

        public ushort? ActiveScene => camera.setup.MultiMap is null ? null : camera.Activation.ActiveWorld;

        public Portable2DZ80FamilyBandState State => Ram.State(camera.RowMovers);

        public int RingRows => BackgroundTileMapHeight;

        public int VisibleRows => VisibleScreenTileHeight + 1;

        public int TrailingColumn => RingPlan.Columns.TrailingEdge;

        public int LeadingColumn => RingPlan.Columns.LeadingEdge;

        public void EmitRuntime(RuntimeRoutine routine) => camera.expressions.EmitRuntime(routine);

        // The camera the program last applied, whose scroll the picture shows.
        public void EmitCameraXToHl()
        {
            camera.LoadHl(camera.Packed.VisibleCameraXLow, camera.Packed.VisibleCameraXHigh);
            if (camera.setup.MultiMap is not null)
            {
                Builder.LoadA(camera.Activation.OriginPixelXHigh); // an origin is a multiple of 32 columns
                Builder.LoadBFromA();
                Builder.LoadAFromH();
                Builder.SubtractB();
                Builder.LoadHFromA();
            }
        }

        public void EmitTopRowToA()
        {
            Builder.LoadA(VBlank.Y);
            for (var shift = 0; shift < 3; shift++)
            {
                Builder.Emit(0x0F); // RRCA
            }

            Builder.AndImmediate((byte)(RingRows - 1));
        }

        public void EmitSecondRowLineToA()
        {
            Builder.LoadA(VBlank.Y);
            Builder.Emit(0x2F); // CPL
            Builder.AndImmediate(7);
            Builder.IncrementA();
        }

        public void EmitStartPicture()
        {
            camera.hardware.EmitStartRaster();
            EmitWriteEntry();
        }

        public void EmitSplit()
        {
            var hidden = Builder.CreateLabel($"{Portable2DZ80FamilyBands.PictureLabel}_hidden");
            Builder.LoadHl(Ram.LastLine);
            Builder.LoadAFromC();
            Builder.DecrementA();
            Builder.Emit(0xBE); // CP (HL)
            Builder.JumpRelative(0x30, hidden); // JR NC: under the page or the HUD
            camera.hardware.EmitSplitRaster();
            EmitWriteEntry();
            Builder.Label(hidden);
        }

        private void EmitWriteEntry()
        {
            camera.FamilyBands.EmitPositionOfDToA();
            Builder.LoadBFromA();
            Builder.LoadA(VBlank.Y);
            Builder.LoadCFromA();
            Builder.LoadA(Ram.Lcdc);
            Builder.LoadEFromA();
            camera.hardware.EmitWriteRaster();
        }

        // The tile map's row at the top of the screen and the scene's row it shows, from the cursors, which step together.
        public void EmitFirstRowToHlAndA()
        {
            var padding = camera.setup.MapRowPadding;
            if (camera.Streaming.StreamsRows)
            {
                camera.LoadHl(camera.Cam.TopSourceRow, camera.ram.CameraRowWords.Required().TopSourceRowHigh);
                Builder.LoadDe(unchecked((ushort)-padding));
                Builder.AddHlDe();
                Builder.LoadA(camera.Cam.TopBackgroundRow);
                return;
            }

            // The first row stays there, over the scene's by less than a screen.
            Builder.LoadA(camera.Cam.TopBackgroundRow);
            Builder.AddAImmediate(padding);
            Builder.LoadBFromA();
            Builder.LoadA(camera.Cam.TopSourceRow);
            Builder.SubtractB();
            Builder.LoadLFromA();
            Builder.AddAFromA(); // the sign to carry
            Builder.SbcAFromA();
            Builder.LoadHFromA();
            Builder.XorA();
        }

        public void EmitColumnEntered()
        {
            Builder.LoadAFromL();
            Builder.AndImmediate((byte)(RingPlan.Columns.RingCells - 1));
            Builder.StoreA(Ram.Place);
            Builder.StoreA(camera.Packed.CommitTarget);
            camera.EmitAddActiveOriginColumn();
            camera.StoreHl(camera.Packed.CommitWorldEdgeLow, camera.Packed.CommitWorldEdgeHigh);
            Builder.LoadAImmediate(GameBoyPackedCameraRuntime.Positive);
            Builder.StoreA(camera.Packed.CommitDirection);
            camera.EmitStagePackedColumnRows(camera.SetupCamera());
            Builder.CallBanked(GameBoyWorldPackRuntimeEmitter.WorldPackPrepareBandEdgeLabel);
            Builder.LoadHl(camera.setup.PackedEdgeSlotStarts[GameBoyPackedCameraRuntime.BandSlot]);
            Builder.StoreHlAbsolute(Ram.Payload);
            Builder.LoadA(Ram.Count);
            Builder.StoreA(Ram.Listed);
            Builder.LoadA(Ram.Band);
            Builder.Call(Portable2DZ80FamilyBands.CellsLabel);
        }

        // A band's first column of a frame always has room, as no two bands share a row. Another that waits takes as many
        // cells again, which have room among those of the bands faster than the scene. With the LCD off the cells go to the
        // tile map at once.
        public void EmitAfterColumn(string again, string next)
        {
            if (camera.setup.HoldsDisplay)
            {
                var shown = Builder.CreateLabel("camera_band_column_shown");
                camera.EmitJumpIfDisplayOn(shown);
                Builder.Call(WriteBandCellsLabel);
                Builder.JumpAbsolute(again);
                Builder.Label(shown);
            }

            Builder.LoadA(Ram.Band);
            Builder.Call(Portable2DZ80FamilyBands.PlaceLabel);
            camera.FamilyBands.EmitPositionColumnToDe();
            Builder.LoadAFromE();
            Builder.Emit(0xBE); // CP (HL)
            Builder.JumpAbsolute(0xCA, next); // JP Z: no other waits
            Builder.LoadHl(Ram.Listed);
            Builder.LoadA(Ram.Count);
            Builder.Emit(0x96); // SUB (HL)
            Builder.LoadHl(Ram.Extra);
            Builder.Emit(0x86); // ADD A,(HL)
            Builder.CompareImmediate(bands.FastRows + 1);
            Builder.JumpAbsolute(0xD2, next); // JP NC
            Builder.StoreAToHl();
            Builder.JumpAbsolute(again);
        }

        public void EmitStagedRowToA()
        {
            if (camera.Streaming.StreamsRows)
            {
                Builder.LoadA(camera.Packed.CommitTargetStart);
                return;
            }

            // The scene's first, as the cursors stand, which no row moves.
            Builder.LoadA(camera.Cam.TopSourceRow);
            Builder.LoadBFromA();
            Builder.LoadA(camera.Cam.TopBackgroundRow);
            Builder.SubtractB();
            Builder.AddAImmediate(camera.setup.MapRowPadding);
            Builder.AndImmediate((byte)(RingRows - 1));
        }

        // Without row streaming, those from the scene's first to the screen's last, or the scene's where it is lower, as the
        // program's own tiles may lie under it.
        public void EmitStagedRowsToB()
        {
            if (camera.Streaming.StreamsRows)
            {
                Builder.Emit(0x06, (byte)GameBoyWorldPackRuntimeEmitter.MaximumColumnPayloadTiles); // LD B,n
                return;
            }

            const int lastRow = VisibleScreenTileHeight - 1;
            var onScreen = Builder.CreateLabel($"{Portable2DZ80FamilyBands.CellsLabel}_on_screen");
            Builder.LoadAFromE();
            Builder.CompareImmediate(lastRow);
            Builder.JumpRelative(0x38, onScreen); // JR C
            Builder.LoadAImmediate(lastRow);
            Builder.Label(onScreen);
            Builder.Emit(0x2F); // CPL
            Builder.AddAImmediate(lastRow + 2);
            Builder.LoadBFromA();
            if (Scenes.Min(scene => scene.Height) >= VisibleScreenTileHeight)
            {
                return;
            }

            var counted = Builder.CreateLabel($"{Portable2DZ80FamilyBands.CellsLabel}_counted");
            if (ActiveScene is null)
            {
                Builder.LoadAImmediate((byte)Scenes[0].Height);
            }
            else
            {
                Builder.LoadA(camera.Activation.HeightHigh);
                Builder.OrAFromA();
                Builder.JumpRelative(0x20, counted); // JR NZ
                Builder.LoadA(camera.Activation.HeightLow);
            }

            Builder.CompareB();
            Builder.JumpRelative(0x30, counted); // JR NC
            Builder.LoadBFromA();
            Builder.Label(counted);
        }

        public void EmitFindRow(string find, string none)
        {
            var found = $"{find}_found";
            Builder.Emit(0xBE); // CP (HL)
            Builder.IncrementHl();
            Builder.JumpRelative(0x28, found); // JR Z
            Builder.Emit(0x0D); // DEC C
            Builder.JumpRelative(0x20, find); // JR NZ
            Builder.JumpAbsolute(none);
            Builder.Label(found);
        }

        public void EmitLoopWhileRowsLeft(string find)
        {
            Builder.Emit(0x0D); // DEC C
            Builder.JumpAbsolute(0xC2, find); // JP NZ
        }

        // Its address in the tile map and its tile, which the staged column holds as many places on as the row lies after
        // the column's first, round the tile map's last.
        public void EmitStoreCell()
        {
            var samePage = Builder.CreateLabel($"{Portable2DZ80FamilyBands.CellsLabel}_same_page");
            Builder.LoadAFromL();
            Builder.DecrementA();
            Builder.AndImmediate((byte)(RingRows - 1));
            Builder.LoadBFromA(); // B = the row
            Builder.Emit(0x0F, 0x0F, 0x0F); // RRCA three times: its low bits over the column's, and the others at the bottom
            Builder.LoadLFromA();
            Builder.AndImmediate(0xE0);
            Builder.LoadHFromA();
            Builder.LoadA(Ram.Place);
            Builder.Emit(0xB4); // OR H
            EmitStoreAToDe();
            Builder.LoadAFromL();
            Builder.AndImmediate(3);
            Builder.AddAImmediate(0x98);
            EmitStoreAToDe();
            Builder.LoadHl(camera.Packed.CommitTargetStart);
            Builder.LoadAFromB();
            Builder.Emit(0x96); // SUB (HL)
            Builder.AndImmediate((byte)(RingRows - 1));
            Builder.LoadHl(Ram.Payload);
            Builder.Emit(0x86); // ADD A,(HL)
            Builder.IncrementHl();
            Builder.Emit(0x66); // LD H,(HL)
            Builder.LoadLFromA();
            Builder.JumpRelative(0x30, samePage); // JR NC
            Builder.Emit(0x24); // INC H
            Builder.Label(samePage);
            Builder.LoadAFromHl();
            EmitStoreAToDe();

            void EmitStoreAToDe()
            {
                Builder.Emit(0x12); // LD (DE),A
                Builder.Emit(0x13); // INC DE
            }
        }

        public void EmitClearCells() => camera.EmitClearBandCells();
    }
}
