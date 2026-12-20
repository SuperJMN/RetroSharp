namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Portable2D's Master System / Game Gear <c>world_place</c> lowering (#1509, #3331): while a commit or boot
/// holds the display off, moves the streaming camera directly to the target position and falls through into
/// <c>scene_write</c> to write the name table held there.
/// </summary>
internal static class Portable2DMasterSystemHeldPlaceEmitter
{
    private const string PlaceLabel = "camera_place";

    internal static void EmitPlaceCall(MasterSystemLoweringContext context, Portable2DMasterSystemCamera camera)
    {
        if (camera.HasSceneWritePrefix)
        {
            context.Builder.Call(PlaceLabel);
        }
    }

    // Emitted immediately before scene_write so placing a camera that is away from its target falls straight through
    // into scene_write with zero extra jump bytes.
    internal static void EmitPlacePrefixRoutine(MasterSystemLoweringContext context, Portable2DMasterSystemCamera camera)
    {
        if (!camera.HasSceneWritePrefix || camera.HeldPlacePlan() is not { } plan)
        {
            return;
        }

        var builder = context.Builder;
        var hardware = context.Hardware;
        var cam = camera.Ram.Camera.Required();
        var edges = camera.Ram.CameraEdges.Required();
        var away = $"{PlaceLabel}_away";

        builder.Label(PlaceLabel);
        if (plan.StreamsColumns)
        {
            EmitTargetMinusPosition(builder, cam.TargetXLow, cam.XLow);
            if (plan.StreamsRows)
            {
                builder.JumpAbsolute(0xC2, away); // JP NZ
            }
            else
            {
                builder.Emit(0xC8); // RET Z: the camera is there, its columns written
            }
        }

        if (plan.StreamsRows)
        {
            EmitTargetMinusPosition(builder, cam.TargetYLow, cam.YLow);
            builder.Emit(0xC8); // RET Z: the camera is there, its rows written
        }

        builder.Label(away);

        if (plan.StreamsColumns)
        {
            builder.LoadHlAbsolute(cam.TargetXLow);
            builder.StoreHlAbsolute(cam.XLow);
            camera.EmitCameraLeftTileToHl();
            builder.LoadDe((ushort)plan.ColumnTrailingEdge);
            builder.AddHlDe();
            builder.PushHl();
            hardware.EmitHlModulo(plan.ColumnSourceCells, plan.RuntimeWidthAddress, signed: true);
            builder.StoreHlAbsolute(edges.LeftSource);
            builder.PopHl();
            builder.LoadDe((ushort)(plan.ColumnLeadingEdge - plan.ColumnTrailingEdge));
            builder.AddHlDe();
            hardware.EmitHlModulo(plan.ColumnSourceCells, plan.RuntimeWidthAddress, signed: true);
            builder.StoreHlAbsolute(edges.RightSource);
        }

        if (plan.StreamsRows)
        {
            builder.LoadHlAbsolute(cam.TargetYLow);
            builder.StoreHlAbsolute(cam.YLow);
            hardware.EmitHlModulo(plan.VerticalWrapLines, null, signed: true);
            builder.Emit(0x7D); // LD A,L
            builder.StoreA(cam.VScroll);
            camera.EmitCameraTopRowToHl();
            builder.PushHl();
            hardware.EmitHlModulo(plan.RowRingCells, null, signed: true);
            builder.Emit(0x7D); // LD A,L
            builder.StoreA(cam.TopSlot);
            builder.PopHl();
            hardware.EmitHlModulo(plan.RowSourceCells, plan.RuntimeHeightAddress, signed: true);
            builder.Emit(0x7D); // LD A,L
            builder.StoreA(cam.TopSource);
        }

        builder.XorA();
        builder.StoreA(edges.PendingColumn);
        builder.StoreA(edges.PendingRow);
        builder.StoreA(edges.Moved);
    }

    // HL = target - position as a signed word, flags from the subtraction.
    private static void EmitTargetMinusPosition(IZ80FamilyCodeBuilder builder, ushort target, ushort position)
    {
        builder.LoadHlAbsolute(target);
        builder.Emit(0xED, 0x5B, (byte)(position & 0xFF), (byte)(position >> 8)); // LD DE,(position)
        builder.Emit(0xB7);       // OR A
        builder.Emit(0xED, 0x52); // SBC HL,DE
    }
}
