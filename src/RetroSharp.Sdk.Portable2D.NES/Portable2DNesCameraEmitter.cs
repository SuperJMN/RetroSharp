namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;

/// <summary>
/// Portable2D's NES lowering for camera set-up (<c>Camera.Init</c>), queries (<c>Camera.X</c>, <c>Camera.Y</c>,
/// <c>Camera.VerticalScrollMax</c>, <c>Camera.FollowVerticalLimit</c>), and step (<c>Camera.SetPosition</c>).
/// </summary>
internal static class Portable2DNesCameraEmitter
{
    internal static void EmitCameraInit(NesLoweringContext context, Portable2DNesCamera camera, FunctionCall call)
    {
        var video = context.Video;
        var builder = context.Builder;
        // Every initialization names the band the boot set up (SdkCameraInit.Setup, #3686).
        // A band of the scene's rows was of the old camera's screen (#3983).
        camera.EmitDropSceneRows();
        var site = camera.Calls.Site(call);
        if (!camera.CameraRestarts.Contains(site))
        {
            camera.EmitConfiguredCameraStart();
            return;
        }

        builder.CallSubroutine(SdkCameraInit.RestartLabel);
        camera.EmitCameraRestartDropBox();
        camera.EmitConfiguredCameraStart();
        if (camera.QueuedRedrawsAddress is { } queuedRedraws)
        {
            builder.LoadAImmediate(0);
            builder.StoreAAbsolute(queuedRedraws);
        }

        builder.CallSubroutine(Portable2DNesCamera.SceneWriteLabel);
        camera.EmitCameraRestartCaptureScroll();
        camera.EmitCameraRestartRenderStart();
        if (video.HoldsBootDisplay)
        {
            camera.WorldActivation.EmitRenderUnlessBootHeld(context);
        }
    }

    internal static void EmitSetCameraPosition(NesLoweringContext context, Portable2DNesCamera camera, FunctionCall call)
    {
        var builder = context.Builder;
        var operation = Portable2DAnalysis.ReadSetCameraPosition(call, call.Span, camera.Calls.Site(call));
        var config = camera.ConfiguredCamera();
        var step = camera.CameraStep(config);

        // While the background's page shows (#3747) the camera stays where the scene comes back, and while a band of the
        // scene's rows is written again (#3983) where the band's columns are.
        var pageShown = builder.CreateLabel("nes_camera_page_shown");
        camera.EmitJumpWhileCameraPageShown(pageShown);
        camera.EmitJumpWhileCameraSceneRowsLeft(pageShown);

        // A call stores what it sets (#3609): only axes the camera actually moves on (MovingAxes).
        var movesHorizontally = camera.Streaming.StreamsColumns;
        var hasHorizontalTarget = movesHorizontally && operation.Sets.HasFlag(ScrollAxes.Horizontal);
        var hasVerticalTarget = (operation.Sets & camera.Streaming.MovingAxes).HasFlag(ScrollAxes.Vertical);
        if (hasVerticalTarget)
        {
            EmitCameraTarget(
                context,
                operation.Y,
                step.Vertical,
                camera.CameraRam.SetPositionTargetYLow,
                camera.KeepsYInAByte(config) ? null : camera.CameraRam.SetPositionTargetYHigh);
            if (camera.KeepsActiveTop())
            {
                EmitKeepYTargetBelowTheActiveTop(builder, camera.CameraRam, camera.Activation);
            }
        }

        if (hasHorizontalTarget)
        {
            EmitCameraTarget(context, operation.X, step.Horizontal, camera.CameraRam.WalkTarget, camera.CameraRam.WalkTargetHigh);
            camera.EmitKeepXTargetInActiveStillRing(config);
        }

        EmitWalkCameraToTargets(context, camera, movesHorizontally, hasVerticalTarget);
        builder.LoadAImmediate(Portable2DNesCamera.CameraPublicationStateReady);
        builder.StoreAAbsolute(camera.CameraRam.ScrollApplied);
        builder.Label(pageShown);
    }

    // One frame's walk toward the targets the last camera_set_position stored, on the axes the camera moves on.
    internal static void EmitWalkCameraToTargets(
        NesLoweringContext context,
        Portable2DNesCamera camera,
        bool movesHorizontally,
        bool hasVerticalTarget)
    {
        var builder = context.Builder;
        var config = camera.ConfiguredCamera();
        var step = camera.CameraStep(config);
        var usePackedColumns = camera.Setup.UsePackedColumns;
        var keepsXInAByte = camera.KeepsXInAByte(config);
        var keepsYInAByte = camera.KeepsYInAByte(config);
        var columnHoldFlag = usePackedColumns
            ? Portable2DNesCamera.PendingCameraStreamNone
            : Portable2DNesCamera.PendingCameraStreamColumn;
        if (movesHorizontally)
        {
            if (config.CanStreamColumns)
            {
                if (keepsXInAByte)
                {
                    EmitWalkByteCameraAxisToTarget(
                        builder,
                        camera.CameraRam,
                        camera.CameraRam.WalkTarget,
                        camera.CameraRam.X,
                        camera.CameraRam.NewX,
                        () => camera.EmitStreamColumnForCameraPosition(config),
                        "nes_camera_x",
                        step.Horizontal,
                        columnHoldFlag);
                }
                else
                {
                    EmitWalkCameraAxisToTarget(
                        builder,
                        camera.CameraRam,
                        camera.CameraRam.WalkTarget,
                        camera.CameraRam.WalkTargetHigh,
                        camera.CameraRam.X,
                        camera.CameraRam.XHigh,
                        camera.CameraRam.NewX,
                        camera.CameraRam.XHigh,
                        () => camera.EmitStreamColumnForCameraPosition(config),
                        "nes_camera_x",
                        step.Horizontal,
                        columnHoldFlag);
                }
            }
            else if (config.MapWidth > 32)
            {
                if (keepsXInAByte)
                {
                    EmitWalkByteCameraAxisToTarget(
                        builder,
                        camera.CameraRam,
                        camera.CameraRam.WalkTarget,
                        camera.CameraRam.X,
                        camera.CameraRam.NewX,
                        () => camera.EmitTrackCameraXPosition(config),
                        "nes_camera_x",
                        step.Horizontal);
                }
                else
                {
                    EmitWalkCameraAxisToTarget(
                        builder,
                        camera.CameraRam,
                        camera.CameraRam.WalkTarget,
                        camera.CameraRam.WalkTargetHigh,
                        camera.CameraRam.X,
                        camera.CameraRam.XHigh,
                        camera.CameraRam.NewX,
                        camera.CameraRam.XHigh,
                        () => camera.EmitTrackCameraXPosition(config),
                        "nes_camera_x",
                        step.Horizontal);
                }
            }
            else
            {
                builder.LoadAAbsolute(camera.CameraRam.WalkTarget);
                builder.StoreAZeroPage(camera.CameraRam.NewX);
                builder.StoreAZeroPage(camera.CameraRam.X);
                builder.LoadAAbsolute(camera.CameraRam.WalkTargetHigh);
                builder.StoreAAbsolute(camera.CameraRam.XHigh);
                if (camera.KeepsSignedXOverAStillRing(config))
                {
                    builder.LoadAZeroPage(camera.CameraRam.X);
                    builder.StoreAZeroPage(camera.CameraRam.TileColumn);
                    builder.LoadAAbsolute(camera.CameraRam.XHigh);
                    for (var i = 0; i < 3; i++)
                    {
                        builder.ShiftRightA();
                        builder.RotateRightZeroPage(camera.CameraRam.TileColumn);
                    }
                }
                else
                {
                    builder.LoadAZeroPage(camera.CameraRam.NewX);
                    builder.ShiftRightA();
                    builder.ShiftRightA();
                    builder.ShiftRightA();
                    builder.StoreAZeroPage(camera.CameraRam.TileColumn);
                }

                builder.LoadAImmediate(0);
                builder.StoreAAbsolute(camera.CameraRam.TileColumnHigh);
                if (usePackedColumns)
                {
                    camera.EmitPublishVisibleCameraX();
                }
            }
        }

        if (hasVerticalTarget)
        {
            if (!config.UseFourScreenNametables)
            {
                throw new InternalCompilerError(
                    "The compiler takes four-screen nametables for every program whose camera moves vertically (NesRomCompiler).");
            }

            if (keepsYInAByte)
            {
                EmitWalkByteCameraAxisToTarget(
                    builder,
                    camera.CameraRam,
                    camera.CameraRam.SetPositionTargetYLow,
                    camera.CameraRam.Y,
                    camera.CameraRam.NewY,
                    () => camera.EmitTrackCameraYPosition(config),
                    "nes_camera_y",
                    step.Vertical);
            }
            else
            {
                EmitWalkCameraAxisToTarget(
                    builder,
                    camera.CameraRam,
                    camera.CameraRam.SetPositionTargetYLow,
                    camera.CameraRam.SetPositionTargetYHigh,
                    camera.CameraRam.Y,
                    camera.CameraRam.YHigh,
                    camera.CameraRam.NewY,
                    camera.CameraRam.YHigh,
                    () => camera.EmitTrackCameraYPosition(config),
                    "nes_camera_y",
                    step.Vertical);
            }
        }
    }

    // The camera as Sprite.DrawWorld and Camera.Follow read it: low byte in A, high byte in X.
    internal static void EmitCameraPositionToAx(NesLoweringContext context, Portable2DNesCamera camera, bool isX)
    {
        if (isX)
        {
            camera.EmitCameraByteToA(NesCameraByte.XHigh);
            context.Builder.TransferAToX();
            camera.EmitCameraByteToA(NesCameraByte.XLow);
        }
        else
        {
            camera.EmitCameraByteToA(NesCameraByte.YHigh);
            context.Builder.TransferAToX();
            camera.EmitCameraByteToA(NesCameraByte.YLow);
        }
    }

    internal static void EmitVerticalScrollMax(NesLoweringContext context, Portable2DNesCamera camera, SourceSpan at)
    {
        var builder = context.Builder;
        if (camera.Setup.RepeatsWorldVertically)
        {
            throw SdkVerticalRepeat.NoVerticalScrollMax("nes");
        }

        var bandRows = camera.VerticalScrollMaxBandRows();
        if (camera.PackedWorldVerticalRows() is { } worldRows)
        {
            EmitActiveWorldVerticalScrollMax(builder, camera.Activation.ActiveWorld, worldRows, bandRows, camera.Setup.PlayfieldRows, at);
            return;
        }

        builder.LoadAImmediate(SdkCameraInit.VerticalScrollMax(at, bandRows, camera.Setup.PlayfieldRows));
    }

    private static void EmitActiveWorldVerticalScrollMax(
        INesCodeBuilder builder,
        ushort activeWorldAddress,
        IReadOnlyList<int> worldRows,
        int bandRows,
        int playfieldRows,
        SourceSpan at)
    {
        var limits = worldRows
            .Select(rows => SdkCameraInit.VerticalScrollMax(at, Math.Min(bandRows, rows), playfieldRows))
            .ToArray();
        if (limits.All(limit => limit == limits[0]))
        {
            builder.LoadAImmediate(limits[0]);
            return;
        }

        var end = builder.CreateLabel("camera_vertical_scroll_end");
        builder.LoadXAbsolute(activeWorldAddress);
        for (var index = 0; index < limits.Length - 1; index++)
        {
            var next = builder.CreateLabel("camera_vertical_scroll_next");
            builder.CompareXImmediate(checked((byte)index));
            builder.BranchRelative(0xD0, next); // BNE
            builder.LoadAImmediate(limits[index]);
            builder.JumpAbsolute(end);
            builder.Label(next);
        }

        builder.LoadAImmediate(limits[^1]);
        builder.Label(end);
    }

    internal static void EmitFollowVerticalLimit(NesLoweringContext context, Portable2DNesCamera camera, SourceSpan at)
    {
        var builder = context.Builder;
        var start = camera.FollowVerticalLimitStartRow();
        if (start is < 0)
        {
            builder.LoadAImmediate((byte)((start.Value * SdkCameraStreamPlan.TilePixels) & 0xFF));
            builder.LoadXImmediate(0xFF);
            return;
        }

        if (start is 0)
        {
            EmitVerticalScrollMax(context, camera, at);
            builder.LoadXImmediate(0);
            return;
        }

        // The active scene's start, which its activation keeps: above a short scene, else 0, a scene with a limit.
        var limit = builder.CreateLabel("camera_follow_limit_of_scene");
        var end = builder.CreateLabel("camera_follow_limit_end");
        builder.LoadAAbsolute(camera.Activation.StartRow);
        builder.BranchRelative(0xF0, limit); // BEQ
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.ShiftLeftA();
        builder.LoadXImmediate(0xFF);
        builder.JumpAbsolute(end);
        builder.Label(limit);
        EmitVerticalScrollMax(context, camera, at);
        builder.LoadXImmediate(0);
        builder.Label(end);
    }

    private static void EmitKeepYTargetBelowTheActiveTop(INesCodeBuilder builder, Portable2DNesRam.CameraState cameraRam, Portable2DNesRam.WorldActivationBlock activation)
    {
        var done = builder.CreateLabel("nes_camera_target_below_top");
        var raise = builder.CreateLabel("nes_camera_target_to_top");
        builder.LoadAAbsolute(cameraRam.SetPositionTargetYHigh);
        builder.BranchRelative(0x10, done); // BPL: a target from 0
        builder.LoadAAbsolute(activation.TopYHigh);
        builder.BranchRelative(0x10, raise); // BPL: a top of 0
        builder.LoadAAbsolute(cameraRam.SetPositionTargetYLow);
        builder.CompareAbsolute(activation.TopYLow);
        builder.LoadAAbsolute(cameraRam.SetPositionTargetYHigh);
        builder.SubtractAbsolute(activation.TopYHigh);
        builder.BranchRelative(0xB0, done); // BCS: at the top or below it
        builder.Label(raise);
        builder.LoadAAbsolute(activation.TopYLow);
        builder.StoreAAbsolute(cameraRam.SetPositionTargetYLow);
        builder.LoadAAbsolute(activation.TopYHigh);
        builder.StoreAAbsolute(cameraRam.SetPositionTargetYHigh);
        builder.Label(done);
    }

    private static void EmitCameraTarget(
        NesLoweringContext context,
        SdkWordExpression requested,
        SdkCameraAxisStep step,
        ushort lowAddress,
        ushort? highAddress)
    {
        var builder = context.Builder;
        var expressions = context.Expressions;
        if (requested is SdkWordExpression.Constant constant)
        {
            var target = step.Target(constant.Value);
            builder.LoadAImmediate((byte)(target & 0xFF));
            builder.StoreAAbsolute(lowAddress);
            if (highAddress is { } constantHigh)
            {
                builder.LoadAImmediate((byte)((target >> 8) & 0xFF));
                builder.StoreAAbsolute(constantHigh);
            }

            return;
        }

        if (step.LargestPosition is { } largest)
        {
            var insideLabel = builder.CreateLabel("nes_camera_target_inside");
            var largestLabel = builder.CreateLabel("nes_camera_target_largest");
            var smallestLabel = builder.CreateLabel("nes_camera_target_smallest");
            var endLabel = builder.CreateLabel("nes_camera_target_end");
            var smallest = step.SmallestPosition;
            expressions.EmitWordExpressionToA(requested, highByte: true);
            if (smallest == 0)
            {
                builder.BranchRelative(0x30, smallestLabel); // BMI: a negative target
            }
            else
            {
                var notBelowLabel = builder.CreateLabel("nes_camera_target_not_below");
                builder.XorImmediate(0x80);
                builder.CompareImmediate((byte)(((smallest >> 8) & 0xFF) ^ 0x80));
                builder.BranchRelative(0x90, smallestLabel); // BCC
                builder.BranchRelative(0xD0, notBelowLabel); // BNE
                expressions.EmitWordExpressionToA(requested, highByte: false);
                builder.CompareImmediate((byte)(smallest & 0xFF));
                builder.BranchRelative(0x90, smallestLabel); // BCC
                builder.Label(notBelowLabel);
                expressions.EmitWordExpressionToA(requested, highByte: true);
                builder.BranchRelative(0x30, insideLabel); // BMI
            }

            builder.CompareImmediate((byte)((largest >> 8) & 0xFF));
            builder.BranchRelative(0x90, insideLabel); // BCC
            builder.BranchRelative(0xD0, largestLabel); // BNE
            expressions.EmitWordExpressionToA(requested, highByte: false);
            builder.CompareImmediate((byte)(largest & 0xFF));
            builder.BranchRelative(0xF0, insideLabel); // BEQ
            builder.BranchRelative(0x90, insideLabel); // BCC
            builder.Label(largestLabel);
            builder.LoadAImmediate((byte)(largest & 0xFF));
            builder.StoreAAbsolute(lowAddress);
            builder.LoadAImmediate((byte)((largest >> 8) & 0xFF));
            builder.JumpAbsolute(endLabel);
            builder.Label(smallestLabel);
            builder.LoadAImmediate((byte)(smallest & 0xFF));
            builder.StoreAAbsolute(lowAddress);
            if (smallest != 0)
            {
                builder.LoadAImmediate((byte)((smallest >> 8) & 0xFF));
            }

            builder.JumpAbsolute(endLabel);
            builder.Label(insideLabel);
            expressions.EmitWordExpressionToA(requested, highByte: false);
            builder.StoreAAbsolute(lowAddress);
            expressions.EmitWordExpressionToA(requested, highByte: true);
            builder.Label(endLabel);
        }
        else
        {
            expressions.EmitWordExpressionToA(requested, highByte: false);
            builder.StoreAAbsolute(lowAddress);
            expressions.EmitWordExpressionToA(requested, highByte: true);
        }

        if (highAddress is { } high)
        {
            builder.StoreAAbsolute(high);
        }
    }

    private static void EmitWalkByteCameraAxisToTarget(
        INesCodeBuilder builder,
        Portable2DNesRam.CameraState cameraRam,
        ushort targetAddress,
        byte currentAddress,
        byte stepTargetAddress,
        Action emitTrackStep,
        string labelPrefix,
        SdkCameraAxisStep step,
        byte holdFlag = 0)
    {
        var loopLabel = builder.CreateLabel(labelPrefix + "_walk");
        var budgetOkLabel = builder.CreateLabel(labelPrefix + "_walk_budget_ok");
        var reachedCheckLabel = builder.CreateLabel(labelPrefix + "_walk_moving");
        var stepForwardLabel = builder.CreateLabel(labelPrefix + "_walk_forward");
        var doStepLabel = builder.CreateLabel(labelPrefix + "_walk_step");
        var endLabel = builder.CreateLabel(labelPrefix + "_walk_end");

        builder.LoadAImmediate(checked((byte)step.MaxPixels));
        builder.StoreAAbsolute(cameraRam.WalkSteps);

        builder.Label(loopLabel);
        builder.LoadAAbsolute(cameraRam.WalkSteps);
        builder.BranchRelative(0xD0, budgetOkLabel);
        builder.JumpAbsolute(endLabel);

        builder.Label(budgetOkLabel);
        builder.SetCarry();
        builder.SubtractImmediate(1);
        builder.StoreAAbsolute(cameraRam.WalkSteps);

        builder.LoadAAbsolute(targetAddress);
        builder.SetCarry();
        builder.SubtractZeroPage(currentAddress);
        builder.BranchRelative(0xD0, reachedCheckLabel);
        builder.JumpAbsolute(endLabel);

        builder.Label(reachedCheckLabel);
        builder.BranchRelative(0xB0, stepForwardLabel); // BCS: target >= current

        EmitHoldAtTileEdgeWhilePending(builder, cameraRam, currentAddress, forward: false, holdFlag, endLabel);
        builder.LoadAZeroPage(currentAddress);
        builder.SetCarry();
        builder.SubtractImmediate(1);
        builder.StoreAZeroPage(stepTargetAddress);
        builder.JumpAbsolute(doStepLabel);

        builder.Label(stepForwardLabel);
        EmitHoldAtTileEdgeWhilePending(builder, cameraRam, currentAddress, forward: true, holdFlag, endLabel);
        builder.LoadAZeroPage(currentAddress);
        builder.ClearCarry();
        builder.AddImmediate(1);
        builder.StoreAZeroPage(stepTargetAddress);

        builder.Label(doStepLabel);
        emitTrackStep();
        builder.JumpAbsolute(loopLabel);

        builder.Label(endLabel);
    }

    private static void EmitWalkCameraAxisToTarget(
        INesCodeBuilder builder,
        Portable2DNesRam.CameraState cameraRam,
        ushort targetLowAddress,
        ushort targetHighAddress,
        byte currentLowAddress,
        ushort currentHighAddress,
        byte stepTargetLowAddress,
        ushort stepTargetHighAddress,
        Action emitTrackStep,
        string labelPrefix,
        SdkCameraAxisStep step,
        byte holdFlag = 0)
    {
        var loopLabel = builder.CreateLabel(labelPrefix + "_walk");
        var budgetOkLabel = builder.CreateLabel(labelPrefix + "_walk_budget_ok");
        var stepForwardLabel = builder.CreateLabel(labelPrefix + "_walk_forward");
        var doStepLabel = builder.CreateLabel(labelPrefix + "_walk_step");
        var endLabel = builder.CreateLabel(labelPrefix + "_walk_end");

        builder.LoadAImmediate(checked((byte)step.MaxPixels));
        builder.StoreAAbsolute(cameraRam.WalkSteps);

        builder.Label(loopLabel);
        builder.LoadAAbsolute(cameraRam.WalkSteps);
        builder.BranchRelative(0xD0, budgetOkLabel); // BNE
        builder.JumpAbsolute(endLabel);

        builder.Label(budgetOkLabel);
        builder.SetCarry();
        builder.SubtractImmediate(1);
        builder.StoreAAbsolute(cameraRam.WalkSteps);

        var positionDiffersLabel = builder.CreateLabel(labelPrefix + "_walk_position_differs");
        builder.LoadAZeroPage(currentLowAddress);
        builder.CompareAbsolute(targetLowAddress);
        builder.BranchRelative(0xD0, positionDiffersLabel); // BNE
        builder.LoadAAbsolute(currentHighAddress);
        builder.CompareAbsolute(targetHighAddress);
        builder.BranchRelative(0xD0, positionDiffersLabel); // BNE
        builder.JumpAbsolute(endLabel);
        builder.Label(positionDiffersLabel);
        builder.LoadAAbsolute(currentHighAddress);
        builder.StoreAZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.LoadAAbsolute(targetLowAddress);
        builder.SetCarry();
        builder.SubtractZeroPage(currentLowAddress);
        builder.LoadAAbsolute(targetHighAddress);
        builder.SubtractZeroPage(NesLoweringMemory.Runtime.ExpressionScratch);
        builder.BranchRelative(0x10, stepForwardLabel); // BPL

        EmitHoldAtTileEdgeWhilePending(builder, cameraRam, currentLowAddress, forward: false, holdFlag, endLabel);
        builder.LoadAZeroPage(currentLowAddress);
        builder.SetCarry();
        builder.SubtractImmediate(1);
        builder.StoreAZeroPage(stepTargetLowAddress);
        builder.LoadAAbsolute(currentHighAddress);
        builder.SubtractImmediate(0);
        builder.StoreAAbsolute(stepTargetHighAddress);
        builder.JumpAbsolute(doStepLabel);

        builder.Label(stepForwardLabel);
        EmitHoldAtTileEdgeWhilePending(builder, cameraRam, currentLowAddress, forward: true, holdFlag, endLabel);
        builder.LoadAZeroPage(currentLowAddress);
        builder.ClearCarry();
        builder.AddImmediate(1);
        builder.StoreAZeroPage(stepTargetLowAddress);
        builder.LoadAAbsolute(currentHighAddress);
        builder.AddImmediate(0);
        builder.StoreAAbsolute(stepTargetHighAddress);

        builder.Label(doStepLabel);
        emitTrackStep();
        builder.JumpAbsolute(loopLabel);

        builder.Label(endLabel);
    }

    private static void EmitHoldAtTileEdgeWhilePending(
        INesCodeBuilder builder,
        Portable2DNesRam.CameraState cameraRam,
        byte currentAddress,
        bool forward,
        byte pendingFlag,
        string endLabel)
    {
        if (pendingFlag == 0)
        {
            return;
        }

        var stepLabel = builder.CreateLabel("nes_camera_walk_crosses_free");
        builder.LoadAZeroPage(currentAddress);
        builder.AndImmediate(0x07);
        if (forward)
        {
            builder.CompareImmediate(0x07);
        }

        builder.BranchRelative(0xD0, stepLabel); // BNE
        builder.LoadAAbsolute(cameraRam.PendingStreamFlags);
        builder.AndImmediate(pendingFlag);
        builder.BranchRelative(0xF0, stepLabel); // BEQ
        builder.JumpAbsolute(endLabel);
        builder.Label(stepLabel);
    }
}
