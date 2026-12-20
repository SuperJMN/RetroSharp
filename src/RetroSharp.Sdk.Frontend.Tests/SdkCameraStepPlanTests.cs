namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class SdkCameraStepPlanTests
{
    private static readonly Size2D ConsoleViewport = new(32, 30);
    private static readonly Size2D FourScreenBuffer = new(64, 60);

    private static readonly SdkCameraStreamingFeatures BothAxes =
        SdkCameraStreamingFeatures.From([new SdkCameraSetPositionCall(8, 8, ScrollAxes.Horizontal | ScrollAxes.Vertical)], [], Portable2DChecksTests.FullCapabilities());

    // The camera crosses at most the tile edges its target's commit takes in a frame, 8 pixels each: the NES lead's
    // two columns are 16 pixels, its single streaming slot's one row 8.
    [Theory]
    [InlineData(2, 1, 16, 8)]
    [InlineData(1, 2, 8, 16)]
    public void A_step_crosses_at_most_the_tile_edges_the_commit_takes_in_a_frame(int horizontalEdges, int verticalEdges, int horizontalPixels, int verticalPixels)
    {
        var step = Step(100, 60, 60, streamY: 0, repeats: false, BothAxes, new SdkCameraStepTarget
        {
            HorizontalEdgesPerFrame = horizontalEdges,
            VerticalEdgesPerFrame = verticalEdges,
        });

        Assert.Equal((horizontalPixels, verticalPixels), (step.Horizontal.MaxPixels, step.Vertical.MaxPixels));
    }

    // A camera that streams columns holding a fixed set of rows stops where those rows still cover the screen: at the
    // bottom of the world when they cover it (#1363, the raw camera too), at the band's when the world is taller
    // (#1605) or at the target's staging cap. A band shorter than the screen still holds the screen's rows (#1800).
    // Otherwise, when the world repeats, the columns follow the camera or no column streams, it takes every Y.
    [Theory]
    [InlineData(100, 60, 40, 4, null, false, true, true, 112)]   // the rows end at row 44, 14 rows below the screen
    [InlineData(100, 60, 20, 4, null, false, true, true, 0)]     // a band shorter than the screen holds the screen's rows from its stream row
    [InlineData(100, 44, 44, 0, null, false, true, true, 112)]    // the raw camera's columns cover a 44-row world: it stops at its end
    [InlineData(100, 40, 40, 0, 40, false, true, true, 80)]       // a packed column covers the whole world
    [InlineData(100, 60, 60, 0, 40, false, true, true, 80)]       // the staging cap ends the rows before the world
    [InlineData(100, 60, 30, 0, 40, false, true, true, 0)]        // a band as tall as the screen
    [InlineData(100, 60, 40, 4, null, true, true, true, null)]   // a repeating world has rows below them
    [InlineData(100, 60, 40, 4, null, false, false, true, null)] // the program moves the camera only vertically
    [InlineData(64, 60, 40, 4, null, false, true, true, null)]   // the world fits the buffer, so no column streams
    [InlineData(100, 60, 40, 4, null, false, true, false, null)] // a streamed column follows the camera
    [InlineData(100, 70, 40, 4, null, false, true, true, null)]  // a camera Y wider than a byte
    public void A_camera_streaming_fixed_columns_stops_at_their_bottom(
        int mapWidth,
        int mapHeight,
        int band,
        int streamY,
        int? cap,
        bool repeats,
        bool movesHorizontally,
        bool fixedColumns,
        int? limit)
    {
        var features = SdkCameraStreamingFeatures.From(
            [new SdkCameraSetPositionCall(8, 8, movesHorizontally ? ScrollAxes.Horizontal | ScrollAxes.Vertical : ScrollAxes.Vertical)],
            [],
            Portable2DChecksTests.FullCapabilities());
        var target = OneEdge() with { ColumnsHoldFixedRows = fixedColumns, MaximumColumnRows = cap };

        var step = Step(mapWidth, mapHeight, band, streamY, repeats, features, target);

        Assert.Equal(limit, step.Vertical.LargestPosition);
    }

    // Under a HUD the columns' bottom stops the playfield's last row, above the HUD (#3393): runner's 40 rows under the
    // NES's 29-row playfield, where Camera.Follow settles at 88, and 80 under its whole 30-row screen.
    [Theory]
    [InlineData(null, 80)]
    [InlineData(29, 88)]
    public void Fixed_columns_stop_the_playfields_bottom_at_their_last_row(int? playfieldRows, int limit)
    {
        var step = Step(312, 40, 40, streamY: 0, repeats: false, BothAxes, OneEdge() with { ColumnsHoldFixedRows = true }, playfieldRows);

        Assert.Equal(limit, step.Vertical.LargestPosition);
    }

    // An axis the target keeps in a range holds its camera from the range's smallest position to its largest, a negative
    // one included (#3612, #3601); one the target keeps in no range takes any word.
    [Theory]
    [InlineData(true, true, 0, 255, 0, 255)]
    [InlineData(false, true, 0, null, 0, 255)]
    [InlineData(true, false, 0, 255, 0, null)]
    [InlineData(true, false, -352, 255, 0, null)]
    [InlineData(false, true, 0, null, -336, 240)]
    public void A_position_kept_in_a_range_stops_at_its_ends(bool xInARange, bool yInARange, int smallestX, int? largestX, int smallestY, int? largestY)
    {
        var target = OneEdge() with
        {
            XRange = xInARange ? (smallestX, 255) : null,
            YRange = yInARange ? (smallestY, largestY!.Value) : null,
        };

        var step = Step(63, 60, 60, streamY: 0, repeats: false, BothAxes, target);

        Assert.Equal(
            (smallestX, largestX, smallestY, largestY),
            (step.Horizontal.SmallestPosition, step.Horizontal.LargestPosition, step.Vertical.SmallestPosition, step.Vertical.LargestPosition));
    }

    // The camera walks to the word the program asks for, by the sign of target minus position (#1790): past the world's
    // end or below 0 as asked. Only an axis with a largest position keeps it from 0 to that position, reading the word
    // as signed.
    [Theory]
    [InlineData(null, 100, 100)]
    [InlineData(null, 2000, 2000)]
    [InlineData(null, -8, 0xFFF8)]
    [InlineData(255, 300, 255)]
    [InlineData(255, -8, 0)]
    [InlineData(112, 40000, 0)]
    public void The_camera_walks_to_the_requested_word_kept_inside_a_largest_position(int? largest, int requested, int target)
    {
        var axis = new SdkCameraAxisStep(8, largest);

        Assert.Equal(target, axis.Target(requested));
    }

    // A range that starts below 0 keeps a negative target as asked, down to its smallest position, as a word.
    [Theory]
    [InlineData(-64, 0xFFC0)]
    [InlineData(-400, 0xFEA0)]
    [InlineData(400, 255)]
    public void A_range_below_0_keeps_a_negative_target_down_to_its_smallest_position(int requested, int target)
    {
        var axis = new SdkCameraAxisStep(8, 255, -352);

        Assert.Equal(target, axis.Target(requested));
    }

    private static SdkCameraStepTarget OneEdge() => new()
    {
        HorizontalEdgesPerFrame = 1,
        VerticalEdgesPerFrame = 1,
    };

    private static SdkCameraStepPlan Step(
        int mapWidth,
        int mapHeight,
        int streamHeight,
        int streamY,
        bool repeats,
        SdkCameraStreamingFeatures features,
        SdkCameraStepTarget target,
        int? playfieldRows = null) =>
        SdkCameraStepPlan.Create(
            SdkCameraStreamPlan.Create(
                mapWidth,
                mapHeight,
                streamHeight,
                ConsoleViewport,
                FourScreenBuffer,
                bufferStreamsRows: true,
                repeatsVertically: repeats,
                playfieldRows: playfieldRows),
            streamY,
            features,
            target);
}
