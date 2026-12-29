namespace RetroSharp.Sdk.Portable2D.NES;

using RetroSharp.Core;
using RetroSharp.NES;
using RetroSharp.NES.Lowering;
using RetroSharp.Sdk.CompilerModel;

/// <summary>Geometry of a Portable2D camera over the NES nametable ring.</summary>
internal readonly record struct NesCameraConfig(
    int MapWidth,
    int MapHeight,
    int StreamY,
    int StreamHeight,
    bool UseFourScreenNametables,
    bool RepeatsVertically = false,
    int? PlayfieldRows = null,
    bool StreamsColumnsOnFourScreen = false,
    bool ExplicitStreamBand = true)
{
    public const int FourScreenRows = NesHardwareGeometry.FourScreenRows;

    public void RequireNoRowStreaming(SdkStaticSetupPlan setup)
    {
        if (CanStreamRows)
        {
            throw Diagnostics.Error(
                setup.Camera.StreamsRowsAt,
                DiagnosticCodes.TargetConstructUnsupported,
                $"NES camera over a {MapWidth}x{MapHeight}-tile scene is not supported: it is a camera on four-screen nametables that would stream rows, " +
                $"since the scene's {MapHeight} rows are more than the {FourScreenRows} the nametables hold. " +
                $"Keep the scene at most {FourScreenRows} rows tall, or split it into several scenes or levels.")
                .WithNotes(setup.SceneNotes(size => size.Height > FourScreenRows));
        }
    }

    public SdkCameraStreamPlan Plan => SdkCameraStreamPlan.Create(
        MapWidth,
        MapHeight,
        StreamHeight,
        NesTarget.Capabilities.ScreenTiles,
        UseFourScreenNametables
            ? new Size2D(StreamsColumnsOnFourScreen ? NesTarget.Capabilities.ScreenTiles.Width : NesHardwareGeometry.RingColumns, FourScreenRows)
            : NesTarget.Capabilities.ScreenTiles,
        bufferStreamsRows: UseFourScreenNametables,
        repeatsVertically: RepeatsVertically,
        ring: new Size2D(
            NesHardwareGeometry.RingColumns,
            UseFourScreenNametables ? FourScreenRows : NesTarget.Capabilities.ScreenTiles.Height),
        playfieldRows: PlayfieldRows);

    /// <summary>
    /// A band that fits the screen and reaches its last row scrolls down the rows the bottom overscan crops
    /// (<see cref="Target2DCapabilities.CroppedBottomRows"/>) so that row clears it; the overscan's lines then show the
    /// rows below the band, which a column writes too. A HUD already owns row 29, so a playfield above a HUD takes no
    /// inset (#3701). A world taller than the screen whose implicit camera was clipped to 30 rows on two-screen
    /// nametables is not a 30-row band and keeps row 0 at scroll Y 0, matching a four-screen camera (#3609, #3655).
    /// </summary>
    public bool InsetsBottomOverscan =>
        !RepeatsVertically
        && (PlayfieldRows is null || PlayfieldRows >= NesTarget.Capabilities.ScreenTiles.Height)
        && (ExplicitStreamBand || MapHeight <= NesTarget.Capabilities.ScreenTiles.Height)
        && StreamHeight <= NesTarget.Capabilities.ScreenTiles.Height
        && StreamY + StreamHeight >= NesTarget.Capabilities.ScreenTiles.Height;

    public int CameraRowCount => Plan.Rows.RingCells;

    public bool CanStreamColumns => Plan.CanStreamColumns;

    public bool CanStreamRows => Plan.CanStreamRows;

    public int RawColumnRows => Plan.FixedColumnRows(StreamY, rowsPastBand: InsetRows);

    public int InsetRows => InsetsBottomOverscan ? NesTarget.Capabilities.CroppedBottomRows : 0;

    public bool UsesStaticColumnBand => !CanStreamRows;

    public int PackedColumnRows => Plan.FixedColumnRows(StreamY, NesHardwareGeometry.MaximumColumnPayloadLength, InsetRows);

    public int ColumnPayloadLength => UsesStaticColumnBand
        ? PackedColumnRows
        : Math.Min(NesTarget.Capabilities.ScreenTiles.Height, StreamHeight);

    public NesPackedColumnCommit? ColumnCommit => UsesStaticColumnBand
        ? new NesPackedColumnCommit(StreamY, PackedColumnRows)
        : null;
}
