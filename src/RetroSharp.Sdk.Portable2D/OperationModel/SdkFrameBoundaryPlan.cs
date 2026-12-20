using RetroSharp.Sdk.CompilerModel;

namespace RetroSharp.Sdk.Portable2D;

/// <summary>
/// An optional video job of the program: each program has those it asks for
/// (<see cref="SdkFrameBoundaryPlan.ProgramJobs"/>), which its frame boundary does after its publication
/// (<see cref="SdkFrameBoundaryPlan.VideoJobs"/>) and a program that never waits does where it asks for its video work.
/// </summary>
public enum SdkFrameBoundaryJob
{
    /// <summary>
    /// The tile-map writes the program queued at run time, of cells whose arguments are no constants: each target
    /// writes them inside the vertical blank of the next frame boundary, a write that finds the queue full first waits
    /// for a vertical blank that empties it, and a program that never waits writes each where it sets it, in the next
    /// vertical blank (#1806).
    /// </summary>
    TilemapWrites,

    /// <summary>The drain of the queue of world cells the program collected or changed.</summary>
    TileChangeDrain,

    /// <summary>The upload of the world's animated tiles.</summary>
    TileAnimation,

    /// <summary>The edges the camera's last step brought into view (<see cref="SdkFrameBoundaryPlan.PublishesCameraScroll"/>).</summary>
    CameraEdges,

    /// <summary>
    /// The upload of the palette bytes the program wrote through <c>vblank_palette_write</c>, once each time they
    /// change: the call keeps the byte, and the vertical blank shows it (#4825).
    /// </summary>
    PaletteWrites,
}

/// <summary>A piece of work a frame does, in the window of the frame it is charged to.</summary>
/// <param name="ContributorId">The work, one of <see cref="SdkCpuWorkContributorIds"/>.</param>
/// <param name="WindowId">The window it runs in, one of <see cref="SdkCpuWorkWindowIds"/>.</param>
public sealed record SdkFrameWork(string ContributorId, string WindowId);

/// <summary>What the program does that its frame boundary publishes, read from its SDK operations.</summary>
public sealed record SdkFrameBoundaryProgram
{
    /// <summary>The program waits for frames, so it has a frame boundary.</summary>
    public required bool WaitsForFrames { get; init; }

    /// <summary>The program draws logical sprites.</summary>
    public required bool DrawsSprites { get; init; }

    /// <summary>The program writes shadow sprite table entries directly through <c>sprite_entry_set</c>.</summary>
    public bool WritesSpriteEntries { get; init; }

    /// <summary>The program calls the <c>vblank_scroll_set</c> hardware intrinsic.</summary>
    public required bool SetsVBlankScroll { get; init; }

    /// <summary>
    /// The program writes or reads palette bytes through the <c>vblank_palette_write</c> or <c>vblank_palette_read</c>
    /// hardware intrinsic, so its target keeps the palette's shadow.
    /// </summary>
    public bool WritesPalette { get; init; }

    /// <summary>The program places or applies a camera.</summary>
    public required bool UsesCamera { get; init; }

    /// <summary>
    /// The program queues tile-map writes at run time for the frame boundary: tile-map cells whose arguments are no
    /// constants, which a target finds in the program's source.
    /// </summary>
    public required bool WritesTilemapAtRunTime { get; init; }

    /// <summary>
    /// The program changes world cells at run time, by collecting from a world that holds collectibles or by setting
    /// tiles, so a queue of changed cells drains at the frame boundary. Which worlds hold collectibles, the target's
    /// world data tells.
    /// </summary>
    public required bool DrainsTileChanges { get; init; }

    /// <summary>The program's world animates tiles, which the target's world data tells.</summary>
    public required bool AnimatesTiles { get; init; }

    /// <summary>
    /// The program's draws show Flash or Glow in colors of their own, which the target tells
    /// (<see cref="SdkSpriteEffectPalette.Shows"/>).
    /// </summary>
    public bool RecolorsSprites { get; init; }

    /// <summary>The program shows the background's spare page (ScenePage, <see cref="SdkRuntimeTilemapSets.ShowsPage"/>).</summary>
    public bool ShowsPage { get; init; }

    /// <summary>Whether the program publishes a held page at the frame boundary.</summary>
    public bool PublishesPage => PublishesPageOf(WaitsForFrames, ShowsPage);

    /// <summary>
    /// Whether a program draws logical sprites (<see cref="DrawsSprites"/>), for lowering that reserves their RAM
    /// before it knows the rest of its frame boundary.
    /// </summary>
    public static bool DrawsSpritesIn(IEnumerable<SpriteDraw> operations) =>
        operations.Any();

    /// <summary>
    /// Whether a program publishes a held page (<see cref="PublishesPage"/>), for lowering that needs the answer before
    /// it knows the rest of its frame boundary.
    /// </summary>
    public static bool PublishesPageOf(bool waitsForFrames, bool showsPage) => waitsForFrames && showsPage;
}

/// <summary>A target's facts for its frame boundary.</summary>
public sealed record SdkFrameBoundaryTarget
{
    /// <summary>
    /// The target's packed camera runtime streams the camera's world: it applies the camera and prepares the world's
    /// edges in the frame, and commits them in the video-safe window.
    /// </summary>
    public required bool UsesPackedCameraRuntime { get; init; }
}

/// <summary>
/// The frame boundary, one contract for every target (ADR 0016 D2.7): what each frame wait does after the step the
/// program made, in this order.
/// <list type="number">
/// <item>The wait. A step that ends after a vertical blank has begun takes the next one: the picture keeps what the
/// last boundary published, and nothing is written while it is drawn.</item>
/// <item>One publication, of the sprites and the scroll together, so sprites show over the background they were
/// drawn against (<see cref="RetainsSprites"/>, <see cref="PublishesScroll"/>).</item>
/// <item>The video jobs the program has, each only when it has it (<see cref="VideoJobs"/>): the run-time tile-map
/// writes, the drain of collected and set tiles, tile animation, the camera's edges, the screen effect's colors, the sprite effects' colors, the palette bytes the program wrote. A job the vertical blank cannot
/// admit is deferred to a later boundary, never written while the picture is drawn.</item>
/// <item>In a program that retains sprites, what leaves a sprite not drawn since out of the next publication: on a
/// target whose draws write the sprites they reserve, the hide of those, right after each publication
/// (<see cref="SpriteHidePlan"/>); on one whose draws take the table's entries as they run, the end of their period,
/// for each publication.</item>
/// <item>Last, once the boundary's work is done, the step counter, in a program that keeps one
/// (<see cref="CountsSteps"/>).</item>
/// </list>
/// A target reads the plan and keeps only the physical boundary: how it waits and publishes, its windows and
/// budgets, its admission, and the place of the jobs whose order no program can observe (ADR 0001).
/// </summary>
public sealed record SdkFrameBoundaryPlan
{
    private SdkFrameBoundaryPlan(SdkFrameBoundaryProgram program, SdkFrameBoundaryTarget target)
    {
        WaitsForFrames = program.WaitsForFrames;
        DrawsLogicalSprites = program.DrawsSprites;
        WritesSpriteEntries = program.WritesSpriteEntries;
        RetainsSprites = program.DrawsSprites || program.WritesSpriteEntries;
        PublishesVBlankScroll = program.WaitsForFrames && program.SetsVBlankScroll;
        PublishesCameraScroll = program.WaitsForFrames && program.UsesCamera;
        ShowsPage = program.ShowsPage;
        PublishesPage = program.PublishesPage;
        CountsSteps = program.WaitsForFrames && target.UsesPackedCameraRuntime;
        ProgramJobs = Jobs(program);
        VideoJobs = program.WaitsForFrames ? ProgramJobs : new HashSet<SdkFrameBoundaryJob>();
        MandatoryWork = Work(program.WaitsForFrames, RetainsSprites, target.UsesPackedCameraRuntime);
    }

    /// <summary>The program waits for frames, so it has a frame boundary.</summary>
    public bool WaitsForFrames { get; }

    /// <summary>The program draws Portable2D logical sprites, whose entries are auto-hidden between publications.</summary>
    public bool DrawsLogicalSprites { get; }

    /// <summary>The program writes shadow sprite table entries directly through <c>sprite_entry_set</c>.</summary>
    public bool WritesSpriteEntries { get; }

    /// <summary>
    /// The program keeps its sprites in a retained table, which each frame boundary publishes and the screen shows
    /// until the next one publishes it again.
    /// </summary>
    public bool RetainsSprites { get; }

    /// <summary>
    /// <c>vblank_scroll_set</c> keeps its scroll for the frame boundary, which publishes it with the sprites (#1183, #4818).
    /// A program that never waits for a frame writes it safely at once.
    /// </summary>
    public bool PublishesVBlankScroll { get; }

    /// <summary>
    /// A camera application (<see cref="SdkCameraApplyCall"/>) or placement only steps the camera and keeps
    /// its scroll for the frame boundary, which publishes it with the sprites drawn under that camera, then admits the
    /// edges the step brought into view (#1566, #1571). A program that never waits for a frame applies its camera
    /// where it calls it, in the next vertical blank, which the application waits for (#1807).
    /// </summary>
    public bool PublishesCameraScroll { get; }

    /// <summary>
    /// The frame boundary publishes a scroll, which <c>vblank_scroll_set</c> and the camera share: the last of them
    /// before a frame wait wins.
    /// </summary>
    public bool PublishesScroll => PublishesVBlankScroll || PublishesCameraScroll;

    /// <summary>
    /// The program sets the page its background shows (ScenePage, #3705), whether or not it waits for frames, whose
    /// boundaries publish it (<see cref="PublishesPage"/>).
    /// </summary>
    public bool ShowsPage { get; }

    /// <summary>
    /// The program shows the background's spare page (ScenePage, #3705), so each frame boundary's publication shows
    /// the page the program last asked for, the spare one or the scrolled background with the scroll the program kept
    /// (<see cref="PublishesScroll"/>; a program that keeps none shows its background from its first cell, where the
    /// image holds its start), with the sprites. The scrolled background and everything that writes it go on unseen
    /// while the spare page shows.
    /// </summary>
    public bool PublishesPage { get; }

    /// <summary>
    /// The optional video jobs the program has, whether or not it waits for frames: a program that never waits does
    /// them where it asks for its video work, such as a camera application (<see cref="Has"/>). Their order is the
    /// target's: no program can observe it.
    /// </summary>
    public IReadOnlySet<SdkFrameBoundaryJob> ProgramJobs { get; }

    /// <summary>
    /// The optional video jobs each frame boundary does after its publication: the program's jobs
    /// (<see cref="ProgramJobs"/>), or none in a program that never waits for a frame.
    /// </summary>
    public IReadOnlySet<SdkFrameBoundaryJob> VideoJobs { get; }

    /// <summary>Whether each frame boundary does <paramref name="job"/>.</summary>
    public bool Does(SdkFrameBoundaryJob job) => VideoJobs.Contains(job);

    /// <summary>
    /// Whether the program has <paramref name="job"/>, wherever it does it: at its frame boundaries, or where it asks
    /// for its video work when it never waits. Code that serves both, such as a camera application, reads this.
    /// </summary>
    public bool Has(SdkFrameBoundaryJob job) => ProgramJobs.Contains(job);

    /// <summary>
    /// The program keeps a step counter, which each frame boundary advances after its publication: the counter
    /// tells the steps the program has finished, and it changes before the next step's code runs, whether or not that
    /// step polls its input. No program code reads it; the tools and tests that follow a game step by step do, over
    /// games whose world the target's packed camera runtime streams, so a program keeps one when it waits for frames
    /// and that runtime streams its world, and no other program pays its RAM or cycles (#1803).
    /// </summary>
    public bool CountsSteps { get; }

    /// <summary>The work every frame of the program does, by window, which the target's CPU-work report charges.</summary>
    public IReadOnlyList<SdkFrameWork> MandatoryWork { get; }

    public static SdkFrameBoundaryPlan Create(SdkFrameBoundaryProgram program, SdkFrameBoundaryTarget target)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(target);
        return new SdkFrameBoundaryPlan(program, target);
    }

    private static HashSet<SdkFrameBoundaryJob> Jobs(SdkFrameBoundaryProgram program)
    {
        var jobs = new HashSet<SdkFrameBoundaryJob>();
        if (program.WritesTilemapAtRunTime)
        {
            jobs.Add(SdkFrameBoundaryJob.TilemapWrites);
        }

        if (program.DrainsTileChanges)
        {
            jobs.Add(SdkFrameBoundaryJob.TileChangeDrain);
        }

        if (program.AnimatesTiles)
        {
            jobs.Add(SdkFrameBoundaryJob.TileAnimation);
        }

        if (program.UsesCamera)
        {
            jobs.Add(SdkFrameBoundaryJob.CameraEdges);
        }

        if (program.WritesPalette)
        {
            jobs.Add(SdkFrameBoundaryJob.PaletteWrites);
        }

        return jobs;
    }

    private static SdkFrameWork[] Work(bool waitsForFrames, bool retainsSprites, bool usesPackedCameraRuntime)
    {
        var work = new List<SdkFrameWork>();
        if (waitsForFrames)
        {
            work.Add(new SdkFrameWork(SdkCpuWorkContributorIds.FrameBoundaryActive, SdkCpuWorkWindowIds.VideoSafe));
        }

        if (retainsSprites)
        {
            work.Add(new SdkFrameWork(Portable2DCpuWork.SpriteDraw, SdkCpuWorkWindowIds.Frame));
            work.Add(new SdkFrameWork(SdkCpuWorkContributorIds.SpritePublish, SdkCpuWorkWindowIds.VideoSafe));
        }

        if (usesPackedCameraRuntime)
        {
            work.Add(new SdkFrameWork(Portable2DCpuWork.CameraApply, SdkCpuWorkWindowIds.Frame));
            work.Add(new SdkFrameWork(Portable2DCpuWork.WorldPrepare, SdkCpuWorkWindowIds.Frame));
            work.Add(new SdkFrameWork(Portable2DCpuWork.WorldCommit, SdkCpuWorkWindowIds.VideoSafe));
        }

        return [.. work];
    }
}
