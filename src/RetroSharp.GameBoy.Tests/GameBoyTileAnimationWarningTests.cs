namespace RetroSharp.GameBoy.Tests;

using RetroSharp.GameBoy;
using RetroSharp.Sdk.CompilerModel;
using RetroSharp.Sdk.Portable2D;
using RetroSharp.Sdk.Portable2D.GameBoy;
using RetroSharp.Sdk.Portable2D.Tiled;
using RetroSharp.TestFixtures;
using RetroSharp.TestSupport;
using Xunit;

/// <summary>
/// The warning of animated tiles that upload slower than their frames last (ADR 0017 D2): the tiles per vertical blank
/// a Game Boy program guarantees for its camera, and a lap over its roots against the
/// shortest frame.
/// </summary>
public sealed class GameBoyTileAnimationWarningTests
{
    // The tiles per vertical blank for each camera a program can have, over runner-lift's three roots, in the frame plan
    // of a program that draws sprites and animates tiles. A row commit ends a line later than a column's, so the
    // single-axis row figure is the larger; a diagonal camera leaves the column's.
    [Theory]
    [InlineData(CameraKind.None, true, 7)]
    [InlineData(CameraKind.Columns, true, 2)]
    [InlineData(CameraKind.Rows, true, 3)]
    [InlineData(CameraKind.Diagonal, true, 2)]
    [InlineData(CameraKind.Columns, false, 2)]
    [InlineData(CameraKind.Rows, false, 3)]
    public void Tiles_per_vertical_blank_follow_the_camera_the_program_has(CameraKind camera, bool packed, int expected)
    {
        Assert.Equal(expected, TilesPerVBlank(camera, packed));
    }

    // With bands the column of every row goes out as a list of cells, which takes less of the blank than its copy.
    [Fact]
    public void Tiles_per_vertical_blank_beside_bands_leave_room_for_a_column_of_every_row()
    {
        var path = Path.Combine(TestTemp.NewDirectory("animated-bands").FullName, "room.tmx");
        LayeredMap.Write(path, 64, (160, 144), LayeredMap.Landscape(64, 1.4));
        var view = new LayerView((160, 144), 144, new Size2D(32, 32)) { Scene = new(64, 40), Scenes = [new(64, 40)], Moves = ScrollAxes.Horizontal };
        LayerGroup[] bands = [.. LayerPlan.Create(LogicalTiledMapImporter.Load(path), view, new GameBoyLayers()).Bands];
        Assert.Equal(4, bands.Length);

        var tiles = Portable2DGameBoyExtension.TilesPerVBlank(
            FramePlan(CameraKind.Columns), Features(CameraKind.Columns), new([(new(0, 40, bands), new GameBoyBandWork(bands))]));

        Assert.Equal(3, tiles);
    }

    // With no camera the job reads LY after the drains of both queues, a line later than without them: the figure is
    // what its own table grants there, whatever the roots.
    [Fact]
    public void Tiles_per_vertical_blank_with_no_camera_follow_the_queues()
    {
        var plan = new GameBoyFramePlan { WaitsForFrames = true, UsesSpriteTable = true, UploadsTiles = true, WritesCells = true };
        plan.RegisterCellDrain(_ => { });

        Assert.Equal(6, Portable2DGameBoyExtension.TilesPerVBlank(plan, SdkCameraStreamingFeatures.None));
    }

    // More roots than the shortest frame lasts ticks cannot lap in time even at the best camera, each spending a
    // vertical blank at least; the warning names the world and a cheaper form.
    [Theory]
    [InlineData(CameraKind.None)]
    [InlineData(CameraKind.Diagonal)]
    public void Roots_a_lap_cannot_reach_in_their_frames_warn_with_the_world(CameraKind camera)
    {
        var k = TilesPerVBlank(camera);
        var roots = Enumerable.Range(0, 13).Select(_ => 4).ToArray();
        var plan = Plan(roots.Select(_ => new[] { 12, 12 }).ToArray(), roots, k);

        var warning = plan.Warning("Stage");

        Assert.NotNull(warning);
        Assert.Contains("'Stage'", warning, StringComparison.Ordinal);
        Assert.Contains("animate fewer or smaller tiles", warning, StringComparison.Ordinal);
    }

    public enum CameraKind
    {
        None,
        Columns,
        Rows,
        Diagonal,
    }

    private static SdkTileAnimationPlan Plan(int[][] durations, int[] tileCounts, int tilesPerVBlank) =>
        SdkTileAnimationPlan.Create(
            "gb",
            durations.Select(frames => frames.Select(duration => (ushort)duration)),
            tileCounts,
            tilesPerVBlank,
            splitsRoots: true);

    private static int TilesPerVBlank(CameraKind camera, bool packed = true) =>
        Portable2DGameBoyExtension.TilesPerVBlank(FramePlan(camera, packed), Features(camera));

    private static GameBoyFramePlan FramePlan(CameraKind camera, bool packed = true) =>
        new() { WaitsForFrames = true, UsesSpriteTable = true, UploadsTiles = true, StreamsPackedMap = packed, SetsVBlankScroll = Features(camera).UsesCamera };

    private static SdkCameraStreamingFeatures Features(CameraKind camera) => camera switch
    {
        CameraKind.None => SdkCameraStreamingFeatures.None,
        CameraKind.Columns => SdkCameraStreamingFeatures.From([new SdkCameraSetPositionCall(8, 8, ScrollAxes.Horizontal)], [], GameBoyTarget.Capabilities),
        CameraKind.Rows => SdkCameraStreamingFeatures.From([new SdkCameraSetPositionCall(8, 8, ScrollAxes.Vertical)], [], GameBoyTarget.Capabilities),
        _ => SdkCameraStreamingFeatures.From([new SdkCameraSetPositionCall(8, 8, ScrollAxes.Horizontal | ScrollAxes.Vertical)], [], GameBoyTarget.Capabilities),
    };
}
