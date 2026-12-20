namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class SdkCameraStreamPlanTests
{
    private static readonly Size2D HandheldViewport = new(20, 18);
    private static readonly Size2D HandheldBuffer = new(32, 32);
    private static readonly Size2D ConsoleViewport = new(32, 30);
    private static readonly Size2D FourScreenBuffer = new(64, 60);
    private static readonly Size2D MasterSystemViewport = new(31, 24);
    private static readonly Size2D MasterSystemBuffer = new(32, 28);

    // A step brings into view the column right of the screen, which a fine scroll shows part of, and the camera's
    // own tile right of any hidden column; the rows below the screen and the camera's top row. Cursors wrap in the
    // ring and in the world.
    [Fact]
    public void Steps_bring_into_view_the_cells_past_the_screen_and_at_the_camera_tile()
    {
        var handheld = SdkCameraStreamPlan.Create(200, 64, 32, HandheldViewport, HandheldBuffer, bufferStreamsRows: true);
        var console = SdkCameraStreamPlan.Create(200, 90, 60, ConsoleViewport, FourScreenBuffer, bufferStreamsRows: true);
        var hidden = SdkCameraStreamPlan.Create(200, 64, 28, MasterSystemViewport, MasterSystemBuffer, bufferStreamsRows: true, hiddenColumns: 1);

        Assert.Equal(
            (new SdkCameraCursorAxis(32, 200, 20, 0), new SdkCameraCursorAxis(32, 64, 18, 0)),
            (handheld.Columns, handheld.Rows));
        Assert.Equal(
            (new SdkCameraCursorAxis(64, 200, 32, 0), new SdkCameraCursorAxis(60, 90, 30, 0)),
            (console.Columns, console.Rows));
        Assert.Equal(
            (new SdkCameraCursorAxis(32, 200, 32, 1), new SdkCameraCursorAxis(28, 64, 24, 0)),
            (hidden.Columns, hidden.Rows));
    }

    // The mirrored nametable pair streams one screen of columns but scrolls through both, so its
    // cursors wrap in the pair's columns while the world still streams once wider than one screen.
    [Fact]
    public void A_ring_wider_than_the_buffer_wraps_the_cursors_without_changing_what_streams()
    {
        var plan = SdkCameraStreamPlan.Create(33, 30, 30, ConsoleViewport, ConsoleViewport, bufferStreamsRows: false, ring: new Size2D(64, 30));

        Assert.Equal((64, 30, 32), (plan.Columns.RingCells, plan.Rows.RingCells, plan.Columns.LeadingEdge));
        Assert.True(plan.CanStreamColumns);
    }

    // A target that writes an edge before it steps rests its cursors one cell past each edge, which
    // wraps below the ring's and the world's first cell.
    [Fact]
    public void Cursors_resting_before_a_step_sit_one_cell_past_each_edge()
    {
        var columns = SdkCameraStreamPlan.Create(200, 18, 18, HandheldViewport, HandheldBuffer, bufferStreamsRows: true).Columns;

        Assert.Equal((21, 31, 199), (columns.NextLeading, columns.RingCell(columns.NextTrailing), columns.SourceCell(columns.NextTrailing)));
    }

    // A column over a world lower than the screen stops at its last row, with no slack, since that world cannot scroll;
    // one whose camera stands above or below the world carries every row the screen shows and the slack.
    [Fact]
    public void A_column_whose_camera_leaves_a_short_world_carries_the_screens_rows()
    {
        var stays = SdkCameraStreamPlan.Create(64, 16, 16, HandheldViewport, HandheldBuffer, bufferStreamsRows: true);
        var leaves = SdkCameraStreamPlan.Create(64, 16, 16, HandheldViewport, HandheldBuffer, bufferStreamsRows: true, cameraLeavesWorld: true);

        Assert.Equal(((16, 0), (19, 1)), (stays.ColumnRows(1), leaves.ColumnRows(1)));
    }

    // A short world keeps its bottom edge at its last row; a repeating world has rows below it, so
    // the bottom edge sits a screen below the top one however short the world is.
    [Fact]
    public void Bottom_edge_of_a_repeating_world_sits_a_screen_below_the_top()
    {
        var band = SdkCameraStreamPlan.Create(8, 10, 10, HandheldViewport, HandheldBuffer, bufferStreamsRows: true);
        var repeating = SdkCameraStreamPlan.Create(8, 10, 10, HandheldViewport, HandheldBuffer, bufferStreamsRows: true, repeatsVertically: true);

        Assert.Equal(10, band.BottomRowOffset);
        Assert.Equal(18, repeating.BottomRowOffset);
        Assert.True(repeating.RepeatsVertically);
    }

    [Theory]
    [InlineData(9, false, 9)]
    [InlineData(10, false, null)]
    [InlineData(9, true, 9)]
    [InlineData(12, true, 2)]
    public void Past_the_last_row_a_world_shows_its_first_rows_again_only_when_it_repeats(int row, bool repeats, int? shown)
    {
        Assert.Equal(shown, SdkCameraStreamPlan.ShownRow(row, 10, repeats));
    }

    // A world narrower than the screen shows once; one at least as wide repeats past its last column (#3330).
    [Theory]
    [InlineData(19, 20, true)]
    [InlineData(20, 20, false)]
    public void Only_a_world_narrower_than_the_screen_blanks_the_columns_past_it(int worldColumns, int screenColumns, bool blanks)
    {
        Assert.Equal(blanks, SdkCameraStreamPlan.BlanksColumnsPastWorld(worldColumns, screenColumns));
    }

    [Theory]
    [InlineData(9, false, 9)]
    [InlineData(10, false, 0)]
    [InlineData(10, true, null)]
    public void Past_the_last_column_a_world_shows_its_first_columns_again_unless_it_blanks_them(int column, bool blanksPast, int? shown)
    {
        Assert.Equal(shown, SdkCameraStreamPlan.ShownColumn(column, 10, blanksPast));
    }

    [Theory]
    [InlineData(255, false)]
    [InlineData(256, true)]
    public void Cursors_need_a_high_byte_past_255_tiles(int tiles, bool wide)
    {
        var plan = SdkCameraStreamPlan.Create(tiles, tiles, 30, ConsoleViewport, FourScreenBuffer, bufferStreamsRows: true);

        Assert.Equal((wide, wide), (plan.WideColumnCursor, plan.WideRowCursor));
    }

    [Theory]
    [InlineData(63, false)]     // (63 - 32) * 8 = 248
    [InlineData(64, true)]      // (64 - 32) * 8 = 256
    public void Scroll_needs_a_high_byte_once_the_camera_travels_past_255_pixels(int width, bool wide)
    {
        var plan = SdkCameraStreamPlan.Create(width, 30, 30, ConsoleViewport, FourScreenBuffer, bufferStreamsRows: true);

        Assert.Equal(wide, plan.WideScrollX);
        Assert.False(plan.WideScrollY);
    }

    // The camera's vertical travel counts the playfield's rows, above a HUD (#3393): a 60-row scene's camera stops at 240
    // pixels under the NES's 30-row screen and at 256 under a playfield of 28, past a byte; a playfield may be one row.
    [Theory]
    [InlineData(null, false)]
    [InlineData(28, true)]
    [InlineData(1, true)]
    public void The_vertical_scroll_counts_the_playfields_rows(int? playfieldRows, bool wide)
    {
        var plan = SdkCameraStreamPlan.Create(64, 60, 60, ConsoleViewport, FourScreenBuffer, bufferStreamsRows: true, playfieldRows: playfieldRows);

        Assert.Equal(wide, plan.WideScrollY);
    }

    [Fact]
    public void Edges_stream_only_when_the_world_exceeds_the_buffer_and_rows_need_buffer_support()
    {
        var oneScreen = SdkCameraStreamPlan.Create(32, 90, 30, ConsoleViewport, ConsoleViewport, bufferStreamsRows: false);
        var standard = SdkCameraStreamPlan.Create(33, 90, 30, ConsoleViewport, ConsoleViewport, bufferStreamsRows: false);
        var fourScreen = SdkCameraStreamPlan.Create(64, 61, 60, ConsoleViewport, FourScreenBuffer, bufferStreamsRows: true);

        Assert.Equal((false, false), (oneScreen.CanStreamColumns, oneScreen.CanStreamRows));
        Assert.Equal((true, false), (standard.CanStreamColumns, standard.CanStreamRows));
        Assert.Equal((false, true), (fourScreen.CanStreamColumns, fourScreen.CanStreamRows));
    }

    // A step down brings the screen's bottom row into view however short the band, as the world's rows
    // below it are on screen too (#1800); a band and a world both shorter than the screen end at their last row, unless
    // the camera leaves the world, where it shows the rows below it too (#3651).
    [Theory]
    [InlineData(64, 32, false, 18)]
    [InlineData(10, 10, false, 10)]
    [InlineData(10, 10, true, 18)]
    [InlineData(64, 10, false, 18)]
    [InlineData(24, 10, false, 18)]
    public void Bottom_edge_is_a_screen_below_the_top_or_the_world_height_when_both_are_shorter(int mapHeight, int streamHeight, bool cameraLeavesWorld, int offset)
    {
        var plan = SdkCameraStreamPlan.Create(64, mapHeight, streamHeight, HandheldViewport, HandheldBuffer, bufferStreamsRows: true, cameraLeavesWorld: cameraLeavesWorld);

        Assert.Equal((offset, offset), (plan.BottomRowOffset, plan.Rows.LeadingEdge));
    }

    [Theory]
    [InlineData(0, 64, 18, 32, 32)]     // no columns
    [InlineData(64, 0, 18, 32, 32)]     // no rows
    [InlineData(64, 64, 0, 32, 32)]     // empty band
    [InlineData(64, 64, 33, 32, 32)]    // band taller than the buffer
    [InlineData(64, 64, 18, 16, 32)]    // buffer narrower than the view
    [InlineData(64, 64, 10, 32, 10)]    // buffer shorter than the view
    public void Inconsistent_inputs_are_rejected(int mapWidth, int mapHeight, int streamHeight, int bufferWidth, int bufferHeight)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SdkCameraStreamPlan.Create(
            mapWidth, mapHeight, streamHeight, HandheldViewport, new Size2D(bufferWidth, bufferHeight), bufferStreamsRows: true));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(19)]
    public void A_playfield_with_no_row_or_taller_than_the_screen_is_rejected(int playfieldRows)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SdkCameraStreamPlan.Create(
            64, 64, 18, HandheldViewport, HandheldBuffer, bufferStreamsRows: true, playfieldRows: playfieldRows));
    }

    [Theory]
    [InlineData(32, 31, 0)]     // ring shorter than the buffer
    [InlineData(31, 32, 0)]     // ring narrower than the buffer
    [InlineData(32, 32, 13)]    // hidden columns and view wider than the ring
    [InlineData(32, 32, -1)]    // negative hidden columns
    public void A_ring_or_hidden_columns_that_do_not_fit_are_rejected(int ringWidth, int ringHeight, int hiddenColumns)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SdkCameraStreamPlan.Create(
            64, 64, 18, HandheldViewport, HandheldBuffer, bufferStreamsRows: true, ring: new Size2D(ringWidth, ringHeight), hiddenColumns: hiddenColumns));
    }
}
