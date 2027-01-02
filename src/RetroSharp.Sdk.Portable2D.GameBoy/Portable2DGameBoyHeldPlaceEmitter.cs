namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// The follow camera's place after a world's commit (#1509): while the commit holds the LCD off, the packed camera does
/// not walk from the world's first column to a far target. It jumps to <c>ResidentColumns</c> columns short of the
/// target's tile, and the rest of the walk, which streams the column each crossing brings in, rewrites every column
/// the screen shows at the target.
/// </summary>
internal static class Portable2DGameBoyHeldPlaceEmitter
{
    internal static void EmitPlaceHeldCamera(GameBoyLoweringContext context, Portable2DGameBoyRam ram, Portable2DGameBoyCamera camera)
    {
        var config = camera.PackedCameraColumns();
        if (config is null)
        {
            return;
        }

        var cam = ram.Camera.Required();
        var ext = ram.ExtendedCameraStreaming.Required();
        var packed = ram.PackedCamera.Required();
        var builder = context.Builder;
        var wide = config.ColumnWord;
        var done = builder.CreateLabel("camera_place_done");

        // HL = the target's tile less the walk.
        builder.LoadA(packed.DiagonalTargetXLow);
        builder.Emit(0x6F); // LD L,A
        builder.LoadA(packed.DiagonalTargetXHigh);
        builder.Emit(0x67); // LD H,A
        for (var shift = 0; shift < 3; shift++)
        {
            builder.Emit(0xCB, 0x3C); // SRL H
            builder.Emit(0xCB, 0x1D); // RR L
        }

        builder.Emit(0x7D); // LD A,L
        builder.Emit(0xD6, checked((byte)config.ResidentColumns)); // SUB ResidentColumns
        builder.Emit(0x6F); // LD L,A
        builder.Emit(0x7C); // LD A,H
        builder.Emit(0xDE, 0x00); // SBC A,0
        builder.Emit(0x67); // LD H,A
        builder.JumpAbsolute(0xDA, done); // JP C: the target is closer to the world's start than the walk

        // Only forward of the camera's tile: ScreenLeftColumn - HL borrows.
        builder.LoadA(cam.ScreenLeftColumn);
        builder.Emit(0x95); // SUB L
        if (wide)
        {
            builder.LoadA(ext.ScreenLeftColumnHigh);
        }
        else
        {
            builder.LoadAImmediate(0);
        }

        builder.Emit(0x9C); // SBC A,H
        builder.JumpAbsolute(0xD2, done); // JP NC: the camera is at or past the jump

        // The column cursors, as a walk to tile HL leaves them (SdkCameraStreamPlan.Columns).
        StoreHl(builder, cam.ScreenLeftColumn, wide ? ext.ScreenLeftColumnHigh : null);
        builder.Emit(0x7D); // LD A,L
        builder.Emit(0xC6, unchecked((byte)config.NextLeading)); // ADD A,NextLeading
        builder.AndImmediate(checked((byte)(config.RingCells - 1)));
        builder.StoreA(cam.RightBackgroundColumn);
        builder.Emit(0x7D); // LD A,L
        builder.Emit(0xC6, unchecked((byte)config.RingCellNextTrailing)); // ADD A,RingCell(NextTrailing)
        builder.AndImmediate(checked((byte)(config.RingCells - 1)));
        builder.StoreA(cam.LeftBackgroundColumn);
        builder.Emit(0x7D); // LD A,L
        builder.Emit(0xC6, unchecked((byte)config.NextLeading)); // ADD A,NextLeading
        builder.StoreA(cam.RightSourceColumn);
        if (wide)
        {
            builder.Emit(0x7C); // LD A,H
            builder.Emit(0xCE, 0x00); // ADC A,0
            builder.StoreA(ext.RightSourceColumnHigh);
        }

        builder.Emit(0x7D); // LD A,L
        builder.Emit(0xD6, unchecked((byte)(-config.NextTrailing))); // SUB -NextTrailing
        builder.StoreA(cam.LeftSourceColumn);
        if (wide)
        {
            builder.Emit(0x7C); // LD A,H
            builder.Emit(0xDE, 0x00); // SBC A,0
            builder.StoreA(ext.LeftSourceColumnHigh);
        }

        // The position, on the tile's first pixel, and the scroll it publishes.
        for (var shift = 0; shift < 3; shift++)
        {
            builder.Emit(0x29); // ADD HL,HL
        }

        StoreHl(builder, cam.XLow, cam.XHigh);
        StoreHl(builder, packed.VisibleCameraXLow, packed.VisibleCameraXHigh);
        builder.LoadAImmediate(0);
        builder.StoreA(cam.FineX);
        camera.EmitRedrawBands();

        builder.Label(done);
    }

    // Keeps HL.
    private static void StoreHl(IZ80FamilyCodeBuilder builder, ushort low, ushort? high)
    {
        builder.Emit(0x7D); // LD A,L
        builder.StoreA(low);
        if (high is { } highAddress)
        {
            builder.Emit(0x7C); // LD A,H
            builder.StoreA(highAddress);
        }
    }
}
