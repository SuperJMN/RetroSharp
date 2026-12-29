namespace RetroSharp.Sdk.Portable2D.MasterSystem;

using RetroSharp.Core;
using RetroSharp.MasterSystem.Lowering;
using RetroSharp.Parser;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.Z80Family;
using RetroSharp.Z80Family.Lowering;

/// <summary>
/// Portable2D's Master System / Game Gear lowering for camera set-up (<c>Camera.Init</c>), queries (<c>Camera.X</c>,
/// <c>Camera.Y</c>, <c>Camera.VerticalScrollMax</c>, <c>Camera.FollowVerticalLimit</c>), target storage
/// (<c>Camera.SetPosition</c>), and walk routines (<c>camera_step_x</c>, <c>camera_step_y</c>).
/// </summary>
internal static class Portable2DMasterSystemCameraEmitter
{
    private static Portable2DZ80FamilyCameraStepAxis XAxis(Portable2DMasterSystemCamera camera) =>
        XAxis(camera.Ram.Camera.Required());

    private static Portable2DZ80FamilyCameraStepAxis XAxis(Portable2DMasterSystemRam.CameraBlock cam) =>
        new(true, cam.TargetXLow, (ushort)(cam.TargetXLow + 1), cam.XLow, (ushort)(cam.XLow + 1));

    private static Portable2DZ80FamilyCameraStepAxis YAxis(Portable2DMasterSystemCamera camera) =>
        YAxis(camera.Ram.Camera.Required());

    private static Portable2DZ80FamilyCameraStepAxis YAxis(Portable2DMasterSystemRam.CameraBlock cam) =>
        new(false, cam.TargetYLow, (ushort)(cam.TargetYLow + 1), cam.YLow, (ushort)(cam.YLow + 1));

    internal static void EmitCameraInit(MasterSystemLoweringContext context, Portable2DMasterSystemCamera camera, FunctionSyntax function, FunctionCall call, Sdk2DCallSite site)
    {
        var resolved = TargetIntrinsicResolver.ResolveCall(function, call, context.Intrinsics, resourceDeclarations: context.ResourceDeclarations);
        var init = Portable2DAnalysis.ReadCameraInit(resolved, call.Span, site);
        var rules = camera.Rules();
        if (camera.ShapeRepeatsVertically)
        {
            init = SdkVerticalRepeat.Camera(rules, init, camera.VerticalRepeatAt);
            SdkVerticalRepeat.RequireScene(camera.TargetId, camera.VerticalRepeatAt, init.StreamY, camera.ShapeHeight);
        }

        SdkCameraInit.Require(rules, init);

        // A program that never places or applies the camera has no camera routines: the boot image already shows the
        // world from its start, and the start routine puts the camera's X there.
        if (!camera.IsUsed)
        {
            return;
        }

        // A later Camera.Init draws the screen again for a camera that streams, as the boot drew it.
        if (camera.RestartsScreen && camera.Restarts.Contains(init.Site))
        {
            context.Builder.Call(SdkCameraInit.RestartLabel);
            return;
        }

        context.Builder.Call(Portable2DMasterSystemCamera.ResetStateLabel);
    }

    internal static void EmitSetCameraPosition(MasterSystemLoweringContext context, Portable2DMasterSystemCamera camera, FunctionCall call, Sdk2DCallSite site)
    {
        var position = Portable2DAnalysis.ReadSetCameraPosition(call, context.Intrinsics, site);
        var step = camera.Step;
        var walk = new Portable2DZ80FamilyCameraStep(new MasterSystemCameraStepPrimitives(context, camera));
        if (position.Sets.HasFlag(ScrollAxes.Horizontal))
        {
            walk.EmitStoreTarget(position.X, XAxis(camera), step.Horizontal);
        }

        if (camera.Features.StreamsRows && position.Sets.HasFlag(ScrollAxes.Vertical))
        {
            walk.EmitStoreTarget(position.Y, YAxis(camera), step.Vertical);
        }
    }

    internal static void EmitStepRoutine(bool horizontal, string label, MasterSystemLoweringContext context, Portable2DMasterSystemCamera camera)
    {
        var step = camera.Step;
        var walk = new Portable2DZ80FamilyCameraStep(new MasterSystemCameraStepPrimitives(context, camera));
        if (horizontal)
        {
            walk.EmitWalkRoutine(label, XAxis(camera), step.Horizontal);
        }
        else
        {
            walk.EmitWalkRoutine(label, YAxis(camera), step.Vertical);
        }
    }

    internal static void EmitVerticalScrollMax(MasterSystemLoweringContext context, Portable2DMasterSystemCamera camera, SourceSpan at)
    {
        if (camera.WorldRepeatsVertically)
        {
            throw SdkVerticalRepeat.NoVerticalScrollMax(camera.TargetId, at);
        }

        if (camera.WorldHeights is { } heights)
        {
            Portable2DZ80FamilyCameraFollowLimit.EmitByteFromActiveWorldHeight(
                context.Builder,
                camera.Ram.WorldActivation.Required().HeightLow,
                camera.PlayfieldRows,
                heights,
                at);
            return;
        }

        var height = camera.CameraHeight ?? SdkCameraInit.World(camera.Rules()).Height;
        context.Builder.LoadAImmediate(SdkCameraInit.VerticalScrollMax(at, height, camera.PlayfieldRows));
    }

    internal static void EmitFollowVerticalLimit(MasterSystemLoweringContext context, Portable2DMasterSystemCamera camera, SourceSpan at)
    {
        var builder = context.Builder;
        if (SdkCameraInit.FixedFollowY(camera.ConstantStartRow) is { } y)
        {
            builder.LoadHl(unchecked((ushort)y));
            return;
        }

        if (camera.DescriptorStartRow is not null)
        {
            Portable2DZ80FamilyCameraFollowLimit.EmitFromActiveWorldHeight(
                builder,
                camera.Ram.WorldActivation.Required().HeightLow,
                camera.PlayfieldRows,
                () =>
                {
                    camera.EmitStartRowToHl();
                    builder.AddHlHl();
                    builder.AddHlHl();
                    builder.AddHlHl();
                });
            return;
        }

        if (camera.WorldHeights is null && camera.CameraHeight is { } named && SdkCameraInit.LargestY(named, camera.PlayfieldRows) > byte.MaxValue)
        {
            builder.LoadHl((ushort)SdkCameraInit.LargestY(named, camera.PlayfieldRows));
            return;
        }

        if (camera.WorldHeights is null || camera.WorldHeights.All(height => SdkCameraInit.LargestY(height, camera.PlayfieldRows) <= byte.MaxValue))
        {
            EmitVerticalScrollMax(context, camera, at);
            builder.LoadLFromA();
            builder.LoadHImmediate(0);
            return;
        }

        Portable2DZ80FamilyCameraFollowLimit.EmitFromActiveWorldHeight(
            builder,
            camera.Ram.WorldActivation.Required().HeightLow,
            camera.PlayfieldRows);
    }

    private sealed class MasterSystemCameraStepPrimitives(MasterSystemLoweringContext context, Portable2DMasterSystemCamera camera)
        : IPortable2DZ80FamilyCameraStepPrimitives
    {
        public IZ80FamilyCodeBuilder Builder => context.Builder;

        public ushort PixelsLeft => camera.Ram.CameraEdges.Required().PixelsLeft;

        public Portable2DZ80FamilyCameraStepAxis PlacedAxis(bool horizontal, bool bothAxes) =>
            horizontal ? XAxis(camera) : YAxis(camera);

        public void EmitWordExpressionToA(SdkWordExpression expression, bool highByte) =>
            context.Expressions.EmitWordExpressionToA(expression, highByte);

        public void EmitTargetStored(Portable2DZ80FamilyCameraStepAxis axis)
        {
        }

        public void EmitPlacingBothAxes()
        {
        }

        public void EmitPixelInTileToA(bool horizontal)
        {
            context.Builder.LoadA(horizontal ? camera.Ram.Camera.Required().XLow : camera.Ram.Camera.Required().YLow);
            context.Builder.AndImmediate(7);
        }

        public void EmitMoving(bool horizontal) => camera.EmitMoved();

        public void EmitMoveInsideTile(bool horizontal, bool forward) => camera.EmitMoveInsideTile(horizontal, forward);

        public void EmitCross(bool horizontal, bool forward, string held) => camera.EmitCross(horizontal, forward);
    }
}
