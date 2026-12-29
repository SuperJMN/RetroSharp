namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.NES.Lowering;

/// <summary>The selected program's boundary and the transfers of this particular cartridge layout.</summary>
internal sealed record Portable2DNesFrame(SdkFrameBoundaryPlan Boundary, int? BandRows, long AnimationCycles)
{
    internal string RedrawOverrun(NesWindowCost cost, long redrawCycles)
    {
        var parts = new List<string> { $"takes up to {redrawCycles}" };
        var remedies = new List<string>();
        if (AnimationCycles > 0)
        {
            parts.Add($"its Tiled animation commit, on frames of its own, up to {AnimationCycles}");
            remedies.Add("animate fewer placements");
        }

        if (cost.OamCycles > 0)
        {
            parts.Add($"publishing {cost.OamBytes / 4} retained hardware sprites {cost.OamCycles}");
            remedies.Add("retain fewer sprites");
        }

        return $"{string.Join(", ", parts)} CPU cycles of the NTSC video-safe window per frame; with the frame boundary that is up to {cost.Cycles}, but only {cost.Limit} are available{(remedies.Count == 0 ? "" : $". To fit, {string.Join(", ", remedies.SkipLast(1))}{(remedies.Count > 1 ? " or " : "")}{remedies[^1]}")}";
    }
}

public sealed partial class Portable2DNesExtension
{
    private Portable2DNesFrame frame = null!;

    public override NesVBlankWork PlanVBlank(NesVBlankSetup setup)
    {
        var runtime = Background.Image.Runtime;
        var cycles = TransferCommitCycles(setup.UsesPackedColumns, TransferCapacity);
        var boundary = SdkFrameBoundaryPlan.Create(
            new SdkFrameBoundaryProgram
            {
                WaitsForFrames = setup.WaitsForFrames,
                DrawsSprites = draws.Count != 0,
                WritesSpriteEntries = setup.WritesSpriteEntries,
                SetsVBlankScroll = setup.SetsVBlankScroll,
                WritesPalette = setup.WritesPalette,
                UsesCamera = Background.Image.StreamsMap && HasCamera,
                WritesTilemapAtRunTime = Background.TilemapSets.Queue.IsUsed,
                DrainsTileChanges = runtime.CollectsTiles || runtime.SetsTiles,
                AnimatesTiles = cycles > 0,
                ShowsPage = Background.TilemapSets.ShowsPage,
            },
            new SdkFrameBoundaryTarget { UsesPackedCameraRuntime = setup.UsesPackedColumns });
        var band = boundary.PublishesPage ? TransferBand() : null;
        frame = new Portable2DNesFrame(boundary, band?.Rows, cycles);
        var drain = boundary.Has(SdkFrameBoundaryJob.TileChangeDrain)
            ? Portable2DNesTileChanges.DrainCycles(setup.WritesCellPalettes) : 0;
        return new NesVBlankWork
        {
            OamBytes = Math.Min(256, patterns.RetainedOamBytes(draws)),
            HideAfterPublication = objectsToHide,
            WritesScroll = boundary.PublishesCameraScroll,
            ReleasesRendering = boundary.PublishesPage,
            UploadCycles = cycles,
            DrainCycles = drain,
            DrainOverrun = cost => WorldRedrawTarget.Unfitted(
                runtime.CollectsTiles,
                runtime.SetsTiles,
                frame.RedrawOverrun(cost, drain),
                WorldRedrawTarget.RedrawCall(Operations.TileChangeProgram.EachOnce(), Background.Background.SetTileNames)),
            Column = band is { } column
                ? new NesColumnUpload($"a column of a dialogue box's band of {column.Rows} rows", "cover fewer rows with Scene.Cover(rows)", column.At)
                : null,
            ContributorId = Portable2DCpuWork.WorldCommit,
            Unknowns = Portable2DCpuWork.Unknowns,
        };
    }

    public override void EmitFrameWaitPreparation(NesLoweringContext context)
    {
        var active = RequireCamera();
        RequireScenePage().EmitFrameWaitStart();
        active.EmitStagePendingCameraColumn();
        RequireTilemapWrites().EmitFrameCellFeed(context);
        if (active.ControlsScroll)
        {
            active.EmitStaticColumnStagingIfUsed();
        }
    }

    public override void EmitVBlankWork(NesLoweringContext context)
    {
        var active = RequireCamera();
        if (active.ControlsScroll)
        {
            active.EmitCameraApplication();
            return;
        }

        // A pending upload owns this blank. The idle path drains changed cells and writes any covered rows.
        var builder = context.Builder;
        if (active.HasTileAnimation && (active.ChangesTiles || frame.BandRows is not null))
        {
            var drain = builder.CreateLabel("nes_static_collect_drain");
            var done = builder.CreateLabel("nes_static_animation_done");
            active.EmitStaticTransfer(drain);
            builder.JumpAbsolute(done);
            builder.Label(drain);
            EmitWrites();
            builder.Label(done);
        }
        else
        {
            active.EmitStaticTransfer(null);
            EmitWrites();
        }

        void EmitWrites()
        {
            RequireTileChanges().EmitCollectibleStaticDrain();
            if (frame.BandRows is not null)
            {
                active.EmitSceneRowsColumnTransfer();
            }
        }
    }

    public override void EmitAfterVBlank(NesLoweringContext context)
    {
        var active = RequireCamera();
        if (active.ControlsScroll)
        {
            active.EmitStaticColumnSettlingIfUsed();
            active.EmitCaptureCameraScroll();
        }

        RequireTileChanges().EmitRelease();
        if (frame.Boundary.CountsSteps)
        {
            context.Builder.IncrementAbsolute(NesLoweringMemory.Runtime.GameplayTickCount);
        }
    }
}
