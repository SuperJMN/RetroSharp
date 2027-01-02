namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.Core;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Portable2D's Game Boy lowering for camera set-up (<c>Camera.Init</c>), queries (<c>Camera.X</c>, <c>Camera.Y</c>,
/// <c>Camera.VerticalScrollMax</c>, <c>Camera.FollowVerticalLimit</c>), and step (<c>Camera.SetPosition</c>).
/// </summary>
internal static class Portable2DGameBoyCameraEmitter
{
    // Refill value for the vertical-motion countdown (PackedCamera.DiagonalVerticalMotionCountdown): keep the prefetch
    // armed for a frame after the last vertical step so a diagonal that briefly runs level does not thrash.
    private const byte DiagonalVerticalMotionFrames = 2;

    internal static void EmitCameraInit(GameBoyLoweringContext context, Portable2DGameBoyRam ram, Portable2DGameBoyCamera camera, Portable2DGameBoyPicture picture, Sdk2DCallSite site)
    {
        if (!camera.CameraRestarts.Contains(site))
        {
            camera.EmitSetupCameraStart();
            return;
        }

        var builder = context.Builder;
        var hardware = context.Hardware;
        hardware.LoadHighRamA(0x40); // LCDC
        builder.PushAf();
        builder.Call(SdkCameraInit.RestartLabel);
        camera.EmitSetupCameraStart();
        if (camera.ChangesTiles)
        {
            // The redraws still queued were for the old camera's screen, stamped with its columns.
            builder.XorA();
            builder.StoreA(ram.Collectibles.Required().QueueCount);
            camera.EmitRestartRedrawColumns();
        }

        builder.PopAf();
        if (!picture.IsUsed)
        {
            hardware.StoreHighRamA(0x40); // LCDC as it was
            return;
        }

        var off = builder.CreateLabel("camera_restart_lcd_off");
        builder.Emit(0xCB, 0x7F); // BIT 7,A
        builder.JumpRelative(0x28, off); // JR Z: as it was
        picture.EmitShow(context);
        builder.Label(off);
    }

    internal static void EmitSetCameraPosition(GameBoyLoweringContext context, Portable2DGameBoyRam ram, Portable2DGameBoyCamera camera, FunctionCall call, Sdk2DCallSite site)
    {
        var operation = Portable2DAnalysis.ReadSetCameraPosition(call, context.Intrinsics, site);
        var step = camera.CameraStepPlan();
        var primitives = new GameBoyCameraStepPrimitives(context, ram, camera);
        // A call stores what it sets, on the axes the program's camera moves on (#3609).
        new Portable2DZ80FamilyCameraStep(primitives).EmitPlace(
            operation.X,
            operation.Y,
            operation.Sets & camera.Streaming.MovingAxes,
            step);
    }

    // The camera as Sprite.DrawWorld and Camera.Follow read it, in the active world's pixels. With world activation
    // every world lies in one map at its origin column, which the camera's X includes, so the origin comes off it
    // (#1527); the first world starts the map, so a program with one pays nothing.
    internal static void EmitCameraPositionToHl(GameBoyLoweringContext context, Portable2DGameBoyRam ram, bool isX)
    {
        var builder = context.Builder;
        if (ram.Camera is not { } cam)
        {
            builder.LoadHl(0);
            return;
        }

        var (low, high) = isX ? (cam.XLow, cam.XHigh) : (cam.YLow, cam.YHigh);
        if (!isX || !context.Video.SubtractsSceneOrigin)
        {
            builder.LoadA(low);
            builder.LoadLFromA();
            builder.LoadA(high);
            builder.LoadHFromA();
            return;
        }

        var activation = ram.WorldActivation.Required();
        // Loads leave the flags alone, so the high byte's subtract takes the low byte's borrow.
        builder.LoadA(activation.OriginPixelXLow);
        builder.LoadBFromA();
        builder.LoadA(low);
        builder.SubtractB();
        builder.LoadLFromA();
        builder.LoadA(activation.OriginPixelXHigh);
        builder.LoadBFromA();
        builder.LoadA(high);
        builder.SbcB();
        builder.LoadHFromA();
    }

    internal static void EmitVerticalScrollMax(GameBoyLoweringContext context, Portable2DGameBoyRam ram, Portable2DGameBoyCamera camera, SourceSpan at)
    {
        var video = context.Video;
        if (video.RepeatsWorldVertically)
        {
            throw SdkVerticalRepeat.NoVerticalScrollMax("gb", at);
        }

        if (video.MultiMap is { } multiMap)
        {
            // The answer is the active world's, which the emitted code reads; every world the program activates must fit it.
            Portable2DZ80FamilyCameraFollowLimit.EmitByteFromActiveWorldHeight(
                context.Builder,
                ram.WorldActivation.Required().HeightLow,
                camera.PlayfieldRowsForQueries,
                multiMap.Maps.Select(world => world.Height),
                at);
            return;
        }

        var (streamY, height) = camera.CameraBandStreamYAndHeight();
        context.Builder.LoadAImmediate(SdkCameraInit.VerticalScrollMax(at, streamY + height, camera.PlayfieldRowsForQueries, streamY));
    }

    internal static void EmitFollowVerticalLimit(GameBoyLoweringContext context, Portable2DGameBoyRam ram, Portable2DGameBoyCamera camera, SourceSpan at)
    {
        var video = context.Video;
        var builder = context.Builder;
        var playfieldRows = camera.PlayfieldRowsForQueries;
        if (camera.CameraStart.RowInRam)
        {
            Portable2DZ80FamilyCameraFollowLimit.EmitFromActiveWorldHeight(
                builder,
                ram.WorldActivation.Required().HeightLow,
                playfieldRows,
                () => camera.CameraStart.EmitActiveStartYToHl(builder));
            return;
        }

        if (SdkCameraInit.FixedFollowY(camera.CameraStart.OneScene.Row) is { } y)
        {
            builder.LoadHl(unchecked((ushort)y));
            return;
        }

        if (video.MultiMap is not { } multiMap
            || multiMap.Maps.All(world => SdkCameraInit.LargestY(world.Height, playfieldRows) <= byte.MaxValue))
        {
            EmitVerticalScrollMax(context, ram, camera, at);
            builder.LoadLFromA();
            builder.LoadHImmediate(0);
            return;
        }

        Portable2DZ80FamilyCameraFollowLimit.EmitFromActiveWorldHeight(builder, ram.WorldActivation.Required().HeightLow, playfieldRows);
    }

    private sealed class GameBoyCameraStepPrimitives(GameBoyLoweringContext context, Portable2DGameBoyRam ram, Portable2DGameBoyCamera camera)
        : IPortable2DZ80FamilyCameraStepPrimitives
    {
        private GameBoyVideoServices Video => context.Video;

        public IZ80FamilyCodeBuilder Builder => context.Builder;

        public ushort PixelsLeft => ram.CameraStreaming.Required().SetPositionStepsRemaining;

        // A packed camera that moves both axes walks toward targets of its own (EmitPlacingBothCameraAxes); any other
        // placement stores each axis's target in turn, just before its walk.
        public Portable2DZ80FamilyCameraStepAxis PlacedAxis(bool horizontal, bool bothAxes)
        {
            var cam = ram.Camera.Required();
            if (bothAxes && camera.UsesPackedCameraRuntime)
            {
                var packed = ram.PackedCamera.Required();
                return horizontal
                    ? new(true, packed.DiagonalTargetXLow, packed.DiagonalTargetXHigh, cam.XLow, cam.XHigh)
                    : new(false, packed.DiagonalTargetYLow, packed.DiagonalTargetYHigh, cam.YLow, cam.YHigh);
            }

            var stream = ram.CameraStreaming.Required();
            var ext = ram.ExtendedCameraStreaming.Required();
            return horizontal
                ? new(true, stream.SetPositionTarget, ext.SetPositionTargetHigh, cam.XLow, cam.XHigh)
                : new(false, stream.SetPositionTarget, ext.SetPositionTargetHigh, cam.YLow, cam.YHigh);
        }

        public void EmitWordExpressionToA(SdkWordExpression expression, bool highByte) =>
            context.Expressions.EmitWordExpressionToA(expression, highByte);

        // An X target is relative to the active world, whose origin it then takes.
        public void EmitTargetStored(Portable2DZ80FamilyCameraStepAxis axis)
        {
            if (!axis.Horizontal || Video.MultiMap is null)
            {
                return;
            }

            var activation = ram.WorldActivation.Required();
            var builder = context.Builder;
            builder.LoadA(axis.TargetLow);
            builder.LoadBFromA();
            builder.LoadA(activation.OriginPixelXLow);
            builder.AddAFromB();
            builder.StoreA(axis.TargetLow);
            builder.LoadA(axis.TargetHigh);
            builder.LoadBFromA();
            builder.LoadA(activation.OriginPixelXHigh);
            builder.AdcAFromB();
            builder.StoreA(axis.TargetHigh);
        }

        public void EmitPlacingBothAxes() => camera.EmitPlacingBothCameraAxesForSetup();

        public void EmitPixelInTileToA(bool horizontal)
        {
            var cam = ram.Camera.Required();
            context.Builder.LoadA(horizontal ? cam.FineX : cam.FineY);
        }

        // A packed camera refills, while it moves vertically, the countdown the column
        // prefetch reads to recognise diagonal motion.
        public void EmitMoving(bool horizontal)
        {
            if (horizontal || !camera.UsesPackedCameraRuntime)
            {
                return;
            }

            context.Builder.LoadAImmediate(DiagonalVerticalMotionFrames);
            context.Builder.StoreA(ram.PackedCamera.Required().DiagonalVerticalMotionCountdown);
        }

        public void EmitMoveInsideTile(bool horizontal, bool forward) => camera.EmitCameraMoveInsideTileForSetup(horizontal, forward);

        public void EmitCross(bool horizontal, bool forward, string held) => camera.EmitCameraCrossForSetup(horizontal, forward, held);
    }
}
