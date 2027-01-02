namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family.Lowering;

// The rows of a streamed column, which the unpacked camera's column copy, the packed camera's preparation under a camera
// that streams no rows and the placement of a collected or changed cell all read (#493): its first row in the scene, that
// row's tilemap row, and how many rows it writes (ColumnRows.Rows). A camera that streams no rows rests its top row
// cursors on the scene's first row and that row's tilemap row, and writes the scene's rows the screen shows from there
// (ColumnRowsOnScreen); over a scene that repeats vertically, every row the screen shows. One that streams rows over a
// scene that does not repeat writes the rows its span shares with the scene, worked out again at each change of the rows.
internal sealed partial class Portable2DGameBoyCamera
{
    private const string ColumnSpanLabel = "camera_column_span";

    internal ushort ColumnFirstSourceRow => BlanksRowsPastScene ? RowWords.ColumnSpanSourceRow : Cam.TopSourceRow;

    internal ushort ColumnFirstTilemapRow => BlanksRowsPastScene ? RowWords.ColumnSpanTilemapRow : Cam.TopBackgroundRow;

    // The rows a column writes, where the program's text settles them, for the program's one scene: null where
    // camera_column_span works them out as the program runs, over scenes that activate or under a camera that streams
    // rows, and ColumnRows.Rows alone says them.
    internal int? ConstantColumnRows =>
        SetupCamera().Plan.RepeatsVertically ? VisibleScreenTileHeight + 1
        : BlanksRowsPastScene || CameraWalksActiveWorld ? null
        : ColumnRowsOnScreen(
            SetupCamera().Plan.MapHeight,
            SetupCamera().Plan.Rows.RingCell(StartBandRow(SetupCamera()) + CameraStart.OneScene.ScrollRow + SetupCamera().Plan.Rows.TrailingEdge));

    // The rows a column writes under a camera that streams no rows, whose screen shows the tile map from its first row:
    // those of the scene's rows that the screen, and the row under it, show from the scene's first row at `tilemapRow`;
    // one where that row lies under the screen.
    private static int ColumnRowsOnScreen(int sceneRows, int tilemapRow) =>
        Math.Min(sceneRows, VisibleScreenTileHeight + 1 - Math.Min(tilemapRow, VisibleScreenTileHeight));

    // Under a camera that streams rows only the unpacked camera's column copy and the placement read the rows: the packed
    // camera's column carries its own.
    private bool WorksOutColumnSpan =>
        HasCameraSetup && ConstantColumnRows is null && (!BlanksRowsPastScene || !usesPackedCameraRuntime || ChangesTiles);

    // A = a column's rows: `rows`, or where the program's text does not settle them, those in RAM.
    internal static void EmitColumnRowsToA(IZ80FamilyCodeBuilder builder, Portable2DGameBoyRam ram, int? rows)
    {
        if (rows is { } constant)
        {
            builder.LoadAImmediate(constant);
        }
        else
        {
            builder.LoadA(ram.CameraColumnRows.Required().Rows);
        }
    }

    // The column's rows again, after a row step. Changes A, BC, DE and HL.
    private void EmitColumnSpanUpdate() => builder.JumpAbsolute(0xCD, ColumnSpanLabel); // CALL

    // camera_column_span under a camera that streams no rows: ColumnRowsOnScreen of the active scene's rows and the
    // tilemap row of its first. Changes A, B, DE and HL.
    private void EmitColumnRowsOnScreen(GameBoyCameraConfig config)
    {
        var onScreen = builder.CreateLabel("camera_column_rows_on_screen");
        builder.LoadA(Cam.TopBackgroundRow);
        builder.CompareImmediate(VisibleScreenTileHeight);
        builder.JumpRelative(0x38, onScreen); // JR C
        builder.LoadAImmediate(VisibleScreenTileHeight); // the row under the screen
        builder.Label(onScreen);
        builder.Emit(0x2F); // CPL
        builder.AddAImmediate(VisibleScreenTileHeight + 2); // A = the rows from the first row's to the one under the screen
        builder.LoadBFromA();
        EmitSceneRowsToDe(config);
        builder.LoadAFromD();
        builder.OrAFromA();
        EmitStoreFewerRows();
        EmitStoreCopyEntry();
        builder.Emit(0xC9); // RET
    }

    // CopyEntry = the entry of the unrolled copy for the column's rows, which its commit jumps to in the vertical blank:
    // each row before the last takes MapColumnCopyRowBytes of the copy, so the entry lies that many bytes, once for each
    // of those rows, before the last row's. Changes A, B and HL.
    private void EmitStoreCopyEntry()
    {
        if (!UsesMapColumnCopyRoutine)
        {
            return;
        }

        var entry = ColumnRows.CopyEntry;
        builder.LoadA(ColumnRows.Rows);
        builder.DecrementA();
        builder.LoadBFromA();
        builder.AddAFromA();
        builder.AddAFromB();
        builder.AddAFromA();
        builder.AddAFromA();
        builder.LoadBFromA(); // B = 12 (rows - 1)
        builder.LoadHlLabel(MapColumnCopyLabel(1));
        builder.LoadAFromL();
        builder.Emit(0x90); // SUB B
        builder.StoreA(entry);
        builder.LoadAFromH();
        builder.SbcAImmediate(0);
        builder.StoreA((ushort)(entry + 1));
    }

    // ColumnRows.Rows = the fewer of B and DE, whose high byte the flags say is zero or not. Changes A.
    private void EmitStoreFewerRows()
    {
        var capped = builder.CreateLabel("camera_column_rows_capped");
        var counted = builder.CreateLabel("camera_column_rows_counted");
        builder.JumpRelative(0x20, capped); // JR NZ: 256 rows or more
        builder.LoadAFromE();
        builder.CompareB();
        builder.JumpRelative(0x38, counted); // JR C
        builder.Label(capped);
        builder.LoadAFromB();
        builder.Label(counted);
        builder.StoreA(ColumnRows.Rows);
    }

    // camera_column_span under a camera that streams rows: the rows a column's span, the screen's rows and the one its
    // fine scroll shows below them from the camera's top row, shares with the scene: ColumnRows.Rows = how many,
    // ColumnSpanSourceRow = the first of them and ColumnSpanTilemapRow its tilemap row. The span's other rows lie outside
    // the scene and hold the blank tile already. Changes A, BC, DE and HL.
    private void EmitColumnSpanRoutine(GameBoyCameraConfig config)
    {
        if (!WorksOutColumnSpan)
        {
            return;
        }

        builder.Label(ColumnSpanLabel);
        if (!BlanksRowsPastScene)
        {
            EmitColumnRowsOnScreen(config);
            return;
        }

        var rows = config.Plan.Viewport.Height + 1;
        var fromTop = builder.CreateLabel("camera_column_span_from_top");
        var none = builder.CreateLabel("camera_column_span_none");
        builder.LoadA(Cam.TopSourceRow);
        builder.LoadLFromA();
        builder.LoadA(RowWords.TopSourceRowHigh);
        builder.LoadHFromA();

        // C = the span's rows above the scene, and HL its first row in the scene.
        builder.Emit(0x0E, 0x00); // LD C,0
        builder.Emit(0xCB, 0x7C); // BIT 7,H
        builder.JumpRelative(0x28, fromTop); // JR Z: the top row lies in the scene or below it
        builder.XorA();
        builder.Emit(0x95); // SUB L
        builder.LoadCFromA();
        builder.Emit(0x3E, 0x00); // LD A,0, which keeps the borrow
        builder.Emit(0x9C); // SBC A,H
        builder.JumpRelative(0x20, none); // JR NZ: 256 rows or more above the scene
        builder.LoadAFromC();
        builder.CompareImmediate(rows);
        builder.JumpRelative(0x30, none); // JR NC: the whole span lies above the scene
        builder.LoadHl(0);

        builder.Label(fromTop);
        builder.LoadAFromH();
        builder.OrAFromA();
        builder.JumpRelative(0x20, none); // JR NZ: past any scene's last row
        builder.LoadAFromL();
        builder.StoreA(RowWords.ColumnSpanSourceRow);

        // A = the scene's rows from that one, no more than the span's B rows from it.
        builder.LoadAImmediate(rows);
        builder.SubtractAFromC();
        builder.LoadBFromA();
        EmitSceneRowsToDe(config);
        builder.LoadAFromE();
        builder.Emit(0x95); // SUB L
        builder.LoadEFromA();
        builder.LoadAFromD();
        builder.SbcAImmediate(0);
        builder.JumpRelative(0x38, none); // JR C: past the scene's last row
        EmitStoreFewerRows();
        builder.LoadA(Cam.TopBackgroundRow);
        builder.AddAFromC();
        builder.AndImmediate(BackgroundTileMapHeight - 1);
        builder.StoreA(RowWords.ColumnSpanTilemapRow);
        EmitStoreCopyEntry();
        builder.Emit(0xC9); // RET

        builder.Label(none);
        builder.XorA();
        builder.StoreA(ColumnRows.Rows);
        builder.Emit(0xC9); // RET
    }
}
