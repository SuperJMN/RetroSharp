namespace RetroSharp.Sdk.Portable2D.GameBoy;

using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.GameBoy.Lowering;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D.Tiled;

internal sealed record Portable2DGameBoyFrame(SdkFrameBoundaryPlan Boundary, bool Packed, bool Applies, bool Scrolls)
{
    internal bool CommitsPackedCamera => Packed && Applies;
    internal bool CommitsUnpackedCamera => !Packed && Applies && Scrolls;
}

public sealed partial class Portable2DGameBoyExtension
{
    private Portable2DGameBoyFrame currentFrame = null!;

    public override void PrepareFrame(GameBoyFramePlan frame)
    {
        var boundary = SdkFrameBoundaryPlan.Create(
            new SdkFrameBoundaryProgram
            {
                WaitsForFrames = frame.WaitsForFrames,
                DrawsSprites = UsesSpriteTable,
                WritesSpriteEntries = frame.WritesSpriteEntries,
                SetsVBlankScroll = frame.SetsVBlankScroll,
                WritesPalette = frame.WritesPalette,
                UsesCamera = Background.StaticSetup.Camera.UsesCamera,
                WritesTilemapAtRunTime = frame.WritesCells,
                DrainsTileChanges = Background.CollectsTiles || Background.SetsTiles,
                AnimatesTiles = frame.UploadsTiles,
                ShowsPage = Background.TilemapSets.ShowsPage,
            },
            new SdkFrameBoundaryTarget { UsesPackedCameraRuntime = frame.StreamsPackedMap });
        currentFrame = new Portable2DGameBoyFrame(boundary, frame.StreamsPackedMap, Operations.CameraProgram.HasApply, Background.StaticSetup.Camera.Scrolls);

        if (boundary.PublishesCameraScroll)
        {
            frame.PublishScroll();
        }

        if (Background.ActivationProgram.HoldsDisplayForPalettes(boundary.Does(SdkFrameBoundaryJob.PaletteWrites)))
        {
            frame.HoldDisplayForPalettes();
        }

        if (currentFrame.CommitsUnpackedCamera)
        {
            frame.RegisterAfterPublication(context => RequireCamera(context).EmitFrameWaitCommit());
        }

        if (boundary.Has(SdkFrameBoundaryJob.TileChangeDrain))
        {
            frame.RegisterCellDrain(EmitCellRedrawDrain);
        }

        if (boundary.CountsSteps)
        {
            frame.ObserveCompletedSteps();
        }

        foreach (var unknown in Portable2DCpuWork.Unknowns)
        {
            frame.AddCpuWork(unknown, videoSafe: boundary.MandatoryWork.Any(work =>
                work.WindowId == SdkCpuWorkWindowIds.VideoSafe && work.ContributorId == unknown.Id));
        }
    }

    public override GameBoySecondMap? SecondMap => currentFrame.Boundary.ShowsPage
        ? new GameBoySecondMap(
            Background.TilemapSets.ShowsPageBand,
            Background.StaticSetup.CoversHud,
            currentFrame.Boundary.PublishesPage ? context => RequirePage().EmitPublish(context) : null)
        : null;

    public override Action<GameBoyLoweringContext, string?>? PendingTransfer => currentFrame.CommitsPackedCamera
        ? (context, published) => RequireCamera(context).EmitCallCommitIfEdgeWaits(published)
        : null;

    // At four pixels per frame a diagonal commit leaves the column's room. The packed bound
    // also covers unpacked transfers. A map with no camera only pays for the publication and drains.
    public override IEnumerable<Diagnostic> FrameWarnings(GameBoyFramePlan frame)
    {
        var tiles = TilesPerVBlank(frame, Background.StaticSetup.Camera);
        foreach (var map in Image.Maps.Where(map => map.Animations.Count > 0))
        {
            var plan = SdkTileAnimationPlan.Create(
                "gb",
                map.Animations.Select(animation => animation.Frames.Select(source => source.DurationTicks)),
                map.Animations.Select(animation => animation.StableTileIds.Count),
                tiles,
                splitsRoots: true);
            if (plan.Warning(map.Name) is { } warning)
            {
                yield return Diagnostics.ResourceWarning(map.Name, DiagnosticCodes.TileAnimationTooShort, warning);
            }
        }
    }

    internal static int TilesPerVBlank(GameBoyFramePlan frame, SdkCameraStreamingFeatures camera) =>
        frame.TilesPerVBlank(camera.UsesCamera
            ? Portable2DGameBoyCamera.PackedCommitEdgeTCycles(camera, frame.StreamsPackedMap)
            : null);
}
