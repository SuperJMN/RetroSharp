namespace RetroSharp.Sdk.Frontend.Tests;

using RetroSharp.Core;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using Xunit;

public sealed class SdkCameraStreamingFeaturesTests
{
    [Fact]
    public void A_program_without_camera_operations_streams_nothing()
    {
        var features = From();

        Assert.Equal(SdkCameraStreamingFeatures.None, features);
    }

    [Fact]
    public void Applying_the_camera_uses_it_without_choosing_an_axis()
    {
        var features = From(new SdkCameraApplyCall(ScrollAxes.Horizontal));

        Assert.Equal((true, false, false, false), (features.UsesCamera, features.StreamsColumns, features.StreamsRows, features.StreamsDiagonally));
    }

    [Theory]
    [InlineData(ScrollAxes.Horizontal, true, false, false)]
    [InlineData(ScrollAxes.Vertical, false, true, false)]
    [InlineData(ScrollAxes.Horizontal | ScrollAxes.Vertical, true, true, true)]
    public void Camera_placement_selects_the_streamed_edges(ScrollAxes axes, bool columns, bool rows, bool diagonal)
    {
        var features = FromSetPositions(new SdkCameraSetPositionCall(8, 8, axes));

        Assert.Equal((true, columns, rows, diagonal), (features.UsesCamera, features.StreamsColumns, features.StreamsRows, features.StreamsDiagonally));
    }

    [Fact]
    public void Separate_horizontal_and_vertical_placements_do_not_stream_diagonally()
    {
        var features = FromSetPositions(
        [
            new SdkCameraSetPositionCall(8, 0, ScrollAxes.Horizontal),
            new SdkCameraSetPositionCall(0, 8, ScrollAxes.Vertical),
        ]);

        Assert.Equal((true, true, true, false), (features.UsesCamera, features.StreamsColumns, features.StreamsRows, features.StreamsDiagonally));
    }

    // The camera scrolls the map at its first placement that moves an axis, past one that moves none (#3375).
    [Fact]
    public void The_camera_scrolls_at_its_first_placement_that_moves_an_axis()
    {
        var file = new SourceFile("/game/main.rcs", "Camera.SetPosition(0, 0); Camera.SetPosition(0, y); Camera.SetPosition(x, 0);");

        var features = FromSetPositions(
        [
            new SdkCameraSetPositionCall(0, 0, Both) { Span = new SourceSpan(file, 0, 24) },
            new SdkCameraSetPositionCall(0, 8, Both) { Span = new SourceSpan(file, 26, 24) },
            new SdkCameraSetPositionCall(8, 0, Both) { Span = new SourceSpan(file, 52, 24) },
        ]);

        Assert.Equal((true, new SourceSpan(file, 26, 24)), (features.Scrolls, features.ScrollsAt));
    }

    // A call that sets an axis to the constant 0 leaves a camera that starts at 0 on it still, and moves one that starts
    // elsewhere, as the same 0 computed does (#3609): left of a scene narrower than the 20-column screen, over which the
    // camera starts centred (SdkCameraStreamPlan.StartColumn); an axis the call does not set stays still. A scene one
    // column narrower than the screen starts at 0, half a column rounded down.
    [Theory]
    [InlineData(Both, 18, true)]
    [InlineData(Both, 19, false)]
    [InlineData(Both, 20, false)]
    [InlineData(ScrollAxes.Vertical, 18, false)]
    public void A_call_that_sets_an_axis_to_0_moves_the_camera_only_where_it_starts_elsewhere(ScrollAxes sets, int sceneColumns, bool columns)
    {
        var features = SdkCameraStreamingFeatures.From([new SdkCameraSetPositionCall(0, 8, sets)], [new(new Size2D(40, 18)), new(new Size2D(sceneColumns, 18))], Portable2DChecksTests.FullCapabilities());

        Assert.Equal((columns, true), (features.StreamsColumns, features.StreamsRows));
    }

    // The axes the camera starts off 0 on are the description's whatever its calls: a program with no camera call has them.
    [Theory]
    [InlineData(18, ScrollAxes.Horizontal)]
    [InlineData(20, ScrollAxes.None)]
    public void The_camera_starts_off_0_where_a_scene_is_narrower_than_the_screen(int sceneColumns, ScrollAxes startsOffOrigin)
    {
        var target = Portable2DChecksTests.FullCapabilities();

        var features = SdkCameraStreamingFeatures.From([], [new(new Size2D(sceneColumns, 30))], target);

        Assert.Equal((false, startsOffOrigin), (features.UsesCamera, features.StartsOffOrigin));
    }

    // Vertically the camera starts off 0 above a scene shorter than the playfield by a whole row or more, which shows
    // centred (#3635): the FullCapabilities screen's 18 rows, or 16 above a HUD. A scene whose band the program
    // places at another stream row keeps that place, and one that repeats vertically fills the playfield with its rows.
    [Theory]
    [InlineData(10, 0, false, 18, ScrollAxes.Vertical, -4)]
    [InlineData(17, 0, false, 18, ScrollAxes.None, 0)]
    [InlineData(18, 0, false, 18, ScrollAxes.None, 0)]
    [InlineData(16, 0, false, 16, ScrollAxes.None, 0)]
    [InlineData(13, 0, false, 16, ScrollAxes.Vertical, -1)]
    [InlineData(4, 10, false, 18, ScrollAxes.None, 0)]
    [InlineData(4, 0, true, 18, ScrollAxes.None, 0)]
    public void The_camera_starts_above_a_scene_shorter_than_the_playfield(int sceneRows, int streamRow, bool repeats, int playfieldRows, ScrollAxes startsOffOrigin, int startRow)
    {
        var target = Portable2DChecksTests.FullCapabilities();
        var scene = new SdkSceneShape(new Size2D(20, sceneRows), streamRow, repeats);

        var features = SdkCameraStreamingFeatures.From([], [scene], target, playfieldRows);

        Assert.Equal((startsOffOrigin, startRow), (features.StartsOffOrigin, features.StartOver(scene.Cells, streamRow).Row));
    }

    // A target whose centred start is a multiple of two cells (Target2DCapabilities.CentredStartCells, #3666), as its
    // palettes cover 16-pixel cells, starts the camera at the even row or column nearest the centre, a tie going to the
    // side before the scene: over a scene one or two cells smaller than the screen that is 0, and the camera does not
    // start off 0 on that axis.
    [Theory]
    [InlineData(18, -6)]
    [InlineData(20, -4)]
    [InlineData(12, -8)]
    [InlineData(16, -6)]
    [InlineData(27, -2)]
    [InlineData(28, 0)]
    [InlineData(29, 0)]
    [InlineData(30, 0)]
    public void A_target_whose_palettes_cover_two_cells_starts_the_camera_at_an_even_cell(int cells, int start)
    {
        var target = Portable2DChecksTests.FullCapabilities() with { CentredStartCells = 2, ScreenTiles = new Size2D(30, 30) };
        var scene = new SdkSceneShape(new Size2D(cells, cells));

        var features = SdkCameraStreamingFeatures.From([], [scene], target);

        Assert.Equal(
            (start < 0 ? Both : ScrollAxes.None, start, start),
            (features.StartsOffOrigin, features.StartOver(scene.Cells).Row, features.StartOver(scene.Cells).Column));
    }

    // A program with no camera call, whose scenes fill the screen, has the same camera on a target that starts at even
    // cells as on any other: the description without a camera.
    [Fact]
    public void A_program_without_a_camera_over_a_full_scene_has_no_camera_whatever_cells_the_target_starts_at()
    {
        var target = Portable2DChecksTests.FullCapabilities() with { CentredStartCells = 2 };

        var features = SdkCameraStreamingFeatures.From([], [new SdkSceneShape(new Size2D(64, 60))], target);

        Assert.Equal(SdkCameraStreamingFeatures.None, features);
    }

    // The image holds the start on the axes the camera starts off 0 on and no call moves it on (#3631): under a camera
    // that only applies or only sets Y over a scene narrower than the screen, not under one a call moves horizontally,
    // nor over a scene as wide as the screen.
    [Theory]
    [InlineData(18, ScrollAxes.None, ScrollAxes.Horizontal)]
    [InlineData(18, ScrollAxes.Vertical, ScrollAxes.Horizontal)]
    [InlineData(18, ScrollAxes.Horizontal, ScrollAxes.None)]
    [InlineData(20, ScrollAxes.None, ScrollAxes.None)]
    public void The_image_holds_the_start_on_the_axes_the_camera_starts_off_0_on_and_does_not_move_on(int sceneColumns, ScrollAxes sets, ScrollAxes imageHoldsStartOn)
    {
        var target = Portable2DChecksTests.FullCapabilities();

        var features = SdkCameraStreamingFeatures.From([new SdkCameraSetPositionCall(8, 8, sets)], [new(new Size2D(sceneColumns, 18))], target);

        Assert.Equal(imageHoldsStartOn, features.ImageHoldsStartOn);
    }

    // The description answers where the camera and the image start over each scene, on both axes (#3683): on an axis the
    // camera starts off 0 on and no call moves it on, the image shows the scene from the start and the scroll stays at 0;
    // on one a call moves it on, the scroll shows the start and the image shows the scene from its first cell. A scene
    // as large as the playfield starts at 0 either way.
    [Theory]
    [InlineData(ScrollAxes.None, -4, -4, 0, 0)]
    [InlineData(ScrollAxes.Horizontal, 0, -4, -4, 0)]
    [InlineData(ScrollAxes.Vertical, -4, 0, 0, -4)]
    [InlineData(Both, 0, 0, -4, -4)]
    public void The_image_shows_the_start_on_the_axes_it_holds_and_the_scroll_on_the_others(ScrollAxes sets, int imageColumn, int imageRow, int scrollColumn, int scrollRow)
    {
        var target = Portable2DChecksTests.FullCapabilities();
        Size2D room = new(12, 10), hall = new(20, 18);

        var features = SdkCameraStreamingFeatures.From([new SdkCameraSetPositionCall(8, 8, sets)], [new(room), new(hall)], target);
        var (overRoom, overHall) = (features.StartOver(room), features.StartOver(hall));

        Assert.Equal(
            ((-4, -4), (imageColumn, imageRow), (scrollColumn, scrollRow), (0, 0), (0, 0)),
            ((overRoom.Column, overRoom.Row), (overRoom.ImageColumn, overRoom.ImageRow), (overRoom.ScrollColumn, overRoom.ScrollRow),
                (overHall.Column, overHall.Row), (overHall.ImageColumn, overHall.ImageRow)));
    }

    // The start is one constant on the axes every scene of the program gives the same start on, and varies on the others
    // (#3683): between a scene narrower than the screen and one as wide, between two of different widths, not between two
    // scenes of one width whose heights differ, where only the rows vary, nor there between a scene one row shorter than
    // the playfield, which starts at row 0, and one as tall.
    [Theory]
    [InlineData(12, 10, 20, 18, Both)]
    [InlineData(12, 10, 12, 18, ScrollAxes.Vertical)]
    [InlineData(12, 10, 16, 10, ScrollAxes.Horizontal)]
    [InlineData(12, 10, 12, 10, ScrollAxes.None)]
    [InlineData(12, 17, 12, 18, ScrollAxes.None)]
    [InlineData(20, 18, 40, 30, ScrollAxes.None)]
    public void The_start_varies_on_the_axes_two_scenes_give_different_starts_on(int columns, int rows, int otherColumns, int otherRows, ScrollAxes varies)
    {
        var target = Portable2DChecksTests.FullCapabilities();

        var features = SdkCameraStreamingFeatures.From([], [new(new Size2D(columns, rows)), new(new Size2D(otherColumns, otherRows))], target);

        Assert.Equal(varies, features.StartVariesOn);
    }

    // A placement that keeps the camera within the scene on an axis, as the follow does (#3654), moves it there only over a
    // scene larger than the playfield on that axis: wider than the screen's 20 columns, or taller than the playfield's
    // rows, the screen's 18 or fewer under a HUD; over a scene no larger on either axis the camera stays at its start.
    [Theory]
    [InlineData(20, 18, 18, ScrollAxes.None, false)]
    [InlineData(21, 18, 18, ScrollAxes.Horizontal, false)]
    [InlineData(20, 19, 18, ScrollAxes.Vertical, false)]
    [InlineData(20, 18, 16, ScrollAxes.Vertical, false)]
    [InlineData(40, 30, 18, Both, true)]
    public void A_placement_within_the_scene_moves_an_axis_only_over_a_scene_larger_than_the_playfield_on_it(int sceneColumns, int sceneRows, int playfieldRows, ScrollAxes moving, bool diagonal)
    {
        var features = SdkCameraStreamingFeatures.From([new SdkCameraSetPositionCall(8, 8, Both, Both)], [new(new Size2D(sceneColumns, sceneRows))], Portable2DChecksTests.FullCapabilities(), playfieldRows);

        Assert.Equal((true, moving, diagonal), (features.UsesCamera, features.MovingAxes, features.StreamsDiagonally));
    }

    // The answer is per scene (#3654): the follow beside a scene taller than the playfield moves the camera vertically over
    // that scene only, while a call that does not keep it within the scene moves it over every scene; an axis the follow
    // does not keep within the scene, Y over a scene that repeats vertically, moves over every scene too.
    [Theory]
    [InlineData(Both, ScrollAxes.None, ScrollAxes.Vertical)]
    [InlineData(ScrollAxes.None, Both, Both)]
    [InlineData(ScrollAxes.Horizontal, ScrollAxes.Vertical, ScrollAxes.Vertical)]
    public void A_placement_moves_the_camera_over_each_scene_by_that_scene_s_size(ScrollAxes within, ScrollAxes overHall, ScrollAxes overField)
    {
        Size2D hall = new(20, 18), field = new(20, 30);

        var features = SdkCameraStreamingFeatures.From([new SdkCameraSetPositionCall(8, 8, Both, within)], [new(hall), new(field)], Portable2DChecksTests.FullCapabilities());

        Assert.Equal((overHall, overField), (features.MovesOver(hall), features.MovesOver(field)));
    }

    // A placement within the scene moves only the axes it can move: one that leaves Y at the constant 0 does not move it
    // over a scene taller than the playfield.
    [Fact]
    public void A_placement_within_the_scene_moves_only_the_axes_it_can_move()
    {
        var features = SdkCameraStreamingFeatures.From([new SdkCameraSetPositionCall(8, 0, Both, Both)], [new(new Size2D(40, 30))], Portable2DChecksTests.FullCapabilities());

        Assert.Equal(ScrollAxes.Horizontal, features.MovingAxes);
    }

    // Several placements add up, a placement that repeats another included: a horizontal call twice moves the camera over
    // every scene horizontally, and the follow twice moves it on both axes over the scene larger than the playfield on
    // both, the only one over which a placement moves both axes.
    [Fact]
    public void Several_placements_add_up_over_each_scene()
    {
        Size2D hall = new(20, 18), field = new(40, 30);
        var free = new SdkCameraSetPositionCall(8, 0, ScrollAxes.Horizontal);
        var follow = new SdkCameraSetPositionCall(8, 8, Both, Both);

        var features = SdkCameraStreamingFeatures.From([free, free, follow, follow], [new(hall), new(field)], Portable2DChecksTests.FullCapabilities());

        Assert.Equal(
            (ScrollAxes.Horizontal, Both, Both, true),
            (features.MovesOver(hall), features.MovesOver(field), features.MovingAxes, features.StreamsDiagonally));
    }

    // The description of a program that declares no scene, as most of these tests take it.
    private static SdkCameraStreamingFeatures From(params SdkCameraOperation[] operations) =>
        SdkCameraStreamingFeatures.From(operations, [], Portable2DChecksTests.FullCapabilities());

    private static SdkCameraStreamingFeatures FromSetPositions(params SdkCameraSetPositionCall[] setPositions) =>
        SdkCameraStreamingFeatures.From(setPositions, [], Portable2DChecksTests.FullCapabilities());

    private const ScrollAxes Both = ScrollAxes.Horizontal | ScrollAxes.Vertical;
}
