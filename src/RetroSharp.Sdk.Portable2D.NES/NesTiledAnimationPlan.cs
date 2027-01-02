namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.NES;

internal sealed record NesTiledAnimationFrame(ushort DurationTicks, byte[] TileIds);

internal sealed record NesTiledAnimationDefinition(
    int Id,
    IReadOnlyList<int> VisualIds,
    byte PaletteSlot,
    IReadOnlyList<NesTiledAnimationFrame> Frames);

internal sealed record NesTiledAnimationRun(
    int AnimationId,
    int HardwareX,
    int HardwareY,
    IReadOnlyList<int> SubcellIndices)
{
    /// <summary>
    /// Whether the run's cells are a scene's own that the screen shows once (#3522), which the image shows from its
    /// start where it holds the camera's (#3611); a background layer's, and a scene's that repeats, show from column 0.
    /// </summary>
    public bool ShowsOnce { get; init; }

    /// <summary>Whether the run's row moves across at a band's speed, so the camera does not say whether it shows: it is taken to.</summary>
    public bool InBand { get; init; }
}

internal sealed record NesTiledAnimationPlan(
    int MapWidth,
    int MapHeight,
    int StreamY,
    int MetatileWidth,
    int MetatileHeight,
    IReadOnlyList<NesTiledAnimationDefinition> Definitions,
    IReadOnlyList<NesTiledAnimationRun> Runs,
    int MaximumVisibleTileWrites)
{
    public bool IsEmpty => Definitions.Count == 0;

    /// <summary>
    /// The scene column the name tables' column 0 shows, which the scene's image starts from where it holds the camera's
    /// start (the static setup's image start, #3611); 0 elsewhere.
    /// </summary>
    public int ImageStart { get; init; }

    /// <summary>
    /// The column that shows the first cell of <paramref name="run"/>, counted from the left name tables' first: the
    /// run's own, or, for cells of a scene shown once, less the image's start, which keeps them in the left name table.
    /// </summary>
    public int NameTableColumn(NesTiledAnimationRun run) => run.ShowsOnce ? run.HardwareX - ImageStart : run.HardwareX;

    /// <summary>
    /// The width in 8x8 columns over which repeating placements alias into runs: at least the screen's 32 columns, and
    /// all 64 columns of the ring for streamed activated scenes whose seed fills the whole ring (#2310).
    /// </summary>
    public int PresentedWidth { get; init; }

    /// <summary>
    /// Whether this streamed activated scene repeats horizontally across all 64 columns of the nametable ring with a
    /// width that divides 64, so every ring column always holds the same scene column regardless of how far the camera
    /// scrolls (#2310).
    /// </summary>
    public bool RepeatsInRing { get; init; }

    /// <summary>Whether this scene declares <c>Scene.RepeatHorizontally</c> (#4035).</summary>
    public bool RepeatsHorizontally { get; init; }

    /// <summary>
    /// Whether this horizontally repeating scene's width does not divide the 64-column nametable ring, so a run's ring
    /// column shifts across wrap passes and must be computed dynamically from the visible camera (#4035).
    /// </summary>
    public bool WrapsAcrossStream => RepeatsHorizontally && !RepeatsInRing;

    /// <summary>The 1 KiB CHR pages of a dense animation, one for each combination of frames its timers show.</summary>
    public byte[]? BankedChrPages { get; init; }

    /// <summary>
    /// The page of <see cref="BankedChrPages"/> that each combination of frames selects, by its index with definition
    /// 0's frame the most significant digit; a combination the timers never show selects the first.
    /// </summary>
    public byte[]? BankedPagesByCombination { get; init; }

    public int BankedChrPageBase { get; set; } = -1;
    public bool UsesChrBanks => BankedChrPages is not null;

    /// <summary>Whether the animation rewrites tiles in the name tables, as one that switches CHR pages does not.</summary>
    public bool RewritesTiles => !IsEmpty && !UsesChrBanks;
}
