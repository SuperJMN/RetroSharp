namespace RetroSharp.Sdk.Portable2D.Z80Family;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D.Tiled;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Bands of the background that move across at a speed of their own, emitted once for the Game Boy, the Master System and
/// the Game Gear. A table in the cartridge says for each scene who moves each of its rows, the scene or a band, and RAM
/// holds the answer for the rows of the tile map. Every question about a row reads it: the lines of the splits, the cells
/// of a column, and the position a whole row is staged from. The rows above the scene are its first's, and those below it
/// the scene's. Only instructions that SM83 and Z80 share are emitted here.
/// </summary>
public sealed class Portable2DZ80FamilyBands(IPortable2DZ80FamilyBandPrimitives target)
{
    /// <summary>The routine that places the bands for the camera and finds the lines of the splits.</summary>
    public const string PictureLabel = "camera_bands";

    /// <summary>The same after the camera was put somewhere, with a tile map that holds every column of the bands there.</summary>
    public const string ResetLabel = "camera_bands_reset";

    /// <summary>The routine that lists the columns each band's own position brought into view since the last.</summary>
    public const string ColumnsLabel = "camera_band_columns";

    /// <summary>With A a mover: the routine that lists the staged column's cells in its rows.</summary>
    public const string CellsLabel = "camera_band_cells";

    /// <summary>With A a row of the tile map: HL = the place of who moves it. Keeps BC and DE.</summary>
    public const string RowPlaceLabel = "camera_band_row_place";

    /// <summary>With HL a row of the scene, a signed word, and C its row of the tile map: who moves it from now on, also in A.</summary>
    public const string RowLabel = "camera_band_row";

    /// <summary>The position of a mover and the column the tile map holds it from, both words.</summary>
    public const int MoverBytes = 4;

    /// <summary>With A a mover: HL = its place. Keeps BC and DE.</summary>
    public const string PlaceLabel = "camera_band_place";

    private const string RowsLabel = "camera_band_rows";
    private const byte Jr = 0x18;
    private const byte JrNz = 0x20;
    private const byte JrZ = 0x28;
    private const byte JrC = 0x38;

    private IZ80FamilyCodeBuilder Builder => target.Builder;

    private Portable2DZ80FamilyBandState State => target.State;

    private int MostBands => target.Scenes.Max(scene => scene.Bands.Count);

    private byte FirstRow => (byte)State.RowMovers;

    private static string MoversLabel(int scene) => $"camera_band_movers_{scene}";

    public void EmitRoutines()
    {
        EmitPictureRoutine();
        EmitResetRoutine();
        EmitColumnsRoutine();
        EmitCellsRoutine();
        EmitRowRoutines();
        EmitPlaceRoutines();
        foreach (var scene in target.Scenes)
        {
            var strips = LayerStrip.Of(scene.Bands);
            Builder.Label(MoversLabel(scene.Id));
            Builder.Emit([.. from row in Enumerable.Range(0, Math.Min(scene.Height, byte.MaxValue))
                             select (byte)LayerStrip.At(strips, row).Mover]);
        }
    }

    /// <summary>The active scene's part of a routine, for each scene with bands. A scene without bands does nothing.</summary>
    private void EmitForActiveScene(Action<Portable2DZ80FamilyBandScene> emit)
    {
        var done = Builder.CreateLabel("camera_bands_scene_done");
        foreach (var scene in target.Scenes)
        {
            var other = Builder.CreateLabel("camera_bands_scene_other");
            if (target.ActiveScene is { } active)
            {
                Builder.LoadA(active);
                Builder.CompareImmediate((byte)scene.Id);
                Builder.JumpAbsolute(0xC2, other); // JP NZ
            }

            emit(scene);
            Builder.JumpAbsolute(done);
            Builder.Label(other);
        }

        Builder.Label(done);
    }

    // The bands' positions for the camera's, when it moved across, and the splits down the screen: one at the line of each
    // row that another moves than the row above it.
    private void EmitPictureRoutine()
    {
        var moved = $"{PictureLabel}_moved";
        var placed = $"{PictureLabel}_placed";
        var row = $"{PictureLabel}_row";
        var next = $"{PictureLabel}_next";
        var inRing = $"{PictureLabel}_in_ring";
        Builder.Label(PictureLabel);
        target.EmitCameraXToHl();
        Builder.LoadA(State.PlacedX);
        Builder.Emit(0xBD); // CP L
        Builder.JumpRelative(JrNz, moved);
        Builder.LoadA((ushort)(State.PlacedX + 1));
        Builder.Emit(0xBC); // CP H
        Builder.JumpAbsolute(0xCA, placed); // JP Z
        Builder.Label(moved);
        Builder.StoreHlAbsolute(State.PlacedX);
        Builder.StoreHlAbsolute(State.Movers);
        EmitForActiveScene(scene =>
        {
            foreach (var (band, index) in scene.Bands.Select((band, index) => (band, index)))
            {
                target.EmitRuntime(band.X.Place(Word(State.PlacedX), Word((ushort)(State.Movers + (MoverBytes * (index + 1)))), State.Placing));
            }
        });
        Builder.Label(placed);

        target.EmitTopRowToA();
        EmitRowMoverToHl();
        Builder.LoadDFromHl(); // D = who moves the row
        Builder.PushHl();
        target.EmitStartPicture();
        Builder.PopHl();
        target.EmitSecondRowLineToA();
        Builder.LoadCFromA(); // C = the scanline of the second row
        Builder.Emit(0x06, (byte)(target.VisibleRows - 1)); // LD B,n
        Builder.Label(row);
        Builder.Emit(0x2C); // INC L
        Builder.LoadAFromL();
        Builder.CompareImmediate((byte)(FirstRow + target.RingRows));
        Builder.JumpRelative(JrNz, inRing);
        Builder.Emit(0x2E, FirstRow); // LD L,n
        Builder.Label(inRing);
        Builder.LoadAFromHl();
        Builder.Emit(0xBA); // CP D
        Builder.JumpRelative(JrZ, next);
        Builder.LoadDFromA();
        Builder.PushHl();
        Builder.PushBc();
        target.EmitSplit();
        Builder.PopBc();
        Builder.PopHl();
        Builder.Label(next);
        Builder.LoadAFromC();
        Builder.AddAImmediate(8);
        Builder.LoadCFromA();
        Builder.DecrementBJumpIfNotZero(row);
        Builder.Return();

        static RuntimeWord Word(ushort address) => new(address, (ushort)(address + 1));
    }

    // After the camera was put somewhere: who moves every row, the bands' positions and the splits, for a tile map that
    // holds or is about to hold every column of them.
    private void EmitResetRoutine()
    {
        var held = $"{ResetLabel}_held";
        Builder.Label(ResetLabel);
        Builder.Call(RowsLabel);
        target.EmitCameraXToHl();
        Builder.LoadAFromL();
        Builder.Emit(0x2F); // CPL: another position than the camera's
        Builder.StoreA(State.PlacedX);
        Builder.Call(PictureLabel);
        Builder.LoadHl(State.Movers);
        Builder.Emit(0x06, (byte)(MostBands + 1)); // LD B,n
        Builder.Label(held);
        EmitPositionColumnToDe();
        Builder.Emit(0x73); // LD (HL),E
        Builder.IncrementHl();
        Builder.Emit(0x72); // LD (HL),D
        Builder.IncrementHl();
        Builder.DecrementBJumpIfNotZero(held);
        target.EmitClearCells();
        Builder.Return();
    }

    /// <summary>HL = a place: DE = the column its position is in, and HL = where its held column lies.</summary>
    public void EmitPositionColumnToDe()
    {
        Builder.LoadEFromHl();
        Builder.IncrementHl();
        Builder.LoadDFromHl();
        Builder.IncrementHl();
        for (var shift = 0; shift < 3; shift++)
        {
            Builder.Emit(0xCB, 0x2A); // SRA D
            Builder.Emit(0xCB, 0x1B); // RR E
        }
    }

    // The columns each band's own position brought into view since the tile map took its last, one by one.
    private void EmitColumnsRoutine()
    {
        var band = $"{ColumnsLabel}_band";
        var column = $"{ColumnsLabel}_column";
        var next = $"{ColumnsLabel}_next";
        var back = $"{ColumnsLabel}_back";
        var found = $"{ColumnsLabel}_found";
        Builder.Label(ColumnsLabel);
        Builder.LoadAImmediate(1);
        Builder.Label(band);
        Builder.StoreA(State.Band);
        Builder.Label(column);
        Builder.LoadA(State.Band);
        Builder.Call(PlaceLabel);
        EmitPositionColumnToDe();
        Builder.Emit(0x4E); // LD C,(HL)
        Builder.IncrementHl();
        Builder.Emit(0x46); // LD B,(HL): BC = the column held
        Builder.LoadAFromE();
        Builder.SubtractAFromC(); // a few columns at most
        Builder.JumpAbsolute(0xCA, next); // JP Z
        Builder.LoadDe((ushort)target.LeadingColumn);
        Builder.Emit(0xCB, 0x7F); // BIT 7,A
        Builder.JumpRelative(JrNz, back);
        Builder.Emit(0x03); // INC BC
        Builder.JumpRelative(Jr, found);
        Builder.Label(back);
        Builder.LoadDe((ushort)target.TrailingColumn);
        Builder.Emit(0x0B); // DEC BC
        Builder.Label(found);
        Builder.Emit(0x70); // LD (HL),B
        Builder.DecrementHl();
        Builder.Emit(0x71); // LD (HL),C
        Builder.Emit(0x60); // LD H,B
        Builder.Emit(0x69); // LD L,C
        Builder.AddHlDe();
        target.EmitColumnEntered();
        target.EmitAfterColumn(column, next);
        Builder.Label(next);
        Builder.LoadA(State.Band);
        Builder.IncrementA();
        Builder.CompareImmediate((byte)(MostBands + 1));
        Builder.JumpAbsolute(0xDA, band); // JP C
        Builder.Return();
    }

    /// <summary>A = a row of the tile map: to the label when another than the mover whose column is being staged moves it.</summary>
    public void EmitJumpIfRowStays(string stays)
    {
        EmitRowMoverToHl();
        Builder.LoadA(State.Band);
        Builder.Emit(0xBE); // CP (HL)
        Builder.JumpRelative(JrNz, stays);
    }

    // The staged column's cells in the rows of mover A, of those the column holds. The program's own tiles may lie in the
    // other rows.
    private void EmitCellsRoutine()
    {
        var find = $"{CellsLabel}_find";
        var done = $"{CellsLabel}_done";
        var run = $"{CellsLabel}_run";
        Builder.Label(CellsLabel);
        Builder.LoadDFromA();
        target.EmitStagedRowToA();
        Builder.LoadEFromA();
        target.EmitStagedRowsToB();

        // Past the tile map's last row, the others go on from its first.
        Builder.LoadAImmediate((byte)target.RingRows);
        Builder.SubtractE();
        Builder.CompareB();
        Builder.JumpRelative(0x30, run); // JR NC
        Builder.LoadCFromA();
        Builder.LoadAFromB();
        Builder.SubtractAFromC();
        Builder.Emit(0x41); // LD B,C
        Builder.PushAf();
        Builder.PushDe();
        Builder.Call(run);
        Builder.PopDe();
        Builder.PopAf();
        Builder.LoadBFromA();
        Builder.Emit(0x1E, 0); // LD E,0

        Builder.Label(run); // D = the mover, E = the first of B rows
        Builder.LoadAFromE();
        EmitRowMoverToHl();
        Builder.Emit(0x48); // LD C,B
        Builder.Emit(0x42); // LD B,D
        Builder.LoadDeAbsolute(State.NextCell);
        Builder.LoadAFromB();
        Builder.Label(find);
        target.EmitFindRow(find, done);
        Builder.PushAf();
        Builder.PushHl();
        target.EmitStoreCell();
        Builder.LoadHl(State.Count);
        Builder.Emit(0x34); // INC (HL)
        Builder.PopHl();
        Builder.PopAf();
        target.EmitLoopWhileRowsLeft(find);
        Builder.Label(done);
        Builder.StoreDeAbsolute(State.NextCell);
        Builder.Return();
    }

    private void EmitRowRoutines()
    {
        var row = $"{RowsLabel}_row";
        var inRing = $"{RowsLabel}_in_ring";
        Builder.Label(RowsLabel);
        target.EmitFirstRowToHlAndA();
        Builder.LoadCFromA();
        Builder.Emit(0x06, (byte)target.RingRows); // LD B,n
        Builder.Label(row);
        Builder.PushBc();
        Builder.PushHl();
        Builder.Call(RowLabel);
        Builder.PopHl();
        Builder.PopBc();
        Builder.IncrementHl();
        Builder.Emit(0x0C); // INC C
        Builder.LoadAFromC();
        Builder.CompareImmediate((byte)target.RingRows);
        Builder.JumpRelative(JrNz, inRing);
        Builder.Emit(0x0E, 0); // LD C,0
        Builder.Label(inRing);
        Builder.DecrementBJumpIfNotZero(row);
        Builder.Return();

        var first = $"{RowLabel}_first";
        var read = $"{RowLabel}_read";
        var scene = $"{RowLabel}_scene";
        var store = $"{RowLabel}_store";
        Builder.Label(RowLabel);
        Builder.Emit(0x06, 0); // LD B,0: no row of a scene without bands
        EmitForActiveScene(shown =>
        {
            Builder.LoadDeLabel(MoversLabel(shown.Id));
            Builder.Emit(0x06, (byte)Math.Min(shown.Height, byte.MaxValue)); // LD B,n
        });
        Builder.LoadAFromB();
        Builder.OrAFromA();
        Builder.JumpRelative(JrZ, scene);
        Builder.Emit(0xCB, 0x7C); // BIT 7,H
        Builder.JumpRelative(JrNz, first); // above the scene
        Builder.LoadAFromH();
        Builder.OrAFromA();
        Builder.JumpRelative(JrNz, scene);
        Builder.LoadAFromL();
        Builder.CompareB();
        Builder.JumpRelative(JrC, read);
        Builder.Label(scene);
        Builder.XorA();
        Builder.JumpRelative(Jr, store);
        Builder.Label(first);
        Builder.LoadHl(0);
        Builder.Label(read);
        Builder.AddHlDe();
        Builder.LoadAFromHl();
        Builder.Label(store);
        Builder.LoadBFromA();
        Builder.LoadAFromC();
        EmitRowMoverToHl();
        Builder.LoadAFromB();
        Builder.StoreAToHl();
        Builder.Return();
    }

    private void EmitPlaceRoutines()
    {
        Builder.Label(RowPlaceLabel);
        EmitRowMoverToHl();
        Builder.LoadAFromHl();
        Builder.Label(PlaceLabel); // HL = the place of mover A
        Builder.AddAFromA();
        Builder.AddAFromA();
        Builder.AddAImmediate((byte)State.Movers);
        Builder.LoadLFromA();
        Builder.LoadAImmediate((byte)(State.Movers >> 8));
        Builder.AdcAImmediate(0);
        Builder.LoadHFromA();
        Builder.Return();
    }

    /// <summary>A = the low byte of mover D's position. Changes HL and the flags only.</summary>
    public void EmitPositionOfDToA()
    {
        Builder.LoadAFromD();
        Builder.Call(PlaceLabel);
        Builder.LoadAFromHl();
    }

    // HL = where RAM holds who moves the tile map's row A.
    private void EmitRowMoverToHl()
    {
        Builder.AddAImmediate(FirstRow);
        Builder.LoadLFromA();
        Builder.LoadHImmediate((byte)(State.RowMovers >> 8));
    }
}
