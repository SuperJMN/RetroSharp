namespace RetroSharp.Sdk.Portable2D;

/// <summary>
/// A target's facts for the camera's walk toward the position the program asks for (ADR 0016 D2.2).
/// </summary>
public sealed record SdkCameraStepTarget
{
    /// <summary>Tile edges the camera may cross horizontally in one frame: the columns its commit takes.</summary>
    public required int HorizontalEdgesPerFrame { get; init; }

    /// <summary>Tile edges the camera may cross vertically in one frame: the rows its commit takes.</summary>
    public required int VerticalEdgesPerFrame { get; init; }

    /// <summary>
    /// The columns hold a fixed set of the world's rows from the band's stream row, because the camera neither streams
    /// rows nor repeats the world (<see cref="SdkCameraStreamPlan.FixedColumnRows"/>); false when they follow the camera
    /// and cover the screen wherever it goes.
    /// </summary>
    public bool ColumnsHoldFixedRows { get; init; }

    /// <summary>The most rows a column stages, where the target stages a fixed number; null when it has no such cap.</summary>
    public int? MaximumColumnRows { get; init; }

    /// <summary>
    /// The positions the camera X takes, where the target keeps it in a range: 0 to 255 for an X kept in one byte, or
    /// the positions a background the camera does not stream shows its scene from; null when X takes any word.
    /// </summary>
    public (int Smallest, int Largest)? XRange { get; init; }

    /// <summary>
    /// The positions the camera Y takes, where the target keeps it in a range: those a background the camera does not
    /// stream rows over shows its scene once from; null when Y takes any word.
    /// </summary>
    public (int Smallest, int Largest)? YRange { get; init; }

    /// <summary>
    /// A column and a row can wait for the commit at once (<see cref="SdkCameraStepPlan.EdgesTakeTurns"/>).
    /// </summary>
    public bool ColumnAndRowWaitTogether { get; init; }

    /// <summary>
    /// One vertical blank writes a waiting column and a waiting row together, so neither waits for the other
    /// (<see cref="SdkCameraStepPlan.EdgesTakeTurns"/>).
    /// </summary>
    public bool CommitsColumnAndRowTogether { get; init; }
}

/// <summary>
/// One axis of the camera's walk toward the position the program asks for: at most <see cref="MaxPixels"/> a frame,
/// by the sign of the target minus the position, both read as signed words (#1790). On an axis that does not repeat
/// that is the order of the two, so a target past the world's end, or a negative one, takes the camera there as the
/// program asked; on one that repeats, whose position wraps, it is the shorter way round.
/// </summary>
/// <param name="MaxPixels">The farthest the camera moves on this axis in one frame.</param>
/// <param name="LargestPosition">
/// The largest position the camera may take on this axis, which keeps its target from <paramref name="SmallestPosition"/>
/// to it; null when it may take any.
/// </param>
/// <param name="SmallestPosition">The smallest position the camera may take on an axis with a largest one.</param>
public readonly record struct SdkCameraAxisStep(int MaxPixels, int? LargestPosition, int SmallestPosition = 0)
{
    /// <summary>
    /// The word the camera walks to when the program asks for <paramref name="requested"/>: the requested word itself,
    /// or, on an axis with a <see cref="LargestPosition"/>, that word read as signed and kept from
    /// <see cref="SmallestPosition"/> to it. A target emits this same rule for a target it knows only at run time.
    /// </summary>
    public int Target(int requested) =>
        LargestPosition is { } largest
            ? Math.Clamp((int)(short)requested, SmallestPosition, largest) & 0xFFFF
            : requested & 0xFFFF;
}

/// <summary>
/// The camera's step toward its target, one rule for every target: each frame it moves on each axis toward the
/// position the program asked for, at most the pixels of the tile edges its commit takes in a frame, so a step never
/// crosses an edge the commit cannot write. A crossing whose edge its axis' queue has no room for holds the camera at
/// the edge of its tile and ends that axis' walk for the frame: the edge waits for the commit and is never dropped
/// or overwritten, and the camera crosses once the commit made room (#1791). A target supplies its facts
/// (<see cref="SdkCameraStepTarget"/>), among them how many edges a queue holds; its emitter walks the axes as the
/// plan says and keeps only the physical walk.
/// </summary>
public sealed record SdkCameraStepPlan
{
    private SdkCameraStepPlan(SdkCameraAxisStep horizontal, SdkCameraAxisStep vertical, int bandRows, bool edgesTakeTurns)
    {
        Horizontal = horizontal;
        Vertical = vertical;
        BandRows = bandRows;
        EdgesTakeTurns = edgesTakeTurns;
    }

    public SdkCameraAxisStep Horizontal { get; }

    public SdkCameraAxisStep Vertical { get; }

    /// <summary>
    /// The rows below camera Y 0 that the band names: its stream row plus the rows its columns hold
    /// (<see cref="SdkCameraStreamPlan.FixedColumnRows"/>), or its height when they follow the camera. The camera's
    /// playfield stays inside them up to <see cref="SdkCameraStreamPlan.LargestY"/> of them, the band's bottom.
    /// </summary>
    public int BandRows { get; }

    /// <summary>
    /// The order of the edges when a column and a row can wait at once
    /// (<see cref="SdkCameraStepTarget.ColumnAndRowWaitTogether"/>) and one vertical blank writes only one of them
    /// (<see cref="SdkCameraStepTarget.CommitsColumnAndRowTogether"/>): they take turns. The column goes first when
    /// both wait, and the edge that waited takes the next vertical blank, so neither axis stands still while the other
    /// walks (#1791). The target keeps whose turn it is, and a crossing whose turn it is not holds the camera at the
    /// edge of its tile, so the scroll a vertical blank shows never waits on an edge that vertical blank leaves
    /// unwritten.
    /// </summary>
    public bool EdgesTakeTurns { get; }

    /// <param name="stream">Where the camera's edges stream.</param>
    /// <param name="streamY">The background row the band starts at.</param>
    /// <param name="features">The axes the program's camera placements move.</param>
    /// <param name="target">The target's facts.</param>
    public static SdkCameraStepPlan Create(
        SdkCameraStreamPlan stream,
        int streamY,
        SdkCameraStreamingFeatures features,
        SdkCameraStepTarget target)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(target);
        if (target.HorizontalEdgesPerFrame < 1 || target.VerticalEdgesPerFrame < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(target), "A camera crosses at least one tile edge a frame on each axis.");
        }

        int? columnRows = target.ColumnsHoldFixedRows ? stream.FixedColumnRows(streamY, target.MaximumColumnRows) : null;
        var bandRows = streamY + (columnRows ?? stream.StreamHeight);
        var bandBottomY = stream.LargestY(bandRows);
        var stopsInsideBand = columnRows is not null
                              && features.StreamsColumns
                              && stream.CanStreamColumns
                              && !stream.RepeatsVertically
                              && !stream.WideScrollY;

        // Each axis keeps the target's range. A camera that streams columns holding a fixed set of rows stops at
        // their bottom, shown on the playfield's last row above any HUD (#3393), which is the world's or the band's end:
        // over a world taller than them it would show below them rows of other columns (#1605), and over one they cover
        // the rows below hold nothing the column wrote (#1363). That limit is for a camera Y that fits a byte, since a
        // wider one streams rows.
        int? largestY = stopsInsideBand ? bandBottomY : target.YRange?.Largest;
        return new SdkCameraStepPlan(
            new SdkCameraAxisStep(target.HorizontalEdgesPerFrame * SdkCameraStreamPlan.TilePixels, target.XRange?.Largest, target.XRange?.Smallest ?? 0),
            new SdkCameraAxisStep(target.VerticalEdgesPerFrame * SdkCameraStreamPlan.TilePixels, largestY, target.YRange?.Smallest ?? 0),
            bandRows,
            target.ColumnAndRowWaitTogether && !target.CommitsColumnAndRowTogether);
    }
}
