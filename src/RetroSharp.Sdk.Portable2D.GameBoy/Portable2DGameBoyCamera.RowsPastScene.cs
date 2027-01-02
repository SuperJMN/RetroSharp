namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

using RetroSharp.Core;

// The rows the camera shows outside a scene that does not repeat vertically hold the blank tile, never the scene's rows
// again (SdkCameraStreamPlan.ShownRow, #3640), as on the Master System. The source row cursors are the scene's rows
// themselves, signed words that never count round, as the column cursors are over a scene the screen shows once
// (#3523): a row crossing queues a row outside the scene with bit 7 of its tilemap row set, which the commit writes
// blank in every column; a column writes only the rows its span shares with the scene (camera_column_span, which each
// change of the rows recomputes outside the vertical blank), the others holding the blank tile already; and a collected
// or changed cell is placed in those rows.
internal sealed partial class Portable2DGameBoyCamera
{
    private const string BlankRowLabel = "camera_blank_row";
    private const string MapColumnCopyCountLabel = "copy_map_column_rows_a";

    // A queued row's tilemap row with this bit set lies outside the scene: tilemap rows are 0 to 31.
    private const int OutsideSceneRow = 0x80;

    // The bytes copy_map_column_rows spends on each row before its last, which copy_map_column_rows_a counts back by.
    private const int MapColumnCopyRowBytes = 12;

    // The blank row's cells written in each pass of its loop.
    private const int BlankRowCellsPerPass = 8;

    /// <summary>
    /// The camera streams rows over a scene that does not repeat vertically, whose rows outside it show the blank tile:
    /// the unpacked camera's commit writes them blank (#3640), the packed camera's preparation stages them blank (#3644).
    /// The early streaming plan can include a move that helper expansion discards. Only a
    /// camera the emitted program sets up can need these rows.
    /// </summary>
    internal bool BlanksRowsPastScene => Streaming.StreamsRows && !setup.RepeatsWorldVertically && HasCameraSetup;

    private GameBoyCameraConfig? setupCamera;

    // The program's one camera, the one the boot sets up (CameraSetup), which every camera step and routine compiles
    // against: a later initialization names its band (SdkCameraInit.Setup, #3686). Every program that uses the camera has it.
    private GameBoyCameraConfig SetupCamera() =>
        setupCamera ??= CameraConfigFor(CameraSetup ?? throw new InternalCompilerError("Game Boy camera: a camera step is lowered in a program that sets up no camera."));

    // Jumps to `outside` when the row word at the addresses lies above the scene or past its last row: the scene's rows
    // (SceneRows), or the active scene's height under activation, and before any the composite map's, which the camera
    // then walks. Changes A and DE.
    private void EmitJumpIfRowOutsideScene(GameBoyCameraConfig config, ushort low, ushort high, string outside)
    {
        if (!CameraWalksActiveWorld)
        {
            GameBoyWorldPackSm83Helpers.EmitJumpIfWordAtLeast(builder, low, high, SceneRows(config), outside);
            return;
        }

        EmitSceneRowsToDe(config);
        builder.LoadA(low);
        builder.Emit(0x93); // SUB E
        builder.LoadA(high);
        builder.Emit(0x9A); // SBC A,D: a borrow while the row, a row above the scene as a large unsigned one, is less
        builder.JumpAbsolute(0xD2, outside); // JP NC
    }

    // The rows the source row cursors count: the scene's, below the band's padding rows the map data holds above it.
    private static int SceneRows(GameBoyCameraConfig config) => config.Plan.Rows.SourceCells;

    // DE = the scene's rows, or the active scene's height under activation, and before any, whose height is 0, the
    // composite map's, as EmitActiveWorldWidthToDe reads the width. Changes A.
    private void EmitSceneRowsToDe(GameBoyCameraConfig config)
    {
        if (!CameraWalksActiveWorld)
        {
            builder.LoadDe((ushort)SceneRows(config));
            return;
        }

        EmitActiveWorldDimensionToDe(Activation.HeightLow, Activation.HeightHigh, setup.MultiMap!.CompositeHeight);
    }

    /// <summary>
    /// Where the camera's start or an activation has set the row cursors' low bytes, the top one to row
    /// <paramref name="top"/> of the scene, or, where <paramref name="top"/> is null, over the active world, to rows read
    /// back from their low bytes, signed bytes (#3662), and the bottom one a screen below it: their high bytes, and the
    /// column's rows worked out. The camera starts less than a screen above the program's one scene, where it shows a short
    /// one centred; both rows lie above an active world that starts under the screen. Changes A, BC, DE and HL.
    /// </summary>
    internal void EmitRowWordsStarted(IZ80FamilyCodeBuilder target, int? top)
    {
        if (BlanksRowsPastScene)
        {
            EmitHighToA(Cam.TopSourceRow, top);
            builder.StoreA(RowWords.TopSourceRowHigh);
            EmitHighToA(Cam.BottomSourceRow, top is null ? null : 0);
            builder.StoreA(RowWords.BottomSourceRowHigh);
        }

        // The column's rows (ColumnRows.cs): worked out, or a constant, stored for the packed preparation and the
        // placement, which read it in RAM.
        if (WorksOutColumnSpan)
        {
            EmitColumnSpanUpdate();
        }
        else if (HasCameraSetup && ConstantColumnRows is { } rows && (usesPackedCameraRuntime || ChangesTiles))
        {
            target.LoadAConstant(rows);
            builder.StoreA(Cam.ColumnRows);
        }

        void EmitHighToA(ushort low, int? row)
        {
            if (row is { } constant)
            {
                target.LoadAConstant(constant < 0 ? 0xFF : 0);
                return;
            }

            target.LoadA(low);
            target.AddAFromA(); // the sign to carry
            target.SbcAFromA();
        }
    }

    /// <summary>
    /// The routines of a column's rows and of the rows outside the scene: the column span, and the unpacked commit's blank
    /// row and counted column copy; the packed camera's preparation stages the rows outside the scene blank instead.
    /// </summary>
    internal void EmitRowsPastSceneRoutines()
    {
        if (!HasCameraSetup)
        {
            return;
        }

        var config = SetupCamera();
        if (BlanksRowsPastScene && !usesPackedCameraRuntime)
        {
            EmitBlankRowRoutine();
        }

        EmitColumnSpanRoutine(config);
        if (UsesMapColumnCopyRoutine && ConstantColumnRows is null)
        {
            EmitMapColumnCopyCountRoutine(config);
        }
    }

    // camera_blank_row: A = a queued row's tilemap row, bit 7 set: the blank tile in every cell of it. Changes A, B, DE
    // and HL.
    private void EmitBlankRowRoutine()
    {
        var loop = builder.CreateLabel("camera_blank_row_cells");
        builder.Label(BlankRowLabel);
        builder.AndImmediate(BackgroundTileMapHeight - 1);
        builder.LoadLFromA();
        builder.LoadHImmediate(0);
        for (var shift = 0; shift < 5; shift++)
        {
            builder.Emit(0x29); // ADD HL,HL
        }

        builder.LoadDe(0x9800);
        builder.AddHlDe();
        builder.XorA();
        builder.Emit(0x06, (byte)(BackgroundTileMapWidth / BlankRowCellsPerPass)); // LD B,n
        builder.Label(loop);
        for (var cell = 0; cell < BlankRowCellsPerPass; cell++)
        {
            builder.StoreAToHlIncrement(); // LD (HL+),A
        }

        builder.Emit(0x05); // DEC B
        builder.JumpRelative(0x20, loop); // JR NZ
        builder.Emit(0xC9); // RET
    }

    // copy_map_column_rows_a: copy_map_column_rows entered for A rows (1 to the most it holds), from the source tile in HL
    // to the tilemap address in DE. Each row before the last takes MapColumnCopyRowBytes of it, so the entry for A rows
    // lies that many bytes, A - 1 times, before the last row's.
    private void EmitMapColumnCopyCountRoutine(GameBoyCameraConfig config)
    {
        _ = MapColumnCopyLabel(MostColumnRows(config));
        builder.Label(MapColumnCopyCountLabel);
        builder.DecrementA();
        builder.LoadCFromA();
        builder.AddAFromA();
        builder.AddAFromC();
        builder.AddAFromA();
        builder.AddAFromA();
        builder.LoadCFromA(); // C = 12 (A - 1)
        builder.PushHl();
        builder.LoadHl(MapColumnCopyLabel(1));
        builder.LoadAFromL();
        builder.SubtractAFromC();
        builder.LoadLFromA();
        builder.Emit(0x30, 0x01); // JR NC,+1
        builder.Emit(0x25); // DEC H
        builder.PopBc(); // BC = the source tile
        builder.PushHl(); // the entry, which the RET below jumps to and whose RET returns to the caller
        builder.Emit(0x60); // LD H,B
        builder.Emit(0x69); // LD L,C
        builder.LoadBc(checked((ushort)config.MapWidth));
        builder.Emit(0xC9); // RET
    }

    // The unrolled copy's rows each take MapColumnCopyRowBytes, which copy_map_column_rows_a counts on.
    private void RequireMapColumnCopyRowBytes(int start)
    {
        if (builder.CurrentOffset - start != MapColumnCopyRowBytes)
        {
            throw new InternalCompilerError(
                $"A row of copy_map_column_rows takes {builder.CurrentOffset - start} bytes, not the {MapColumnCopyRowBytes} copy_map_column_rows_a counts.");
        }
    }
}
